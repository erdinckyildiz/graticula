using System;
using System.Threading;
using System.Threading.Tasks;
using Graticula.Platform.Catalog;
using Npgsql;
using NpgsqlTypes;

namespace Graticula.Platform.Postgres;

/// <summary>Parcel fabrics in the platform store — ADR-371, migration 161.</summary>
public sealed class PostgresParcelFabricStore : IParcelFabricStore
{
    private readonly NpgsqlDataSource _root;

    private TenantSource _dataSource => TenantDataSources.Route(_root);

    /// <summary>Over the platform store.</summary>
    /// <param name="dataSource">The store.</param>
    public PostgresParcelFabricStore(NpgsqlDataSource dataSource)
    {
        ArgumentNullException.ThrowIfNull(dataSource);
        _root = dataSource;
    }

    /// <inheritdoc/>
    public async Task<ParcelFabricRecord?> FindAsync(Guid serviceId, CancellationToken cancellationToken)
    {
        await using NpgsqlCommand command = _dataSource.CreateCommand(
            "select definition::text, changed_at from parcel_fabric where service_id = @service");
        command.Parameters.AddWithValue("service", serviceId);
        await using NpgsqlDataReader reader = await command.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);
        return await reader.ReadAsync(cancellationToken).ConfigureAwait(false)
            ? new ParcelFabricRecord(serviceId, reader.GetString(0), reader.GetFieldValue<DateTimeOffset>(1)) : null;
    }

    /// <inheritdoc/>
    public async Task SaveAsync(Guid serviceId, string definition, CancellationToken cancellationToken)
    {
        await using NpgsqlCommand command = _dataSource.CreateCommand(
            "insert into parcel_fabric (service_id, definition) values (@service, @definition) "
            + "on conflict (service_id) do update set definition = excluded.definition, changed_at = now()");
        command.Parameters.AddWithValue("service", serviceId);
        command.Parameters.Add(new NpgsqlParameter("definition", NpgsqlDbType.Jsonb) { Value = definition });
        await command.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
    }

    /// <inheritdoc/>
    public async Task DeleteAsync(Guid serviceId, CancellationToken cancellationToken)
    {
        await using NpgsqlCommand command = _dataSource.CreateCommand("delete from parcel_fabric where service_id = @service");
        command.Parameters.AddWithValue("service", serviceId);
        await command.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
    }

    /// <inheritdoc/>
    public async Task<Guid?> StampAsync(Guid serviceId, Guid versionId, CancellationToken cancellationToken)
    {
        await using NpgsqlCommand command = _dataSource.CreateCommand(
            "select stamp from parcel_topology where service_id = @service and version_id = @version");
        command.Parameters.AddWithValue("service", serviceId);
        command.Parameters.AddWithValue("version", versionId);
        return await command.ExecuteScalarAsync(cancellationToken).ConfigureAwait(false) as Guid?;
    }

    /// <inheritdoc/>
    public async Task<ParcelTopologyRecord?> TopologyAsync(Guid serviceId, Guid versionId, CancellationToken cancellationToken)
    {
        await using NpgsqlCommand command = _dataSource.CreateCommand(
            "select body, validated_at, stamp from parcel_topology where service_id = @service and version_id = @version");
        command.Parameters.AddWithValue("service", serviceId);
        command.Parameters.AddWithValue("version", versionId);
        await using NpgsqlDataReader reader = await command.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);
        return await reader.ReadAsync(cancellationToken).ConfigureAwait(false)
            ? new ParcelTopologyRecord(reader.GetFieldValue<byte[]>(0), reader.GetFieldValue<DateTimeOffset>(1), reader.GetGuid(2)) : null;
    }

    /// <inheritdoc/>
    public async Task<bool> SaveTopologyAsync(
        Guid serviceId, Guid versionId, ParcelTopologyRecord record, Guid? from, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(record);
        await using NpgsqlCommand command = _dataSource.CreateCommand(
            "insert into parcel_topology as t (service_id, version_id, body, validated_at, stamp) values (@service, @version, @body, @at, @stamp) "
            + "on conflict (service_id, version_id) do update set body = excluded.body, validated_at = excluded.validated_at, stamp = excluded.stamp "
            + "where @from::uuid is null or t.stamp = @from::uuid");
        command.Parameters.AddWithValue("service", serviceId);
        command.Parameters.AddWithValue("version", versionId);
        command.Parameters.AddWithValue("body", record.Body);
        command.Parameters.AddWithValue("at", record.ValidatedAt.ToUniversalTime());
        command.Parameters.AddWithValue("stamp", record.Stamp);
        command.Parameters.Add(new NpgsqlParameter("from", NpgsqlDbType.Uuid) { Value = (object?)from ?? DBNull.Value });
        return await command.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false) > 0;
    }

    /// <inheritdoc/>
    public async Task DeleteTopologyAsync(Guid serviceId, Guid versionId, CancellationToken cancellationToken)
    {
        await using NpgsqlCommand command = _dataSource.CreateCommand(
            "delete from parcel_topology where service_id = @service and version_id = @version");
        command.Parameters.AddWithValue("service", serviceId);
        command.Parameters.AddWithValue("version", versionId);
        await command.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
    }
}
