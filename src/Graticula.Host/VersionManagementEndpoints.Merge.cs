using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Threading.Tasks;
using Graticula.Api.ArcGis;
using Graticula.Features;
using Graticula.Platform.Catalog;
using Graticula.Providers.PostGis;
using Microsoft.Extensions.DependencyInjection;

namespace Graticula.Host;

/// <summary>Reconcile, post, conflicts and differences — ADR-369 §5.4 to §5.7.</summary>
internal static partial class VersionManagementEndpoints
{
    /// <summary>The most features differences or conflicts answer whole; more is asked for as object ids.</summary>
    private const int MostFeatures = 10_000;

    /// <summary>The columns this server stamps on an edit, by layer: a difference in them alone is nobody's change.</summary>
    private static async Task<IReadOnlyDictionary<int, IReadOnlyList<string>>> StampsAsync(Call call)
    {
        Dictionary<int, IReadOnlyList<string>> stamps = [];

        foreach ((PublishedLayer layer, LayerDescription described) in await ChangeTrackingFlags.DescribeAsync(
            call.Service, call.Context.RequestServices.GetRequiredService<ServiceContexts>(), call.Cancellation).ConfigureAwait(false))
        {
            stamps[layer.LayerIndex] = [.. new[]
            {
                described.Tracking.Creator, described.Tracking.Created, described.Tracking.Editor, described.Tracking.Edited,
            }.OfType<string>()];
        }

        return stamps;
    }

    private static async Task<bool> ByAttributeAsync(Call call) =>
        (await call.AskedAsync("conflictDetection").ConfigureAwait(false))?.Trim().ToLowerInvariant() switch
        {
            null or "byobject" => false,
            "byattribute" => true,
            _ => throw new VersionRefusedException(400, BadParameter, "'conflictDetection' is byObject or byAttribute."),
        };

    /// <summary>Tells everything that reads the default version what was posted to it: its tiles, its last edit, its webhooks.</summary>
    private static async Task PostedAsync(
        Call call, IReadOnlyList<BranchDifferences> changes, Dictionary<int, IReadOnlyList<long>>? rows)
    {
        foreach (BranchDifferences change in changes)
        {
            HashSet<long>? only = rows is null ? null : [.. rows.TryGetValue(change.LayerIndex, out IReadOnlyList<long>? named) ? named : []];
            List<EditResult> Of(IReadOnlyList<long> ids) => [.. ids.Where(id => only is null || only.Contains(id)).Select(EditResult.Ok)];
            EditOutcome outcome = new(Of(change.Inserts), Of(change.Updates), Of(change.Deletes), false);

            if (outcome.Adds.Count + outcome.Updates.Count + outcome.Deletes.Count > 0)
            {
                await call.Connections.PostedAsync(call.Service.LayerOrTable(change.LayerIndex)!, outcome, call.Now, call.Cancellation)
                    .ConfigureAwait(false);
            }
        }
    }

    /// <summary>Refuses to post while another session is editing the default version, which a post writes to.</summary>
    private static async Task RequireDefaultFreeAsync(Call call, BranchLock own)
    {
        if ((await call.LocksAsync().ConfigureAwait(false)).FirstOrDefault(l =>
                l.VersionId == call.Service.Id && l.Writes && l.Session != own.Session && l.Stands(call.Now)) is { } held)
        {
            throw new VersionRefusedException(409, Locked,
                $"'{held.PrincipalName}' is editing the default version, so nothing can be posted to it now.");
        }
    }

