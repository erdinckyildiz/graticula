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
using Graticula.Geometries;
using Graticula.Linear;
using Graticula.Platform.Catalog;
using Microsoft.Extensions.DependencyInjection;
using static Graticula.Host.Network.ExtensionCalls;

namespace Graticula.Host.Network;

/// <content>The questions about routes, measures and events.</content>
internal static partial class LinearReferencingEndpoints
{
    private const int MostLocations = 10_000;

    private static readonly (string Path, bool Writes, Func<Call, int, Task<JsonNode>> Does)[] Operations =
    [
        ("/networkLayers/{layerId:int}/measureToGeometry", false, MeasureToGeometryAsync),
        ("/networkLayers/{layerId:int}/geometryToMeasure", false, GeometryToMeasureAsync),
        ("/networkLayers/{layerId:int}/geometryToReferent", false, GeometryToReferentAsync),
        ("/networkLayers/{layerId:int}/referentToGeometry", false, ReferentToGeometryAsync),
        ("/networkLayers/{layerId:int}/translate", false, TranslateAsync),
        ("/networkLayers/{layerId:int}/concurrencies", false, ConcurrenciesAsync),
        ("/networkLayers/{layerId:int}/checkEvents", false, CheckEventsAsync),
        ("/networkLayers/{layerId:int}/queryAttributeSet", false, QueryAttributeSetAsync),
        ("/networkLayers/{layerId:int}/queryLookupTable", false, QueryLookupTableAsync),
        ("/eventLayers/{layerId:int}/geometryToStation", false, GeometryToStationAsync),
        ("/eventLayers/{layerId:int}/stationToGeometry", false, StationToGeometryAsync),
        ("/centerlineLayers/{layerId:int}/queryRouteAssociations", false, QueryRouteAssociationsAsync),
        .. Works,
    ];

    // ------------------------------------------------------------------------------------------------ what every question reads

    private static ExtensionCallException Not(string message) => new(400, Failed, message);

    private static JsonElement? Member(JsonElement of, string name)
    {
        foreach (JsonProperty one in of.EnumerateObject())
        {
            if (one.Name.Equals(name, StringComparison.OrdinalIgnoreCase))
            {
                return one.Value.ValueKind is JsonValueKind.Null or JsonValueKind.Undefined ? null : one.Value;
            }
        }

        return null;
    }

    private static string? TextOf(JsonElement of, string name) => Member(of, name) switch
    {
        null => null,
        { ValueKind: JsonValueKind.String } text => text.GetString(),
        { ValueKind: JsonValueKind.Number or JsonValueKind.True or JsonValueKind.False } other => other.GetRawText(),
        _ => throw Not($"'{name}' is text."),
    };

    private static double? NumberOf(JsonElement of, string name) => Member(of, name) switch
    {
        null => null,
        { ValueKind: JsonValueKind.Number } number => number.GetDouble(),
        { ValueKind: JsonValueKind.String } text when string.IsNullOrWhiteSpace(text.GetString()) => null,
        { ValueKind: JsonValueKind.String } text when double.TryParse(text.GetString(), NumberStyles.Float, CultureInfo.InvariantCulture, out double n) && double.IsFinite(n) => n,
        _ => throw Not($"'{name}' is a number."),
    };

    private static int? WholeOf(JsonElement of, string name) => NumberOf(of, name) is not { } n ? null
        : n == Math.Truncate(n) && Math.Abs(n) <= int.MaxValue ? (int)n : throw Not($"'{name}' is a whole number.");

    private static bool? YesOf(JsonElement of, string name) => Member(of, name) switch
    {
        null => null,
        { ValueKind: JsonValueKind.True } => true,
        { ValueKind: JsonValueKind.False } => false,
        { ValueKind: JsonValueKind.String } text when bool.TryParse(text.GetString(), out bool yes) => yes,
        _ => throw Not($"'{name}' is true or false."),
    };

    private static DateTimeOffset? DateOf(JsonElement of, string name) => TextOf(of, name) is { Length: > 0 } said ? MomentOf(said, name) : null;

    /// <summary>The locations of a question; Esri's reference spells the parameter both ways.</summary>
    private static async Task<JsonElement[]> LocationsAsync(Call call)
    {
        JsonElement[] all = await call.ListAsync(await call.AskedAsync("locations").ConfigureAwait(false) is null
            && await call.AskedAsync("location").ConfigureAwait(false) is not null ? "location" : "locations").ConfigureAwait(false);
        return all.Length <= MostLocations ? all : throw Not($"At most {MostLocations:N0} locations are answered at once.");
    }

    private static RouteAsk AskOf(JsonElement e) =>
        new(TextOf(e, "routeId"), TextOf(e, "toRouteId"), NumberOf(e, "measure"), NumberOf(e, "fromMeasure"), NumberOf(e, "toMeasure"));

    /// <summary>The day the routes are looked at: now, when none is said.</summary>
    private static async Task<DateTimeOffset> ViewAsync(Call call) => await call.MomentAsync("temporalViewDate").ConfigureAwait(false) ?? call.Now;

    private static async Task<int?> SrOfAsync(Call call, string name)
    {
        if (await call.AskedAsync(name).ConfigureAwait(false) is not { } sent || sent.Trim() is "null")
        {
            return null;
        }

        try
        {
            if (!int.TryParse(sent, NumberStyles.None, CultureInfo.InvariantCulture, out int wkid))
            {
                using JsonDocument read = JsonDocument.Parse(sent);
                wkid = WkidOf(read.RootElement) ?? throw new JsonException();
            }

            return ArcGisGeometryReader.Canonical(wkid);
        }
        catch (Exception e) when (e is JsonException or InvalidOperationException or FormatException)
        {
            throw Not($"'{name}' must be a well-known id, or {{\"wkid\": id}}.");
        }
    }

    private static int MapSrOf(Call call) => call.Lrs.Layer(call.Definition.CenterlineLayerId).PublishedSrid;

    private static async Task<int> AnswerSrAsync(Call call) =>
        await SrOfAsync(call, "outSR").ConfigureAwait(false) ?? await SrOfAsync(call, "inSR").ConfigureAwait(false) ?? MapSrOf(call);

    private static async Task<IReadOnlyList<Geometry>> ProjectAsync(Call call, IReadOnlyList<Geometry> shapes, int from, int to) =>
        from == to || shapes.Count == 0 ? shapes
        : (await call.Context.RequestServices.GetRequiredService<IProjector>().ProjectAsync(shapes, from, to, call.Cancellation).ConfigureAwait(false)).Projected;

    /// <summary>Shapes as the answer has them, in the same order; null stays null.</summary>
    private static async Task<JsonNode?[]> DrawnAsync(Call call, IReadOnlyList<Geometry?> shapes, int srid, GeometryOrdinates keep, double generalize = 0)
    {
        Geometry[] there = [.. (await ProjectAsync(call, [.. shapes.OfType<Geometry>().Select(s => Ordinates.Keep(s, keep))], call.Srid, srid).ConfigureAwait(false))];
        int next = 0;
        return [.. shapes.Select(s => s is null ? null : Drawn(generalize > 0 ? GeometryOperations.Generalize(there[next++], generalize) : there[next++], srid))];
    }

