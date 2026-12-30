using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Threading.Tasks;
using Graticula.Api.ArcGis;
using Graticula.Catalog;
using Graticula.Features;
using Graticula.Geometries;
using Graticula.Network.Utility;
using Graticula.Platform.Catalog;
using Microsoft.Extensions.DependencyInjection;
using static Graticula.Host.Network.ExtensionCalls;

namespace Graticula.Host.Network;

/// <content>Traces and exports, and the forms their results are answered in — ADR-370 §5.4.</content>
internal static partial class UtilityNetworkEndpoints
{
    /// <summary>One form a trace's result is asked for in.</summary>
    private sealed record ResultType(string Type)
    {
        public bool Geometry { get; init; }

        public bool Propagated { get; init; }

        public bool Described { get; init; }

        public bool Flow { get; init; }

        public IReadOnlyList<string> Attributes { get; init; } = [];

        public IReadOnlyList<(int Source, string Field)> Fields { get; init; } = [];

        public JsonObject Echo()
        {
            JsonObject said = new()
            {
                ["type"] = Type, ["includeGeometry"] = Geometry, ["includePropagatedValues"] = Propagated, ["includeDomainDescriptions"] = Described,
                ["networkAttributeNames"] = new JsonArray([.. Attributes.Select(a => (JsonNode)a)]), ["diagramTemplateName"] = string.Empty,
                ["resultTypeFields"] = new JsonArray([.. Fields.Select(f => (JsonNode)new JsonObject { ["networkSourceId"] = f.Source, ["fieldName"] = f.Field })]),
            };

            if (Flow)
            {
                said["includeFlowDirections"] = true;
            }

            return said;
        }
    }

    private static readonly string[] ResultNames = ["elements", "aggregatedGeometry", "features", "connectivity", "associations", "paths", "controllers"];

    private static IReadOnlyList<ResultType> ResultsOf(JsonElement? sent)
    {
        if (sent is not { ValueKind: JsonValueKind.Array } list || list.GetArrayLength() == 0)
        {
            return [new ResultType("elements")];
        }

        static bool Yes(JsonElement o, string name) => o.TryGetProperty(name, out JsonElement v)
            && (v.ValueKind == JsonValueKind.True || (v.ValueKind == JsonValueKind.String && bool.TryParse(v.GetString(), out bool b) && b));

        return
        [
            .. list.EnumerateArray().Select(o =>
            {
                string? type = o.ValueKind == JsonValueKind.Object && o.TryGetProperty("type", out JsonElement t) ? t.GetString() : null;

                if (ResultNames.FirstOrDefault(n => n.Equals(type, StringComparison.OrdinalIgnoreCase)) is not { } known)
                {
                    throw new ExtensionCallException(400, Failed, type is "circuits" or "relatedRecords"
                        ? $"The result type '{type}' is not offered: {(type == "circuits" ? "circuits are a telecom network's" : "ask queryRelatedRecords for the features of the result")}."
                        : $"'{type}' is not a result type. They are {string.Join(", ", ResultNames)}.");
                }

                return new ResultType(known)
                {
                    Geometry = Yes(o, "includeGeometry"), Propagated = Yes(o, "includePropagatedValues"), Described = Yes(o, "includeDomainDescriptions"),
                    Flow = Yes(o, "includeFlowDirections"),
                    Attributes = o.TryGetProperty("networkAttributeNames", out JsonElement names) && names.ValueKind == JsonValueKind.Array
                        ? [.. names.EnumerateArray().Select(n => n.ToString())] : [],
                    Fields = o.TryGetProperty("resultTypeFields", out JsonElement fields) && fields.ValueKind == JsonValueKind.Array
                        ? [.. fields.EnumerateArray().Where(f => f.ValueKind == JsonValueKind.Object).Select(f => (
                            f.TryGetProperty("networkSourceId", out JsonElement s) && s.TryGetInt32(out int source) ? source : 0,
                            (f.TryGetProperty("fieldName", out JsonElement n) || f.TryGetProperty("fieldname", out n) ? n.GetString() : null) ?? string.Empty))] : [],
                };
            }),
        ];
    }

