using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using Graticula.Platform.Catalog;
using Npgsql;
using NpgsqlTypes;

namespace Graticula.Platform.Postgres;

/// <summary>Utility and trace networks in the platform store — ADR-370, migration 160.</summary>
public sealed class PostgresUtilityNetworkStore : IUtilityNetworkStore
{
    private readonly NpgsqlDataSource _root;

    private TenantSource _dataSource => TenantDataSources.Route(_root);

    /// <summary>Over the platform store.</summary>
    /// <param name="dataSource">The store.</param>
    public PostgresUtilityNetworkStore(NpgsqlDataSource dataSource)
    {
        ArgumentNullException.ThrowIfNull(dataSource);
        _root = dataSource;
    }

    /// <inheritdoc/>
    public async Task<UtilityNetworkRecord?> FindAsync(Guid serviceId, CancellationToken cancellationToken)
    {
        await using NpgsqlCommand command = _dataSource.CreateCommand(
            "select definition::text, changed_at from utility_network where service_id = @service");
        command.Parameters.AddWithValue("service", serviceId);
        await using NpgsqlDataReader reader = await command.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);
        return await reader.ReadAsync(cancellationToken).ConfigureAwait(false)
            ? new UtilityNetworkRecord(serviceId, reader.GetString(0), reader.GetFieldValue<DateTimeOffset>(1)) : null;
    }

    /// <inheritdoc/>
    public async Task SaveAsync(Guid serviceId, string definition, CancellationToken cancellationToken)
    {
        await using NpgsqlCommand command = _dataSource.CreateCommand(
            "insert into utility_network (service_id, definition) values (@service, @definition) "
            + "on conflict (service_id) do update set definition = excluded.definition, changed_at = now()");
        command.Parameters.AddWithValue("service", serviceId);
        command.Parameters.Add(new NpgsqlParameter("definition", NpgsqlDbType.Jsonb) { Value = definition });
        await command.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
    }

    /// <inheritdoc/>
    public Task DeleteAsync(Guid serviceId, CancellationToken cancellationToken) =>
        RunAsync("delete from utility_network where service_id = @service", cancellationToken, ("service", serviceId));

    /// <inheritdoc/>
    public async Task<Guid?> StampAsync(Guid serviceId, Guid versionId, CancellationToken cancellationToken)
    {
        await using NpgsqlCommand command = _dataSource.CreateCommand(
            "select stamp from utility_topology where service_id = @service and version_id = @version");
        command.Parameters.AddWithValue("service", serviceId);
        command.Parameters.AddWithValue("version", versionId);
        return await command.ExecuteScalarAsync(cancellationToken).ConfigureAwait(false) as Guid?;
    }

    /// <inheritdoc/>
    public async Task<UtilityTopologyRecord?> TopologyAsync(Guid serviceId, Guid versionId, CancellationToken cancellationToken)
    {
        await using NpgsqlCommand command = _dataSource.CreateCommand(
            "select body, built_at, stamp, errors::text from utility_topology where service_id = @service and version_id = @version");
        command.Parameters.AddWithValue("service", serviceId);
        command.Parameters.AddWithValue("version", versionId);
        await using NpgsqlDataReader reader = await command.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);
        return await reader.ReadAsync(cancellationToken).ConfigureAwait(false)
            ? new UtilityTopologyRecord(
                reader.GetFieldValue<byte[]>(0), reader.GetFieldValue<DateTimeOffset>(1), reader.GetGuid(2),
                reader.IsDBNull(3) ? null : reader.GetString(3))
            : null;
    }

    /// <inheritdoc/>
    public async Task<bool> SaveTopologyAsync(
        Guid serviceId, Guid versionId, UtilityTopologyRecord record, Guid? from, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(record);

        // The version that has no topology of its own yet is written from the default's, so a missing row is no conflict.
        await using NpgsqlCommand command = _dataSource.CreateCommand(
            "insert into utility_topology as t (service_id, version_id, body, built_at, stamp, errors) "
            + "values (@service, @version, @body, @built, @stamp, @errors) "
            + "on conflict (service_id, version_id) do update set body = excluded.body, built_at = excluded.built_at, "
            + "stamp = excluded.stamp, errors = excluded.errors where @from::uuid is null or t.stamp = @from::uuid");
        command.Parameters.AddWithValue("service", serviceId);
        command.Parameters.AddWithValue("version", versionId);
        command.Parameters.AddWithValue("body", record.Body);
        command.Parameters.AddWithValue("built", record.BuiltAt.ToUniversalTime());
        command.Parameters.AddWithValue("stamp", record.Stamp);
        command.Parameters.Add(new NpgsqlParameter("errors", NpgsqlDbType.Jsonb) { Value = (object?)record.Errors ?? DBNull.Value });
        command.Parameters.Add(new NpgsqlParameter("from", NpgsqlDbType.Uuid) { Value = (object?)from ?? DBNull.Value });
        return await command.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false) > 0;
    }

    /// <inheritdoc/>
    public Task DeleteTopologyAsync(Guid serviceId, Guid? versionId, CancellationToken cancellationToken) => versionId is { } version
        ? RunAsync("delete from utility_topology where service_id = @service and version_id = @version", cancellationToken,
            ("service", serviceId), ("version", version))
        : RunAsync("delete from utility_topology where service_id = @service", cancellationToken, ("service", serviceId));

    /// <inheritdoc/>
    public async Task NoteAsync(Guid serviceId, Guid versionId, UtilityMoment moment, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(moment);
        await using NpgsqlCommand command = _dataSource.CreateCommand(
            "insert into utility_moment (service_id, version_id, moment, at, milliseconds) values (@service, @version, @moment, @at, @ms) "
            + "on conflict (service_id, version_id, moment) do update set at = excluded.at, milliseconds = excluded.milliseconds "
            + "where excluded.moment <> 'initialEnableTopology'");
        command.Parameters.AddWithValue("service", serviceId);
        command.Parameters.AddWithValue("version", versionId);
        command.Parameters.AddWithValue("moment", moment.Moment);
        command.Parameters.AddWithValue("at", moment.At.ToUniversalTime());
        command.Parameters.AddWithValue("ms", moment.Milliseconds);
        await command.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
    }

    /// <inheritdoc/>
    public async Task<IReadOnlyList<UtilityMoment>> MomentsAsync(Guid serviceId, Guid versionId, CancellationToken cancellationToken)
    {
        await using NpgsqlCommand command = _dataSource.CreateCommand(
            "select moment, at, milliseconds from utility_moment where service_id = @service and version_id = @version order by at desc, moment");
        command.Parameters.AddWithValue("service", serviceId);
        command.Parameters.AddWithValue("version", versionId);
        await using NpgsqlDataReader reader = await command.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);
        List<UtilityMoment> all = [];

        while (await reader.ReadAsync(cancellationToken).ConfigureAwait(false))
        {
            all.Add(new UtilityMoment(reader.GetString(0), reader.GetFieldValue<DateTimeOffset>(1), reader.GetInt64(2)));
        }

        return all;
    }

    /// <inheritdoc/>
    public async Task<IReadOnlyList<TraceConfigurationRecord>> ConfigurationsAsync(Guid serviceId, CancellationToken cancellationToken)
    {
        await using NpgsqlCommand command = _dataSource.CreateCommand(
            "select id, name, description, trace_type, configuration::text, result_types::text, starting_points, tags, creator, created_at "
            + "from trace_configuration where service_id = @service order by lower(name)");
        command.Parameters.AddWithValue("service", serviceId);
        await using NpgsqlDataReader reader = await command.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);
        List<TraceConfigurationRecord> all = [];

        while (await reader.ReadAsync(cancellationToken).ConfigureAwait(false))
        {
            all.Add(new TraceConfigurationRecord(
                reader.GetGuid(0), reader.GetString(1), reader.GetString(2), reader.GetString(3), reader.GetString(4),
                reader.IsDBNull(5) ? null : reader.GetString(5), reader.GetString(6), reader.GetFieldValue<string[]>(7), reader.GetString(8),
                reader.GetFieldValue<DateTimeOffset>(9)));
        }

        return all;
    }

    /// <inheritdoc/>
    public async Task<bool> SaveConfigurationAsync(Guid serviceId, TraceConfigurationRecord record, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(record);
        await using NpgsqlCommand command = _dataSource.CreateCommand(
            "insert into trace_configuration (id, service_id, name, description, trace_type, configuration, result_types, starting_points, tags, "
            + "creator, created_at) values (@id, @service, @name, @description, @type, @configuration, @results, @starts, @tags, @creator, @created) "
            + "on conflict (id) do update set name = excluded.name, description = excluded.description, trace_type = excluded.trace_type, "
            + "configuration = excluded.configuration, result_types = excluded.result_types, starting_points = excluded.starting_points, "
            + "tags = excluded.tags where trace_configuration.service_id = excluded.service_id");
        command.Parameters.AddWithValue("id", record.Id);
        command.Parameters.AddWithValue("service", serviceId);
        command.Parameters.AddWithValue("name", record.Name);
        command.Parameters.AddWithValue("description", record.Description);
        command.Parameters.AddWithValue("type", record.TraceType);
        command.Parameters.Add(new NpgsqlParameter("configuration", NpgsqlDbType.Jsonb) { Value = record.Configuration });
        command.Parameters.Add(new NpgsqlParameter("results", NpgsqlDbType.Jsonb) { Value = (object?)record.ResultTypes ?? DBNull.Value });
        command.Parameters.AddWithValue("starts", record.StartingPoints);
        command.Parameters.AddWithValue("tags", (string[])[.. record.Tags]);
        command.Parameters.AddWithValue("creator", record.Creator);
        command.Parameters.AddWithValue("created", record.Created.ToUniversalTime());

        try
        {
            return await command.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false) > 0;
        }
        catch (PostgresException taken) when (taken.SqlState == PostgresErrorCodes.UniqueViolation)
        {
            return false;
        }
    }

    /// <inheritdoc/>
    public async Task<int> DeleteConfigurationsAsync(Guid serviceId, IReadOnlyList<Guid> ids, CancellationToken cancellationToken)
    {
        await using NpgsqlCommand command = _dataSource.CreateCommand(
            "delete from trace_configuration where service_id = @service and id = any(@ids)");
        command.Parameters.AddWithValue("service", serviceId);
        command.Parameters.AddWithValue("ids", (Guid[])[.. ids]);
        return await command.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
    }

    private async Task RunAsync(string sql, CancellationToken cancellationToken, params (string Name, Guid Value)[] parameters)
    {
        await using NpgsqlCommand command = _dataSource.CreateCommand(sql);

        foreach ((string name, Guid value) in parameters)
        {
            command.Parameters.AddWithValue(name, value);
        }

        await command.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
    }
}
