using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json.Nodes;
using System.Threading;
using System.Threading.Tasks;
using Graticula.Platform.Catalog;

namespace Graticula.Host.Collaboration;

/// <summary>An item this side sends, as it is now.</summary>
/// <param name="Item">The item, as the group's search answered it.</param>
/// <param name="Form"><c>item</c>, <c>copy</c> or <c>reference</c>.</param>
/// <param name="TwoWay">Whether a copy carries edits both ways.</param>
/// <param name="Stamp">What it is like, but for its rows.</param>
/// <param name="DataStamp">What its rows are like, empty when it is sent without them.</param>
/// <param name="Problem">Why it cannot be read now, or null.</param>
/// <param name="Portal">The deployment it first came from.</param>
/// <param name="Source">That deployment's name.</param>
internal sealed record CollabOffer(
    JsonObject Item, string Form, bool TwoWay, string Stamp, string DataStamp, string? Problem, string Portal, string Source)
{
    public string Id => CollabJson.Text(Item, "id")!;

    public string Title => CollabJson.Text(Item, "title") ?? Id;

    public string Kind => CollabJson.Text(Item, "type") ?? string.Empty;

    /// <summary>Services before the maps that draw them, and maps before the apps that show those.</summary>
    public int Rank => Form is "copy" or "reference" ? 0 : Kind is "Web Map" or "Web Scene" ? 2 : Documents.AppOfType(Kind) is null ? 1 : 3;
}

/// <summary>
/// One workspace's group on this side, as one participant meets it: what is sent to them and in what form, what they sent, and
/// the record of both — ADR-372 §5.5. The host has one for each guest and a guest has one for its host, and both work alike.
/// </summary>
internal sealed class CollaborationShelf
{
    private readonly CollaborationStore _store;
    private readonly string _key;

    public CollaborationShelf(
        CollaborationStore store, CollaborationCaller caller, Collab collaboration, CollabWorkspace workspace, CollabLink mine, string here,
        string hereName, string peer, string peerName, string key)
    {
        _store = store;
        _key = key;
        Caller = caller;
        Collaboration = collaboration;
        Workspace = workspace;
        Mine = mine;
        Here = here;
        HereName = hereName;
        Peer = peer;
        PeerName = peerName;
        Export = new CollaborationExport(caller);
        Import = new CollaborationImport(caller, Export);
    }

    public CollaborationCaller Caller { get; }

    public CollaborationExport Export { get; }

    public CollaborationImport Import { get; }

    public Collab Collaboration { get; }

    public CollabWorkspace Workspace { get; }

    /// <summary>This side's link.</summary>
    public CollabLink Mine { get; }

    /// <summary>This deployment, and the one on the other end.</summary>
    public string Here { get; }

    public string HereName { get; }

    public string Peer { get; }

    public string PeerName { get; }

    /// <summary>What was sent to and received from the other end.</summary>
    public List<CollabItem> Records { get; private set; } = [];

    public async Task ReadAsync(CancellationToken cancellation) =>
        Records = [.. (await _store.ItemsAsync(Workspace.Id, cancellation).ConfigureAwait(false)).Where(r => r.Peer == Peer)];

    public CollabItem? Sent(string item) => Records.FirstOrDefault(r => !r.Received && r.Local.ToString("N") == item);

    public CollabItem? Received(string item) => Records.FirstOrDefault(r => r.Received && string.Equals(r.PeerItem, item, StringComparison.OrdinalIgnoreCase));

    private async Task KeepAsync(CollabItem record, CancellationToken cancellation)
    {
        Records.RemoveAll(r => r.Local == record.Local);
        Records.Add(record);
        await _store.SaveAsync(record, cancellation).ConfigureAwait(false);
    }

    public async Task ForgetAsync(CollabItem record, CancellationToken cancellation)
    {
        Records.Remove(record);
        await _store.DeleteItemAsync(Workspace.Id, Peer, record.Local, cancellation).ConfigureAwait(false);

        if (CollabJson.Text(record.State, "shared") is { } path)
        {
            await _store.DeleteReferencesAsync(Workspace.Id, Peer, HashOf(SharedKey(path)), cancellation).ConfigureAwait(false);
        }
    }

    // ----------------------------------------------------------------------------------------------------- sending

