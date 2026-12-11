using System;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Graticula.Platform.Identity;
using Graticula.Platform.Schema;
using Graticula.Platform.Tenancy;
using Npgsql;
using Xunit;

namespace Graticula.Platform.Postgres.Tests;

/// <summary>
/// D-642, ADR-344 condition 5: a client id is unique within an organisation, not across the deployment, and a built-in app
/// stays one row every organisation reads — migration 153, against two real organisations.
/// </summary>
/// <remarks>
/// <para>
/// <b>Under a role the floor binds</b>, as <see cref="ScenePackageFileNamesAcrossTenantsTests"/> is: a superuser is never
/// bound by row-level security, so a test made on one would pass with the defect still in.
/// </para>
/// <para>
/// <b>The three things the key must do together:</b> the same id in two organisations; a built-in app's codes and refresh
/// tokens written in an organisation that does not own the row; and the removal of an app taking what was issued through it.
/// </para>
/// </remarks>
[Trait("Category", "Integration")]
[Collection("organisation count")]
public sealed class AClientIdIsAnOrganisationsOwnTests : PostgresFixture
{
    private static readonly Guid Main = TenantScope.DefaultTenant;
    private static readonly Guid Venture = new("20000000-0000-0000-0000-0000000002b5");

    private const string Password = "zz-oauth-floor";
    private const string Connector = "https://claude.ai/oauth/claude-code-client-metadata";
    private static readonly DateTimeOffset Now = new(2026, 12, 11, 12, 0, 0, TimeSpan.Zero);

    private static byte[] Hash(string value) => SessionToken.HashOf(value);

    private async Task<string> RoleAsync()
    {
        await MigrateAsync();
        string role = "zz_oauth_floor_" + Guid.NewGuid().ToString("N")[..10];
        await ExecuteAsync(
            $"create role {role} login password '{Password}' nosuperuser nobypassrls; "
            + $"grant usage on schema \"{SchemaName}\", public to {role}; "
            + $"grant select, insert, update, delete on all tables in schema \"{SchemaName}\" to {role}; "
            + $"grant usage, select on all sequences in schema \"{SchemaName}\" to {role}; "
            + $"grant execute on all functions in schema \"{SchemaName}\" to {role}");
        return role;
    }

    private async Task DropRoleAsync(string role) =>
        await ExecuteAsync(
            $"revoke all on all tables in schema \"{SchemaName}\" from {role}; "
            + $"revoke all on all sequences in schema \"{SchemaName}\" from {role}; "
            + $"revoke all on all functions in schema \"{SchemaName}\" from {role}; "
            + $"revoke all on schema \"{SchemaName}\", public from {role}; "
            + $"drop role {role}");