    private static async Task<JsonNode> ReconcileAsync(Call call, Target target)
    {
        BranchLock held = await HeldAsync(call, target, writes: true).ConfigureAwait(false);

        if ((await call.LocksAsync().ConfigureAwait(false))
            .FirstOrDefault(l => l.VersionId == target.Id && l.Session != held.Session && l.Stands(call.Now)) is { } other)
        {
            throw new VersionRefusedException(409, Locked, $"'{other.PrincipalName}' has '{target.Name}' open, so it cannot be reconciled now.");
        }

        bool byAttribute = await ByAttributeAsync(call).ConfigureAwait(false);
        bool abort = await call.YesAsync("abortIfConflicts").ConfigureAwait(false);
        bool withPost = await call.YesAsync("withPost").ConfigureAwait(false);

        if (withPost)
        {
            await RequireDefaultFreeAsync(call, held).ConfigureAwait(false);
        }

        await PrepareAsync(call, target).ConfigureAwait(false);
        List<BranchLayer> layers = call.Layers;
        IReadOnlyList<BranchDifferences> changes =
            withPost ? await call.Data.DifferencesAsync(layers, target.Id, null, call.Cancellation).ConfigureAwait(false) : [];

        (IReadOnlyList<BranchReconciled> found, DateTimeOffset moment, bool posted) = await call.Data.ReconcileAsync(
            layers, target.Id, byAttribute, abort, await StampsAsync(call).ConfigureAwait(false),
            withPost ? new BranchPost(call.Caller.QualifiedName, null) : null, call.Cancellation).ConfigureAwait(false);
        bool conflicts = found.Any(f => f.Conflicts.Count > 0);
        bool aborted = conflicts && abort;
        BranchVersion version = target.Version!;

        await call.Store.SaveAsync(
            aborted
                ? version with { Evaluated = call.Now }
                : version with
                {
                    Evaluated = call.Now, Reconciled = call.Now, Modified = moment, Common = moment, Previous = version.Common,
                },
            call.Cancellation).ConfigureAwait(false);
        await call.Store.TouchAsync(target.Id, held.Session, writes: true, canPost: !aborted && !posted, call.Cancellation).ConfigureAwait(false);

        if (!aborted)
        {
            await AdoptAsync(call, target.Id, call.Service.Id).ConfigureAwait(false);
        }

        if (posted)
        {
            await PostedAsync(call, changes, null).ConfigureAwait(false);
            await AdoptAsync(call, call.Service.Id, target.Id).ConfigureAwait(false);
            await Routes(call).PostedAsync(call.Service.Id, target.Id).ConfigureAwait(false);
        }

        await AuditAsync(call, posted ? "reconcileAndPost" : "reconcile", target,
            new { conflicts = found.Sum(f => f.Conflicts.Count), aborted }).ConfigureAwait(false);

        JsonObject answer = Done(moment);
        answer["hasConflicts"] = conflicts;
        answer["didPost"] = posted;
        return await MaybeLaterAsync(call, answer).ConfigureAwait(false);
    }

    /// <summary>Reads <c>rows</c>: <c>[{"layerId": 0, "objectIds": [1, 2]}]</c>.</summary>
    /// <param name="sent">What was sent.</param>
    /// <param name="layer">Whether the service has a layer.</param>
    /// <returns>The rows by layer, or null when nothing was sent.</returns>
    internal static Dictionary<int, IReadOnlyList<long>>? Rows(string? sent, Func<int, bool> layer)
    {
        if (string.IsNullOrWhiteSpace(sent))
        {
            return null;
        }

        try
        {
            Dictionary<int, IReadOnlyList<long>> rows = [];
            using JsonDocument read = JsonDocument.Parse(sent);

            foreach (JsonElement one in read.RootElement.EnumerateArray())
            {
                int id = one.GetProperty("layerId").GetInt32();

                if (!layer(id))
                {
                    throw new VersionRefusedException(400, BadParameter, $"'rows' names layer {id}, which the service does not have.");
                }

                rows[id] =
                [
                    .. (rows.TryGetValue(id, out IReadOnlyList<long>? before) ? before : [])
                        .Concat(one.GetProperty("objectIds").EnumerateArray().Select(o => o.GetInt64())).Distinct(),
                ];
            }

            return rows;
        }
        catch (Exception e) when (e is JsonException or InvalidOperationException or KeyNotFoundException or FormatException)
        {
            throw new VersionRefusedException(400, BadParameter, "'rows' must be a JSON array of {\"layerId\", \"objectIds\"}.");
        }
    }

    private static async Task<Dictionary<int, IReadOnlyList<long>>?> RowsAsync(Call call) =>
        Rows(await call.AskedAsync("rows").ConfigureAwait(false), id => call.Service.LayerOrTable(id) is not null);

    private static async Task<JsonNode> PostAsync(Call call, Target target)
    {
        RequireNamed(target, "post");
        RequireEditor(call, target);
        BranchLock held = await HeldAsync(call, target, writes: false).ConfigureAwait(false);

        if (!held.CanPost)
        {
            throw new VersionRefusedException(409, NotDone, $"Reconcile '{target.Name}' in this session first, then post it.");
        }

        await RequireDefaultFreeAsync(call, held).ConfigureAwait(false);
        return await PostRowsAsync(call, target, held, await RowsAsync(call).ConfigureAwait(false), partial: false).ConfigureAwait(false);
    }

