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
        + "where i.kind = 'document'";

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

        // ADR-322 §5.3: private to start, as every published item here is. D-511: the item is a document of the kind
        // `networkservice`, so every item surface — Content, search, content/items, sharing, the recycle bin — has it as it
        // has a stream service or a locator; its content is its definition, and its url the NAServer's path.
        byte[] definition = System.Text.Encoding.UTF8.GetBytes(
            $"{{\"name\":{System.Text.Json.JsonSerializer.Serialize(name)},\"layer\":\"{layerId:N}\",\"mapping\":{mapping}}}");

        await using NpgsqlCommand command = _dataSource.CreateCommand(
            "with made as (insert into item (id, kind, title, owner_principal_id, sharing) "
            + "values (@id, 'document', @title, @owner, 'private') returning id), "
            + "doc as (insert into document (item_id, file_name, kind, size, content, url) "
            + "select id, @file, @kind, @size, @content, @url from made) "
            + "insert into network_service (item_id, name, layer_id, mapping) select id, @name, @layer, @mapping from made");

        command.Parameters.AddWithValue("file", name + ".json");
        command.Parameters.AddWithValue("kind", Documents.NetworkServiceKind.Name);
        command.Parameters.AddWithValue("size", (long)definition.Length);
        command.Parameters.AddWithValue("content", definition);
        command.Parameters.AddWithValue("url", ServicePath(name));
        command.Parameters.AddWithValue("id", Guid.NewGuid());
        command.Parameters.AddWithValue("title", title);
        command.Parameters.AddWithValue("owner", owner);
        command.Parameters.AddWithValue("name", name);
        command.Parameters.AddWithValue("layer", layerId);
        command.Parameters.AddWithValue("mapping", NpgsqlDbType.Jsonb, mapping);
        await command.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);

        return (await FindByNameAsync(name, cancellationToken).ConfigureAwait(false))!;
    }

    /// <summary>
    /// The NAServer's path, origin-relative, kept as the document's url: every item surface prefixes the origin it was
    /// asked through.
    /// </summary>
    /// <param name="name">The service name.</param>
    /// <returns>The path.</returns>
    public static string ServicePath(string name) => $"/rest/services/Network/{name}/NAServer";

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
