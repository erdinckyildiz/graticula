using System;
using System.Collections.Generic;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Threading;
using System.Threading.Tasks;
using Graticula.Network;

namespace Graticula.Host.Routing;

/// <summary>
/// <see cref="IRouteEngine"/> over a Valhalla the operator runs — ADR-323 §5.1 and §5.3. Read from Valhalla's public API
/// reference (https://valhalla.github.io/valhalla/api/turn-by-turn/api-reference/, …/api/isochrone/api-reference/ and
/// …/api/matrix/api-reference/): <c>/route</c>, <c>/isochrone</c> and <c>/sources_to_targets</c>, JSON in and out.
/// </summary>
/// <remarks>
/// <b>Valhalla's own words never reach a caller.</b> A refusal it gives for a request that has no answer — no path, a
/// location on no road — is <i>no solution</i>, which the NAServer says in ArcGIS's words; anything else is
/// <see cref="RouteEngineUnavailableException"/> with a sentence of ours. At most 2 MB of an answer is read, and a
/// redirect is not followed.
/// </remarks>
internal sealed class ValhallaRouteEngine : IRouteEngine, IDisposable
{
    /// <summary>The most of one answer read.</summary>
    public const int MaximumResponseBytes = 2 * 1024 * 1024;

    /// <summary>Valhalla's error codes that mean the request has no answer rather than that something broke.</summary>
    /// <remarks>
    /// 170–172: locations not found or too far apart for a road; 442–443: no path, no costing path; 171 is the commonest,
    /// a location with no edge near it. From the reference's list of error codes.
    /// </remarks>
    private static readonly HashSet<int> NoSolution = [170, 171, 172, 442, 443];

    private readonly HttpClient _http;
    private readonly RoutingSettings _settings;
    private readonly bool _shared;

    /// <summary>The costing asked for: the operator's, or what one question travels by (<see cref="With"/>).</summary>
    private readonly string _costing;

    /// <summary>Areas travel may not enter, each a closed ring of longitude and latitude.</summary>
    private readonly IReadOnlyList<IReadOnlyList<RoutePosition>> _areas;

    /// <summary>Creates the engine.</summary>
    /// <param name="settings">Where Valhalla is and how to ask it.</param>
    /// <param name="handler">A handler, for tests; a socket handler that follows no redirect otherwise.</param>
    public ValhallaRouteEngine(RoutingSettings settings, HttpMessageHandler? handler = null)
    {
        ArgumentNullException.ThrowIfNull(settings);

        _settings = settings;
        _costing = settings.Costing;
        _areas = [];
        _http = new HttpClient(handler ?? new SocketsHttpHandler { AllowAutoRedirect = false })
        {
            Timeout = settings.Timeout,
            MaxResponseContentBufferSize = MaximumResponseBytes,
        };
    }

    private ValhallaRouteEngine(ValhallaRouteEngine engine, string costing, IReadOnlyList<IReadOnlyList<RoutePosition>> areas)
    {
        _settings = engine._settings;
        _http = engine._http;
        _costing = costing;
        _areas = areas;
        _shared = true;
    }

    /// <summary>
    /// This engine, travelling by <paramref name="costing"/> and keeping out of <paramref name="areas"/> — what an
    /// analysis task asks (ADR-376 §5.6). It uses this engine's connection, which stays this engine's to close.
    /// </summary>
    /// <param name="costing">A Valhalla costing model, or null for the operator's.</param>
    /// <param name="areas">The areas, as Valhalla's <c>exclude_polygons</c>.</param>
    /// <returns>The engine to ask.</returns>
    public ValhallaRouteEngine With(string? costing, IReadOnlyList<IReadOnlyList<RoutePosition>> areas) =>
        new(this, costing ?? _settings.Costing, areas);

    /// <inheritdoc/>
    public void Dispose()
    {
        if (!_shared)
        {
            _http.Dispose();
        }
    }

    /// <summary>The most of an expansion read: every street within reach is many times a route's answer.</summary>
    private const int MaximumExpansionBytes = 64 * 1024 * 1024;

