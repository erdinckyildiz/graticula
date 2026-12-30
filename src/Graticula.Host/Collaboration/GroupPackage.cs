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
using Graticula.Host.Collaboration;
using Graticula.Platform.Catalog;

namespace Graticula.Host;

/// <summary>What was asked of a group's package.</summary>
/// <param name="Import">Whether items are put into the group rather than taken from it.</param>
/// <param name="Group">The group.</param>
/// <param name="GroupTitle">Its title.</param>
/// <param name="Items">The only items meant, or none for all.</param>
/// <param name="Package">For an import, the package's item.</param>
/// <param name="Overwrite">For an import, whether an item that is here is replaced.</param>
/// <param name="Keep">For an import, whether the package's item is kept afterwards.</param>
/// <param name="Folder">The folder: an id, <c>/</c> for none, or a name.</param>
/// <param name="FolderByName">Whether <paramref name="Folder"/> is a name, made when it is not there.</param>
/// <param name="Receiver">For an import, whose content the items go into, when not the caller's.</param>
/// <param name="FileName">For an export, the package's name.</param>
internal sealed record GroupPackageAsk(
    bool Import, Guid Group, string GroupTitle, IReadOnlyList<string> Items, string? Package = null, bool Overwrite = false, bool Keep = false,
    string? Folder = null, bool FolderByName = false, string? Receiver = null, string? FileName = null)
{
    public JsonObject Written() => new()
    {
        ["import"] = Import, ["group"] = Group.ToString("N"), ["groupTitle"] = GroupTitle,
        ["items"] = new JsonArray([.. Items.Select(i => (JsonNode)i)]), ["package"] = Package, ["overwrite"] = Overwrite, ["keep"] = Keep,
        ["folder"] = Folder, ["folderByName"] = FolderByName, ["receiver"] = Receiver, ["fileName"] = FileName,
    };

    public static GroupPackageAsk Read(JsonObject said) => new(
        CollabJson.Flag(said, "import"), Guid.Parse(CollabJson.Text(said, "group")!), CollabJson.Text(said, "groupTitle") ?? string.Empty,
        [.. CollabJson.Array(said, "items").Select(i => i!.GetValue<string>())], CollabJson.Text(said, "package"), CollabJson.Flag(said, "overwrite"),
        CollabJson.Flag(said, "keep"), CollabJson.Text(said, "folder"), CollabJson.Flag(said, "folderByName"), CollabJson.Text(said, "receiver"),
        CollabJson.Text(said, "fileName"));
}

/// <summary>What became of each item, as <c>itemsExported</c> or <c>itemsImported</c> and their companions say it.</summary>
internal sealed class GroupPackageOutcome(bool import)
{
    public JsonArray Done { get; } = [];

    public JsonArray Skipped { get; } = [];

    public JsonArray Failed { get; } = [];

    public static JsonObject Line(string id, string? title, string? type, string? why = null, IReadOnlyList<string>? notes = null)
    {
        JsonObject line = new() { ["itemId"] = id, ["title"] = title, ["type"] = type };

        if (why is not null)
        {
            line["reason"] = why;
        }

        if (notes is { Count: > 0 })
        {
            line["notes"] = new JsonArray([.. notes.Select(n => (JsonNode)n)]);
        }

        return line;
    }

    public JsonObject Written() => new()
    {
        [import ? "itemsImported" : "itemsExported"] = Done.DeepClone(),
        ["itemsSkipped"] = Skipped.DeepClone(),
        [import ? "itemsFailedImport" : "itemsFailedExport"] = Failed.DeepClone(),
    };
}

/// <summary>
/// A group's items in one file, and the items of such a file in a group — ADR-383, ArcGIS Enterprise's <c>export</c> and
/// <c>import</c> of a group. The file is a zip: <c>manifest.json</c>, and for each item the package a collaboration would have
/// sent (ADR-372 §5.5).
/// </summary>
/// <remarks>
/// <b>Every item is read and written as the member who asked, through the doors a client uses</b>, so a package holds nothing
/// they could not have copied by hand and an import makes nothing they could not have made. An item keeps its id where that id
/// is free (<see cref="ItemIds"/>); what is written in a map or an app is changed only where a service's address is.
/// </remarks>
internal sealed class GroupPackage(CollaborationCaller caller, string scratch, long most)
{
    public const string ManifestName = "manifest.json";

