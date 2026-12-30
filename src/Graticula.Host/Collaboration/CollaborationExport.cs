using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Threading;
using System.Threading.Tasks;
using Graticula.Api.ArcGis;
using Graticula.Host.Mcp;

namespace Graticula.Host.Collaboration;

/// <summary>
/// Reads the group's items and packs one for the other side — ADR-372 §5.5. The package is a zip: <c>package.json</c>, the
/// item's content, thumbnail and resources, and for a layer sent as a copy each layer's definition, rows and attachments.
/// </summary>
/// <remarks>
/// <b>A tracked service sends what changed; another sends its rows whole when they changed.</b> <c>extractChanges</c> needs
/// the service to keep its history (ADR-311), which only its owner turns on, so a service without it is read again when its
/// data's own date moved and the receiving side writes only the rows that differ.
/// </remarks>
internal sealed class CollaborationExport(CollaborationCaller caller)
{
    /// <summary>Rows in one file of the package, and in one edit on the other side.</summary>
    public const int Page = 500;

    private static readonly string[] ItemFields =
        ["title", "snippet", "description", "tags", "accessInformation", "licenseInfo", "typeKeywords", "extent", "type", "url"];

    /// <summary>What a layer's document says of its making; the rest is worked out again by the server that has the copy.</summary>
    private static readonly string[] LayerFields =
        ["id", "name", "type", "geometryType", "hasZ", "hasM", "fields", "minScale", "maxScale", "relationships", "timeInfo",
         "globalIdField", "objectIdField", "editFieldsInfo", "sourceSpatialReference", "hasAttachments", "description",
         "orientedImageryInfo"];