    /// <summary>
    /// The streets reached from (or, reversed, to) a position within a limit, with the cost where each begins and ends —
    /// Valhalla's <c>/expansion</c> (https://valhalla.github.io/valhalla/api/expansion/api-reference/): the edges its
    /// isochrone settles. An edge's cost at its start is its predecessor's at its end.
    /// </summary>
    /// <param name="origin">Where travel starts, or ends.</param>
    /// <param name="limit">Minutes, or metres.</param>
    /// <param name="metric">The limit's metric.</param>
    /// <param name="reverse">True for travel towards the position.</param>
    /// <param name="avoid">Positions travel may not pass.</param>
    /// <param name="cancellationToken">Cancellation.</param>
    /// <returns>Each street, or null when the position is on no road.</returns>
    public async Task<IReadOnlyList<(IReadOnlyList<RoutePosition> Line, double From, double To)>?> StreetsAsync(
        RoutePosition origin, double limit, RouteMetric metric, bool reverse, IReadOnlyList<RoutePosition> avoid, CancellationToken cancellationToken)
    {
        JsonObject request = Base(RouteMetric.Minutes, avoid);
        request["action"] = "isochrone";
        request["locations"] = Locations([origin], null);
        request["reverse"] = reverse;
        request["skip_opposites"] = true;
        request["contours"] = new JsonArray(metric == RouteMetric.Minutes
            ? new JsonObject { ["time"] = limit }
            : new JsonObject { ["distance"] = limit / 1000 });
        request["expansion_properties"] = new JsonArray("duration", "distance", "edge_id", "pred_edge_id");

        if (await AskAsync("expansion", request, cancellationToken, MaximumExpansionBytes).ConfigureAwait(false) is not { } answer)
        {
            return null;
        }

        List<(List<RoutePosition> Line, double Cost, long Before)> edges = [];
        Dictionary<long, double> settled = [];

        foreach (JsonObject feature in (answer["features"] as JsonArray ?? []).OfType<JsonObject>())
        {
            if (feature["geometry"]?["coordinates"] is not JsonArray line || feature["properties"] is not JsonObject said)
            {
                continue;
            }

            // Seconds and metres.
            double cost = metric == RouteMetric.Minutes ? Number(said["duration"]) / 60 : Number(said["distance"]);
            long id = Long(said["edge_id"]), before = Long(said["pred_edge_id"]);
            List<RoutePosition> points = [.. line.OfType<JsonArray>().Where(c => c.Count >= 2).Select(c => new RoutePosition(Number(c[0]), Number(c[1])))];

            if (points.Count < 2 || !double.IsFinite(cost))
            {
                continue;
            }

            settled[id] = settled.TryGetValue(id, out double held) ? Math.Min(held, cost) : cost;
            edges.Add((points, cost, before));
        }

        return [.. edges.Select(e => ((IReadOnlyList<RoutePosition>)e.Line, Math.Min(e.Cost, settled.GetValueOrDefault(e.Before, 0)), e.Cost))
            .Where(e => e.Item2 < limit)];
    }

    private static long Long(JsonNode? node) => node is JsonValue v && v.TryGetValue(out long n) ? n : -1;