    /// <summary>What is said of a file that is an export package of something else.</summary>
    public const string NotOurs =
        "This file is not an export package made by Graticula. A package made by ArcGIS Enterprise is written in a form Esri does not publish, so it cannot be read here.";

    /// <summary>The largest item a package carries: 1 GB, as ArcGIS's.</summary>
    private const long MostOfOne = 1024L * 1024 * 1024;

    /// <summary>The space left on the disk below which nothing more is written.</summary>
    private const long Spare = 512L * 1024 * 1024;

    private readonly CollaborationExport _export = new(caller);

    // ------------------------------------------------------------------------------------------------------ what goes

    /// <summary>An item of a group, and how it is carried; or why it is not.</summary>
    internal sealed record Offer(JsonObject Item, string? Form, string? Why)
    {
        public string Id => CollabJson.Text(Item, "id")!;

        public string Title => CollabJson.Text(Item, "title") ?? Id;

        public string Type => CollabJson.Text(Item, "type") ?? string.Empty;

        /// <summary>Layers, then files, then maps, then apps: an address is known before what names it is written.</summary>
        public int Rank => Form == "copy" ? 0 : Form == "reference" ? 1 : Type is "Web Map" or "Web Scene" ? 3 : Documents.AppOfType(Type) is null ? 2 : 4;
    }

    private static bool Keyed(JsonObject item, string word) =>
        CollabJson.Array(item, "typeKeywords").Any(k => k is JsonValue value && value.TryGetValue(out string? text) && text == word);

    /// <summary>Which of a group's items a package can carry, and why each other cannot be.</summary>
    /// <param name="group">The group.</param>
    /// <param name="administrator">Whether the caller manages everybody's content.</param>
    /// <param name="cancellation">Cancellation.</param>
    /// <returns>The items, in the order they are packed.</returns>
    public async Task<List<Offer>> OffersAsync(Guid group, bool administrator, CancellationToken cancellation)
    {
        List<Offer> offers = [];

        foreach (JsonObject item in await _export.GroupItemsAsync(group, cancellation).ConfigureAwait(false))
        {
            (string? form, string? why) = await FormAsync(item, administrator, cancellation).ConfigureAwait(false);
            offers.Add(new Offer(item, form, why));
        }

        return [.. offers.OrderBy(o => o.Rank).ThenBy(o => o.Title, StringComparer.OrdinalIgnoreCase)];
    }

    private async Task<(string? Form, string? Why)> FormAsync(JsonObject item, bool administrator, CancellationToken cancellation)
    {
        string type = CollabJson.Text(item, "type") ?? string.Empty;
        string? url = CollabJson.Text(item, "url") is { Length: > 0 } said ? said : null;

        if (_export.IsHostedLayer(item))
        {
            if (Keyed(item, "3DObject"))
            {
                return (null, "A 3D object layer is not carried. Its scene layer is, when that is in the group.");
            }

            if (Keyed(item, "View Service"))
            {
                return (null, "A view shows another layer's features. Export that layer, and make the view again where it is imported.");
            }

            if (!Keyed(item, "Hosted Service"))
            {
                // An item that only names the layer's address is not the layer: it goes as an address, and follows the layer's where that went too.
                if ((await caller.MaybeAsync($"/content/documents/{CollabJson.Text(item, "id")}", cancellation).ConfigureAwait(false))?.Json is JsonObject)
                {
                    return ("reference", null);
                }

                return (null, "Its data is in a database of its own, which this server only reads. Only hosted layers are carried.");
            }

            (_, _, string path) = caller.HostedService(url)!.Value;
            JsonObject service = await caller.GetAsync(path, cancellation).ConfigureAwait(false);

            if (service["controllerDatasetLayers"] is not null)
            {
                return (null, "A utility network or a parcel fabric is not carried: its rules and its topology belong to this server.");
            }

            bool mine = administrator || string.Equals(CollabJson.Text(item, "owner"), caller.Name, StringComparison.OrdinalIgnoreCase);
            return mine || (CollabJson.Text(service, "capabilities") ?? string.Empty).Split(',', StringSplitOptions.TrimEntries).Contains("Extract")
                ? ("copy", null)
                : (null, "Its owner does not let others export its data.");
        }

        if (type is "Scene Service" or "3DTiles Service" && Keyed(item, "Hosted Service"))
        {
            return ("item", null);
        }

        if (Documents.AppOfType(type) is { } app)
        {
            // A link to a service of this server's names what is not in the package; one elsewhere goes as it is.
            return Documents.IsLink(app) && app.ArcGisType != "Document Link" ? ("reference", null) : ("item", null);
        }

        if (type == "Web Map")
        {
            return ("item", null);
        }

        if (type == Documents.ExportPackageKind.ArcGisType)
        {
            return (null, "An export package is not put inside another.");
        }

        return Documents.Accepted.Concat(Documents.Data).Concat(Documents.Analysis).Concat(Documents.Exports).Any(k => k.ArcGisType == type)
            ? ("item", null)
            : (null, "This kind of item is not carried in an export package.");
    }

