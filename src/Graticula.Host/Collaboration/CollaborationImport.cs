using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Threading;
using System.Threading.Tasks;
using Graticula.Host.Mcp;
using Graticula.Platform.Catalog;

namespace Graticula.Host.Collaboration;

/// <summary>An address or an id on the other side, and what it is here.</summary>
internal sealed record CollabPair(string There, string Here);

/// <summary>What putting a package here came to.</summary>
/// <param name="Item">The item here.</param>
/// <param name="Url">Its address, when it is a service.</param>
/// <param name="Gens">Each layer's generation after the write, for a tracked copy.</param>
/// <param name="Pairs">What the other side's items and addresses are here.</param>
/// <param name="Layers">The layer number here for each number there.</param>
/// <param name="Wrote">Rows added, changed and removed.</param>
/// <param name="Applied">The hash of every row written, by layer number here, for the ledger.</param>
/// <param name="Notes">What did not come across, in words.</param>
internal sealed record CollabApplied(
    Guid Item, string? Url, JsonObject Gens, List<CollabPair> Pairs, JsonObject Layers, long Wrote, JsonObject Applied, List<string> Notes);

/// <summary>
/// Makes or brings up to date an item from the other side's package — ADR-372 §5.5, §5.7.
/// </summary>
internal sealed class CollaborationImport(CollaborationCaller caller, CollaborationExport export)
{
    /// <summary>Edit rights a copy that carries edits both ways may offer.</summary>
    private static readonly string[] Editing = ["Create", "Update", "Delete", "Editing", "Extract"];

    private readonly List<string> _notes = [];

    /// <summary>Reads a package's own description, checked for what this server understands.</summary>
    public static JsonObject Describe(ZipArchive zip)
    {
        ArgumentNullException.ThrowIfNull(zip);
        JsonObject package = Read(zip, "package.json") is { } bytes ? JsonNode.Parse(bytes) as JsonObject ?? [] : [];

        return CollabJson.Number(package, "format", 0) == 1 && Guid.TryParse(CollabJson.Text(package, "id"), out _)
            && CollabJson.Text(package, "form") is "item" or "copy" or "reference"
                ? package
                : throw new CollaborationException("The other server sent a package this one does not read. Bring both to the same version.");
    }

    private static byte[]? Read(ZipArchive zip, string name)
    {
        if (zip.GetEntry(name) is not { } entry)
        {
            return null;
        }

        using Stream from = entry.Open();
        using MemoryStream to = new();
        from.CopyTo(to);
        return to.ToArray();
    }

    private async Task SoftAsync(string what, Func<Task> work)
    {
        try
        {
            await work().ConfigureAwait(false);
        }
        catch (CollaborationException refused)
        {
            _notes.Add($"{what}: {refused.Message}");
        }
    }

    /// <summary>Whether an item is still here.</summary>
    public async Task<JsonObject?> ItemAsync(Guid id, CancellationToken cancellation) =>
        (await caller.MaybeAsync($"/sharing/rest/content/items/{id:N}", cancellation, ("f", "json")).ConfigureAwait(false))?.Json as JsonObject;

    /// <summary>The folder a collaboration's items go in: one with its name among the linking member's own.</summary>
    public async Task<string?> FolderAsync(string name, CancellationToken cancellation)
    {
        string title = name.Length > 128 ? name[..128] : name;
        JsonObject content = await caller.GetAsync(caller.Mine, cancellation).ConfigureAwait(false);

        if (CollabJson.Objects(content, "folders").FirstOrDefault(f => string.Equals(CollabJson.Text(f, "title"), title, StringComparison.OrdinalIgnoreCase))
            is { } found)
        {
            return CollabJson.Text(found, "id");
        }

        JsonObject made = await caller.FormAsync(caller.Mine + "/createFolder", cancellation, ("title", title)).ConfigureAwait(false);
        return CollabJson.Text(CollabJson.Object(made, "folder"), "id");
    }

    /// <summary>Puts a package here.</summary>
    /// <param name="zip">The package.</param>
    /// <param name="package">Its description.</param>
    /// <param name="existing">The item it brings up to date, or null to make one.</param>
    /// <param name="group">The linked group.</param>
    /// <param name="folder">The folder a new item goes in.</param>
    /// <param name="pairs">What is known of the other side's items and addresses.</param>
    /// <param name="since">This side's generations when it last read its own changes, for a copy with edits both ways.</param>
    /// <param name="keepOwn">Whether a row changed here since then is left for this side to send.</param>
    /// <param name="rowsOnly">Whether only rows are written: edits coming back to the item they were copied from.</param>
    /// <param name="cancellation">Cancellation.</param>
    public async Task<CollabApplied> ApplyAsync(
        ZipArchive zip, JsonObject package, Guid? existing, Guid group, string? folder, IReadOnlyList<CollabPair> pairs, JsonObject since,
        bool keepOwn, bool rowsOnly, CancellationToken cancellation)
    {
        _notes.Clear();
        string form = CollabJson.Text(package, "form")!;

        if (existing is { } known && await ItemAsync(known, cancellation).ConfigureAwait(false) is null)
        {
            if (rowsOnly)
            {
                throw new CollaborationException("The layer these edits belong to is no longer here.", 404);
            }

            existing = null;
        }

        return form switch
        {
            "copy" => await CopyAsync(zip, package, existing, group, folder, since, keepOwn, rowsOnly, cancellation).ConfigureAwait(false),
            "reference" => await ReferenceAsync(zip, package, existing, group, folder, cancellation).ConfigureAwait(false),
            _ => await ContentAsync(zip, package, existing, group, folder, pairs, cancellation).ConfigureAwait(false),
        };
    }

    // ------------------------------------------------------------------------------------------------------ items

    private static string Short(string? text, int most) => text is null ? string.Empty : text.Length > most ? text[..most] : text;

    private static string Tags(JsonObject item) =>
        string.Join(',', CollabJson.Array(item, "tags").Select(t => t?.GetValue<string>()).Where(t => t is not null));

    private string Folder(string? folder) => folder is null ? caller.Mine : $"{caller.Mine}/{folder}";

    private async Task<string> OwnerPathAsync(Guid item, CancellationToken cancellation) => CollaborationCaller.OwnerPath(
        CollabJson.Text(await ItemAsync(item, cancellation).ConfigureAwait(false), "owner") ?? caller.Name, item.ToString("N"));

    /// <summary>Shares an item with the group. The door answers 200 with the groups it did not share with, which is a note here.</summary>
    private async Task ShareAsync(string owner, Guid group, CancellationToken cancellation)
    {
        JsonObject said = await caller.FormAsync(owner + "/share", cancellation, ("groups", group.ToString("N"))).ConfigureAwait(false);

        if (said["notSharedWith"] is JsonArray { Count: > 0 })
        {
            _notes.Add(NotShared);
        }
    }

    /// <summary>What an item that arrived and could not be shared says.</summary>
    internal const string NotShared =
        "It is in your content and is not shared with the group. Your role does not allow you to share with groups.";

