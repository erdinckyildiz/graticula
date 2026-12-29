using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Threading.Tasks;
using Graticula.Catalog;
using Graticula.Features;
using Graticula.Geometries;
using Graticula.Host.Streams;
using Graticula.Linear;
using Graticula.Platform.Catalog;
using Microsoft.Extensions.DependencyInjection;
using static Graticula.Host.Network.ExtensionCalls;

namespace Graticula.Host.Network;

/// <summary>An edit that is refused because its routes are not locked by the one who edits.</summary>
internal sealed class MissingLocksException(string message, JsonNode locks) : Exception(message)
{
    /// <summary>The locks to acquire.</summary>
    public JsonNode Locks { get; } = locks;
}

/// <content>Locks, what each person has set, and the versions of ArcMap's day.</content>
internal static partial class LinearReferencingEndpoints
{
    private const int TheRoute = -1;

    private static readonly LrsHabits Usual = new("include", "proportionalsnap");

    private static readonly Dictionary<string, FieldType> LockFields = new(StringComparer.OrdinalIgnoreCase)
    {
        ["ObjectId"] = FieldType.BigInteger, ["NetworkId"] = FieldType.Integer, ["RouteId"] = FieldType.Text, ["LockUser"] = FieldType.Text,
        ["LockVersion"] = FieldType.Text, ["LockDateTime"] = FieldType.Date, ["EventFeatureClass"] = FieldType.Text,
    };

    // Locks keep two versions from editing one route; without versions everybody edits the same one, one request after another.
    private static bool Locking(Call call) => call.Definition.PreventsConflicts && call.Service.BranchVersionedAt is not null;

    private static void RequireLocking(Call call)
    {
        if (!Locking(call))
        {
            throw Not(call.Definition.PreventsConflicts ? $"'{call.Service.QualifiedName}' is not branch versioned, so routes are not locked in it."
                : "Conflict prevention is off in this linear referencing system. Its owner turns it on in Studio.");
        }
    }

    private static Task<JsonNode> LocksAsync(Call call)
    {
        JsonObject one = Names(call.Definition);
        one["conflictPreventionEnabled"] = Locking(call);
        one["lockTableFields"] = new JsonObject
        {
            ["objectIdFieldName"] = "ObjectId", ["networkIdFieldName"] = "NetworkId", ["routeIdFieldName"] = "RouteId", ["lockUserFieldName"] = "LockUser",
            ["lockVersionFieldName"] = "LockVersion", ["lockDateFieldName"] = "LockDateTime", ["eventFeatureClassFieldName"] = "EventFeatureClass",
        };
        return Task.FromResult<JsonNode>(new JsonObject { ["lrs"] = new JsonArray((JsonNode)one) });
    }

    private static string EventsOf(Call call, LrsLock held) => held.EventLayer == TheRoute ? string.Empty : call.Definition.EventsOf(held.EventLayer)?.Name ?? string.Empty;

    private static async Task<Func<Guid, string>> VersionNamesAsync(Call call)
    {
        Dictionary<Guid, string> names = (await call.Context.RequestServices.GetRequiredService<IBranchVersionStore>().ListAsync(call.Service.Id, call.Cancellation).ConfigureAwait(false))
            .ToDictionary(v => v.Id, v => v.QualifiedName);
        return id => id == call.Service.Id ? BranchVersioning.DefaultName : names.GetValueOrDefault(id, string.Empty);
    }

    private static JsonObject LockOf(Call call, LrsLock held, Func<Guid, string> versions, string? name = null)
    {
        LrsNetwork? network = call.Definition.Network(held.NetworkId);
        bool line = network is { SupportsLines: true };
        JsonObject said = new() { [line ? "lineId" : "routeId"] = held.Route };

        if (name is not null)
        {
            said[line ? "lineName" : "routeName"] = name;
        }

        said["layerId"] = held.EventLayer == TheRoute ? network?.LayerId : held.EventLayer;
        said["lrsNetworkId"] = held.NetworkId;
        said["lrsNetworkName"] = network?.Name;
        said["user"] = held.UserName;
        said["versionName"] = versions(held.VersionId);
        said["versionGuid"] = GlobalIds.Braced(held.VersionId);
        said["lockDate"] = held.At.ToUnixTimeMilliseconds();
        said["eventFeatureClassName"] = EventsOf(call, held);
        return said;
    }

