using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Threading;
using System.Threading.Tasks;
using Graticula.Geometries;
using Graticula.Network;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.Primitives;

namespace Graticula.Host.Network;

/// <summary>A location sent to a solve: where, in the reference it was sent in, and its attributes.</summary>
/// <param name="X">Its x.</param>
/// <param name="Y">Its y.</param>
/// <param name="Attributes">Its attributes as sent.</param>
internal sealed record InputLocation(double X, double Y, JsonObject Attributes)
{
    /// <summary>Its position in WGS 84, once projected.</summary>
    public (double Lon, double Lat) LonLat { get; set; }

    /// <summary>Where it sits on the network, or null when it could not be placed.</summary>
    public NetworkLocation? Located { get; set; }

    /// <summary>An attribute's text, case-insensitively, or null.</summary>
    public string? Text(string name)
    {
        JsonNode? value = Attributes.FirstOrDefault(a => string.Equals(a.Key, name, StringComparison.OrdinalIgnoreCase)).Value;
        return value is JsonValue v ? (v.TryGetValue(out string? s) ? s : v.ToJsonString()) : null;
    }

    /// <summary>An attribute's number, case-insensitively, or null.</summary>
    public double? Number(string name)
    {
        JsonNode? value = Attributes.FirstOrDefault(a => string.Equals(a.Key, name, StringComparison.OrdinalIgnoreCase)).Value;

        return value switch
        {
            JsonValue v when v.TryGetValue(out double d) => d,
            JsonValue v when v.TryGetValue(out string? s) && double.TryParse(s, NumberStyles.Float, CultureInfo.InvariantCulture, out double p) => p,
            _ => null,
        };
    }
}

/// <summary>A cost attribute the network offers, by its ArcGIS name — ADR-322 §5.1.</summary>
/// <param name="Name">Its name: <c>Minutes</c>, <c>TravelTime</c>, <c>Kilometers</c> or <c>Miles</c>.</param>
/// <param name="Cost">The solver's cost it is measured in.</param>
/// <param name="PerUnit">How many of the solver's units one of it is (metres per kilometre, per mile; 1 for minutes).</param>
/// <param name="Units">ArcGIS's unit name.</param>
internal sealed record NaAttribute(string Name, NetworkCost Cost, double PerUnit, string Units)
{
    /// <summary>The attributes a network offers, in the order the layer lists them.</summary>
    public static IReadOnlyList<NaAttribute> Of(RoadNetwork network) => network.HasTime
        ? [Minutes, TravelTime, Kilometers, Miles]
        : [Kilometers, Miles];

    /// <summary>Travel time in minutes.</summary>
    public static readonly NaAttribute Minutes = new("Minutes", NetworkCost.Minutes, 1, "esriNAUMinutes");

    /// <summary>The same, by ArcGIS's default name (INFERRED a).</summary>
    public static readonly NaAttribute TravelTime = new("TravelTime", NetworkCost.Minutes, 1, "esriNAUMinutes");

    /// <summary>Length in kilometres.</summary>
    public static readonly NaAttribute Kilometers = new("Kilometers", NetworkCost.Meters, 1000, "esriNAUKilometers");

    /// <summary>Length in miles.</summary>
    public static readonly NaAttribute Miles = new("Miles", NetworkCost.Meters, 1609.344, "esriNAUMiles");

    /// <summary>A value in the solver's units, in this attribute's.</summary>
    public double From(double solverUnits) => solverUnits / PerUnit;

    /// <summary>A value in this attribute's units, in the solver's.</summary>
    public double To(double value) => value * PerUnit;
}

/// <summary>
/// A solve request's parameters, from the query and a posted form, with the readers every NAServer operation shares —
/// ADR-322 §5.4 and §5.6.
/// </summary>
internal sealed class NaParameters
{
    private readonly Dictionary<string, string> _values = new(StringComparer.OrdinalIgnoreCase);

    private NaParameters()
    {
    }