    private async Task ThumbnailAsync(ZipArchive zip, JsonObject package, string owner, CancellationToken cancellation)
    {
        if (CollabJson.Text(package, "thumbnail") is { } type && Read(zip, "thumbnail") is { Length: > 0 } picture)
        {
            string name = type.Contains("jpeg", StringComparison.Ordinal) ? "thumbnail.jpg" : "thumbnail.png";
            await SoftAsync("Thumbnail", () => caller.FileAsync(owner + "/update", new RestFile("thumbnail", name, type, picture), cancellation))
                .ConfigureAwait(false);
        }
    }

    private async Task DescribeAsync(JsonObject item, string owner, bool title, CancellationToken cancellation)
    {
        // One field a request, so that one the item does not take leaves the others.
        foreach ((string name, string? value) in new (string, string?)[]
                 {
                     ("title", title ? CollabJson.Text(item, "title") : null), ("snippet", CollabJson.Text(item, "snippet")),
                     ("description", CollabJson.Text(item, "description")), ("tags", Tags(item)),
                     ("licenseInfo", CollabJson.Text(item, "licenseInfo")), ("accessInformation", CollabJson.Text(item, "accessInformation")),
                 })
        {
            if (value is { Length: > 0 })
            {
                await SoftAsync(name, () => caller.FormAsync(owner + "/update", cancellation, (name, value))).ConfigureAwait(false);
            }
        }
    }

    private static Guid Made(JsonObject answer) =>
        Guid.TryParse(CollabJson.Text(answer, "id") ?? CollabJson.Text(answer, "itemId"), out Guid id)
            ? id
            : throw new CollaborationException("The item was added without an id.", 500);

    private async Task<CollabApplied> ReferenceAsync(
        ZipArchive zip, JsonObject package, Guid? existing, Guid group, string? folder, CancellationToken cancellation)
    {
        JsonObject item = CollabJson.Object(package, "item");
        string address = CollabJson.Text(package, "address") ?? CollabJson.Text(package, "url")!;
        string title = Short(CollabJson.Text(item, "title"), 250);

        if (existing is null)
        {
            existing = Made(await caller.FormAsync(
                Folder(folder) + "/addItem", cancellation, ("type", CollabJson.Text(item, "type")!), ("title", title), ("url", address))
                .ConfigureAwait(false));
        }
        else
        {
            await caller.FormAsync(await OwnerPathAsync(existing.Value, cancellation).ConfigureAwait(false) + "/update", cancellation, ("url", address))
                .ConfigureAwait(false);
        }

        string owner = await OwnerPathAsync(existing.Value, cancellation).ConfigureAwait(false);
        await DescribeAsync(item, owner, title: true, cancellation).ConfigureAwait(false);
        await ThumbnailAsync(zip, package, owner, cancellation).ConfigureAwait(false);
        await ShareAsync(owner, group, cancellation).ConfigureAwait(false);

        List<CollabPair> pairs = [new(CollabJson.Text(package, "id")!, existing.Value.ToString("N"))];

        if (CollabJson.Text(package, "url") is { Length: > 0 } theirs && theirs != address)
        {
            pairs.Add(new CollabPair(BaseOf(theirs), BaseOf(address)));
        }

        return new CollabApplied(existing.Value, address, [], pairs, [], 0, [], [.. _notes]);
    }

    /// <summary>An address without its face, so that the pair holds for every face of a service.</summary>
    internal static string BaseOf(string url)
    {
        int face = url.LastIndexOf("Server", StringComparison.OrdinalIgnoreCase);
        return face < 0 ? url : url[..url.LastIndexOf('/', face)];
    }

    /// <summary>Replaces the other side's ids and addresses with this side's, wherever a document names them.</summary>
    internal static string Rewrite(string text, IReadOnlyList<CollabPair> pairs)
    {
        // The longest first, so that a service whose name begins another's is not taken for it.
        foreach (CollabPair pair in pairs.Where(p => p.There.Length > 0).OrderByDescending(p => p.There.Length))
        {
            bool address = pair.There.Contains("://", StringComparison.Ordinal);

            foreach (string end in address ? new[] { "/", "\"", "?", "\\/" } : [string.Empty])
            {
                bool escaped = end == "\\/";
                string there = escaped ? pair.There.Replace("/", "\\/", StringComparison.Ordinal) : pair.There;
                string here = escaped ? pair.Here.Replace("/", "\\/", StringComparison.Ordinal) : pair.Here;
                text = text.Replace(there + end, here + end, StringComparison.OrdinalIgnoreCase);
            }
        }

        return text;
    }

    private async Task<CollabApplied> ContentAsync(
        ZipArchive zip, JsonObject package, Guid? existing, Guid group, string? folder, IReadOnlyList<CollabPair> pairs,
        CancellationToken cancellation)
    {
        JsonObject item = CollabJson.Object(package, "item");
        string type = CollabJson.Text(item, "type") ?? string.Empty;
        string title = Short(CollabJson.Text(item, "title"), 250);
        byte[]? data = Read(zip, "data");
        string? address = CollabJson.Text(item, "url") is { Length: > 0 } link ? Rewrite(link, pairs) : null;
        bool written = type == "Web Map" || Documents.AppOfType(type) is not null;
        string? text = written && data is not null ? Rewrite(Encoding.UTF8.GetString(data), pairs) : null;
        string[] keywords = [.. CollabJson.Array(item, "typeKeywords").Select(k => k?.GetValue<string>()).OfType<string>()];
        List<(string, string)> fields = [("type", type == "Scene Service" ? Documents.ScenePackageType : type), ("title", title)];

        if (text is not null)
        {
            fields.Add(("text", text));
        }

        if (address is not null && written && type != "Web Map")
        {
            fields.Add(("url", address));
        }

        if (written && keywords.Length > 0)
        {
            fields.Add(("typeKeywords", string.Join(',', keywords)));
        }

        RestFile? file = written || data is null
            ? null
            : new RestFile("file", FileName(title, CollabJson.Text(item, "url"), type), CollabJson.Text(package, "data") ?? "application/octet-stream", data);

        if (!written && file is null)
        {
            throw new CollaborationException($"'{title}' has no content to send.");
        }

        if (existing is null)
        {
            string add = Folder(folder) + "/addItem";
            existing = Made(file is null
                ? await caller.FormAsync(add, cancellation, [.. fields]).ConfigureAwait(false)
                : await caller.FileAsync(add, file, cancellation, [.. fields]).ConfigureAwait(false));
        }
        else
        {
            string update = await OwnerPathAsync(existing.Value, cancellation).ConfigureAwait(false) + "/update";
            fields.RemoveAt(0);

            if (file is null)
            {
                await caller.FormAsync(update, cancellation, [.. fields.Where(f => type != "Web Map" || f.Item1 != "typeKeywords")]).ConfigureAwait(false);
            }
            else
            {
                await SoftAsync("File", () => caller.FileAsync(update, file, cancellation, ("title", title))).ConfigureAwait(false);
            }
        }

        string owner = await OwnerPathAsync(existing.Value, cancellation).ConfigureAwait(false);
        await DescribeAsync(item, owner, title: false, cancellation).ConfigureAwait(false);
        await ThumbnailAsync(zip, package, owner, cancellation).ConfigureAwait(false);
        await ResourcesAsync(zip, package, existing.Value, owner, pairs, cancellation).ConfigureAwait(false);
        await ShareAsync(owner, group, cancellation).ConfigureAwait(false);

        return new CollabApplied(
            existing.Value, null, [], [new CollabPair(CollabJson.Text(package, "id")!, existing.Value.ToString("N"))], [], 0, [], [.. _notes]);
    }

