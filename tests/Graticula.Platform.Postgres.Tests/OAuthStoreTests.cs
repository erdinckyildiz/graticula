using System;
using System.Threading;
using System.Threading.Tasks;
using Graticula.Platform.Identity;
using Npgsql;
using Xunit;

namespace Graticula.Platform.Postgres.Tests;

/// <summary>
/// Codes and refresh tokens against PostgreSQL — ADR-076 condition 2.
/// </summary>
/// <remarks>
/// The refusals are the point: a protocol whose happy path works and whose second use of a code also
/// works is a protocol that hands a leaked code a long-lived token.
/// </remarks>
[Trait("Category", "Integration")]
public sealed class OAuthStoreTests : PostgresFixture
{
    private static readonly DateTimeOffset Now = new(2026, 9, 16, 12, 0, 0, TimeSpan.Zero);

    private async Task<(PostgresOAuthStore Store, Guid Principal)> ReadyAsync(string client = "probe")
    {
        await MigrateAsync();

        Guid principal = Guid.NewGuid();

        await using (NpgsqlCommand command = DataSource.CreateCommand(
            "insert into principal (id, kind, name) values (@id, 'user', @name)"))
        {
            command.Parameters.AddWithValue("id", principal);
            command.Parameters.AddWithValue("name", "oauth_" + principal.ToString("N")[..8]);
            await command.ExecuteNonQueryAsync();
        }

        PostgresOAuthStore store = new(DataSource);
        Assert.True(await store.CreateAppAsync(client, "Probe", ["https://app.example/cb"], principal, CancellationToken.None));

        return (store, principal);
    }

    private static byte[] Hash(string value) => SessionToken.HashOf(value);

    [Fact]
    public async Task Field_Maps_ships_registered_under_Esri_s_client_id()
    {
        await MigrateAsync();

        OAuthApp? fieldMaps = await new PostgresOAuthStore(DataSource).FindAppAsync("fieldmaps", CancellationToken.None);

        Assert.NotNull(fieldMaps);
        Assert.True(fieldMaps.Builtin);
        Assert.Contains("arcgis-fieldmaps://auth/", fieldMaps.RedirectUris);
        Assert.Contains(OAuthRules.OutOfBand, fieldMaps.RedirectUris);
    }

    [Fact]
    public async Task A_code_is_redeemed_once_and_its_second_use_revokes_what_the_first_issued()
    {
        (PostgresOAuthStore store, Guid principal) = await ReadyAsync();

        await store.IssueCodeAsync(Hash("code-1"), "probe", principal, "https://app.example/cb", "challenge", "S256",
            Now.AddMinutes(5), CancellationToken.None);

        (CodeRedemption first, OAuthCode? code) = await store.RedeemCodeAsync(Hash("code-1"), Now, CancellationToken.None);

        Assert.Equal(CodeRedemption.Redeemed, first);
        Assert.Equal("probe", code!.ClientId);
        Assert.Equal(principal, code.Principal!.Id);
        Assert.Equal("challenge", code.Challenge);
        Assert.Equal("S256", code.ChallengeMethod);

        await store.IssueRefreshAsync(Hash("refresh-1"), "probe", principal, Now.AddDays(14), Hash("code-1"), CancellationToken.None);
        Assert.NotNull(await store.FindRefreshAsync(Hash("refresh-1"), Now, CancellationToken.None));

        (CodeRedemption second, OAuthCode? again) = await store.RedeemCodeAsync(Hash("code-1"), Now, CancellationToken.None);

        Assert.Equal(CodeRedemption.Replayed, second);
        Assert.Null(again);

        // <b>The refresh token the first use issued is dead</b>: a code held twice has leaked.
        Assert.Null(await store.FindRefreshAsync(Hash("refresh-1"), Now, CancellationToken.None));
    }

    [Fact]
    public async Task An_expired_or_unknown_code_is_unknown_and_revokes_nothing()
    {
        (PostgresOAuthStore store, Guid principal) = await ReadyAsync();

        await store.IssueCodeAsync(Hash("old"), "probe", principal, "https://app.example/cb", null, null,
            Now.AddMinutes(-1), CancellationToken.None);

        Assert.Equal(CodeRedemption.Unknown, (await store.RedeemCodeAsync(Hash("old"), Now, CancellationToken.None)).Outcome);
        Assert.Equal(CodeRedemption.Unknown, (await store.RedeemCodeAsync(Hash("never"), Now, CancellationToken.None)).Outcome);
    }