    /// <summary>Reads a request's parameters; a posted value wins over the query's.</summary>
    public static async Task<NaParameters> ReadAsync(HttpContext context, CancellationToken cancellation)
    {
        NaParameters read = new();

        foreach ((string key, StringValues value) in context.Request.Query)
        {
            read._values[key] = value.ToString();
        }

        if (context.Request.HasFormContentType)
        {
            IFormCollection form = await context.Request.ReadFormAsync(cancellation).ConfigureAwait(false);

            foreach ((string key, StringValues value) in form)
            {
                read._values[key] = value.ToString();
            }
        }

        return read;
    }

    /// <summary>A parameter's value, trimmed, or null when absent or empty.</summary>
    public string? this[string name] =>
        _values.TryGetValue(name, out string? value) && !string.IsNullOrWhiteSpace(value) ? value.Trim() : null;

    /// <summary>A boolean parameter, or its default when absent; null when it is not a boolean.</summary>
    public bool? Flag(string name, bool fallback) => this[name]?.ToLowerInvariant() switch
    {
        null => fallback,
        "true" => true,
        "false" => false,
        _ => null,
    };

    /// <summary>A number, or null when absent; NaN when it is not one.</summary>
    public double? Number(string name) =>
        this[name] is not { } text ? null
        : double.TryParse(text, NumberStyles.Float, CultureInfo.InvariantCulture, out double v) && double.IsFinite(v) ? v : double.NaN;