    // --------------------------------------------------------------------------------------------------------- export

    /// <summary>Writes a package.</summary>
    /// <param name="ask">What was asked.</param>
    /// <param name="offers">The group's items.</param>
    /// <param name="file">The file to write.</param>
    /// <param name="outcome">What became of each item.</param>
    /// <param name="source">What the package says of where it comes from.</param>
    /// <param name="progress">Told how far along it is, from 0 to 100.</param>
    /// <param name="cancellation">Cancellation.</param>
    public async Task ExportAsync(
        GroupPackageAsk ask, IReadOnlyList<Offer> offers, string file, GroupPackageOutcome outcome, JsonObject source, Func<int, Task> progress,
        CancellationToken cancellation)
    {
        HashSet<string> wanted = [.. ask.Items];
        List<Offer> chosen = [.. offers.Where(o => wanted.Count == 0 || wanted.Remove(o.Id))];

        foreach (string missing in wanted.Where(w => ask.Items.Contains(w)))
        {
            outcome.Skipped.Add(GroupPackageOutcome.Line(missing, null, null, "It is not in this group."));
        }

        JsonArray items = [];
        Directory.CreateDirectory(Path.GetDirectoryName(file)!);

        await using (FileStream to = File.Create(file))
        using (ZipArchive zip = new(to, ZipArchiveMode.Create))
        {
            long written = 0;

            for (int at = 0; at < chosen.Count; at++)
            {
                Offer one = chosen[at];

                if (one.Form is null)
                {
                    outcome.Skipped.Add(GroupPackageOutcome.Line(one.Id, one.Title, one.Type, one.Why));
                    continue;
                }

                string part = Path.Combine(scratch, $"{Guid.NewGuid():N}.item");

                try
                {
                    Room();
                    JsonObject packed = await _export.PackAsync(
                        part, one.Item, one.Form, twoWay: false, [], one.Form == "reference" ? CollabJson.Text(one.Item, "url") : null,
                        new JsonObject { ["whole"] = true }, cancellation).ConfigureAwait(false);
                    long size = new FileInfo(part).Length;

                    if (one.Form == "item" && packed["data"] is null && CollabJson.Text(one.Item, "url") is not { Length: > 0 })
                    {
                        throw new CollaborationException("Its content could not be read, or is larger than 256 MB.");
                    }

                    if (size > MostOfOne)
                    {
                        throw new CollaborationException("It is larger than 1 GB, the most a package holds of one item.");
                    }

                    if (written + size > most)
                    {
                        throw new CollaborationException(
                            $"The package would be larger than {(most / 1048576).ToString(CultureInfo.InvariantCulture)} MB. Export the items in more than one package.");
                    }

                    await using (Stream entry = zip.CreateEntry($"items/{one.Id}.zip", CompressionLevel.NoCompression).Open())
                    await using (FileStream from = File.OpenRead(part))
                    {
                        await from.CopyToAsync(entry, cancellation).ConfigureAwait(false);
                    }

                    written += size;
                    items.Add(new JsonObject
                    {
                        ["id"] = one.Id, ["type"] = one.Type, ["title"] = one.Title, ["size"] = size, ["form"] = one.Form,
                        ["created"] = one.Item["created"]?.DeepClone(), ["modified"] = one.Item["modified"]?.DeepClone(),
                    });
                    outcome.Done.Add(GroupPackageOutcome.Line(one.Id, one.Title, one.Type));
                }
                catch (CollaborationException refused)
                {
                    outcome.Failed.Add(GroupPackageOutcome.Line(one.Id, one.Title, one.Type, refused.Message));
                }
                finally
                {
                    File.Delete(part);
                }

                await progress((at + 1) * 95 / chosen.Count).ConfigureAwait(false);
            }

            JsonObject manifest = new()
            {
                ["format"] = "graticula-group-package",
                ["packageVersion"] = "1.0",
                ["packageCreated"] = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds(),
                ["fileName"] = Path.GetFileNameWithoutExtension(ask.FileName),
                ["source"] = source.DeepClone(),
                ["group"] = new JsonObject { ["id"] = ask.Group.ToString("N"), ["title"] = ask.GroupTitle },
                ["items"] = items,
            };
            await using Stream head = zip.CreateEntry(ManifestName, CompressionLevel.Fastest).Open();
            await head.WriteAsync(Encoding.UTF8.GetBytes(manifest.ToJsonString()), cancellation).ConfigureAwait(false);
        }
    }