    /// <summary>Hashes a document, whatever order its reader wrote it in.</summary>
    internal static string Hash(JsonNode? node) =>
        Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(node?.ToJsonString() ?? string.Empty)))[..32];

    /// <summary>Every item of a group, as its members' search answers it.</summary>
    public async Task<List<JsonObject>> GroupItemsAsync(Guid group, CancellationToken cancellation)
    {
        List<JsonObject> items = [];

        for (int start = 1; start > 0;)
        {
            JsonObject page = await caller.GetAsync(
                $"/sharing/rest/content/groups/{group:N}/search", cancellation, ("num", "100"),
                ("start", start.ToString(CultureInfo.InvariantCulture))).ConfigureAwait(false);
            items.AddRange(CollabJson.Objects(page, "results").Concat(CollabJson.Objects(page, "items")).Select(i => CollabJson.Copy(i)));
            int next = (int)CollabJson.Number(page, "nextStart", -1);
            start = next > start ? next : -1;
        }

        // A hosted layer is listed twice, as its feature and its tile service. The other side's copy has both faces of its
        // own, and its reference reaches both, so the tile face goes with the feature one.
        HashSet<string> features = new(StringComparer.OrdinalIgnoreCase);

        foreach (JsonObject item in items)
        {
            if (CollabJson.Text(item, "type") == "Feature Service" && caller.HostedService(CollabJson.Text(item, "url")) is { } service)
            {
                features.Add($"{service.Folder}/{service.Name}");
            }
        }

        items.RemoveAll(i => CollabJson.Text(i, "type") == "Vector Tile Service"
            && caller.HostedService(CollabJson.Text(i, "url")) is { } service && features.Contains($"{service.Folder}/{service.Name}"));
        return items;
    }

    /// <summary>Whether an item is a feature service this server serves, and so can be a copy.</summary>
    public bool IsHostedLayer(JsonObject item) =>
        CollabJson.Text(item, "type") == "Feature Service" && caller.HostedService(CollabJson.Text(item, "url")) is not null;

    /// <summary>The service's layers and tables, sublayers and all.</summary>
    public async Task<(JsonObject Service, List<JsonObject> Layers)> ServiceAsync(string path, CancellationToken cancellation)
    {
        JsonObject service = await caller.GetAsync(path, cancellation).ConfigureAwait(false);
        JsonObject all = await caller.GetAsync(path + "/layers", cancellation).ConfigureAwait(false);

        // Group layers and the layers a network or a parcel fabric adds over the service draw nothing of their own.
        return (service, [.. CollabJson.Objects(all, "layers").Concat(CollabJson.Objects(all, "tables"))
            .Where(l => CollabJson.Text(l, "type") is "Feature Layer" or FeatureServerMetadataWriter.OrientedImageryLayerType or "Table").Select(l => CollabJson.Copy(l))]);
    }

    /// <summary>
    /// What an item is like now: a stamp of everything but its rows, and one of its rows. A receiver that has both has the
    /// item.
    /// </summary>
    public async Task<(string Stamp, string DataStamp)> StampAsync(JsonObject item, CancellationToken cancellation)
    {
        JsonObject said = [];

        foreach (string name in ItemFields)
        {
            said[name] = item[name]?.DeepClone();
        }

        said["modified"] = item["modified"]?.DeepClone();

        if (!IsHostedLayer(item))
        {
            return (Hash(said), string.Empty);
        }

        (JsonObject service, List<JsonObject> layers) =
            await ServiceAsync(caller.HostedService(CollabJson.Text(item, "url"))!.Value.Path, cancellation).ConfigureAwait(false);
        JsonArray data = [];

        foreach (JsonObject layer in layers)
        {
            JsonObject info = CollabJson.Object(layer, "editingInfo");
            data.Add(new JsonObject { ["id"] = layer["id"]?.DeepClone(), ["at"] = (info["dataLastEditDate"] ?? info["lastEditDate"])?.DeepClone() });
            said[$"schema{layer["id"]}"] = info["schemaLastEditDate"]?.DeepClone();
        }

        // The date of a service's item moves with its rows, which have a stamp of their own.
        said.Remove("modified");
        said["extent"] = null;
        said["capabilities"] = service["capabilities"]?.DeepClone();
        said["definition"] = Hash(new JsonArray([.. layers.Select(l => (JsonNode)Definition(l))]));
        return (Hash(said), Hash(data));
    }

    private static JsonObject Definition(JsonObject layer)
    {
        JsonObject kept = [];

        foreach (string name in LayerFields)
        {
            if (layer[name] is { } value)
            {
                kept[name] = value.DeepClone();
            }
        }

        // The document's defaults and the address of its pictures, which changes twice a day, are not the layer's.
        if (kept["orientedImageryInfo"] is { } imagery)
        {
            kept["orientedImageryInfo"] = new JsonObject { ["orientedImageryProperties"] = Catalog.OrientedImageryProperties.Said(imagery) };
        }

        // When a time extent moves the rows moved, not the layer.
        (kept["timeInfo"] as JsonObject)?.Remove("timeExtent");
        kept["drawingInfo"] = CollabJson.Object(layer, "drawingInfo").DeepClone();
        return kept;
    }

    /// <summary>Whether a service says what changed since a generation.</summary>
    internal static bool Tracks(JsonObject service) =>
        (CollabJson.Text(service, "capabilities") ?? string.Empty).Split(',', StringSplitOptions.TrimEntries).Contains("ChangeTracking");

    /// <summary>Each layer's generation now, or empty for a service that keeps none.</summary>
    internal static JsonObject Generations(JsonObject answer)
    {
        JsonObject kept = [];

        foreach (JsonObject layer in CollabJson.Objects(answer["changeTrackingInfo"] ?? answer, "layerServerGens"))
        {
            kept[CollabJson.Number(layer, "id", -1).ToString(CultureInfo.InvariantCulture)] = CollabJson.Number(layer, "serverGen", 0);
        }

        return kept;
    }

    /// <summary>Packs an item.</summary>
    /// <param name="file">The zip to write.</param>
    /// <param name="item">The item, as the group's search answered it.</param>
    /// <param name="form"><c>item</c>, <c>copy</c> or <c>reference</c>.</param>
    /// <param name="twoWay">Whether the copy carries edits both ways.</param>
    /// <param name="since">What the receiver has: <c>dataStamp</c> and <c>gens</c>; empty for nothing.</param>
    /// <param name="address">For a reference, the address its readers use.</param>
    /// <param name="beside">What else the package says of itself: the workspace, where the item first came from.</param>
    /// <param name="cancellation">Cancellation.</param>
    /// <returns>The package's own description, as written into it.</returns>
    public async Task<JsonObject> PackAsync(
        string file, JsonObject item, string form, bool twoWay, JsonObject since, string? address, JsonObject beside, CancellationToken cancellation)
    {
        string id = CollabJson.Text(item, "id")!;
        string url = CollabJson.Text(item, "url") ?? string.Empty;
        (string stamp, string dataStamp) = await StampAsync(item, cancellation).ConfigureAwait(false);
        JsonObject package = new()
        {
            ["format"] = 1,
            ["id"] = id,
            ["form"] = form,
            ["twoWay"] = twoWay,
            ["stamp"] = stamp,
            ["dataStamp"] = dataStamp,
            ["url"] = url,
            ["address"] = address,
        };

        foreach ((string name, JsonNode? value) in beside)
        {
            package[name] = value?.DeepClone();
        }

        JsonObject described = [];

        foreach (string name in ItemFields)
        {
            described[name] = item[name]?.DeepClone();
        }

        package["item"] = described;

        await using FileStream to = File.Create(file);
        using ZipArchive zip = new(to, ZipArchiveMode.Create);

        if (await caller.MaybeAsync($"/sharing/rest/content/items/{id}/info/thumbnail/thumbnail.png", cancellation).ConfigureAwait(false) is { } picture
            && picture.ContentType?.StartsWith("image/", StringComparison.Ordinal) == true)
        {
            await WriteAsync(zip, "thumbnail", picture.Body, cancellation).ConfigureAwait(false);
            package["thumbnail"] = picture.ContentType;
        }

        if (form == "copy")
        {
            await PackServiceAsync(zip, package, caller.HostedService(url)!.Value, since, cancellation).ConfigureAwait(false);
        }
        else if (form == "item")
        {
            await PackContentAsync(zip, package, id, cancellation).ConfigureAwait(false);
        }

        await WriteAsync(zip, "package.json", Encoding.UTF8.GetBytes(package.ToJsonString()), cancellation).ConfigureAwait(false);
        return package;
    }

    private static async Task WriteAsync(ZipArchive zip, string name, byte[] bytes, CancellationToken cancellation)
    {
        await using Stream entry = zip.CreateEntry(name, CompressionLevel.Fastest).Open();
        await entry.WriteAsync(bytes, cancellation).ConfigureAwait(false);
    }

    private async Task PackContentAsync(ZipArchive zip, JsonObject package, string id, CancellationToken cancellation)
    {
        if (await caller.MaybeAsync($"/sharing/rest/content/items/{id}/data", cancellation).ConfigureAwait(false) is { } content)
        {
            await WriteAsync(zip, "data", content.Body, cancellation).ConfigureAwait(false);
            package["data"] = content.ContentType;
        }

        JsonArray resources = [];

        for (int start = 1; start > 0;)
        {
            if (await caller.MaybeAsync(
                    $"/sharing/rest/content/items/{id}/resources", cancellation, ("f", "json"), ("num", "100"),
                    ("start", start.ToString(CultureInfo.InvariantCulture))).ConfigureAwait(false) is not { Json: JsonObject page })
            {
                break;
            }

            foreach (JsonObject one in CollabJson.Objects(page, "resources"))
            {
                if (CollabJson.Text(one, "resource") is not { } path
                    || await caller.MaybeAsync(
                        $"/sharing/rest/content/items/{id}/resources/{string.Join('/', path.Split('/').Select(Uri.EscapeDataString))}", cancellation)
                        .ConfigureAwait(false) is not { } bytes)
                {
                    continue;
                }

                string entry = $"resources/{resources.Count}";
                await WriteAsync(zip, entry, bytes.Body, cancellation).ConfigureAwait(false);
                resources.Add(new JsonObject
                {
                    ["path"] = path, ["entry"] = entry, ["type"] = bytes.ContentType, ["access"] = CollabJson.Text(one, "access"),
                });
            }

            int next = (int)CollabJson.Number(page, "nextStart", -1);
            start = next > start ? next : -1;
        }

        package["resources"] = resources;
    }

    private async Task PackServiceAsync(
        ZipArchive zip, JsonObject package, (string? Folder, string Name, string Path) at, JsonObject since, CancellationToken cancellation)
    {
        (JsonObject service, List<JsonObject> layers) = await ServiceAsync(at.Path, cancellation).ConfigureAwait(false);
        Dictionary<int, string> names = await caller.LayerNamesAsync(at.Folder, at.Name, cancellation).ConfigureAwait(false);
        bool tracks = Tracks(service);
        JsonObject had = CollabJson.Object(since, "gens");
        bool sameRows = !tracks && CollabJson.Text(since, "dataStamp") is { Length: > 0 } old && old == CollabJson.Text(package, "dataStamp");

        // Read before the rows: a change made while they are read is sent again next time, never missed.
        JsonObject now = Generations(service);

        package["service"] = new JsonObject
        {
            ["name"] = at.Name,
            ["capabilities"] = service["capabilities"]?.DeepClone(),
            ["description"] = service["serviceDescription"]?.DeepClone(),
            ["copyrightText"] = service["copyrightText"]?.DeepClone(),
            ["maxRecordCount"] = service["maxRecordCount"]?.DeepClone(),
            ["spatialReference"] = service["spatialReference"]?.DeepClone(),
        };
        JsonArray packed = [];

        foreach (JsonObject layer in layers)
        {
            int id = (int)CollabJson.Number(layer, "id", 0);
            JsonObject one = Definition(layer);
            one["layer"] = id;

            if (names.TryGetValue(id, out string? named))
            {
                string admin = $"/admin/layers/{Uri.EscapeDataString(named)}";
                (string Name, string Value) which = ("service", at.Folder is null ? at.Name : $"{at.Folder}/{at.Name}");
                one["columns"] = (await caller.MaybeAsync(admin + "/fields", cancellation, which).ConfigureAwait(false))?.Json?.DeepClone();
                JsonNode? row = (await caller.MaybeAsync(admin, cancellation, which).ConfigureAwait(false))?.Json;
                one["timeField"] = CollabJson.Text(row, "timeField");
                one["title"] = CollabJson.Text(row, "title");
                one["contingent"] = CollabJson.Object(
                    (await caller.MaybeAsync(admin + "/contingent-values", cancellation, which).ConfigureAwait(false))?.Json, "definition").DeepClone();

                if ((await caller.MaybeAsync(admin + "/symbology", cancellation, which).ConfigureAwait(false))?.Json is JsonObject drawn
                    && CollabJson.Flag(drawn, "stored"))
                {
                    one["symbology"] = drawn["symbology"]?.DeepClone();
                }
            }

            string key = id.ToString(CultureInfo.InvariantCulture);

            if (tracks && had[key] is not null
                && await ChangedAsync(at.Path, id, CollabJson.Number(had, key, 0), cancellation).ConfigureAwait(false) is { } changes)
            {
                await PackChangesAsync(
                    zip, one, at.Path, id, changes, now, CollabJson.Object(CollabJson.Object(since, "ledger"), key), cancellation).ConfigureAwait(false);
            }
            else if (!sameRows)
            {
                await PackRowsAsync(zip, one, at.Path, id, layer, cancellation).ConfigureAwait(false);
            }

            packed.Add(one);
        }

        package["gens"] = now;
        package["layers"] = packed;
    }

    private async Task PackRowsAsync(ZipArchive zip, JsonObject into, string path, int id, JsonObject layer, CancellationToken cancellation)
    {
        string objectId = CollabJson.Text(layer, "objectIdField") ?? "objectid";
        string? globalId = CollabJson.Text(layer, "globalIdField") is { Length: > 0 } field ? field : null;
        List<string> files = [];
        long last = long.MinValue;

        while (true)
        {
            JsonObject page = await caller.FormAsync(
                $"{path}/{id}/query", cancellation, ("where", last == long.MinValue ? "1=1" : $"{objectId} > {last}"),
                ("orderByFields", $"{objectId} ASC"), ("resultRecordCount", Page.ToString(CultureInfo.InvariantCulture)), ("outFields", "*"),
                ("returnGeometry", "true"), ("returnZ", "true"), ("returnM", "true"), ("returnTrueCurves", "true")).ConfigureAwait(false);
            JsonArray rows = CollabJson.Array(page, "features");

            if (rows.Count == 0)
            {
                break;
            }

            string entry = $"layers/{id}/rows-{files.Count}.json";
            await WriteAsync(zip, entry, Encoding.UTF8.GetBytes(rows.ToJsonString()), cancellation).ConfigureAwait(false);
            files.Add(entry);
            long reached = CollabJson.Number(CollabJson.Object(rows[^1], "attributes"), objectId, last);

            if (reached <= last)
            {
                throw new CollaborationException($"Layer {id} has no object id this server can read its rows in order by.");
            }

            last = reached;
        }

        into["complete"] = true;
        into["rows"] = new JsonArray([.. files.Select(f => (JsonNode)f)]);

        if (CollabJson.Flag(layer, "hasAttachments") && globalId is not null)
        {
            JsonArray listed = await ListedAsync(path, id, cancellation).ConfigureAwait(false);
            JsonArray sent = [];

            foreach (JsonObject one in listed.OfType<JsonObject>())
            {
                await PackAttachmentAsync(
                    zip, sent, AttachmentOf(CollabJson.Text(one, "parent"), one), id,
                    $"{path}/{id}/{CollabJson.Number(one, "parentId", 0)}/attachments/{CollabJson.Number(one, "id", 0)}", cancellation).ConfigureAwait(false);
            }

            into["attachments"] = sent;
            into["attachmentsListed"] = listed;
        }
    }

    private static JsonObject AttachmentOf(string? parent, JsonObject info) => new()
    {
        ["parent"] = parent,
        ["name"] = CollabJson.Text(info, "name"),
        ["size"] = CollabJson.Number(info, "size", 0),
        ["type"] = CollabJson.Text(info, "contentType") ?? CollabJson.Text(info, "type"),
        ["keywords"] = CollabJson.Text(info, "keywords"),
    };

    private static JsonObject Replacing(JsonObject info, bool updated)
    {
        if (updated)
        {
            info["replace"] = true;
        }

        return info;
    }

    private async Task PackAttachmentAsync(
        ZipArchive zip, JsonArray sent, JsonObject info, int layer, string address, CancellationToken cancellation)
    {
        RestAnswer bytes = await caller.SendAsync(new RestRequest("GET", address), cancellation).ConfigureAwait(false);
        string entry = $"layers/{layer}/attachments/{sent.Count}";
        await WriteAsync(zip, entry, bytes.Body, cancellation).ConfigureAwait(false);
        info["entry"] = entry;
        info["type"] = bytes.ContentType ?? CollabJson.Text(info, "type");
        sent.Add(info);
    }

    private async Task PackChangesAsync(
        ZipArchive zip, JsonObject into, string path, int id, JsonObject answer, JsonObject now, JsonObject ledger, CancellationToken cancellation)
    {
        string key = id.ToString(CultureInfo.InvariantCulture);
        now[key] = CollabJson.Number(Generations(answer), key, CollabJson.Number(now, key, 0));
        JsonObject edits = CollabJson.Objects(answer, "edits").FirstOrDefault() ?? [];
        JsonObject features = CollabJson.Object(edits, "features");
        List<JsonNode?> rows = [.. CollabJson.Array(features, "adds"), .. CollabJson.Array(features, "updates")];

        // What the last synchronisation wrote here and nobody changed since is the other side's own, and goes no further.
        if (ledger.Count > 0 && CollabJson.Text(into, "globalIdField") is { } named)
        {
            rows.RemoveAll(row => row is JsonObject one && IdOf(CollabJson.Text(CollabJson.Object(one, "attributes"), named)) is { } id
                && CollabJson.Text(ledger, id) == CollaborationRows.Hash(one));
        }

        JsonArray files = [];

        foreach (JsonNode?[] chunk in rows.Chunk(Page))
        {
            string entry = $"layers/{id}/rows-{files.Count}.json";
            await WriteAsync(zip, entry, Encoding.UTF8.GetBytes(new JsonArray([.. chunk.Select(r => r?.DeepClone())]).ToJsonString()), cancellation)
                .ConfigureAwait(false);
            files.Add(entry);
        }

        into["complete"] = false;
        into["rows"] = files;
        into["deletes"] = CollabJson.Array(features, "deleteIds").DeepClone();

        JsonObject attachments = CollabJson.Object(edits, "attachments");
        JsonArray sent = [];

        foreach (JsonObject one in CollabJson.Objects(attachments, "adds").Concat(CollabJson.Objects(attachments, "updates")))
        {
            bool updated = CollabJson.Array(attachments, "updates").Contains(one);

            if (CollabJson.Text(one, "url") is { } address && address.StartsWith(caller.Origin, StringComparison.OrdinalIgnoreCase))
            {
                await PackAttachmentAsync(zip, sent, Replacing(AttachmentOf(CollabJson.Text(one, "parentGlobalid"), one), updated), id, address[caller.Origin.Length..], cancellation)
                    .ConfigureAwait(false);
            }
        }

        into["attachments"] = sent;

        // A deleted attachment is known only by an id of this server's own, so what is left is listed and the other side
        // removes what is not in the list.
        if (CollabJson.Array(attachments, "deleteIds").Count > 0 || CollabJson.Array(attachments, "updates").Count > 0)
        {
            into["attachmentsListed"] = await ListedAsync(path, id, cancellation).ConfigureAwait(false);
        }
    }

    /// <summary>The attachments a layer has, without their bytes.</summary>
    internal async Task<JsonArray> ListedAsync(string path, int id, CancellationToken cancellation)
    {
        JsonArray listed = [];
        JsonObject rows = await caller.FormAsync($"{path}/{id}/query", cancellation, ("where", "1=1"), ("returnIdsOnly", "true")).ConfigureAwait(false);

        // One request reads the attachments of a bounded number of features, so the features are asked about in turn.
        foreach (string[] some in CollabJson.Array(rows, "objectIds").Select(o => o!.ToJsonString()).Chunk(Page))
        {
            for (int from = 0, read = Page; read == Page; from += read)
            {
                JsonObject page = await caller.FormAsync(
                    $"{path}/{id}/queryAttachments", cancellation, ("objectIds", string.Join(',', some)),
                    ("resultOffset", from.ToString(CultureInfo.InvariantCulture)), ("resultRecordCount", Page.ToString(CultureInfo.InvariantCulture)))
                    .ConfigureAwait(false);
                read = 0;

                foreach (JsonObject group in CollabJson.Objects(page, "attachmentGroups"))
                {
                    foreach (JsonObject one in CollabJson.Objects(group, "attachmentInfos"))
                    {
                        JsonObject info = AttachmentOf(CollabJson.Text(group, "parentGlobalId"), one);
                        info["id"] = CollabJson.Number(one, "id", 0);
                        info["parentId"] = CollabJson.Number(group, "parentObjectId", 0);
                        listed.Add(info);
                        read++;
                    }
                }
            }
        }

        return listed;
    }

    /// <summary>What changed, or null when the layer's history no longer reaches back that far and its rows are sent whole.</summary>
    private async Task<JsonObject?> ChangedAsync(string path, int id, long since, CancellationToken cancellation)
    {
        try
        {
            return await ChangesAsync(path, id, since, ids: false, cancellation).ConfigureAwait(false);
        }
        catch (CollaborationException refused) when (refused.Status == 400)
        {
            return null;
        }
    }

    /// <summary>What changed in one layer since a generation.</summary>
    internal Task<JsonObject> ChangesAsync(string path, int id, long since, bool ids, CancellationToken cancellation) => caller.FormAsync(
        $"{path}/extractChanges", cancellation, ("layers", $"[{id}]"),
        ("layerServerGens", $"[{{\"id\":{id},\"serverGen\":{since}}}]"), ("returnInserts", "true"), ("returnUpdates", "true"),
        ("returnDeletes", "true"), ("returnAttachments", ids ? "false" : "true"), ("returnAttachmentsDataByUrl", "true"), ("dataFormat", "json"),
        ("async", "false"));

    /// <summary>The GlobalIDs, without braces and in capitals, of the rows of an extract.</summary>
    internal static HashSet<string> ChangedIds(JsonObject answer, string globalIdField)
    {
        HashSet<string> ids = new(StringComparer.Ordinal);
        JsonObject features = CollabJson.Object(CollabJson.Objects(answer, "edits").FirstOrDefault(), "features");

        foreach (JsonObject row in CollabJson.Objects(features, "adds").Concat(CollabJson.Objects(features, "updates")))
        {
            if (IdOf(CollabJson.Text(CollabJson.Object(row, "attributes"), globalIdField)) is { } id)
            {
                ids.Add(id);
            }
        }

        foreach (JsonNode? gone in CollabJson.Array(features, "deleteIds"))
        {
            if (IdOf(gone?.GetValue<string>()) is { } id)
            {
                ids.Add(id);
            }
        }

        return ids;
    }

    /// <summary>A GlobalID as the two sides compare it.</summary>
    internal static string? IdOf(string? text) => Guid.TryParse(text, out Guid id) ? id.ToString("D").ToUpperInvariant() : null;
}