    private static string FileName(string title, string? url, string type)
    {
        string? extension = Documents.Accepted.Concat(Documents.Data).Concat(Documents.Analysis).Concat(Documents.Exports)
            .FirstOrDefault(k => string.Equals(k.ArcGisType, type, StringComparison.OrdinalIgnoreCase))?.Extension;
        extension ??= type == "Scene Service" ? ".slpk" : type == "3DTiles Service" ? ".3tz" : Path.GetExtension(url) ?? string.Empty;
        string safe = string.Concat(title.Select(c => char.IsLetterOrDigit(c) || c is '-' or '_' or ' ' or '.' ? c : '_')).Trim();
        safe = Short(safe.Length == 0 ? "item" : safe, 150);
        return safe.EndsWith(extension, StringComparison.OrdinalIgnoreCase) ? safe : safe + extension;
    }

    private async Task ResourcesAsync(
        ZipArchive zip, JsonObject package, Guid item, string owner, IReadOnlyList<CollabPair> pairs, CancellationToken cancellation)
    {
        List<JsonObject> sent = [.. CollabJson.Objects(package, "resources")];

        if (sent.Count == 0)
        {
            return;
        }

        HashSet<string> here = new(StringComparer.Ordinal);

        for (int start = 1; start > 0;)
        {
            JsonObject page = await caller.GetAsync(
                $"/sharing/rest/content/items/{item:N}/resources", cancellation, ("num", "100"),
                ("start", start.ToString(CultureInfo.InvariantCulture))).ConfigureAwait(false);
            here.UnionWith(CollabJson.Objects(page, "resources").Select(r => CollabJson.Text(r, "resource")).OfType<string>());
            int next = (int)CollabJson.Number(page, "nextStart", -1);
            start = next > start ? next : -1;
        }

        foreach (JsonObject one in sent)
        {
            string path = CollabJson.Text(one, "path")!;
            byte[] bytes = Read(zip, CollabJson.Text(one, "entry")!) ?? [];
            string type = CollabJson.Text(one, "type") ?? "application/octet-stream";

            if (type.Contains("json", StringComparison.OrdinalIgnoreCase))
            {
                bytes = Encoding.UTF8.GetBytes(Rewrite(Encoding.UTF8.GetString(bytes), pairs));
            }

            int slash = path.LastIndexOf('/');
            string name = path[(slash + 1)..];
            await SoftAsync($"Resource '{path}'", () => caller.FileAsync(
                owner + (here.Remove(path) ? "/updateResources" : "/addResources"), new RestFile("file", name, type, bytes), cancellation,
                ("resourcesPrefix", slash < 0 ? string.Empty : path[..slash]), ("fileName", name),
                ("access", CollabJson.Text(one, "access") ?? "inherit"))).ConfigureAwait(false);
        }

        foreach (string gone in here)
        {
            await SoftAsync($"Resource '{gone}'", () => caller.FormAsync(owner + "/removeResources", cancellation, ("resource", gone)))
                .ConfigureAwait(false);
        }
    }

    // ----------------------------------------------------------------------------------------------------- copies

    private async Task<CollabApplied> CopyAsync(
        ZipArchive zip, JsonObject package, Guid? existing, Guid group, string? folder, JsonObject since, bool keepOwn, bool rowsOnly,
        CancellationToken cancellation)
    {
        JsonObject item = CollabJson.Object(package, "item");
        JsonObject service = CollabJson.Object(package, "service");
        List<JsonObject> layers = [.. CollabJson.Objects(package, "layers").OrderBy(l => CollabJson.Number(l, "layer", 0))];
        bool twoWay = CollabJson.Flag(package, "twoWay");
        string name;
        bool made = existing is null;

        if (existing is { } known)
        {
            JsonObject here = (await ItemAsync(known, cancellation).ConfigureAwait(false))!;
            name = caller.HostedService(CollabJson.Text(here, "url"))?.Name
                ?? throw new CollaborationException("The copy here is no longer a hosted feature service.");
        }
        else
        {
            name = await FreeNameAsync(CollabJson.Text(service, "name") ?? CollabJson.Text(item, "title") ?? "layer", cancellation).ConfigureAwait(false);
        }

        string path = $"/rest/services/hosted/{Uri.EscapeDataString(name)}/FeatureServer";

        try
        {
            JsonObject numbers = rowsOnly
                ? SameNumbers(layers, CollabJson.Object(package, "numbers"))
                : await ShapeAsync(name, path, layers, service, made, cancellation).ConfigureAwait(false);

            (JsonObject document, List<JsonObject> local) = await export.ServiceAsync(path, cancellation).ConfigureAwait(false);

            if (existing is null)
            {
                existing = Guid.TryParse(CollabJson.Text(document, "serviceItemId"), out Guid id)
                    ? id : throw new CollaborationException("The copy has no item.", 500);
            }

            long wrote = 0;
            JsonObject applied = [];

            foreach (JsonObject layer in layers)
            {
                int number = (int)CollabJson.Number(numbers, CollabJson.Number(layer, "layer", 0).ToString(CultureInfo.InvariantCulture), -1);

                if (local.FirstOrDefault(l => CollabJson.Number(l, "id", -1) == number) is not { } into)
                {
                    throw new CollaborationException($"The layer '{CollabJson.Text(layer, "name")}' is not in the copy here.");
                }

                JsonObject ledger = [];
                wrote += await RowsAsync(zip, layer, path, number, into, since, keepOwn, ledger, cancellation).ConfigureAwait(false);
                applied[number.ToString(CultureInfo.InvariantCulture)] = ledger;
            }

            string owner = await OwnerPathAsync(existing.Value, cancellation).ConfigureAwait(false);

            if (!rowsOnly)
            {
                bool whole = CollabJson.Flag(package, "whole");
                await OfferAsync(name, service, twoWay, whole, cancellation).ConfigureAwait(false);

                if (whole)
                {
                    await TrackAsync(name, layers, numbers, cancellation).ConfigureAwait(false);
                }

                await DescribeAsync(item, owner, title: true, cancellation).ConfigureAwait(false);

                if (made && folder is not null)
                {
                    await SoftAsync("Folder", () => caller.FormAsync(owner + "/move", cancellation, ("folder", folder))).ConfigureAwait(false);
                    owner = await OwnerPathAsync(existing.Value, cancellation).ConfigureAwait(false);
                }

                await ShareAsync(owner, group, cancellation).ConfigureAwait(false);
            }

            JsonObject after = await caller.GetAsync(path, cancellation).ConfigureAwait(false);
            string url = caller.Origin + path;
            return new CollabApplied(
                existing.Value, url, CollaborationExport.Generations(after), await FacesAsync(package, existing.Value, url, cancellation).ConfigureAwait(false),
                numbers, wrote, applied, [.. _notes]);
        }
        catch (Exception) when (made)
        {
            // A half-made copy is worse than none: the next synchronisation makes it again from the start.
            await SoftAsync("Clean up", async () => await caller.SendAsync(
                new RestRequest("DELETE", $"/admin/featureservices/{Uri.EscapeDataString(name)}",
                    new Dictionary<string, string> { ["folder"] = "hosted", ["drop"] = "true" }), CancellationToken.None).ConfigureAwait(false))
                .ConfigureAwait(false);
            throw;
        }
    }