    [Fact]
    public async Task A_disabled_account_redeems_to_no_principal_and_its_refresh_token_is_refused()
    {
        (PostgresOAuthStore store, Guid principal) = await ReadyAsync();

        await store.IssueCodeAsync(Hash("code-d"), "probe", principal, "https://app.example/cb", null, null,
            Now.AddMinutes(5), CancellationToken.None);
        await store.IssueRefreshAsync(Hash("refresh-d"), "probe", principal, Now.AddDays(14), null, CancellationToken.None);

        await using (NpgsqlCommand disable = DataSource.CreateCommand("update principal set disabled_at = now() where id = @id"))
        {
            disable.Parameters.AddWithValue("id", principal);
            await disable.ExecuteNonQueryAsync();
        }

        (CodeRedemption outcome, OAuthCode? code) = await store.RedeemCodeAsync(Hash("code-d"), Now, CancellationToken.None);

        Assert.Equal(CodeRedemption.Redeemed, outcome);
        Assert.Null(code!.Principal);

        Assert.Null(await store.FindRefreshAsync(Hash("refresh-d"), Now, CancellationToken.None));
    }

    [Fact]
    public async Task Deleting_an_app_ends_its_codes_and_refresh_tokens()
    {
        (PostgresOAuthStore store, Guid principal) = await ReadyAsync("doomed");

        await store.IssueCodeAsync(Hash("code-x"), "doomed", principal, "https://app.example/cb", null, null,
            Now.AddMinutes(5), CancellationToken.None);
        await store.IssueRefreshAsync(Hash("refresh-x"), "doomed", principal, Now.AddDays(14), null, CancellationToken.None);

        Assert.True(await store.DeleteAppAsync("doomed", CancellationToken.None));
        Assert.False(await store.DeleteAppAsync("doomed", CancellationToken.None));

        Assert.Equal(CodeRedemption.Unknown, (await store.RedeemCodeAsync(Hash("code-x"), Now, CancellationToken.None)).Outcome);
        Assert.Null(await store.FindRefreshAsync(Hash("refresh-x"), Now, CancellationToken.None));
    }

    [Fact]
    public async Task A_refresh_token_revoked_or_expired_is_refused()
    {
        (PostgresOAuthStore store, Guid principal) = await ReadyAsync();

        await store.IssueRefreshAsync(Hash("live"), "probe", principal, Now.AddDays(1), null, CancellationToken.None);
        await store.IssueRefreshAsync(Hash("stale"), "probe", principal, Now.AddDays(-1), null, CancellationToken.None);

        Assert.NotNull(await store.FindRefreshAsync(Hash("live"), Now, CancellationToken.None));
        Assert.Null(await store.FindRefreshAsync(Hash("stale"), Now, CancellationToken.None));

        await store.RevokeRefreshAsync(Hash("live"), CancellationToken.None);
        Assert.Null(await store.FindRefreshAsync(Hash("live"), Now, CancellationToken.None));
    }

    [Fact]
    public async Task A_client_id_is_registered_once()
    {
        (PostgresOAuthStore store, Guid principal) = await ReadyAsync("taken");

        Assert.False(await store.CreateAppAsync("taken", "Again", ["https://other.example/cb"], principal, CancellationToken.None));
    }

    // ---------------------------------------------------------------- ADR-342

    [Fact]
    public async Task A_code_and_a_refresh_token_keep_the_resource_they_were_asked_for()
    {
        (PostgresOAuthStore store, Guid principal) = await ReadyAsync();

        await store.IssueCodeAsync(Hash("mcp-code"), "probe", principal, "https://app.example/cb", "challenge", "S256",
            Now.AddMinutes(5), CancellationToken.None, resource: "https://host.example/mcp");
        await store.IssueCodeAsync(Hash("arcgis-code"), "probe", principal, "https://app.example/cb", null, null,
            Now.AddMinutes(5), CancellationToken.None);

        Assert.Equal("https://host.example/mcp", (await store.RedeemCodeAsync(Hash("mcp-code"), Now, CancellationToken.None)).Code!.Resource);
        Assert.Null((await store.RedeemCodeAsync(Hash("arcgis-code"), Now, CancellationToken.None)).Code!.Resource);

        await store.IssueRefreshAsync(Hash("mcp-refresh"), "probe", principal, Now.AddDays(1), Hash("mcp-code"), CancellationToken.None,
            resource: "https://host.example/mcp");
        await store.IssueRefreshAsync(Hash("arcgis-refresh"), "probe", principal, Now.AddDays(1), null, CancellationToken.None);

        Assert.Equal("https://host.example/mcp", (await store.FindRefreshAsync(Hash("mcp-refresh"), Now, CancellationToken.None))!.Value.Resource);
        Assert.Null((await store.FindRefreshAsync(Hash("arcgis-refresh"), Now, CancellationToken.None))!.Value.Resource);
    }

