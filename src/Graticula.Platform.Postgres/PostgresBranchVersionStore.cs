using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Graticula.Platform.Catalog;
using Npgsql;
using NpgsqlTypes;

namespace Graticula.Platform.Postgres;

/// <summary>Branch versions and their locks in the platform store — ADR-369, migration 159.</summary>
public sealed class PostgresBranchVersionStore : IBranchVersionStore
{
    private const string Columns =
        "v.id, v.number, v.service_id, v.owner_principal_id, p.name, v.name, v.description, v.access, v.created_at, "
        + "v.modified_at, v.common_at, v.previous_at, v.reconciled_at, v.evaluated_at";

    private readonly NpgsqlDataSource _root;

    private TenantSource _dataSource => TenantDataSources.Route(_root);

    /// <summary>Over the platform store.</summary>
    /// <param name="dataSource">The store.</param>
    public PostgresBranchVersionStore(NpgsqlDataSource dataSource)
    {
        ArgumentNullException.ThrowIfNull(dataSource);
        _root = dataSource;
    }

    /// <inheritdoc/>
    public async Task SetVersionedAsync(Guid serviceId, DateTimeOffset? since, CancellationToken cancellationToken)
    {
        await using NpgsqlConnection connection = await _dataSource.OpenConnectionAsync(cancellationToken).ConfigureAwait(false);
        await using NpgsqlTransaction transaction = await connection.BeginTransactionAsync(cancellationToken).ConfigureAwait(false);

        await using (NpgsqlCommand set = new(
            "update service set branch_versioned_at = @since, updated_at = now() where id = @id", connection, transaction))
        {
            set.Parameters.AddWithValue("id", serviceId);
            set.Parameters.Add(new NpgsqlParameter("since", NpgsqlDbType.TimestampTz) { Value = Moment(since) });
            await set.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
        }

        if (since is null)
        {
            await using NpgsqlCommand forget = new(
                "with l as (delete from branch_version_lock where service_id = @id) delete from branch_version where service_id = @id",
                connection, transaction);
            forget.Parameters.AddWithValue("id", serviceId);
            await forget.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
        }

        await transaction.CommitAsync(cancellationToken).ConfigureAwait(false);
    }

    /// <inheritdoc/>
    public async Task<IReadOnlyList<BranchVersion>> ListAsync(Guid serviceId, CancellationToken cancellationToken)
    {
        await using NpgsqlCommand command = _dataSource.CreateCommand(
            $"select {Columns} from branch_version v join principal p on p.id = v.owner_principal_id where v.service_id = @id "
            + "order by lower(p.name), lower(v.name)");
        command.Parameters.AddWithValue("id", serviceId);
        await using NpgsqlDataReader reader = await command.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);
        List<BranchVersion> all = [];

        while (await reader.ReadAsync(cancellationToken).ConfigureAwait(false))
        {
            DateTimeOffset? At(int column) => reader.IsDBNull(column) ? null : reader.GetFieldValue<DateTimeOffset>(column);
            all.Add(new BranchVersion(
                reader.GetGuid(0), reader.GetInt64(1), reader.GetGuid(2), reader.GetGuid(3), reader.GetString(4), reader.GetString(5),
                reader.GetString(6), reader.GetString(7), At(8)!.Value, At(9)!.Value, At(10)!.Value, At(11), At(12), At(13)));
        }