    private static JsonNode Drawn(Geometry shape, int srid) => LrsFiles.Drawn(shape, srid);

    private static string KindOf(Geometry shape) => ArcGisGeometryWriter.TypeName(shape.Kind);

    /// <summary>The points of some locations, in the layers' coordinates.</summary>
    private static async Task<IReadOnlyList<Point?>> PointsAsync(Call call, IEnumerable<JsonElement?> sent)
    {
        int asked = await SrOfAsync(call, "inSR").ConfigureAwait(false) ?? MapSrOf(call);
        List<(Point Point, int Srid)?> read = [];

        foreach (JsonElement? one in sent)
        {
            if (one is not { } geometry)
            {
                read.Add(null);
                continue;
            }

            if (geometry.ValueKind != JsonValueKind.Object || NumberOf(geometry, "x") is not { } x || NumberOf(geometry, "y") is not { } y)
            {
                throw Not("A location's 'geometry' is a point: {\"x\": number, \"y\": number}.");
            }

            read.Add((new Point(x, y), Member(geometry, "spatialReference") is { } reference && WkidOf(reference) is { } wkid ? ArcGisGeometryReader.Canonical(wkid) : asked));
        }

        Point?[] points = new Point?[read.Count];

        foreach (IGrouping<int, int> same in Enumerable.Range(0, read.Count).Where(i => read[i] is not null).GroupBy(i => read[i]!.Value.Srid))
        {
            int[] at = [.. same];
            IReadOnlyList<Geometry> there = await ProjectAsync(call, [.. at.Select(i => (Geometry)read[i]!.Value.Point)], same.Key, call.Srid).ConfigureAwait(false);

            for (int i = 0; i < at.Length; i++)
            {
                points[at[i]] = (Point)there[i];
            }
        }

        return points;
    }

    private static double Rounded(double measure, LrsNetwork network) => Math.Round(measure, Math.Clamp(Math.Max(network.Precision, 6), 0, 15));

    // ------------------------------------------------------------------------------------------------ measures

    private static async Task<JsonNode> MeasureToGeometryAsync(Call call, int layer)
    {
        LrsNetwork network = call.Network(layer);
        RouteAsk[] asks = [.. (await LocationsAsync(call).ConfigureAwait(false)).Select(AskOf)];
        DateTimeOffset at = await ViewAsync(call).ConfigureAwait(false);
        int srid = await AnswerSrAsync(call).ConfigureAwait(false);
        LrsQueries questions = new(call.Systems.Open(call.Lrs));
        List<Located> found = [];

        foreach (RouteAsk ask in asks)
        {
            found.Add(await questions.ToShapeAsync(network, ask, at, call.Cancellation).ConfigureAwait(false));
        }

        JsonNode?[] drawn = await DrawnAsync(call, [.. found.Select(f => f.Shape)], srid, GeometryOrdinates.None).ConfigureAwait(false);
        return new JsonObject
        {
            ["spatialReference"] = Reference(srid),
            ["locations"] = new JsonArray([.. asks.Select((ask, i) =>
            {
                JsonObject one = new() { ["status"] = found[i].Status, ["routeId"] = ask.RouteId };

                if (ask.ToRouteId is not null)
                {
                    one["toRouteId"] = ask.ToRouteId;
                }

                one["geometryType"] = found[i].Shape is { } shape ? KindOf(shape) : ask.Measure is not null ? "esriGeometryPoint" : "esriGeometryPolyline";
                one["geometry"] = drawn[i];
                return (JsonNode)one;
            })]),
        };
    }

    /// <summary>Each location's places on routes.</summary>
    private static async Task<(IReadOnlyList<(string Status, IReadOnlyList<OnRoute> Places)> Found, LrsQueries Questions)> PlacesAsync(
        Call call, LrsNetwork network, JsonElement[] locations, DateTimeOffset at)
    {
        double reach = await call.NumberAsync("tolerance").ConfigureAwait(false) ?? 0;
        IReadOnlyList<Point?> points = await PointsAsync(call, locations.Select(l => Member(l, "geometry"))).ConfigureAwait(false);
        LrsQueries questions = new(call.Systems.Open(call.Lrs));
        List<(string, IReadOnlyList<OnRoute>)> found = [];

        for (int i = 0; i < locations.Length; i++)
        {
            if (points[i] is not { } point)
            {
                throw Not("Each location needs a 'geometry'.");
            }

            found.Add(await questions.NearAsync(network, TextOf(locations[i], "routeId"), point.X, point.Y, reach, at, call.Cancellation).ConfigureAwait(false));
        }

        return (found, questions);
    }

    private static Point PointOf(RouteVertex at) => Point.Create(at.X, at.Y, double.IsNaN(at.Z) ? null : at.Z, double.IsNaN(at.M) ? null : at.M);

    private static async Task<JsonNode> GeometryToMeasureAsync(Call call, int layer)
    {
        LrsNetwork network = call.Network(layer);
        JsonElement[] locations = await LocationsAsync(call).ConfigureAwait(false);
        int srid = await AnswerSrAsync(call).ConfigureAwait(false);
        (IReadOnlyList<(string Status, IReadOnlyList<OnRoute> Places)> found, _) =
            await PlacesAsync(call, network, locations, await ViewAsync(call).ConfigureAwait(false)).ConfigureAwait(false);
        Queue<JsonNode?> drawn = new(await DrawnAsync(call, [.. found.SelectMany(f => f.Places).Select(p => PointOf(p.At))], srid, GeometryOrdinates.None).ConfigureAwait(false));
        return new JsonObject
        {
            ["unitsOfMeasure"] = network.Unit.Esri(), ["spatialReference"] = Reference(srid),
            ["locations"] = new JsonArray([.. found.Select(f => (JsonNode)new JsonObject
            {
                ["status"] = f.Status,
                ["results"] = new JsonArray([.. f.Places.Select(p => (JsonNode)new JsonObject
                {
                    ["routeId"] = p.Id, ["measure"] = Rounded(p.At.M, network), ["distance"] = Math.Round(p.Offset, 6),
                    ["geometryType"] = "esriGeometryPoint", ["geometry"] = drawn.Dequeue(),
                })]),
            })]),
        };
    }

    // ------------------------------------------------------------------------------------------------ stations

    private static (LrsEvent Events, LrsNetwork Network) Stationed(Call call, int layer)
    {
        LrsEvent events = call.Events(layer);
        return events.HasStation ? (events, call.Definition.Network(events.NetworkId)!)
            : throw Not($"The events of layer {layer} ({call.Service.LayerOrTable(layer)?.DisplayName}) hold no stations. "
                + "Stations are counted from an event layer that was set up with a station field.");
    }