    private static async Task<JsonNode> QueryLocksAsync(Call call)
    {
        RequireLocking(call);
        string where = await call.NeededAsync("where").ConfigureAwait(false);
        bool releasable = await call.YesAsync("returnReleasableStatus").ConfigureAwait(false);
        AttributePredicate? predicate = null;

        if (Whole(where) is { } said)
        {
            if (!WhereClause.TryParse(said, LockFields.Keys, LayerDefinition.Quote, out ParsedWhere parsed, out string? error, LockFields))
            {
                throw Not($"'where' is not understood: {error}");
            }

            predicate = parsed.Predicate;

            if (predicate is not null && StreamWhere.Unsupported(predicate) is not null)
            {
                throw Not("The locks are asked for by comparing their fields with values: =, <>, <, <=, >, >=, IN, LIKE, IS NULL, AND, OR and NOT.");
            }
        }

        Func<Guid, string> versions = await VersionNamesAsync(call).ConfigureAwait(false);
        IReadOnlyList<LrsLock> held = await call.Systems.Store.LocksAsync(call.Service.Id, call.Cancellation).ConfigureAwait(false);
        return new JsonObject
        {
            ["locks"] = new JsonArray([.. held.Where(l => predicate is null || StreamWhere.Holds(predicate, new StreamFeature(l.Id, new Point(0, 0), new Dictionary<string, object?>
            {
                ["ObjectId"] = l.Id, ["NetworkId"] = (long)l.NetworkId, ["RouteId"] = l.Route, ["LockUser"] = l.UserName, ["LockVersion"] = GlobalIds.Braced(l.VersionId),
                ["LockDateTime"] = l.At, ["EventFeatureClass"] = EventsOf(call, l),
            }))).Select(l =>
            {
                JsonObject one = LockOf(call, l, versions);

                if (releasable)
                {
                    one["releasableStatus"] = l.UserName != call.User ? "no" : l.Edited ? "onPost" : "yes";
                }

                return (JsonNode)one;
            })]),
        };
    }

    /// <summary>The locks a request names, by the routes and lines there are.</summary>
    private static async Task<IReadOnlyList<(LrsLock Lock, string? Name)>> NamedLocksAsync(Call call, string parameter, Guid versionId)
    {
        LrsSheet sheet = call.Systems.Open(call.Lrs).Sheet;
        List<(LrsLock, string?)> all = [];

        foreach (JsonElement one in await call.ListAsync(parameter).ConfigureAwait(false))
        {
            int layer = WholeOf(one, "layerId") ?? throw Not("Each lock needs a 'layerId'.");
            LrsEvent? events = call.Definition.EventsOf(layer);
            LrsNetwork network = events is null ? call.Network(layer) : call.Definition.Network(events.NetworkId)!;

            if (network.DerivedFrom is not null)
            {
                throw Not($"The routes of {network.Name} are made from another network and are not locked. Lock those of that one.");
            }

            string kind = network.SupportsLines ? "lineId" : "routeId";
            string id = TextOf(one, kind) ?? throw Not($"A lock on layer {layer} needs a '{kind}'{(network.SupportsLines ? ": its routes are locked line by line" : string.Empty)}.");
            IReadOnlyList<SheetRow> found = network.SupportsLines ? await sheet.LineAsync(network, id, call.Cancellation).ConfigureAwait(false)
                : await sheet.RoutesAsync(network, [id], call.Cancellation).ConfigureAwait(false);
            SheetRow there = found.Count > 0 ? found[0]
                : throw Not($"There is no {(network.SupportsLines ? "line" : "route")} '{id}' in {network.Name}.");
            all.Add((new LrsLock(0, network.Id, there.Text(network.SupportsLines ? LrsField.LineId : LrsField.RouteId)!, events is null ? TheRoute : layer, call.User, versionId, call.Now, false),
                there.Text(network.SupportsLines ? LrsField.LineName : LrsField.RouteName)));
        }

        return [.. all.DistinctBy(l => (l.Item1.NetworkId, l.Item1.Route, l.Item1.EventLayer))];
    }

