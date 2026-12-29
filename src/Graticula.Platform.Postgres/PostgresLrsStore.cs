using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Graticula.Platform.Catalog;
using Npgsql;
using NpgsqlTypes;

namespace Graticula.Platform.Postgres;

/// <summary>Linear referencing systems in the platform store — ADR-378, migration 165.</summary>
public sealed class PostgresLrsStore : ILrsStore
{
    private const string LockColumns = "id, network_id, route, event_layer, user_name, version_id, taken_at, edited";

    private readonly NpgsqlDataSource _root;

    private TenantSource _dataSource => TenantDataSources.Route(_root);

    /// <summary>Over the platform store.</summary>
    /// <param name="dataSource">The store.</param>
    public PostgresLrsStore(NpgsqlDataSource dataSource)
    {
        ArgumentNullException.ThrowIfNull(dataSource);
        _root = dataSource;
    }

    /// <inheritdoc/>
    public Task<LrsRecord?> FindAsync(Guid serviceId, CancellationToken cancellationToken) => ReadAsync(serviceId, "removed_at is null", cancellationToken);

    /// <inheritdoc/>
    public Task<LrsRecord?> RemovedAsync(Guid serviceId, CancellationToken cancellationToken) => ReadAsync(serviceId, "removed_at is not null", cancellationToken);