    /// <inheritdoc/>
    public async Task<EngineRoute?> RouteAsync(
        IReadOnlyList<RoutePosition> stops, RouteMetric metric, IReadOnlyList<RoutePosition> avoid, string? language,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(stops);

        JsonObject request = Base(metric, avoid);
        request["locations"] = Locations(stops, "break");
        request["directions_options"] = new JsonObject
        {
            ["units"] = "kilometers",
            ["language"] = language is not null && language.StartsWith("tr", StringComparison.OrdinalIgnoreCase) ? "tr-TR" : "en-US",
        };

        if (await AskAsync("route", request, cancellationToken).ConfigureAwait(false) is not { } answer
            || answer["trip"] is not JsonObject trip)
        {
            return null;
        }

        List<RoutePosition> shape = [];
        List<EngineManeuver> maneuvers = [];

        foreach (JsonObject leg in (trip["legs"] as JsonArray ?? []).OfType<JsonObject>())
        {
            List<RoutePosition> legShape = DecodePolyline6(leg["shape"]?.GetValue<string>() ?? string.Empty);
            JsonObject[] steps = [.. (leg["maneuvers"] as JsonArray ?? []).OfType<JsonObject>()];

            for (int i = 0; i < steps.Length; i++)
            {
                int type = Int(steps[i]["type"]);
                bool between = maneuvers.Count > 0 && (type is 1 or 2 or 3);

                // A leg's departure after the first is the arrival at an intermediate stop, said once.
                if (between)
                {
                    continue;
                }

                // An arrival at an intermediate stop is kept: it is where the leg ends.
                int from = Math.Clamp(Int(steps[i]["begin_shape_index"]), 0, Math.Max(legShape.Count - 1, 0));
                int to = Math.Clamp(Int(steps[i]["end_shape_index"]), from, Math.Max(legShape.Count - 1, 0));
                List<RoutePosition> part = legShape.Count == 0 ? [] : legShape.GetRange(from, to - from + 1);
                maneuvers.Add(new EngineManeuver(
                    steps[i]["instruction"]?.GetValue<string>() ?? string.Empty,
                    ManeuverType(type),
                    Number(steps[i]["length"]) * 1000,
                    Number(steps[i]["time"]) / 60,
                    part));
            }

            shape.AddRange(shape.Count > 0 && legShape.Count > 0 ? legShape.Skip(1) : legShape);
        }

        JsonObject? summary = trip["summary"] as JsonObject;
        return new EngineRoute(Number(summary?["length"]) * 1000, Number(summary?["time"]) / 60, shape, maneuvers);
    }

    /// <inheritdoc/>
    public async Task<IReadOnlyList<EngineIsochrone>?> IsochronesAsync(
        RoutePosition origin, IReadOnlyList<double> breaks, RouteMetric metric, bool reverse, IReadOnlyList<RoutePosition> avoid,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(breaks);

        JsonObject request = Base(RouteMetric.Minutes, avoid);
        request["locations"] = Locations([origin], null);
        request["polygons"] = true;
        request["reverse"] = reverse;
        request["contours"] = new JsonArray([.. breaks.Select(b => (JsonNode)(metric == RouteMetric.Minutes
            ? new JsonObject { ["time"] = b }
            : new JsonObject { ["distance"] = b / 1000 }))]);

        if (await AskAsync("isochrone", request, cancellationToken).ConfigureAwait(false) is not { } answer)
        {
            return null;
        }

        List<EngineIsochrone> areas = [];

        foreach (JsonObject feature in (answer["features"] as JsonArray ?? []).OfType<JsonObject>())
        {
            if (feature["geometry"] is not JsonObject geometry || feature["properties"] is not JsonObject properties)
            {
                continue;
            }

            double contour = Number(properties["contour"]);
            double at = metric == RouteMetric.Minutes ? contour : contour * 1000;
            List<IReadOnlyList<RoutePosition>> rings = [];
            JsonArray polygons = geometry["type"]?.GetValue<string>() == "MultiPolygon"
                ? geometry["coordinates"] as JsonArray ?? []
                : [geometry["coordinates"]?.DeepClone()];

            foreach (JsonArray polygon in polygons.OfType<JsonArray>())
            {
                foreach (JsonArray ring in polygon.OfType<JsonArray>())
                {
                    rings.Add([.. ring.OfType<JsonArray>().Select(p => new RoutePosition(Number(p[0]), Number(p[1])))]);
                }
            }

            areas.Add(new EngineIsochrone(at, rings));
        }

        // Valhalla answers its contours largest first; ours go in the breaks' order.
        return [.. areas.OrderBy(a => a.Break)];
    }