    private static async Task<JsonObject> TraceAsync(Call call)
    {
        ValidatedNetwork validated = await call.Networks.EnabledAsync(call.Network, call.Cancellation).ConfigureAwait(false);
        await RequireNowAsync(call, validated).ConfigureAwait(false);
        JsonElement? configuration;
        IReadOnlyList<ResultType> results;
        string type;

        if (await call.AskedAsync("traceConfigurationGlobalId").ConfigureAwait(false) is { } named && named.Trim() is not ("null" or "{}"))
        {
            Guid id = IdOf(named);
            TraceConfigurationRecord kept = (await call.Networks.Store.ConfigurationsAsync(call.Service.Id, call.Cancellation).ConfigureAwait(false)).FirstOrDefault(c => c.Id == id)
                ?? throw new ExtensionCallException(404, Failed, $"There is no trace configuration {GlobalIds.Braced(id)}.");
            using JsonDocument how = JsonDocument.Parse(kept.Configuration);
            using JsonDocument forms = JsonDocument.Parse(kept.ResultTypes ?? "[]");
            (configuration, type) = (how.RootElement.Clone(), kept.TraceType);
            results = ResultsOf(await call.JsonAsync("resultTypes").ConfigureAwait(false) ?? forms.RootElement.Clone());
        }
        else
        {
            type = await call.NeededAsync("traceType").ConfigureAwait(false);
            configuration = await call.JsonAsync("traceConfiguration").ConfigureAwait(false);
            results = ResultsOf(await call.JsonAsync("resultTypes").ConfigureAwait(false));
        }

        TraceType kind = TraceConfiguration.TypeOf(type);

        if (call.Definition.Trace && kind is not (TraceType.Connected or TraceType.Upstream or TraceType.Downstream or TraceType.ShortestPath or TraceType.Path))
        {
            throw new ExtensionCallException(400, Failed, $"A trace network has no subnetworks, so it has no {Said(kind)} trace. It has connected, upstream, downstream, shortestPath and path.");
        }

        Dictionary<string, List<TraceLocation>> at = Locations(await call.JsonAsync("traceLocations").ConfigureAwait(false));
        TraceConfiguration asked = TraceConfiguration.Read(configuration);

        if (call.Definition.Trace)
        {
            // A trace network flows as its lines say, not from controllers.
            asked = asked with { Digitized = true };
        }

        IReadOnlyList<SubnetworkRow> rows = kind is TraceType.Connected or TraceType.ShortestPath or TraceType.Path && asked.FunctionBarriers.Count == 0
            ? [] : await call.Networks.SubnetworksAsync(call.Network, call.Cancellation).ConfigureAwait(false);
        IReadOnlySet<Guid> dirty = asked.ValidateConsistency ? await DirtyAsync(call, validated).ConfigureAwait(false) : new HashSet<Guid>();
        TraceResult found = UtilityTracer.Run(validated.Topology, new TraceRequest
        {
            Type = kind, Configuration = asked, Starts = at["startingPoint"], Stops = at["stoppingPoint"], Barriers = at["barrier"], FilterBarriers = at["filter"],
            Controllers = UtilityNetworks.Controllers(call.Network, rows), Dirty = dirty,
        });

        int outSr = await OutSrAsync(call).ConfigureAwait(false) ?? call.Srid;
        Teller tell = new(call, validated, found, asked, outSr);

        if (found.Inconsistent.Count > 0)
        {
            return Inconsistent(tell, $"The trace met {found.Inconsistent.Count} features that are edited or in error, so its result would not be the network as it is. "
                + "Validate the network, or send validateConsistency false.");
        }

        if (Flag(configuration, "validateLocatability") && Unlocatable(validated, found) is { Count: > 0 } lost)
        {
            found.Inconsistent.AddRange(lost);
            return Inconsistent(tell, $"{lost.Count} objects of the result are in, on or connected to nothing that is on the map.");
        }

        JsonObject answer = await tell.AnswerAsync(results, Flag(configuration, "synthesizeGeometries")).ConfigureAwait(false);
        answer["diagramName"] = string.Empty;
        answer["globalFunctionResults"] = new JsonArray([.. found.Functions.Select(f => (JsonNode)new JsonObject
        {
            ["summaryAttributeName"] = f.Function.Summary ?? string.Empty, ["functionType"] = Lower(f.Function.Type), ["functionName"] = f.Function.Name ?? string.Empty,
            ["networkAttributeName"] = f.Function.Attribute, ["conditions"] = new JsonArray(), ["result"] = double.IsFinite(f.Result) ? f.Result : null,
        })]);
        answer["kFeaturesForKNNFound"] = found.FoundNearest ?? false;
        answer["startingPointsIgnored"] = found.StartsIgnored;
        answer["warnings"] = new JsonArray([.. found.Warnings.Select(w => (JsonNode)w)]);
        answer["sourceMapping"] = tell.SourceMapping();
        answer["resultTypes"] = new JsonArray([.. results.Select(r => (JsonNode)r.Echo())]);
        return new JsonObject { ["traceResults"] = answer, ["success"] = true };
    }

    private static string Lower<T>(T value) where T : struct, Enum => char.ToLowerInvariant(value.ToString()[0]) + value.ToString()[1..];

    private static bool Flag(JsonElement? o, string name) => o is { ValueKind: JsonValueKind.Object } there && there.TryGetProperty(name, out JsonElement v)
        && (v.ValueKind == JsonValueKind.True || (v.ValueKind == JsonValueKind.String && bool.TryParse(v.GetString(), out bool b) && b));

    private static async Task<IReadOnlySet<Guid>> DirtyAsync(Call call, ValidatedNetwork validated) => new HashSet<Guid>(
        (await call.Networks.PresentAsync(call.Network, call.Cancellation).ConfigureAwait(false)).DirtyIds.Concat(validated.Topology.Errors.Select(e => e.GlobalId)));

    private static JsonObject Inconsistent(Teller tell, string message)
    {
        JsonObject answer = Failure(400, Failed, message);
        answer["traceResults"] = new JsonObject { ["failureNetworkFeatures"] = new JsonArray([.. tell.Result.Inconsistent.Take(1000).Select(e => (JsonNode)tell.Element(e))]) };
        return answer;
    }

    private static Dictionary<string, List<TraceLocation>> Locations(JsonElement? sent)
    {
        Dictionary<string, List<TraceLocation>> all = new() { ["startingPoint"] = [], ["stoppingPoint"] = [], ["barrier"] = [], ["filter"] = [] };

        foreach (JsonElement one in sent is { ValueKind: JsonValueKind.Array } list ? list.EnumerateArray() : default)
        {
            string? kind = one.ValueKind == JsonValueKind.Object && one.TryGetProperty("traceLocationType", out JsonElement t) ? t.GetString() : null;

            if (kind is not ("startingPoint" or "stoppingPoint" or "barrier"))
            {
                throw new ExtensionCallException(400, Failed, "Each of 'traceLocations' has a traceLocationType: startingPoint, stoppingPoint or barrier.");
            }

            Guid id = one.TryGetProperty("globalId", out JsonElement g) && Guid.TryParse(g.ToString(), out Guid read) ? read
                : throw new ExtensionCallException(400, Failed, "Each of 'traceLocations' has the globalId of a feature.");
            int terminal = one.TryGetProperty("terminalId", out JsonElement n) && n.ValueKind == JsonValueKind.Number && n.TryGetInt32(out int number) ? Math.Max(0, number) : 0;
            double? along = one.TryGetProperty("percentAlong", out JsonElement p) && p.ValueKind == JsonValueKind.Number ? p.GetDouble() : null;

            if (along is < 0 or > 1)
            {
                throw new ExtensionCallException(400, Failed, "'percentAlong' is between 0 and 1.");
            }

            all[kind == "barrier" && Flag(one, "isFilterBarrier") ? "filter" : kind].Add(new TraceLocation(id, terminal, along));
        }

        return all;
    }