    [Fact]
    public async Task A_refresh_token_is_rotated_once_and_what_replaces_it_keeps_its_audience_and_its_code()
    {
        (PostgresOAuthStore store, Guid principal) = await ReadyAsync();

        await store.IssueCodeAsync(Hash("c"), "probe", principal, "https://app.example/cb", "challenge", "S256",
            Now.AddMinutes(5), CancellationToken.None, resource: "https://host.example/mcp");
        await store.RedeemCodeAsync(Hash("c"), Now, CancellationToken.None);
        await store.IssueRefreshAsync(Hash("r1"), "probe", principal, Now.AddDays(1), Hash("c"), CancellationToken.None, resource: "https://host.example/mcp");

        Assert.True(await store.RotateRefreshAsync(Hash("r1"), Hash("r2"), Now.AddDays(14), Now, CancellationToken.None));

        // The one presented is spent — a second request carrying it takes nothing — and its replacement is the same sign-in.
        Assert.False(await store.RotateRefreshAsync(Hash("r1"), Hash("r3"), Now.AddDays(14), Now, CancellationToken.None));
        Assert.Null(await store.FindRefreshAsync(Hash("r1"), Now, CancellationToken.None));
        Assert.Null(await store.FindRefreshAsync(Hash("r3"), Now, CancellationToken.None));

        (string clientId, _, DateTimeOffset expires, string? resource) = (await store.FindRefreshAsync(Hash("r2"), Now, CancellationToken.None))!.Value;
        Assert.Equal("probe", clientId);
        Assert.Equal("https://host.example/mcp", resource);
        Assert.Equal(Now.AddDays(14), expires);

        // A code presented again says it has leaked: what the sign-in became is revoked with what it began as.
        Assert.Equal(CodeRedemption.Replayed, (await store.RedeemCodeAsync(Hash("c"), Now, CancellationToken.None)).Outcome);
        Assert.Null(await store.FindRefreshAsync(Hash("r2"), Now, CancellationToken.None));
    }

    [Fact]
    public async Task An_expired_or_unknown_refresh_token_cannot_be_rotated()
    {
        (PostgresOAuthStore store, Guid principal) = await ReadyAsync();

        await store.IssueRefreshAsync(Hash("old"), "probe", principal, Now.AddDays(-1), null, CancellationToken.None);

        Assert.False(await store.RotateRefreshAsync(Hash("old"), Hash("new"), Now.AddDays(14), Now, CancellationToken.None));
        Assert.False(await store.RotateRefreshAsync(Hash("never"), Hash("new2"), Now.AddDays(14), Now, CancellationToken.None));
    }

    [Fact]
    public async Task Clients_that_register_themselves_are_kept_to_a_limit_and_the_unused_are_swept()
    {
        (PostgresOAuthStore store, Guid principal) = await ReadyAsync();
        string[] redirects = ["https://claude.ai/api/mcp/auth_callback"];

        Assert.True(await store.RegisterClientAsync("mcp_one", "One", redirects, OAuthClientKind.Dynamic, limit: 2, CancellationToken.None));
        Assert.True(await store.RegisterClientAsync("mcp_two", "Two", redirects, OAuthClientKind.Dynamic, limit: 2, CancellationToken.None));
        Assert.False(await store.RegisterClientAsync("mcp_three", "Three", redirects, OAuthClientKind.Dynamic, limit: 2, CancellationToken.None));

        OAuthApp one = (await store.FindAppAsync("mcp_one", CancellationToken.None))!;
        Assert.Equal(OAuthClientKind.Dynamic, one.Kind);
        Assert.False(one.Builtin);

        // The limit is per kind, and an administrator's own registrations are not counted by it.
        Assert.True(await store.RegisterClientAsync("https://app.example/client.json", "Doc", redirects, OAuthClientKind.Metadata, limit: 2, CancellationToken.None));
        Assert.Equal(OAuthClientKind.Registered, (await store.FindAppAsync("probe", CancellationToken.None))!.Kind);

        // A client an hour old that nobody is signed in through is swept to make room; one somebody is signed in through is kept.
        await store.IssueRefreshAsync(Hash("used"), "mcp_two", principal, DateTimeOffset.UtcNow.AddDays(3), null, CancellationToken.None, resource: "https://host.example/mcp");
        await using (NpgsqlCommand age = DataSource.CreateCommand("update oauth_app set created_at = now() - interval '2 hours' where client_id in ('mcp_one', 'mcp_two')"))
        {
            await age.ExecuteNonQueryAsync();
        }

        Assert.True(await store.RegisterClientAsync("mcp_three", "Three", redirects, OAuthClientKind.Dynamic, limit: 2, CancellationToken.None));
        Assert.Null(await store.FindAppAsync("mcp_one", CancellationToken.None));
        Assert.NotNull(await store.FindAppAsync("mcp_two", CancellationToken.None));
    }