    private static JsonObject Taken(Call call, LrsLock one) => new()
    {
        [call.Definition.Network(one.NetworkId)!.SupportsLines ? "lineId" : "routeId"] = one.Route,
        ["layerId"] = one.EventLayer == TheRoute ? call.Definition.Network(one.NetworkId)!.LayerId : one.EventLayer,
    };

    private static async Task<JsonNode> AcquireLocksAsync(Call call)
    {
        RequireLocking(call);

        if (!MayEdit(call))
        {
            throw new ExtensionCallException(call.Caller.Principal.IsAnonymous ? 401 : 403, Failed, "Only those who may edit the linear referencing system lock its routes.");
        }

        string asked = (await call.NeededAsync("editVersion").ConfigureAwait(false)).Trim('"');
        IBranchVersionStore store = call.Context.RequestServices.GetRequiredService<IBranchVersionStore>();
        BranchVersion? version = null;

        if (!BranchVersioning.IsDefault(asked))
        {
            version = BranchVersioning.Named([.. (await store.ListAsync(call.Service.Id, call.Cancellation).ConfigureAwait(false)).Where(v => BranchVersioning.MaySee(v, call.Service, call.Caller))], asked)
                ?? throw new ExtensionCallException(404, Failed, $"The version '{asked}' does not exist, or you may not see it.");

            if (!BranchVersioning.MayEdit(version, call.Service, call.Caller))
            {
                throw new ExtensionCallException(403, Failed, $"The version '{version.QualifiedName}' is {version.Access}. Only its owner edits it.");
            }
        }

        Guid versionId = version?.Id ?? call.Service.Id;
        IReadOnlyList<(LrsLock Lock, string? Name)> wanted = await NamedLocksAsync(call, "acquireLocks", versionId).ConfigureAwait(false);

        // What was posted to the default version after this one was last brought up to it is not in it: an edit here would undo it.
        if (version is not null && call.Lrs.IsDefault)
        {
            IReadOnlyList<SheetRow> since = await call.Systems.Open(call.Lrs).Sheet.ReadAsync(
                new LrsAsk(call.Definition.EditLogTableId, Where: $"{LrsField.TransactionDate} > '{version.Common.UtcDateTime:yyyy-MM-dd HH:mm:ss.fff}'"), call.Cancellation).ConfigureAwait(false);
            (LrsLock Lock, string? Name)[] behind = await BehindAsync(call, wanted, since).ConfigureAwait(false);

            if (behind.Length > 0)
            {
                return new JsonObject { ["acquireStatus"] = "esriReconcileRequired", ["unavailableLocks"] = new JsonArray([.. behind.Select(b => (JsonNode)Taken(call, b.Lock))]) };
            }
        }

        IReadOnlyList<BranchLock> open = await store.LocksAsync(call.Service.Id, call.Cancellation).ConfigureAwait(false);
        IReadOnlyList<LrsLock> refused = await call.Systems.Store.AcquireAsync(call.Service.Id, [.. wanted.Select(w => w.Lock)], held =>
            held.VersionId == versionId && (version is null || version.Access == BranchAccess.Public)
            && !open.Any(o => o.VersionId == versionId && o.Stands(call.Now) && (o.Writes || version is null) && o.PrincipalName.Equals(held.UserName, StringComparison.OrdinalIgnoreCase)),
            call.Cancellation).ConfigureAwait(false);

        if (refused.Count == 0)
        {
            return new JsonObject { ["acquireStatus"] = "esriSuccess", ["acquiredLocks"] = new JsonArray([.. wanted.Select(w => (JsonNode)Taken(call, w.Lock))]) };
        }

        Func<Guid, string> versions = await VersionNamesAsync(call).ConfigureAwait(false);
        return new JsonObject
        {
            ["acquireStatus"] = "esriCouldNotAcquireAllLocks",
            ["unavailableLocks"] = new JsonArray([.. refused.Select(r => (JsonNode)LockOf(call, r, versions, wanted.FirstOrDefault(w => w.Lock.NetworkId == r.NetworkId && w.Lock.Route == r.Route).Name))]),
        };
    }