    private static async Task<JsonNode> GeometryToStationAsync(Call call, int layer)
    {
        (LrsEvent events, LrsNetwork network) = Stationed(call, layer);
        JsonElement[] locations = await LocationsAsync(call).ConfigureAwait(false);
        int srid = await AnswerSrAsync(call).ConfigureAwait(false);
        DateTimeOffset at = await ViewAsync(call).ConfigureAwait(false);
        (IReadOnlyList<(string Status, IReadOnlyList<OnRoute> Places)> found, LrsQueries questions) = await PlacesAsync(call, network, locations, at).ConfigureAwait(false);
        Queue<JsonNode?> drawn = new(await DrawnAsync(
            call, [.. found.SelectMany(f => f.Places).Select(p => PointOf(p.At))], srid, GeometryOrdinates.Z | GeometryOrdinates.M).ConfigureAwait(false));
        JsonArray answers = [];

        foreach ((string status, IReadOnlyList<OnRoute> places) in found)
        {
            JsonArray results = [];

            foreach (OnRoute place in places)
            {
                JsonNode? point = drawn.Dequeue();

                if (await questions.StationAsync(events, place.Id, place.At.M, at, call.Cancellation).ConfigureAwait(false) is { } station)
                {
                    results.Add((JsonNode)new JsonObject
                    {
                        ["routeId"] = place.Id, ["eventId"] = station.EventId, ["station"] = station.Station, ["geometryType"] = "esriGeometryPoint", ["geometry"] = point,
                    });
                }
            }

            // A route without a marked station has a place there, and no station for it.
            answers.Add((JsonNode)new JsonObject { ["status"] = places.Count > 0 && results.Count == 0 ? LrsQueries.Nowhere : status, ["results"] = results });
        }

        return new JsonObject { ["stationUnits"] = network.Unit.Esri(), ["spatialReference"] = Reference(srid), ["locations"] = answers };
    }

    private static async Task<JsonNode> StationToGeometryAsync(Call call, int layer)
    {
        (LrsEvent events, LrsNetwork network) = Stationed(call, layer);
        JsonElement[] locations = await LocationsAsync(call).ConfigureAwait(false);
        int srid = await AnswerSrAsync(call).ConfigureAwait(false);
        DateTimeOffset at = await ViewAsync(call).ConfigureAwait(false);
        LrsQueries questions = new(call.Systems.Open(call.Lrs));
        JsonArray answers = [];

        foreach (JsonElement location in locations)
        {
            string? route = TextOf(location, "routeId"), toRoute = TextOf(location, "toRouteId"), one = TextOf(location, "station");
            List<Geometry> shapes = [];
            JsonArray from = [];
            string status = LrsQueries.Nowhere;

            async Task<IReadOnlyList<(double Measure, string EventId)>> MarkedAsync(string? on, string? station, string name) =>
                station is null ? throw Not($"A location needs 'station', or 'fromStation' and 'toStation'. '{name}' is missing.")
                : LrsQueries.ReadStation(station) is null ? throw Not($"'{station}' is no station. A station is written like 7+05.12.")
                : string.IsNullOrWhiteSpace(on) ? [] : await questions.MeasuresAsync(events, on, station, at, call.Cancellation).ConfigureAwait(false);

            if (one is not null)
            {
                foreach ((double measure, string id) in await MarkedAsync(route, one, "station").ConfigureAwait(false))
                {
                    Located place = await questions.ToShapeAsync(network, new RouteAsk(route, Measure: measure), at, call.Cancellation).ConfigureAwait(false);
                    status = shapes.Count == 0 ? place.Status : status;

                    if (place.Shape is { } shape)
                    {
                        shapes.Add(shape);
                        from.Add((JsonNode)new JsonObject { ["eventId"] = id });
                    }
                }

                status = shapes.Count > 1 ? LrsQueries.Several : status;
            }
            else
            {
                IReadOnlyList<(double Measure, string EventId)> begins = await MarkedAsync(route, TextOf(location, "fromStation"), "fromStation").ConfigureAwait(false);
                IReadOnlyList<(double Measure, string EventId)> ends = await MarkedAsync(toRoute ?? route, TextOf(location, "toStation"), "toStation").ConfigureAwait(false);

                if (begins.Count > 0 && ends.Count > 0)
                {
                    Located part = await questions.ToShapeAsync(network, new RouteAsk(route, toRoute, From: begins[0].Measure, To: ends[0].Measure), at, call.Cancellation).ConfigureAwait(false);
                    status = part.Status;

                    if (part.Shape is { } shape)
                    {
                        shapes.Add(shape);
                        from.Add((JsonNode)new JsonObject { ["fromEventId"] = begins[0].EventId, ["toEventId"] = ends[0].EventId });
                    }
                }
            }

            JsonObject said = new() { ["status"] = status, ["routeId"] = route };

            if (toRoute is not null)
            {
                said["toRouteId"] = toRoute;
            }

            said["geometryType"] = one is not null ? "esriGeometryPoint" : "esriGeometryPolyline";
            said["geometries"] = new JsonArray(await DrawnAsync(call, shapes, srid, GeometryOrdinates.Z | GeometryOrdinates.M).ConfigureAwait(false));
            said["stationEvents"] = from;
            answers.Add((JsonNode)said);
        }

        return new JsonObject { ["spatialReference"] = Reference(srid), ["locations"] = answers };
    }

    // ------------------------------------------------------------------------------------------------ referents

    private static async Task<(string Word, double Metres)> OffsetUnitAsync(Call call, LrsNetwork network, params string[] names)
    {
        string? said = null;

        foreach (string name in names)
        {
            said ??= await call.AskedAsync(name).ConfigureAwait(false);
        }

        if (string.IsNullOrWhiteSpace(said))
        {
            return (network.Unit.Esri(), network.Unit.Metres());
        }

        string word = said.Trim().Trim('"');
        const double Survey = 1200.0 / 3937;
        double? metres = word.ToUpperInvariant() switch
        {
            "ESRIINCHES" or "ESRIINTINCHES" => 0.0254,
            "ESRIUSSURVEYINCHES" or "ESRISURVEYINCHES" => Survey / 12,
            "ESRIINTFEET" => 0.3048,
            "ESRIINTYARDS" => 0.9144,
            "ESRIUSSURVEYYARDS" or "ESRISURVEYYARDS" => Survey * 3,
            "ESRIINTMILES" or "ESRIMILE" => 1609.344,
            "ESRIUSSURVEYFEET" => Survey,
            "ESRIUSSURVEYMILES" => Survey * 5280,
            "ESRIINTNAUTICALMILES" or "ESRIUSNAUTICALMILES" or "ESRIUSSURVEYNAUTICALMILES" => 1852,
            "ESRIMILLIMETERS" => 0.001,
            "ESRICENTIMETERS" => 0.01,
            "ESRIDECIMETERS" => 0.1,
            _ => LrsUnits.Read(word)?.Metres(),
        };

        // A degree is no length along a route, so an offset in degrees could only be a guess.
        return metres is { } m ? (word, m)
            : throw Not($"'{word}' is not a unit an offset along a route can be in. Units of length are, such as esriMeters, esriFeet or esriMiles.");
    }