    private async Task<LrsRecord?> ReadAsync(Guid serviceId, string which, CancellationToken cancellationToken)
    {
        await using NpgsqlCommand command = _dataSource.CreateCommand($"select definition::text, changed_at from lrs where service_id = @service and {which}");
        command.Parameters.AddWithValue("service", serviceId);
        await using NpgsqlDataReader reader = await command.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);
        return await reader.ReadAsync(cancellationToken).ConfigureAwait(false)
            ? new LrsRecord(serviceId, reader.GetString(0), reader.GetFieldValue<DateTimeOffset>(1)) : null;
    }

    /// <inheritdoc/>
    public async Task SaveAsync(Guid serviceId, string definition, CancellationToken cancellationToken)
    {
        await using NpgsqlCommand command = _dataSource.CreateCommand(
            "insert into lrs (service_id, definition) values (@service, @definition) "
            + "on conflict (service_id) do update set definition = excluded.definition, changed_at = now(), removed_at = null");
        command.Parameters.AddWithValue("service", serviceId);
        command.Parameters.Add(new NpgsqlParameter("definition", NpgsqlDbType.Jsonb) { Value = definition });
        await command.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
    }

    /// <inheritdoc/>
    public async Task DeleteAsync(Guid serviceId, CancellationToken cancellationToken)
    {
        await using NpgsqlCommand command = _dataSource.CreateCommand(
            "with gone as (update lrs set removed_at = now() where service_id = @service and removed_at is null returning service_id), "
            + "locks as (delete from lrs_lock where service_id in (select service_id from gone)) "
            + "delete from lrs_habit where service_id in (select service_id from gone)");
        command.Parameters.AddWithValue("service", serviceId);
        await command.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
    }

    /// <inheritdoc/>
    public async Task<IReadOnlyList<LrsLock>> LocksAsync(Guid serviceId, CancellationToken cancellationToken)
    {
        await using NpgsqlCommand command = _dataSource.CreateCommand($"select {LockColumns} from lrs_lock where service_id = @service order by id");
        command.Parameters.AddWithValue("service", serviceId);
        return await ReadAsync(command, cancellationToken).ConfigureAwait(false);
    }

    private static async Task<IReadOnlyList<LrsLock>> ReadAsync(NpgsqlCommand command, CancellationToken cancellationToken)
    {
        List<LrsLock> locks = [];
        await using NpgsqlDataReader reader = await command.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);

        while (await reader.ReadAsync(cancellationToken).ConfigureAwait(false))
        {
            locks.Add(new LrsLock(reader.GetInt64(0), reader.GetInt32(1), reader.GetString(2), reader.GetInt32(3), reader.GetString(4), reader.GetGuid(5),
                reader.GetFieldValue<DateTimeOffset>(6), reader.GetBoolean(7)));
        }

        return locks;
    }

    /// <inheritdoc/>
    public async Task<IReadOnlyList<LrsLock>> AcquireAsync(
        Guid serviceId, IReadOnlyList<LrsLock> wanted, Func<LrsLock, bool> mayTake, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(wanted);
        ArgumentNullException.ThrowIfNull(mayTake);
        await using NpgsqlConnection connection = await _dataSource.OpenConnectionAsync(cancellationToken).ConfigureAwait(false);
        await using NpgsqlTransaction transaction = await connection.BeginTransactionAsync(cancellationToken).ConfigureAwait(false);

        // One at a time for a service: two people who ask for each other's routes in another order would wait for one another.
        await using (NpgsqlCommand alone = new("select 1 from lrs where service_id = @service for update", connection, transaction))
        {
            alone.Parameters.AddWithValue("service", serviceId);
            await alone.ExecuteScalarAsync(cancellationToken).ConfigureAwait(false);
        }

        IReadOnlyList<LrsLock> held;

        await using (NpgsqlCommand there = new($"select {LockColumns} from lrs_lock where service_id = @service", connection, transaction))
        {
            there.Parameters.AddWithValue("service", serviceId);
            held = await ReadAsync(there, cancellationToken).ConfigureAwait(false);
        }

        // The lock of a route covers the events on it, so another person's lock of either stands in the way of the other.
        static bool Same(LrsLock a, LrsLock b) =>
            a.NetworkId == b.NetworkId && a.Route == b.Route && (a.EventLayer == b.EventLayer || a.EventLayer == -1 || b.EventLayer == -1);
        LrsLock[] others = [.. held.Where(h => wanted.Any(w => Same(w, h) && (w.UserName != h.UserName || w.VersionId != h.VersionId)))];
        LrsLock[] refused = [.. others.Where(h => !mayTake(h))];

        if (refused.Length > 0)
        {
            return refused;
        }

        if (others.Length > 0)
        {
            await using NpgsqlCommand gone = new("delete from lrs_lock where service_id = @service and id = any(@ids)", connection, transaction);
            gone.Parameters.AddWithValue("service", serviceId);
            gone.Parameters.AddWithValue("ids", others.Select(o => o.Id).ToArray());
            await gone.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
        }

        foreach (LrsLock one in wanted)
        {
            await using NpgsqlCommand take = new(
                "insert into lrs_lock (service_id, network_id, route, event_layer, user_name, version_id) values (@service, @network, @route, @layer, @user, @version) "
                + "on conflict (service_id, network_id, route, event_layer) do update set user_name = excluded.user_name, version_id = excluded.version_id, "
                + "taken_at = case when lrs_lock.user_name = excluded.user_name and lrs_lock.version_id = excluded.version_id then lrs_lock.taken_at else now() end",
                connection, transaction);
            take.Parameters.AddWithValue("service", serviceId);
            take.Parameters.AddWithValue("network", one.NetworkId);
            take.Parameters.AddWithValue("route", one.Route);
            take.Parameters.AddWithValue("layer", one.EventLayer);
            take.Parameters.AddWithValue("user", one.UserName);
            take.Parameters.AddWithValue("version", one.VersionId);
            await take.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
        }

        await transaction.CommitAsync(cancellationToken).ConfigureAwait(false);
        return [];
    }

    /// <inheritdoc/>
    public async Task ReleaseAsync(Guid serviceId, IReadOnlyCollection<long> ids, CancellationToken cancellationToken)
    {
        await using NpgsqlCommand command = _dataSource.CreateCommand("delete from lrs_lock where service_id = @service and id = any(@ids)");
        command.Parameters.AddWithValue("service", serviceId);
        command.Parameters.AddWithValue("ids", ids.ToArray());
        await command.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
    }

    /// <inheritdoc/>
    public async Task MarkAsync(Guid serviceId, IReadOnlyCollection<long> ids, bool edited, CancellationToken cancellationToken)
    {
        await using NpgsqlCommand command = _dataSource.CreateCommand("update lrs_lock set edited = @edited where service_id = @service and id = any(@ids)");
        command.Parameters.AddWithValue("service", serviceId);
        command.Parameters.AddWithValue("edited", edited);
        command.Parameters.AddWithValue("ids", ids.ToArray());
        await command.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
    }

    /// <inheritdoc/>
    public async Task ReleaseVersionAsync(Guid serviceId, Guid versionId, CancellationToken cancellationToken)
    {
        await using NpgsqlCommand command = _dataSource.CreateCommand("delete from lrs_lock where service_id = @service and version_id = @version");
        command.Parameters.AddWithValue("service", serviceId);
        command.Parameters.AddWithValue("version", versionId);
        await command.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
    }

    /// <inheritdoc/>
    public async Task<LrsHabits?> HabitsAsync(Guid serviceId, string userName, CancellationToken cancellationToken)
    {
        await using NpgsqlCommand command = _dataSource.CreateCommand(
            "select calibration, carto_realign from lrs_habit where service_id = @service and user_name = @user");
        command.Parameters.AddWithValue("service", serviceId);
        command.Parameters.AddWithValue("user", userName);
        await using NpgsqlDataReader reader = await command.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);
        return await reader.ReadAsync(cancellationToken).ConfigureAwait(false) ? new LrsHabits(reader.GetString(0), reader.GetString(1)) : null;
    }

    /// <inheritdoc/>
    public async Task SaveHabitsAsync(Guid serviceId, string userName, LrsHabits habits, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(habits);
        await using NpgsqlCommand command = _dataSource.CreateCommand(
            "insert into lrs_habit (service_id, user_name, calibration, carto_realign) values (@service, @user, @calibration, @carto) "
            + "on conflict (service_id, user_name) do update set calibration = excluded.calibration, carto_realign = excluded.carto_realign");
        command.Parameters.AddWithValue("service", serviceId);
        command.Parameters.AddWithValue("user", userName);
        command.Parameters.AddWithValue("calibration", habits.Calibration);
        command.Parameters.AddWithValue("carto", habits.CartoRealign);
        await command.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
    }
}
