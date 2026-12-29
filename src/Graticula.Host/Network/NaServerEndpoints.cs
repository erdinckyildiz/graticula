using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text.Json.Nodes;
using System.Threading;
using System.Threading.Tasks;
using Graticula.Api.ArcGis;
using Graticula.Geometries;
using Graticula.Network;
using Graticula.Platform.Catalog;
using Graticula.Platform.Identity;
using Graticula.Platform.Postgres;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;

namespace Graticula.Host.Network;

/// <summary>
/// ArcGIS's NAServer over a network service — ADR-322 §5.4: the service, its three layers, and <c>solve</c>,
/// <c>solveServiceArea</c> and <c>solveClosestFacility</c>, answered by our own solver.
/// </summary>
/// <remarks>
/// <para>
/// <b>Who may solve is who may read the item</b>, as for every item (ADR-018); a service that is not there and one not
/// shared with the caller answer alike, and a caller with no token is challenged instead.
/// </para>
/// <para>
/// <b>WGS 84 at the solver, any reference at the door.</b> Locations are projected to 4326 before they are placed, and
/// every geometry of the answer is projected to <c>outSR</c> in one call to the projector.
/// </para>
/// </remarks>
internal static class NaServerEndpoints
{
    /// <summary>The services directory folder network services are listed under.</summary>
    public const string Folder = "Network";

    /// <summary>The route layer's name (INFERRED e).</summary>
    public const string RouteLayer = "Route";

    /// <summary>The service area layer's name.</summary>
    public const string ServiceAreaLayer = "ServiceArea";

    /// <summary>The closest facility layer's name.</summary>
    public const string ClosestFacilityLayer = "ClosestFacility";

    /// <summary>How far a location may be from the network and still be placed on it, metres (INFERRED f).</summary>
    public const double SearchTolerance = 5000;

    private const string Root = "/rest/services/" + Folder + "/{name}/NAServer";

    private static readonly string[] GetOrPost = ["GET", "POST"];

    /// <summary>Maps the routes.</summary>
    public static void Map(WebApplication app)
    {
        ArgumentNullException.ThrowIfNull(app);
        app.MapMethods(Root, GetOrPost, ServiceAsync).Governed(SharingGovernedExtensions.ByService);
        app.MapMethods(Root + "/{layer}", GetOrPost, LayerAsync).Governed(SharingGovernedExtensions.ByService);
        app.MapMethods(Root + "/{layer}/retrieveTravelModes", GetOrPost, TravelModesAsync).Governed(SharingGovernedExtensions.ByService).DisableAntiforgery();
        app.MapMethods(Root + "/" + RouteLayer + "/solve", GetOrPost, SolveRouteAsync).Governed(SharingGovernedExtensions.ByService).DisableAntiforgery();
        app.MapMethods(Root + "/" + ServiceAreaLayer + "/solveServiceArea", GetOrPost, SolveServiceAreaAsync).Governed(SharingGovernedExtensions.ByService).DisableAntiforgery();
        app.MapMethods(Root + "/" + ClosestFacilityLayer + "/solveClosestFacility", GetOrPost, SolveClosestFacilityAsync).Governed(SharingGovernedExtensions.ByService).DisableAntiforgery();
    }

    /// <summary>A layer's address, for the portal's helper services and the content list.</summary>
    public static string Url(string origin, string name, string layer) => $"{origin}/rest/services/{Folder}/{name}/NAServer/{layer}";

    /// <summary>Whether the caller may read a network service's item.</summary>
    public static bool MayRead(NetworkService service, RequestPrincipal current) =>
        LayerAccess.Evaluate(service.Sharing, service.Owner, current.Principal, current.Authorization, service.SharedWith ?? []).IsAllowed();

    // ------------------------------------------------------------------ resources

    private static async Task ServiceAsync(HttpContext context, string name, INetworkServiceStore store, CancellationToken cancellation)
    {
        if (await ReadableAsync(context, name, store, cancellation).ConfigureAwait(false) is not { } service)
        {
            return;
        }

        JsonObject document = new()
        {
            ["currentVersion"] = FeatureServerMetadataWriter.CurrentVersion,
            ["serviceDescription"] = service.Title,
            ["routeLayers"] = new JsonArray(RouteLayer),
            ["serviceAreaLayers"] = new JsonArray(ServiceAreaLayer),
            ["closestFacilityLayers"] = new JsonArray(ClosestFacilityLayer),
        };

        if (RestDirectory.WantsHtml(context.Request.Query["f"], context.Request.Headers.Accept))
        {
            string root = context.Request.Path.Value!.TrimEnd('/');
            await Results.Content(
                RestDirectory.Document(
                    context.Request.Path, $"{service.Title} (NAServer)", document,
                    [(RouteLayer, $"{root}/{RouteLayer}"), (ServiceAreaLayer, $"{root}/{ServiceAreaLayer}"), (ClosestFacilityLayer, $"{root}/{ClosestFacilityLayer}")],
                    "Layers"),
                "text/html; charset=utf-8").ExecuteAsync(context).ConfigureAwait(false);
            return;
        }

        await AnalysisEndpoints.WriteAsync(context, document).ConfigureAwait(false);
    }

    private static async Task TravelModesAsync(
        HttpContext context, string name, string layer, INetworkServiceStore store, CatalogFallback catalog, NetworkGraphs graphs,
        CancellationToken cancellation)
    {
        if (await ResolveAsync(context, name, store, catalog, graphs, cancellation).ConfigureAwait(false) is not { } resolved)
        {
            return;
        }

        if (!new[] { RouteLayer, ServiceAreaLayer, ClosestFacilityLayer }.Contains(layer, StringComparer.OrdinalIgnoreCase))
        {
            await AnalysisEndpoints.RefuseAsync(context, 404,
                $"No layer '{layer}' in this service; its layers are {RouteLayer}, {ServiceAreaLayer} and {ClosestFacilityLayer}.").ConfigureAwait(false);
            return;
        }

        await AnalysisEndpoints.WriteAsync(context, TravelModes.Answer(TravelModes.Of(null, resolved.Built.Network.HasTime))).ConfigureAwait(false);
    }

    private static async Task LayerAsync(
        HttpContext context, string name, string layer, INetworkServiceStore store, CatalogFallback catalog, NetworkGraphs graphs,
        CancellationToken cancellation)
    {
        string? kind = new[] { RouteLayer, ServiceAreaLayer, ClosestFacilityLayer }
            .FirstOrDefault(l => string.Equals(l, layer, StringComparison.OrdinalIgnoreCase));

        if (await ResolveAsync(context, name, store, catalog, graphs, cancellation).ConfigureAwait(false) is not { } resolved)
        {
            return;
        }

        if (kind is null)
        {
            await AnalysisEndpoints.RefuseAsync(context, 404,
                $"No layer '{layer}' in this service; its layers are {RouteLayer}, {ServiceAreaLayer} and {ClosestFacilityLayer}.").ConfigureAwait(false);
            return;
        }

        JsonObject document = LayerDocument(kind, resolved.Service, resolved.Built);

        if (RestDirectory.WantsHtml(context.Request.Query["f"], context.Request.Headers.Accept))
        {
            string root = context.Request.Path.Value!.TrimEnd('/');
            string operation = kind == RouteLayer ? "solve" : kind == ServiceAreaLayer ? "solveServiceArea" : "solveClosestFacility";
            await Results.Content(
                RestDirectory.Document(context.Request.Path, $"{kind} (Network Layer)", document, [(operation, $"{root}/{operation}")], "Supported operations"),
                "text/html; charset=utf-8").ExecuteAsync(context).ConfigureAwait(false);
            return;
        }

        await AnalysisEndpoints.WriteAsync(context, document).ConfigureAwait(false);
    }

