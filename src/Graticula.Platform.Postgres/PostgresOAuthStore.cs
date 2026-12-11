using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using Graticula.Platform.Identity;
using Npgsql;
using NpgsqlTypes;

namespace Graticula.Platform.Postgres;

/// <summary>
/// Registered apps, codes and refresh tokens in the platform store — ADR-076, migration 51.
/// </summary>
/// <remarks>
/// <b>A client id is an organisation's own (migration 153, D-642).</b> Every statement here runs as the organisation the
/// request was routed to, so an id names the one app that organisation can see: its own, or a built-in app's, which every
/// organisation reads and no two share an id with another's. A code and a refresh token name the organisation of the app they
/// were issued through in <c>app_tenant_id</c>, which the database fills in; nothing here supplies it.
/// </remarks>
public sealed class PostgresOAuthStore : IOAuthStore
{
    private readonly NpgsqlDataSource _root;

    /// <summary>The tenant's connections where the deployment holds several (ADR-204), otherwise the store's own.</summary>
    private TenantSource _dataSource => TenantDataSources.Route(_root);

    /// <summary>Uses the platform store.</summary>
    /// <param name="dataSource">Its data source.</param>
    public PostgresOAuthStore(NpgsqlDataSource dataSource)
    {
        ArgumentNullException.ThrowIfNull(dataSource);
        _root = dataSource;
    }

    /// <inheritdoc/>
    public async Task<IReadOnlyList<OAuthApp>> ListAppsAsync(CancellationToken cancellationToken)
    {
        await using NpgsqlCommand command = _dataSource.CreateCommand(
            "select client_id, title, redirect_uris, builtin, created_at, kind, fetched_at from oauth_app order by lower(title), client_id");

        await using NpgsqlDataReader reader = await command.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);

        List<OAuthApp> apps = [];

        while (await reader.ReadAsync(cancellationToken).ConfigureAwait(false))
        {
            apps.Add(ReadApp(reader));
        }

