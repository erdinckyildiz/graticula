using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Threading;
using System.Threading.Tasks;
using Graticula.Api.ArcGis;
using Graticula.Geometries;
using Graticula.Platform.Identity;
using Graticula.Host.Network;
using Graticula.Network;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;

namespace Graticula.Host.Routing;

/// <summary>
/// <c>/rest/services/Utilities/Routing/NAServer</c> answered by the operator's Valhalla — ADR-323. The same three layers,
/// parameters and answer shapes as ADR-322's NAServer; what differs is said by name: Valhalla's polygons are disks
/// (<c>splitPolygonsAtBreaks=true</c> refused), it has no lines (<c>outputLines</c> refused), and a barrier only blocks.
/// Absent — no route mapped — unless <c>Graticula:Routing:ValhallaUrl</c> is set.
/// </summary>
internal static class RoutingNaServerEndpoints
{
    private const string RouteLayer = NaServerEndpoints.RouteLayer;
    private const string ServiceAreaLayer = NaServerEndpoints.ServiceAreaLayer;
    private const string ClosestFacilityLayer = NaServerEndpoints.ClosestFacilityLayer;

    private static readonly string[] GetOrPost = ["GET", "POST"];

    private static readonly NaAttribute[] Attributes = [NaAttribute.Minutes, NaAttribute.TravelTime, NaAttribute.Kilometers, NaAttribute.Miles];

    /// <summary>Maps the routes when a Valhalla is configured; nothing otherwise.</summary>
    /// <param name="app">The application.</param>
    /// <param name="settings">The settings, or null.</param>
    public static void Map(WebApplication app, RoutingSettings? settings)
    {
        ArgumentNullException.ThrowIfNull(app);

        if (settings is null)
        {
            return;
        }

        string root = RoutingSettings.Path;
        app.MapMethods(root, GetOrPost, ServiceAsync).Governed(SharingGovernedExtensions.ByService);
        app.MapMethods(root + "/{layer}", GetOrPost, LayerAsync).Governed(SharingGovernedExtensions.ByService);
        app.MapMethods(root + "/{layer}/retrieveTravelModes", GetOrPost, TravelModesAsync).Governed(SharingGovernedExtensions.ByService).DisableAntiforgery();
        app.MapMethods(root + "/" + RouteLayer + "/solve", GetOrPost, SolveRouteAsync).Governed(SharingGovernedExtensions.ByService).DisableAntiforgery();
        app.MapMethods(root + "/" + ServiceAreaLayer + "/solveServiceArea", GetOrPost, SolveServiceAreaAsync).Governed(SharingGovernedExtensions.ByService).DisableAntiforgery();
        app.MapMethods(root + "/" + ClosestFacilityLayer + "/solveClosestFacility", GetOrPost, SolveClosestFacilityAsync).Governed(SharingGovernedExtensions.ByService).DisableAntiforgery();
    }

    /// <summary>Whether a caller may use the service, by its configured sharing.</summary>
    /// <param name="settings">The settings.</param>
    /// <param name="current">The caller.</param>
    /// <returns>True when they may.</returns>
    public static bool Allowed(RoutingSettings settings, RequestPrincipal current) =>
        LayerAccess.Evaluate(settings.Sharing, null, current.Principal, current.Authorization).IsAllowed();

    /// <summary>Whether the directory lists it in a folder for a caller.</summary>
    /// <param name="settings">The settings, or null.</param>
    /// <param name="folder">The folder.</param>
    /// <param name="current">The caller.</param>
    /// <returns>True when listed.</returns>
    public static bool DirectoryLists(RoutingSettings? settings, string? folder, RequestPrincipal current) =>
        settings is not null
        && string.Equals(folder, RoutingSettings.Folder, StringComparison.OrdinalIgnoreCase)
        && Allowed(settings, current);

    /// <summary>The portal's three helper entries for it.</summary>
    /// <param name="origin">The server's origin.</param>
    /// <returns>The entries.</returns>
    public static IReadOnlyList<(string Key, object Entry)> PortalEntries(string origin) =>
    [
        ("route", new { url = $"{origin}{RoutingSettings.Path}/{RouteLayer}" }),
        ("closestFacility", new { url = $"{origin}{RoutingSettings.Path}/{ClosestFacilityLayer}" }),
        ("serviceArea", new { url = $"{origin}{RoutingSettings.Path}/{ServiceAreaLayer}" }),
    ];

    // ------------------------------------------------------------------ resources