    private static async Task<JsonNode> PartialPostAsync(Call call, Target target)
    {
        BranchLock held = await HeldAsync(call, target, writes: true).ConfigureAwait(false);
        await RequireDefaultFreeAsync(call, held).ConfigureAwait(false);
        Dictionary<int, IReadOnlyList<long>> rows = await RowsAsync(call).ConfigureAwait(false)
            ?? throw new VersionRefusedException(400, BadParameter, "'rows' is required: the features to post.");
        bool byAttribute = await ByAttributeAsync(call).ConfigureAwait(false);
        await PrepareAsync(call, target).ConfigureAwait(false);

        // It needs no reconcile before it, so it reconciles itself and stops where there is a conflict.
        (IReadOnlyList<BranchReconciled> found, DateTimeOffset moment, _) = await call.Data.ReconcileAsync(
            call.Layers, target.Id, byAttribute, abortIfConflicts: true, await StampsAsync(call).ConfigureAwait(false), null, call.Cancellation)
            .ConfigureAwait(false);
        BranchVersion version = target.Version!;

        if (found.Any(f => f.Conflicts.Count > 0))
        {
            await call.Store.SaveAsync(version with { Evaluated = call.Now }, call.Cancellation).ConfigureAwait(false);
            JsonObject stopped = Done(moment);
            stopped["hasConflicts"] = true;
            stopped["success"] = false;
            return await MaybeLaterAsync(call, stopped).ConfigureAwait(false);
        }

        version = version with { Evaluated = call.Now, Reconciled = call.Now, Previous = version.Common, Common = moment };
        return await PostRowsAsync(call, target with { Version = version }, held, rows, partial: true).ConfigureAwait(false);
    }

    private static async Task<JsonNode> PostRowsAsync(
        Call call, Target target, BranchLock held, Dictionary<int, IReadOnlyList<long>>? rows, bool partial)
    {
        await PrepareAsync(call, target).ConfigureAwait(false);
        IReadOnlyList<BranchDifferences> changes =
            await call.Data.DifferencesAsync(call.Layers, target.Id, null, call.Cancellation).ConfigureAwait(false);
        DateTimeOffset moment = await call.Data.PostAsync(
            call.Layers, target.Id, new BranchPost(call.Caller.QualifiedName, rows), await StampsAsync(call).ConfigureAwait(false), call.Cancellation)
            .ConfigureAwait(false);
        await call.Store.SaveAsync(target.Version! with { Common = moment, Modified = moment }, call.Cancellation).ConfigureAwait(false);

        // Posted: the version is open to others again.
        await call.Store.TouchAsync(target.Id, held.Session, writes: held.Writes, canPost: false, call.Cancellation).ConfigureAwait(false);
        await PostedAsync(call, changes, rows).ConfigureAwait(false);
        await AdoptAsync(call, call.Service.Id, target.Id).ConfigureAwait(false);

        // What was posted in part leaves the rest of the version's edits to be posted, and with it their locks.
        if (!partial)
        {
            await Routes(call).PostedAsync(call.Service.Id, target.Id).ConfigureAwait(false);
        }

        await AuditAsync(call, partial ? "partialPost" : "post", target).ConfigureAwait(false);
        JsonObject answer = Done(moment);

        if (partial)
        {
            answer["hasConflicts"] = false;
        }

        return await MaybeLaterAsync(call, answer).ConfigureAwait(false);
    }

    private static async Task<int?> OutSrAsync(Call call)
    {
        if (await call.AskedAsync("outSR").ConfigureAwait(false) is not { } sent)
        {
            return null;
        }

        try
        {
            if (!int.TryParse(sent, NumberStyles.None, CultureInfo.InvariantCulture, out int wkid))
            {
                using JsonDocument read = JsonDocument.Parse(sent);
                wkid = read.RootElement.TryGetProperty("latestWkid", out JsonElement latest)
                    ? latest.GetInt32()
                    : read.RootElement.GetProperty("wkid").GetInt32();
            }

            return wkid == 102100 ? 3857 : wkid;
        }
        catch (Exception e) when (e is JsonException or InvalidOperationException or KeyNotFoundException or FormatException)
        {
            throw new VersionRefusedException(400, BadParameter, "'outSR' must be a well-known id, or {\"wkid\": id}.");
        }
    }

