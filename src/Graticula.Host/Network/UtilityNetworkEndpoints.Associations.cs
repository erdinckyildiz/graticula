using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Threading.Tasks;
using Graticula.Api.ArcGis;
using Graticula.Features;
using Graticula.Geometries;
using Graticula.Network.Utility;
using Microsoft.Extensions.DependencyInjection;

namespace Graticula.Host.Network;

/// <content>Associations, the places of what has no shape, and subnetworks — ADR-370 §5.4 and §5.5.</content>
internal static partial class UtilityNetworkEndpoints
{
    private const int MostGeometries = 10_000;

    private static string Kind(AssociationKind kind) => Lower(kind);

    private static HashSet<AssociationKind>? KindsOf(string? said)
    {
        string[] names = Words(said);

        return names.Length == 0 ? null : new HashSet<AssociationKind>(names.Select(n =>
            n.Equals("connectivity", StringComparison.OrdinalIgnoreCase) ? AssociationKind.JunctionJunctionConnectivity
            : Enum.TryParse(n, true, out AssociationKind kind) && !int.TryParse(n, out _) ? kind
            : throw new NetworkCallException(400, Failed, $"'{n}' is not a type of association. They are {string.Join(", ", Enum.GetValues<AssociationKind>().Select(Kind))}.")));
    }

    private static IReadOnlyList<(Guid Id, int Terminal)> ElementsOf(JsonElement? sent, bool needed)
    {
        if (sent is not { ValueKind: JsonValueKind.Array } list || list.GetArrayLength() == 0)
        {
            return needed ? throw new NetworkCallException(400, Missing, "'elements' is required: an array of {\"networkSourceId\", \"globalId\"}.") : [];
        }

        return
        [
            .. list.EnumerateArray().Select(e => (
                e.ValueKind == JsonValueKind.Object && e.TryGetProperty("globalId", out JsonElement id) && Guid.TryParse(id.ToString(), out Guid read) ? read
                    : throw new NetworkCallException(400, Failed, "Each of 'elements' has a globalId."),
                e.TryGetProperty("terminalId", out JsonElement t) && t.ValueKind == JsonValueKind.Number && t.TryGetInt32(out int terminal) && terminal > 0 ? terminal : 0)),
        ];
    }

    /// <summary>Associations as they are now, each with whether it was validated and what is wrong with it.</summary>
    private sealed record Joined(Web Web, UtilitySnapshot? Validated, Dictionary<Guid, UtilityError> Errors)
    {
        public bool IsDirty(UtilityAssociation a) => Validated is not null && !(Validated.Associations.TryGetValue(a.GlobalId, out UtilityAssociation was) && was == a);

        public JsonObject Say(UtilityAssociation a)
        {
            UtilityError? wrong = Errors.GetValueOrDefault(a.GlobalId);
            JsonObject said = new()
            {
                ["globalId"] = GlobalIds.Braced(a.GlobalId), ["fromNetworkSourceId"] = a.FromSource, ["fromGlobalId"] = GlobalIds.Braced(a.FromId),
                ["fromTerminalId"] = a.FromTerminal > 0 ? a.FromTerminal : -1, ["toNetworkSourceId"] = a.ToSource, ["toGlobalId"] = GlobalIds.Braced(a.ToId),
                ["toTerminalId"] = a.ToTerminal > 0 ? a.ToTerminal : -1, ["associationType"] = Kind(a.Kind), ["percentAlong"] = a.PercentAlong,
                ["status"] = IsDirty(a) ? 1 : 0, ["isContentVisible"] = a.ContentVisible, ["objectId"] = a.ObjectId,
            };

            if (wrong is not null)
            {
                said["errorCode"] = (int)wrong.Code;
                said["errorMessage"] = wrong.Message;
            }

            return said;
        }
    }