    private static async Task ServiceAsync(HttpContext context, RoutingSettings settings)
    {
        if (!await MayUseAsync(context, settings).ConfigureAwait(false))
        {
            return;
        }

        JsonObject document = new()
        {
            ["currentVersion"] = FeatureServerMetadataWriter.CurrentVersion,
            ["serviceDescription"] = $"Routing by the operator's Valhalla ({settings.Costing})",
            ["routeLayers"] = new JsonArray(RouteLayer),
            ["serviceAreaLayers"] = new JsonArray(ServiceAreaLayer),
            ["closestFacilityLayers"] = new JsonArray(ClosestFacilityLayer),
        };

        if (RestDirectory.WantsHtml(context.Request.Query["f"], context.Request.Headers.Accept))
        {
            string root = context.Request.Path.Value!.TrimEnd('/');
            await Results.Content(
                RestDirectory.Document(
                    context.Request.Path, "Routing (NAServer)", document,
                    [(RouteLayer, $"{root}/{RouteLayer}"), (ServiceAreaLayer, $"{root}/{ServiceAreaLayer}"), (ClosestFacilityLayer, $"{root}/{ClosestFacilityLayer}")],
                    "Layers"),
                "text/html; charset=utf-8").ExecuteAsync(context).ConfigureAwait(false);
            return;
        }

        await AnalysisEndpoints.WriteAsync(context, document).ConfigureAwait(false);
    }

    private static async Task TravelModesAsync(HttpContext context, string layer, RoutingSettings settings)
    {
        if (!await MayUseAsync(context, settings).ConfigureAwait(false))
        {
            return;
        }

        if (!new[] { RouteLayer, ServiceAreaLayer, ClosestFacilityLayer }.Contains(layer, StringComparer.OrdinalIgnoreCase))
        {
            await AnalysisEndpoints.RefuseAsync(context, 404, $"The routing service has no layer '{layer}'; it has Route, ServiceArea and ClosestFacility.").ConfigureAwait(false);
            return;
        }

        await AnalysisEndpoints.WriteAsync(context, TravelModes.Answer(TravelModes.Of(settings.Costing, true))).ConfigureAwait(false);
    }

    private static async Task LayerAsync(HttpContext context, string layer, RoutingSettings settings)
    {
        if (!await MayUseAsync(context, settings).ConfigureAwait(false))
        {
            return;
        }

        string? kind = new[] { RouteLayer, ServiceAreaLayer, ClosestFacilityLayer }
            .FirstOrDefault(k => string.Equals(k, layer, StringComparison.OrdinalIgnoreCase));

        if (kind is null)
        {
            await AnalysisEndpoints.RefuseAsync(context, 404, $"The routing service has no layer '{layer}'; it has Route, ServiceArea and ClosestFacility.").ConfigureAwait(false);
            return;
        }

        JsonObject document = new()
        {
            ["currentVersion"] = FeatureServerMetadataWriter.CurrentVersion,
            ["layerName"] = kind,
            ["layerType"] = kind switch
            {
                RouteLayer => "esriNAServerRouteLayer",
                ServiceAreaLayer => "esriNAServerServiceAreaLayer",
                _ => "esriNAServerClosestFacilityLayer",
            },
            ["impedance"] = "Minutes",
            ["restrictUTurns"] = "esriNFSBAllowBacktrack",
            ["useHierarchy"] = false,
            ["ignoreInvalidLocations"] = true,
            ["restrictions"] = new JsonArray(),
            ["distanceUnits"] = "esriNAUMeters",
            ["useTimeAttribute"] = true,
            ["accumulateAttributeNames"] = new JsonArray("TravelTime", "Kilometers", "Miles"),
            ["attributeParameterValues"] = new JsonArray(),
            ["outputLineType"] = "esriNAOutputLineTrueShape",
            ["directionsLanguage"] = "en",
            ["directionsSupportedLanguages"] = new JsonArray("en", "tr"),
            ["directionsStyleNames"] = new JsonArray("NA Desktop", "NA Navigation", "NA Campus"),
            ["directionsLengthUnits"] = "esriNAUKilometers",
            ["directionsTimeAttribute"] = "Minutes",
            ["hasZ"] = false,
            ["hasM"] = false,
            ["supportedTravelModes"] = TravelModes.Of(settings.Costing, true),
            ["networkDataset"] = new JsonObject
            {
                ["name"] = $"Valhalla {settings.Costing}",
                ["state"] = "esriNDSBuilt",
                ["networkAttributes"] = new JsonArray([.. Attributes.Select(a => (JsonNode)new JsonObject
                {
                    ["name"] = a.Name,
                    ["dataType"] = "esriNADTDouble",
                    ["units"] = a.Units,
                    ["usageType"] = "esriNAUTCost",
                })]),
            },
        };

        switch (kind)
        {
            case RouteLayer:
                document["findBestSequence"] = false;
                document["useTimeWindows"] = false;
                break;
            case ServiceAreaLayer:
                document["defaultBreaks"] = new JsonArray(5, 10, 15);
                document["travelDirection"] = "esriNATravelDirectionFromFacility";
                document["outputPolygons"] = "esriNAOutputPolygonSimplified";
                document["overlapPolygons"] = true;
                document["splitPolygonsAtBreaks"] = false;
                document["trimOuterPolygon"] = false;
                document["outputLineType"] = "esriNAOutputLineNone";
                break;
            default:
                document["facilityCount"] = 1;
                document["defaultCutoffValue"] = null;
                document["travelDirection"] = "esriNATravelDirectionToFacility";
                break;
        }

        await AnalysisEndpoints.WriteAsync(context, document).ConfigureAwait(false);
    }