    private static async Task<JsonNode> GeometryToReferentAsync(Call call, int layer)
    {
        LrsNetwork network = call.Network(layer);
        JsonElement[] locations = await LocationsAsync(call).ConfigureAwait(false);
        (string unit, double metres) = await OffsetUnitAsync(call, network, "outOffsetUnit", "offsetUnit").ConfigureAwait(false);
        string choice = (await call.AskedAsync("referentSelectionType").ConfigureAwait(false) ?? "closest").Trim('"');
        bool before = choice.Equals("nearestUpstream", StringComparison.OrdinalIgnoreCase) ? true
            : choice.Equals("closest", StringComparison.OrdinalIgnoreCase) ? false : throw Not("'referentSelectionType' is closest or nearestUpstream.");
        string? named = (await call.AskedAsync("featureIdFieldName").ConfigureAwait(false))?.Trim('"');
        double reach = await call.NumberAsync("tolerance").ConfigureAwait(false) ?? 0;
        int srid = await AnswerSrAsync(call).ConfigureAwait(false);
        DateTimeOffset at = await ViewAsync(call).ConfigureAwait(false);
        IReadOnlyList<Point?> points = await PointsAsync(call, locations.Select(l => Member(l, "geometry"))).ConfigureAwait(false);
        LrsEditor editor = call.Systems.Open(call.Lrs);
        LrsQueries questions = new(editor);
        List<Geometry?> shapes = [];
        List<JsonObject> results = [];
        JsonArray answers = [];

        for (int i = 0; i < locations.Length; i++)
        {
            int referents = WholeOf(locations[i], "layerId") ?? throw Not("Each location needs the 'layerId' of the referents.");
            await FieldThereAsync(call, referents, named).ConfigureAwait(false);
            string? routeId = TextOf(locations[i], "routeId");
            (string Status, IReadOnlyList<OnRoute> Places) found;

            if (points[i] is { } point)
            {
                found = await questions.NearAsync(network, routeId, point.X, point.Y, reach, at, call.Cancellation).ConfigureAwait(false);
            }
            else
            {
                double measure = NumberOf(locations[i], "measure") ?? throw Not("A location is a 'geometry', or a 'routeId' and a 'measure'.");
                SheetRow? route = await editor.Sheet.RouteAsync(network, routeId ?? string.Empty, at, call.Cancellation).ConfigureAwait(false);
                RouteLine line = RouteLine.Of(route?.Shape);
                found = route is null ? ("esriLocatingCannotFindRoute", []) : LrsQueries.Wrong(line) is { } wrong ? (wrong, [])
                    : line.At(measure) is { } place ? (LrsQueries.Ok, [new OnRoute(route, line, place, 0)]) : (LrsQueries.Nowhere, []);
            }

            JsonArray here = [];

            foreach (OnRoute on in found.Places)
            {
                if (await questions.ReferentAsync(referents, on, before, reach, at, call.Cancellation).ConfigureAwait(false) is not { } nearest)
                {
                    continue;
                }

                JsonObject said = new()
                {
                    ["objectId"] = nearest.Row.ObjectId, ["featureId"] = named is null ? nearest.Row.ObjectId : Said(nearest.Row[named.ToLowerInvariant()] ?? nearest.Row[named]),
                    ["offset"] = Math.Round((on.At.M - nearest.At.M) * network.Unit.Metres() / metres, 6), ["routeId"] = on.Id, ["distance"] = Math.Round(on.Offset, 6),
                    ["geometryType"] = "esriGeometryPoint",
                };
                shapes.Add(nearest.Row.Shape);
                results.Add(said);
                here.Add((JsonNode)said);
            }

            answers.Add((JsonNode)new JsonObject { ["status"] = found.Places.Count > 0 && here.Count == 0 ? LrsQueries.Nowhere : found.Status, ["results"] = here });
        }

        JsonNode?[] drawn = await DrawnAsync(call, shapes, srid, GeometryOrdinates.Z).ConfigureAwait(false);

        for (int i = 0; i < results.Count; i++)
        {
            results[i]["geometry"] = drawn[i];
        }

        return new JsonObject
        {
            ["offsetUnit"] = unit, ["distanceUnit"] = MapUnit(call), ["spatialReference"] = Reference(srid), ["locations"] = answers,
        };
    }

    /// <summary>The unit of the layers' coordinates, as near as ArcGIS has a word for it.</summary>
    private static string MapUnit(Call call) => Enum.GetValues<LrsUnit>().Where(u => Math.Abs(u.Metres() - call.Definition.MetresPerUnit) < 1e-9 * u.Metres())
        .Select(u => u.Esri()).FirstOrDefault() ?? "esriMeters";

    private static async Task<LayerDescription> FieldThereAsync(Call call, int layerId, params string?[] fields)
    {
        PublishedLayer layer = call.Service.LayerOrTable(layerId) ?? throw Not($"There is no layer {layerId} in this service.");
        (_, LayerDescription described) = await call.Context.RequestServices.GetRequiredService<ServiceContexts>().GetAsync(layer, call.Cancellation).ConfigureAwait(false);

        foreach (string field in fields.OfType<string>())
        {
            if (Named(described, field) is null)
            {
                throw Not($"Layer {layerId} ({layer.DisplayName}) has no field '{field}'.");
            }
        }

        return described;
    }