    private string FormOf(JsonObject item)
    {
        string type = CollabJson.Text(item, "type") ?? string.Empty;
        string? url = CollabJson.Text(item, "url") is { Length: > 0 } said ? said : null;

        if (Export.IsHostedLayer(item) && !Keyed(item, "3DObject"))
        {
            return Mine.Copies ? "copy" : "reference";
        }

        // A hosted scene is a file with a service in front of it: sent as a copy it is the file.
        if (type is "Scene Service" or "3DTiles Service" && Keyed(item, "Hosted Service"))
        {
            return Mine.Copies ? "item" : "reference";
        }

        return url is not null && (type.EndsWith("Service", StringComparison.Ordinal) || type.EndsWith("Layer", StringComparison.Ordinal)
            || type is "WMS" or "WFS" or "WMTS" or "OGCFeatureServer" or "KML" && CollabJson.Number(item, "size", -1) <= 0) ? "reference" : "item";
    }

    private static bool Keyed(JsonObject item, string word) =>
        CollabJson.Array(item, "typeKeywords").Any(k => k is JsonValue value && value.TryGetValue(out string? text) && text == word);

    private static bool Written(JsonObject item) =>
        CollabJson.Text(item, "type") is "Web Map" or "Web Scene" || Documents.AppOfType(CollabJson.Text(item, "type")) is not null;

    /// <summary>What this side sends the other end, as it is now.</summary>
    /// <param name="only">The one item asked about, or null for all.</param>
    /// <param name="cancellation">Cancellation.</param>
    public async Task<List<CollabOffer>> OffersAsync(string? only, CancellationToken cancellation)
    {
        List<CollabItem> all = await _store.ItemsAsync(Workspace.Id, cancellation).ConfigureAwait(false);
        List<JsonObject> items = [.. (await Export.GroupItemsAsync(Mine.Group!.Value, cancellation).ConfigureAwait(false)).Where(i =>
            Guid.TryParse(CollabJson.Text(i, "id"), out Guid id) && !all.Any(r => r.Local == id && r.Received && (r.Peer == Peer || r.SourcePortal == Peer)))];

        // A map's own date does not move when a layer it draws becomes known to the other end, and then it must be sent again.
        string beside = CollaborationExport.Hash(new JsonArray([.. items.Where(i => !Written(i)).Select(i => CollabJson.Text(i, "id")!)
            .Concat(Records.Where(r => r.Received).Select(r => r.Local.ToString("N"))).Order(StringComparer.Ordinal).Select(i => (JsonNode)i)]));
        List<CollabOffer> offers = [];

        foreach (JsonObject item in items.Where(i => only is null || CollabJson.Text(i, "id") == only))
        {
            string form = FormOf(item);
            string stamp = string.Empty;
            string data = string.Empty;
            bool twoWay = false;
            string? problem = null;

            try
            {
                (stamp, data) = await Export.StampAsync(item, cancellation).ConfigureAwait(false);
                CollabItem? record = Sent(CollabJson.Text(item, "id")!);

                if (form == "copy")
                {
                    if (CollabJson.Text(record?.State, "fallback") == $"{stamp}|{data}")
                    {
                        form = "reference";
                    }
                    else
                    {
                        // Edits are taken back by what changed, so only a service that keeps its changes takes them.
                        twoWay = Mine.TwoWay && await TracksAsync(item, cancellation).ConfigureAwait(false);
                    }
                }

                if (form == "reference")
                {
                    data = string.Empty;
                    stamp = CollaborationExport.Hash(new JsonArray(stamp, Address(item).Address));
                }
                else if (Written(item))
                {
                    stamp = CollaborationExport.Hash(new JsonArray(stamp, beside));
                }
            }
            catch (CollaborationException refused)
            {
                problem = refused.Message;
            }

            CollabItem? from = all.FirstOrDefault(r => r.Received && r.Local.ToString("N") == CollabJson.Text(item, "id"));
            offers.Add(new CollabOffer(item, form, twoWay, stamp, data, problem, from?.SourcePortal ?? Here, from?.SourceName ?? HereName));
        }

        return [.. offers.OrderBy(o => o.Rank).ThenBy(o => o.Title, StringComparer.OrdinalIgnoreCase)];
    }

    private async Task<bool> TracksAsync(JsonObject item, CancellationToken cancellation) => CollaborationExport.Tracks(
        await Caller.GetAsync(Caller.HostedService(CollabJson.Text(item, "url"))!.Value.Path, cancellation).ConfigureAwait(false));