    /// <summary>Which of a result's objects without a shape are in, on or connected to nothing that has one.</summary>
    private static IReadOnlyList<int> Unlocatable(ValidatedNetwork network, TraceResult found)
    {
        Web web = new(network.Snapshot);
        return [.. found.Elements.Select(e => e.Element).Where(e => e >= 0).Distinct().Where(e => web.PlacesOf(network.Topology.Elements[e].GlobalId).Count == 0)];
    }

    /// <summary>The associations by the features they join.</summary>
    private sealed class Web(UtilitySnapshot snapshot)
    {
        private readonly ILookup<Guid, UtilityAssociation> _up = snapshot.Associations.Values.ToLookup(a => a.ToId);
        private readonly ILookup<Guid, UtilityAssociation> _down = snapshot.Associations.Values.ToLookup(a => a.FromId);

        public UtilitySnapshot Snapshot => snapshot;

        public IEnumerable<UtilityAssociation> Up(Guid id) => _up[id];

        public IEnumerable<UtilityAssociation> Down(Guid id) => _down[id];

        public IEnumerable<UtilityAssociation> Of(Guid id) => _down[id].Concat(_up[id]);

        public bool HasShape(Guid id) => snapshot.Elements.TryGetValue(id, out UtilityElement? e) && e.Count > 0;

        /// <summary>Where a feature is: its own place, or those of what it is in, on or connected to.</summary>
        public List<(double X, double Y, double Z)> PlacesOf(Guid id)
        {
            HashSet<Guid> seen = [id];
            Queue<Guid> next = new([id]);
            List<(double, double, double)> places = [];

            while (next.TryDequeue(out Guid one))
            {
                if (snapshot.Elements.TryGetValue(one, out UtilityElement? e) && Middle(e) is { } place)
                {
                    places.Add(place);
                    continue;
                }

                foreach (Guid beyond in Up(one).Select(a => a.FromId).Concat(Down(one).Where(a => a.Kind is not (AssociationKind.Containment or AssociationKind.Attachment)).Select(a => a.ToId)))
                {
                    if (seen.Add(beyond))
                    {
                        next.Enqueue(beyond);
                    }
                }
            }

            return places;
        }
    }

    /// <summary>One place for a feature: a point's own, halfway along a line, the middle of an area's box.</summary>
    private static (double X, double Y, double Z)? Middle(UtilityElement e)
    {
        double[] c = e.Coordinates;

        if (e.Count == 0)
        {
            return null;
        }

        if (e.Count == 1)
        {
            return (c[0], c[1], c[2]);
        }

        if (e.Count > 3 && c[0] == c[^3] && c[1] == c[^2] && e.Box() is { } box)
        {
            return ((box.XMin + box.XMax) / 2, (box.YMin + box.YMax) / 2, c[2]);
        }

        return UtilityNetworks.Part(e, 0, 0.5) is { } half && half.Coordinates is var to ? (to.X(to.Count - 1), to.Y(to.Count - 1), to.HasZ ? to.Z(to.Count - 1) : 0) : (c[0], c[1], c[2]);
    }

    // ------------------------------------------------------------------------------------------------ exports