    [Fact]
    public async Task One_client_id_is_an_app_of_each_organisation_and_deleting_it_removes_only_that_organisations_grants()
    {
        string role = await RoleAsync();
        Guid mainMember = await PrincipalAsync(Main, "oa-main");
        Guid ventureMember = await PrincipalAsync(Venture, "oa-venture");
        await using NpgsqlDataSource bound = Bound(role).RoutedByTenant();
        PostgresOAuthStore store = new(bound);
        TenantScope.SetCount(2);

        try
        {
            // The first organisation to see the connector keeps it; the second is not told it is taken.
            using (TenantScope.Enter(Main))
            {
                Assert.True(await store.RegisterClientAsync(
                    Connector, "Claude (main)", ["https://claude.ai/main/cb"], OAuthClientKind.Metadata, 100, CancellationToken.None));
            }

            using (TenantScope.Enter(Venture))
            {
                Assert.Null(await store.FindAppAsync(Connector, CancellationToken.None));
                Assert.True(await store.RegisterClientAsync(
                    Connector, "Claude (venture)", ["https://claude.ai/venture/cb"], OAuthClientKind.Metadata, 100, CancellationToken.None));

                // Each reads its own row; registering again refreshes the organisation's own and nobody else's.
                Assert.Equal("Claude (venture)", (await store.FindAppAsync(Connector, CancellationToken.None))!.Title);
                Assert.True(await store.RegisterClientAsync(
                    Connector, "Claude (venture, again)", ["https://claude.ai/venture/cb"], OAuthClientKind.Metadata, 100, CancellationToken.None));
            }

            using (TenantScope.Enter(Main))
            {
                Assert.Equal("Claude (main)", (await store.FindAppAsync(Connector, CancellationToken.None))!.Title);
                Assert.Equal(1, (await store.ListAppsAsync(CancellationToken.None)).Count(a => a.ClientId == Connector));

                await store.IssueCodeAsync(Hash("main-code"), Connector, mainMember, "https://claude.ai/main/cb", "c", "S256", Now.AddMinutes(5), CancellationToken.None);
                await store.IssueRefreshAsync(Hash("main-refresh"), Connector, mainMember, Now.AddDays(14), Hash("main-code"), CancellationToken.None);
            }

            using (TenantScope.Enter(Venture))
            {
                await store.IssueCodeAsync(Hash("venture-code"), Connector, ventureMember, "https://claude.ai/venture/cb", "c", "S256", Now.AddMinutes(5), CancellationToken.None);
                await store.IssueRefreshAsync(Hash("venture-refresh"), Connector, ventureMember, Now.AddDays(14), Hash("venture-code"), CancellationToken.None);

                (CodeRedemption redeemed, OAuthCode? code) = await store.RedeemCodeAsync(Hash("venture-code"), Now, CancellationToken.None);
                Assert.Equal(CodeRedemption.Redeemed, redeemed);
                Assert.Equal(Connector, code!.ClientId);
            }

            // Each grant names the organisation of the app it was issued through.
            Assert.Equal(Main, await AppTenantOfAsync("oauth_code", "main-code"));
            Assert.Equal(Venture, await AppTenantOfAsync("oauth_code", "venture-code"));
            Assert.Equal(Venture, await AppTenantOfAsync("oauth_refresh", "venture-refresh"));

            // An organisation without the app cannot issue through it, as before.
            using (TenantScope.Enter(Venture))
            {
                PostgresException refused = await Assert.ThrowsAsync<PostgresException>(() => store.IssueCodeAsync(
                    Hash("nobody"), "https://nobody.example/x", ventureMember, "https://claude.ai/venture/cb", "c", "S256", Now.AddMinutes(5), CancellationToken.None));
                Assert.Equal(PostgresErrorCodes.ForeignKeyViolation, refused.SqlState);
            }

            // Deleting the venture's app takes the venture's code and refresh token, and leaves the main organisation's.
            using (TenantScope.Enter(Venture))
            {
                Assert.True(await store.DeleteAppAsync(Connector, CancellationToken.None));
                Assert.Null(await store.FindAppAsync(Connector, CancellationToken.None));
            }

            Assert.Equal(0, await CountAsync("oauth_code", "venture-code"));
            Assert.Equal(0, await CountAsync("oauth_refresh", "venture-refresh"));
            Assert.Equal(1, await CountAsync("oauth_code", "main-code"));
            Assert.Equal(1, await CountAsync("oauth_refresh", "main-refresh"));

            using (TenantScope.Enter(Main))
            {
                Assert.NotNull(await store.FindAppAsync(Connector, CancellationToken.None));
            }
        }
        finally
        {
            TenantScope.SetCount(1);
            await bound.DisposeAsync();
            await DropRoleAsync(role);
        }
    }