    [Fact]
    public async Task One_address_cannot_fill_the_room_the_others_share()
    {
        (PostgresOAuthStore store, _) = await ReadyAsync();
        string[] redirects = ["https://claude.ai/api/mcp/auth_callback"];

        Assert.True(await store.RegisterClientAsync("mcp_a1", "A", redirects, OAuthClientKind.Dynamic, 10, CancellationToken.None, "203.0.113.1", 2));
        Assert.True(await store.RegisterClientAsync("mcp_a2", "A", redirects, OAuthClientKind.Dynamic, 10, CancellationToken.None, "203.0.113.1", 2));
        Assert.False(await store.RegisterClientAsync("mcp_a3", "A", redirects, OAuthClientKind.Dynamic, 10, CancellationToken.None, "203.0.113.1", 2));
        Assert.True(await store.RegisterClientAsync("mcp_b1", "B", redirects, OAuthClientKind.Dynamic, 10, CancellationToken.None, "203.0.113.2", 2));
    }

    [Fact]
    public async Task A_rotated_refresh_token_presented_again_revokes_the_whole_sign_in_after_a_short_grace()
    {
        (PostgresOAuthStore store, Guid principal) = await ReadyAsync();
        byte[] code = Hash("code");

        await store.IssueCodeAsync(code, "probe", principal, "https://app.example/cb", "challenge", "S256", Now.AddMinutes(5), CancellationToken.None, resource: "https://host.example/mcp");
        await store.RedeemCodeAsync(code, Now, CancellationToken.None);
        await store.IssueRefreshAsync(Hash("t1"), "probe", principal, Now.AddDays(14), code, CancellationToken.None, resource: "https://host.example/mcp");
        Assert.True(await store.RotateRefreshAsync(Hash("t1"), Hash("t2"), Now.AddDays(14), Now, CancellationToken.None));
        TimeSpan grace = TimeSpan.FromSeconds(10);

        // A retry a moment later is a lost response, not a theft: refused, and the live token is left alone.
        Assert.False(await store.RevokeRefreshFamilyOnReuseAsync(Hash("t1"), Now.AddSeconds(3), grace, CancellationToken.None));
        Assert.NotNull(await store.FindRefreshAsync(Hash("t2"), Now.AddSeconds(3), CancellationToken.None));

        // Later it is a replay: the descendant goes too.
        Assert.True(await store.RevokeRefreshFamilyOnReuseAsync(Hash("t1"), Now.AddSeconds(60), grace, CancellationToken.None));
        Assert.Null(await store.FindRefreshAsync(Hash("t2"), Now.AddSeconds(60), CancellationToken.None));

        // A token nobody issued revokes nothing, and a token of an ArcGIS app (no resource) is not part of this.
        Assert.False(await store.RevokeRefreshFamilyOnReuseAsync(Hash("nobody"), Now.AddSeconds(60), grace, CancellationToken.None));
    }