    /// <summary>The number here of each layer of edits coming back, as the side that sent them knows it.</summary>
    private static JsonObject SameNumbers(List<JsonObject> layers, JsonObject known)
    {
        JsonObject same = [];

        foreach (JsonObject layer in layers)
        {
            string there = CollabJson.Number(layer, "layer", 0).ToString(CultureInfo.InvariantCulture);
            same[there] = CollabJson.Number(known, there, CollabJson.Number(layer, "layer", 0));
        }

        return same;
    }

    private async Task<List<CollabPair>> FacesAsync(JsonObject package, Guid item, string url, CancellationToken cancellation)
    {
        List<CollabPair> pairs =
        [
            new(CollabJson.Text(package, "id")!, item.ToString("N")),
            new(BaseOf(CollabJson.Text(package, "url")!), BaseOf(url)),
        ];

        // The tile face is an item of its own, and a map may name it by that item.
        if (CollabJson.Text(package, "tileItem") is { Length: > 0 } tiles
            && await TileItemAsync(BaseOf(url), cancellation).ConfigureAwait(false) is { } mine)
        {
            pairs.Add(new CollabPair(tiles, mine));
        }

        return pairs;
    }

    /// <summary>The item of a hosted service's tile face, or null.</summary>
    public async Task<string?> TileItemAsync(string serviceBase, CancellationToken cancellation)
    {
        string name = Uri.UnescapeDataString(serviceBase[(serviceBase.LastIndexOf('/') + 1)..]);
        JsonObject found = await caller.GetAsync(
            "/sharing/rest/search", cancellation, ("q", $"type:\"Vector Tile Service\" AND name:\"{name}\""), ("num", "100")).ConfigureAwait(false);
        return CollabJson.Objects(found, "results")
            .FirstOrDefault(i => (CollabJson.Text(i, "url") ?? string.Empty).StartsWith(serviceBase + "/", StringComparison.OrdinalIgnoreCase)) is { } item
                ? CollabJson.Text(item, "id") : null;
    }

    private async Task<string> FreeNameAsync(string wanted, CancellationToken cancellation)
    {
        string clean = string.Concat(wanted.Select(c => char.IsAsciiLetterOrDigit(c) || c is '_' or '-' ? c : '_')).Trim('_', '-');
        clean = Short(clean.Length == 0 || !char.IsAsciiLetterOrDigit(clean[0]) ? "layer_" + clean : clean, 32).TrimEnd('_', '-');

        // Asked of the catalogue: over REST a service this member may not see answers as one that is not there.
        HashSet<string> taken = await caller.TakenServiceNamesAsync(cancellation).ConfigureAwait(false);

        for (int attempt = 0; attempt < 50; attempt++)
        {
            string name = attempt == 0 ? clean : $"{clean}_{attempt}";

            if (!taken.Contains(name))
            {
                return name;
            }
        }

        return $"{Short(clean, 24)}_{Guid.NewGuid().ToString("N")[..8]}";
    }

    private static string DesignedType(string? type) => type switch
    {
        "esriFieldTypeSmallInteger" => "SmallInteger",
        "esriFieldTypeInteger" => "Integer",
        "esriFieldTypeBigInteger" => "BigInteger",
        "esriFieldTypeSingle" => "Single",
        "esriFieldTypeDouble" => "Double",
        "esriFieldTypeDate" => "Date",
        "esriFieldTypeGUID" => "Guid",
        _ => "Text",
    };

    private static JsonObject FieldDesign(JsonObject field)
    {
        string type = DesignedType(CollabJson.Text(field, "type"));
        JsonObject design = new() { ["name"] = CollabJson.Text(field, "name"), ["type"] = type, ["nullable"] = field["nullable"]?.DeepClone() ?? true };

        if (type == "Text" && CollabJson.Number(field, "length", 0) is > 0 and < 100_000 and long length)
        {
            design["length"] = length;
        }

        return design;
    }

    private static List<JsonObject> OwnFields(JsonObject layer) =>
        [.. CollabJson.Objects(layer, "fields").Where(f =>
            CollabJson.Text(f, "type") is not ("esriFieldTypeOID" or "esriFieldTypeGlobalID" or "esriFieldTypeGeometry")
            && CollabJson.Text(f, "name") is { } name && !name.StartsWith("Shape__", StringComparison.OrdinalIgnoreCase))];

    /// <summary>Makes the copy's layers, or brings them to the source's shape; answers the number here of each number there.</summary>
    private async Task<JsonObject> ShapeAsync(
        string name, string path, List<JsonObject> layers, JsonObject service, bool made, CancellationToken cancellation)
    {
        JsonObject numbers = [];
        HashSet<string> taken = await caller.TakenLayerNamesAsync(cancellation).ConfigureAwait(false);
        List<JsonObject> local = made ? [] : (await export.ServiceAsync(path, cancellation).ConfigureAwait(false)).Layers;
        Dictionary<int, string> names = made ? [] : await caller.LayerNamesAsync("hosted", name, cancellation).ConfigureAwait(false);

        if (made && layers.Count == 0)
        {
            await caller.FormAsync(caller.Mine + "/createService", cancellation, ("outputType", "featureService"),
                ("createParameters", new JsonObject
                {
                    ["name"] = name, ["spatialReference"] = service["spatialReference"]?.DeepClone(), ["capabilities"] = "Query",
                }.ToJsonString())).ConfigureAwait(false);
        }

        foreach (JsonObject layer in layers)
        {
            string title = CollabJson.Text(layer, "name") ?? "Layer";
            string there = CollabJson.Number(layer, "layer", 0).ToString(CultureInfo.InvariantCulture);

            // The copy's layer says what it is a copy of in its title, or its name when nothing else had it.
            JsonObject? mine = local.FirstOrDefault(l => string.Equals(CollabJson.Text(l, "name"), title, StringComparison.OrdinalIgnoreCase));

            if (mine is null)
            {
                string free = title;

                for (int attempt = 1; taken.Contains(free); attempt++)
                {
                    free = $"{Short(title, 50)}_{(attempt < 20 ? attempt.ToString(CultureInfo.InvariantCulture) : Guid.NewGuid().ToString("N")[..8])}";
                }

                taken.Add(free);
                int number = await DefineAsync(layer, free, name, service, cancellation).ConfigureAwait(false);
                names[number] = free;
                numbers[there] = number;
            }
            else
            {
                int number = (int)CollabJson.Number(mine, "id", 0);
                numbers[there] = number;
                local.Remove(mine);
                await FieldsAsync(names[number], layer, mine, cancellation).ConfigureAwait(false);
            }
        }

        // What the source no longer has.
        foreach (JsonObject gone in local)
        {
            if (names.TryGetValue((int)CollabJson.Number(gone, "id", -1), out string? named))
            {
                await SoftAsync($"Layer '{named}'", () => caller.SendAsync(
                    new RestRequest("DELETE", $"/admin/layers/{Uri.EscapeDataString(named)}"), cancellation)).ConfigureAwait(false);
            }
        }

        foreach (JsonObject layer in layers)
        {
            int number = (int)CollabJson.Number(numbers, CollabJson.Number(layer, "layer", 0).ToString(CultureInfo.InvariantCulture), 0);
            await DressAsync(names[number], layer, cancellation).ConfigureAwait(false);
        }

        await RelateAsync(path, layers, numbers, names, cancellation).ConfigureAwait(false);
        return numbers;
    }