    private static async Task<JsonNode> ReferentToGeometryAsync(Call call, int layer)
    {
        LrsNetwork network = call.Network(layer);
        JsonElement[] locations = await LocationsAsync(call).ConfigureAwait(false);
        (_, double metres) = await OffsetUnitAsync(call, network, "offsetUnit").ConfigureAwait(false);
        double scale = metres / network.Unit.Metres(), reach = await call.NumberAsync("tolerance").ConfigureAwait(false) ?? 0;
        int srid = await AnswerSrAsync(call).ConfigureAwait(false);
        DateTimeOffset at = await ViewAsync(call).ConfigureAwait(false);
        IReadOnlyList<Point?> begins = await PointsAsync(call, locations.Select(l => Member(l, "geometry") ?? Member(l, "fromGeometry"))).ConfigureAwait(false);
        IReadOnlyList<Point?> ends = await PointsAsync(call, locations.Select(l => Member(l, "toGeometry"))).ConfigureAwait(false);
        LrsEditor editor = call.Systems.Open(call.Lrs);
        LrsQueries questions = new(editor);
        List<Geometry?> shapes = [];
        List<JsonObject> results = [];
        JsonArray answers = [];

        // The routes a referent is on: an event says its own, anything else is on the ones it lies on.
        async Task<(string Status, IReadOnlyList<(SheetRow Route, double Measure)> On)> StandsAsync(JsonElement location, Point? sent, string id)
        {
            if (sent is null)
            {
                int on = WholeOf(location, "layerId") ?? throw Not("A location is a 'geometry', or a 'layerId' and an 'objectId'.");
                int objectId = WholeOf(location, id) ?? WholeOf(location, "objectId") ?? throw Not($"A location with a 'layerId' needs '{id}'.");
                await FieldThereAsync(call, on).ConfigureAwait(false);

                if ((await editor.Sheet.ReadAsync(new LrsAsk(on, ObjectIds: [objectId]), call.Cancellation).ConfigureAwait(false)) is not [{ } referent, ..])
                {
                    return (LrsQueries.Nowhere, []);
                }

                if (call.Definition.EventsOf(on) is { } events && events.NetworkId == network.Id && LrsEditor.SpanOf(events, referent) is { } span)
                {
                    return await editor.Sheet.RouteAsync(network, span.RouteId, at, call.Cancellation).ConfigureAwait(false) is { } own
                        ? (LrsQueries.Ok, [(own, span.From)]) : ("esriLocatingCannotFindRoute", []);
                }

                sent = referent.Shape as Point ?? throw Not($"Feature {objectId} of layer {on} is no point, so nothing is measured from it.");
            }

            (string status, IReadOnlyList<OnRoute> places) = await questions.NearAsync(network, null, sent.X, sent.Y, reach, at, call.Cancellation).ConfigureAwait(false);
            return (status, [.. places.Select(p => (p.Route, p.At.M))]);
        }

        for (int i = 0; i < locations.Length; i++)
        {
            JsonElement location = locations[i];
            double? offset = NumberOf(location, "offset"), from = NumberOf(location, "fromOffset"), to = NumberOf(location, "toOffset");

            if (offset is null && (from is null || to is null))
            {
                throw Not("Each location needs 'offset', or 'fromOffset' and 'toOffset'.");
            }

            (string status, IReadOnlyList<(SheetRow Route, double Measure)> first) = await StandsAsync(location, begins[i], "fromObjectId").ConfigureAwait(false);
            bool apart = offset is null && (ends[i] is not null || Member(location, "toObjectId") is not null);
            IReadOnlyList<(SheetRow Route, double Measure)> last = apart ? (await StandsAsync(location, ends[i], "toObjectId").ConfigureAwait(false)).On : first;
            JsonArray here = [];

            foreach ((SheetRow route, double measure) in first)
            {
                string id = route.Text(LrsField.RouteId) ?? string.Empty;
                (SheetRow Route, double Measure)? other = !apart ? (route, measure)
                    : last.Where(l => l.Route == route || (network.SupportsLines && l.Route.Text(LrsField.LineId) is { } line && line == route.Text(LrsField.LineId)))
                        .OrderBy(l => l.Route == route ? 0 : 1).Select(l => ((SheetRow, double)?)l).FirstOrDefault();

                if (other is not { } end)
                {
                    continue;
                }

                string toId = end.Route.Text(LrsField.RouteId) ?? string.Empty;
                RouteAsk ask = offset is { } o ? new RouteAsk(id, Measure: measure + (o * scale))
                    : new RouteAsk(id, toId == id ? null : toId, From: measure + (from!.Value * scale), To: end.Measure + (to!.Value * scale));
                Located place = await questions.ToShapeAsync(network, ask, at, call.Cancellation).ConfigureAwait(false);

                if (place.Shape is null)
                {
                    status = place.Status;
                    continue;
                }

                JsonObject said = new() { ["routeId"] = id, ["measure"] = Rounded(ask.Measure ?? ask.From!.Value, network) };

                if (ask.To is { } until)
                {
                    if (ask.ToRouteId is not null)
                    {
                        said["toRouteId"] = toId;
                    }

                    said["toMeasure"] = Rounded(until, network);
                }

                said["geometryType"] = KindOf(place.Shape);
                status = first.Count > 1 ? status : place.Status;
                shapes.Add(place.Shape);
                results.Add(said);
                here.Add((JsonNode)said);
            }

            answers.Add((JsonNode)new JsonObject
            {
                ["status"] = here.Count == 0 && status is (LrsQueries.Ok or LrsQueries.Several) ? LrsQueries.Nowhere : status, ["results"] = here,
            });
        }

        JsonNode?[] drawn = await DrawnAsync(call, shapes, srid, GeometryOrdinates.Z | GeometryOrdinates.M).ConfigureAwait(false);

        for (int i = 0; i < results.Count; i++)
        {
            results[i]["geometry"] = drawn[i];
        }

        return new JsonObject { ["unitsOfMeasure"] = network.Unit.Esri(), ["spatialReference"] = Reference(srid), ["locations"] = answers };
    }

    // ------------------------------------------------------------------------------------------------ other networks, shared ground

