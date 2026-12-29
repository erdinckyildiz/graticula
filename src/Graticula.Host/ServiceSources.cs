using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using Graticula.Platform.Admin;
using Graticula.Platform.Catalog;
using Graticula.Platform.Identity;
using Graticula.Platform.Postgres;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.DependencyInjection;

namespace Graticula.Host;

/// <summary>
/// Which data source, which table and which file each service reads, and which registered source a described connection
/// is — ADR-394.
/// </summary>
/// <remarks>
/// <para>
/// <b>Worked out when it is asked for, and stored nowhere.</b> The catalogue already holds each layer's source, schema and
/// table, so the answer is a reading of it and cannot be behind it. ArcGIS keeps a file it has to be told to build again.
/// </para>
/// <para>
/// <b>No connection leaves.</b> A source is named by the path the data-items listing gives it
/// (<c>/enterpriseDatabases/&lt;name&gt;</c>), never by its host, user or password.
/// </para>
/// </remarks>
internal static class ServiceSources
{
    /// <summary>A registered source as an ArcGIS data store.</summary>
    /// <param name="Id">Its id, 32 digits.</param>
    /// <param name="Path">Where the data-items listing has it.</param>
    /// <param name="Type"><c>egdb</c>, <c>folder</c> or <c>cloudStore</c>.</param>
    /// <param name="Purpose"><c>managed</c> for the store hosted data is in, <c>registered</c> otherwise.</param>
    internal sealed record Store(string Id, string Path, string Type, string Purpose);

    /// <summary>One table or file a service reads.</summary>
    internal sealed record Dataset(string Id, string Name, string Type, string Store, bool ByReference);

    /// <summary>One layer or table, and what it reads: two datasets for a joined view.</summary>
    internal sealed record Layer(string Id, string Name, string Type, IReadOnlyList<string> Datasets);

    /// <summary>What one service reads.</summary>
    internal sealed record Reading(IReadOnlyList<Store> Stores, IReadOnlyList<Dataset> Datasets, IReadOnlyList<Layer> Layers);

    private static readonly Store Imagery = new("imagery", "/rasterStores/imagery", "rasterStore", "managed");

    /// <summary>The sources by name, as data stores.</summary>
    internal static async Task<IReadOnlyDictionary<string, Store>> StoresAsync(IAdminCatalog catalog, CancellationToken cancellation) =>
        (await catalog.ListDataSourcesAsync(cancellation).ConfigureAwait(false))
            .ToDictionary(s => s.Name, StoreOf, StringComparer.Ordinal);

    /// <summary>One source as a data store.</summary>
    internal static Store StoreOf(RegisteredDataSource source)
    {
        (string root, string type) = source.Kind switch
        {
            DataSourceKinds.GeoParquet or DataSourceKinds.DuckDb => ("fileShares", "folder"),
            DataSourceKinds.GeoParquetRemote => ("cloudStores", "cloudStore"),
            _ => ("enterpriseDatabases", "egdb"),
        };
        return new Store(source.Id.ToString("N"), $"/{root}/{source.Name}", type,
            string.Equals(source.Name, PostgresAdminCatalog.DatastoreName, StringComparison.Ordinal) ? "managed" : "registered");
    }

    /// <summary>What a feature service reads. <paramref name="joined"/> finds the service a joined view takes its fields from.</summary>
    internal static Reading Of(PublishedService service, IReadOnlyDictionary<string, Store> stores, Func<Guid, PublishedService?> joined)
    {
        List<Store> used = [];
        List<Dataset> datasets = [];
        List<Layer> layers = [];

        string? DatasetOf(PublishedLayer layer)
        {
            if (!stores.TryGetValue(layer.DataSourceName, out Store? store))
            {
                return null;
            }

            if (!used.Contains(store))
            {
                used.Add(store);
            }

            string name = layer.Definition.SchemaName is { Length: > 0 } schema ? $"{schema}.{layer.Definition.TableName}" : layer.Definition.TableName;
            Dataset? known = datasets.Find(d => d.Store == store.Id && string.Equals(d.Name, name, StringComparison.Ordinal));

            if (known is null)
            {
                known = new Dataset(
                    datasets.Count.ToString(CultureInfo.InvariantCulture), name,
                    layer.Definition.GeometryColumn is null ? "esriDTTable" : "esriDTFeatureClass", store.Id, !layer.Definition.IsHosted);
                datasets.Add(known);
            }

            return known.Id;
        }

        foreach (PublishedLayer layer in service.LayersAndTables)
        {
            List<string> reads = [];

            if (DatasetOf(layer) is { } own)
            {
                reads.Add(own);
            }

            if (layer.Join is { } join && service.Joins is { } other
                && joined(other)?.LayersAndTables.FirstOrDefault(l => l.LayerIndex == join.Layer) is { } beside
                && DatasetOf(beside) is { } second && !reads.Contains(second))
            {
                reads.Add(second);
            }

            layers.Add(new Layer(
                layer.LayerIndex.ToString(CultureInfo.InvariantCulture), layer.Title ?? layer.Definition.Name,
                layer.Definition.GeometryColumn is null ? "Table" : "Feature Layer", reads));
        }

        return new Reading(used, datasets, layers);
    }