    private async Task<int> DefineAsync(JsonObject layer, string free, string service, JsonObject about, CancellationToken cancellation)
    {
        string? geometry = CollabJson.Text(layer, "geometryType");
        string shape = CollabJson.Text(layer, "type") == "Table" ? "Table"
            : (geometry switch
            {
                "esriGeometryPoint" => "Point",
                "esriGeometryMultipoint" => "MultiPoint",
                "esriGeometryPolyline" => "MultiLineString",
                "esriGeometryPolygon" => "MultiPolygon",
                _ => throw new CollaborationException($"'{CollabJson.Text(layer, "name")}' has shapes a hosted layer does not hold ({geometry})."),
            }) + (CollabJson.Flag(layer, "hasZ") ? "Z" : string.Empty) + (CollabJson.Flag(layer, "hasM") ? "M" : string.Empty);
        JsonObject reference = CollabJson.Object(layer, "sourceSpatialReference") is { Count: > 0 } own ? own : CollabJson.Object(about, "spatialReference");
        JsonObject design = new()
        {
            ["name"] = free,
            ["geometryType"] = shape,
            ["serviceName"] = service,
            ["sharing"] = "private",
            ["fields"] = new JsonArray([.. OwnFields(layer).Select(f => (JsonNode)FieldDesign(f))]),
        };

        if (shape != "Table" && CollabJson.Number(reference, "latestWkid", CollabJson.Number(reference, "wkid", 0)) is > 0 and long srid)
        {
            design["srid"] = srid;
        }

        RestAnswer answer = await caller.BodyAsync("POST", "/admin/hosted/define", design, cancellation).ConfigureAwait(false);
        string? feature = CollabJson.Text(CollabJson.Object(answer.Json, "services"), "feature");
        return int.TryParse(feature?[(feature.LastIndexOf('/') + 1)..], NumberStyles.None, CultureInfo.InvariantCulture, out int number)
            ? number : throw new CollaborationException($"The layer '{free}' was made without a number.", 500);
    }

    private async Task FieldsAsync(string named, JsonObject layer, JsonObject mine, CancellationToken cancellation)
    {
        Dictionary<string, JsonObject> here = OwnFields(mine).ToDictionary(f => CollabJson.Text(f, "name")!, StringComparer.OrdinalIgnoreCase);

        foreach (JsonObject field in OwnFields(layer))
        {
            string column = CollabJson.Text(field, "name")!;

            if (!here.Remove(column))
            {
                JsonObject design = FieldDesign(field);
                design["nullable"] = true;
                await SoftAsync($"Field '{column}'", () => caller.BodyAsync(
                    "POST", $"/admin/hosted/{Uri.EscapeDataString(named)}/fields", design, cancellation)).ConfigureAwait(false);
            }
        }

        foreach (string gone in here.Keys)
        {
            await SoftAsync($"Field '{gone}'", () => caller.SendAsync(new RestRequest(
                "DELETE", $"/admin/hosted/{Uri.EscapeDataString(named)}/fields/{Uri.EscapeDataString(gone)}"), cancellation)).ConfigureAwait(false);
        }
    }

    /// <summary>What a layer looks like and what its fields may hold.</summary>
    private async Task DressAsync(string named, JsonObject layer, CancellationToken cancellation)
    {
        string admin = $"/admin/layers/{Uri.EscapeDataString(named)}";
        JsonObject columns = CollabJson.Object(layer, "columns");

        if (columns.Count > 0)
        {
            JsonArray overrides = [];

            foreach (JsonObject column in CollabJson.Objects(columns, "columns"))
            {
                // Editor tracking stays the source's: here the columns hold what it recorded, which this side could not write
                // over a column it fills itself.
                JsonObject? domain = column["domain"] is JsonObject held ? CollabJson.Copy(held) : null;
                domain?.Remove("id");

                if (CollabJson.Text(column, "alias") is not null || CollabJson.Flag(column, "hidden") || domain is not null)
                {
                    overrides.Add(new JsonObject
                    {
                        ["column"] = CollabJson.Text(column, "name"), ["alias"] = CollabJson.Text(column, "alias"),
                        ["hidden"] = CollabJson.Flag(column, "hidden"), ["domain"] = domain,
                    });
                }
            }

            JsonObject body = new() { ["overrides"] = overrides };

            if (columns["subtypes"] is { } subtypes)
            {
                body["subtypes"] = subtypes.DeepClone();
            }

            await SoftAsync($"Fields of '{named}'", () => caller.BodyAsync("PUT", admin + "/fields", body, cancellation)).ConfigureAwait(false);
        }

        if (CollabJson.Object(layer, "contingent") is { Count: > 0 } contingent && CollabJson.Array(contingent, "fieldGroups").Count > 0)
        {
            await SoftAsync($"Contingent values of '{named}'", () => caller.BodyAsync("PUT", admin + "/contingent-values", contingent, cancellation))
                .ConfigureAwait(false);
        }

        if (CollabJson.Text(layer, "type") != "Table")
        {
            if (layer["symbology"] is { } symbology)
            {
                await SoftAsync($"Style of '{named}'", () => caller.BodyAsync("PUT", admin + "/symbology", symbology, cancellation)).ConfigureAwait(false);
            }

            if (CollabJson.Number(layer, "minScale", 0) > 0 || CollabJson.Number(layer, "maxScale", 0) > 0)
            {
                await SoftAsync($"Visible range of '{named}'", () => caller.BodyAsync("PUT", admin + "/visible-range", new JsonObject
                {
                    ["minScale"] = layer["minScale"]?.DeepClone(), ["maxScale"] = layer["maxScale"]?.DeepClone(),
                }, cancellation)).ConfigureAwait(false);
            }
        }

        // ADR-374: a layer of cameras stays one, and stops being one when its source does. Where its pictures are kept is each
        // server's own: attached ones came with the rows, and a data store is named here by whoever may name one.
        if (CollabJson.Text(layer, "geometryType") == "esriGeometryPoint")
        {
            JsonNode? wanted = Catalog.OrientedImageryProperties.Said(layer["orientedImageryInfo"]);
            JsonObject held = await caller.GetAsync(admin + "/oriented-imagery", cancellation).ConfigureAwait(false);

            if (!JsonNode.DeepEquals(wanted, held["properties"]))
            {
                await SoftAsync($"Oriented imagery of '{named}'", () => caller.BodyAsync(
                    "PUT", admin + "/oriented-imagery", new JsonObject { ["properties"] = wanted?.DeepClone() }, cancellation)).ConfigureAwait(false);
            }
        }

        if (CollabJson.Text(layer, "timeField") is { Length: > 0 } time)
        {
            await SoftAsync($"Time of '{named}'", () => caller.BodyAsync("PUT", admin + "/time-field", new JsonObject { ["field"] = time }, cancellation))
                .ConfigureAwait(false);
        }

        // The layer's own name is unique on this server; its title is what readers see.
        string shown = CollabJson.Text(layer, "title") ?? CollabJson.Text(layer, "name") ?? named;

        if (!string.Equals(shown, named, StringComparison.Ordinal))
        {
            await SoftAsync($"Title of '{named}'", () => caller.BodyAsync("PUT", admin + "/title", new JsonObject { ["title"] = shown }, cancellation))
                .ConfigureAwait(false);
        }
    }