    /// <summary>
    /// The first parameter whose value asks for something this server does not do — ADR-322 §5.6 — or null. The value
    /// that means what this server does anyway is accepted.
    /// </summary>
    /// <param name="operation"><c>route</c>, <c>serviceArea</c> or <c>closestFacility</c>.</param>
    /// <param name="shapeBarriers">Whether line and area barriers are read — this server's own network reads them
    /// (amended 2026-12-24); the routing engine's endpoints do not.</param>
    /// <returns>The refusal, naming the parameter, or null.</returns>
    public string? Refusal(string operation, bool shapeBarriers = false)
    {
        static bool Empty(string? v) => v is null || v is "[]" or "{}" or "null" || v.Equals("none", StringComparison.OrdinalIgnoreCase);
        static bool NoFeatures(string? v)
        {
            if (Empty(v))
            {
                return true;
            }

            try
            {
                return JsonNode.Parse(v!) is JsonObject o && o["url"] is null && o["type"] is null
                    && (o["features"] as JsonArray ?? []).Count == 0;
            }
            catch (JsonException)
            {
                return false;
            }
        }

        bool Is(string name, params string[] allowed) =>
            this[name] is not { } v || allowed.Any(a => string.Equals(a, v, StringComparison.OrdinalIgnoreCase));

        (string Name, bool Ok, string Why)[] rules =
        [
            ("polylineBarriers", shapeBarriers || NoFeatures(this["polylineBarriers"]), "line barriers are not supported; send point barriers in 'barriers'"),
            ("polygonBarriers", shapeBarriers || NoFeatures(this["polygonBarriers"]), "polygon barriers are not supported; send point barriers in 'barriers'"),
            ("restrictionAttributeNames", Empty(this["restrictionAttributeNames"]), "this network has no restrictions; send none or leave it out"),
            ("attributeParameterValues", Empty(this["attributeParameterValues"]), "this network has no attribute parameters"),
            // useHierarchy=true is not refused: a network without a hierarchy is solved exactly either way, and the ArcGIS API
            // for Python sends true by default (found by its probe, 2026-12-08; ADR-322 §5.9 (m), INFERRED).
            ("useHierarchy", Flag("useHierarchy", false) is not null, "send true or false"),
            ("restrictUTurns", Is("restrictUTurns", "esriNFSBAllowBacktrack"), "U-turn policies are not modelled; every junction allows backtracking (esriNFSBAllowBacktrack)"),
            ("returnTraversedEdges", Is("returnTraversedEdges", "false"), "traversed edges are not returned"),
            ("returnTraversedJunctions", Is("returnTraversedJunctions", "false"), "traversed junctions are not returned"),
            ("returnTraversedTurns", Is("returnTraversedTurns", "false"), "this network has no turns"),
            ("locateSettings", Empty(this["locateSettings"]), "locate settings are not supported; a location is placed on the nearest edge within 5,000 m"),
            ("overrides", Empty(this["overrides"]), "overrides are not supported"),
            ("returnEmptyResults", Is("returnEmptyResults", "false"), "a failed solve answers with an error"),
            ("outputGeometryPrecision", this["outputGeometryPrecision"] is null || Number("outputGeometryPrecision") == 0, "output geometries are not generalised; send 0 or leave it out"),
            ("directionsOutputType", !Is("directionsOutputType", "esriDOTFeatureSets") || this["directionsOutputType"] is null, "directions are returned in the standard form; esriDOTFeatureSets is not supported"),
            ("directionsStyleName", Is("directionsStyleName", "NA Desktop", "NA Navigation", "NA Campus"), "the styles are NA Desktop, NA Navigation and NA Campus"),
            ("directionsLengthUnits", this["directionsLengthUnits"] is null || NetworkDirections.Convert(1, this["directionsLengthUnits"]!) is not null, "the units are esriNAUMeters, esriNAUKilometers, esriNAUMiles, esriNAUFeet, esriNAUYards and esriNAUNauticalMiles"),
            ("outputLines", !Is("outputLines", "esriNAOutputLineTrueShapeWithMeasure") || this["outputLines"] is null, "lines are returned without measures; send esriNAOutputLineTrueShape"),
            ("useTimeWindows", Is("useTimeWindows", "false"), "time windows are not supported"),
        ];

        foreach ((string name, bool ok, string why) in rules)
        {
            if (!ok)
            {
                return $"'{name}' is not supported here: {why}.";
            }
        }

        if (operation == "route")
        {
            if (!Is("findBestSequence", "false"))
            {
                return "'findBestSequence' is not supported here: stops are visited in the order sent (ADR-322 §5.4).";
            }
        }
        else
        {
            if (this["timeOfDay"] is not null)
            {
                return "'timeOfDay' is not supported here: this network has no time-dependent costs.";
            }

            if (!Is("timeOfDayUsage", "esriNATimeOfDayUseAsStartTime"))
            {
                return "'timeOfDayUsage' is not supported here: this network has no time-dependent costs.";
            }
        }

        if (operation == "serviceArea")
        {
            (string Name, bool Ok, string Why)[] area =
            [
                // false asks that facilities' polygons not overlap, which only means something with two or more of them; the
                // Maps SDK sends false by default, and a single facility's answer is the same either way (found by its probe).
                ("overlapPolygons", Is("overlapPolygons", "true") || FeatureCount("facilities") <= 1, "polygons of different facilities may overlap; send true or leave it out"),
                ("mergeSimilarPolygonRanges", Is("mergeSimilarPolygonRanges", "false"), "polygons are not merged across facilities"),
                ("trimOuterPolygons", this["trimOuterPolygons"] is null || Flag("trimOuterPolygons", true) is not null, "send true or false"),
                ("trimOuterPolygon", this["trimOuterPolygon"] is null || Flag("trimOuterPolygon", true) is not null, "send true or false"),
                ("splitLinesAtBreaks", Is("splitLinesAtBreaks", "false"), "lines are returned whole with their cumulative costs"),
                ("overlapLines", Is("overlapLines", "true") || FeatureCount("facilities") <= 1, "lines of different facilities may overlap"),
                ("excludeSourcesFromPolygons", Empty(this["excludeSourcesFromPolygons"]), "this network has one source"),
            ];

            foreach ((string name, bool ok, string why) in area)
            {
                if (!ok)
                {
                    return $"'{name}' is not supported here: {why}.";
                }
            }
        }

        return null;
    }

    /// <summary>How many features a feature-set parameter carries; 0 when it is missing or not a feature set.</summary>
    public int FeatureCount(string parameter)
    {
        try
        {
            return this[parameter] is { } v && JsonNode.Parse(v) is JsonObject o && o["features"] is JsonArray a ? a.Count : 0;
        }
        catch (JsonException)
        {
            return 0;
        }
    }

    /// <summary>
    /// Whether polygons were asked for untrimmed: <c>trimOuterPolygons</c> is the REST name, <c>trimOuterPolygon</c> the
    /// layer resource's and the Maps SDK's. Either false is answered with trimmed polygons and a warning (ADR-322 §5.9 (l)).
    /// </summary>
    public bool UntrimmedAsked => Flag("trimOuterPolygons", true) == false || Flag("trimOuterPolygon", true) == false;