    private static async Task<Joined> JoinedAsync(Call call)
    {
        ValidatedNetwork? validated = await call.Networks.ValidatedAsync(call.Network, call.Cancellation).ConfigureAwait(false);
        PresentNetwork present = await call.Networks.PresentAsync(call.Network, call.Cancellation).ConfigureAwait(false);
        Dictionary<Guid, UtilityError> errors = [];

        foreach (UtilityError error in validated?.Topology.Errors ?? [])
        {
            errors.TryAdd(error.GlobalId, error);
        }

        return new Joined(new Web(present.Snapshot), validated?.Snapshot, errors);
    }

    private static async Task<JsonNode> AssociationsAsync(Call call)
    {
        IReadOnlyList<(Guid Id, int Terminal)> of = ElementsOf(await call.JsonAsync("elements").ConfigureAwait(false), needed: true);
        HashSet<AssociationKind>? kinds = KindsOf(await call.AskedAsync("types").ConfigureAwait(false));
        Joined joined = await JoinedAsync(call).ConfigureAwait(false);
        HashSet<Guid> seen = [];
        JsonArray said = [];

        foreach ((Guid id, int terminal) in of)
        {
            foreach (UtilityAssociation a in joined.Web.Of(id))
            {
                // A terminal asked for leaves out what is connected at another; what holds the device holds all of it.
                int at = a.FromId == id ? a.FromTerminal : a.ToTerminal;

                if ((kinds?.Contains(a.Kind) ?? true) && (terminal == 0 || at <= 0 || at == terminal) && seen.Add(a.GlobalId))
                {
                    said.Add((JsonNode)joined.Say(a));
                }
            }
        }

        return new JsonObject { ["associations"] = said, ["success"] = true };
    }

    private static async Task<JsonNode> TraverseAsync(Call call)
    {
        IReadOnlyList<(Guid Id, int Terminal)> of = ElementsOf(await call.JsonAsync("elements").ConfigureAwait(false), needed: false);
        string type = await call.AskedAsync("type").ConfigureAwait(false) ?? "unspecified";
        string direction = await call.AskedAsync("direction").ConfigureAwait(false) ?? "descending";
        string dirty = await call.AskedAsync("dirtyStatusFilter").ConfigureAwait(false) ?? "none";
        string wrong = await call.AskedAsync("errorStatusFilter").ConfigureAwait(false) ?? "none";
        bool stop = await call.YesAsync("stopAtFirstSpatial", otherwise: true).ConfigureAwait(false);
        int depth = await call.WholeAsync("maxDepth").ConfigureAwait(false) is { } most and >= 0 ? most : int.MaxValue;
        bool contained = false;

        void Known(string name, string value, params string[] among)
        {
            if (!among.Contains(value, StringComparer.Ordinal))
            {
                throw new NetworkCallException(400, Failed, $"'{name}' is {string.Join(", ", among[..^1])} or {among[^1]}, not '{value}'.");
            }
        }

        Known("type", type, "unspecified", "dirtyAreaExpansion", "firstContainers", "spatialParents", "topContainers", "errorsNotModified", "modifiedObjects");
        Known("direction", direction, "ascending", "descending");
        Known("dirtyStatusFilter", dirty, "none", "dirty", "notDirty");
        Known("errorStatusFilter", wrong, "none", "inError", "notInError");
        string[] ways = [direction];

        if (type != "unspecified")
        {
            depth = int.MaxValue;
            (ways, dirty, wrong, stop, contained) = type switch
            {
                "dirtyAreaExpansion" => ((string[])["descending", "ascending"], "dirty", "none", true, false),
                "firstContainers" => (["ascending"], "none", "none", true, true),
                "spatialParents" => (["ascending"], "none", "none", true, false),
                "topContainers" => (["ascending"], "none", "none", false, true),
                "errorsNotModified" => (["descending"], "notDirty", "inError", true, false),
                _ => (["descending"], "dirty", "none", true, false),
            };
        }

        Joined joined = await JoinedAsync(call).ConfigureAwait(false);
        Dictionary<Guid, UtilityAssociation> found = [];
        HashSet<Guid> objects = [.. of.Select(e => e.Id)];

        foreach (string way in ways)
        {
            HashSet<Guid> seen = [.. of.Select(e => e.Id)];
            List<Guid> level = [.. seen];

            for (int step = 0; step < depth && level.Count > 0; step++)
            {
                List<Guid> next = [];

                foreach (Guid id in level)
                {
                    foreach (UtilityAssociation a in way == "ascending" ? joined.Web.Up(id) : joined.Web.Down(id))
                    {
                        if ((contained && a.Kind != AssociationKind.Containment)
                            || (dirty != "none" && joined.IsDirty(a) != (dirty == "dirty")) || (wrong != "none" && joined.Errors.ContainsKey(a.GlobalId) != (wrong == "inError")))
                        {
                            continue;
                        }

                        found.TryAdd(a.GlobalId, a);
                        Guid beyond = way == "ascending" ? a.FromId : a.ToId;
                        objects.Add(beyond);

                        if (seen.Add(beyond) && !(stop && joined.Web.HasShape(beyond)))
                        {
                            next.Add(beyond);
                        }
                    }
                }

                level = next;
            }
        }

        return new JsonObject
        {
            ["associations"] = new JsonArray([.. found.Values.Select(a => (JsonNode)joined.Say(a))]),
            ["objects"] = new JsonArray([.. objects.Select(joined.Web.Snapshot.Elements.GetValueOrDefault).OfType<UtilityElement>()
                .Select(e => (JsonNode)new JsonObject { ["sourceId"] = e.SourceId, ["globalId"] = GlobalIds.Braced(e.GlobalId) })]),
            ["success"] = true,
        };
    }