    private static async Task<JsonObject> ExportAsync(Call call)
    {
        await RequireEditorAsync(call).ConfigureAwait(false);
        string domain = await call.NeededAsync("domainNetworkName").ConfigureAwait(false);
        string tierName = await call.NeededAsync("tierName").ConfigureAwait(false);
        string name = await call.NeededAsync("subnetworkName").ConfigureAwait(false);
        bool acknowledged = await call.YesAsync("exportAcknowledgement").ConfigureAwait(false);
        NetworkTier tier = call.Definition.Tier(domain, tierName) ?? throw new ExtensionCallException(400, Failed, $"The network has no tier '{tierName}' in '{domain}'.");

        if (acknowledged && !call.Network.IsDefault)
        {
            throw new ExtensionCallException(400, Failed, "An export is acknowledged in the default version. Send no gdbVersion, or exportAcknowledgement false.");
        }

        ValidatedNetwork validated = await call.Networks.EnabledAsync(call.Network, call.Cancellation).ConfigureAwait(false);
        await RequireNowAsync(call, validated).ConfigureAwait(false);
        IReadOnlyList<SubnetworkRow> rows = await call.Networks.SubnetworksAsync(call.Network, call.Cancellation).ConfigureAwait(false);
        SubnetworkRow[] mine = [.. rows.Where(r => r.Subnetwork == name && ReferenceEquals(call.Definition.Tier(r.DomainNetwork, r.Tier), tier))];

        if (mine.Length == 0)
        {
            throw new ExtensionCallException(404, Failed, $"The tier '{tier.Name}' has no subnetwork '{name}'.");
        }

        bool gone = mine.All(r => r.IsDeleted);
        int state = mine.Max(r => r.IsDirty);

        // Taking note of a subnetwork that is not up to date would take note of what it is no longer.
        if (acknowledged && state != 0)
        {
            throw new ExtensionCallException(409, Failed, $"'{name}' is {(state == 2 ? "invalid" : "dirty")}. Update it, then export it with its acknowledgement.");
        }

        JsonObject answer = Done(call.Now);
        answer["subnetworkHasBeenDeleted"] = gone;
        answer["url"] = string.Empty;

        if (!gone)
        {
            TraceConfiguration how = UtilityNetworks.TraceOf(call.Network, tier, name, await call.JsonAsync("traceConfiguration").ConfigureAwait(false));
            TraceResult found = UtilityTracer.Run(validated.Topology, new TraceRequest
            {
                Type = TraceType.Subnetwork, Configuration = how, Controllers = UtilityNetworks.Controllers(call.Network, rows),
                Dirty = how.ValidateConsistency ? await DirtyAsync(call, validated).ConfigureAwait(false) : new HashSet<Guid>(),
            });

            if (found.Inconsistent.Count > 0)
            {
                throw new ExtensionCallException(409, Failed, $"The subnetwork has {found.Inconsistent.Count} features that are edited or in error. Validate the network first.");
            }

            IReadOnlyList<ResultType> results = await call.JsonAsync("resultTypes").ConfigureAwait(false) is { } sent
                ? ResultsOf(sent) : [new ResultType("connectivity") { Described = true }];
            int outSr = await OutSrAsync(call).ConfigureAwait(false) ?? call.Srid;
            Teller tell = new(call, validated, found, how, outSr);
            JsonObject file = new()
            {
                ["subnetworkName"] = name, ["status"] = state switch { 0 => "clean", 1 => "dirty", _ => "invalid" }, ["isDeleted"] = false,
                ["moment"] = validated.BuiltAt.ToUnixTimeMilliseconds(), ["versionName"] = BranchVersioning.Bound(call.Context)?.QualifiedName ?? BranchVersioning.DefaultName,
                ["exportTime"] = call.Now.UtcDateTime.ToString("yyyy-MM-ddTHH:mm:ss.fffZ", CultureInfo.InvariantCulture),
                ["lastUpdateSubnetwork"] = mine.Max(r => r.Updated)?.ToUnixTimeMilliseconds(),
                ["lastAckExportSubnetwork"] = (acknowledged ? call.Now : mine.Max(r => r.Acknowledged))?.ToUnixTimeMilliseconds(), ["acknowledged"] = acknowledged,
                ["controllers"] = new JsonArray([.. mine.Where(r => !r.IsDeleted && validated.Topology.IndexOf.ContainsKey(r.FeatureId))
                    .Select(r => (JsonNode)tell.Controller(validated.Topology.IndexOf[r.FeatureId], r.Terminal))]),
            };

            foreach ((string part, JsonNode? value) in await tell.AnswerAsync([.. results.Where(r => r.Type != "controllers")], synthesize: false).ConfigureAwait(false))
            {
                if (part != "elements" || results.Any(r => r.Type == "elements"))
                {
                    file[part] = value?.DeepClone();
                }
            }

            file["sourceMapping"] = tell.SourceMapping();
            file["resultTypes"] = new JsonArray([.. results.Select(r => (JsonNode)r.Echo())]);
            file["spatialReference"] = Reference(outSr);
            answer["url"] = Keep(call, file) + "?f=json";
        }

        if (acknowledged)
        {
            await call.Networks.AcknowledgeAsync(call.Network, mine, call.Cancellation).ConfigureAwait(false);
        }

        await AuditAsync(call, "exportSubnetwork", new { name, acknowledged }).ConfigureAwait(false);
        return answer;
    }

    // ------------------------------------------------------------------------------------------------ results in words

    /// <summary>Says what a trace found in each form it was asked for in.</summary>
    private sealed class Teller(Call call, ValidatedNetwork validated, TraceResult found, TraceConfiguration asked, int outSr)
    {
        private readonly UtilityTopology _net = validated.Topology;
        private Dictionary<int, IReadOnlyDictionary<string, FieldDescription>>? _fields;

        public TraceResult Result => found;

        private NetworkSource SourceOf(int element) => _net.Sources[element];

        private string NameOf(int sourceId) => sourceId switch
        {
            UtilityDefinition.AssociationSource => $"{call.Definition.Name}_Associations",
            UtilityDefinition.SystemJunctionSource => $"{call.Definition.Name}_SystemJunctions",
            _ => call.Network.Layer(call.Definition.Source(sourceId)?.LayerId)?.Definition.Name ?? $"Source {sourceId}",
        };

        public JsonObject SourceMapping()
        {
            JsonObject said = new()
            {
                ["1"] = NameOf(UtilityDefinition.AssociationSource), ["2"] = NameOf(UtilityDefinition.SystemJunctionSource),
            };

            foreach (NetworkSource source in call.Definition.Sources)
            {
                said[source.SourceId.ToString(CultureInfo.InvariantCulture)] = NameOf(source.SourceId);
            }

            return said;
        }

        public JsonObject Element(int element, int terminal = 0)
        {
            UtilityElement e = _net.Elements[element];
            JsonObject said = new() { ["networkSourceId"] = e.SourceId, ["globalId"] = GlobalIds.Braced(e.GlobalId), ["objectId"] = e.ObjectId };

            if (terminal > 0)
            {
                said["terminalId"] = terminal;
            }

            said["assetGroupCode"] = e.Group;
            said["assetTypeCode"] = e.Type;
            return said;
        }

        public JsonObject Controller(int element, int terminal)
        {
            JsonObject said = Element(element, terminal);
            Describe(said, element, terminal);
            return said;
        }

        private void Describe(JsonObject said, int element, int terminal)
        {
            UtilityElement e = _net.Elements[element];
            AssetGroup? group = SourceOf(element).Groups.FirstOrDefault(g => g.Code == e.Group);
            said["networkSourceName"] = NameOf(e.SourceId);
            said["assetGroupName"] = group?.Name ?? string.Empty;
            said["assetTypeName"] = group?.Types.FirstOrDefault(t => t.Code == e.Type)?.Name ?? string.Empty;

            if (terminal > 0)
            {
                said["terminalName"] = TerminalName(element, terminal);
            }
        }