    private async Task RelateAsync(
        string path, List<JsonObject> layers, JsonObject numbers, Dictionary<int, string> names, CancellationToken cancellation)
    {
        List<(JsonObject Origin, JsonObject Related, JsonObject From, JsonObject To)> wanted = [];

        foreach (JsonObject origin in layers)
        {
            foreach (JsonObject from in CollabJson.Objects(origin, "relationships").Where(r => CollabJson.Text(r, "role") == "esriRelRoleOrigin"))
            {
                JsonObject? related = layers.FirstOrDefault(l => CollabJson.Number(l, "layer", -1) == CollabJson.Number(from, "relatedTableId", -2));
                JsonObject? to = related is null ? null : CollabJson.Objects(related, "relationships").FirstOrDefault(r =>
                    CollabJson.Text(r, "role") == "esriRelRoleDestination" && CollabJson.Number(r, "id", -1) == CollabJson.Number(from, "id", -2));

                if (related is not null && to is not null)
                {
                    wanted.Add((origin, related, from, to));
                }
            }
        }

        if (wanted.Count == 0)
        {
            return;
        }

        (_, List<JsonObject> local) = await export.ServiceAsync(path, cancellation).ConfigureAwait(false);
        HashSet<string> have = [.. local.SelectMany(l => CollabJson.Objects(l, "relationships")).Select(r => CollabJson.Text(r, "name")).OfType<string>()];
        string Named(JsonObject layer) =>
            names[(int)CollabJson.Number(numbers, CollabJson.Number(layer, "layer", 0).ToString(CultureInfo.InvariantCulture), 0)];

        foreach ((JsonObject origin, JsonObject related, JsonObject from, JsonObject to) in wanted)
        {
            string name = CollabJson.Text(from, "name") ?? "related";

            if (have.Contains(name))
            {
                continue;
            }

            await SoftAsync($"Relationship '{name}'", () => caller.BodyAsync("POST", "/admin/relationships", new JsonObject
            {
                ["name"] = name,
                ["originLayer"] = Named(origin),
                ["originKey"] = CollabJson.Text(from, "keyField"),
                ["relatedLayer"] = Named(related),
                ["relatedKey"] = CollabJson.Text(to, "keyField"),
                ["cardinality"] = CollabJson.Text(from, "cardinality") == "esriRelCardinalityOneToOne" ? "OneToOne" : "OneToMany",
                ["composite"] = false,
            }, cancellation)).ConfigureAwait(false);
        }
    }

    /// <summary>What the copy offers: reading, and with edits both ways the source's edits and the record of them.</summary>
    private async Task OfferAsync(string name, JsonObject service, bool twoWay, bool whole, CancellationToken cancellation)
    {
        string[] source = (CollabJson.Text(service, "capabilities") ?? "Query").Split(',', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries);
        List<string> offered = ["Query"];

        if (twoWay)
        {
            offered.AddRange(source.Where(c => Editing.Contains(c)));
            offered.Add("ChangeTracking");
        }
        else if (whole)
        {
            // ADR-383: a layer carried in a package is nobody's copy and offers what it offered.
            offered = [.. source.Where(c => c is "Query" or "Extract" or "ChangeTracking" or "Sync" || Editing.Contains(c))];
        }
        else if (source.Contains("Extract"))
        {
            offered.Add("Extract");
        }

        Task<JsonObject> Say(IEnumerable<string> capabilities) => caller.FormAsync(
            $"/rest/admin/services/hosted/{Uri.EscapeDataString(name)}/FeatureServer/updateDefinition", cancellation,
            ("updateDefinition", new JsonObject
            {
                ["capabilities"] = string.Join(',', capabilities),
                ["copyrightText"] = CollabJson.Text(service, "copyrightText") ?? string.Empty,
            }.ToJsonString()));

        try
        {
            await Say(offered).ConfigureAwait(false);
        }
        catch (CollaborationException refused) when (whole && offered.Any(c => c is "ChangeTracking" or "Sync"))
        {
            _notes.Add($"Sync: {refused.Message}");
            await Say(offered.Where(c => c is not ("ChangeTracking" or "Sync"))).ConfigureAwait(false);
        }
    }

    /// <summary>Records who edits a layer from now on, where its source did; what the source recorded came with the rows (ADR-383).</summary>
    private async Task TrackAsync(string name, List<JsonObject> layers, JsonObject numbers, CancellationToken cancellation)
    {
        Dictionary<int, string>? names = null;

        foreach (JsonObject layer in layers.Where(l => CollabJson.Object(l, "editFieldsInfo").Count > 0))
        {
            names ??= await caller.LayerNamesAsync("hosted", name, cancellation).ConfigureAwait(false);
            int number = (int)CollabJson.Number(numbers, CollabJson.Number(layer, "layer", 0).ToString(CultureInfo.InvariantCulture), -1);

            if (names.TryGetValue(number, out string? named))
            {
                await SoftAsync($"Editor tracking of '{named}'", () => caller.SendAsync(
                    new RestRequest("POST", $"/admin/layers/{Uri.EscapeDataString(named)}/editor-tracking"), cancellation)).ConfigureAwait(false);
            }
        }
    }

    // ------------------------------------------------------------------------------------------------------- rows