    /// <summary>Layers named in a list, as JSON or with commas between.</summary>
    private static async Task<int[]> LayerListAsync(Call call, string name)
    {
        string said = (await call.NeededAsync(name).ConfigureAwait(false)).Trim().TrimStart('[').TrimEnd(']');
        List<int> ids = [];

        foreach (string one in said.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
        {
            ids.Add(int.TryParse(one.Trim('"'), NumberStyles.None, CultureInfo.InvariantCulture, out int id) ? id : throw Not($"'{name}' is a list of layer numbers."));
        }

        return ids.Count > 0 ? [.. ids.Distinct()] : throw new ExtensionCallException(400, Missing, $"'{name}' is required: a list of layer numbers.");
    }

    private static async Task<JsonNode> TranslateAsync(Call call, int layer)
    {
        LrsNetwork network = call.Network(layer);
        JsonElement[] locations = await LocationsAsync(call).ConfigureAwait(false);
        LrsNetwork[] targets = [.. (await LayerListAsync(call, "targetNetworkLayerIds").ConfigureAwait(false)).Select(call.Network)];
        DateTimeOffset at = await ViewAsync(call).ConfigureAwait(false);
        LrsEditor editor = call.Systems.Open(call.Lrs);
        LrsQueries questions = new(editor);
        JsonArray answers = [];

        foreach (JsonElement location in locations)
        {
            RouteAsk ask = AskOf(location);

            if (ask is { Measure: null, From: null, To: null } && await editor.Sheet.RouteAsync(network, ask.RouteId ?? string.Empty, at, call.Cancellation).ConfigureAwait(false) is { } whole
                && RouteLine.Of(whole.Shape).Range is { } range)
            {
                ask = ask with
                {
                    From = range.From,
                    To = ask.ToRouteId is { } end && await editor.Sheet.RouteAsync(network, end, at, call.Cancellation).ConfigureAwait(false) is { } last
                        ? RouteLine.Of(last.Shape).Range?.To ?? range.To : range.To,
                };
            }

            (IReadOnlyList<Translated> there, IReadOnlyList<LrsNetwork> partly) = await questions.TranslateAsync(network, ask, targets, at, call.Cancellation).ConfigureAwait(false);
            JsonObject said = Asked(ask);

            if (partly.Count > 0)
            {
                said["networkLayerIdsWithoutFullCoverage"] = new JsonArray([.. partly.Select(p => (JsonNode)p.LayerId)]);
            }

            said["translatedLocations"] = new JsonArray([.. there.Select(t =>
            {
                JsonObject one = new() { ["networkLayerId"] = t.Network.LayerId, ["routeId"] = t.RouteId };

                if (ask.Measure is not null)
                {
                    one["measure"] = Rounded(t.From, t.Network);
                }
                else
                {
                    one["fromMeasure"] = Rounded(t.From, t.Network);
                    one["toMeasure"] = Rounded(t.To, t.Network);
                }

                return (JsonNode)one;
            })]);
            answers.Add((JsonNode)said);
        }

        return new JsonObject { ["locations"] = answers };
    }

    private static JsonObject Asked(RouteAsk ask)
    {
        JsonObject said = new() { ["routeId"] = ask.RouteId };

        foreach ((string name, JsonNode? value) in new (string, JsonNode?)[]
                 {
                     ("toRouteId", ask.ToRouteId), ("measure", ask.Measure), ("fromMeasure", ask.From), ("toMeasure", ask.To),
                 })
        {
            if (value is not null)
            {
                said[name] = value;
            }
        }

        return said;
    }

    private static async Task<JsonNode> ConcurrenciesAsync(Call call, int layer)
    {
        LrsNetwork network = call.Network(layer);

        if (network.SupportsLines)
        {
            throw Not($"{network.Name} is a network of lines. Concurrent routes are looked for in networks without lines.");
        }

        RouteAsk[] asks = [.. (await LocationsAsync(call).ConfigureAwait(false)).Select(AskOf)];
        DateTimeOffset? view = await call.MomentAsync("temporalViewDate").ConfigureAwait(false), from = await call.MomentAsync("fromDate").ConfigureAwait(false),
            to = await call.MomentAsync("toDate").ConfigureAwait(false);

        if (view is not null && (from is not null || to is not null))
        {
            throw Not("'temporalViewDate' is one moment, and 'fromDate' and 'toDate' are a time. Send one or the other.");
        }

        if (from is null && to is null)
        {
            from = to = view ?? call.Now;
        }

        LrsQueries questions = new(call.Systems.Open(call.Lrs));
        JsonArray answers = [];

        foreach (RouteAsk ask in asks)
        {
            (Stretch range, IReadOnlyList<Concurrent> shared) = await questions.ConcurrentAsync(network, ask, from, to, call.Cancellation).ConfigureAwait(false);
            answers.Add((JsonNode)new JsonObject
            {
                ["routeId"] = ask.RouteId, ["fromMeasure"] = Finite(range.From), ["toMeasure"] = Finite(range.To),
                ["concurrencies"] = new JsonArray([.. shared.Select(s =>
                {
                    JsonObject one = new()
                    {
                        ["routeId"] = s.Route.Text(LrsField.RouteId), ["fromMeasure"] = Finite(s.From), ["toMeasure"] = Finite(s.To), ["fromDate"] = Said(s.Begins),
                        ["toDate"] = Said(s.Ends), ["sectionId"] = s.Section, ["isDominant"] = s.IsDominant,
                    };

                    if (s.Wrong is not null)
                    {
                        one["dominanceError"] = s.Wrong;
                    }

                    return (JsonNode)one;
                })]),
            });
        }

        return new JsonObject { ["locations"] = answers };

        JsonNode? Finite(double value) => double.IsFinite(value) ? Rounded(value, network) : null;
    }

    // ------------------------------------------------------------------------------------------------ what is wrong with the events

    private static async Task<string[]> TextsAsync(Call call, string name)
    {
        if (await call.JsonAsync(name).ConfigureAwait(false) is not { } sent)
        {
            return [];
        }

        return sent.ValueKind == JsonValueKind.Array && sent.EnumerateArray().All(e => e.ValueKind is JsonValueKind.String or JsonValueKind.Number)
            ? [.. sent.EnumerateArray().Select(e => e.ValueKind == JsonValueKind.String ? e.GetString()! : e.GetRawText())]
            : throw Not($"'{name}' is a list: [\"…\", \"…\"].");
    }

    private static async Task<JsonNode> CheckEventsAsync(Call call, int layer)
    {
        LrsNetwork network = call.Network(layer);
        LrsEvent[] checkedOnes = [.. (await LayerListAsync(call, "eventLayerIds").ConfigureAwait(false)).Select(call.Events)];
        LrsEvent? other = checkedOnes.FirstOrDefault(e => e.NetworkId != network.Id);

        if (other is not null)
        {
            throw Not($"The events of layer {other.LayerId} ({other.Name}) are measured on another network than {network.Name}.");
        }

        string[] routeIds = await TextsAsync(call, "routeIds").ConfigureAwait(false), lineIds = await TextsAsync(call, "lineIds").ConfigureAwait(false);
        List<RouteAsk> asks = await call.JsonAsync("locations").ConfigureAwait(false) is null && routeIds.Length + lineIds.Length > 0 ? []
            : [.. (await LocationsAsync(call).ConfigureAwait(false)).Select(AskOf)];
        bool gaps = await call.YesAsync("checkGaps").ConfigureAwait(false), overlaps = await call.YesAsync("checkOverlaps").ConfigureAwait(false),
            measures = await call.YesAsync("checkMeasuresNotOnRoute").ConfigureAwait(false), draws = await call.YesAsync("returnGeometry", otherwise: true).ConfigureAwait(false);
        double generalize = await call.NumberAsync("maxAllowableOffset").ConfigureAwait(false) ?? 0;
        DateTimeOffset at = await ViewAsync(call).ConfigureAwait(false);
        int srid = await AnswerSrAsync(call).ConfigureAwait(false);
        LrsEditor editor = call.Systems.Open(call.Lrs);
        LrsQueries questions = new(editor);
        asks.AddRange(routeIds.Select(r => new RouteAsk(r)));

        if (lineIds.Length > 0 && !network.SupportsLines)
        {
            throw Not($"{network.Name} has no lines, so 'lineIds' names nothing in it.");
        }

        foreach (string line in lineIds)
        {
            asks.AddRange((await editor.Sheet.LineAsync(network, line, call.Cancellation).ConfigureAwait(false)).Where(r => LrsSheet.Active(r, at))
                .Select(r => new RouteAsk(r.Text(LrsField.RouteId))));
        }

        List<EventFault> faults = [];

        foreach (RouteAsk ask in asks)
        {
            foreach (RouteAsk one in await RouteByRouteAsync(editor.Sheet, network, ask, at, call).ConfigureAwait(false))
            {
                foreach (LrsEvent events in checkedOnes)
                {
                    faults.AddRange((await questions.FaultsAsync(events, one, gaps, overlaps, measures, at, call.Cancellation).ConfigureAwait(false))
                        .Where(f => !faults.Any(g => g.Type == f.Type && g.Events == f.Events && g.EventId == f.EventId && g.Route == f.Route && g.From == f.From && g.To == f.To)));
                }
            }
        }

        JsonNode?[] drawn = draws ? await DrawnAsync(call, [.. faults.Select(f => f.Shape)], srid, GeometryOrdinates.None, generalize).ConfigureAwait(false) : [];
        return new JsonObject
        {
            ["spatialReference"] = Reference(srid),
            ["results"] = new JsonArray([.. faults.Select((f, i) =>
            {
                string? route = f.Route.Text(LrsField.RouteId), name = f.Route.Text(LrsField.RouteName);
                JsonObject one = new() { ["type"] = f.Type, ["layerId"] = f.Events.LayerId, ["routeId"] = route, ["routeName"] = name };

                if (f.Events.Spans)
                {
                    one["toRouteId"] = route;
                    one["toRouteName"] = name;
                    one["lineId"] = f.Route.Text(LrsField.LineId);
                    one["lineName"] = f.Route.Text(LrsField.LineName);
                }

                if (f.EventId is not null)
                {
                    one["eventId"] = f.EventId;
                }

                one["fromMeasure"] = Rounded(f.From, network);
                one["toMeasure"] = Rounded(f.To, network);

                if (draws)
                {
                    one["geometryType"] = f.Type == "MeasureNotOnRoute" ? "esriGeometryMultipoint" : "esriGeometryPolyline";
                    one["geometry"] = drawn[i];
                }

                return (JsonNode)one;
            })]),
        };
    }

    /// <summary>A stretch over several routes of a line, as one on each of them.</summary>
    private static async Task<IReadOnlyList<RouteAsk>> RouteByRouteAsync(LrsSheet sheet, LrsNetwork network, RouteAsk ask, DateTimeOffset at, Call call)
    {
        if (ask.ToRouteId is null || ask.ToRouteId.Equals(ask.RouteId, StringComparison.OrdinalIgnoreCase))
        {
            return [ask];
        }

        if (!network.SupportsLines)
        {
            throw Not($"{network.Name} has no lines, so nothing in it runs from one route to another.");
        }

        if (await sheet.RouteAsync(network, ask.RouteId ?? string.Empty, at, call.Cancellation).ConfigureAwait(false) is not { } first
            || await sheet.RouteAsync(network, ask.ToRouteId, at, call.Cancellation).ConfigureAwait(false) is not { } last
            || first.Text(LrsField.LineId) is not { } line || line != last.Text(LrsField.LineId))
        {
            throw Not($"Routes {ask.RouteId} and {ask.ToRouteId} are not on one line.");
        }

        (double a, double b) = (first.Number(LrsField.LineOrder) ?? 0, last.Number(LrsField.LineOrder) ?? 0);

        if (a > b)
        {
            (first, last, a, b) = (last, first, b, a);
            ask = ask with { From = ask.To, To = ask.From };
        }

        return [.. (await sheet.LineAsync(network, line, call.Cancellation).ConfigureAwait(false))
            .Where(r => LrsSheet.Active(r, at) && r.Number(LrsField.LineOrder) >= a && r.Number(LrsField.LineOrder) <= b)
            .Select(r => new RouteAsk(r.Text(LrsField.RouteId), From: r == first ? ask.From : null, To: r == last ? ask.To : null))];
    }

    // ------------------------------------------------------------------------------------------------ what lies along the routes

    /// <summary>A column of an overlay.</summary>
    private sealed record Column(string Name, string Type, string Alias, int? Length, FieldType Kept);

    /// <summary>The event layers cut against each other.</summary>
    private sealed record Overlay(bool IsLine, IReadOnlyList<Column> Columns, IReadOnlyList<(object?[] Values, Geometry? Shape)> Rows);

    private static async Task<Overlay> OverlayAsync(Call call, int layer)
    {
        LrsNetwork network = call.Network(layer);
        RouteAsk[] asks = [.. (await LocationsAsync(call).ConfigureAwait(false)).Select(AskOf)];
        bool line = asks.All(a => a.Measure is null);

        if (!line && asks.Any(a => a.Measure is null))
        {
            throw Not("The locations are all single measures or all stretches of routes, and not some of each.");
        }

        if (await call.AskedAsync("addressBlockSplitType").ConfigureAwait(false) is { } split && split.Trim('"') is not ("nearest" or "proportional"))
        {
            throw Not("'addressBlockSplitType' is nearest or proportional.");
        }

        List<Column> columns = [new("route_id", "esriFieldTypeString", "Route ID", 255, FieldType.Text), new("route_name", "esriFieldTypeString", "Route Name", 255, FieldType.Text)];

        if (network.SupportsLines)
        {
            columns.AddRange([new("line_id", "esriFieldTypeString", "Line ID", 255, FieldType.Text), new("line_name", "esriFieldTypeString", "Line Name", 255, FieldType.Text),
                new("line_order", "esriFieldTypeInteger", "Line Order", null, FieldType.Integer)]);
        }

        columns.AddRange(line ? [new("from_measure", "esriFieldTypeDouble", "From Measure", null, FieldType.Double), new("to_measure", "esriFieldTypeDouble", "To Measure", null, FieldType.Double)]
            : [new("measure", "esriFieldTypeDouble", "Measure", null, FieldType.Double)]);
        int own = columns.Count;
        List<int> layers = [];

        // How each column of a layer is read from what lies there.
        List<Func<Segment, object?>> reads = [];

        foreach (JsonElement one in await call.ListAsync("attributeSet").ConfigureAwait(false))
        {
            int id = WholeOf(one, "layerId") ?? throw Not("Each entry of 'attributeSet' needs a 'layerId'.");
            string[] fields = Member(one, "fields") is { ValueKind: JsonValueKind.Array } list ? [.. list.EnumerateArray().Select(f => f.GetString() ?? string.Empty)] : [];
            LayerDescription described = await FieldThereAsync(call, id, fields).ConfigureAwait(false);
            PublishedLayer from = call.Lrs.Layer(id);
            int place = layers.Count;
            layers.Add(id);
            LrsEvent? events = call.Definition.EventsOf(id);

            foreach (string name in fields.Where(f => !f.Equals(from.Definition.IntegerIdentityColumn, StringComparison.OrdinalIgnoreCase)
                         && !(events is not null && f.Equals(LrsField.RouteId, StringComparison.OrdinalIgnoreCase))))
            {
                FieldDescription field = Named(described, name) ?? throw Not($"'{from.DisplayName}' has no field called '{name}'.");
                columns.Add(new Column(Free(field.Name), FeatureServerMetadataWriter.FieldTypeOf(from.Definition, described, field), field.Label,
                    FeatureServerMetadataWriter.LengthOf(field), field.Type));
                reads.Add(s => s.Rows[place]?[field.Name]);
            }

            string key = from.Definition.IntegerIdentityColumn ?? "objectid";
            columns.Add(new Column(Free(key), "esriFieldTypeOID", key, null, FieldType.BigInteger));
            reads.Add(s => s.Rows[place]?.ObjectId);
            columns.Add(new Column(Free(LrsField.RouteId), "esriFieldTypeArray", "Route ID", null, FieldType.Text));
            reads.Add(s => s.Rows[place] is not { } row ? null
                : new[] { row.Text(LrsField.RouteId) ?? s.Route.Text(LrsField.RouteId), events is { Spans: true } ? row.Text(LrsField.ToRouteId) : null }.OfType<string>().Distinct().ToArray());
        }

        DateTimeOffset at = await ViewAsync(call).ConfigureAwait(false);
        LrsEditor editor = call.Systems.Open(call.Lrs);
        LrsQueries questions = new(editor);
        List<(object?[], Geometry?)> rows = [];

        foreach (RouteAsk ask in asks)
        {
            foreach (RouteAsk part in line ? await RouteByRouteAsync(editor.Sheet, network, ask, at, call).ConfigureAwait(false) : [ask])
            {
                foreach (Segment segment in (await questions.SegmentsAsync(network, part, layers, at, call.Cancellation).ConfigureAwait(false)).Where(s => !line || s.To > s.From))
                {
                    List<object?> values = [segment.Route.Text(LrsField.RouteId), segment.Route.Text(LrsField.RouteName)];

                    if (network.SupportsLines)
                    {
                        values.AddRange([segment.Route.Text(LrsField.LineId), segment.Route.Text(LrsField.LineName), (int?)segment.Route.Number(LrsField.LineOrder)]);
                    }

                    values.Add(Rounded(segment.From, network));

                    if (line)
                    {
                        values.Add(Rounded(segment.To, network));
                    }

                    values.AddRange(reads.Select(r => r(segment)));
                    RouteLine route = RouteLine.Of(segment.Route.Shape);
                    rows.Add(([.. values], line ? route.Between(segment.From, segment.To).ToShape() : route.At(segment.From) is { } there ? PointOf(there) : null));
                }
            }
        }

        return new Overlay(line, columns, rows);

        // Two layers may have a field of one name; the second is numbered.
        string Free(string name)
        {
            string free = name;

            for (int i = 1; columns.Skip(own).Concat(columns.Take(own)).Any(c => c.Name.Equals(free, StringComparison.OrdinalIgnoreCase)); i++)
            {
                free = $"{name}_{i.ToString(CultureInfo.InvariantCulture)}";
            }

            return free;
        }
    }

    private static async Task<JsonNode> QueryAttributeSetAsync(Call call, int layer)
    {
        Overlay found = await OverlayAsync(call, layer).ConfigureAwait(false);
        int srid = await SrOfAsync(call, "outSR").ConfigureAwait(false) ?? MapSrOf(call);
        JsonNode?[] drawn = await DrawnAsync(call, [.. found.Rows.Select(r => r.Shape)], srid, GeometryOrdinates.None).ConfigureAwait(false);
        return new JsonObject
        {
            ["displayFieldName"] = "route_id",
            ["fieldAliases"] = new JsonObject(found.Columns.Select(c => KeyValuePair.Create(c.Name, (JsonNode?)c.Alias))),
            ["fields"] = new JsonArray([.. found.Columns.Select(c =>
            {
                JsonObject field = new() { ["name"] = c.Name, ["type"] = c.Type, ["alias"] = c.Alias };

                if (c.Length is { } length)
                {
                    field["length"] = length;
                }

                return (JsonNode)field;
            })]),
            ["geometryType"] = found.IsLine ? "esriGeometryPolyline" : "esriGeometryPoint", ["spatialReference"] = Reference(srid),
            ["features"] = new JsonArray([.. found.Rows.Select((r, i) => (JsonNode)new JsonObject
            {
                ["geometry"] = drawn[i],
                ["attributes"] = new JsonObject(found.Columns.Select((c, k) => KeyValuePair.Create(c.Name, Said(r.Values[k])))),
            })]),
        };
    }

    // ------------------------------------------------------------------------------------------------ the lists

    private static async Task<JsonNode> QueryLookupTableAsync(Call call, int layer)
    {
        LrsNetwork network = call.Network(layer);
        string name = (await call.NeededAsync("fieldName").ConfigureAwait(false)).Trim('"');
        string prefix = (await call.AskedAsync("prefix").ConfigureAwait(false) ?? string.Empty).Trim('"');
        IReadOnlyDictionary<string, string> list = network.RouteIdFields.FirstOrDefault(f => f.Name.Equals(name, StringComparison.OrdinalIgnoreCase))?.Lookup
            ?? throw Not($"'{name}' is no field of {network.Name}'s route ids that has a list of values.");
        KeyValuePair<string, string>[] found = [.. list.Where(p => p.Value.StartsWith(prefix, StringComparison.OrdinalIgnoreCase)).OrderBy(p => p.Value, StringComparer.OrdinalIgnoreCase)];
        return new JsonObject
        {
            ["keys"] = new JsonArray([.. found.Select(p => (JsonNode)p.Key)]), ["values"] = new JsonArray([.. found.Select(p => (JsonNode)p.Value)]),
        };
    }

    private static async Task<JsonNode> QueryRouteAssociationsAsync(Call call, int layer)
    {
        if (layer != call.Definition.CenterlineLayerId)
        {
            throw Not($"Layer {layer} is not the centerline layer. That is {call.Definition.CenterlineLayerId}.");
        }

        string[] ids = await TextsAsync(call, "centerlineIds").ConfigureAwait(false);
        long[] objectIds = [.. (await TextsAsync(call, "centerlineObjectIds").ConfigureAwait(false))
            .Select(o => long.TryParse(o, NumberStyles.None, CultureInfo.InvariantCulture, out long n) ? n : throw Not("'centerlineObjectIds' is a list of object ids."))];

        if (ids.Length + objectIds.Length == 0)
        {
            throw new ExtensionCallException(400, Missing, "'centerlineIds' or 'centerlineObjectIds' is required.");
        }

        LrsEditor editor = call.Systems.Open(call.Lrs);
        LrsQueries questions = new(editor);
        List<SheetRow> lines = ids.Length == 0 ? [] : [.. await editor.Sheet.CenterlinesAsync(ids, call.Cancellation).ConfigureAwait(false)];
        lines.AddRange(objectIds.Length == 0 ? [] : await editor.Sheet.ReadAsync(new LrsAsk(layer, ObjectIds: objectIds), call.Cancellation).ConfigureAwait(false));
        JsonArray answers = [];

        foreach (SheetRow line in lines.DistinctBy(l => l.ObjectId))
        {
            answers.Add((JsonNode)new JsonObject
            {
                ["centerlineId"] = line.Text(LrsField.CenterlineId), ["centerlineObjectId"] = line.ObjectId,
                ["networks"] = new JsonArray([.. (await questions.RoutesOfAsync(line, call.Cancellation).ConfigureAwait(false)).GroupBy(r => r.Network).Select(n => (JsonNode)new JsonObject
                {
                    ["lrsNetworkId"] = n.Key.Id, ["networkLayerId"] = n.Key.LayerId, ["lrsNetworkName"] = n.Key.Name,
                    ["routes"] = new JsonArray([.. n.Select(r => (JsonNode)new JsonObject
                    {
                        ["routeId"] = r.Route.Text(LrsField.RouteId), ["lineId"] = r.Route.Text(LrsField.LineId) ?? string.Empty,
                        ["fromDate"] = Said(r.From), ["toDate"] = Said(r.To),
                    })]),
                })]),
            });
        }

        return new JsonObject { ["associations"] = answers };
    }
}