    /// <summary>A network layer's resource, as the reference's <i>Network Layer</i> page writes it.</summary>
    internal static JsonObject LayerDocument(string kind, NetworkService service, BuiltNetwork built)
    {
        RoadNetwork network = built.Network;
        IReadOnlyList<NaAttribute> attributes = NaAttribute.Of(network);
        NaAttribute impedance = attributes[0];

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
            ["impedance"] = impedance.Name,
            ["restrictUTurns"] = "esriNFSBAllowBacktrack",
            ["useHierarchy"] = false,
            ["ignoreInvalidLocations"] = true,
            ["restrictions"] = new JsonArray(),
            ["distanceUnits"] = "esriNAUMeters",
            ["useTimeAttribute"] = network.HasTime,
            ["accumulateAttributeNames"] = new JsonArray([.. attributes.Where(a => a != impedance).Select(a => (JsonNode)a.Name)]),
            ["attributeParameterValues"] = new JsonArray(),
            ["outputLineType"] = "esriNAOutputLineTrueShape",
            ["directionsLanguage"] = "en",
            ["directionsSupportedLanguages"] = new JsonArray("en", "tr"),
            ["directionsStyleNames"] = new JsonArray("NA Desktop", "NA Navigation", "NA Campus"),
            ["directionsLengthUnits"] = "esriNAUKilometers",
            ["directionsTimeAttribute"] = network.HasTime ? "Minutes" : string.Empty,
            ["hasZ"] = false,
            ["hasM"] = false,
            ["supportedTravelModes"] = TravelModes.Of(null, network.HasTime),
            ["networkDataset"] = new JsonObject
            {
                ["name"] = service.Name,
                ["buildTime"] = built.DataChangedAt?.ToUnixTimeMilliseconds(),
                ["state"] = "esriNDSBuilt",
                ["networkClassNames"] = new JsonArray("Edges"),
                ["networkAttributes"] = new JsonArray([.. attributes.Select(a => (JsonNode)new JsonObject
                {
                    ["name"] = a.Name,
                    ["dataType"] = "esriNADTDouble",
                    ["units"] = a.Units,
                    ["usageType"] = "esriNAUTCost",
                    ["parameterNames"] = new JsonArray(),
                    ["restrictionUsageParameterName"] = null,
                    ["trafficSupport"] = "esriNATravelTimeTrafficSupportNone",
                })]),
            },
        };

        switch (kind)
        {
            case RouteLayer:
                document["useStartTime"] = false;
                document["startTime"] = null;
                document["useTimeWindows"] = false;
                document["preserveFirstStop"] = true;
                document["preserveLastStop"] = true;
                document["findBestSequence"] = false;
                break;
            case ServiceAreaLayer:
                document["defaultBreaks"] = new JsonArray(5, 10, 15);
                document["travelDirection"] = "esriNATravelDirectionFromFacility";
                document["outputPolygons"] = "esriNAOutputPolygonSimplified";
                document["overlapLines"] = true;
                document["overlapPolygons"] = true;
                document["splitLinesAtBreaks"] = false;
                document["splitPolygonsAtBreaks"] = true;
                document["trimOuterPolygon"] = true;
                document["trimPolygonDistance"] = 100;
                document["trimPolygonDistanceUnits"] = "esriMeters";
                document["mergeSimilarPolygonRanges"] = false;
                document["outputLineType"] = "esriNAOutputLineNone";
                document["excludeSourcesFromPolygons"] = new JsonArray();
                break;
            default:
                document["facilityCount"] = 1;
                document["defaultCutoffValue"] = null;
                document["travelDirection"] = "esriNATravelDirectionToFacility";
                document["timeOfDayUsage"] = "esriNATimeOfDayUseAsStartTime";
                document["returnDirections"] = false;
                break;
        }