    // ------------------------------------------------------------------------------------------------ places

    /// <summary>The line drawn for an association: from the place of the one to the place of the other.</summary>
    private static LineString? Between(Web web, UtilityAssociation a)
    {
        if (web.PlacesOf(a.FromId) is not [var from, ..])
        {
            return null;
        }

        // Of several places the nearest is the one a reader means.
        (double X, double Y, double Z)[] ends = [.. web.PlacesOf(a.ToId).OrderBy(p => Math.Pow(p.X - from.X, 2) + Math.Pow(p.Y - from.Y, 2)).Take(1)];
        return ends.Length == 0 ? null : new LineString(XySequence.Wrap([from.X, from.Y, ends[0].X, ends[0].Y],
            from.Z != 0 || ends[0].Z != 0 ? [from.Z, ends[0].Z] : null, null));
    }

    private static async Task<int> MostAsync(Call call)
    {
        int most = await call.WholeAsync("maxGeometryCount").ConfigureAwait(false) ?? throw new NetworkCallException(400, Missing, "'maxGeometryCount' is required.");
        return most > 0 ? Math.Min(most, MostGeometries) : throw new NetworkCallException(400, Failed, "'maxGeometryCount' is at least 1.");
    }

    /// <summary>The kinds of association a request turns on one by one.</summary>
    private static async Task<Func<AssociationKind, bool>> WantedAsync(Call call)
    {
        bool attached = await call.YesAsync("attachmentAssociations").ConfigureAwait(false), contained = await call.YesAsync("containmentAssociations").ConfigureAwait(false),
            connected = await call.YesAsync("connectivityAssociations").ConfigureAwait(false);
        return kind => kind switch { AssociationKind.Attachment => attached, AssociationKind.Containment => contained, _ => connected };
    }

    private static async Task<JsonArray> DrawnAsync(Call call, IReadOnlyList<UtilityAssociation> all, List<LineString> lines, int outSr)
    {
        IReadOnlyList<Geometry> placed = lines;

        if (outSr != call.Srid && lines.Count > 0)
        {
            placed = (await call.Context.RequestServices.GetRequiredService<IProjector>().ProjectAsync([.. lines], call.Srid, outSr, call.Cancellation).ConfigureAwait(false)).Projected;
        }

        return new JsonArray([.. all.Select((a, i) => (JsonNode)new JsonObject
        {
            ["globalId"] = GlobalIds.Braced(a.GlobalId), ["associationType"] = a.Kind == AssociationKind.JunctionJunctionConnectivity ? "connectivity" : Kind(a.Kind),
            ["fromNetworkSourceId"] = a.FromSource, ["fromGlobalId"] = GlobalIds.Braced(a.FromId), ["fromTerminalId"] = a.FromTerminal,
            ["toNetworkSourceId"] = a.ToSource, ["toGlobalId"] = GlobalIds.Braced(a.ToId), ["toTerminalId"] = a.ToTerminal, ["isContentVisible"] = a.ContentVisible,
            ["objectId"] = a.ObjectId, ["geometry"] = Shapes.Of(placed[i]),
        })]);
    }