        return apps;
    }

    /// <inheritdoc/>
    public async Task<OAuthApp?> FindAppAsync(string clientId, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(clientId);

        await using NpgsqlCommand command = _dataSource.CreateCommand(
            "select client_id, title, redirect_uris, builtin, created_at, kind, fetched_at from oauth_app where client_id = @id");
        command.Parameters.AddWithValue("id", clientId);

        await using NpgsqlDataReader reader = await command.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);

        return await reader.ReadAsync(cancellationToken).ConfigureAwait(false) ? ReadApp(reader) : null;
    }

    /// <inheritdoc/>
    public async Task<bool> CreateAppAsync(
        string clientId, string title, IReadOnlyList<string> redirectUris, Guid createdBy, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(clientId);
        ArgumentNullException.ThrowIfNull(title);
        ArgumentNullException.ThrowIfNull(redirectUris);

        await using NpgsqlCommand command = _dataSource.CreateCommand(
            "insert into oauth_app (client_id, title, redirect_uris, created_by) "
            + "values (@id, @title, @uris, @by) on conflict (tenant_id, client_id) do nothing");

        command.Parameters.AddWithValue("id", clientId);
        command.Parameters.AddWithValue("title", title);
        command.Parameters.AddWithValue("uris", NpgsqlDbType.Array | NpgsqlDbType.Text, redirectUris);
        command.Parameters.AddWithValue("by", createdBy);

        try
        {
            return await command.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false) == 1;
        }
        catch (PostgresException taken) when (taken.SqlState == PostgresErrorCodes.UniqueViolation)
        {
            // The id is a built-in app's (migration 153): it is every organisation's, so no organisation may register it.
            return false;
        }
    }

    /// <inheritdoc/>
    /// <remarks>
    /// <b>One statement, so two registrations racing for the last place cannot both take it.</b> The clean-up before it
    /// removes only a client that never had a code issued and is a day old: an unused registration is what an
    /// unauthenticated endpoint accumulates, and a client somebody signed in through is never swept.
    /// </remarks>
    public async Task<bool> RegisterClientAsync(
        string clientId,
        string title,
        IReadOnlyList<string> redirectUris,
        OAuthClientKind kind,
        int limit,
        CancellationToken cancellationToken,
        string? address = null,
        int perAddressLimit = 0)
    {
        ArgumentNullException.ThrowIfNull(clientId);
        ArgumentNullException.ThrowIfNull(title);
        ArgumentNullException.ThrowIfNull(redirectUris);

        if (kind == OAuthClientKind.Registered)
        {
            throw new ArgumentOutOfRangeException(nameof(kind), "An administrator's registration is CreateAppAsync.");
        }

        string name = KindName(kind);

        await using NpgsqlConnection connection = await _dataSource.OpenConnectionAsync(cancellationToken).ConfigureAwait(false);

        await using (NpgsqlCommand sweep = new(
            """
            delete from oauth_app a
            where a.kind = @kind and a.created_at < now() - interval '1 hour'
              and not exists (select 1 from oauth_code c where c.app_tenant_id = a.tenant_id and c.client_id = a.client_id and c.expires_at > now() - interval '1 day')
              and not exists (select 1 from oauth_refresh r where r.app_tenant_id = a.tenant_id and r.client_id = a.client_id and r.revoked_at is null and r.expires_at > now())
            """,
            connection))
        {
            sweep.Parameters.AddWithValue("kind", name);
            await sweep.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
        }

        await using NpgsqlCommand command = new(
            """
            insert into oauth_app (client_id, title, redirect_uris, kind, fetched_at, registered_from)
            select @id, @title, @uris, @kind, case when @kind = 'metadata' then now() end, @address
            where ((select count(*) from oauth_app where kind = @kind) < @limit
                   and (@address is null or @perAddress <= 0
                        or (select count(*) from oauth_app where kind = @kind and registered_from = @address) < @perAddress))
               or exists (select 1 from oauth_app where client_id = @id and kind = @kind)
            on conflict (tenant_id, client_id) do update
               set title = excluded.title, redirect_uris = excluded.redirect_uris, fetched_at = excluded.fetched_at
               where oauth_app.kind = 'metadata' and excluded.kind = 'metadata'
            """,
            connection);

        command.Parameters.AddWithValue("id", clientId);
        command.Parameters.AddWithValue("title", title);
        command.Parameters.AddWithValue("uris", NpgsqlDbType.Array | NpgsqlDbType.Text, redirectUris);
        command.Parameters.AddWithValue("kind", name);
        command.Parameters.AddWithValue("limit", limit);
        command.Parameters.Add(new NpgsqlParameter("address", NpgsqlDbType.Text) { Value = (object?)address ?? DBNull.Value });
        command.Parameters.AddWithValue("perAddress", perAddressLimit);

        try
        {
            return await command.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false) == 1;
        }
        catch (PostgresException taken) when (taken.SqlState == PostgresErrorCodes.UniqueViolation)
        {
            // The id is a built-in app's (migration 153).
            return false;
        }
    }

    private static string KindName(OAuthClientKind kind) => kind switch
    {
        OAuthClientKind.Dynamic => "dynamic",
        OAuthClientKind.Metadata => "metadata",
        _ => "registered",
    };

    /// <inheritdoc/>
    public async Task<bool> DeleteAppAsync(string clientId, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(clientId);

        // Codes and refresh tokens go with it through `on delete cascade`; access tokens are
        // sessions and live out their own short lifetime (ADR-076 §5).
        await using NpgsqlCommand command = _dataSource.CreateCommand("delete from oauth_app where client_id = @id");
        command.Parameters.AddWithValue("id", clientId);

        return await command.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false) == 1;
    }

    /// <inheritdoc/>
    public async Task IssueCodeAsync(
        byte[] codeHash,
        string clientId,
        Guid principalId,
        string redirectUri,
        string? challenge,
        string? challengeMethod,
        DateTimeOffset expiresAt,
        CancellationToken cancellationToken,
        string? resource = null)
    {
        await using NpgsqlCommand command = _dataSource.CreateCommand(
            "insert into oauth_code (code_hash, client_id, principal_id, redirect_uri, challenge, challenge_method, expires_at, resource) "
            + "values (@hash, @client, @principal, @redirect, @challenge, @method, @expires, @resource)");

        command.Parameters.AddWithValue("resource", (object?)resource ?? DBNull.Value);

        command.Parameters.AddWithValue("hash", codeHash);
        command.Parameters.AddWithValue("client", clientId);
        command.Parameters.AddWithValue("principal", principalId);
        command.Parameters.AddWithValue("redirect", redirectUri);
        command.Parameters.AddWithValue("challenge", (object?)challenge ?? DBNull.Value);
        command.Parameters.AddWithValue("method", (object?)challengeMethod ?? DBNull.Value);
        command.Parameters.AddWithValue("expires", expiresAt);

        await command.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
    }

    /// <inheritdoc/>
    /// <remarks>
    /// <b>One statement decides first use, so two exchanges racing for one code cannot both win.</b>
    /// The update succeeds for exactly one of them; the other finds the row already used and is
    /// treated as the replay it is — which revokes what the winner was issued, because a code that
    /// two parties hold has leaked and neither can be trusted with a long-lived token.
    /// </remarks>
    public async Task<(CodeRedemption Outcome, OAuthCode? Code)> RedeemCodeAsync(
        byte[] codeHash, DateTimeOffset now, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(codeHash);

        await using NpgsqlConnection connection = await _dataSource.OpenConnectionAsync(cancellationToken).ConfigureAwait(false);

        await using (NpgsqlCommand redeem = new(
            """
            update oauth_code c set used_at = @now
            from principal p
            where c.code_hash = @hash and c.used_at is null and c.expires_at > @now and p.id = c.principal_id
            returning c.client_id, c.redirect_uri, c.challenge, c.challenge_method,
                      p.id, p.kind, p.name, p.display_name, p.disabled_at, c.resource
            """,
            connection))
        {
            redeem.Parameters.AddWithValue("hash", codeHash);
            redeem.Parameters.AddWithValue("now", now);

            await using NpgsqlDataReader reader = await redeem.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);

            if (await reader.ReadAsync(cancellationToken).ConfigureAwait(false))
            {
                Principal? principal = reader.IsDBNull(8)
                    ? new Principal(
                        reader.GetGuid(4),
                        reader.GetString(5) == "service" ? PrincipalKind.Service : PrincipalKind.User,
                        reader.GetString(6),
                        reader.IsDBNull(7) ? null : reader.GetString(7),
                        isDisabled: false)
                    : null;

                return (CodeRedemption.Redeemed, new OAuthCode(
                    reader.GetString(0),
                    principal,
                    reader.GetString(1),
                    reader.IsDBNull(2) ? null : reader.GetString(2),
                    reader.IsDBNull(3) ? null : reader.GetString(3),
                    reader.IsDBNull(9) ? null : reader.GetString(9)));
            }
        }

        await using NpgsqlCommand used = new(
            """
            with was as (select 1 from oauth_code where code_hash = @hash and used_at is not null),
            refreshes as (
                update oauth_refresh set revoked_at = coalesce(revoked_at, @now)
                where from_code_hash = @hash and exists (select 1 from was)
                returning 1
            )
            -- And the access tokens the sign-in was given, which are sessions tied to the same code (D-645).
            update session set revoked_at = coalesce(revoked_at, @now)
            where oauth_code_hash = @hash and revoked_at is null and exists (select 1 from was)
            """,
            connection);

        used.Parameters.AddWithValue("hash", codeHash);
        used.Parameters.AddWithValue("now", now);
        await used.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);

        await using NpgsqlCommand known = new(
            "select used_at is not null from oauth_code where code_hash = @hash", connection);
        known.Parameters.AddWithValue("hash", codeHash);

        return await known.ExecuteScalarAsync(cancellationToken).ConfigureAwait(false) is true
            ? (CodeRedemption.Replayed, null)
            : (CodeRedemption.Unknown, null);
    }

    /// <inheritdoc/>
    public async Task IssueRefreshAsync(
        byte[] tokenHash,
        string clientId,
        Guid principalId,
        DateTimeOffset expiresAt,
        byte[]? fromCodeHash,
        CancellationToken cancellationToken,
        string? resource = null)
    {
        await using NpgsqlCommand command = _dataSource.CreateCommand(
            "insert into oauth_refresh (token_hash, client_id, principal_id, expires_at, from_code_hash, resource) "
            + "values (@hash, @client, @principal, @expires, @code, @resource)");

        command.Parameters.AddWithValue("resource", (object?)resource ?? DBNull.Value);

        command.Parameters.AddWithValue("hash", tokenHash);
        command.Parameters.AddWithValue("client", clientId);
        command.Parameters.AddWithValue("principal", principalId);
        command.Parameters.AddWithValue("expires", expiresAt);
        command.Parameters.AddWithValue("code", NpgsqlDbType.Bytea, (object?)fromCodeHash ?? DBNull.Value);

        await command.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
    }

    /// <inheritdoc/>
    public async Task<(string ClientId, Principal Principal, DateTimeOffset ExpiresAt, string? Resource)?> FindRefreshAsync(
        byte[] tokenHash, DateTimeOffset now, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(tokenHash);

        // Every reason to refuse in the where clause, as the session lookup does: unknown, expired,
        // revoked and a disabled account are one answer.
        await using NpgsqlCommand command = _dataSource.CreateCommand(
            """
            select r.client_id, r.expires_at, p.id, p.kind, p.name, p.display_name, r.resource
            from oauth_refresh r
            join principal p on p.id = r.principal_id
            where r.token_hash = @hash and r.revoked_at is null and r.expires_at > @now and p.disabled_at is null
            """);

        command.Parameters.AddWithValue("hash", tokenHash);
        command.Parameters.AddWithValue("now", now);

        await using NpgsqlDataReader reader = await command.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);

        if (!await reader.ReadAsync(cancellationToken).ConfigureAwait(false))
        {
            return null;
        }

        return (
            reader.GetString(0),
            new Principal(
                reader.GetGuid(2),
                reader.GetString(3) == "service" ? PrincipalKind.Service : PrincipalKind.User,
                reader.GetString(4),
                reader.IsDBNull(5) ? null : reader.GetString(5),
                isDisabled: false),
            reader.GetFieldValue<DateTimeOffset>(1),
            reader.IsDBNull(6) ? null : reader.GetString(6));
    }

    /// <inheritdoc/>
    public async Task<bool> RevokeRefreshFamilyOnReuseAsync(
        byte[] tokenHash, DateTimeOffset now, TimeSpan grace, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(tokenHash);

        // One statement: the sign-in is found once, and its refresh tokens and its access tokens go together (D-645).
        await using NpgsqlCommand command = _dataSource.CreateCommand(
            """
            with family as (
                select from_code_hash as code from oauth_refresh
                where token_hash = @hash and resource is not null and revoked_at is not null
                  and revoked_at <= @before and expires_at > @now and from_code_hash is not null
            ),
            refreshes as (
                update oauth_refresh set revoked_at = @now
                where revoked_at is null and from_code_hash = (select code from family)
                returning 1
            ),
            sessions as (
                update session set revoked_at = @now
                where revoked_at is null and oauth_code_hash = (select code from family)
                returning 1
            )
            select (select count(*) from refreshes) + (select count(*) from sessions)
            """);

        command.Parameters.AddWithValue("hash", NpgsqlDbType.Bytea, tokenHash);
        command.Parameters.AddWithValue("now", now);
        command.Parameters.AddWithValue("before", now - grace);

        return await command.ExecuteScalarAsync(cancellationToken).ConfigureAwait(false) is long revoked && revoked > 0;
    }

    /// <inheritdoc/>
    public async Task TieSessionToRefreshAsync(Guid sessionId, byte[] refreshHash, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(refreshHash);

        await using NpgsqlCommand command = _dataSource.CreateCommand(
            """
            update session set oauth_code_hash = r.from_code_hash
            from oauth_refresh r
            where session.id = @id and r.token_hash = @refresh and r.from_code_hash is not null
            """);

        command.Parameters.AddWithValue("id", sessionId);
        command.Parameters.AddWithValue("refresh", NpgsqlDbType.Bytea, refreshHash);

        await command.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
    }

    /// <inheritdoc/>
    public async Task RevokeRefreshAsync(byte[] tokenHash, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(tokenHash);

        await using NpgsqlCommand command = _dataSource.CreateCommand(
            "update oauth_refresh set revoked_at = coalesce(revoked_at, now()) where token_hash = @hash");
        command.Parameters.AddWithValue("hash", tokenHash);

        await command.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
    }

    /// <inheritdoc/>
    /// <remarks>
    /// <b>One statement, so two requests presenting the same token cannot both be answered.</b> The update takes the old row only
    /// while it is live and unrevoked; whichever request gets there second finds nothing to take.
    /// </remarks>
    public async Task<bool> RotateRefreshAsync(
        byte[] oldHash, byte[] newHash, DateTimeOffset newExpiresAt, DateTimeOffset now, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(oldHash);
        ArgumentNullException.ThrowIfNull(newHash);

        await using NpgsqlCommand command = _dataSource.CreateCommand(
            """
            with taken as (
                update oauth_refresh r set revoked_at = @now
                from principal p
                where r.token_hash = @old and r.revoked_at is null and r.expires_at > @now
                  and p.id = r.principal_id and p.disabled_at is null
                returning r.client_id, r.principal_id, r.from_code_hash, r.resource
            )
            insert into oauth_refresh (token_hash, client_id, principal_id, expires_at, from_code_hash, resource)
            select @new, client_id, principal_id, @expires, from_code_hash, resource from taken
            """);

        command.Parameters.AddWithValue("old", NpgsqlDbType.Bytea, oldHash);
        command.Parameters.AddWithValue("new", NpgsqlDbType.Bytea, newHash);
        command.Parameters.AddWithValue("expires", newExpiresAt);
        command.Parameters.AddWithValue("now", now);

        return await command.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false) == 1;
    }

    private static OAuthApp ReadApp(NpgsqlDataReader reader) =>
        new(
            reader.GetString(0),
            reader.GetString(1),
            reader.GetFieldValue<string[]>(2),
            reader.GetBoolean(3),
            reader.GetFieldValue<DateTimeOffset>(4),
            reader.GetString(5) switch
            {
                "dynamic" => OAuthClientKind.Dynamic,
                "metadata" => OAuthClientKind.Metadata,
                _ => OAuthClientKind.Registered,
            },
            reader.IsDBNull(6) ? null : reader.GetFieldValue<DateTimeOffset>(6));
}