        private string TerminalName(int element, int terminal) => element < 0 ? string.Empty
            : _net.TerminalsOf(element).Terminals.FirstOrDefault(t => t.Id == terminal)?.Name ?? string.Empty;

        private string? FlowOf(int arc) => found.Flow.GetValueOrDefault(arc) switch
        {
            1 => "withDigitized", 2 => "againstDigitized", 3 => "indeterminate", _ => null,
        };

        public async Task<JsonObject> AnswerAsync(IReadOnlyList<ResultType> results, bool synthesize)
        {
            JsonObject answer = [];

            foreach (ResultType result in results)
            {
                foreach (string name in result.Attributes.Where(a => call.Definition.Attribute(a) is null))
                {
                    throw new ExtensionCallException(400, Failed, $"The network has no attribute '{name}'.");
                }

                switch (result.Type)
                {
                    case "elements":
                        answer["elements"] = new JsonArray([.. found.Elements.Where(e => e.Element >= 0).Select(e =>
                        {
                            JsonObject said = Element(e.Element, e.Arc >= 0 ? 0 : e.Terminal);
                            Along(said, e, result.Flow);
                            return (JsonNode)said;
                        })]);
                        break;
                    case "aggregatedGeometry":
                        answer["aggregatedGeometry"] = await TogetherAsync(synthesize).ConfigureAwait(false);
                        break;
                    case "features":
                        answer["featureElements"] = await FeaturesAsync(result).ConfigureAwait(false);
                        break;
                    case "connectivity":
                        answer["connectivity"] = await ConnectivityAsync(result).ConfigureAwait(false);
                        break;
                    case "associations":
                        answer["associations"] = Associations(result);
                        break;
                    case "paths":
                        answer["paths"] = new JsonArray([.. found.Paths.Select((p, i) => (JsonNode)PathOf(p, i, result))]);
                        break;
                    default:
                        answer["controllers"] = new JsonArray([.. found.Controllers.Where(c => _net.IndexOf.ContainsKey(c.GlobalId))
                            .Select(c => (JsonNode)Controller(_net.IndexOf[c.GlobalId], c.Terminal))]);
                        break;
                }
            }

            answer.TryAdd("elements", new JsonArray());
            return answer;
        }

        private void Along(JsonObject said, TracedElement e, bool flow)
        {
            if (e.Arc < 0)
            {
                return;
            }

            said["positionFrom"] = e.From;
            said["positionTo"] = e.To;

            if (flow && _net.Kind(e.Arc) == ArcKind.Edge && FlowOf(e.Arc) is { } way)
            {
                said["flowDirection"] = way;
            }
        }

        private JsonObject PathOf(TracePath path, int index, ResultType result) => new()
        {
            ["pathId"] = index + 1, ["startIndex"] = path.Start, ["stopIndex"] = path.Stop, ["cost"] = path.Cost, ["hops"] = path.Arcs.Count,
            ["elements"] = new JsonArray([.. Way(path).Select(s =>
            {
                JsonObject said = Element(s.Element, s.Arc >= 0 ? 0 : s.Terminal);
                Along(said, s, flow: false);

                if (result.Described)
                {
                    Describe(said, s.Element, s.Arc >= 0 ? 0 : s.Terminal);
                }

                return (JsonNode)said;
            })]),
        };

        /// <summary>A path's nodes and lines, in the order they are met.</summary>
        private IEnumerable<TracedElement> Way(TracePath path)
        {
            for (int i = 0; i < path.Nodes.Count; i++)
            {
                if (_net.NodeElement(path.Nodes[i]) is >= 0 and int at)
                {
                    yield return new TracedElement(at, _net.NodeTerminal(path.Nodes[i]), 0, 0, path.Nodes[i], -1);
                }

                if (i < path.Arcs.Count && _net.Kind(path.Arcs[i]) == ArcKind.Edge)
                {
                    (double from, double to) = _net.Part(path.Arcs[i]);
                    yield return new TracedElement(_net.ArcElement(path.Arcs[i]), 0, from, to, -1, path.Arcs[i]);
                }
            }
        }

        // -------------------------------------------------------------------------------------------- shapes

        private Geometry? ShapeOf(TracedElement e) => e.Element < 0 || (e.Arc >= 0 && _net.Kind(e.Arc) != ArcKind.Edge) ? null
            : e.Arc >= 0 ? UtilityNetworks.Part(_net.Elements[e.Element], e.From, e.To) : WholeOf(e.Element);

        private Geometry? WholeOf(int element)
        {
            UtilityElement e = _net.Elements[element];
            double[] c = e.Coordinates;

            if (e.Count == 0)
            {
                return null;
            }

            if (e.Count == 1)
            {
                return Point.Create(c[0], c[1], c[2] == 0 ? null : c[2], null);
            }

            XySequence line = XySequence.Wrap([.. Enumerable.Range(0, e.Count).SelectMany(i => new[] { c[i * 3], c[(i * 3) + 1] })],
                Enumerable.Range(0, e.Count).Any(i => c[(i * 3) + 2] != 0) ? [.. Enumerable.Range(0, e.Count).Select(i => c[(i * 3) + 2])] : null, null);
            return SourceOf(element).Usage is NetworkUsage.StructureBoundary || IsArea(element) ? new Polygon(new LinearRing(line)) : new LineString(line);
        }

        private bool IsArea(int element) => call.Network.Layer(SourceOf(element).LayerId)?.GeometryType is GeometryKind.Polygon or GeometryKind.MultiPolygon;

