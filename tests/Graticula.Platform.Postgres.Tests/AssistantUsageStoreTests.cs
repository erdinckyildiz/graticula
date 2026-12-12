using System;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Graticula.Platform.Admin;
using Graticula.Platform.Tenancy;
using Npgsql;
using Xunit;

namespace Graticula.Platform.Postgres.Tests;

/// <summary>
/// ADR-348 §6, migration 156: the assistant's tokens are added to per organisation, member, month, place, provider and
/// model — atomically, and behind the tenant floor.
/// </summary>
/// <remarks>
/// The two-organisation test runs as a role the floor binds, as <c>AClientIdIsAnOrganisationsOwnTests</c> does: a superuser
/// is never bound by row-level security, so a test made on one would pass with the floor missing.
/// </remarks>
[Trait("Category", "Integration")]
[Collection("organisation count")]
public sealed class AssistantUsageStoreTests : PostgresFixture
{
    private static readonly Guid Venture = new("20000000-0000-0000-0000-0000000003a2");
    private const string Password = "zz-usage-floor";
    private static readonly DateTimeOffset December = new(2026, 12, 3, 8, 0, 0, TimeSpan.Zero);
    private static readonly DateOnly DecemberFirst = new(2026, 12, 1);

    private static AssistantTokenUse Use(string member = "ayse", string place = "chat", long input = 10, long output = 5) =>
        new(member, place, "anthropic", "claude-x", input, output);

    [Fact]
    public async Task Concurrent_calls_are_all_added_and_a_month_and_a_member_are_kept_apart()
    {
        await MigrateAsync();
        PostgresAssistantUsageStore store = new(DataSource);

        await Task.WhenAll(Enumerable.Range(0, 60).Select(_ => store.AddAsync(Use(), December, CancellationToken.None)));
        await store.AddAsync(Use("can", "arcade", 7, 3), December, CancellationToken.None);
        await store.AddAsync(Use(input: 1000, output: 1000), December.AddMonths(1), CancellationToken.None);

        Assert.Equal((910L, 900L), await store.TokensAsync("ayse", DecemberFirst, CancellationToken.None));
        Assert.Equal((910L, 10L), await store.TokensAsync("can", DecemberFirst, CancellationToken.None));
        Assert.Equal((2000L, 2000L), await store.TokensAsync("ayse", new DateOnly(2027, 1, 1), CancellationToken.None));
        Assert.Equal((0L, 0L), await store.TokensAsync("ayse", new DateOnly(2026, 11, 1), CancellationToken.None));

        AssistantUsageReport report = await store.ReportAsync(DecemberFirst, CancellationToken.None);
        Assert.Equal((607L, 303L, 61L), (report.Organisation.InputTokens, report.Organisation.OutputTokens, report.Organisation.Calls));
        Assert.Equal(["ayse", "can"], report.ByMember.Select(l => l.Name));
        Assert.Equal((60L, 600L), (report.ByMember[0].Calls, report.ByMember[0].InputTokens));
        Assert.Equal(["chat", "arcade"], report.ByPlace.Select(l => l.Name));
        Assert.Equal("claude-x", Assert.Single(report.ByModel).Name);
        Assert.Equal("anthropic", report.ByModel[0].Provider);
    }

    [Fact]
    public async Task An_organisations_usage_is_not_anothers_under_the_floor()
    {
        await MigrateAsync();
        string role = "zz_usage_floor_" + Guid.NewGuid().ToString("N")[..10];
        await using (NpgsqlCommand make = DataSource.CreateCommand(
            $"create role {role} login password '{Password}' nosuperuser nobypassrls; "
            + $"grant usage on schema \"{SchemaName}\", public to {role}; "
            + $"grant select, insert, update, delete on all tables in schema \"{SchemaName}\" to {role}; "
            + $"grant execute on all functions in schema \"{SchemaName}\" to {role}"))
        {
            await make.ExecuteNonQueryAsync();
        }

        NpgsqlConnectionStringBuilder built = new(Environment.GetEnvironmentVariable("GRATICULA_TEST_PG"))
        {
            Username = role,
            Password = Password,
            SearchPath = $"{SchemaName},public",
        };

        await using NpgsqlDataSource bound = NpgsqlDataSource.Create(built.ConnectionString).RoutedByTenant();
        PostgresAssistantUsageStore store = new(bound);
        TenantScope.SetCount(2);

        try
        {
            using (TenantScope.Enter(TenantScope.DefaultTenant))
            {
                await store.AddAsync(Use(input: 100, output: 0), December, CancellationToken.None);
            }

            using (TenantScope.Enter(Venture))
            {
                await store.AddAsync(Use(input: 7, output: 0), December, CancellationToken.None);

                Assert.Equal((7L, 7L), await store.TokensAsync("ayse", DecemberFirst, CancellationToken.None));
                Assert.Equal(7, (await store.ReportAsync(DecemberFirst, CancellationToken.None)).Organisation.Tokens);
            }

            using (TenantScope.Enter(TenantScope.DefaultTenant))
            {
                Assert.Equal((100L, 100L), await store.TokensAsync("ayse", DecemberFirst, CancellationToken.None));
            }

            // Two rows, one each, though the key but for the organisation is the same.
            await using NpgsqlCommand count = DataSource.CreateCommand("select count(*) from assistant_usage");
            Assert.Equal(2L, (long)(await count.ExecuteScalarAsync())!);
        }
        finally
        {
            TenantScope.SetCount(1);
            await bound.DisposeAsync();
            await using NpgsqlCommand drop = DataSource.CreateCommand(
                $"revoke all on all tables in schema \"{SchemaName}\" from {role}; "
                + $"revoke all on all functions in schema \"{SchemaName}\" from {role}; "
                + $"revoke all on schema \"{SchemaName}\", public from {role}; drop role {role}");
            await drop.ExecuteNonQueryAsync();
        }
    }
}