    private void Room()
    {
        long free;

        try
        {
            free = new DriveInfo(Path.GetFullPath(scratch)).AvailableFreeSpace;
        }
        catch (Exception unknown) when (unknown is ArgumentException or IOException or UnauthorizedAccessException)
        {
            return;
        }

        if (free < Spare)
        {
            throw new CollaborationException("The server's disk is nearly full, so nothing more was written. Free some space and try again.", 507);
        }
    }

    // --------------------------------------------------------------------------------------------------------- import

    /// <summary>Reads what a package says it holds; throws for one that is not ours.</summary>
    public static JsonObject Manifest(string file)
    {
        try
        {
            using ZipArchive zip = ZipFile.OpenRead(file);

            if (zip.GetEntry(ManifestName) is { Length: > 0 and < 64 * 1024 * 1024 } entry)
            {
                using Stream from = entry.Open();

                if (JsonNode.Parse(from) is JsonObject manifest && CollabJson.Text(manifest, "format") == "graticula-group-package")
                {
                    return CollabJson.Text(manifest, "packageVersion") is { } version && version.StartsWith("1.", StringComparison.Ordinal)
                        ? manifest
                        : throw new CollaborationException("This package was made by a newer version of Graticula. Upgrade this server to import it.");
                }
            }
        }
        catch (Exception broken) when (broken is InvalidDataException or JsonException)
        {
            // Said below: what cannot be read is not one of ours.
        }

        throw new CollaborationException(NotOurs);
    }