        private async Task<Geometry?[]> PlaceAsync(IReadOnlyList<Geometry?> shapes)
        {
            Geometry[] there = [.. shapes.OfType<Geometry>()];

            if (outSr == call.Srid || there.Length == 0)
            {
                return [.. shapes];
            }

            Queue<Geometry> projected = new((await call.Context.RequestServices.GetRequiredService<IProjector>()
                .ProjectAsync(there, call.Srid, outSr, call.Cancellation).ConfigureAwait(false)).Projected);
            return [.. shapes.Select(s => s is null ? null : projected.Dequeue())];
        }

        private async Task<JsonObject> TogetherAsync(bool synthesize)
        {
            HashSet<int> seen = [];
            List<Geometry?> shapes = [.. found.Elements.Where(e => e.Arc >= 0 || (e.Element >= 0 && seen.Add(e.Element))).Select(ShapeOf)];

            if (synthesize)
            {
                Web web = new(validated.Snapshot);
                HashSet<Guid> traced = [.. found.Elements.Where(e => e.Element >= 0).Select(e => _net.Elements[e.Element].GlobalId)];
                shapes.AddRange(validated.Snapshot.Associations.Values.Where(a => traced.Contains(a.FromId) && traced.Contains(a.ToId)).Select(a => Between(web, a)));
            }

            Geometry?[] placed = await PlaceAsync(shapes).ConfigureAwait(false);
            JsonArray points = [], paths = [], rings = [];

            foreach (Geometry? shape in placed)
            {
                switch (shape)
                {
                    case Point p:
                        points.Add((JsonNode)(p.Z is { } z ? new JsonArray(p.X, p.Y, z) : new JsonArray(p.X, p.Y, 0)));
                        break;
                    case LineString l:
                        paths.Add((JsonNode)Shapes.Line(l.Coordinates, always: true));
                        break;
                    case Polygon a:
                        rings.Add((JsonNode)Shapes.Line(a.Shell.Coordinates, always: true));
                        break;
                    default:
                        break;
                }
            }

            JsonObject Part(string name, JsonArray of) => new() { ["hasZ"] = true, [name] = of, ["spatialReference"] = Reference(outSr) };

            return new JsonObject { ["point"] = Part("points", points), ["line"] = Part("paths", paths), ["polygon"] = Part("rings", rings) };
        }

        // -------------------------------------------------------------------------------------------- features

        private async Task<IReadOnlyDictionary<string, FieldDescription>> FieldsAsync(int sourceId)
        {
            _fields ??= [];

            if (!_fields.TryGetValue(sourceId, out IReadOnlyDictionary<string, FieldDescription>? known))
            {
                known = call.Network.Layer(call.Definition.Source(sourceId)?.LayerId) is { } layer
                    ? (await call.Context.RequestServices.GetRequiredService<ServiceContexts>().GetAsync(layer, call.Cancellation).ConfigureAwait(false)).Item2.Fields
                        .ToDictionary(f => f.Name, StringComparer.OrdinalIgnoreCase)
                    : new Dictionary<string, FieldDescription>();
                _fields[sourceId] = known;
            }

            return known;
        }

        private static string? Say(FieldDomain? domain, object? value) => value is null || domain is not { Kind: DomainKind.CodedValue } ? null
            : domain.Codes.FirstOrDefault(c => c.Code.IsNumber
                ? UtilityNetworks.Number(value) is { } n && (double)c.Code.Number!.Value == n
                : c.Code.Text == value.ToString())?.Name;