    private static async Task<JsonNode> SynthesizeAsync(Call call)
    {
        int most = await MostAsync(call).ConfigureAwait(false);
        Func<AssociationKind, bool> wanted = await WantedAsync(call).ConfigureAwait(false);
        (double XMin, double YMin, double XMax, double YMax) within = await ExtentAsync(
            call, await call.JsonAsync("extent").ConfigureAwait(false) ?? throw new NetworkCallException(400, Missing, "'extent' is required."), "extent").ConfigureAwait(false);
        int outSr = await OutSrAsync(call).ConfigureAwait(false) ?? call.Srid;
        Web web = new((await call.Networks.PresentAsync(call.Network, call.Cancellation).ConfigureAwait(false)).Snapshot);
        List<UtilityAssociation> all = [];
        List<LineString> lines = [];
        bool exceeded = false;

        bool In(double x, double y) => x >= within.XMin && x <= within.XMax && y >= within.YMin && y <= within.YMax;

        foreach (UtilityAssociation a in web.Snapshot.Associations.Values.Where(a => wanted(a.Kind)))
        {
            if (Between(web, a) is not { } line || !In(line.Coordinates.X(0), line.Coordinates.Y(0)) || !In(line.Coordinates.X(1), line.Coordinates.Y(1)))
            {
                continue;
            }

            if (all.Count == most)
            {
                exceeded = true;
                break;
            }

            all.Add(a);
            lines.Add(line);
        }

        return new JsonObject
        {
            ["maxGeometryCountExceeded"] = exceeded, ["associations"] = await DrawnAsync(call, all, lines, outSr).ConfigureAwait(false),
            ["spatialReference"] = Reference(outSr), ["success"] = true,
        };
    }