        return all;
    }

    /// <inheritdoc/>
    public Task<bool> AddAsync(BranchVersion version, CancellationToken cancellationToken) => WriteAsync(
        "insert into branch_version (id, service_id, owner_principal_id, name, description, access, created_at, modified_at, common_at, "
        + "previous_at, reconciled_at, evaluated_at) values (@id, @service, @owner, @name, @description, @access, @created, @modified, "
        + "@common, @previous, @reconciled, @evaluated)", version, cancellationToken);

    /// <inheritdoc/>
    public Task<bool> SaveAsync(BranchVersion version, CancellationToken cancellationToken) => WriteAsync(
        "update branch_version set owner_principal_id = @owner, name = @name, description = @description, access = @access, "
        + "modified_at = @modified, common_at = @common, previous_at = @previous, reconciled_at = @reconciled, evaluated_at = @evaluated "
        + "where id = @id and service_id = @service and @created::timestamptz is not null", version, cancellationToken);

    private async Task<bool> WriteAsync(string sql, BranchVersion version, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(version);
        await using NpgsqlCommand command = _dataSource.CreateCommand(sql);
        command.Parameters.AddWithValue("id", version.Id);
        command.Parameters.AddWithValue("service", version.ServiceId);
        command.Parameters.AddWithValue("owner", version.Owner);
        command.Parameters.AddWithValue("name", version.Name);
        command.Parameters.AddWithValue("description", version.Description);
        command.Parameters.AddWithValue("access", version.Access);
        void At(string name, DateTimeOffset? value) =>
            command.Parameters.Add(new NpgsqlParameter(name, NpgsqlDbType.TimestampTz) { Value = Moment(value) });
        At("created", version.Created);
        At("modified", version.Modified);
        At("common", version.Common);
        At("previous", version.Previous);
        At("reconciled", version.Reconciled);
        At("evaluated", version.Evaluated);

        try
        {
            return await command.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false) == 1;
        }
        catch (PostgresException e) when (e.SqlState == PostgresErrorCodes.UniqueViolation)
        {
            return false;
        }
    }

    /// <inheritdoc/>
    public async Task DeleteAsync(Guid versionId, CancellationToken cancellationToken)
    {
        await using NpgsqlCommand command = _dataSource.CreateCommand(
            "with l as (delete from branch_version_lock where version_id = @id) delete from branch_version where id = @id");
        command.Parameters.AddWithValue("id", versionId);
        await command.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
    }

    /// <inheritdoc/>
    public async Task<IReadOnlyList<BranchLock>> LocksAsync(Guid serviceId, CancellationToken cancellationToken)
    {
        await using NpgsqlConnection connection = await _dataSource.OpenConnectionAsync(cancellationToken).ConfigureAwait(false);
        return await LocksAsync(connection, null, "l.service_id = @id", serviceId, cancellationToken).ConfigureAwait(false);
    }

    private static async Task<List<BranchLock>> LocksAsync(
        NpgsqlConnection connection, NpgsqlTransaction? transaction, string where, Guid id, CancellationToken cancellationToken)
    {
        await using NpgsqlCommand command = new(
            "select l.version_id, l.session_id, l.principal_id, p.name, l.kind = 'write', l.locked_at, l.seconds, l.can_post "
            + $"from branch_version_lock l join principal p on p.id = l.principal_id where {where} order by l.locked_at", connection, transaction);
        command.Parameters.AddWithValue("id", id);
        await using NpgsqlDataReader reader = await command.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);
        List<BranchLock> all = [];

        while (await reader.ReadAsync(cancellationToken).ConfigureAwait(false))
        {
            all.Add(new BranchLock(
                reader.GetGuid(0), reader.GetGuid(1), reader.GetGuid(2), reader.GetString(3), reader.GetBoolean(4),
                reader.GetFieldValue<DateTimeOffset>(5), reader.GetInt32(6), reader.GetBoolean(7)));
        }

        return all;
    }

    /// <inheritdoc/>
    public async Task<BranchLockAnswer> TakeAsync(Guid serviceId, BranchLock asked, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(asked);
        await using NpgsqlConnection connection = await _dataSource.OpenConnectionAsync(cancellationToken).ConfigureAwait(false);
        await using NpgsqlTransaction transaction = await connection.BeginTransactionAsync(cancellationToken).ConfigureAwait(false);

        // Two requests for one version are answered one after the other, so neither decides on what the other is changing.
        await using (NpgsqlCommand queue = new("select pg_advisory_xact_lock(hashtextextended(@v::text, 369))", connection, transaction))
        {
            queue.Parameters.AddWithValue("v", asked.VersionId);
            await queue.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
        }

        List<BranchLock> standing = await LocksAsync(
            connection, transaction, "l.version_id = @id", asked.VersionId, cancellationToken).ConfigureAwait(false);
        BranchLock? own = standing.FirstOrDefault(l => l.Principal == asked.Principal);

        if (standing.FirstOrDefault(l => l != own && l.Stands(asked.At) && (l.CanPost || (asked.Writes && l.Writes))) is { } held)
        {
            return new BranchLockAnswer(held, null);
        }

        // Whoever ran out of time gives way; what they had edited stays, as if they had saved it.
        await using NpgsqlCommand take = new(
            """
            delete from branch_version_lock where version_id = @v and (principal_id = @p
                or locked_at + make_interval(secs => seconds) <= @at);
            insert into branch_version_lock (session_id, service_id, version_id, principal_id, kind, locked_at, seconds, can_post)
            values (@s, @service, @v, @p, @kind, @at, @seconds, @post)
            """, connection, transaction);
        take.Parameters.AddWithValue("v", asked.VersionId);
        take.Parameters.AddWithValue("p", asked.Principal);
        take.Parameters.AddWithValue("at", asked.At.ToUniversalTime());
        take.Parameters.AddWithValue("s", asked.Session);
        take.Parameters.AddWithValue("service", serviceId);
        take.Parameters.AddWithValue("kind", asked.Writes ? "write" : "read");
        take.Parameters.AddWithValue("seconds", asked.Seconds);
        take.Parameters.AddWithValue("post", asked.CanPost);
        await take.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
        await transaction.CommitAsync(cancellationToken).ConfigureAwait(false);
        return new BranchLockAnswer(null, own is not null && own.Session != asked.Session ? own : null);
    }

    /// <inheritdoc/>
    public async Task ModifiedAsync(Guid versionId, DateTimeOffset at, CancellationToken cancellationToken)
    {
        await using NpgsqlCommand command = _dataSource.CreateCommand(
            "update branch_version set modified_at = greatest(modified_at, @at) where id = @id");
        command.Parameters.AddWithValue("id", versionId);
        command.Parameters.AddWithValue("at", at.ToUniversalTime());
        await command.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
    }

    /// <inheritdoc/>
    public async Task TouchAsync(Guid versionId, Guid session, bool writes, bool? canPost, CancellationToken cancellationToken)
    {
        await using NpgsqlCommand command = _dataSource.CreateCommand(
            "update branch_version_lock set locked_at = now(), kind = @kind, can_post = coalesce(@post, can_post) "
            + "where version_id = @v and session_id = @s");
        command.Parameters.AddWithValue("v", versionId);
        command.Parameters.AddWithValue("s", session);
        command.Parameters.AddWithValue("kind", writes ? "write" : "read");
        command.Parameters.Add(new NpgsqlParameter("post", NpgsqlDbType.Boolean) { Value = (object?)canPost ?? DBNull.Value });
        await command.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
    }

    /// <inheritdoc/>
    public async Task<int> ReleaseAsync(Guid versionId, Guid? session, CancellationToken cancellationToken)
    {
        await using NpgsqlCommand command = _dataSource.CreateCommand(
            "delete from branch_version_lock where version_id = @v and (@s::uuid is null or session_id = @s)");
        command.Parameters.AddWithValue("v", versionId);
        command.Parameters.Add(new NpgsqlParameter("s", NpgsqlDbType.Uuid) { Value = (object?)session ?? DBNull.Value });
        return await command.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
    }

    private static object Moment(DateTimeOffset? at) => at is { } value ? value.ToUniversalTime() : DBNull.Value;
}