    /// <inheritdoc/>
    public async Task<EngineCost[,]> MatrixAsync(
        IReadOnlyList<RoutePosition> sources, IReadOnlyList<RoutePosition> targets, RouteMetric metric,
        IReadOnlyList<RoutePosition> avoid, CancellationToken cancellationToken, bool shapes = false)
    {
        ArgumentNullException.ThrowIfNull(sources);
        ArgumentNullException.ThrowIfNull(targets);

        EngineCost[,] costs = new EngineCost[sources.Count, targets.Count];

        for (int s = 0; s < sources.Count; s++)
        {
            for (int t = 0; t < targets.Count; t++)
            {
                costs[s, t] = new EngineCost(double.NaN, double.NaN);
            }
        }

        JsonObject request = Base(metric, avoid);
        request["sources"] = Locations(sources, null);
        request["targets"] = Locations(targets, null);

        // D-512: the matrix reference documents `shape_format` ("the optional format for the path shape of each
        // connection"); measured on 3.9.3, each cell's `shape` is the same polyline6 as `/route`'s leg for that pair
        // (15 of 15). A release without it answers no `shape`, and the caller draws those pairs one by one.
        if (shapes)
        {
            request["shape_format"] = "polyline6";
        }

        if (await AskAsync("sources_to_targets", request, cancellationToken).ConfigureAwait(false) is not { } answer)
        {
            return costs;
        }

        // The verbose answer: one row per source, one cell per target. Some versions write the cells flat; both are read.
        IEnumerable<JsonObject> cells = (answer["sources_to_targets"] as JsonArray ?? [])
            .SelectMany(row => row is JsonArray inner ? inner.OfType<JsonObject>() : row is JsonObject one ? [one] : []);

        foreach (JsonObject cell in cells)
        {
            int s = Int(cell["from_index"]), t = Int(cell["to_index"]);

            if (s >= 0 && s < sources.Count && t >= 0 && t < targets.Count
                && cell["distance"] is JsonValue && cell["time"] is JsonValue)
            {
                costs[s, t] = new EngineCost(
                    Number(cell["distance"]) * 1000,
                    Number(cell["time"]) / 60,
                    shapes && cell["shape"] is JsonValue drawn && drawn.GetValue<string>() is { Length: > 0 } line ? DecodePolyline6(line) : null);
            }
        }

        return costs;
    }

    /// <summary>The ArcGIS manoeuvre type for one of Valhalla's, from the reference's table of maneuver types.</summary>
    /// <param name="type">Valhalla's number.</param>
    /// <returns>The <c>esriDMT…</c> name.</returns>
    public static string ManeuverType(int type) => type switch
    {
        1 or 2 or 3 => "esriDMTDepart",
        4 or 5 or 6 => "esriDMTStop",
        9 => "esriDMTBearRight",
        10 => "esriDMTTurnRight",
        11 => "esriDMTSharpRight",
        12 or 13 => "esriDMTUTurn",
        14 => "esriDMTSharpLeft",
        15 => "esriDMTTurnLeft",
        16 => "esriDMTBearLeft",
        17 => "esriDMTRampFront",
        18 => "esriDMTRampRight",
        19 => "esriDMTRampLeft",
        20 or 21 => "esriDMTHighwayExit",
        22 => "esriDMTForkCenter",
        23 => "esriDMTForkRight",
        24 => "esriDMTForkLeft",
        25 => "esriDMTHighwayMerge",
        26 or 27 => "esriDMTRoundabout",
        28 => "esriDMTFerry",
        29 => "esriDMTEndOfFerry",
        _ => "esriDMTStraight",
    };

    /// <summary>Decodes an encoded polyline at six decimal places, latitude first, as Valhalla writes its shapes.</summary>
    /// <param name="encoded">The encoded line.</param>
    /// <returns>Its positions.</returns>
    public static List<RoutePosition> DecodePolyline6(string encoded)
    {
        ArgumentNullException.ThrowIfNull(encoded);
        List<RoutePosition> points = [];
        int index = 0;
        long lat = 0, lon = 0;

        while (index < encoded.Length)
        {
            if (!Next(ref index, out long dLat) || !Next(ref index, out long dLon))
            {
                break;
            }

            lat += dLat;
            lon += dLon;
            points.Add(new RoutePosition(lon / 1e6, lat / 1e6));
        }

        return points;

        bool Next(ref int at, out long value)
        {
            long result = 0;
            int shift = 0;
            int b;

            do
            {
                if (at >= encoded.Length)
                {
                    value = 0;
                    return false;
                }

                b = encoded[at++] - 63;
                result |= (long)(b & 0x1f) << shift;
                shift += 5;
            }
            while (b >= 0x20);

            value = (result & 1) != 0 ? ~(result >> 1) : result >> 1;
            return true;
        }
    }