    private static async Task<JsonObject> LocationsAsync(Call call)
    {
        int most = await MostAsync(call).ConfigureAwait(false);
        Func<AssociationKind, bool> wanted = await WantedAsync(call).ConfigureAwait(false);
        bool places = await call.YesAsync("locations").ConfigureAwait(false);
        int outSr = await OutSrAsync(call).ConfigureAwait(false) ?? call.Srid;

        if (await call.JsonAsync("objects").ConfigureAwait(false) is not { ValueKind: JsonValueKind.Array } objects)
        {
            throw new NetworkCallException(400, Missing, "'objects' is required: an array of {\"sourceId\", \"globalIds\"}.");
        }

        Guid[] ids = [.. objects.EnumerateArray().SelectMany(o => o.ValueKind == JsonValueKind.Object && o.TryGetProperty("globalIds", out JsonElement list)
            && list.ValueKind == JsonValueKind.Array ? list.EnumerateArray() : default).Select(g => IdOf(g.ToString())).Distinct()];
        Web web = new((await call.Networks.PresentAsync(call.Network, call.Cancellation).ConfigureAwait(false)).Snapshot);
        List<(Guid Id, IReadOnlyList<(double X, double Y, double Z)> At)> located = places
            ? [.. ids.Where(web.Snapshot.Elements.ContainsKey).Select(id => (id, web.PlacesOf(id)))] : [];
        bool exceeded = located.Sum(l => l.At.Count) > most;
        Queue<Geometry> points = new(located.SelectMany(l => l.At).Take(most).Select(p => Point.Create(p.X, p.Y, p.Z == 0 ? null : p.Z, null)));

        if (outSr != call.Srid && points.Count > 0)
        {
            points = new((await call.Context.RequestServices.GetRequiredService<IProjector>().ProjectAsync([.. points], call.Srid, outSr, call.Cancellation).ConfigureAwait(false)).Projected);
        }

        JsonArray said = [];

        foreach ((Guid id, IReadOnlyList<(double X, double Y, double Z)> at) in located)
        {
            JsonArray these = [];

            for (int i = 0; i < at.Count && points.TryDequeue(out Geometry? point); i++)
            {
                these.Add((JsonNode)Shapes.Of(point));
            }

            JsonObject one = new() { ["sourceId"] = web.Snapshot.Elements[id].SourceId, ["globalId"] = GlobalIds.Braced(id), ["isLocatable"] = at.Count > 0 };

            if (these.Count > 0)
            {
                one["geometry"] = new JsonObject { ["geometries"] = these };
            }

            said.Add((JsonNode)one);
        }

        List<UtilityAssociation> joins = [.. ids.SelectMany(web.Of).Where(a => wanted(a.Kind)).DistinctBy(a => a.GlobalId)];
        List<(UtilityAssociation A, LineString Line)> drawn = [.. joins.Select(a => (a, Between(web, a)!)).Where(d => d.Item2 is not null)];
        exceeded |= drawn.Count > most;
        drawn = [.. drawn.Take(most)];

        return new JsonObject
        {
            ["exceededTransferLimit"] = exceeded, ["objects"] = said,
            ["associations"] = await DrawnAsync(call, [.. drawn.Select(d => d.A)], [.. drawn.Select(d => d.Line)], outSr).ConfigureAwait(false),
            ["spatialReference"] = Reference(outSr), ["success"] = true,
        };
    }

    /// <summary>An envelope a request sends, in the network's own coordinates.</summary>
    private static async Task<(double XMin, double YMin, double XMax, double YMax)> ExtentAsync(Call call, JsonElement sent, string name)
    {
        double[] box;

        try
        {
            box = [.. ((string[])["xmin", "ymin", "xmax", "ymax"]).Select(n => sent.GetProperty(n).GetDouble())];
        }
        catch (Exception e) when (e is InvalidOperationException or KeyNotFoundException or FormatException)
        {
            throw new NetworkCallException(400, Failed, $"'{name}' is an envelope: xmin, ymin, xmax, ymax and a spatialReference.");
        }

        if (sent.TryGetProperty("spatialReference", out JsonElement reference) && WkidOf(reference) is { } wkid && ArcGisGeometryReader.Canonical(wkid) is var from && from != call.Srid)
        {
            // The sides are bent by the projection, so points along them are taken and not only the corners.
            Geometry[] rim = [.. Enumerable.Range(0, 9).SelectMany(i => Enumerable.Range(0, 9).Where(j => i % 8 == 0 || j % 8 == 0)
                .Select(j => (Geometry)new Point(box[0] + ((box[2] - box[0]) * i / 8), box[1] + ((box[3] - box[1]) * j / 8))))];
            Point[] there = [.. (await call.Context.RequestServices.GetRequiredService<IProjector>().ProjectAsync(rim, from, call.Srid, call.Cancellation).ConfigureAwait(false))
                .Projected.OfType<Point>()];
            return (there.Min(p => p.X), there.Min(p => p.Y), there.Max(p => p.X), there.Max(p => p.Y));
        }

        return (box[0], box[1], box[2], box[3]);
    }

    // ------------------------------------------------------------------------------------------------ subnetworks