    // ------------------------------------------------------------------ route

    private static async Task SolveRouteAsync(
        HttpContext context, RoutingSettings settings, IRouteEngine engine, IProjector projector, CancellationToken cancellation)
    {
        if (await PrepareAsync(context, settings, "route", cancellation).ConfigureAwait(false) is not { } job)
        {
            return;
        }

        NaParameters p = job.Parameters;

        if (NaParameters.TryLocations(p["stops"], "stops", true, out List<InputLocation> stops, out int wkid) is { } bad)
        {
            await Bad(context, bad).ConfigureAwait(false);
            return;
        }

        if (p.Flag("returnDirections", false) is not { } directions || p.Flag("returnRoutes", true) is not { } returnRoutes
            || p.Flag("returnStops", false) is not { } returnStops)
        {
            await Bad(context, "'returnDirections', 'returnRoutes' and 'returnStops' are true or false.").ConfigureAwait(false);
            return;
        }

        if (await PlaceAsync(context, projector, stops, wkid).ConfigureAwait(false) is false
            || await AvoidAsync(context, p, projector, cancellation).ConfigureAwait(false) is not { } avoid)
        {
            return;
        }

        int outSr = p.OutSr() ?? wkid;
        string language = p["directionsLanguage"] ?? "en";
        string lengthUnits = p["directionsLengthUnits"] ?? "esriNAUKilometers";
        List<string> order = [.. stops.Select(s => s.Text("RouteName") ?? string.Empty).Distinct()];
        JsonArray routes = [], directionSets = [];
        List<string> failed = [];
        int routeId = 0;

        foreach (string key in order)
        {
            List<int> members = [.. Enumerable.Range(0, stops.Count).Where(i => (stops[i].Text("RouteName") ?? string.Empty) == key)];

            if (members.All(i => stops[i].Number("Sequence") is not null))
            {
                members = [.. members.OrderBy(i => stops[i].Number("Sequence"))];
            }

            string routeName = key.Length > 0 ? key : $"{StopName(stops, members[0])} - {StopName(stops, members[^1])}";
            EngineRoute? found = members.Count < 2 ? null : await Engine(context, () => engine.RouteAsync(
                [.. members.Select(i => Position(stops[i]))], job.Metric, avoid, language, cancellation)).ConfigureAwait(false);

            if (context.Response.HasStarted)
            {
                return;
            }

            if (found is null)
            {
                failed.Add($"Route '{routeName}' could not be found by the routing engine.");
                continue;
            }

            routeId++;
            JsonObject attributes = new()
            {
                ["ObjectID"] = routeId,
                ["Name"] = routeName,
                ["StopCount"] = members.Count,
            };
            Totals(attributes, found.Meters, found.Minutes);
            JsonObject route = new() { ["attributes"] = attributes };
            JsonObject line = await PathsAsync(context, projector, [found.Shape], outSr, cancellation).ConfigureAwait(false);

            if (returnRoutes)
            {
                route["geometry"] = line;
            }

            routes.Add(route);

            if (directions)
            {
                double perUnit = NetworkDirections.Convert(1, lengthUnits) ?? 1;
                JsonArray steps = [];

                foreach (EngineManeuver m in found.Maneuvers)
                {
                    steps.Add(new JsonObject
                    {
                        ["attributes"] = new JsonObject
                        {
                            ["length"] = m.Meters * perUnit,
                            ["time"] = m.Minutes,
                            ["text"] = m.Text,
                            ["maneuverType"] = m.Type,
                        },
                        ["geometry"] = await PathsAsync(context, projector, [m.Shape.Count > 0 ? m.Shape : found.Shape.Take(1).ToList()], outSr, cancellation).ConfigureAwait(false),
                    });
                }

                directionSets.Add(new JsonObject
                {
                    ["routeId"] = routeId,
                    ["routeName"] = routeName,
                    ["summary"] = new JsonObject
                    {
                        ["totalLength"] = found.Meters * perUnit,
                        ["totalTime"] = found.Minutes,
                        ["totalDriveTime"] = found.Minutes,

                        // The Maps SDK reads the envelope's reference when it parses directions (found by its probe).
                        ["envelope"] = Envelope(line, outSr),
                    },
                    ["features"] = steps,
                });
            }
        }

        if (routes.Count == 0)
        {
            await Unsolved(context, failed).ConfigureAwait(false);
            return;
        }

        JsonObject answer = new() { ["messages"] = Messages(failed) };

        answer["routes"] = FeatureSet("esriGeometryPolyline", outSr, routes);

        if (directions)
        {
            answer["directions"] = directionSets;
        }

        if (returnStops)
        {
            answer["stops"] = FeatureSet("esriGeometryPoint", outSr, await PointsAsync(context, projector, stops, outSr, cancellation).ConfigureAwait(false));
        }

        await AnalysisEndpoints.WriteAsync(context, answer).ConfigureAwait(false);
    }