        return document;
    }

    // ------------------------------------------------------------------ route

    private static async Task SolveRouteAsync(
        HttpContext context, string name, INetworkServiceStore store, CatalogFallback catalog, NetworkGraphs graphs, IProjector projector,
        CancellationToken cancellation)
    {
        if (await PrepareAsync(context, name, "route", store, catalog, graphs, cancellation).ConfigureAwait(false) is not { } job)
        {
            return;
        }

        (NaParameters p, RoadNetwork network, NaAttribute impedance, IReadOnlyList<NaAttribute> attributes) = job;

        if (NaParameters.TryLocations(p["stops"], "stops", true, out List<InputLocation> stops, out int stopsWkid) is { } badStops)
        {
            await Bad(context, badStops).ConfigureAwait(false);
            return;
        }

        bool? returnDirections = p.Flag("returnDirections", true), returnRoutes = p.Flag("returnRoutes", true);
        bool? returnStops = p.Flag("returnStops", false), returnBarriers = p.Flag("returnBarriers", false);

        if (returnDirections is null || returnRoutes is null || returnStops is null || returnBarriers is null)
        {
            await Bad(context, "returnDirections, returnRoutes, returnStops and returnBarriers are true or false.").ConfigureAwait(false);
            return;
        }

        long? start = null;

        if (p["startTime"] is { } startText)
        {
            if (startText.Equals("now", StringComparison.OrdinalIgnoreCase))
            {
                start = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
            }
            else if (long.TryParse(startText, NumberStyles.Integer, CultureInfo.InvariantCulture, out long ms))
            {
                start = ms;
            }
            else
            {
                await Bad(context, "'startTime' is milliseconds since 1970 or 'now'.").ConfigureAwait(false);
                return;
            }
        }

        if (await LocateAsync(context, p, projector, network, stops, stopsWkid, "stops").ConfigureAwait(false) is not { } outSr
            || await BarriersAsync(context, p, projector, network, impedance, cancellation).ConfigureAwait(false) is not { } barriers)
        {
            return;
        }

        string lines = p["outputLines"] ?? "esriNAOutputLineTrueShape";
        string language = p["directionsLanguage"] ?? "en";
        string lengthUnits = p["directionsLengthUnits"] ?? "esriNAUKilometers";
        NetworkSolver solver = new(network, impedance.Cost, barriers.Located);

        // Routes by RouteName, in the order each first appears; stops in the order sent, or by Sequence when every stop
        // of a route has one.
        List<(string Key, List<int> Stops)> groups = [];

        for (int i = 0; i < stops.Count; i++)
        {
            string key = stops[i].Text("RouteName") ?? string.Empty;
            (string Key, List<int> Stops) group = groups.FirstOrDefault(g => g.Key == key);

            if (group.Stops is null)
            {
                group = (key, []);
                groups.Add(group);
            }

            group.Stops.Add(i);
        }

        Geometries geo = new();
        JsonArray routeFeatures = [], directionSets = [];
        JsonObject[] stopAttributes = new JsonObject[stops.Count];
        List<string> failed = [];
        int routeId = 0;

        for (int i = 0; i < stops.Count; i++)
        {
            stopAttributes[i] = LocationAttributes(stops[i], i, "stops", p);
            stopAttributes[i]["RouteName"] = stops[i].Text("RouteName");
        }

        foreach ((string key, List<int> members) in groups)
        {
            List<int> order = members.All(i => stops[i].Number("Sequence") is not null)
                ? [.. members.OrderBy(i => stops[i].Number("Sequence"))]
                : members;
            List<int> placed = [.. order.Where(i => stops[i].Located is not null)];

            if (placed.Count < 2)
            {
                failed.Add($"Route '{RouteName(key, stops, order)}' has fewer than two stops on the network.");
                continue;
            }

            List<NetworkPath> legs = [];
            bool solved = true;

            for (int k = 0; k + 1 < placed.Count; k++)
            {
                if (solver.Route(stops[placed[k]].Located!.Value, stops[placed[k + 1]].Located!.Value) is { } leg)
                {
                    legs.Add(leg);
                }
                else
                {
                    failed.Add($"No route from {StopName(stops, placed[k])} to {StopName(stops, placed[k + 1])}: they are not connected by streets travelled this way.");
                    solved = false;
                    break;
                }
            }

            if (!solved)
            {
                continue;
            }

            routeId++;
            string routeName = RouteName(key, stops, placed);
            Dictionary<string, double> totals = attributes.ToDictionary(a => a.Name, _ => 0.0);

            for (int k = 0; k < placed.Count; k++)
            {
                JsonObject a = stopAttributes[placed[k]];
                a["Sequence"] = k + 1;

                if (k > 0)
                {
                    foreach (NaAttribute attribute in attributes)
                    {
                        totals[attribute.Name] += Cost(solver, legs[k - 1], attribute, impedance);
                    }
                }

                foreach (NaAttribute attribute in attributes)
                {
                    a[$"Cumul_{attribute.Name}"] = totals[attribute.Name];
                }

                if (start is { } s && network.HasTime)
                {
                    long at = s + (long)Math.Round(totals["Minutes"] * 60_000);
                    a["ArriveTime"] = at;
                    a["DepartTime"] = at;
                }
            }

            JsonObject attributesOut = new()
            {
                ["ObjectID"] = routeId,
                ["Name"] = routeName,
                ["FirstStopOID"] = ObjectId(stops[placed[0]], placed[0], p),
                ["LastStopOID"] = ObjectId(stops[placed[^1]], placed[^1], p),
                ["StopCount"] = placed.Count,
            };

            foreach (NaAttribute attribute in attributes)
            {
                attributesOut[$"Total_{attribute.Name}"] = totals[attribute.Name];
            }

            if (start is { } begin && network.HasTime)
            {
                attributesOut["StartTime"] = begin;
                attributesOut["EndTime"] = begin + (long)Math.Round(totals["Minutes"] * 60_000);
            }

            JsonObject feature = new() { ["attributes"] = attributesOut };

            if (lines != "esriNAOutputLineNone")
            {
                List<(double, double)> shape = lines == "esriNAOutputLineStraight"
                    ? [.. placed.Select(i => (stops[i].Located!.Value.SnapLon, stops[i].Located!.Value.SnapLat))]
                    : Concatenate(network, legs);
                int index = geo.Line(shape);
                geo.Later(moved => feature["geometry"] = Polyline(moved.Lines[index], moved.Precision));
            }

            if (returnRoutes.Value)
            {
                routeFeatures.Add(feature);
            }

            if (returnDirections.Value)
            {
                directionSets.Add(Directions(geo, network, legs, [.. placed.Select(i => StopName(stops, i))], routeId, routeName, language, lengthUnits, start));
            }
        }

        if (routeId == 0)
        {
            await Unsolved(context, failed).ConfigureAwait(false);
            return;
        }

        JsonArray stopFeatures = [];

        if (returnStops.Value)
        {
            for (int i = 0; i < stops.Count; i++)
            {
                stopFeatures.Add(PointFeature(geo, stops[i], stopAttributes[i]));
            }
        }

        JsonArray barrierFeatures = returnBarriers.Value ? barriers.Features(geo) : [];

        if (await geo.ProjectAsync(context, projector, outSr, p, cancellation).ConfigureAwait(false) is false)
        {
            return;
        }

        JsonObject answer = new()
        {
            ["messages"] = Messages(failed),
        };

        if (returnDirections.Value)
        {
            answer["directions"] = directionSets;
        }

        if (returnRoutes.Value)
        {
            answer["routes"] = FeatureSet(outSr, "esriGeometryPolyline", routeFeatures);
        }

        if (returnStops.Value)
        {
            answer["stops"] = FeatureSet(outSr, "esriGeometryPoint", stopFeatures);
        }

        if (returnBarriers.Value)
        {
            answer["barriers"] = FeatureSet(outSr, "esriGeometryPoint", barrierFeatures);
        }

        await AnalysisEndpoints.WriteAsync(context, answer).ConfigureAwait(false);
    }

    // ------------------------------------------------------------------ service area

    private static async Task SolveServiceAreaAsync(
        HttpContext context, string name, INetworkServiceStore store, CatalogFallback catalog, NetworkGraphs graphs, IProjector projector,
        CancellationToken cancellation)
    {
        if (await PrepareAsync(context, name, "serviceArea", store, catalog, graphs, cancellation).ConfigureAwait(false) is not { } job)
        {
            return;
        }

        (NaParameters p, RoadNetwork network, NaAttribute impedance, _) = job;

        if (NaParameters.TryLocations(p["facilities"], "facilities", true, out List<InputLocation> facilities, out int wkid) is { } bad)
        {
            await Bad(context, bad).ConfigureAwait(false);
            return;
        }

        if (Breaks(p["defaultBreaks"], "defaultBreaks", [5, 10, 15], out double[] defaultBreaks) is { } badBreaks)
        {
            await Bad(context, badBreaks).ConfigureAwait(false);
            return;
        }

        string travel = p["travelDirection"] ?? "esriNATravelDirectionFromFacility";

        if (travel is not ("esriNATravelDirectionToFacility" or "esriNATravelDirectionFromFacility"))
        {
            await Bad(context, "'travelDirection' is esriNATravelDirectionFromFacility or esriNATravelDirectionToFacility.").ConfigureAwait(false);
            return;
        }

        bool reverse = travel == "esriNATravelDirectionToFacility";

        string polygonsOut = p["outputPolygons"] ?? "esriNAOutputPolygonSimplified";
        string linesOut = p["outputLines"] ?? "esriNAOutputLineNone";
        bool? split = p.Flag("splitPolygonsAtBreaks", true), returnFacilities = p.Flag("returnFacilities", false), returnBarriers = p.Flag("returnBarriers", false);
        double? trim = p.Number("trimPolygonDistance");
        double? perUnit = (p["trimPolygonDistanceUnits"] ?? "esriMeters") switch
        {
            "esriMeters" => 1,
            "esriKilometers" => 1000,
            "esriFeet" => 0.3048,
            "esriYards" => 0.9144,
            "esriMiles" => 1609.344,
            _ => null,
        };

        if (polygonsOut is not ("esriNAOutputPolygonSimplified" or "esriNAOutputPolygonDetailed" or "esriNAOutputPolygonNone")
            || linesOut is not ("esriNAOutputLineNone" or "esriNAOutputLineTrueShape")
            || split is null || returnFacilities is null || returnBarriers is null || perUnit is null
            || (trim is { } t && (double.IsNaN(t) || t * perUnit < 1 || t * perUnit > 10_000)))
        {
            await Bad(context,
                "outputPolygons is esriNAOutputPolygonSimplified, …Detailed or …None; outputLines esriNAOutputLineNone or …TrueShape; "
                + "splitPolygonsAtBreaks, returnFacilities and returnBarriers true or false; trimPolygonDistance 1 m to 10 km in "
                + "esriMeters, esriKilometers, esriFeet, esriYards or esriMiles.").ConfigureAwait(false);
            return;
        }

        double trimMeters = (trim ?? 100) * perUnit.Value;

        if (await LocateAsync(context, p, projector, network, facilities, wkid, "facilities").ConfigureAwait(false) is not { } outSr
            || await BarriersAsync(context, p, projector, network, impedance, cancellation).ConfigureAwait(false) is not { } barriers)
        {
            return;
        }

        NetworkSolver solver = new(network, impedance.Cost, barriers.Located);
        Geometries geo = new();
        JsonArray polygonFeatures = [], lineFeatures = [], facilityFeatures = [];
        int polygonId = 0, lineId = 0;

        for (int i = 0; i < facilities.Count; i++)
        {
            InputLocation facility = facilities[i];
            JsonObject attributes = LocationAttributes(facility, i, "facilities", p);
            object facilityId = ObjectId(facility, i, p);

            if (facility.Located is { } located)
            {
                double[] breaks = facility.Text($"Breaks_{impedance.Name}") is { } own
                    && Breaks(own, $"Breaks_{impedance.Name}", defaultBreaks, out double[] parsed) is null ? parsed : defaultBreaks;
                double[] solverBreaks = [.. breaks.Select(impedance.To)];
                IReadOnlyList<ReachedPiece> reached = solver.Reach(located, solverBreaks[^1], reverse);
                string label = StopName(facilities, i);

                if (polygonsOut != "esriNAOutputPolygonNone")
                {
                    IReadOnlyList<IReadOnlyList<IReadOnlyList<(double Lon, double Lat)>>> polygons =
                        ServiceAreaPolygons.Build(network, reached, solverBreaks, trimMeters, split.Value);

                    // Largest first, so a client drawing them in order leaves the smaller on top (INFERRED).
                    for (int k = breaks.Length - 1; k >= 0; k--)
                    {
                        if (polygons[k].Count == 0)
                        {
                            continue;
                        }

                        double from = split.Value && k > 0 ? breaks[k - 1] : 0;
                        JsonObject feature = new()
                        {
                            ["attributes"] = new JsonObject
                            {
                                ["ObjectID"] = ++polygonId,
                                ["FacilityID"] = Node(facilityId),
                                ["Name"] = $"{label} : {Invariant(from)} - {Invariant(breaks[k])}",
                                ["FromBreak"] = from,
                                ["ToBreak"] = breaks[k],
                            },
                        };
                        int[] rings = [.. polygons[k].Select(r => geo.Line([.. r]))];
                        geo.Later(moved => feature["geometry"] = Polygon(rings.Select(r => moved.Lines[r]), moved.Precision));
                        polygonFeatures.Add(feature);
                    }
                }

                if (linesOut == "esriNAOutputLineTrueShape")
                {
                    foreach (ReachedPiece piece in reached)
                    {
                        JsonObject feature = new()
                        {
                            ["attributes"] = new JsonObject
                            {
                                ["ObjectID"] = ++lineId,
                                ["FacilityID"] = Node(facilityId),
                                ["SourceID"] = 1,
                                ["SourceOID"] = network.SourceOid(piece.Edge),
                                ["FromPosition"] = piece.FromFraction,
                                ["ToPosition"] = piece.ToFraction,
                                [$"FromCumul_{impedance.Name}"] = impedance.From(piece.FromCost),
                                [$"ToCumul_{impedance.Name}"] = impedance.From(piece.ToCost),
                            },
                        };
                        int index = geo.Line(network.Shape(piece.Edge, piece.FromFraction, piece.ToFraction));
                        geo.Later(moved => feature["geometry"] = Polyline(moved.Lines[index], moved.Precision));
                        lineFeatures.Add(feature);
                    }
                }
            }

            if (returnFacilities.Value)
            {
                facilityFeatures.Add(PointFeature(geo, facility, attributes));
            }
        }

        if (facilities.All(f => f.Located is null))
        {
            await Unsolved(context, ["No facility is on the network."]).ConfigureAwait(false);
            return;
        }

        JsonArray barrierFeatures = returnBarriers.Value ? barriers.Features(geo) : [];

        if (await geo.ProjectAsync(context, projector, outSr, p, cancellation).ConfigureAwait(false) is false)
        {
            return;
        }

        JsonObject answer = new()
        {
            ["messages"] = Messages(p.UntrimmedAsked
                ? [$"Polygons were asked for untrimmed; they are trimmed to {trimMeters.ToString("0.##", System.Globalization.CultureInfo.InvariantCulture)} m of the streets reached, the only shape this service draws (ADR-322 §5.5)."]
                : []),
        };

        if (polygonsOut != "esriNAOutputPolygonNone")
        {
            answer["saPolygons"] = FeatureSet(outSr, "esriGeometryPolygon", polygonFeatures);
        }

        if (linesOut == "esriNAOutputLineTrueShape")
        {
            answer["saPolylines"] = FeatureSet(outSr, "esriGeometryPolyline", lineFeatures);
        }

        if (returnFacilities.Value)
        {
            answer["facilities"] = FeatureSet(outSr, "esriGeometryPoint", facilityFeatures);
        }

        if (returnBarriers.Value)
        {
            answer["barriers"] = FeatureSet(outSr, "esriGeometryPoint", barrierFeatures);
        }

        await AnalysisEndpoints.WriteAsync(context, answer).ConfigureAwait(false);
    }

    // ------------------------------------------------------------------ closest facility

    private static async Task SolveClosestFacilityAsync(
        HttpContext context, string name, INetworkServiceStore store, CatalogFallback catalog, NetworkGraphs graphs, IProjector projector,
        CancellationToken cancellation)
    {
        if (await PrepareAsync(context, name, "closestFacility", store, catalog, graphs, cancellation).ConfigureAwait(false) is not { } job)
        {
            return;
        }

        (NaParameters p, RoadNetwork network, NaAttribute impedance, IReadOnlyList<NaAttribute> attributes) = job;

        string? badIncidents = NaParameters.TryLocations(p["incidents"], "incidents", true, out List<InputLocation> incidents, out int incidentsWkid);
        string? badFacilities = NaParameters.TryLocations(p["facilities"], "facilities", true, out List<InputLocation> facilities, out int facilitiesWkid);
        string? badLocations = badIncidents ?? badFacilities;

        if (badLocations is not null)
        {
            await Bad(context, badLocations).ConfigureAwait(false);
            return;
        }

        double? count = p.Number("defaultTargetFacilityCount");
        double? cutoff = p.Number("defaultCutoff");
        bool? returnRoutes = p.Flag("returnCFRoutes", false), returnDirections = p.Flag("returnDirections", false);
        bool? returnFacilities = p.Flag("returnFacilities", false), returnIncidents = p.Flag("returnIncidents", false);
        bool? returnBarriers = p.Flag("returnBarriers", false);
        string direction = p["travelDirection"] ?? "esriNATravelDirectionToFacility";

        if (count is { } c && (double.IsNaN(c) || c < 1 || c > 100 || c != Math.Floor(c)))
        {
            await Bad(context, "'defaultTargetFacilityCount' is a whole number from 1 to 100.").ConfigureAwait(false);
            return;
        }

        if ((cutoff is { } k && (double.IsNaN(k) || k <= 0)) || returnRoutes is null || returnDirections is null
            || returnFacilities is null || returnIncidents is null || returnBarriers is null
            || direction is not ("esriNATravelDirectionToFacility" or "esriNATravelDirectionFromFacility"))
        {
            await Bad(context,
                "defaultCutoff is a positive number in the impedance's units; returnCFRoutes, returnDirections, returnFacilities, "
                + "returnIncidents and returnBarriers are true or false; travelDirection is esriNATravelDirectionToFacility or "
                + "esriNATravelDirectionFromFacility.").ConfigureAwait(false);
            return;
        }

        bool reverse = direction == "esriNATravelDirectionFromFacility";

        if (await LocateAsync(context, p, projector, network, incidents, incidentsWkid, "incidents").ConfigureAwait(false) is not { } outSr
            || await LocateAsync(context, p, projector, network, facilities, facilitiesWkid, "facilities").ConfigureAwait(false) is null
            || await BarriersAsync(context, p, projector, network, impedance, cancellation).ConfigureAwait(false) is not { } barriers)
        {
            return;
        }

        string language = p["directionsLanguage"] ?? "en";
        string lengthUnits = p["directionsLengthUnits"] ?? "esriNAUKilometers";
        string lines = p["outputLines"] ?? "esriNAOutputLineTrueShape";
        NetworkSolver solver = new(network, impedance.Cost, barriers.Located);
        List<int> placedFacilities = [.. Enumerable.Range(0, facilities.Count).Where(i => facilities[i].Located is not null)];
        NetworkLocation[] targets = [.. placedFacilities.Select(i => facilities[i].Located!.Value)];
        Geometries geo = new();
        JsonArray routeFeatures = [], directionSets = [];
        List<string> unreached = [];
        int routeId = 0;

        for (int i = 0; i < incidents.Count; i++)
        {
            InputLocation incident = incidents[i];

            if (incident.Located is not { } origin)
            {
                continue;
            }

            int wanted = (int)(incident.Number("TargetFacilityCount") ?? count ?? 1);
            double limit = incident.Number($"Cutoff_{impedance.Name}") ?? cutoff ?? double.PositiveInfinity;
            IReadOnlyList<(int Target, NetworkPath Path)> found = solver.Closest(
                origin, targets, Math.Clamp(wanted, 1, 100), double.IsInfinity(limit) ? limit : impedance.To(limit), reverse);

            if (found.Count == 0)
            {
                unreached.Add($"No facility was reached from {StopName(incidents, i)}.");
            }

            for (int rank = 0; rank < found.Count; rank++)
            {
                int f = placedFacilities[found[rank].Target];
                NetworkPath path = found[rank].Path;
                string incidentName = StopName(incidents, i), facilityName = StopName(facilities, f);
                string routeName = reverse ? $"{facilityName} - {incidentName}" : $"{incidentName} - {facilityName}";
                routeId++;

                JsonObject attributesOut = new()
                {
                    ["ObjectID"] = routeId,
                    ["FacilityID"] = Node(ObjectId(facilities[f], f, p)),
                    ["FacilityRank"] = rank + 1,
                    ["Name"] = routeName,
                    ["IncidentID"] = Node(ObjectId(incident, i, p)),
                };

                foreach (NaAttribute attribute in attributes)
                {
                    attributesOut[$"Total_{attribute.Name}"] = Cost(solver, path, attribute, impedance);
                }

                JsonObject feature = new() { ["attributes"] = attributesOut };

                // INFERRED k: the route's record is always returned, so which facility is closest is answered; its line
                // only when returnCFRoutes asks for it.
                if (returnRoutes.Value && lines != "esriNAOutputLineNone")
                {
                    InputLocation a = reverse ? facilities[f] : incident, b = reverse ? incident : facilities[f];
                    List<(double, double)> shape = lines == "esriNAOutputLineStraight"
                        ? [(a.Located!.Value.SnapLon, a.Located!.Value.SnapLat), (b.Located!.Value.SnapLon, b.Located!.Value.SnapLat)]
                        : Concatenate(network, [path]);
                    int index = geo.Line(shape);
                    geo.Later(moved => feature["geometry"] = Polyline(moved.Lines[index], moved.Precision));
                }

                routeFeatures.Add(feature);

                if (returnDirections.Value)
                {
                    string[] names = reverse ? [facilityName, incidentName] : [incidentName, facilityName];
                    directionSets.Add(Directions(geo, network, [path], names, routeId, routeName, language, lengthUnits, null));
                }
            }
        }

        if (routeId == 0)
        {
            await Unsolved(context, unreached.Count > 0 ? unreached : ["No incident or no facility is on the network."]).ConfigureAwait(false);
            return;
        }

        JsonArray facilityFeatures = [], incidentFeatures = [];

        if (returnFacilities.Value)
        {
            for (int i = 0; i < facilities.Count; i++)
            {
                facilityFeatures.Add(PointFeature(geo, facilities[i], LocationAttributes(facilities[i], i, "facilities", p)));
            }
        }

        if (returnIncidents.Value)
        {
            for (int i = 0; i < incidents.Count; i++)
            {
                JsonObject a = LocationAttributes(incidents[i], i, "incidents", p);
                a["TargetFacilityCount"] = (int)(incidents[i].Number("TargetFacilityCount") ?? count ?? 1);
                incidentFeatures.Add(PointFeature(geo, incidents[i], a));
            }
        }

        JsonArray barrierFeatures = returnBarriers.Value ? barriers.Features(geo) : [];

        if (await geo.ProjectAsync(context, projector, outSr, p, cancellation).ConfigureAwait(false) is false)
        {
            return;
        }

        JsonObject answer = new()
        {
            ["messages"] = Messages(unreached),
            ["routes"] = FeatureSet(outSr, "esriGeometryPolyline", routeFeatures),
        };

        if (returnDirections.Value)
        {
            answer["directions"] = directionSets;
        }

        if (returnFacilities.Value)
        {
            answer["facilities"] = FeatureSet(outSr, "esriGeometryPoint", facilityFeatures);
        }

        if (returnIncidents.Value)
        {
            answer["incidents"] = FeatureSet(outSr, "esriGeometryPoint", incidentFeatures);
        }

        if (returnBarriers.Value)
        {
            answer["barriers"] = FeatureSet(outSr, "esriGeometryPoint", barrierFeatures);
        }

        await AnalysisEndpoints.WriteAsync(context, answer).ConfigureAwait(false);
    }

    // ------------------------------------------------------------------ shared

    private sealed record Job(NaParameters Parameters, RoadNetwork Network, NaAttribute Impedance, IReadOnlyList<NaAttribute> Attributes);

    /// <summary>The service, its network, the parameters read and checked, or null when a refusal was written.</summary>
    private static async Task<Job?> PrepareAsync(
        HttpContext context, string name, string operation, INetworkServiceStore store, CatalogFallback catalog, NetworkGraphs graphs,
        CancellationToken cancellation)
    {
        if (await ResolveAsync(context, name, store, catalog, graphs, cancellation).ConfigureAwait(false) is not { } resolved)
        {
            return null;
        }

        NaParameters p = await NaParameters.ReadAsync(context, cancellation).ConfigureAwait(false);
        RoadNetwork network = resolved.Built.Network;

        NaAttribute impedance = NaAttribute.Of(network)[0];
        IReadOnlyList<NaAttribute> attributes = [];
        string? refusal = p.Refusal(operation, shapeBarriers: true);

        if (refusal is null)
        {
            refusal = p.Impedance(network, out impedance) ?? p.Accumulate(network, out attributes);
        }

        if (refusal is null && p.OutSr() == -1)
        {
            refusal = "'outSR' must be a spatial reference's code or {\"wkid\": …}.";
        }

        if (refusal is null && p["directionsTimeAttributeName"] is { } timeName
            && !NaAttribute.Of(network).Any(a => a.Cost == NetworkCost.Minutes && string.Equals(a.Name, timeName, StringComparison.OrdinalIgnoreCase)))
        {
            refusal = $"'directionsTimeAttributeName' '{timeName}' is not a time cost of this network.";
        }

        if (refusal is not null)
        {
            await Bad(context, refusal).ConfigureAwait(false);
            return null;
        }

        return new Job(p, network, impedance, attributes);
    }

    private static async Task<(NetworkService Service, BuiltNetwork Built)?> ResolveAsync(
        HttpContext context, string name, INetworkServiceStore store, CatalogFallback catalog, NetworkGraphs graphs, CancellationToken cancellation)
    {
        if (await ReadableAsync(context, name, store, cancellation).ConfigureAwait(false) is not { } service)
        {
            return null;
        }

        PublishedLayer? layer = catalog.Catalog is { } layers
            ? await layers.FindByIdAsync(service.LayerId, cancellation).ConfigureAwait(false)
            : null;

        if (layer is null)
        {
            await AnalysisEndpoints.RefuseAsync(context, 404, $"The layer the network service '{name}' was built from is gone.").ConfigureAwait(false);
            return null;
        }

        try
        {
            return (service, await graphs.GetAsync(service, layer, force: false, cancellation).ConfigureAwait(false));
        }
        catch (NetworkBuildException e)
        {
            await AnalysisEndpoints.RefuseAsync(context, 409, e.Message).ConfigureAwait(false);
            return null;
        }
    }

    private static async Task<NetworkService?> ReadableAsync(HttpContext context, string name, INetworkServiceStore store, CancellationToken cancellation)
    {
        RequestPrincipal current = context.Features.Get<RequestPrincipal>()!;

        if (await store.FindByNameAsync(name, cancellation).ConfigureAwait(false) is { } service && MayRead(service, current))
        {
            return service;
        }

        if (TokenRequired.Applies(context))
        {
            await TokenRequired.WriteAsync(context).ConfigureAwait(false);
            return null;
        }

        await AnalysisEndpoints.RefuseAsync(context, 404,
            $"No network service '{name}' is visible to you. It may not exist, or it may not be shared with you — this answer is the same for both.")
            .ConfigureAwait(false);
        return null;
    }

    /// <summary>
    /// Projects locations to WGS 84 and places them; writes the refusal and answers null when one cannot be placed and
    /// <c>ignoreInvalidLocations</c> is false. Answers the output reference otherwise.
    /// </summary>
    private static async Task<int?> LocateAsync(
        HttpContext context, NaParameters p, IProjector projector, RoadNetwork network, List<InputLocation> locations, int wkid, string parameter)
    {
        bool? ignore = p.Flag("ignoreInvalidLocations", true);

        if (ignore is null)
        {
            await Bad(context, "'ignoreInvalidLocations' is true or false.").ConfigureAwait(false);
            return null;
        }

        List<(double, double)>? lonLat = await NaParameters.ProjectPointsAsync(
            projector, [.. locations.Select(l => (l.X, l.Y))], wkid, 4326, context.RequestAborted).ConfigureAwait(false);

        if (lonLat is null)
        {
            await Bad(context, $"'{parameter}' are in {wkid}, which could not be projected to WGS 84.").ConfigureAwait(false);
            return null;
        }

        for (int i = 0; i < locations.Count; i++)
        {
            locations[i].LonLat = lonLat[i];
            locations[i].Located = network.Locate(lonLat[i].Item1, lonLat[i].Item2, SearchTolerance);

            if (locations[i].Located is null && !ignore.Value)
            {
                await Bad(context, $"{StopName(locations, i)} in '{parameter}' is more than {SearchTolerance:N0} m from the network.").ConfigureAwait(false);
                return null;
            }
        }

        return p.OutSr() is { } asked and > 0 ? asked : wkid;
    }

    private sealed record BarrierSet(List<InputLocation> Inputs, List<NetworkBarrier> Located, JsonObject[] Attributes)
    {
        public JsonArray Features(Geometries geo)
        {
            JsonArray features = [];

            for (int i = 0; i < Inputs.Count; i++)
            {
                features.Add(PointFeature(geo, Inputs[i], Attributes[i]));
            }

            return features;
        }
    }

    private static async Task<BarrierSet?> BarriersAsync(
        HttpContext context, NaParameters p, IProjector projector, RoadNetwork network, NaAttribute impedance, CancellationToken cancellation)
    {
        if (NaParameters.TryLocations(p["barriers"], "barriers", false, out List<InputLocation> inputs, out int wkid) is { } bad)
        {
            await Bad(context, bad).ConfigureAwait(false);
            return null;
        }

        List<(double, double)>? lonLat = await NaParameters.ProjectPointsAsync(
            projector, [.. inputs.Select(l => (l.X, l.Y))], wkid, 4326, cancellation).ConfigureAwait(false);

        if (lonLat is null)
        {
            await Bad(context, $"'barriers' are in {wkid}, which could not be projected to WGS 84.").ConfigureAwait(false);
            return null;
        }

        List<NetworkBarrier> located = [];
        JsonObject[] attributes = new JsonObject[inputs.Count];

        for (int i = 0; i < inputs.Count; i++)
        {
            InputLocation barrier = inputs[i];
            barrier.LonLat = lonLat[i];
            barrier.Located = network.Locate(lonLat[i].Item1, lonLat[i].Item2, SearchTolerance);
            int type = (int)(barrier.Number("BarrierType") ?? 0);

            if (type is not (0 or 2))
            {
                await Bad(context, "A point barrier's BarrierType is 0 (restriction) or 2 (added cost); 1 is not supported here.").ConfigureAwait(false);
                return null;
            }

            double added = barrier.Number($"Attr_{impedance.Name}") ?? 0;

            if (barrier.Located is { } at)
            {
                located.Add(new NetworkBarrier(at, type == 0, impedance.To(added)));
            }

            attributes[i] = LocationAttributes(barrier, i, "barriers", p);
            attributes[i]["BarrierType"] = type;
            attributes[i]["FullEdge"] = 0;
            attributes[i][$"Attr_{impedance.Name}"] = added;
        }

        // Line and area barriers (ADR-322 §5.6, amended 2026-12-24): each closes the streets it crosses, and an area
        // also those inside it. Only a restriction: a scaled cost (BarrierType 1) is refused by name.
        foreach ((string name, bool rings) in new[] { ("polylineBarriers", false), ("polygonBarriers", true) })
        {
            if (NaParameters.TryShapes(p[name], name, rings, out List<(List<List<(double X, double Y)>> Parts, JsonObject Attributes)> shapes, out int shapeWkid) is { } wrong)
            {
                await Bad(context, wrong).ConfigureAwait(false);
                return null;
            }

            foreach ((List<List<(double X, double Y)>> parts, JsonObject shapeAttributes) in shapes)
            {
                double kind = shapeAttributes["BarrierType"] is JsonValue bv && bv.TryGetValue(out double bt) ? bt : 0;

                if (kind != 0)
                {
                    await Bad(context, $"'{name}' with BarrierType {kind} (a scaled cost) is not supported here: a line or area barrier only closes the streets it meets.").ConfigureAwait(false);
                    return null;
                }

                foreach (List<(double X, double Y)> part in parts)
                {
                    List<(double, double)>? along = await NaParameters.ProjectPointsAsync(projector, part, shapeWkid, 4326, cancellation).ConfigureAwait(false);

                    if (along is null)
                    {
                        await Bad(context, $"'{name}' are in {shapeWkid}, which could not be projected to WGS 84.").ConfigureAwait(false);
                        return null;
                    }

                    foreach (NetworkLocation at in network.Crossings(along, rings))
                    {
                        located.Add(new NetworkBarrier(at, true));
                    }
                }
            }
        }

        return new BarrierSet(inputs, located, attributes);
    }

    private static JsonObject LocationAttributes(InputLocation location, int index, string parameter, NaParameters p)
    {
        JsonObject attributes = new()
        {
            ["ObjectID"] = Node(ObjectId(location, index, p)),
            ["Name"] = StopName([location], 0, index),
        };

        if (location.Located is { } at)
        {
            attributes["Status"] = 0;
            attributes["SourceID"] = 1;
            attributes["SourceOID"] = 0;
            attributes["PosAlong"] = at.Fraction;
            attributes["SnapX"] = at.SnapLon;
            attributes["SnapY"] = at.SnapLat;
            attributes["DistanceToNetworkInMeters"] = at.DistanceMeters;
        }
        else
        {
            attributes["Status"] = 1;
        }

        _ = parameter;
        return attributes;
    }

    private static long ObjectId(InputLocation location, int index, NaParameters p) =>
        p.Flag("preserveObjectID", false) == true && location.Number("ObjectID") is { } kept ? (long)kept : index + 1L;

    private static JsonNode? Node(object value) => value switch
    {
        long l => l,
        int i => i,
        _ => JsonValue.Create(value.ToString()),
    };

    private static string StopName(IReadOnlyList<InputLocation> locations, int index, int? number = null) =>
        locations[index].Text("Name") is { Length: > 0 } named ? named : $"Location {(number ?? index) + 1}";

    private static string RouteName(string key, IReadOnlyList<InputLocation> stops, List<int> order) =>
        key.Length > 0 ? key : $"{StopName(stops, order[0])} - {StopName(stops, order[^1])}";

    /// <summary>A path's cost in an attribute's units: the impedance with barriers' added costs, others measured.</summary>
    private static double Cost(NetworkSolver solver, NetworkPath path, NaAttribute attribute, NaAttribute impedance) =>
        attribute.From(attribute.Cost == impedance.Cost ? path.Cost : solver.Measure(path, attribute.Cost));

    private static List<(double, double)> Concatenate(RoadNetwork network, IEnumerable<NetworkPath> legs)
    {
        List<(double, double)> shape = [];

        foreach (NetworkPath leg in legs)
        {
            foreach (PathPiece piece in leg.Pieces)
            {
                List<(double Lon, double Lat)> part = network.Shape(piece.Edge, piece.FromFraction, piece.ToFraction);
                shape.AddRange(shape.Count > 0 ? part.Skip(1) : part);
            }
        }

        return shape;
    }

    private static JsonObject Directions(
        Geometries geo, RoadNetwork network, List<NetworkPath> legs, string[] names, int routeId, string routeName,
        string language, string lengthUnits, long? start)
    {
        JsonArray features = [];
        double totalMeters = 0, totalMinutes = 0;
        List<int> shapes = [];

        for (int k = 0; k < legs.Count; k++)
        {
            IReadOnlyList<NetworkManeuver> steps = NetworkDirections.Build(network, legs[k], names[k], names[k + 1], language);

            for (int s = 0; s < steps.Count; s++)
            {
                // Between legs the arrival of one and the departure of the next are both kept: the stop is where both happen.
                NetworkManeuver step = steps[s];
                JsonObject attributes = new()
                {
                    ["length"] = NetworkDirections.Convert(step.LengthMeters, lengthUnits),
                    ["time"] = step.Minutes,
                    ["text"] = step.Text,
                    ["maneuverType"] = step.Type,
                };

                if (start is { } begin)
                {
                    attributes["ETA"] = begin + (long)Math.Round(totalMinutes * 60_000);
                }

                totalMeters += step.LengthMeters;
                totalMinutes += step.Minutes;
                JsonObject feature = new() { ["attributes"] = attributes };
                int index = geo.Line([.. step.Shape]);
                shapes.Add(index);
                geo.Later(moved => feature["geometry"] = Polyline(moved.Lines[index], moved.Precision));
                features.Add(feature);
            }
        }

        JsonObject summary = new()
        {
            ["totalLength"] = NetworkDirections.Convert(totalMeters, lengthUnits),
            ["totalTime"] = totalMinutes,
            ["totalDriveTime"] = totalMinutes,
        };

        geo.Later(moved =>
        {
            IEnumerable<(double X, double Y)> all = shapes.SelectMany(i => moved.Lines[i]);
            List<(double X, double Y)> points = [.. all];

            if (points.Count > 0)
            {
                summary["envelope"] = new JsonObject
                {
                    ["xmin"] = points.Min(q => q.X),
                    ["ymin"] = points.Min(q => q.Y),
                    ["xmax"] = points.Max(q => q.X),
                    ["ymax"] = points.Max(q => q.Y),
                    ["spatialReference"] = NaParameters.ReferenceNode(moved.Wkid),
                };
            }
        });

        return new JsonObject
        {
            ["routeId"] = routeId,
            ["routeName"] = routeName,
            ["summary"] = summary,
            ["features"] = features,
        };
    }

    private static JsonObject PointFeature(Geometries geo, InputLocation location, JsonObject attributes)
    {
        JsonObject feature = new() { ["attributes"] = attributes };
        int index = geo.Point(location.LonLat);
        geo.Later(moved =>
        {
            (double x, double y) = moved.Points[index];
            feature["geometry"] = double.IsFinite(x) ? new JsonObject { ["x"] = moved.Precision(x), ["y"] = moved.Precision(y) } : null;

            // The snapped position too is in the answer's reference.
            if (attributes["SnapX"] is not null && moved.SnapIndex(index) is var snap and >= 0)
            {
                attributes["SnapX"] = moved.Precision(moved.Points[snap].X);
                attributes["SnapY"] = moved.Precision(moved.Points[snap].Y);
            }
        });
        geo.Snap(index, location.Located is { } l ? (l.SnapLon, l.SnapLat) : null);
        return feature;
    }

    private static JsonObject Polyline(List<(double X, double Y)> path, Func<double, double> round) => new()
    {
        ["paths"] = new JsonArray(new JsonArray([.. path.Select(q => (JsonNode)new JsonArray(round(q.X), round(q.Y)))])),
    };

    private static JsonObject Polygon(IEnumerable<List<(double X, double Y)>> rings, Func<double, double> round) => new()
    {
        ["rings"] = new JsonArray([.. rings.Select(r => (JsonNode)new JsonArray([.. r.Select(q => (JsonNode)new JsonArray(round(q.X), round(q.Y)))]))]),
    };

    private static JsonObject FeatureSet(int wkid, string geometryType, JsonArray features) => new()
    {
        ["geometryType"] = geometryType,
        ["spatialReference"] = NaParameters.ReferenceNode(wkid),
        ["hasZ"] = false,
        ["hasM"] = false,
        ["features"] = features,
    };

    private static JsonArray Messages(IEnumerable<string> warnings) =>
        new([.. warnings.Select(w => (JsonNode)new JsonObject { ["type"] = 50, ["description"] = w })]);

    internal static string? Breaks(string? text, string parameter, double[] fallback, out double[] breaks)
    {
        breaks = fallback;

        if (string.IsNullOrWhiteSpace(text))
        {
            return null;
        }

        List<double> read = [];

        foreach (string part in text.Trim('[', ']').Split([',', ' '], StringSplitOptions.RemoveEmptyEntries))
        {
            if (!double.TryParse(part, NumberStyles.Float, CultureInfo.InvariantCulture, out double value) || !(value > 0) || !double.IsFinite(value))
            {
                return $"'{parameter}' is positive numbers separated by commas, such as 5,10,15.";
            }

            read.Add(value);
        }

        if (read.Count is 0 or > 50)
        {
            return $"'{parameter}' holds 1 to 50 breaks.";
        }

        breaks = [.. read.Distinct().Order()];
        return null;
    }

    private static string Invariant(double value) => value.ToString("0.###", CultureInfo.InvariantCulture);

    private static Task Bad(HttpContext context, string message) => AnalysisEndpoints.RefuseAsync(context, 400, message);

    private static Task Unsolved(HttpContext context, IReadOnlyList<string> why) =>
        Results.Json(
            new { error = new { code = 400, message = "Unable to complete operation. No solution found.", details = why } },
            statusCode: StatusCodes.Status400BadRequest).ExecuteAsync(context);

    /// <summary>
    /// The geometries of one answer, gathered in WGS 84 and projected to its reference in one call, then written into the
    /// answer by the actions registered against them.
    /// </summary>
    private sealed class Geometries
    {
        private readonly List<IReadOnlyList<(double X, double Y)>> _lines = [];
        private readonly List<(double X, double Y)> _points = [];
        private readonly Dictionary<int, int> _snaps = [];
        private readonly List<Action<Moved>> _later = [];

        public sealed record Moved(List<List<(double X, double Y)>> Lines, List<(double X, double Y)> Points, int Wkid, Func<double, double> Precision, Dictionary<int, int> Snaps)
        {
            public int SnapIndex(int point) => Snaps.TryGetValue(point, out int snap) ? snap : -1;
        }

        public int Line(IReadOnlyList<(double, double)> line)
        {
            _lines.Add(line);
            return _lines.Count - 1;
        }

        public int Point((double, double) point)
        {
            _points.Add(point);
            return _points.Count - 1;
        }

        public void Snap(int point, (double, double)? snapped)
        {
            if (snapped is { } s)
            {
                _snaps[point] = Point(s);
            }
        }

        public void Later(Action<Moved> action) => _later.Add(action);

        public async Task<bool> ProjectAsync(HttpContext context, IProjector projector, int wkid, NaParameters p, CancellationToken cancellation)
        {
            List<List<(double X, double Y)>>? lines = await NaParameters.ProjectLinesAsync(projector, _lines, 4326, wkid, cancellation).ConfigureAwait(false);
            List<(double X, double Y)>? points = await NaParameters.ProjectPointsAsync(projector, _points, 4326, wkid, cancellation).ConfigureAwait(false);

            if (lines is null || points is null)
            {
                await Bad(context, $"'outSR' {wkid} is not a reference this server can project to.").ConfigureAwait(false);
                return false;
            }

            int? digits = p.Number("geometryPrecision") is { } d && !double.IsNaN(d) ? (int)Math.Clamp(d, 0, 15) : null;
            Func<double, double> round = digits is { } n ? v => Math.Round(v, n) : v => v;
            Moved moved = new(lines, points, wkid, round, _snaps);

            foreach (Action<Moved> action in _later)
            {
                action(moved);
            }

            return true;
        }
    }
}