    private JsonObject Base(RouteMetric metric, IReadOnlyList<RoutePosition> avoid)
    {
        JsonObject request = new() { ["costing"] = _costing };

        if (_areas.Count > 0)
        {
            request["exclude_polygons"] = new JsonArray([.. _areas.Select(ring => (JsonNode)new JsonArray(
                [.. ring.Select(p => (JsonNode)new JsonArray(p.Lon, p.Lat))]))]);
        }

        // Valhalla's costing options have `shortest`, which minimises distance instead of time.
        if (metric == RouteMetric.Meters)
        {
            request["costing_options"] = new JsonObject { [_costing] = new JsonObject { ["shortest"] = true } };
        }

        if (avoid is { Count: > 0 })
        {
            request["exclude_locations"] = Locations(avoid, null);
        }

        return request;
    }

    private static JsonArray Locations(IEnumerable<RoutePosition> positions, string? type) =>
        new([.. positions.Select(p =>
        {
            JsonObject location = new() { ["lat"] = p.Lat, ["lon"] = p.Lon };

            if (type is not null)
            {
                location["type"] = type;
            }

            return (JsonNode)location;
        })]);

    /// <summary>Posts one request; the answer, or null when Valhalla said the request has no solution.</summary>
    private async Task<JsonObject?> AskAsync(string action, JsonObject request, CancellationToken cancellationToken, int most = MaximumResponseBytes)
    {
        HttpResponseMessage response;
        bool large = most > MaximumResponseBytes;

        try
        {
            using StringContent body = new(request.ToJsonString(), Encoding.UTF8, "application/json");
            using HttpRequestMessage asked = new(HttpMethod.Post, new Uri(_settings.ValhallaUrl, action)) { Content = body };
            response = await _http.SendAsync(
                asked, large ? HttpCompletionOption.ResponseHeadersRead : HttpCompletionOption.ResponseContentRead, cancellationToken).ConfigureAwait(false);
        }
        catch (Exception e) when (e is HttpRequestException or TaskCanceledException && !cancellationToken.IsCancellationRequested)
        {
            throw new RouteEngineUnavailableException(
                $"The routing engine did not answer {action} within {_settings.Timeout.TotalSeconds:0} s or could not be reached.", e);
        }

        using (response)
        {
            JsonObject? answer;

            try
            {
                answer = JsonNode.Parse(large
                    ? await ReadAtMostAsync(response.Content, most, cancellationToken).ConfigureAwait(false)
                    : await response.Content.ReadAsStringAsync(cancellationToken).ConfigureAwait(false)) as JsonObject;
            }
            catch (Exception e) when (e is JsonException or HttpRequestException or System.IO.IOException)
            {
                throw new RouteEngineUnavailableException($"The routing engine's answer to {action} could not be read.", e);
            }

            if (response.IsSuccessStatusCode && answer is not null)
            {
                return answer;
            }

            if (response.StatusCode == HttpStatusCode.BadRequest && answer is not null && NoSolution.Contains(Int(answer["error_code"])))
            {
                return null;
            }

            throw new RouteEngineUnavailableException(
                $"The routing engine refused {action} ({(int)response.StatusCode}{(answer?["error_code"] is { } code ? $", error {code}" : string.Empty)}).");
        }
    }

    /// <summary>The body as text, refused past <paramref name="most"/> bytes: the client's own bound is for a small answer.</summary>
    private static async Task<string> ReadAtMostAsync(HttpContent content, int most, CancellationToken cancellationToken)
    {
        await using System.IO.Stream stream = await content.ReadAsStreamAsync(cancellationToken).ConfigureAwait(false);
        using System.IO.MemoryStream held = new();
        byte[] buffer = new byte[81920];
        int read;

        while ((read = await stream.ReadAsync(buffer, cancellationToken).ConfigureAwait(false)) > 0)
        {
            if (held.Length + read > most)
            {
                throw new HttpRequestException("The answer is larger than is read.");
            }

            held.Write(buffer, 0, read);
        }

        return Encoding.UTF8.GetString(held.GetBuffer(), 0, (int)held.Length);
    }

    private static double Number(JsonNode? node) =>
        node is JsonValue v && v.TryGetValue(out double d) ? d : double.NaN;

    private static int Int(JsonNode? node) =>
        node is JsonValue v && v.TryGetValue(out double d) ? (int)d : -1;
}