    /// <summary>Those of some locks whose route is in some rows of the edit log.</summary>
    private static async Task<(LrsLock Lock, string? Name)[]> BehindAsync(Call call, IReadOnlyList<(LrsLock Lock, string? Name)> locks, IReadOnlyList<SheetRow> log)
    {
        LrsSheet sheet = call.Systems.Open(call.Lrs).Sheet;
        HashSet<(int, string)> edited = [];

        foreach (IGrouping<int, SheetRow> rows in log.GroupBy(r => (int)(r.Number(LrsField.NetworkId) ?? -1)))
        {
            string[] ids = [.. rows.SelectMany(r => new[] { r.Text(LrsField.RouteId), r.Text(LrsField.ToRouteId) }).OfType<string>().Distinct()];
            edited.UnionWith(ids.Select(i => (rows.Key, i.ToUpperInvariant())));

            if (call.Definition.Network(rows.Key) is { SupportsLines: true } network)
            {
                edited.UnionWith((await sheet.RoutesAsync(network, ids, call.Cancellation).ConfigureAwait(false))
                    .Select(r => r.Text(LrsField.LineId)).OfType<string>().Select(l => (rows.Key, l.ToUpperInvariant())));
            }
        }

        return [.. locks.Where(l => edited.Contains((l.Lock.NetworkId, l.Lock.Route.ToUpperInvariant())))];
    }

    private static async Task<JsonNode> ReleaseLocksAsync(Call call)
    {
        RequireLocking(call);

        if (call.Caller.Principal.IsAnonymous)
        {
            throw new ExtensionCallException(401, Failed, "Sign in to release your locks.");
        }

        IReadOnlyList<(LrsLock Lock, string? Name)> named = await NamedLocksAsync(call, "releaseLocks", call.Service.Id).ConfigureAwait(false);
        IReadOnlyList<LrsLock> held = await call.Systems.Store.LocksAsync(call.Service.Id, call.Cancellation).ConfigureAwait(false);
        IReadOnlyList<BranchLock> open = await call.Context.RequestServices.GetRequiredService<IBranchVersionStore>().LocksAsync(call.Service.Id, call.Cancellation).ConfigureAwait(false);
        List<(LrsLock Lock, string? Name)> free = [];
        string? why = null;

        foreach ((LrsLock one, string? name) in named)
        {
            LrsLock? there = held.FirstOrDefault(h => h.NetworkId == one.NetworkId && h.Route == one.Route && h.EventLayer == one.EventLayer);
            string? refused = there is null ? "esriCouldNotReleaseAllLocks"
                : there.UserName != call.User ? "esriCouldNotReleaseAllLocksOwnedByOtherUsers"
                : open.Any(o => o.VersionId == there.VersionId && o.Writes && o.Principal == call.Caller.Principal.Id && o.Stands(call.Now)) ? "esriCouldNotReleaseAllLocksActiveEditSession"
                : there.Edited && there.VersionId != call.Service.Id ? "esriCouldNotReleaseAllLocksPostRequired" : null;

            if (refused is null)
            {
                free.Add((there!, name));
            }

            why ??= refused;
        }

        // In the default version a route's events must have followed its edits before anybody else edits it.
        (LrsLock Lock, string? Name)[] pending = !free.Any(f => f.Lock.VersionId == call.Service.Id && f.Lock.Edited) ? []
            : await BehindAsync(call, [.. free.Where(f => f.Lock.VersionId == call.Service.Id)], await PendingAsync(call, call.Systems.Open(call.Lrs)).ConfigureAwait(false)).ConfigureAwait(false);

        if (pending.Length > 0)
        {
            why ??= "esriCouldNotReleaseAllLocksNeedToRunAebGpToolOnDefault";
            free.RemoveAll(f => pending.Any(p => p.Lock.Id == f.Lock.Id));
        }

        await call.Systems.Store.ReleaseAsync(call.Service.Id, [.. free.Select(f => f.Lock.Id)], call.Cancellation).ConfigureAwait(false);
        return new JsonObject { ["releaseStatus"] = why ?? "esriSuccess", ["releasedLocks"] = new JsonArray([.. free.Select(f => (JsonNode)Taken(call, f.Lock))]) };
    }