    // ------------------------------------------------------------------ service area

    private static async Task SolveServiceAreaAsync(
        HttpContext context, RoutingSettings settings, IRouteEngine engine, IProjector projector, CancellationToken cancellation)
    {
        if (await PrepareAsync(context, settings, "serviceArea", cancellation).ConfigureAwait(false) is not { } job)
        {
            return;
        }

        NaParameters p = job.Parameters;

        if (p.Flag("splitPolygonsAtBreaks", false) == true)
        {
            await Bad(context, "'splitPolygonsAtBreaks' is not supported here: the routing engine draws each break's polygon from the facility outwards, so they overlap; send false or leave it out (ADR-323 §5.3).").ConfigureAwait(false);
            return;
        }

        if ((p["outputLines"] ?? "esriNAOutputLineNone") != "esriNAOutputLineNone")
        {
            await Bad(context, "'outputLines' is not supported here: the routing engine returns polygons only; send esriNAOutputLineNone.").ConfigureAwait(false);
            return;
        }

        if (NaParameters.TryLocations(p["facilities"], "facilities", true, out List<InputLocation> facilities, out int wkid) is { } bad)
        {
            await Bad(context, bad).ConfigureAwait(false);
            return;
        }

        string travel = p["travelDirection"] ?? "esriNATravelDirectionFromFacility";

        if (travel is not ("esriNATravelDirectionFromFacility" or "esriNATravelDirectionToFacility"))
        {
            await Bad(context, "'travelDirection' is esriNATravelDirectionFromFacility or esriNATravelDirectionToFacility.").ConfigureAwait(false);
            return;
        }

        // ADR-322's reading of breaks, so both NAServers take the same forms: 5,10,15, "5 10 15" and [5, 10, 15] (the ArcGIS API
        // for Python's), up to fifty.
        if (NaServerEndpoints.Breaks(p["defaultBreaks"], "defaultBreaks", [5, 10, 15], out double[] breaks) is { } badBreaks)
        {
            await Bad(context, badBreaks).ConfigureAwait(false);
            return;
        }

        if (await PlaceAsync(context, projector, facilities, wkid).ConfigureAwait(false) is false
            || await AvoidAsync(context, p, projector, cancellation).ConfigureAwait(false) is not { } avoid)
        {
            return;
        }

        int outSr = p.OutSr() ?? wkid;
        bool reverse = travel == "esriNATravelDirectionToFacility";
        JsonArray polygons = [];
        List<string> failed = [];
        int objectId = 0;

        for (int f = 0; f < facilities.Count; f++)
        {
            double[] engineBreaks = [.. breaks.Select(b => job.Impedance.To(b))];
            IReadOnlyList<EngineIsochrone>? areas = await Engine(context, () => engine.IsochronesAsync(
                Position(facilities[f]), engineBreaks, job.Metric, reverse, avoid, cancellation)).ConfigureAwait(false);

            if (context.Response.HasStarted)
            {
                return;
            }

            if (areas is null || areas.Count == 0)
            {
                failed.Add($"Facility {f + 1} could not be placed on the routing engine's network.");
                continue;
            }

            string facilityName = StopName(facilities, f);

            // Largest first, so a client drawing them in order leaves the smaller on top, as ADR-322 answers.
            // A break too short to reach any road comes back with no ring, and is left out rather than drawn as nothing.
            foreach (EngineIsochrone area in areas.Where(a => a.Rings.Any(r => r.Count >= 4)).OrderByDescending(a => a.Break))
            {
                double to = job.Impedance.From(area.Break);
                to = breaks.OrderBy(b => Math.Abs(b - to)).First();
                objectId++;
                List<IReadOnlyList<RoutePosition>> rings = [.. area.Rings.Select(Clockwise)];
                polygons.Add(new JsonObject
                {
                    ["attributes"] = new JsonObject
                    {
                        ["ObjectID"] = objectId,
                        ["FacilityID"] = f + 1,
                        ["Name"] = $"{facilityName} : 0 - {to.ToString(System.Globalization.CultureInfo.InvariantCulture)}",
                        ["FromBreak"] = 0,
                        ["ToBreak"] = to,
                    },
                    ["geometry"] = await RingsAsync(context, projector, rings, outSr, cancellation).ConfigureAwait(false),
                });
            }
        }

        if (polygons.Count == 0)
        {
            await Unsolved(context, failed).ConfigureAwait(false);
            return;
        }

        JsonObject answer = new()
        {
            ["messages"] = Messages(failed),
            ["saPolygons"] = FeatureSet("esriGeometryPolygon", outSr, polygons),
        };

        if (p.Flag("returnFacilities", false) == true)
        {
            answer["facilities"] = FeatureSet("esriGeometryPoint", outSr, await PointsAsync(context, projector, facilities, outSr, cancellation).ConfigureAwait(false));
        }

        await AnalysisEndpoints.WriteAsync(context, answer).ConfigureAwait(false);
    }

