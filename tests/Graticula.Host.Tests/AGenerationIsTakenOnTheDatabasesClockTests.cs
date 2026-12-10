using System;
using System.Threading;
using System.Threading.Tasks;
using Graticula.Catalog;
using Graticula.Features;
using Graticula.Geometries;
using Graticula.Platform.Catalog;
using Graticula.Platform.Identity;
using Npgsql;
using Xunit;

namespace Graticula.Host.Tests;

/// <summary>
/// D-471: a replica's or a change tracker's generation is compared with history stamps the database's clock made, so it is
/// taken from that clock. The application server's clock is skewed here by an hour each way — the moment passed in as
/// "now" — and the generation still lands on the database's time, not on the skewed one.
/// </summary>
/// <remarks>Needs <c>GRATICULA_TEST_PG</c>; nothing is written to the database.</remarks>
public sealed class AGenerationIsTakenOnTheDatabasesClockTests
{
    private static string Connection() =>
        Environment.GetEnvironmentVariable("GRATICULA_TEST_PG") is { Length: > 0 } pg
            ? pg
            : throw new InvalidOperationException("GRATICULA_TEST_PG is not set: this test reads the database's clock.");

    private static PublishedLayer Layer(string connection) =>
        new(
            Guid.NewGuid(),
            new LayerDefinition("clock", "public", "clock_probe", "geom", 3857, "id", "objectid", true),
            "source",
            connection,
            GeometryKind.Point,
            null,
            SharingScope.Organization,
            ServiceStatus.Started);

    private static async Task<DateTimeOffset> DatabaseClockAsync(string connection)
    {
        await using NpgsqlConnection open = new(connection);
        await open.OpenAsync();
        await using NpgsqlCommand command = new("select clock_timestamp()", open);
        return new DateTimeOffset(DateTime.SpecifyKind((DateTime)(await command.ExecuteScalarAsync())!, DateTimeKind.Utc));
    }

    [Theory]
    [InlineData(60)]
    [InlineData(-60)]
    public async Task A_skewed_application_clock_does_not_move_the_generation(int skewMinutes)
    {
        string connection = Connection();
        using LayerConnections connections = new(new ConnectionBudget(0, 0), new SourceBreaker());
        PublishedLayer layer = Layer(connection);

        DateTimeOffset before = await DatabaseClockAsync(connection);
        DateTimeOffset skewed = DateTimeOffset.UtcNow.AddMinutes(skewMinutes);
        DateTimeOffset generation = await OfflineReplicaEndpoints.ClosedGenerationAsync(connections, [layer], skewed, CancellationToken.None);
        DateTimeOffset after = await DatabaseClockAsync(connection);

        // Between two readings of the database's clock (to the millisecond, or earlier where a write is open), and an
        // hour from the skewed one.
        Assert.True(generation <= after.AddMilliseconds(1), $"The generation {generation:O} is after the database's {after:O}.");
        Assert.True(generation >= before.AddSeconds(-30), $"The generation {generation:O} is far before the database's {before:O}.");
        Assert.True(Math.Abs((generation - skewed).TotalMinutes) > 50, $"The generation {generation:O} followed the skewed clock {skewed:O}.");

        // A webhook window's ends are read from the same clock.
        DateTimeOffset now = await connections.DatabaseNowAsync(layer, CancellationToken.None);
        Assert.InRange(now, before, (await DatabaseClockAsync(connection)).AddMilliseconds(1));
    }

    /// <summary>
    /// D-498: a transaction across layers locks every table it will write as its first statement, so each of those layers'
    /// generations closes at its start before it has written a row to any — a sync no longer waits for writers anywhere in
    /// the database, only for its own layers' and young ones, and this server's own edits must therefore be visible as
    /// its layers' from the start.
    /// </summary>
    [Fact]
    public async Task A_transaction_across_layers_closes_each_of_their_generations_from_its_first_statement()
    {
        string connection = Connection();
        string schema = "zz_d498_" + Guid.NewGuid().ToString("N")[..8];
        await ExecuteAsync(connection, $"create schema {schema}; create table {schema}.a (id int, geom geometry); create table {schema}.b (id int, geom geometry)");

        try
        {
            using LayerConnections connections = new(new ConnectionBudget(0, 0), new SourceBreaker());
            PublishedLayer a = Layer(connection, schema, "a");
            PublishedLayer b = Layer(connection, schema, "b");

            await using NpgsqlConnection writer = new(connection);
            await writer.OpenAsync();
            await using NpgsqlTransaction transaction = await writer.BeginTransactionAsync();

            // A table that is not there is refused inside the helper's savepoint, and the transaction goes on.
            await LayerConnections.LockEveryTableAsync(
                writer, transaction, [$"{schema}.\"missing\"", a.Definition.QuotedTable], CancellationToken.None);
            await using (NpgsqlCommand alive = new("select 1", writer, transaction))
            {
                Assert.Equal(1, await alive.ExecuteScalarAsync());
            }

            await LayerConnections.LockEveryTableAsync(
                writer, transaction, [a.Definition.QuotedTable, b.Definition.QuotedTable], CancellationToken.None);
            DateTimeOffset began;
            await using (NpgsqlCommand start = new("select now()", writer, transaction))
            {
                began = new DateTimeOffset(DateTime.SpecifyKind((DateTime)(await start.ExecuteScalarAsync())!, DateTimeKind.Utc));
            }

            await Task.Delay(50);

            foreach (PublishedLayer layer in new[] { a, b })
            {
                DateTimeOffset generation = await OfflineReplicaEndpoints.ClosedGenerationAsync(
                    connections, [layer], DateTimeOffset.UtcNow, CancellationToken.None);
                Assert.True(generation < began,
                    $"The generation of {layer.Definition.TableName}, {generation:O}, is not before the open transaction's start {began:O}.");
            }

            await transaction.RollbackAsync();
        }
        finally
        {
            await ExecuteAsync(connection, $"drop schema {schema} cascade");
        }
    }

    private static PublishedLayer Layer(string connection, string schema, string table) =>
        new(
            Guid.NewGuid(),
            new LayerDefinition(table, schema, table, "geom", 3857, "id", "id", false),
            "source",
            connection,
            GeometryKind.Point,
            null,
            SharingScope.Organization,
            ServiceStatus.Started);

    private static async Task ExecuteAsync(string connection, string sql)
    {
        await using NpgsqlConnection open = new(connection);
        await open.OpenAsync();
        await using NpgsqlCommand command = new(sql, open);
        await command.ExecuteNonQueryAsync();
    }

    [Fact]
    public async Task An_unreachable_database_keeps_the_applications_clock()
    {
        using LayerConnections connections = new(new ConnectionBudget(0, 0), new SourceBreaker());
        PublishedLayer layer = Layer("Host=localhost;Port=1;Database=nothing;Timeout=2");
        DateTimeOffset given = DateTimeOffset.UtcNow.AddMinutes(5);

        DateTimeOffset generation = await OfflineReplicaEndpoints.ClosedGenerationAsync(connections, [layer], given, CancellationToken.None);

        Assert.Equal(given.ToUnixTimeMilliseconds(), generation.ToUnixTimeMilliseconds());
    }
}