    /// <summary>Features by object id, as a query of the layer answers them.</summary>
    private static async Task<Dictionary<long, JsonNode>> FeaturesAsync(
        Call call, PublishedLayer layer, DateTimeOffset? moment, IEnumerable<long> ids, int? outSr)
    {
        (IFeatureSource source, LayerDescription described) = await call.Context.RequestServices.GetRequiredService<ServiceContexts>()
            .GetAsync(layer, call.Cancellation).ConfigureAwait(false);
        FeatureServerQueryWriter writer = new(layer.Definition, 0, described.Fields);
        string identity = layer.Definition.IntegerIdentityColumn!;
        Dictionary<long, JsonNode> found = [];

        foreach (long[] some in ids.Distinct().Chunk(1000))
        {
            using MemoryStream buffer = new();

            await using (Utf8JsonWriter json = new(buffer))
            {
                FeatureQuery query = new(
                    some.Length, fields: [.. described.Fields.Select(f => f.Name)], includeGeometry: !layer.IsTable, identities: some,
                    outSrid: layer.IsTable ? null : outSr ?? layer.PublishedSrid)
                {
                    HistoricMoment = moment,
                    KeepOrdinates = described.StoredOrdinates,
                };
                await writer.WriteAsync(json, source, query, layer.GeometryType, call.Cancellation).ConfigureAwait(false);
            }

            foreach (JsonNode? feature in JsonNode.Parse(buffer.ToArray())!["features"]!.AsArray())
            {
                found[feature!["attributes"]![identity]!.GetValue<long>()] = feature.DeepClone();
            }
        }

        return found;
    }

    private static async Task<JsonNode> ConflictsAsync(Call call, Target target)
    {
        RequireNamed(target, "conflicts");
        await HeldAsync(call, target, writes: false).ConfigureAwait(false);
        int? outSr = await OutSrAsync(call).ConfigureAwait(false);
        await PrepareAsync(call, target).ConfigureAwait(false);
        JsonArray all = [];

        foreach (BranchReconciled of in await call.Data.ConflictsAsync(call.Layers, target.Id, call.Cancellation).ConfigureAwait(false))
        {
            if (of.Conflicts.Count == 0)
            {
                continue;
            }

            if (of.Conflicts.Count > MostFeatures)
            {
                throw new VersionRefusedException(400, NotDone,
                    $"Layer {of.LayerIndex} has {of.Conflicts.Count} conflicts, more than the {MostFeatures} one answer holds.");
            }

            PublishedLayer layer = call.Service.LayerOrTable(of.LayerIndex)!;
            BranchMoments stands = (await call.Data.MomentsAsync(layer.Definition, target.Id, call.Cancellation).ConfigureAwait(false))!;
            long[] ids = [.. of.Conflicts.Select(c => c.ObjectId)];
            Dictionary<long, JsonNode> branch =
                await FeaturesAsync(call, BranchVersioning.In(layer, target.Id), null, ids, outSr).ConfigureAwait(false);
            Dictionary<long, JsonNode> then = await FeaturesAsync(call, layer, stands.Previous ?? stands.Common, ids, outSr).ConfigureAwait(false);
            Dictionary<long, JsonNode> now = await FeaturesAsync(call, layer, stands.Common, ids, outSr).ConfigureAwait(false);
            JsonArray both = [], deletedThere = [], deletedHere = [];

            foreach (BranchConflict one in of.Conflicts)
            {
                JsonObject conflict = [];

                void With(string name, Dictionary<long, JsonNode> rows)
                {
                    if (rows.TryGetValue(one.ObjectId, out JsonNode? feature))
                    {
                        conflict[name] = feature.DeepClone();
                    }
                }

                With("branchVersion", branch);
                With("ancestorVersion", then);
                With("defaultVersion", now);
                conflict["note"] = one.Note;
                conflict["isInspected"] = one.Inspected;
                conflict["category"] = one.ByAttribute ? "attribute" : "row";
                (one.Kind switch { "updateUpdate" => both, "updateDelete" => deletedThere, _ => deletedHere }).Add((JsonNode)conflict);
            }

            all.Add((JsonNode)new JsonObject
            {
                ["layerId"] = of.LayerIndex,
                ["updateUpdateConflicts"] = both,
                ["updateDeleteConflicts"] = deletedThere,
                ["deleteUpdateConflicts"] = deletedHere,
            });
        }

        return new JsonObject { ["conflicts"] = all, ["success"] = true };
    }