    /// <summary>The rows of the edit log the events have not followed, in the order they were written.</summary>
    private static async Task<IReadOnlyList<SheetRow>> PendingAsync(Call call, LrsEditor editor) =>
        [.. (await editor.Sheet.ReadAsync(new LrsAsk(call.Definition.EditLogTableId, Where: $"{LrsField.Processed} IS NULL OR {LrsField.Processed} <> 1"), call.Cancellation).ConfigureAwait(false))
            .OrderBy(r => r.ObjectId)];

    /// <summary>Refuses an edit of routes and events that its editor has not locked in this version.</summary>
    /// <returns>The locks it was made under.</returns>
    private static async Task<IReadOnlyList<LrsLock>> RequireLocksAsync(Call call, LrsEditor editor, bool bypasses)
    {
        if (!Locking(call))
        {
            return [];
        }

        HashSet<(int Network, string Route, int Layer)> needed = [];

        // A new route is nobody else's yet.
        foreach (RouteEdit edit in editor.Edits.Where(e => e.Network.DerivedFrom is null && e.Activity != RouteActivity.Create))
        {
            needed.Add((edit.Network.Id, edit.RouteId, TheRoute));
        }

        foreach (SheetRow row in editor.Sheet.Changed)
        {
            if (call.Definition.EventsOf(row.LayerId) is { } events)
            {
                needed.UnionWith(((string[])[LrsField.RouteId, LrsField.ToRouteId]).SelectMany(f => new[] { row.Text(f), row.Before.GetValueOrDefault(f) as string }).OfType<string>()
                    .Select(r => (events.NetworkId, r, events.LayerId)));
            }
        }

        HashSet<string> fresh = [.. editor.Edits.Where(e => e.Activity == RouteActivity.Create).Select(e => e.RouteId.ToUpperInvariant())];
        needed.RemoveWhere(n => fresh.Contains(n.Route.ToUpperInvariant()));
        List<(int Network, string Route, int Layer)> by = [];

        foreach (IGrouping<int, (int Network, string Route, int Layer)> of in needed.GroupBy(n => n.Network))
        {
            if (call.Definition.Network(of.Key) is not { SupportsLines: true } network)
            {
                by.AddRange(of);
                continue;
            }

            ILookup<string, string?> lines = (await editor.Sheet.RoutesAsync(network, [.. of.Select(o => o.Route).Distinct()], call.Cancellation).ConfigureAwait(false))
                .ToLookup(r => r.Text(LrsField.RouteId)!.ToUpperInvariant(), r => r.Text(LrsField.LineId));
            by.AddRange(of.SelectMany(o => lines[o.Route.ToUpperInvariant()].OfType<string>().Distinct().Select(l => (o.Network, l, o.Layer))));
        }

        IReadOnlyList<LrsLock> held = [.. (await call.Systems.Store.LocksAsync(call.Service.Id, call.Cancellation).ConfigureAwait(false))
            .Where(l => l.UserName == call.User && l.VersionId == call.Lrs.VersionId)];
        bool Covers(LrsLock l, (int Network, string Route, int Layer) n) => l.NetworkId == n.Network && l.Route.Equals(n.Route, StringComparison.OrdinalIgnoreCase)
            && (l.EventLayer == TheRoute || l.EventLayer == n.Layer);
        (int Network, string Route)[] missing = bypasses ? [] : [.. by.Where(n => !held.Any(l => Covers(l, n))).Select(n => (n.Network, n.Route)).Distinct()];

        return missing.Length == 0 ? [.. held.Where(l => by.Any(n => Covers(l, n)))]
            : throw new MissingLocksException(
                "Nothing was changed: these routes are to be locked by you, in this version, before they are edited.",
                new JsonArray([.. missing.Select(m => (JsonNode)new JsonObject
                {
                    ["networkId"] = m.Network, [call.Definition.Network(m.Network)!.SupportsLines ? "lineId" : "routeId"] = m.Route,
                })]));
    }