    /// <summary>
    /// The impedance asked for — <c>impedanceAttributeName</c>, or a <c>travelMode</c>'s — or the layer's default; or why
    /// it cannot be used.
    /// </summary>
    public string? Impedance(RoadNetwork network, out NaAttribute impedance)
    {
        IReadOnlyList<NaAttribute> offered = NaAttribute.Of(network);
        impedance = offered[0];
        string? name = this["impedanceAttributeName"];

        if (this["travelMode"] is { } mode && !Empty(mode))
        {
            try
            {
                if (JsonNode.Parse(mode) is not JsonObject travel)
                {
                    return "'travelMode' must be a travel mode object.";
                }

                if ((travel["restrictionAttributeNames"] as JsonArray ?? []).Count > 0)
                {
                    return "'travelMode' names restrictions, and this network has none.";
                }

                if (travel["useHierarchy"] is JsonValue h && h.TryGetValue(out bool hierarchy) && hierarchy)
                {
                    return "'travelMode' asks for a hierarchy, and this network has none.";
                }

                name = travel["impedanceAttributeName"]?.GetValue<string>() ?? name;
            }
            catch (Exception e) when (e is JsonException or InvalidOperationException or FormatException)
            {
                return "'travelMode' must be a travel mode object.";
            }
        }

        if (name is null)
        {
            return null;
        }

        NaAttribute? found = offered.FirstOrDefault(a => string.Equals(a.Name, name, StringComparison.OrdinalIgnoreCase));

        if (found is null)
        {
            return $"'impedanceAttributeName' '{name}' is not a cost of this network; it has {string.Join(", ", offered.Select(a => a.Name))}.";
        }

        impedance = found;
        return null;

        static bool Empty(string v) => v is "{}" or "null";
    }