    [Fact]
    public async Task A_replayed_code_or_refresh_token_revokes_the_access_tokens_of_its_sign_in_too()
    {
        // D-645: the access tokens a sign-in was given are sessions; until migration 154 a replay revoked only the refresh
        // tokens, and whoever had refreshed first kept an access token for up to thirty minutes.
        (PostgresOAuthStore store, Guid principal) = await ReadyAsync();
        const string Mcp = "https://host.example/mcp";
        byte[] codeA = Hash("code-a"), codeB = Hash("code-b");

        foreach (byte[] code in new[] { codeA, codeB })
        {
            await store.IssueCodeAsync(code, "probe", principal, "https://app.example/cb", "challenge", "S256", Now.AddMinutes(5), CancellationToken.None, resource: Mcp);
            await store.RedeemCodeAsync(code, Now, CancellationToken.None);
        }

        await store.IssueRefreshAsync(Hash("a1"), "probe", principal, Now.AddDays(14), codeA, CancellationToken.None, resource: Mcp);
        Guid accessA1 = await SessionAsync(principal);
        await store.TieSessionToRefreshAsync(accessA1, Hash("a1"), CancellationToken.None);

        Assert.True(await store.RotateRefreshAsync(Hash("a1"), Hash("a2"), Now.AddDays(14), Now, CancellationToken.None));
        Guid accessA2 = await SessionAsync(principal);
        await store.TieSessionToRefreshAsync(accessA2, Hash("a2"), CancellationToken.None);

        await store.IssueRefreshAsync(Hash("b1"), "probe", principal, Now.AddDays(14), codeB, CancellationToken.None, resource: Mcp);
        Guid accessB = await SessionAsync(principal);
        await store.TieSessionToRefreshAsync(accessB, Hash("b1"), CancellationToken.None);

        // A session made some other way, and one whose refresh token came from no code, are tied to nothing.
        Guid unrelated = await SessionAsync(principal);
        await store.IssueRefreshAsync(Hash("loose"), "probe", principal, Now.AddDays(14), null, CancellationToken.None, resource: Mcp);
        Guid loose = await SessionAsync(principal);
        await store.TieSessionToRefreshAsync(loose, Hash("loose"), CancellationToken.None);

        // The first refresh token of sign-in A, presented again a minute after it was rotated: both of A's access tokens go.
        Assert.True(await store.RevokeRefreshFamilyOnReuseAsync(Hash("a1"), Now.AddSeconds(60), TimeSpan.FromSeconds(10), CancellationToken.None));
        Assert.True(await RevokedAsync(accessA1));
        Assert.True(await RevokedAsync(accessA2));
        Assert.False(await RevokedAsync(accessB));

        // Sign-in B's code, presented a second time: its access token goes with its refresh token.
        (CodeRedemption replayed, _) = await store.RedeemCodeAsync(codeB, Now, CancellationToken.None);
        Assert.Equal(CodeRedemption.Replayed, replayed);
        Assert.True(await RevokedAsync(accessB));

        Assert.False(await RevokedAsync(unrelated));
        Assert.False(await RevokedAsync(loose));
    }

    private async Task<Guid> SessionAsync(Guid principal)
    {
        Guid id = Guid.NewGuid();

        await using NpgsqlCommand command = DataSource.CreateCommand(
            "insert into session (id, principal_id, token_hash, expires_at, audience) values (@id, @principal, @hash, now() + interval '30 minutes', 'mcp')");
        command.Parameters.AddWithValue("id", id);
        command.Parameters.AddWithValue("principal", principal);
        command.Parameters.AddWithValue("hash", Hash("session-" + id.ToString("N")));
        await command.ExecuteNonQueryAsync();

        return id;
    }

    private async Task<bool> RevokedAsync(Guid session)
    {
        await using NpgsqlCommand command = DataSource.CreateCommand("select revoked_at is not null from session where id = @id");
        command.Parameters.AddWithValue("id", session);

        return await command.ExecuteScalarAsync() is true;
    }

    [Fact]
    public async Task A_metadata_client_is_refreshed_in_place_and_a_registered_app_is_never_overwritten_by_one()
    {
        (PostgresOAuthStore store, _) = await ReadyAsync();
        const string Id = "https://app.example/oauth/client.json";

        Assert.True(await store.RegisterClientAsync(Id, "First", ["https://app.example/cb"], OAuthClientKind.Metadata, limit: 10, CancellationToken.None));
        Assert.True(await store.RegisterClientAsync(Id, "Renamed", ["https://app.example/cb2"], OAuthClientKind.Metadata, limit: 10, CancellationToken.None));

        OAuthApp read = (await store.FindAppAsync(Id, CancellationToken.None))!;
        Assert.Equal("Renamed", read.Title);
        Assert.Equal(["https://app.example/cb2"], read.RedirectUris);
        Assert.NotNull(read.FetchedAt);

        // An id an administrator registered cannot be taken over by a document, nor by a dynamic registration.
        Assert.False(await store.RegisterClientAsync("probe", "Hijack", ["https://evil.example/cb"], OAuthClientKind.Metadata, limit: 10, CancellationToken.None));
        Assert.False(await store.RegisterClientAsync("probe", "Hijack", ["https://evil.example/cb"], OAuthClientKind.Dynamic, limit: 10, CancellationToken.None));
        Assert.Equal(["https://app.example/cb"], (await store.FindAppAsync("probe", CancellationToken.None))!.RedirectUris);
    }

    [Fact]
    public async Task Only_a_metadata_client_may_have_a_web_address_for_an_id()
    {
        (PostgresOAuthStore store, Guid principal) = await ReadyAsync();

        await Assert.ThrowsAsync<PostgresException>(() =>
            store.CreateAppAsync("https://evil.example/client.json", "Evil", ["https://evil.example/cb"], principal, CancellationToken.None));
    }
}