    /// <summary>What the other end already has of an offer, for what is packed to be only the rest.</summary>
    private static JsonObject Since(CollabItem? record, CollabOffer offer)
    {
        if (record is null || record.Form != offer.Form)
        {
            return [];
        }

        JsonObject sent = CollabJson.Object(record.State, "sent");
        return new JsonObject
        {
            ["dataStamp"] = sent["data"]?.DeepClone(), ["gens"] = sent["gens"]?.DeepClone(), ["ledger"] = Ledger(record, CollabJson.Object(sent, "gens")),
        };
    }

    /// <summary>
    /// The rows the other end wrote here that it need not be told of: what was written after the generation it is told from.
    /// Once that generation has passed a write, a row that says the same again was changed here and back, and is news.
    /// </summary>
    internal static JsonObject Ledger(CollabItem record, JsonObject since)
    {
        JsonObject kept = [];
        JsonObject at = CollabJson.Object(record.State, "ledgerAt");

        foreach ((string layer, JsonNode? rows) in CollabJson.Object(record.State, "ledger"))
        {
            if (CollabJson.Number(since, layer, 0) < CollabJson.Number(at, layer, 0))
            {
                kept[layer] = rows?.DeepClone();
            }
        }

        return kept;
    }

    /// <summary>Packs an offer for the other end, as a copy when it can be and as a reference when the workspace says so.</summary>
    /// <param name="offer">The offer.</param>
    /// <param name="has">What a receiver says it has; null for what this side's own record says.</param>
    /// <param name="file">The file to write.</param>
    /// <param name="cancellation">Cancellation.</param>
    public async Task<JsonObject> PackAsync(CollabOffer offer, JsonObject? has, string file, CancellationToken cancellation)
    {
        CollabItem? record = Sent(offer.Id);
        JsonObject since = Since(record, offer);

        if (has is not null)
        {
            JsonObject gens = CollabJson.Object(has, "gens");
            since = new JsonObject
            {
                ["dataStamp"] = has["data"]?.DeepClone(), ["gens"] = gens.DeepClone(), ["ledger"] = record is null ? new JsonObject() : Ledger(record, gens),
            };
        }

        JsonObject beside = new()
        {
            ["workspace"] = Workspace.Id.ToString("N"), ["sourcePortal"] = offer.Portal, ["sourceName"] = offer.Source,
        };

        if (offer.Form == "copy")
        {
            string fallen;

            try
            {
                beside["tileItem"] = await TilesOfAsync(offer.Item, cancellation).ConfigureAwait(false);
                JsonObject packed = await Export.PackAsync(file, offer.Item, "copy", offer.TwoWay, since, null, beside, cancellation).ConfigureAwait(false);

                if (new FileInfo(file).Length <= Workspace.MaximumItemBytes)
                {
                    return packed;
                }

                fallen = $"It is larger than the {Workspace.MaximumItemBytes / 1024 / 1024} MB this workspace sends as a copy.";
            }
            catch (CollaborationException refused) when (Workspace.ReferenceWhenCopyFails)
            {
                fallen = refused.Message;
            }

            if (!Workspace.ReferenceWhenCopyFails)
            {
                throw new CollaborationException(fallen, 413);
            }

            beside["fallback"] = $"{offer.Stamp}|{offer.DataStamp}";
            beside["fallbackWhy"] = fallen;
        }

        if (offer.Form == "item")
        {
            JsonObject packed = await Export.PackAsync(file, offer.Item, "item", false, [], null, beside, cancellation).ConfigureAwait(false);
            packed["stamp"] = offer.Stamp;
            return new FileInfo(file).Length <= Workspace.MaximumItemBytes
                ? packed : throw new CollaborationException($"It is larger than the {Workspace.MaximumItemBytes / 1024 / 1024} MB this workspace sends.", 413);
        }

        (string address, string? path) = Address(offer.Item);

        if (path is not null)
        {
            await _store.SaveReferenceAsync(HashOf(SharedKey(path)), Workspace.Id, Peer, path, cancellation).ConfigureAwait(false);
        }

        return await Export.PackAsync(file, offer.Item, "reference", false, [], address, beside, cancellation).ConfigureAwait(false);
    }