    /// <summary>The accumulated attributes asked for, checked; all of the network's by default.</summary>
    public string? Accumulate(RoadNetwork network, out IReadOnlyList<NaAttribute> attributes)
    {
        IReadOnlyList<NaAttribute> offered = NaAttribute.Of(network);
        attributes = offered;

        if (this["accumulateAttributeNames"] is not { } text || text.Equals("none", StringComparison.OrdinalIgnoreCase))
        {
            return null;
        }

        List<NaAttribute> chosen = [];

        foreach (string name in text.Trim('[', ']').Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
        {
            string bare = name.Trim('"');
            NaAttribute? found = offered.FirstOrDefault(a => string.Equals(a.Name, bare, StringComparison.OrdinalIgnoreCase));

            if (found is null)
            {
                return $"'accumulateAttributeNames' names '{bare}', which is not a cost of this network; it has {string.Join(", ", offered.Select(a => a.Name))}.";
            }

            chosen.Add(found);
        }

        // The impedance and every attribute asked for; the totals are cheap, so all of the network's are written.
        attributes = offered;
        return null;
    }

    /// <summary>
    /// Line or area barriers sent as a feature set — <c>polylineBarriers</c> with <c>paths</c>, <c>polygonBarriers</c>
    /// with <c>rings</c> — each feature's parts and its attributes (amended 2026-12-24).
    /// </summary>
    /// <param name="raw">The parameter's text.</param>
    /// <param name="parameter">Its name, for the refusal.</param>
    /// <param name="rings">True for areas.</param>
    /// <param name="shapes">Each feature's parts, x then y, and its attributes.</param>
    /// <param name="wkid">The spatial reference they are in.</param>
    /// <returns>A refusal, or null.</returns>
    public static string? TryShapes(string? raw, string parameter, bool rings, out List<(List<List<(double X, double Y)>> Parts, JsonObject Attributes)> shapes, out int wkid)
    {
        shapes = [];
        wkid = 4326;

        if (string.IsNullOrWhiteSpace(raw) || raw.Trim() is "[]" or "{}" or "null")
        {
            return null;
        }

        JsonNode? node;

        try
        {
            node = JsonNode.Parse(raw);
        }
        catch (JsonException)
        {
            return $"'{parameter}' is not JSON.";
        }

        if (node is JsonObject o && (o["url"] is not null || o["type"] is not null))
        {
            return $"'{parameter}' given by url or as a layer is not supported here; send its features.";
        }

        JsonArray features = node switch
        {
            JsonObject set => set["features"] as JsonArray ?? [],
            JsonArray array => array,
            _ => [],
        };

        int? top = Reference((node as JsonObject)?["spatialReference"]);
        string key = rings ? "rings" : "paths";

        foreach (JsonNode? item in features)
        {
            if (item is not JsonObject feature || feature["geometry"] is not JsonObject geometry || geometry[key] is not JsonArray parts)
            {
                return $"'{parameter}' must be a feature set of {(rings ? "polygons, each with rings" : "lines, each with paths")}.";
            }

            List<List<(double X, double Y)>> read = [];

            foreach (JsonNode? part in parts)
            {
                List<(double, double)> points = [];

                foreach (JsonNode? vertex in part as JsonArray ?? [])
                {
                    if (vertex is JsonArray xy && xy.Count >= 2 && xy[0] is JsonValue xv && xy[1] is JsonValue yv
                        && xv.TryGetValue(out double x) && yv.TryGetValue(out double y) && double.IsFinite(x) && double.IsFinite(y))
                    {
                        points.Add((x, y));
                    }
                    else
                    {
                        return $"'{parameter}' has a vertex that is not two numbers.";
                    }
                }

                if (points.Count >= 2)
                {
                    read.Add(points);
                }
            }

            top ??= Reference(geometry["spatialReference"]);
            shapes.Add((read, feature["attributes"] as JsonObject is { } a ? (JsonObject)a.DeepClone() : []));
        }

        wkid = top ?? 4326;
        return null;
    }

    /// <summary>
    /// Reads locations — the simple <c>x,y; x,y</c> form in WGS 84, or a feature set — or says why they cannot be read.
    /// </summary>
    public static string? TryLocations(string? raw, string parameter, bool required, out List<InputLocation> locations, out int wkid)
    {
        locations = [];
        wkid = 4326;

        if (string.IsNullOrWhiteSpace(raw))
        {
            return required ? $"'{parameter}' is required." : null;
        }

        string text = raw.Trim();

        if (!text.StartsWith('{') && !text.StartsWith('['))
        {
            foreach (string pair in text.Split(';', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
            {
                string[] parts = pair.Split(',', StringSplitOptions.TrimEntries);

                if (parts.Length < 2
                    || !double.TryParse(parts[0], NumberStyles.Float, CultureInfo.InvariantCulture, out double x)
                    || !double.TryParse(parts[1], NumberStyles.Float, CultureInfo.InvariantCulture, out double y)
                    || !double.IsFinite(x) || !double.IsFinite(y))
                {
                    return $"'{parameter}' must be x,y pairs separated by ';' in WGS 84, or a feature set; '{pair}' is not a pair.";
                }

                locations.Add(new InputLocation(x, y, []));
            }

            return null;
        }

        JsonNode? node;

        try
        {
            node = JsonNode.Parse(text);
        }
        catch (JsonException)
        {
            return $"'{parameter}' is not JSON.";
        }

        if (node is JsonObject o && (o["url"] is not null || o["type"] is not null))
        {
            return $"'{parameter}' given by url or as a layer is not supported here; send its features.";
        }

        JsonArray features = node switch
        {
            JsonObject set => set["features"] as JsonArray ?? [],
            JsonArray array => array,
            _ => [],
        };

        int? top = Reference((node as JsonObject)?["spatialReference"]);

        foreach (JsonNode? item in features)
        {
            if (item is not JsonObject feature || feature["geometry"] is not JsonObject geometry
                || geometry["x"] is not JsonValue xv || geometry["y"] is not JsonValue yv
                || !xv.TryGetValue(out double x) || !yv.TryGetValue(out double y) || !double.IsFinite(x) || !double.IsFinite(y))
            {
                return $"'{parameter}' must be a feature set of points, each with a geometry of x and y.";
            }

            top ??= Reference(geometry["spatialReference"]);
            locations.Add(new InputLocation(x, y, feature["attributes"] as JsonObject is { } a ? (JsonObject)a.DeepClone() : []));
        }

        wkid = top ?? 4326;

        return required && locations.Count == 0 ? $"'{parameter}' has no features." : null;
    }

    /// <summary>A spatial reference's code, from <c>latestWkid</c> or <c>wkid</c>, or null.</summary>
    public static int? Reference(JsonNode? node)
    {
        if (node is not JsonObject o)
        {
            return null;
        }

        foreach (string key in new[] { "latestWkid", "wkid" })
        {
            if (o[key] is JsonValue v && v.TryGetValue(out int code))
            {
                return code;
            }
        }

        return null;
    }

    /// <summary>The <c>outSR</c> asked for — a code or a reference object — or null; NaN-like -1 when it cannot be read.</summary>
    public int? OutSr()
    {
        if (this["outSR"] is not { } text)
        {
            return null;
        }

        if (int.TryParse(text, NumberStyles.Integer, CultureInfo.InvariantCulture, out int code))
        {
            return code;
        }

        try
        {
            return Reference(JsonNode.Parse(text)) ?? -1;
        }
        catch (JsonException)
        {
            return -1;
        }
    }

    /// <summary>ArcGIS's codes for Web Mercator, as the projector names it.</summary>
    public static int Canonical(int wkid) => wkid is 102100 or 102113 or 900913 ? 3857 : wkid;

    /// <summary>
    /// Projects positions between references in one call; null when the projector cannot.
    /// </summary>
    public static async Task<List<(double X, double Y)>?> ProjectPointsAsync(
        IProjector projector, IReadOnlyList<(double X, double Y)> points, int from, int to, CancellationToken cancellation)
    {
        if (Canonical(from) == Canonical(to) || points.Count == 0)
        {
            return [.. points];
        }

        try
        {
            (IReadOnlyList<Geometry> moved, _) = await projector.ProjectAsync(
                [.. points.Select(p => (Geometry)new Point(p.X, p.Y))], Canonical(from), Canonical(to), cancellation).ConfigureAwait(false);
            return [.. moved.Select(g => g is Point { IsEmpty: false } p ? (p.X, p.Y) : (double.NaN, double.NaN))];
        }
        catch (Exception e) when (e is not OperationCanceledException)
        {
            return null;
        }
    }

    /// <summary>Projects lines (paths or rings) between references in one call; null when the projector cannot.</summary>
    public static async Task<List<List<(double X, double Y)>>?> ProjectLinesAsync(
        IProjector projector, IReadOnlyList<IReadOnlyList<(double X, double Y)>> lines, int from, int to, CancellationToken cancellation)
    {
        if (Canonical(from) == Canonical(to) || lines.Count == 0)
        {
            return [.. lines.Select(l => l.ToList())];
        }

        List<Geometry> geometries = [];

        foreach (IReadOnlyList<(double X, double Y)> line in lines)
        {
            // A line of one point (a stop's zero-length manoeuvre) is doubled, as a line needs two.
            IReadOnlyList<(double X, double Y)> two = line.Count == 1 ? [line[0], line[0]] : line;
            double[] xy = new double[two.Count * 2];

            for (int i = 0; i < two.Count; i++)
            {
                xy[2 * i] = two[i].X;
                xy[(2 * i) + 1] = two[i].Y;
            }

            geometries.Add(two.Count == 0 ? LineString.Empty : new LineString(XySequence.Wrap(xy)));
        }

        try
        {
            (IReadOnlyList<Geometry> moved, _) = await projector.ProjectAsync(geometries, Canonical(from), Canonical(to), cancellation).ConfigureAwait(false);
            List<List<(double X, double Y)>> answer = [];

            for (int k = 0; k < moved.Count; k++)
            {
                List<(double X, double Y)> points = [];

                if (moved[k] is LineString l)
                {
                    for (int i = 0; i < l.Coordinates.Count; i++)
                    {
                        points.Add((l.Coordinates.X(i), l.Coordinates.Y(i)));
                    }
                }

                answer.Add(lines[k].Count == 1 && points.Count > 0 ? [points[0]] : points);
            }

            return answer;
        }
        catch (Exception e) when (e is not OperationCanceledException)
        {
            return null;
        }
    }

    /// <summary>A spatial reference as ArcGIS writes it.</summary>
    public static JsonObject ReferenceNode(int wkid) => Canonical(wkid) == 3857
        ? new JsonObject { ["wkid"] = 102100, ["latestWkid"] = 3857 }
        : new JsonObject { ["wkid"] = wkid, ["latestWkid"] = wkid };
}
