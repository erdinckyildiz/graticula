using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using Graticula.Platform.Catalog;
using Graticula.Platform.Identity;
using Npgsql;
using NpgsqlTypes;

namespace Graticula.Platform.Postgres;

/// <summary>
/// Network analysis services in the platform store — ADR-322, migration 149: the item, and the layer and mapping in
/// <c>network_service</c> beside it.
/// </summary>
public sealed class PostgresNetworkServiceStore : INetworkServiceStore
{
    private const string Columns =
        "replace(i.id::text, '-', ''), n.name, i.title, i.owner_principal_id, p.name, i.sharing, n.layer_id, n.mapping::text, "
        + "n.created_at, coalesce((select array_agg(gm.group_id) from item_group gm where gm.item_id = i.id), '{}'::uuid[])";

    private const string From =
        "from item i join network_service n on n.item_id = i.id join principal p on p.id = i.owner_principal_id "
        + "where i.kind = 'network service'";

    private readonly NpgsqlDataSource _root;

    private TenantSource _dataSource => TenantDataSources.Route(_root);

    /// <summary>Over the platform store.</summary>
    /// <param name="dataSource">The store.</param>
    public PostgresNetworkServiceStore(NpgsqlDataSource dataSource)
    {
        ArgumentNullException.ThrowIfNull(dataSource);
        _root = dataSource;
    }

    /// <inheritdoc/>
    public async Task<IReadOnlyList<NetworkService>> ListAsync(CancellationToken cancellationToken)
    {
        await using NpgsqlCommand command = _dataSource.CreateCommand($"select {Columns} {From} order by lower(n.name)");
        await using NpgsqlDataReader reader = await command.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);
        List<NetworkService> found = [];

        while (await reader.ReadAsync(cancellationToken).ConfigureAwait(false))
        {
            found.Add(Read(reader));
        }

        return found;
    }

    /// <inheritdoc/>
    public async Task<NetworkService?> FindByNameAsync(string name, CancellationToken cancellationToken)
    {
        await using NpgsqlCommand command = _dataSource.CreateCommand($"select {Columns} {From} and lower(n.name) = lower(@name)");
        command.Parameters.AddWithValue("name", name);
        await using NpgsqlDataReader reader = await command.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);
        return await reader.ReadAsync(cancellationToken).ConfigureAwait(false) ? Read(reader) : null;
    }

    /// <inheritdoc/>
    public async Task<NetworkService> CreateAsync(
        string name, string title, Guid owner, Guid layerId, string mapping, CancellationToken cancellationToken)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(name);
        ArgumentException.ThrowIfNullOrWhiteSpace(title);
        ArgumentException.ThrowIfNullOrWhiteSpace(mapping);

        // ADR-322 §5.3: private to start, as every published item here is.
        await using NpgsqlCommand command = _dataSource.CreateCommand(
            "with made as (insert into item (id, kind, title, owner_principal_id, sharing) "
            + "values (@id, 'network service', @title, @owner, 'private') returning id) "
            + "insert into network_service (item_id, name, layer_id, mapping) select id, @name, @layer, @mapping from made");

        command.Parameters.AddWithValue("id", Guid.NewGuid());
        command.Parameters.AddWithValue("title", title);
        command.Parameters.AddWithValue("owner", owner);
        command.Parameters.AddWithValue("name", name);
        command.Parameters.AddWithValue("layer", layerId);
        command.Parameters.AddWithValue("mapping", NpgsqlDbType.Jsonb, mapping);
        await command.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);

        return (await FindByNameAsync(name, cancellationToken).ConfigureAwait(false))!;
    }

    /// <inheritdoc/>
    public async Task<bool> ShareAsync(string id, SharingScope sharing, CancellationToken cancellationToken)
    {
        if (!WebMaps.IsId(id))
        {
            return false;
        }

        await using NpgsqlCommand command = _dataSource.CreateCommand(
            "update item set sharing = @sharing where id = @id::uuid and kind = 'network service'");
        command.Parameters.AddWithValue("id", id);
        command.Parameters.AddWithValue("sharing", PostgresAdminCatalog.Wire(sharing));
        return await command.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false) == 1;
    }

    private static NetworkService Read(NpgsqlDataReader reader) => new(
        reader.GetString(0),
        reader.GetString(1),
        reader.GetString(2),
        reader.GetGuid(3),
        reader.GetString(4),
        PostgresAdminCatalog.Parse(reader.GetString(5)),
        reader.GetGuid(6),
        reader.GetString(7),
        reader.GetFieldValue<DateTimeOffset>(8),
        reader.GetFieldValue<Guid[]>(9));
}