    private static async Task<JsonNode> InspectAsync(Call call, Target target)
    {
        RequireNamed(target, "inspectConflicts");
        RequireEditor(call, target);
        await HeldAsync(call, target, writes: true).ConfigureAwait(false);
        bool inspected = await call.YesAsync("setInspected", otherwise: true).ConfigureAwait(false);
        Dictionary<int, Dictionary<long, string?>?> marks = [];

        if (await call.YesAsync("inspectAll").ConfigureAwait(false))
        {
            foreach (PublishedLayer layer in call.Service.LayersAndTables)
            {
                marks[layer.LayerIndex] = null;
            }
        }
        else
        {
            try
            {
                using JsonDocument read = JsonDocument.Parse(await call.AskedAsync("conflicts").ConfigureAwait(false) ?? "[]");

                foreach (JsonElement of in read.RootElement.EnumerateArray())
                {
                    Dictionary<long, string?> notes = [];

                    foreach (JsonElement feature in of.GetProperty("features").EnumerateArray())
                    {
                        notes[feature.GetProperty("objectId").GetInt64()] =
                            feature.TryGetProperty("note", out JsonElement note) ? note.GetString() : null;
                    }

                    marks[of.GetProperty("layerId").GetInt32()] = notes;
                }
            }
            catch (Exception e) when (e is JsonException or InvalidOperationException or KeyNotFoundException or FormatException)
            {
                throw new VersionRefusedException(400, BadParameter,
                    "'conflicts' must be a JSON array of {\"layerId\", \"features\": [{\"objectId\", \"note\"}]}.");
            }

            if (marks.Count == 0)
            {
                throw new VersionRefusedException(400, BadParameter, "Send the features in 'conflicts', or inspectAll=true.");
            }
        }

        await PrepareAsync(call, target).ConfigureAwait(false);

        foreach ((int id, Dictionary<long, string?>? notes) in marks)
        {
            PublishedLayer layer = call.Service.LayerOrTable(id)
                ?? throw new VersionRefusedException(400, BadParameter, $"The service has no layer {id}.");
            await call.Data.InspectAsync(layer.Definition, target.Id, notes, inspected, call.Cancellation).ConfigureAwait(false);
        }

        return Done();
    }