    // ------------------------------------------------------------------ closest facility

    private static async Task SolveClosestFacilityAsync(
        HttpContext context, RoutingSettings settings, IRouteEngine engine, IProjector projector, CancellationToken cancellation)
    {
        if (await PrepareAsync(context, settings, "closestFacility", cancellation).ConfigureAwait(false) is not { } job)
        {
            return;
        }

        NaParameters p = job.Parameters;

        string? bad = NaParameters.TryLocations(p["incidents"], "incidents", true, out List<InputLocation> incidents, out int wkid);
        string? badFacilities = NaParameters.TryLocations(p["facilities"], "facilities", true, out List<InputLocation> facilities, out _);

        if ((bad ?? badFacilities) is { } refused)
        {
            await Bad(context, refused).ConfigureAwait(false);
            return;
        }

        double count = p.Number("defaultTargetFacilityCount") ?? 1;
        double? cutoff = p.Number("defaultCutoff");
        string travel = p["travelDirection"] ?? "esriNATravelDirectionToFacility";

        if (double.IsNaN(count) || count < 1 || count > 100 || count != Math.Floor(count)
            || (cutoff is { } c && (double.IsNaN(c) || c <= 0))
            || travel is not ("esriNATravelDirectionFromFacility" or "esriNATravelDirectionToFacility")
            || p.Flag("returnCFRoutes", true) is not { } returnRoutes)
        {
            await Bad(context, "'defaultTargetFacilityCount' is a whole number from 1 to 100, 'defaultCutoff' a positive number, "
                + "'travelDirection' esriNATravelDirectionToFacility or …FromFacility, and 'returnCFRoutes' true or false.").ConfigureAwait(false);
            return;
        }

        if (await PlaceAsync(context, projector, incidents, wkid).ConfigureAwait(false) is false
            || await PlaceAsync(context, projector, facilities, wkid).ConfigureAwait(false) is false
            || await AvoidAsync(context, p, projector, cancellation).ConfigureAwait(false) is not { } avoid)
        {
            return;
        }

        bool toFacility = travel == "esriNATravelDirectionToFacility";
        List<RoutePosition> incidentAt = [.. incidents.Select(Position)], facilityAt = [.. facilities.Select(Position)];
        EngineCost[,]? matrix = await Engine(context, () => toFacility
            ? engine.MatrixAsync(incidentAt, facilityAt, job.Metric, avoid, cancellation)
            : engine.MatrixAsync(facilityAt, incidentAt, job.Metric, avoid, cancellation)).ConfigureAwait(false);

        if (matrix is null)
        {
            return;
        }

        int outSr = p.OutSr() ?? wkid;
        JsonArray routes = [];
        List<string> unreached = [];
        int objectId = 0;
        List<(int Incident, List<(int Facility, EngineCost Cost)> Ranked)> chosen = [];

        for (int i = 0; i < incidents.Count; i++)
        {
            var ranked = Enumerable.Range(0, facilities.Count)
                .Select(f => (Facility: f, Cost: toFacility ? matrix[i, f] : matrix[f, i]))
                .Where(x => x.Cost.Reached)
                .Select(x => (x.Facility, x.Cost, Value: job.Impedance.From(job.Metric == RouteMetric.Minutes ? x.Cost.Minutes : x.Cost.Meters)))
                .Where(x => cutoff is null || x.Value <= cutoff)
                .OrderBy(x => x.Value)
                .Take((int)count)
                .Select(x => (x.Facility, x.Cost))
                .ToList();

            if (ranked.Count == 0)
            {
                unreached.Add($"No facility was found for incident {i + 1}.");
                continue;
            }

            chosen.Add((i, ranked));
        }

        // D-512: the shapes of the pairs kept, one matrix per facility kept — that facility and the incidents that chose
        // it — rather than one /route per pair; a pair the engine drew no shape for is drawn by /route as before.
        Dictionary<(int Incident, int Facility), IReadOnlyList<RoutePosition>> shapes = [];

        if (returnRoutes)
        {
            foreach (IGrouping<int, int> group in chosen
                .SelectMany(c => c.Ranked.Select(r => (c.Incident, r.Facility)))
                .GroupBy(x => x.Facility, x => x.Incident))
            {
                List<int> those = [.. group];
                List<RoutePosition> at = [.. those.Select(i => incidentAt[i])];
                List<RoutePosition> one = [facilityAt[group.Key]];
                EngineCost[,]? drawn = await Engine(context, () => toFacility
                    ? engine.MatrixAsync(at, one, job.Metric, avoid, cancellation, shapes: true)
                    : engine.MatrixAsync(one, at, job.Metric, avoid, cancellation, shapes: true)).ConfigureAwait(false);

                if (drawn is null)
                {
                    return;
                }

                for (int k = 0; k < those.Count; k++)
                {
                    if ((toFacility ? drawn[k, 0] : drawn[0, k]).Shape is { Count: > 1 } shape)
                    {
                        shapes[(those[k], group.Key)] = shape;
                    }
                }
            }
        }

        foreach ((int i, List<(int Facility, EngineCost Cost)> ranked) in chosen)
        {
            for (int rank = 0; rank < ranked.Count; rank++)
            {
                (int f, EngineCost cost) = ranked[rank];
                objectId++;
                string incidentName = StopName(incidents, i), facilityName = StopName(facilities, f);
                JsonObject attributes = new()
                {
                    ["ObjectID"] = objectId,
                    ["FacilityID"] = f + 1,
                    ["FacilityRank"] = rank + 1,
                    ["Name"] = toFacility ? $"{incidentName} - {facilityName}" : $"{facilityName} - {incidentName}",
                    ["IncidentID"] = i + 1,
                };
                Totals(attributes, cost.Meters, cost.Minutes);
                JsonObject route = new() { ["attributes"] = attributes };

                if (returnRoutes)
                {
                    IReadOnlyList<RoutePosition>? line = shapes.GetValueOrDefault((i, f));

                    if (line is null)
                    {
                        RoutePosition[] pair = toFacility ? [incidentAt[i], facilityAt[f]] : [facilityAt[f], incidentAt[i]];
                        EngineRoute? drawn = await Engine(context, () => engine.RouteAsync(pair, job.Metric, avoid, null, cancellation)).ConfigureAwait(false);

                        if (context.Response.HasStarted)
                        {
                            return;
                        }

                        line = drawn?.Shape;
                    }

                    if (line is not null)
                    {
                        route["geometry"] = await PathsAsync(context, projector, [line], outSr, cancellation).ConfigureAwait(false);
                    }
                }

                routes.Add(route);
            }
        }

        if (routes.Count == 0)
        {
            await Unsolved(context, unreached).ConfigureAwait(false);
            return;
        }

        JsonObject answer = new()
        {
            ["messages"] = Messages(unreached),
            ["routes"] = FeatureSet("esriGeometryPolyline", outSr, routes),
        };

        if (p.Flag("returnFacilities", false) == true)
        {
            answer["facilities"] = FeatureSet("esriGeometryPoint", outSr, await PointsAsync(context, projector, facilities, outSr, cancellation).ConfigureAwait(false));
        }

        if (p.Flag("returnIncidents", false) == true)
        {
            answer["incidents"] = FeatureSet("esriGeometryPoint", outSr, await PointsAsync(context, projector, incidents, outSr, cancellation).ConfigureAwait(false));
        }

        await AnalysisEndpoints.WriteAsync(context, answer).ConfigureAwait(false);
    }