    /// <summary>What an image service reads: its files, by name and not by where they lie on the server.</summary>
    internal static Reading Of(PublishedCoverage coverage)
    {
        string name = System.IO.Path.GetFileName(coverage.Path.TrimEnd('/', '\\'));
        return new Reading([Imagery], [new Dataset("0", name, "esriDTRasterDataset", Imagery.Id, false)],
            [new Layer("0", coverage.Name, "Raster Layer", ["0"])]);
    }

    /// <summary>The service-level <c>datastores</c> resource, and what the task answers beside the service's name.</summary>
    internal static object[] Stores(Reading reading) =>
        [.. reading.Stores.Select(s => new { id = s.Id, path = s.Path, type = s.Type, purpose = s.Purpose })];

    /// <summary>The datasets of either answer.</summary>
    internal static object[] Datasets(Reading reading) =>
        [.. reading.Datasets.Select(d => new { id = d.Id, datasetName = d.Name, datasetType = d.Type, datastoreID = d.Store, byRef = d.ByReference })];

    /// <summary>
    /// The layers of either answer. <c>datasetID</c> and <c>byRef</c> are what a client of a release before 12.2 reads, and are
    /// said beside <c>datasetIDs</c> rather than only when <c>keepDeprecatedProperties</c> asks.
    /// </summary>
    internal static object[] Layers(Reading reading) =>
        [.. reading.Layers.Select(l => new
        {
            id = l.Id,
            name = l.Name,
            type = l.Type,
            datasetIDs = l.Datasets,
            datasetID = l.Datasets.Count > 0 ? l.Datasets[0] : null,
            byRef = l.Datasets.Count > 0 && reading.Datasets.First(d => d.Id == l.Datasets[0]).ByReference,
        })];

    /// <summary>Every service with the sources it reads, a line a layer and dataset — the relationship file.</summary>
    internal static async Task<string> FileAsync(HttpContext context, CancellationToken cancellation)
    {
        IAdminCatalog admin = context.RequestServices.GetRequiredService<IAdminCatalog>();
        IReadOnlyDictionary<string, Store> stores = await StoresAsync(admin, cancellation).ConfigureAwait(false);
        IReadOnlyList<PublishedService> services =
            (await context.RequestServices.GetRequiredService<CatalogFallback>().ListServicesAsync(cancellation).ConfigureAwait(false)).Services ?? [];
        ILookup<Guid, PublishedService> byId = services.ToLookup(s => s.Id);
        StringBuilder file = new("\uFEFFfolder,service,type,layerId,layer,datasetName,datasetType,byRef,datastoreId,datastorePath,datastoreType,datastorePurpose\r\n");

        void Write(string? folder, string service, string type, Reading reading)
        {
            foreach (Layer layer in reading.Layers)
            {
                foreach (string id in layer.Datasets)
                {
                    Dataset dataset = reading.Datasets.First(d => d.Id == id);
                    Store store = reading.Stores.First(s => s.Id == dataset.Store);
                    file.AppendJoin(',', new[]
                    {
                        folder ?? string.Empty, service, type, layer.Id, layer.Name, dataset.Name, dataset.Type,
                        dataset.ByReference ? "true" : "false", store.Id, store.Path, store.Type, store.Purpose,
                    }.Select(Cell)).Append("\r\n");
                }
            }
        }

        foreach (PublishedService service in services.OrderBy(s => s.Folder ?? string.Empty, StringComparer.Ordinal).ThenBy(s => s.Name, StringComparer.Ordinal))
        {
            Write(service.Folder, service.Name, service.Kind, Of(service, stores, id => byId[id].FirstOrDefault()));
        }

        foreach (PublishedCoverage coverage in await context.RequestServices.GetRequiredService<ICoverageCatalog>().ListAsync(cancellation).ConfigureAwait(false))
        {
            Write(coverage.Folder, coverage.ServiceName, "ImageServer", Of(coverage));
        }

        return file.ToString();
    }

    /// <summary>One cell: quoted where it must be, and never a formula in the spreadsheet that opens it.</summary>
    internal static string Cell(string value)
    {
        string safe = value.Length > 0 && value[0] is '=' or '+' or '-' or '@' or '\t' ? "'" + value : value;
        return safe.AsSpan().IndexOfAny(",\"\r\n") >= 0 ? "\"" + safe.Replace("\"", "\"\"", StringComparison.Ordinal) + "\"" : safe;
    }