    private async Task<long> RowsAsync(
        ZipArchive zip, JsonObject layer, string path, int number, JsonObject into, JsonObject since, bool keepOwn, JsonObject ledger,
        CancellationToken cancellation)
    {
        if (layer["rows"] is not JsonArray files)
        {
            return 0;
        }

        string at = $"{path}/{number}";
        string globalId = CollabJson.Text(into, "globalIdField") is { Length: > 0 } g
            ? g : throw new CollaborationException($"The layer '{CollabJson.Text(into, "name")}' here has no GlobalIDs, so its rows cannot be matched.");
        string objectId = CollabJson.Text(into, "objectIdField") ?? "objectid";
        string? theirGlobalId = CollabJson.Text(layer, "globalIdField") is { Length: > 0 } t ? t : null;
        HashSet<string> own = [];
        string key = number.ToString(CultureInfo.InvariantCulture);

        if (since[key] is not null)
        {
            own = CollaborationExport.ChangedIds(
                await export.ChangesAsync(path, number, CollabJson.Number(since, key, 0), ids: true, cancellation).ConfigureAwait(false), globalId);
        }

        HashSet<string> without = new(StringComparer.OrdinalIgnoreCase) { objectId, globalId };

        foreach ((_, JsonNode? tracked) in CollabJson.Object(into, "editFieldsInfo"))
        {
            if (tracked is JsonValue value && value.TryGetValue(out string? column))
            {
                without.Add(column);
            }
        }

        HashSet<string> fields = OwnFields(into).Select(f => CollabJson.Text(f, "name")!).ToHashSet(StringComparer.OrdinalIgnoreCase);
        string? theirObjectId = CollabJson.Text(layer, "objectIdField");
        bool complete = CollabJson.Flag(layer, "complete");
        long wrote = 0;

        if (theirGlobalId is null)
        {
            // Without a name of their own, rows are the layer's whole content or nothing.
            await caller.FormAsync(at + "/deleteFeatures", cancellation, ("where", "1=1")).ConfigureAwait(false);

            foreach (JsonNode? file in files)
            {
                JsonArray rows = [.. RowsOf(zip, file).Select(r => (JsonNode)Mine(r, fields, theirObjectId, null, globalId))];
                await EditAsync(at, "adds", rows, byGlobalId: false, cancellation).ConfigureAwait(false);
                wrote += rows.Count;
            }

            return wrote;
        }

        HashSet<string> sent = new(StringComparer.Ordinal);
        int page = (int)Math.Clamp(CollabJson.Number(into, "maxRecordCount", CollaborationExport.Page), 1, CollaborationExport.Page);

        foreach (JsonNode? file in files)
        {
            foreach (JsonObject[] chunk in RowsOf(zip, file).Chunk(page))
            {
                Dictionary<string, JsonObject> incoming = new(StringComparer.Ordinal);

                foreach (JsonObject row in chunk)
                {
                    if (CollaborationExport.IdOf(CollabJson.Text(CollabJson.Object(row, "attributes"), theirGlobalId)) is { } id)
                    {
                        incoming[id] = row;
                        sent.Add(id);
                    }
                }

                Dictionary<string, JsonObject> here = await HereAsync(at, incoming.Keys, globalId, cancellation).ConfigureAwait(false);
                JsonArray adds = [];
                JsonArray updates = [];

                foreach ((string id, JsonObject row) in incoming)
                {
                    if (keepOwn && own.Contains(id))
                    {
                        continue;
                    }

                    JsonObject mine = Mine(row, fields, theirObjectId, id, globalId);

                    if (!here.TryGetValue(id, out JsonObject? held))
                    {
                        adds.Add(mine);
                    }
                    else if (CollaborationRows.Canonical(held, fields, without) != CollaborationRows.Canonical(mine, fields, without))
                    {
                        // An empty value is said, or the old one would stay.
                        foreach (string field in fields.Where(f => !without.Contains(f) && !Has(mine, f)))
                        {
                            CollabJson.Object(mine, "attributes")[field] = null;
                        }

                        updates.Add(mine);
                    }
                    else
                    {
                        continue;
                    }

                    ledger[id] = CollaborationRows.Hash(mine);
                }

                await EditAsync(at, "adds", adds, byGlobalId: true, cancellation).ConfigureAwait(false);
                await EditAsync(at, "updates", updates, byGlobalId: true, cancellation).ConfigureAwait(false);
                wrote += adds.Count + updates.Count;
            }
        }

        IEnumerable<string> gone = complete
            ? (await EveryIdAsync(at, objectId, globalId, cancellation).ConfigureAwait(false)).Where(id => !sent.Contains(id))
            : CollabJson.Array(layer, "deletes").Select(d => CollaborationExport.IdOf(d?.GetValue<string>())).OfType<string>().Where(id => !sent.Contains(id));

        foreach (string[] chunk in gone.Where(id => !(keepOwn && own.Contains(id))).Chunk(page))
        {
            Dictionary<string, JsonObject> here = await HereAsync(at, chunk, globalId, cancellation).ConfigureAwait(false);

            if (here.Count > 0)
            {
                await caller.FormAsync(at + "/applyEdits", cancellation, ("useGlobalIds", "true"), ("rollbackOnFailure", "true"),
                    ("deletes", new JsonArray([.. here.Keys.Select(id => (JsonNode)$"{{{id}}}")]).ToJsonString())).ConfigureAwait(false);
                wrote += here.Count;
            }
        }

        await AttachmentsAsync(zip, layer, path, number, own, globalId, objectId, cancellation).ConfigureAwait(false);
        return wrote;
    }

    private static bool Has(JsonObject row, string field) =>
        CollabJson.Object(row, "attributes").Any(a => string.Equals(a.Key, field, StringComparison.OrdinalIgnoreCase));

    private static List<JsonObject> RowsOf(ZipArchive zip, JsonNode? file) =>
        Read(zip, file!.GetValue<string>()) is { } bytes && JsonNode.Parse(bytes) is JsonArray rows
            ? [.. rows.OfType<JsonObject>()]
            : throw new CollaborationException("The other server's package is missing rows it lists.");

    /// <summary>A row for this side: its own fields, and its GlobalID under this layer's name for it.</summary>
    private static JsonObject Mine(JsonObject row, HashSet<string> fields, string? theirObjectId, string? id, string globalId)
    {
        JsonObject attributes = [];

        foreach ((string name, JsonNode? value) in CollabJson.Object(row, "attributes"))
        {
            if (fields.Contains(name) && !string.Equals(name, theirObjectId, StringComparison.OrdinalIgnoreCase))
            {
                attributes[name] = value?.DeepClone();
            }
        }

        if (id is not null)
        {
            attributes[globalId] = $"{{{id}}}";
        }

        JsonObject mine = new() { ["attributes"] = attributes };

        if (row["geometry"] is JsonObject geometry)
        {
            mine["geometry"] = geometry.DeepClone();
        }

        return mine;
    }

    /// <summary>The most features asked for by their ids in one where clause.</summary>
    internal const int IdsAtOnce = 150;

    /// <summary>The clause that finds features by their global ids.</summary>
    /// <param name="globalId">The field.</param>
    /// <param name="ids">The ids, without braces; <see cref="IdsAtOnce"/> at most.</param>
    /// <returns>The clause.</returns>
    internal static string AnyOf(string globalId, IEnumerable<string> ids) => $"{globalId} IN ({string.Join(',', ids.Select(i => $"'{{{i}}}'"))})";

    private async Task<Dictionary<string, JsonObject>> HereAsync(
        string at, IReadOnlyCollection<string> ids, string globalId, CancellationToken cancellation)
    {
        Dictionary<string, JsonObject> found = new(StringComparer.Ordinal);

        // A where clause has a length it is refused past (8,000 characters), and an id takes 41 of them: a page of 500 did not
        // fit, which a layer of 100,000 kept the same between two machines found on 2026-12-30.
        foreach (string[] some in ids.Chunk(IdsAtOnce))
        {
            JsonObject answer = await caller.FormAsync(
                at + "/query", cancellation, ("where", AnyOf(globalId, some)), ("outFields", "*"),
                ("returnGeometry", "true"), ("returnZ", "true"), ("returnM", "true"), ("returnTrueCurves", "true")).ConfigureAwait(false);

            foreach (JsonObject row in CollabJson.Objects(answer, "features"))
            {
                if (CollaborationExport.IdOf(CollabJson.Text(CollabJson.Object(row, "attributes"), globalId)) is { } id)
                {
                    found[id] = row;
                }
            }
        }

        return found;
    }