        private async Task<JsonArray> FeaturesAsync(ResultType result)
        {
            // An association is an element of this form, and not of the form 'elements'.
            List<TracedElement> all = [.. found.Elements.Where(e => e.Element >= 0)];
            int[] joined = [.. found.Arcs.Where(a => _net.Kind(a) == ArcKind.Association)];
            Geometry?[] shapes = result.Geometry ? await PlaceAsync([.. all.Select(ShapeOf)]).ConfigureAwait(false) : new Geometry?[all.Count];
            NetworkValue[] attributes = [.. result.Attributes.Select(a => call.Definition.Attribute(a)!)];
            int[] places = [.. attributes.Select(a => call.Definition.Attributes.ToList().IndexOf(a))];
            Dictionary<Guid, List<(string Name, object? Value, string? Said)>> values = await ValuesAsync(result, all).ConfigureAwait(false);
            JsonArray said = [];

            for (int i = 0; i < all.Count; i++)
            {
                TracedElement e = all[i];
                UtilityElement element = _net.Elements[e.Element];
                JsonObject one = Element(e.Element, e.Arc >= 0 ? 0 : e.Terminal);
                Along(one, e, result.Flow);

                if (shapes[i] is { } shape)
                {
                    one["geometry"] = Shapes.Of(shape);
                }

                if (result.Described)
                {
                    Describe(one, e.Element, e.Arc >= 0 ? 0 : e.Terminal);
                }

                if (attributes.Length > 0)
                {
                    IReadOnlyDictionary<string, FieldDescription> fields = await FieldsAsync(element.SourceId).ConfigureAwait(false);
                    JsonArray numbers = [], words = [];

                    for (int a = 0; a < attributes.Length; a++)
                    {
                        double value = attributes[a].Usage switch
                        {
                            NetworkAttributeUsage.TerminalId => e.Arc >= 0 ? 0 : e.Terminal, NetworkAttributeUsage.SourceId => element.SourceId,
                            NetworkAttributeUsage.AssetGroup => element.Group, NetworkAttributeUsage.AssetType => element.Type,
                            NetworkAttributeUsage.PositionFrom => e.Arc >= 0 ? e.From : double.NaN, NetworkAttributeUsage.PositionTo => e.Arc >= 0 ? e.To : double.NaN,
                            NetworkAttributeUsage.ShapeLength => e.Arc >= 0 ? element.Length : double.NaN,
                            _ => element.Values.Length > places[a] ? element.Values[places[a]] : double.NaN,
                        };

                        if (double.IsNaN(value))
                        {
                            continue;
                        }

                        numbers.Add((JsonNode)new JsonObject { [attributes[a].Name] = Number(value) });

                        if (result.Described && attributes[a].Fields.FirstOrDefault(f => f.SourceId == element.SourceId) is { } from
                            && fields.TryGetValue(from.Field, out FieldDescription field) && Say(field.Domain, value) is { } word)
                        {
                            words.Add((JsonNode)new JsonObject { [attributes[a].Name] = word });
                        }
                    }

                    if (numbers.Count > 0)
                    {
                        one["networkAttributeValues"] = numbers;
                        one["networkAttributeDescriptions"] = words;
                    }
                }

                if (values.TryGetValue(element.GlobalId, out List<(string Name, object? Value, string? Said)>? kept))
                {
                    one["fieldValues"] = new JsonArray([.. kept.Select(v =>
                    {
                        JsonObject f = new() { ["fieldName"] = v.Name, ["value"] = JsonSerializer.SerializeToNode(FeatureServerQueryWriter.AttributeValue(v.Value)) };

                        if (result.Described && v.Said is not null)
                        {
                            f["description"] = v.Said;
                        }

                        return (JsonNode)f;
                    })]);
                }

                if (result.Propagated && found.Propagated.Count > 0)
                {
                    one["propagatedValues"] = new JsonArray([.. found.Propagated.Select((p, at) =>
                            (asked.Propagators[at], Has: e.Arc >= 0 ? p.Arcs.TryGetValue(e.Arc, out double v) : p.Nodes.TryGetValue(e.Node, out v), v))
                        .Where(p => p.Has).Select(p => (JsonNode)new JsonObject { ["attributeName"] = p.Item1.Field ?? p.Item1.Attribute, ["propagatedValue"] = Number(p.v) })]);
                }

                said.Add((JsonNode)one);
            }

            foreach (int arc in joined)
            {
                JsonObject one = new()
                {
                    ["networkSourceId"] = UtilityDefinition.AssociationSource, ["globalId"] = GlobalIds.Braced(_net.AssociationOf(arc)), ["objectId"] = RowOf(arc),
                    ["assetGroupCode"] = 0, ["assetTypeCode"] = 0, ["positionFrom"] = 0, ["positionTo"] = 1,
                };

                if (result.Described)
                {
                    one["networkSourceName"] = NameOf(UtilityDefinition.AssociationSource);
                    one["assetGroupName"] = string.Empty;
                    one["assetTypeName"] = string.Empty;
                }

                said.Add((JsonNode)one);
            }

            return said;
        }

        private long RowOf(int arc) => validated.Snapshot.Associations.TryGetValue(_net.AssociationOf(arc), out UtilityAssociation a) ? a.ObjectId : 0;

        private static JsonValue Number(double value) => value == Math.Floor(value) && Math.Abs(value) < 1e15 ? JsonValue.Create((long)value) : JsonValue.Create(value);

        private async Task<Dictionary<Guid, List<(string, object?, string?)>>> ValuesAsync(ResultType result, List<TracedElement> all)
        {
            Dictionary<Guid, List<(string, object?, string?)>> values = [];

            foreach (IGrouping<int, (int Source, string Field)> source in result.Fields.GroupBy(f => f.Source))
            {
                if (call.Network.Layer(call.Definition.Source(source.Key)?.LayerId) is not { } layer)
                {
                    throw new ExtensionCallException(400, Failed, $"'resultTypeFields' names network source {source.Key}, which the network does not have.");
                }

                IReadOnlyDictionary<string, FieldDescription> known = await FieldsAsync(source.Key).ConfigureAwait(false);

                if (source.FirstOrDefault(f => !known.ContainsKey(f.Field)) is { Field: not null } odd)
                {
                    throw new ExtensionCallException(400, Failed, $"'{NameOf(source.Key)}' has no field '{odd.Field}'.");
                }

                long[] ids = [.. all.Select(e => _net.Elements[e.Element]).Where(e => e.SourceId == source.Key).Select(e => e.ObjectId).Distinct()];

                await foreach (UtilityNetworks.Row row in call.Networks.RowsAsync(layer, source.Select(f => f.Field), call.Cancellation, ids, shapes: false).ConfigureAwait(false))
                {
                    if (row.GlobalId is { } id)
                    {
                        values[id] = [.. source.Select(f => (f.Field, row[f.Field], Say(known[f.Field].Domain, row[f.Field])))];
                    }
                }
            }

            return values;
        }

        // -------------------------------------------------------------------------------------------- what joins what