    [Fact]
    public async Task A_built_in_app_is_one_row_every_organisation_signs_in_through_and_no_organisation_can_take_its_id()
    {
        string role = await RoleAsync();
        Guid ventureMember = await PrincipalAsync(Venture, "oa-venture");
        Guid mainMember = await PrincipalAsync(Main, "oa-main");
        await using NpgsqlDataSource bound = Bound(role).RoutedByTenant();
        PostgresOAuthStore store = new(bound);
        TenantScope.SetCount(2);

        try
        {
            using (TenantScope.Enter(Venture))
            {
                OAuthApp pro = (await store.FindAppAsync("fieldmaps", CancellationToken.None))!;
                Assert.True(pro.Builtin);

                // Written in the venture, naming a row of the main organisation.
                await store.IssueCodeAsync(Hash("v-code"), "fieldmaps", ventureMember, "urn:ietf:wg:oauth:2.0:oob", "c", "S256", Now.AddMinutes(5), CancellationToken.None);
                await store.IssueRefreshAsync(Hash("v-refresh"), "fieldmaps", ventureMember, Now.AddDays(14), Hash("v-code"), CancellationToken.None);
                (CodeRedemption redeemed, _) = await store.RedeemCodeAsync(Hash("v-code"), Now, CancellationToken.None);
                Assert.Equal(CodeRedemption.Redeemed, redeemed);
                Assert.True(await store.RotateRefreshAsync(Hash("v-refresh"), Hash("v-refresh-2"), Now.AddDays(14), Now, CancellationToken.None));

                // Not the venture's to register again or to remove, and it may not shadow the id with an app of its own.
                Assert.False(await store.CreateAppAsync("fieldmaps", "Mine", ["https://x.example/cb"], ventureMember, CancellationToken.None));
                Assert.False(await store.DeleteAppAsync("fieldmaps", CancellationToken.None));
                Assert.NotNull(await store.FindAppAsync("fieldmaps", CancellationToken.None));
            }

            using (TenantScope.Enter(Main))
            {
                await store.IssueCodeAsync(Hash("m-code"), "fieldmaps", mainMember, "urn:ietf:wg:oauth:2.0:oob", "c", "S256", Now.AddMinutes(5), CancellationToken.None);
                Assert.False(await store.CreateAppAsync("fieldmaps", "Mine", ["https://x.example/cb"], mainMember, CancellationToken.None));
            }

            Assert.Equal(Main, await AppTenantOfAsync("oauth_code", "v-code"));
            Assert.Equal(Main, await AppTenantOfAsync("oauth_refresh", "v-refresh-2"));
            Assert.Equal(1, await CountAsync("oauth_app", null, "client_id = 'fieldmaps'"));

            // An organisation that already holds an id cannot have it become a built-in app's: the id would be two rows.
            using (TenantScope.Enter(Venture))
            {
                Assert.True(await store.CreateAppAsync("zz-own-app", "Venture's own", ["https://x.example/cb"], ventureMember, CancellationToken.None));
            }

            PostgresException taken = await Assert.ThrowsAsync<PostgresException>(() => ExecuteAsync(
                "insert into oauth_app (client_id, title, redirect_uris, builtin, tenant_id) "
                + $"values ('zz-own-app', 'Built-in', array['https://x.example/cb'], true, '{Main}')"));
            Assert.Equal(PostgresErrorCodes.UniqueViolation, taken.SqlState);

            // Removing the built-in app (the system's act, outside any organisation) takes every organisation's grants through it.
            Assert.True(await new PostgresOAuthStore(DataSource).DeleteAppAsync("fieldmaps", CancellationToken.None));
            Assert.Equal(0, await CountAsync("oauth_code", "v-code"));
            Assert.Equal(0, await CountAsync("oauth_code", "m-code"));
            Assert.Equal(0, await CountAsync("oauth_refresh", "v-refresh-2"));
        }
        finally
        {
            TenantScope.SetCount(1);
            await bound.DisposeAsync();
            await DropRoleAsync(role);
        }
    }

    [Fact]
    public async Task Codes_and_tokens_that_were_there_before_the_key_moved_are_given_their_apps_organisation()
    {
        Migration key = PlatformMigrations.All.All.Single(m => m.Version.Value == 153);

        // The store as it was one step earlier, with an app, a code and a refresh token in it.
        await MigrateUpToAsync(new MigrationSet([.. PlatformMigrations.All.All.Where(m => m.Version.Value < 153)]));
        Guid member = await PrincipalAsync(Main, "oa-old");
        await ExecuteAsync(
            "insert into oauth_app (client_id, title, redirect_uris) values ('zz-old', 'Old', array['https://x.example/cb']); "
            + "insert into oauth_code (code_hash, client_id, principal_id, redirect_uri, expires_at) "
            + $"values ('\\x0a01', 'zz-old', '{member}', 'https://x.example/cb', now() + interval '5 minutes'); "
            + "insert into oauth_refresh (token_hash, client_id, principal_id, expires_at) "
            + $"values ('\\x0b01', 'zz-old', '{member}', now() + interval '1 day')");

        await MigrateUpToAsync(PlatformMigrations.All);

        await using (NpgsqlCommand read = DataSource.CreateCommand(
            "select (select app_tenant_id from oauth_code where code_hash = '\\x0a01'), (select app_tenant_id from oauth_refresh where token_hash = '\\x0b01')"))
        {
            await using NpgsqlDataReader reader = await read.ExecuteReaderAsync();
            Assert.True(await reader.ReadAsync());
            Assert.Equal(Main, reader.GetGuid(0));
            Assert.Equal(Main, reader.GetGuid(1));
        }

        // An older node's insert, which names no organisation, still works; and the migration can be run again.
        await ExecuteAsync(
            "insert into oauth_code (code_hash, client_id, principal_id, redirect_uri, expires_at) "
            + $"values ('\\x0a02', 'zz-old', '{member}', 'https://x.example/cb', now() + interval '5 minutes')");
        Assert.Equal(Main, await AppTenantOfAsync("oauth_code", null, "\\x0a02"));

        foreach (string statement in key.Statements)
        {
            await ExecuteAsync(statement);
        }

        Assert.Equal(1, await CountAsync("oauth_app", null, "client_id = 'zz-old'"));
        await ExecuteAsync("delete from oauth_app where client_id = 'zz-old'");
        Assert.Equal(0, await CountAsync("oauth_code", null, "code_hash = '\\x0a01'::bytea"));
    }