    // ------------------------------------------------------------------ helpers

    private sealed record Job(NaParameters Parameters, NaAttribute Impedance, RouteMetric Metric);

    private static async Task<bool> MayUseAsync(HttpContext context, RoutingSettings settings)
    {
        RequestPrincipal current = context.Features.Get<RequestPrincipal>()!;

        if (Allowed(settings, current))
        {
            return true;
        }

        if (TokenRequired.Applies(context))
        {
            await TokenRequired.WriteAsync(context).ConfigureAwait(false);
            return false;
        }

        await AnalysisEndpoints.RefuseAsync(context, 404,
            "No service 'Utilities/Routing/NAServer' is visible to you. It may not exist, or it may not be shared with you — this answer is the same for both.")
            .ConfigureAwait(false);
        return false;
    }

    /// <summary>The parameters read and checked against ADR-322 §5.6's refusals and the impedance; null when refused.</summary>
    private static async Task<Job?> PrepareAsync(HttpContext context, RoutingSettings settings, string operation, CancellationToken cancellation)
    {
        if (!await MayUseAsync(context, settings).ConfigureAwait(false))
        {
            return null;
        }

        NaParameters p = await NaParameters.ReadAsync(context, cancellation).ConfigureAwait(false);
        string? refusal = p.Refusal(operation);
        string? name = p["impedanceAttributeName"];

        if (refusal is null && p["travelMode"] is { Length: > 2 } mode)
        {
            try
            {
                name = (JsonNode.Parse(mode) as JsonObject)?["impedanceAttributeName"]?.GetValue<string>() ?? name;
            }
            catch (Exception e) when (e is JsonException or InvalidOperationException or FormatException)
            {
                refusal = "'travelMode' must be a travel mode object.";
            }
        }

        NaAttribute impedance = NaAttribute.Minutes;

        if (refusal is null && name is not null)
        {
            if (Attributes.FirstOrDefault(a => string.Equals(a.Name, name, StringComparison.OrdinalIgnoreCase)) is { } named)
            {
                impedance = named;
            }
            else
            {
                refusal = $"'impedanceAttributeName' '{name}' is not a cost of this service; it has Minutes, TravelTime, Kilometers and Miles.";
            }
        }

        if (refusal is null && p.OutSr() == -1)
        {
            refusal = "'outSR' must be a spatial reference's code or {\"wkid\": …}.";
        }

        if (refusal is not null)
        {
            await Bad(context, refusal).ConfigureAwait(false);
            return null;
        }

        return new Job(p, impedance, impedance.Cost == NetworkCost.Minutes ? RouteMetric.Minutes : RouteMetric.Meters);
    }