        private async Task<JsonArray> ConnectivityAsync(ResultType result)
        {
            int[] arcs = [.. found.Arcs];
            Geometry?[] lines = new Geometry?[arcs.Length];
            Dictionary<int, Geometry?> places = [];

            if (result.Geometry)
            {
                lines = await PlaceAsync([.. arcs.Select(a => _net.Kind(a) == ArcKind.Edge && _net.Part(a) is var p ? UtilityNetworks.Part(_net.Elements[_net.ArcElement(a)], p.From, p.To) : (Geometry?)null)])
                    .ConfigureAwait(false);
                int[] nodes = [.. arcs.SelectMany(a => new[] { _net.From(a), _net.To(a) }).Distinct()];
                Geometry?[] at = await PlaceAsync([.. nodes.Select(n => _net.NodePlace(n) is { } p ? Point.Create(p.X, p.Y, p.Z == 0 ? null : p.Z, null) : (Geometry?)null)]).ConfigureAwait(false);
                places = nodes.Zip(at).ToDictionary(p => p.First, p => p.Second);
            }

            JsonArray said = [];

            for (int i = 0; i < arcs.Length; i++)
            {
                int arc = arcs[i], via = _net.ArcElement(arc);
                bool joined = _net.Kind(arc) == ArcKind.Association;
                (double from, double to) = joined ? (0, 1) : _net.Part(arc);
                JsonObject one = new()
                {
                    ["viaNetworkSourceId"] = joined ? UtilityDefinition.AssociationSource : _net.Elements[via].SourceId,
                    ["viaGlobalId"] = GlobalIds.Braced(joined ? _net.AssociationOf(arc) : _net.Elements[via].GlobalId),
                    ["viaObjectId"] = joined ? RowOf(arc) : _net.Elements[via].ObjectId, ["viaPositionFrom"] = from, ["viaPositionTo"] = to,
                };

                if (result.Geometry)
                {
                    one["viaGeometry"] = lines[i] is { } line ? Shapes.Of(line) : new JsonObject();
                }

                if (result.Flow && FlowOf(arc) is { } way)
                {
                    one["flowDirection"] = way;
                }

                End(one, "from", _net.From(arc), result, places);
                End(one, "to", _net.To(arc), result, places);

                if (result.Described)
                {
                    one["viaNetworkSourceName"] = NameOf(one["viaNetworkSourceId"]!.GetValue<int>());

                    foreach ((string which, int node) in ((string, int)[])[("from", _net.From(arc)), ("to", _net.To(arc))])
                    {
                        one[which + "NetworkSourceName"] = NameOf(SourceIdOf(node));
                        one[which + "TerminalName"] = TerminalName(_net.NodeElement(node), _net.NodeTerminal(node));
                    }
                }

                said.Add((JsonNode)one);
            }

            return said;
        }

        private int SourceIdOf(int node) => _net.NodeElement(node) is >= 0 and int e ? _net.Elements[e].SourceId : UtilityDefinition.SystemJunctionSource;

        /// <summary>An end of an arc. Where only lines meet there is no feature: an id of its own, the same at each question, says which place it is.</summary>
        private void End(JsonObject said, string which, int node, ResultType result, Dictionary<int, Geometry?> places)
        {
            int element = _net.NodeElement(node);
            said[which + "NetworkSourceId"] = SourceIdOf(node);
            said[which + "GlobalId"] = GlobalIds.Braced(element >= 0 ? _net.Elements[element].GlobalId : new Guid(node + 1, 0, 0, [0, 0, 0, 0, 0, 0, 0, 0]));
            said[which + "ObjectId"] = element >= 0 ? _net.Elements[element].ObjectId : node + 1;
            said[which + "TerminalId"] = Math.Max(1, _net.NodeTerminal(node));

            if (result.Geometry)
            {
                said[which + "Geometry"] = places.GetValueOrDefault(node) is { } place ? Shapes.Of(place) : new JsonObject();
            }
        }

        private JsonArray Associations(ResultType result)
        {
            Dictionary<Guid, int> terminals = [];

            foreach (TracedElement e in found.Elements.Where(e => e.Element >= 0 && e.Arc < 0))
            {
                terminals.TryAdd(_net.Elements[e.Element].GlobalId, Math.Max(1, e.Terminal));
            }

            // The connections are in the form 'connectivity'; this one says what is in and on what.
            return new JsonArray([.. validated.Snapshot.Associations.Values
                .Where(a => a.Kind is AssociationKind.Containment or AssociationKind.Attachment && terminals.ContainsKey(a.FromId) && terminals.ContainsKey(a.ToId))
                .Select(a =>
                {
                    JsonObject one = new()
                    {
                        ["associationType"] = Kind(a.Kind), ["fromNetworkSourceId"] = a.FromSource, ["fromGlobalId"] = GlobalIds.Braced(a.FromId),
                        ["fromTerminalId"] = terminals[a.FromId], ["toNetworkSourceId"] = a.ToSource, ["toGlobalId"] = GlobalIds.Braced(a.ToId), ["toTerminalId"] = terminals[a.ToId],
                    };

                    if (result.Described)
                    {
                        one["fromNetworkSourceName"] = NameOf(a.FromSource);
                        one["fromTerminalName"] = TerminalName(_net.IndexOf.GetValueOrDefault(a.FromId, -1), terminals[a.FromId]);
                        one["toNetworkSourceName"] = NameOf(a.ToSource);
                        one["toTerminalName"] = TerminalName(_net.IndexOf.GetValueOrDefault(a.ToId, -1), terminals[a.ToId]);
                    }

                    return (JsonNode)one;
                })]);
        }
    }

    /// <summary>Shapes as ArcGIS's JSON has them, without the spatial reference a result says once.</summary>
    private static class Shapes
    {
        public static JsonArray Line(XySequence s, bool always)
        {
            JsonArray all = [];

            for (int i = 0; i < s.Count; i++)
            {
                all.Add((JsonNode)(s.HasZ ? new JsonArray(s.X(i), s.Y(i), s.Z(i)) : always ? new JsonArray(s.X(i), s.Y(i), 0) : new JsonArray(s.X(i), s.Y(i))));
            }

            return all;
        }

        public static JsonObject Of(Geometry shape)
        {
            switch (shape)
            {
                case Point p:
                    return p.Z is { } z ? new JsonObject { ["x"] = p.X, ["y"] = p.Y, ["z"] = z } : new JsonObject { ["x"] = p.X, ["y"] = p.Y };
                case LineString l:
                    return Many("paths", l.Coordinates);
                case Polygon a:
                    return Many("rings", a.Shell.Coordinates);
                default:
                    return [];
            }
        }

        private static JsonObject Many(string name, XySequence s)
        {
            JsonObject said = [];

            if (s.HasZ)
            {
                said["hasZ"] = true;
            }

            said[name] = new JsonArray((JsonNode)Line(s, always: false));
            return said;
        }
    }
}