    private static async Task<List<BranchLayer>> LayersAsync(Call call)
    {
        if (await call.AskedAsync("layers").ConfigureAwait(false) is not { } named)
        {
            return call.Layers;
        }

        HashSet<int> wanted = [];

        foreach (string one in named.Trim().Trim('[', ']').Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
        {
            wanted.Add(int.TryParse(one, NumberStyles.None, CultureInfo.InvariantCulture, out int id) && call.Service.LayerOrTable(id) is not null
                ? id
                : throw new VersionRefusedException(400, BadParameter, $"'layers' names '{one}', which is no layer of the service."));
        }

        return [.. call.Layers.Where(l => wanted.Contains(l.Index))];
    }

    private static async Task<JsonNode> DifferencesAsync(Call call, Target target)
    {
        DateTimeOffset? from = await MomentAsync(call, "fromMoment").ConfigureAwait(false);
        DateTimeOffset? to = await MomentAsync(call, "moment").ConfigureAwait(false);
        int? outSr = await OutSrAsync(call).ConfigureAwait(false);
        bool features = (await call.AskedAsync("resultType").ConfigureAwait(false))?.Trim().ToLowerInvariant() switch
        {
            null or "objectids" or "esriresulttypeobjectids" => false,
            "features" or "esriresulttypefeatures" => true,
            _ => throw new VersionRefusedException(400, BadParameter, "'resultType' is objectIds or features."),
        };
        List<BranchLayer> layers = await LayersAsync(call).ConfigureAwait(false);
        IReadOnlyList<BranchDifferences> changes;

        if (target.IsDefault)
        {
            DateTimeOffset since = from
                ?? throw new VersionRefusedException(400, BadParameter, "'fromMoment' is required for the default version: the moment to compare with.");
            DateTimeOffset earliest = await EarliestAsync(call).ConfigureAwait(false);

            if (since < earliest || to < since)
            {
                throw new VersionRefusedException(400, BadParameter,
                    $"'fromMoment' must not be before {earliest.ToUnixTimeMilliseconds()}, the earliest this service can answer for, nor after 'moment'.");
            }

            changes = await call.Data.DefaultDifferencesAsync(layers, since, to, call.Cancellation).ConfigureAwait(false);
        }
        else
        {
            if (from is not null)
            {
                throw new VersionRefusedException(400, BadParameter, "'fromMoment' is for the default version only.");
            }

            await HeldAsync(call, target, writes: false).ConfigureAwait(false);
            await PrepareAsync(call, target).ConfigureAwait(false);
            changes = await call.Data.DifferencesAsync(layers, target.Id, to, call.Cancellation).ConfigureAwait(false);
        }

        JsonArray all = [];

        foreach (BranchDifferences change in changes.Where(c => c.Inserts.Count + c.Updates.Count + c.Deletes.Count > 0))
        {
            all.Add((JsonNode)(features
                ? await WholeAsync(call, target, change, from, to, outSr).ConfigureAwait(false)
                : new JsonObject
                {
                    ["layerId"] = change.LayerIndex,
                    ["inserts"] = Ids(change.Inserts),
                    ["updates"] = Ids(change.Updates),
                    ["deletes"] = Ids(change.Deletes),
                }));
        }

        return await MaybeLaterAsync(call, new JsonObject { [features ? "features" : "differences"] = all, ["success"] = true }).ConfigureAwait(false);
    }

    private static JsonArray Ids(IReadOnlyList<long> ids) => [.. ids.Select(id => (JsonNode)id)];

    /// <summary>One layer's changes as features: what was added and changed as it is, what was deleted as it was.</summary>
    private static async Task<JsonObject> WholeAsync(
        Call call, Target target, BranchDifferences change, DateTimeOffset? from, DateTimeOffset? to, int? outSr)
    {
        if (change.Inserts.Count + change.Updates.Count + change.Deletes.Count > MostFeatures)
        {
            throw new VersionRefusedException(400, NotDone,
                $"Layer {change.LayerIndex} has more than {MostFeatures} changes. Ask for objectIds, and query the features in parts.");
        }

        PublishedLayer layer = call.Service.LayerOrTable(change.LayerIndex)!;
        DateTimeOffset before = target.IsDefault
            ? from!.Value
            : (await call.Data.MomentsAsync(layer.Definition, target.Id, call.Cancellation).ConfigureAwait(false))!.Common;
        Dictionary<long, JsonNode> now = await FeaturesAsync(
            call, target.IsDefault ? layer : BranchVersioning.In(layer, target.Id), target.IsDefault ? to : null,
            change.Inserts.Concat(change.Updates), outSr).ConfigureAwait(false);
        Dictionary<long, JsonNode> then = await FeaturesAsync(call, layer, before, change.Deletes, outSr).ConfigureAwait(false);

        static JsonArray Of(IReadOnlyList<long> ids, Dictionary<long, JsonNode> rows) =>
            [.. ids.Where(rows.ContainsKey).Select(id => rows[id].DeepClone())];

        return new JsonObject
        {
            ["layerId"] = change.LayerIndex,
            ["inserts"] = Of(change.Inserts, now),
            ["updates"] = Of(change.Updates, now),
            ["deletes"] = Of(change.Deletes, then),
        };
    }

    private static async Task<JsonNode> RestoreAsync(Call call, Target target)
    {
        RequireNamed(target, "restoreRows");
        RequireEditor(call, target);
        await HeldAsync(call, target, writes: true).ConfigureAwait(false);
        Dictionary<int, IReadOnlyList<long>> rows = await RowsAsync(call).ConfigureAwait(false)
            ?? throw new VersionRefusedException(400, BadParameter, "'rows' is required: the features to bring back.");
        await PrepareAsync(call, target).ConfigureAwait(false);
        int asked = rows.Values.Sum(r => r.Count);
        int restored = await call.Data.RestoreAsync(call.Layers, target.Id, rows, call.Cancellation).ConfigureAwait(false);

        return restored == asked
            ? Done(await NowAsync(call).ConfigureAwait(false))
            : throw new VersionRefusedException(400, NotDone,
                $"{restored} of {asked} features were restored. Only a feature this version deleted and the default version changed comes back.");
    }
}