    // ------------------------------------------------------------------ which registered source a connection is

    /// <summary>Where a connection goes, whichever way it was written.</summary>
    internal sealed record Place(string Client, string Address, int? Port, string Database, string? User);

    /// <summary>
    /// The registered sources a described data store is: <c>{"path", "type", "info"}</c> — ADR-394 §5.4. A connection to the same
    /// database as the same user is <c>exact</c>; the same database as another user, or a folder above or below, <c>partial</c>.
    /// </summary>
    /// <returns>The matches, exact first, or the sentence that refuses what was sent.</returns>
    internal static async Task<(IReadOnlyList<(Guid Id, bool Exact)>? Matches, string? Why)> FindAsync(
        IAdminCatalog catalog, string? sent, CancellationToken cancellation)
    {
        if (string.IsNullOrWhiteSpace(sent))
        {
            return (null, "Send the data store to look for as JSON: {\"path\": …, \"type\": …, \"info\": {\"connectionString\": …}}.");
        }

        string? path = null;
        string? connection = null;

        try
        {
            using JsonDocument document = JsonDocument.Parse(sent);

            if (document.RootElement.ValueKind != JsonValueKind.Object)
            {
                return (null, "The data store to look for is a JSON object: {\"path\", \"type\", \"info\"}.");
            }

            path = Text(document.RootElement, "path");

            if (document.RootElement.TryGetProperty("info", out JsonElement info) && info.ValueKind == JsonValueKind.Object)
            {
                connection = Text(info, "connectionString");
                path = Text(info, "path") ?? Text(info, "hostName") ?? path;

                if (info.TryGetProperty("connectionString", out JsonElement held) && held.ValueKind == JsonValueKind.Object)
                {
                    path = Text(held, "path") ?? path;
                }
            }
        }
        catch (JsonException)
        {
            return (null, "The data store to look for is not JSON.");
        }

        Place? asked = connection is null ? null : Read(connection);

        if (asked is null && string.IsNullOrWhiteSpace(path))
        {
            return (null, "The data store to look for names neither a path nor a database connection (info.connectionString with a SERVER or an INSTANCE, and a DATABASE).");
        }

        IReadOnlyDictionary<Guid, string> publishers = catalog is PostgresAdminCatalog postgres
            ? await postgres.PublisherAddressesAsync(cancellation).ConfigureAwait(false)
            : new Dictionary<Guid, string>();
        List<(Guid, bool)> matches = [];

        foreach (RegisteredDataSource source in await catalog.ListDataSourcesAsync(cancellation).ConfigureAwait(false))
        {
            if (asked is null && string.Equals(StoreOf(source).Path, path!.TrimEnd('/'), StringComparison.OrdinalIgnoreCase))
            {
                matches.Add((source.Id, true));
                continue;
            }

            string? stored;

            try
            {
                stored = await catalog.ConnectionStringOfAsync(source.Id, cancellation).ConfigureAwait(false);
            }
            catch (CryptographicException)
            {
                continue; // Sealed with another key: nobody here can say where it goes.
            }

            bool? exact = stored is not { Length: > 0 } ? null
                : asked is not null ? Same(asked, stored, publishers.GetValueOrDefault(source.Id))
                : SamePlace(path!, stored);

            if (exact is { } said)
            {
                matches.Add((source.Id, said));
            }
        }

        return ([.. matches.OrderByDescending(m => m.Item2)], null);
    }

    /// <summary>The documented <c>{"matches": [{"itemId", "matchType"}]}</c>.</summary>
    internal static object Answer(IReadOnlyList<(Guid Id, bool Exact)> matches) => new
    {
        matches = matches.Select(m => new { itemId = m.Id.ToString("N"), matchType = m.Exact ? "exact" : "partial" }).ToArray(),
    };