    /// <summary>What a package holds and what importing it would do, as <c>importPreview</c> answers it.</summary>
    public async Task<JsonObject> PreviewAsync(JsonObject manifest, string packageItem, int start, int num, CancellationToken cancellation)
    {
        List<JsonObject> items = [.. CollabJson.Objects(manifest, "items")];
        JsonObject source = CollabJson.Object(manifest, "source");
        JsonArray results = [];

        foreach (JsonObject one in items.Skip(start - 1).Take(num))
        {
            results.Add(new JsonObject
            {
                ["id"] = one["id"]?.DeepClone(), ["type"] = one["type"]?.DeepClone(), ["title"] = one["title"]?.DeepClone(), ["size"] = one["size"]?.DeepClone(),
                ["exists"] = Guid.TryParse(CollabJson.Text(one, "id"), out Guid id) && await HereAsync(id, cancellation).ConfigureAwait(false) is not null,
                ["canImport"] = true, ["created"] = one["created"]?.DeepClone(), ["modified"] = one["modified"]?.DeepClone(),
            });
        }

        int after = start - 1 + results.Count;
        return new JsonObject
        {
            ["packageSummary"] = new JsonObject
            {
                ["id"] = packageItem, ["fileName"] = manifest["fileName"]?.DeepClone(), ["packageVersion"] = manifest["packageVersion"]?.DeepClone(),
                ["packageCreated"] = manifest["packageCreated"]?.DeepClone(), ["groupTitle"] = CollabJson.Text(CollabJson.Object(manifest, "group"), "title"),
                ["sourcePortalInfo"] = new JsonObject
                {
                    ["httpsUrl"] = source["url"]?.DeepClone(), ["name"] = source["name"]?.DeepClone(), ["version"] = source["version"]?.DeepClone(),
                    ["portalId"] = source["portalId"]?.DeepClone(), ["isPortal"] = true,
                },
            },
            ["total"] = items.Count, ["start"] = start, ["num"] = results.Count, ["nextStart"] = after < items.Count ? after + 1 : -1, ["results"] = results,
        };
    }

    private async Task<JsonObject?> HereAsync(Guid id, CancellationToken cancellation) =>
        (await caller.MaybeAsync($"/sharing/rest/content/items/{id:N}", cancellation, ("f", "json")).ConfigureAwait(false))?.Json as JsonObject;

    /// <summary>Puts a package's items here and shares each with the group.</summary>
    /// <param name="ask">What was asked.</param>
    /// <param name="file">The package.</param>
    /// <param name="administrator">Whether the caller manages everybody's content.</param>
    /// <param name="outcome">What became of each item.</param>
    /// <param name="progress">Told how far along it is, from 0 to 100.</param>
    /// <param name="cancellation">Cancellation.</param>
    public async Task ImportAsync(
        GroupPackageAsk ask, string file, bool administrator, GroupPackageOutcome outcome, Func<int, Task> progress, CancellationToken cancellation)
    {
        JsonObject manifest = Manifest(file);
        HashSet<string> wanted = [.. ask.Items];
        List<JsonObject> chosen = [.. CollabJson.Objects(manifest, "items").Where(i => wanted.Count == 0 || wanted.Remove(CollabJson.Text(i, "id") ?? string.Empty))];

        foreach (string missing in wanted)
        {
            outcome.Skipped.Add(GroupPackageOutcome.Line(missing, null, null, "It is not in this package."));
        }

        string? folder = ask.Receiver is null ? await FolderAsync(ask, cancellation).ConfigureAwait(false) : null;
        CollaborationImport import = new(caller, _export);
        List<CollabPair> pairs = [];
        using ZipArchive zip = ZipFile.OpenRead(file);

        for (int at = 0; at < chosen.Count; at++)
        {
            JsonObject one = chosen[at];
            string id = CollabJson.Text(one, "id") ?? string.Empty;
            string? title = CollabJson.Text(one, "title");
            string? type = CollabJson.Text(one, "type");

            try
            {
                CollabApplied? made = await OneAsync(ask, zip, id, administrator, import, folder, pairs, outcome, title, type, cancellation).ConfigureAwait(false);

                if (made is not null)
                {
                    pairs.AddRange(made.Pairs);
                    string here = made.Item.ToString("N");
                    List<string> notes = [.. made.Notes];

                    if (here != id)
                    {
                        notes.Insert(0, "Its id was already used here, so it has a new one. Items of this package that name it were changed to match.");
                    }

                    if (ask.Receiver is not null)
                    {
                        await GiveAsync(ask, here, notes, cancellation).ConfigureAwait(false);
                    }

                    outcome.Done.Add(GroupPackageOutcome.Line(here, title, type, notes: notes));
                }
            }
            catch (CollaborationException refused)
            {
                outcome.Failed.Add(GroupPackageOutcome.Line(id, title, type, refused.Message));
            }

            await progress((at + 1) * 95 / chosen.Count).ConfigureAwait(false);
        }
    }