    // ------------------------------------------------------------------------------------------------ what each person has set

    private static async Task<JsonNode> HabitAsync(Call call, bool calibration)
    {
        if (call.Caller.Principal.IsAnonymous)
        {
            throw new ExtensionCallException(401, Failed, "Sign in: this is kept for each person.");
        }

        LrsHabits habits = await call.Systems.Store.HabitsAsync(call.Service.Id, call.User, call.Cancellation).ConfigureAwait(false) ?? Usual;
        return calibration ? new JsonObject { ["calibrationConfiguration"] = habits.Calibration } : new JsonObject { ["cartoRealignConfiguration"] = habits.CartoRealign };
    }

    private static async Task<JsonNode> SetHabitAsync(Call call, string name)
    {
        if (call.Caller.Principal.IsAnonymous)
        {
            throw new ExtensionCallException(401, Failed, "Sign in: this is kept for each person.");
        }

        string said = (await call.NeededAsync(name).ConfigureAwait(false)).Trim('"').ToLowerInvariant();
        bool calibration = name == "calibrationConfiguration";
        string[] known = calibration ? ["include", "exclude"] : ["proportionalsnap", "delete", "ignore"];

        if (!known.Contains(said))
        {
            throw Not($"'{name}' is one of {string.Join(", ", known)}.");
        }

        LrsHabits habits = await call.Systems.Store.HabitsAsync(call.Service.Id, call.User, call.Cancellation).ConfigureAwait(false) ?? Usual;
        await call.Systems.Store.SaveHabitsAsync(call.Service.Id, call.User, calibration ? habits with { Calibration = said } : habits with { CartoRealign = said }, call.Cancellation).ConfigureAwait(false);
        return new JsonObject { ["success"] = true };
    }

    // ------------------------------------------------------------------------------------------------ versions, as ArcMap asked for them

    /// <summary>The three operations Esri replaced in 11.1 with the service for versions, which does them here too.</summary>
    private static async Task<JsonNode> ThroughVersionsAsync(Call call, string operation)
    {
        Dictionary<string, string> said = [];

        async Task PassAsync(string to, string from, bool needed = false)
        {
            if ((needed ? await call.NeededAsync(from).ConfigureAwait(false) : await call.AskedAsync(from).ConfigureAwait(false)) is { } value)
            {
                said[to] = value.Trim('"');
            }
        }

        string? target = operation switch { "create" => "parentVersion", "reconcile" => "targetVersion", _ => null };

        if (target is not null && !BranchVersioning.IsDefault((await call.NeededAsync(target).ConfigureAwait(false)).Trim('"')))
        {
            throw Not($"'{target}' is {BranchVersioning.DefaultName}: every version is made from the default version and goes back to it.");
        }

        // Esri's page for deleting a version is gone, and clients spell the name both ways.
        string named = operation == "reconcile" ? "editVersion"
            : operation == "delete" && await call.AskedAsync("name").ConfigureAwait(false) is null && await call.AskedAsync("versionName").ConfigureAwait(false) is not null ? "versionName" : "name";
        await PassAsync("versionName", named, needed: true).ConfigureAwait(false);

        if (operation == "create")
        {
            await PassAsync("description", "description").ConfigureAwait(false);
            said["accessPermission"] = BranchAccess.Public;
        }
        else if (operation == "reconcile")
        {
            await PassAsync("withPost", "withPost").ConfigureAwait(false);
            await PassAsync("checkOnly", "checkOnly").ConfigureAwait(false);
            said["abortIfConflicts"] = "true";
        }

        JsonNode done = await VersionManagementEndpoints.ForRoutesAsync(call.Context, call.Service, operation, said, call.Cancellation).ConfigureAwait(false);
        return operation switch
        {
            "create" => new JsonObject { ["versionName"] = done["versionInfo"]?["versionName"]?.DeepClone() },
            "reconcile" when done["needsReconcile"] is null => new JsonObject { ["hasConflicts"] = done["hasConflicts"]?.DeepClone() },
            _ => done,
        };
    }
}