    private async Task<List<string>> EveryIdAsync(string at, string objectId, string globalId, CancellationToken cancellation)
    {
        List<string> ids = [];

        for (long last = long.MinValue; ;)
        {
            JsonObject page = await caller.FormAsync(
                at + "/query", cancellation, ("where", last == long.MinValue ? "1=1" : $"{objectId} > {last}"), ("orderByFields", $"{objectId} ASC"),
                ("outFields", $"{objectId},{globalId}"), ("returnGeometry", "false")).ConfigureAwait(false);
            JsonArray rows = CollabJson.Array(page, "features");

            if (rows.Count == 0)
            {
                return ids;
            }

            foreach (JsonObject row in rows.OfType<JsonObject>())
            {
                if (CollaborationExport.IdOf(CollabJson.Text(CollabJson.Object(row, "attributes"), globalId)) is { } id)
                {
                    ids.Add(id);
                }
            }

            last = CollabJson.Number(CollabJson.Object(rows[^1], "attributes"), objectId, long.MaxValue);
        }
    }

    private async Task EditAsync(string at, string kind, JsonArray rows, bool byGlobalId, CancellationToken cancellation)
    {
        if (rows.Count == 0)
        {
            return;
        }

        JsonObject answer = await caller.FormAsync(
            at + "/applyEdits", cancellation, (kind, rows.ToJsonString()), ("useGlobalIds", byGlobalId ? "true" : "false"),
            ("rollbackOnFailure", "false")).ConfigureAwait(false);
        List<JsonObject> refused = [.. CollabJson.Objects(answer, kind == "adds" ? "addResults" : "updateResults").Where(r => !CollabJson.Flag(r, "success"))];

        if (refused.Count > 0)
        {
            JsonObject error = CollabJson.Object(refused[0], "error");
            throw new CollaborationException(
                $"{refused.Count} of {rows.Count} rows were refused here. The first: "
                + (CollabJson.Text(error, "description") ?? CollabJson.Text(error, "message") ?? "no reason given") + ".");
        }
    }

    private async Task AttachmentsAsync(
        ZipArchive zip, JsonObject layer, string path, int number, HashSet<string> own, string globalId, string objectId,
        CancellationToken cancellation)
    {
        List<JsonObject> sent = [.. CollabJson.Objects(layer, "attachments")];
        JsonArray? listed = layer["attachmentsListed"] as JsonArray;

        if (sent.Count == 0 && listed is null)
        {
            return;
        }

        static string Key(JsonObject a) =>
            $"{CollaborationExport.IdOf(CollabJson.Text(a, "parent"))}|{CollabJson.Text(a, "name")}|{CollabJson.Number(a, "size", 0)}";

        List<JsonObject> here = [.. (await export.ListedAsync(path, number, cancellation).ConfigureAwait(false)).OfType<JsonObject>()];

        async Task RemoveAsync(JsonObject one) => await caller.FormAsync(
            $"{path}/{number}/{CollabJson.Number(one, "parentId", 0)}/deleteAttachments", cancellation,
            ("attachmentIds", CollabJson.Number(one, "id", 0).ToString(CultureInfo.InvariantCulture))).ConfigureAwait(false);

        foreach (JsonObject[] chunk in sent.Chunk(200))
        {
            Dictionary<string, JsonObject> parents = await HereAsync(
                $"{path}/{number}", [.. chunk.Select(a => CollaborationExport.IdOf(CollabJson.Text(a, "parent"))).OfType<string>().Distinct()], globalId,
                cancellation).ConfigureAwait(false);

            foreach (JsonObject one in chunk)
            {
                JsonObject? same = here.FirstOrDefault(h => CollabJson.Flag(one, "replace")
                    ? CollaborationExport.IdOf(CollabJson.Text(h, "parent")) == CollaborationExport.IdOf(CollabJson.Text(one, "parent"))
                        && CollabJson.Text(h, "name") == CollabJson.Text(one, "name")
                    : Key(h) == Key(one));

                if (same is not null && !CollabJson.Flag(one, "replace"))
                {
                    continue;
                }

                if (CollaborationExport.IdOf(CollabJson.Text(one, "parent")) is not { } parent || !parents.TryGetValue(parent, out JsonObject? row))
                {
                    continue;
                }

                if (same is not null)
                {
                    if (Read(zip, CollabJson.Text(one, "entry")!) is { } newer
                        && (await caller.SendAsync(new RestRequest(
                            "GET", $"{path}/{number}/{CollabJson.Number(same, "parentId", 0)}/attachments/{CollabJson.Number(same, "id", 0)}"), cancellation)
                            .ConfigureAwait(false)).Body.AsSpan().SequenceEqual(newer))
                    {
                        continue;
                    }

                    await RemoveAsync(same).ConfigureAwait(false);
                    here.Remove(same);
                }

                List<(string, string)> fields = [];

                if (CollabJson.Text(one, "keywords") is { Length: > 0 } words)
                {
                    fields.Add(("keywords", words));
                }

                await caller.FileAsync(
                    $"{path}/{number}/{CollabJson.Number(CollabJson.Object(row, "attributes"), objectId, 0)}/addAttachment",
                    new RestFile("attachment", CollabJson.Text(one, "name") ?? "attachment", CollabJson.Text(one, "type") ?? "application/octet-stream",
                        Read(zip, CollabJson.Text(one, "entry")!) ?? []), cancellation, [.. fields]).ConfigureAwait(false);
            }
        }

        if (listed is null)
        {
            return;
        }

        HashSet<string> kept = [.. listed.OfType<JsonObject>().Select(Key)];

        // One added here since the last synchronisation is this side's to send, not the other's to remove.
        foreach (JsonObject one in here.Where(h => !kept.Contains(Key(h)) && !own.Contains(CollaborationExport.IdOf(CollabJson.Text(h, "parent")) ?? string.Empty)))
        {
            await RemoveAsync(one).ConfigureAwait(false);
        }
    }

    // ----------------------------------------------------------------------------------------------------- removal

    /// <summary>Removes an item that is no longer sent.</summary>
    public async Task RemoveAsync(CollabItem item, CancellationToken cancellation)
    {
        if (await ItemAsync(item.Local, cancellation).ConfigureAwait(false) is not { } here)
        {
            return;
        }

        if (item.Form == "copy" && caller.HostedService(CollabJson.Text(here, "url")) is { } service)
        {
            await caller.SendAsync(new RestRequest("DELETE", $"/admin/featureservices/{Uri.EscapeDataString(service.Name)}",
                new Dictionary<string, string> { ["folder"] = service.Folder ?? string.Empty, ["drop"] = "true" }), cancellation).ConfigureAwait(false);
            return;
        }

        await caller.FormAsync(
            CollaborationCaller.OwnerPath(CollabJson.Text(here, "owner") ?? caller.Name, item.Local.ToString("N")) + "/delete", cancellation)
            .ConfigureAwait(false);
    }
}