    /// <summary>Asks the engine; an engine that cannot answer is 503 and the default comes back.</summary>
    private static async Task<T?> Engine<T>(HttpContext context, Func<Task<T>> ask)
    {
        try
        {
            return await ask().ConfigureAwait(false);
        }
        catch (RouteEngineUnavailableException e)
        {
            await AnalysisEndpoints.RefuseAsync(context, 503, e.Message).ConfigureAwait(false);
            return default;
        }
    }

    /// <summary>Puts each location's WGS 84 position on it; false when a refusal was written.</summary>
    private static async Task<bool> PlaceAsync(HttpContext context, IProjector projector, List<InputLocation> locations, int wkid)
    {
        List<(double X, double Y)>? moved = await NaParameters.ProjectPointsAsync(
            projector, [.. locations.Select(l => (l.X, l.Y))], wkid, 4326, context.RequestAborted).ConfigureAwait(false);

        if (moved is null || moved.Any(m => double.IsNaN(m.X)))
        {
            await Bad(context, $"The locations could not be brought from {wkid} to longitude and latitude.").ConfigureAwait(false);
            return false;
        }

        for (int i = 0; i < locations.Count; i++)
        {
            locations[i].LonLat = moved[i];
        }

        return true;
    }

    /// <summary>The positions of point barriers that block; null when a refusal was written.</summary>
    private static async Task<List<RoutePosition>?> AvoidAsync(HttpContext context, NaParameters p, IProjector projector, CancellationToken cancellation)
    {
        _ = cancellation;

        if (NaParameters.TryLocations(p["barriers"], "barriers", false, out List<InputLocation> barriers, out int wkid) is { } bad)
        {
            await Bad(context, bad).ConfigureAwait(false);
            return null;
        }

        if (barriers.Any(b => (b.Number("BarrierType") ?? 0) != 0))
        {
            await Bad(context, "'barriers' with BarrierType 2 (an added cost) is not supported here: the routing engine can only avoid a place.").ConfigureAwait(false);
            return null;
        }

        if (!await PlaceAsync(context, projector, barriers, wkid).ConfigureAwait(false))
        {
            return null;
        }

        return [.. barriers.Select(Position)];
    }

    private static RoutePosition Position(InputLocation location) => new(location.LonLat.Lon, location.LonLat.Lat);

    private static string StopName(List<InputLocation> locations, int index) =>
        locations[index].Text("Name") is { Length: > 0 } named ? named : $"Location {index + 1}";