    private async Task<string?> TilesOfAsync(JsonObject item, CancellationToken cancellation)
    {
        string url = CollabJson.Text(item, "url")!;
        int face = url.LastIndexOf("/FeatureServer", StringComparison.OrdinalIgnoreCase);
        return face < 0 ? null : await Import.TileItemAsync(url[..face], cancellation).ConfigureAwait(false);
    }

    // -------------------------------------------------------------------------------------------------- references

    /// <summary>
    /// The address a reference is read at: the service's own, whose reader signs in here, or — where this side serves
    /// references as a viewer — one of its own that stands for that service and no other (ADR-372 §5.8).
    /// </summary>
    private (string Address, string? Path) Address(JsonObject item)
    {
        string url = CollabJson.Text(item, "url") ?? string.Empty;

        if (Mine.ServesReferencesAs is null || Caller.HostedService(url) is not { } service)
        {
            return (url, null);
        }

        string path = service.Path[..service.Path.LastIndexOf('/')];
        return ($"{Caller.Origin}{CollaborationReferences.Prefix}/{SharedKey(path)}/{service.Path[(service.Path.LastIndexOf('/') + 1)..]}"
            + url[(Caller.Origin.Length + service.Path.Length)..], path);
    }

    private string SharedKey(string path) => Convert.ToHexString(Convert.FromBase64String(
        CollaborationKeys.Prove(_key, $"reference|{Workspace.Id:N}|{Peer}|{path}|{Mine.ServesReferencesAs}"))).ToLowerInvariant();

    internal static byte[] HashOf(string key) => SHA256.HashData(Encoding.ASCII.GetBytes(key));

    // --------------------------------------------------------------------------------------------------- receiving

    private List<CollabPair> Pairs() =>
        [.. Records.SelectMany(r => CollabJson.Objects(r.State, "pairs"))
            .Select(p => new CollabPair(CollabJson.Text(p, "there") ?? string.Empty, CollabJson.Text(p, "here") ?? string.Empty))];

    /// <summary>Puts an item the other end sent here, and records it.</summary>
    /// <param name="file">The package.</param>
    /// <param name="stamp">The stamp it was offered with.</param>
    /// <param name="keepOwn">Whether a row changed here and not yet sent stays as it is here.</param>
    /// <param name="cancellation">Cancellation.</param>
    /// <returns>What to tell the other end, and whether anything was made.</returns>
    public async Task<(JsonObject Told, bool Made, string Title, string Kind)> TakeAsync(
        string file, (string Stamp, string Data)? stamp, bool keepOwn, CancellationToken cancellation)
    {
        using ZipArchive zip = Open(file);
        JsonObject package = CollaborationImport.Describe(zip);
        string theirs = CollabJson.Text(package, "id")!;
        string form = CollabJson.Text(package, "form")!;
        JsonObject item = CollabJson.Object(package, "item");
        CollabItem? record = Received(theirs);

        if (record is not null && record.Form != form)
        {
            // A layer that was a reference and is a copy now, or the other way round, is another item here.
            await Import.RemoveAsync(record, cancellation).ConfigureAwait(false);
            await ForgetAsync(record, cancellation).ConfigureAwait(false);
            record = null;
        }

        string? folder = record is null ? await Import.FolderAsync(Collaboration.Name, cancellation).ConfigureAwait(false) : null;
        CollabApplied applied = await Import.ApplyAsync(
            zip, package, record?.Local, Mine.Group!.Value, folder, Pairs(), CollabJson.Object(CollabJson.Object(record?.State, "sent"), "gens"),
            keepOwn, rowsOnly: false, cancellation).ConfigureAwait(false);
        bool made = record is null || record.Local != applied.Item;
        bool twoWay = CollabJson.Flag(package, "twoWay");
        JsonObject state = made ? [] : CollabJson.Copy(record!.State);
        state["pairs"] = PairsJson(applied.Pairs, inverse: false);
        state["layers"] = applied.Layers.DeepClone();
        state["got"] = new JsonObject
        {
            ["stamp"] = stamp?.Stamp ?? CollabJson.Text(package, "stamp"), ["data"] = stamp?.Data ?? CollabJson.Text(package, "dataStamp"),
            ["gens"] = CollabJson.Object(package, "gens").DeepClone(),
        };
        Written(state, applied, twoWay, made);

        if (made && record is not null)
        {
            await ForgetAsync(record, cancellation).ConfigureAwait(false);
        }

        string title = CollabJson.Text(item, "title") ?? theirs;
        string kind = CollabJson.Text(item, "type") ?? string.Empty;
        await KeepAsync(new CollabItem(
            Workspace.Id, Peer, applied.Item, theirs, Received: true, form, twoWay, title, kind,
            CollabJson.Text(package, "sourcePortal") ?? Peer, CollabJson.Text(package, "sourceName") ?? PeerName, state, DateTimeOffset.UtcNow),
            cancellation).ConfigureAwait(false);

        return (Told(package, applied), made, title, kind);
    }