    /// <summary>
    /// Reads an ArcGIS connection string of any database this server reads: <c>SERVER</c>, <c>INSTANCE=sde:&lt;client&gt;:&lt;address&gt;</c>,
    /// <c>DB_CONNECTION_PROPERTIES</c>, <c>DATABASE</c>, <c>USER</c>.
    /// </summary>
    internal static Place? Read(string connection)
    {
        Dictionary<string, string> parts = new(StringComparer.OrdinalIgnoreCase);

        foreach (string part in connection.Split(';', StringSplitOptions.RemoveEmptyEntries))
        {
            int at = part.IndexOf('=', StringComparison.Ordinal);

            if (at > 0)
            {
                parts[part[..at].Trim()] = part[(at + 1)..].Trim().Trim('"');
            }
        }

        string[] instance = parts.GetValueOrDefault("INSTANCE", string.Empty).Split(':', 3);
        bool direct = instance.Length == 3 && instance[0].Equals("sde", StringComparison.OrdinalIgnoreCase);
        string client = (parts.GetValueOrDefault("DBCLIENT") ?? (direct ? instance[1] : string.Empty)).ToLowerInvariant();
        client = client switch
        {
            "postgresql" or "postgres" => "postgresql",
            "sqlserver" => "sqlserver",
            _ when client.StartsWith("oracle", StringComparison.Ordinal) => "oracle",
            _ => client,
        };

        string address = parts.GetValueOrDefault("DB_CONNECTION_PROPERTIES")
            ?? (direct ? instance[2] : null)
            ?? parts.GetValueOrDefault("SERVER", string.Empty);
        string database = parts.GetValueOrDefault("DATABASE", string.Empty);

        // Oracle's easy connect names its service in the address: host:1521/service.
        if (client == "oracle" && address.Split('/', 2) is [var before, { Length: > 0 } service])
        {
            address = before;
            database = service;
        }

        return client.Length == 0 || address.Length == 0 || database.Length == 0
            ? null
            : Dialled(client, address, database, parts.GetValueOrDefault("USER"));
    }

    private static Place Dialled(string client, string address, string database, string? user)
    {
        int cut = address.LastIndexOfAny([',', ':']);
        return cut > 0 && int.TryParse(address[(cut + 1)..].Trim(), NumberStyles.None, CultureInfo.InvariantCulture, out int port)
            ? new Place(client, address[..cut].Trim(), port, database, user)
            : new Place(client, address.Trim(), null, database, user);
    }

    /// <summary>Whether a described connection is the stored one: true the same user, false another user, null another database.</summary>
    internal static bool? Same(Place asked, string stored, string? publisher)
    {
        Place? held = null;

        if (SqlLocators.Is(stored))
        {
            SqlLocators.Fields sql = SqlLocators.FieldsOf(stored);
            held = new Place(sql.Kind, sql.Host, sql.Port, sql.Database, sql.User);
        }
        else if (!GeoParquetLocator.Is(stored) && !GeoParquetLocator.IsAttached(stored) && !GeoParquetLocator.IsRemote(stored)
            && ArcGisConnection.FromNpgsql(stored) is { } npgsql)
        {
            // Pro's own address for the database, where it reaches it at another one (ADR-299 §5c), and this server's.
            if (publisher is { Length: > 0 } && Agree(asked, new Place("postgresql", npgsql.At(publisher).Host, npgsql.At(publisher).Port, npgsql.Database, npgsql.User)) is { } there)
            {
                return there;
            }

            held = new Place("postgresql", npgsql.Host, npgsql.Port, npgsql.Database, npgsql.User);
        }

        return held is null ? null : Agree(asked, held);
    }

    private static bool? Agree(Place a, Place b)
    {
        int usual = b.Client switch { "postgresql" => 5432, "oracle" => 1521, "mysql" => 3306, _ => 1433 };
        bool same = string.Equals(a.Client, b.Client, StringComparison.Ordinal)
            && string.Equals(a.Address, b.Address, StringComparison.OrdinalIgnoreCase)
            && (a.Port ?? usual) == (b.Port ?? usual)
            // PostgreSQL's database names keep their case; the others' do not.
            && string.Equals(a.Database, b.Database, b.Client == "postgresql" ? StringComparison.Ordinal : StringComparison.OrdinalIgnoreCase);
        return !same ? null : a.User is { Length: > 0 } && string.Equals(a.User, b.User, StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>Whether a path is a registered folder or location: the same, one above or below it, or neither.</summary>
    internal static bool? SamePlace(string path, string stored)
    {
        string? held = GeoParquetLocator.IsRemote(stored) ? RemoteGeoParquetLocations.Parse(stored).Location
            : GeoParquetLocator.IsAttached(stored) ? GeoParquetSources.ParseAttached(stored).File
            : GeoParquetLocator.Is(stored) ? GeoParquetLocator.FolderOf(stored)
            : null;

        if (held is null)
        {
            return null;
        }

        static string Plain(string value) => value.Replace('\\', '/').TrimEnd('/');
        string asked = Plain(path);
        string have = Plain(held);

        // Whether the server's file system keeps case is the server's; a location on the web does.
        StringComparison rule = OperatingSystem.IsWindows() && !GeoParquetLocator.IsRemote(stored) ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal;
        return asked.Length == 0 ? null
            : string.Equals(asked, have, rule) ? true
            : have.StartsWith(asked + "/", rule) || asked.StartsWith(have + "/", rule) ? false
            : null;
    }

    private static string? Text(JsonElement from, string name) =>
        from.TryGetProperty(name, out JsonElement value) && value.ValueKind == JsonValueKind.String && value.GetString() is { Length: > 0 } text
            ? text
            : null;
}