    private static void Totals(JsonObject attributes, double meters, double minutes)
    {
        attributes["Total_Minutes"] = minutes;
        attributes["Total_TravelTime"] = minutes;
        attributes["Total_Kilometers"] = meters / 1000;
        attributes["Total_Miles"] = meters / 1609.344;
    }

    /// <summary>A ring turned clockwise, as Esri JSON wants an outer ring; GeoJSON's outer rings are anticlockwise.</summary>
    private static IReadOnlyList<RoutePosition> Clockwise(IReadOnlyList<RoutePosition> ring)
    {
        double twice = 0;

        for (int i = 0, j = ring.Count - 1; i < ring.Count; j = i++)
        {
            twice += (ring[j].Lon - ring[i].Lon) * (ring[j].Lat + ring[i].Lat);
        }

        return twice > 0 ? ring : [.. ring.Reverse()];
    }

    private static async Task<JsonObject> PathsAsync(
        HttpContext context, IProjector projector, IReadOnlyList<IReadOnlyList<RoutePosition>> lines, int outSr, CancellationToken cancellation)
    {
        _ = context;
        List<List<(double X, double Y)>> moved = await NaParameters.ProjectLinesAsync(
            projector, [.. lines.Select(l => (IReadOnlyList<(double X, double Y)>)[.. l.Select(p => (p.Lon, p.Lat))])], 4326, outSr, cancellation).ConfigureAwait(false)
            ?? [.. lines.Select(l => l.Select(p => (p.Lon, p.Lat)).ToList())];
        return new JsonObject { ["paths"] = Coordinates(moved) };
    }

    private static async Task<JsonObject> RingsAsync(
        HttpContext context, IProjector projector, IReadOnlyList<IReadOnlyList<RoutePosition>> rings, int outSr, CancellationToken cancellation)
    {
        JsonObject paths = await PathsAsync(context, projector, rings, outSr, cancellation).ConfigureAwait(false);
        return new JsonObject { ["rings"] = paths["paths"]!.DeepClone() };
    }

    private static async Task<JsonArray> PointsAsync(
        HttpContext context, IProjector projector, List<InputLocation> locations, int outSr, CancellationToken cancellation)
    {
        _ = cancellation;
        List<(double X, double Y)> moved = await NaParameters.ProjectPointsAsync(
            projector, [.. locations.Select(l => l.LonLat)], 4326, outSr, context.RequestAborted).ConfigureAwait(false)
            ?? [.. locations.Select(l => l.LonLat)];
        JsonArray features = [];

        for (int i = 0; i < locations.Count; i++)
        {
            JsonObject attributes = (JsonObject)locations[i].Attributes.DeepClone();
            attributes["ObjectID"] = i + 1;
            attributes["Name"] = StopName(locations, i);
            features.Add(new JsonObject { ["attributes"] = attributes, ["geometry"] = new JsonObject { ["x"] = moved[i].X, ["y"] = moved[i].Y } });
        }

        return features;
    }

    private static JsonObject? Envelope(JsonObject paths, int wkid)
    {
        double[][] points = [.. (paths["paths"] as JsonArray ?? []).OfType<JsonArray>().SelectMany(l => l.OfType<JsonArray>())
            .Select(p => new[] { p[0]!.GetValue<double>(), p[1]!.GetValue<double>() })];

        return points.Length == 0 ? null : new JsonObject
        {
            ["xmin"] = points.Min(p => p[0]),
            ["ymin"] = points.Min(p => p[1]),
            ["xmax"] = points.Max(p => p[0]),
            ["ymax"] = points.Max(p => p[1]),
            ["spatialReference"] = NaParameters.ReferenceNode(wkid),
        };
    }

    private static JsonArray Coordinates(List<List<(double X, double Y)>> lines) =>
        new([.. lines.Select(l => (JsonNode)new JsonArray([.. l.Select(p => (JsonNode)new JsonArray(p.X, p.Y))]))]);

    private static JsonObject FeatureSet(string geometryType, int wkid, JsonArray features) => new()
    {
        ["geometryType"] = geometryType,
        ["spatialReference"] = NaParameters.ReferenceNode(wkid),
        ["hasZ"] = false,
        ["hasM"] = false,
        ["features"] = features,
    };

    private static JsonArray Messages(IEnumerable<string> warnings) =>
        new([.. warnings.Select(w => (JsonNode)new JsonObject { ["type"] = 50, ["description"] = w })]);

    private static Task Bad(HttpContext context, string message) => AnalysisEndpoints.RefuseAsync(context, 400, message);

    private static Task Unsolved(HttpContext context, IReadOnlyList<string> why) =>
        Results.Json(
            new { error = new { code = 400, message = "Unable to complete operation. No solution found.", details = why } },
            statusCode: StatusCodes.Status400BadRequest).ExecuteAsync(context);
}