    private static ZipArchive Open(string file)
    {
        try
        {
            return ZipFile.OpenRead(file);
        }
        catch (InvalidDataException)
        {
            throw new CollaborationException("The other server sent something that is not a package.");
        }
    }

    /// <summary>What the write means for the next time this side's own changes are read.</summary>
    private static void Written(JsonObject state, CollabApplied applied, bool twoWay, bool made)
    {
        if (!twoWay)
        {
            state.Remove("ledger");
            state.Remove("ledgerAt");
            return;
        }

        JsonObject sent = CollabJson.Object(state, "sent");

        if (made || CollabJson.Object(sent, "gens").Count == 0)
        {
            // Nothing here is this side's own yet.
            state["sent"] = new JsonObject { ["gens"] = applied.Gens.DeepClone() };
            state.Remove("ledger");
            state.Remove("ledgerAt");
            return;
        }

        JsonObject ledger = Ledger(sent, state);
        JsonObject at = CollabJson.Copy(state["ledgerAt"]);

        foreach ((string layer, JsonNode? rows) in applied.Applied)
        {
            if (rows is not JsonObject { Count: > 0 } wrote)
            {
                continue;
            }

            JsonObject into = CollabJson.Copy(ledger[layer]);

            foreach ((string row, JsonNode? hash) in wrote)
            {
                into[row] = hash?.DeepClone();
            }

            ledger[layer] = into;
            at[layer] = CollabJson.Number(applied.Gens, layer, 0);
        }

        state["ledger"] = ledger;
        state["ledgerAt"] = at;
    }

    private static JsonObject Ledger(JsonObject sent, JsonObject state)
    {
        JsonObject kept = [];

        foreach ((string layer, JsonNode? rows) in CollabJson.Object(state, "ledger"))
        {
            if (CollabJson.Number(CollabJson.Object(sent, "gens"), layer, 0) < CollabJson.Number(CollabJson.Object(state, "ledgerAt"), layer, 0))
            {
                kept[layer] = rows?.DeepClone();
            }
        }

        return kept;
    }

    private static JsonObject Told(JsonObject package, CollabApplied applied) => new()
    {
        ["item"] = applied.Item.ToString("N"),
        ["form"] = CollabJson.Text(package, "form"),
        ["fallback"] = CollabJson.Text(package, "fallback"),
        ["twoWay"] = CollabJson.Flag(package, "twoWay"),
        ["title"] = CollabJson.Text(CollabJson.Object(package, "item"), "title"),
        ["kind"] = CollabJson.Text(CollabJson.Object(package, "item"), "type"),
        ["gens"] = applied.Gens.DeepClone(),
        ["layers"] = applied.Layers.DeepClone(),
        ["pairs"] = PairsJson(applied.Pairs, inverse: false),
        ["wrote"] = applied.Wrote,
        ["notes"] = new JsonArray([.. applied.Notes.Select(n => (JsonNode)n)]),
    };

    private static JsonArray PairsJson(IEnumerable<CollabPair> pairs, bool inverse) =>
        [.. pairs.Select(p => (JsonNode)new JsonObject { ["there"] = inverse ? p.Here : p.There, ["here"] = inverse ? p.There : p.Here })];

