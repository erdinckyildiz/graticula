using System;
using System.Data;
using System.Threading;
using System.Threading.Tasks;
using Graticula.Platform.Identity;
using Npgsql;
using NpgsqlTypes;

namespace Graticula.Platform.Postgres;

/// <summary><see cref="ISetupStore"/> over the platform store.</summary>
public sealed class PostgresSetupStore : ISetupStore
{
    private readonly NpgsqlDataSource _root;

    /// <summary>The tenant's connections where the deployment holds several (ADR-204), otherwise the store's own.</summary>
    private TenantSource _dataSource => TenantDataSources.Route(_root);

    /// <summary>Creates the store.</summary>
    /// <param name="dataSource">The platform store pool.</param>
    public PostgresSetupStore(NpgsqlDataSource dataSource)
    {
        ArgumentNullException.ThrowIfNull(dataSource);

        _root = dataSource;
    }

    /// <inheritdoc/>
    public async Task<bool> HasUsableTokenAsync(
        DateTimeOffset now, CancellationToken cancellationToken)
    {
        await using NpgsqlCommand command = _dataSource.CreateCommand(
            "select exists (select 1 from setup_token where used_at is null and expires_at > @now)");
        command.Parameters.AddWithValue("now", NpgsqlDbType.TimestampTz, now);

        return (bool)(await command.ExecuteScalarAsync(cancellationToken).ConfigureAwait(false))!;
    }

    /// <inheritdoc/>
    public async Task<string> IssueAsync(
        DateTimeOffset expiresAt, CancellationToken cancellationToken)
    {
        string token = SessionToken.Generate();

        await using NpgsqlCommand command = _dataSource.CreateCommand(
            "insert into setup_token (id, token_hash, expires_at) values (@id, @hash, @expires)");
        command.Parameters.AddWithValue("id", Guid.NewGuid());
        command.Parameters.AddWithValue("hash", NpgsqlDbType.Bytea, SessionToken.HashOf(token));
        command.Parameters.AddWithValue("expires", NpgsqlDbType.TimestampTz, expiresAt);

        await command.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
        return token;
    }

    /// <inheritdoc/>
    public async Task<Principal?> RedeemAsync(
        string token,
        string name,
        string? displayName,
        PasswordHash password,
        string role,
        DateTimeOffset now,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(token);
        ArgumentException.ThrowIfNullOrWhiteSpace(name);
        ArgumentException.ThrowIfNullOrWhiteSpace(role);

        await using NpgsqlConnection connection =
            await _dataSource.OpenConnectionAsync(cancellationToken).ConfigureAwait(false);
        await using NpgsqlTransaction transaction = await connection
            .BeginTransactionAsync(IsolationLevel.ReadCommitted, cancellationToken)
            .ConfigureAwait(false);

        // The conditional update IS the single-use guarantee. `used_at is null`
        // in the where clause means the second concurrent redemption updates
        // zero rows and gets null back, with no window between checking and
        // acting. Read-then-write here would let two requests each see an unused
        // token and each create an administrator.
        //
        // <b>One at a time, and the first spends every other token.</b> Two machines started in the same second may each have
        // issued one (ADR-396): the second would go on making administrators for an hour after the site was set up.
        await using (NpgsqlCommand alone = new("lock table setup_token in share row exclusive mode", connection, transaction))
        {
            await alone.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
        }

        int claimed;
        await using (NpgsqlCommand claim = new(
            """
            update setup_token set used_at = @now
            where token_hash = @hash and used_at is null and expires_at > @now
            """,
            connection,
            transaction))
        {
            claim.Parameters.AddWithValue("hash", NpgsqlDbType.Bytea, SessionToken.HashOf(token));
            claim.Parameters.AddWithValue("now", NpgsqlDbType.TimestampTz, now);

            claimed = await claim.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
        }

        if (claimed == 0)
        {
            await transaction.RollbackAsync(cancellationToken).ConfigureAwait(false);
            return null;
        }

        await using (NpgsqlCommand others = new("update setup_token set used_at = @now where used_at is null", connection, transaction))
        {
            others.Parameters.AddWithValue("now", NpgsqlDbType.TimestampTz, now);

            await others.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
        }

        Guid id = Guid.NewGuid();

        await using (NpgsqlCommand principal = new(
            // ADR-204 §5d: the first account administers the system as well as the default organisation.
            "insert into principal (id, kind, name, display_name, system_admin) values (@id, 'user', @name, @display, true)",
            connection,
            transaction))
        {
            principal.Parameters.AddWithValue("id", id);
            principal.Parameters.AddWithValue("name", name);
            principal.Parameters.Add(new NpgsqlParameter("display", NpgsqlDbType.Text)
            {
                Value = (object?)displayName ?? DBNull.Value,
            });

            await principal.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
        }

        await using (NpgsqlCommand credential = new(
            """
            insert into local_credential (principal_id, algorithm, parameters, password_hash)
            values (@principal, @algorithm, @parameters::jsonb, @hash)
            """,
            connection,
            transaction))
        {
            credential.Parameters.AddWithValue("principal", id);
            credential.Parameters.AddWithValue("algorithm", password.Algorithm);
            credential.Parameters.AddWithValue("parameters", password.Parameters);
            credential.Parameters.AddWithValue("hash", NpgsqlDbType.Bytea, password.Hash);

            await credential.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
        }

        // ADR-018 §4. In the same transaction as the principal, because an
        // administrator without the grant is an account that can do nothing on a
        // server with no other account able to grant it anything.
        await using (NpgsqlCommand grant = new(
            """
            insert into principal_role (principal_id, role_name) values (@principal, @role)
            """,
            connection,
            transaction))
        {
            grant.Parameters.AddWithValue("principal", id);
            grant.Parameters.AddWithValue("role", role);

            await grant.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
        }

        // Committed together: the token is spent if and only if the
        // administrator exists, with the role that makes them one. A failure
        // anywhere above — a duplicate name, a dropped connection — rolls the
        // token back to unused, which is the recoverable direction. Spending it
        // without creating anybody, or creating somebody without the grant,
        // would each leave a server nobody can ever administer.
        await transaction.CommitAsync(cancellationToken).ConfigureAwait(false);

        return new Principal(id, PrincipalKind.User, name, displayName, isDisabled: false);
    }
}