    private async Task<string?> FolderAsync(GroupPackageAsk ask, CancellationToken cancellation) =>
        ask.Folder is not { Length: > 0 } folder || folder == "/" ? null
        : ask.FolderByName ? await new CollaborationImport(caller, _export).FolderAsync(folder, cancellation).ConfigureAwait(false)
        : folder;

    private async Task GiveAsync(GroupPackageAsk ask, string item, List<string> notes, CancellationToken cancellation)
    {
        try
        {
            await caller.FormAsync(
                CollaborationCaller.OwnerPath(caller.Name, item) + "/reassign", cancellation, ("targetUsername", ask.Receiver!),
                ("targetFoldername", ask.Folder ?? "/")).ConfigureAwait(false);
        }
        catch (CollaborationException refused)
        {
            notes.Add(refused.Message);
        }
    }

    private async Task<CollabApplied?> OneAsync(
        GroupPackageAsk ask, ZipArchive zip, string id, bool administrator, CollaborationImport import, string? folder, List<CollabPair> pairs,
        GroupPackageOutcome outcome, string? title, string? type, CancellationToken cancellation)
    {
        if (!Guid.TryParse(id, out Guid item) || zip.GetEntry($"items/{id}.zip") is not { } entry)
        {
            throw new CollaborationException("The package lists it but does not hold it.");
        }

        Room();
        string part = Path.Combine(scratch, $"{Guid.NewGuid():N}.item");

        try
        {
            await using (Stream from = entry.Open())
            await using (FileStream to = File.Create(part))
            {
                await from.CopyToAsync(to, cancellation).ConfigureAwait(false);
            }

            using ZipArchive packed = ZipFile.OpenRead(part);
            JsonObject package = CollaborationImport.Describe(packed);
            JsonObject? here = await HereAsync(item, cancellation).ConfigureAwait(false);

            if (here is not null)
            {
                string? hereUrl = CollabJson.Text(here, "url");

                // A map later in the package that names this layer by its address finds the one that is here.
                if (hereUrl is { Length: > 0 } && CollabJson.Text(package, "url") is { Length: > 0 } theirs)
                {
                    pairs.Add(new CollabPair(CollaborationImport.BaseOf(theirs), CollaborationImport.BaseOf(hereUrl)));
                }

                if (!ask.Overwrite)
                {
                    outcome.Skipped.Add(GroupPackageOutcome.Line(id, title, type, "It is already here, and replacing what is here was not asked for."));
                    return null;
                }

                if (CollabJson.Text(here, "type") != type)
                {
                    throw new CollaborationException($"The item with this id here is of another kind ({CollabJson.Text(here, "type")}), so it was not replaced.");
                }

                if (!administrator && !string.Equals(CollabJson.Text(here, "owner"), caller.Name, StringComparison.OrdinalIgnoreCase))
                {
                    throw new CollaborationException("It is here and belongs to somebody else, so it was not replaced.", 403);
                }

                if (CollabJson.Text(package, "form") == "copy"
                    && (caller.HostedService(hereUrl) is not { Folder: "hosted" } || !Keyed(here, "Hosted Service")))
                {
                    throw new CollaborationException("The layer here is not a hosted one, so its features were not replaced.");
                }
            }

            if (CollabJson.Text(package, "form") == "reference" && CollabJson.Text(package, "address") is { } address)
            {
                package["address"] = CollaborationImport.Rewrite(address + "/", pairs).TrimEnd('/');
            }

            Task<CollabApplied> Apply() => import.ApplyAsync(
                packed, package, here is null ? null : item, ask.Group, folder, pairs, [], keepOwn: false, rowsOnly: false, cancellation);

            if (here is not null || await caller.IsItemIdUsedAsync(item, cancellation).ConfigureAwait(false))
            {
                return await Apply().ConfigureAwait(false);
            }

            try
            {
                using (ItemIds.Keep(item))
                {
                    return await Apply().ConfigureAwait(false);
                }
            }
            catch (CollaborationException taken) when (taken.Status is 409 or >= 500)
            {
                // The id is in use where this organization's connection does not look: another organization's item.
                return await Apply().ConfigureAwait(false);
            }
        }
        finally
        {
            File.Delete(part);
        }
    }
}