    /// <summary>Records that the other end has an item of this side's, from what it told.</summary>
    /// <param name="offer">What was sent.</param>
    /// <param name="told">What the other end said it became there.</param>
    /// <param name="gens">This side's generations the package was read at.</param>
    /// <param name="cancellation">Cancellation.</param>
    public async Task HasAsync(CollabOffer offer, JsonObject told, JsonObject gens, CancellationToken cancellation)
    {
        CollabItem? record = Sent(offer.Id);
        string form = CollabJson.Text(told, "form") ?? offer.Form;
        string item = CollabJson.Text(told, "item") ?? throw new CollaborationException("The other server did not say what the item became there.", 502);
        bool again = record is not null && record.PeerItem == item && record.Form == form;
        JsonObject state = again ? CollabJson.Copy(record!.State) : [];
        state["sent"] = new JsonObject { ["stamp"] = offer.Stamp, ["data"] = offer.DataStamp, ["gens"] = gens.DeepClone() };
        state["ledger"] = Ledger(CollabJson.Object(state, "sent"), state);
        state["pairs"] = PairsJson(
            CollabJson.Objects(told, "pairs").Select(p => new CollabPair(CollabJson.Text(p, "there") ?? string.Empty, CollabJson.Text(p, "here") ?? string.Empty)),
            inverse: true);
        JsonObject layers = [];

        foreach ((string mine, JsonNode? theirs) in CollabJson.Object(told, "layers"))
        {
            layers[theirs!.ToJsonString()] = long.Parse(mine, CultureInfo.InvariantCulture);
        }

        state["layers"] = layers;

        if (CollabJson.Flag(told, "twoWay") && CollabJson.Object(CollabJson.Object(state, "got"), "gens").Count == 0)
        {
            state["got"] = new JsonObject { ["gens"] = CollabJson.Object(told, "gens").DeepClone() };
        }

        if (CollabJson.Text(told, "fallback") is { Length: > 0 } fallback)
        {
            state["fallback"] = fallback;

            // The next offer is of the reference, and this is what it will look like.
            state["sent"] = new JsonObject
            {
                ["stamp"] = CollaborationExport.Hash(new JsonArray(fallback.Split('|')[0], Address(offer.Item).Address)), ["data"] = string.Empty, ["gens"] = new JsonObject(),
            };
        }
        else if (offer.Form != "reference")
        {
            state.Remove("fallback");
        }

        if (form == "reference" && Address(offer.Item).Path is { } shared)
        {
            state["shared"] = shared;
        }

        await KeepAsync(new CollabItem(
            Workspace.Id, Peer, Guid.Parse(offer.Id), item, Received: false, form, CollabJson.Flag(told, "twoWay"), offer.Title, offer.Kind, offer.Portal,
            offer.Source, state, DateTimeOffset.UtcNow), cancellation).ConfigureAwait(false);
    }

    // ------------------------------------------------------------------------------------------------- edits coming back

    /// <summary>
    /// The copies this side received that carry edits both ways, and what their rows are like now — the edits that go back.
    /// </summary>
    public async Task<List<(CollabItem Record, JsonObject Item, string Data)>> BackAsync(CancellationToken cancellation)
    {
        List<(CollabItem, JsonObject, string)> back = [];

        foreach (CollabItem record in Records.Where(r => r is { Received: true, TwoWay: true, Form: "copy" }).ToList())
        {
            if (await Import.ItemAsync(record.Local, cancellation).ConfigureAwait(false) is { } item && Export.IsHostedLayer(item))
            {
                (_, string data) = await Export.StampAsync(item, cancellation).ConfigureAwait(false);
                back.Add((record, item, data));
            }
        }

        return back;
    }

    /// <summary>Packs the rows of a received copy that were changed here, for the layer they were copied from.</summary>
    public async Task<JsonObject> PackBackAsync(CollabItem record, JsonObject item, JsonObject? has, string file, CancellationToken cancellation)
    {
        JsonObject gens = has is null ? CollabJson.Object(CollabJson.Object(record.State, "sent"), "gens") : CollabJson.Object(has, "gens");
        JsonObject numbers = [];

        foreach ((string there, JsonNode? here) in CollabJson.Object(record.State, "layers"))
        {
            numbers[here!.ToJsonString()] = long.Parse(there, CultureInfo.InvariantCulture);
        }

        JsonObject packed = await Export.PackAsync(
            file, item, "copy", twoWay: true, new JsonObject { ["gens"] = gens.DeepClone(), ["ledger"] = Ledger(record, gens) }, null,
            new JsonObject
            {
                ["workspace"] = Workspace.Id.ToString("N"), ["rowsOnly"] = true, ["target"] = record.PeerItem, ["numbers"] = numbers,
            },
            cancellation).ConfigureAwait(false);
        return new FileInfo(file).Length <= Workspace.MaximumItemBytes
            ? packed : throw new CollaborationException($"Its edits are larger than the {Workspace.MaximumItemBytes / 1024 / 1024} MB this workspace sends.", 413);
    }