    private async Task MigrateUpToAsync(MigrationSet set)
    {
        await using NpgsqlConnection gate = await DataSource.OpenConnectionAsync(CancellationToken.None);
        await using (NpgsqlCommand take = new("select pg_advisory_lock(hashtextextended('tests:migrate', 0))", gate))
        {
            await take.ExecuteNonQueryAsync(CancellationToken.None);
        }

        try
        {
            await new SchemaMigrator(Store(), set).ApplyAsync(CancellationToken.None);
        }
        finally
        {
            await using NpgsqlCommand give = new("select pg_advisory_unlock(hashtextextended('tests:migrate', 0))", gate);
            await give.ExecuteNonQueryAsync(CancellationToken.None);
        }
    }

    private async Task<Guid> AppTenantOfAsync(string table, string? token, string? literalHash = null)
    {
        string column = table == "oauth_code" ? "code_hash" : "token_hash";
        await using NpgsqlCommand command = DataSource.CreateCommand(
            $"select app_tenant_id from {table} where {column} = " + (literalHash is null ? "@hash" : $"'{literalHash}'::bytea"));

        if (literalHash is null)
        {
            command.Parameters.AddWithValue("hash", NpgsqlTypes.NpgsqlDbType.Bytea, Hash(token!));
        }

        return (Guid)(await command.ExecuteScalarAsync())!;
    }

    private async Task<long> CountAsync(string table, string? token, string? where = null)
    {
        string column = table == "oauth_code" ? "code_hash" : "token_hash";
        await using NpgsqlCommand command = DataSource.CreateCommand(
            $"select count(*) from {table} where " + (token is null ? where : $"{column} = @hash"));

        if (token is not null)
        {
            command.Parameters.AddWithValue("hash", NpgsqlTypes.NpgsqlDbType.Bytea, Hash(token));
        }

        return (long)(await command.ExecuteScalarAsync())!;
    }

    private async Task<Guid> PrincipalAsync(Guid tenant, string name)
    {
        Guid id = Guid.NewGuid();
        await using NpgsqlCommand command = DataSource.CreateCommand(
            "insert into principal (id, kind, name, user_type, tenant_id) values (@id, 'user', @name, 'creator', @tenant)");
        command.Parameters.AddWithValue("id", id);
        command.Parameters.AddWithValue("name", name + "-" + id.ToString("N")[..8]);
        command.Parameters.AddWithValue("tenant", tenant);
        await command.ExecuteNonQueryAsync();
        return id;
    }

    private async Task ExecuteAsync(string sql)
    {
        await using NpgsqlCommand command = DataSource.CreateCommand(sql);
        await command.ExecuteNonQueryAsync();
    }

    /// <summary>A pool on this test's schema, signed in as <paramref name="role"/>.</summary>
    private NpgsqlDataSource Bound(string role)
    {
        NpgsqlConnectionStringBuilder built = new(Environment.GetEnvironmentVariable("GRATICULA_TEST_PG"))
        {
            Username = role,
            Password = Password,
            SearchPath = $"{SchemaName},public",
        };
        return NpgsqlDataSource.Create(built.ConnectionString);
    }
}