    private static async Task<JsonObject> UpdateSubnetworkAsync(Call call)
    {
        await RequireEditorAsync(call).ConfigureAwait(false);
        string domain = await call.NeededAsync("domainNetworkName").ConfigureAwait(false), tier = await call.NeededAsync("tierName").ConfigureAwait(false);
        string? only = await call.AskedAsync("subnetworkName").ConfigureAwait(false);
        bool all = await call.YesAsync("allSubnetworksInTier").ConfigureAwait(false), goOn = await call.YesAsync("continueOnFailure").ConfigureAwait(false);

        if (only is null && !all)
        {
            throw new NetworkCallException(400, Missing, "Name a 'subnetworkName', or send allSubnetworksInTier true.");
        }

        (DateTimeOffset moment, int updated, IReadOnlyList<(string Name, string Message)> failures) = await call.Networks.UpdateAsync(
            call.Network, domain, tier, all ? null : only, goOn && all, await call.JsonAsync("traceConfiguration").ConfigureAwait(false),
            await call.YesAsync("force").ConfigureAwait(false), call.Cancellation).ConfigureAwait(false);
        JsonObject answer = Done(moment);

        if (goOn && all)
        {
            answer["failures"] = new JsonArray([.. failures.Select(f => (JsonNode)new JsonObject { ["subnetworkName"] = f.Name, ["extendedCode"] = Failed, ["message"] = f.Message })]);
        }

        await AuditAsync(call, "updateSubnetwork", new { domain, tier, only, updated, failed = failures.Count }).ConfigureAwait(false);
        return answer;
    }

    private static async Task<JsonObject> UpdateIsConnectedAsync(Call call)
    {
        await RequireOwnerAsync(call, "updates the network's connected features").ConfigureAwait(false);
        return Done((await call.Networks.ConnectAsync(call.Network, call.Cancellation).ConfigureAwait(false)).Moment);
    }

    private static async Task<JsonNode> EnableControllerAsync(Call call)
    {
        await RequireEditorAsync(call).ConfigureAwait(false);
        int source = await call.WholeAsync("networkSourceId").ConfigureAwait(false) ?? throw new NetworkCallException(400, Missing, "'networkSourceId' is required.");
        Guid feature = IdOf(await call.NeededAsync("featureGlobalId").ConfigureAwait(false));
        int terminal = await call.WholeAsync("terminalId").ConfigureAwait(false) ?? throw new NetworkCallException(400, Missing, "'terminalId' is required.");
        string controller = await call.NeededAsync("subnetworkControllerName").ConfigureAwait(false), tier = await call.NeededAsync("tierName").ConfigureAwait(false);
        string? subnetwork = await call.AskedAsync("subnetworkName").ConfigureAwait(false), description = await call.AskedAsync("description").ConfigureAwait(false),
            said = await call.AskedAsync("notes").ConfigureAwait(false);
        int? outSr = await OutSrAsync(call).ConfigureAwait(false);
        EditNotes notes = Notes(call, outSr);
        DateTimeOffset moment = await call.Networks.NotingAsync(notes, () => call.Networks.ControlAsync(
            call.Network, source, feature, terminal, controller, subnetwork, tier, description, said, call.Cancellation)).ConfigureAwait(false);
        JsonObject answer = Done(moment);
        Say(answer, notes, outSr ?? call.Srid);
        await AuditAsync(call, "enableSubnetworkController", new { controller, subnetwork, tier }).ConfigureAwait(false);
        return answer;
    }

    private static async Task<JsonNode> DisableControllerAsync(Call call)
    {
        await RequireEditorAsync(call).ConfigureAwait(false);
        Guid feature = IdOf(await call.NeededAsync("featureGlobalId").ConfigureAwait(false));
        int terminal = await call.WholeAsync("terminalId").ConfigureAwait(false) ?? throw new NetworkCallException(400, Missing, "'terminalId' is required.");
        int? outSr = await OutSrAsync(call).ConfigureAwait(false);
        EditNotes notes = Notes(call, outSr);
        DateTimeOffset moment = await call.Networks.NotingAsync(notes, () => call.Networks.UncontrolAsync(call.Network, feature, terminal, call.Cancellation)).ConfigureAwait(false);
        JsonObject answer = Done(moment);
        Say(answer, notes, outSr ?? call.Srid);
        await AuditAsync(call, "disableSubnetworkController", new { feature, terminal }).ConfigureAwait(false);
        return answer;
    }
}