    /// <summary>How many rows, deletions and attachments a package of changes holds; null when it holds every row.</summary>
    public static bool Empty(JsonObject package) => CollabJson.Objects(package, "layers").All(l =>
        !CollabJson.Flag(l, "complete") && CollabJson.Array(l, "rows").Count == 0 && CollabJson.Array(l, "deletes").Count == 0
        && CollabJson.Array(l, "attachments").Count == 0 && l["attachmentsListed"] is null);

    /// <summary>Records that edits made here have reached the layer they were copied from.</summary>
    public Task SentBackAsync(CollabItem record, string data, JsonObject gens, CancellationToken cancellation)
    {
        JsonObject state = CollabJson.Copy(record.State);
        state["sent"] = new JsonObject { ["data"] = data, ["gens"] = gens.DeepClone() };
        state["ledger"] = Ledger(CollabJson.Object(state, "sent"), state);
        return KeepAsync(record with { State = state, Synced = DateTimeOffset.UtcNow }, cancellation);
    }

    /// <summary>Writes edits the other end made to its copy into the layer here it was copied from.</summary>
    public async Task<(CollabItem Record, long Wrote)> TakeBackAsync(string file, string data, bool keepOwn, CancellationToken cancellation)
    {
        using ZipArchive zip = Open(file);
        JsonObject package = CollaborationImport.Describe(zip);
        string target = CollabJson.Text(package, "target") ?? string.Empty;

        if (Sent(target) is not { TwoWay: true, Form: "copy" } record || CollabJson.Text(package, "form") != "copy")
        {
            throw new CollaborationException("This layer does not take edits from the other server.", 403);
        }

        CollabApplied applied = await Import.ApplyAsync(
            zip, package, record.Local, Mine.Group!.Value, null, [], CollabJson.Object(CollabJson.Object(record.State, "sent"), "gens"), keepOwn,
            rowsOnly: true, cancellation).ConfigureAwait(false);
        JsonObject state = CollabJson.Copy(record.State);
        state["got"] = new JsonObject { ["data"] = data, ["gens"] = CollabJson.Object(package, "gens").DeepClone() };
        Written(state, applied, twoWay: true, made: false);
        CollabItem kept = record with { State = state, Synced = DateTimeOffset.UtcNow };
        await KeepAsync(kept, cancellation).ConfigureAwait(false);
        return (kept, applied.Wrote);
    }

    /// <summary>Whether a package's own description says it is edits coming back.</summary>
    public static bool IsBack(string file)
    {
        using ZipArchive zip = Open(file);
        return CollabJson.Flag(CollaborationImport.Describe(zip), "rowsOnly");
    }

    /// <summary>The workspace a package says it is for.</summary>
    public static Guid WorkspaceOf(string file)
    {
        using ZipArchive zip = Open(file);
        return Guid.TryParse(CollabJson.Text(CollaborationImport.Describe(zip), "workspace"), out Guid id) ? id : Guid.Empty;
    }

    // ------------------------------------------------------------------------------------------------------ the end

    /// <summary>
    /// What becomes of the items received when the collaboration, its workspace or this participation ends: removed when
    /// this side's policy or the sender's says so, and kept otherwise — ADR-372 §5.9.
    /// </summary>
    /// <param name="mine">This side's policy.</param>
    /// <param name="theirs">The policy of the deployment an item came from.</param>
    /// <param name="cancellation">Cancellation.</param>
    public async Task<List<string>> RetireAsync(JsonObject mine, Func<string, JsonObject> theirs, CancellationToken cancellation)
    {
        List<string> left = [];

        foreach (CollabItem record in Records.ToList())
        {
            if (record.Received && (CollabJson.Text(mine, "received") == "remove" || CollabJson.Text(theirs(record.SourcePortal), "sent") == "remove"))
            {
                try
                {
                    await Import.RemoveAsync(record, cancellation).ConfigureAwait(false);
                }
                catch (CollaborationException refused)
                {
                    left.Add($"{record.Title}: {refused.Message}");
                }
            }

            await ForgetAsync(record, cancellation).ConfigureAwait(false);
        }

        await _store.DeleteReferencesAsync(Workspace.Id, Peer, null, cancellation).ConfigureAwait(false);
        return left;
    }
}
