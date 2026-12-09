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
