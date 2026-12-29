using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json.Nodes;
using System.Threading;
using System.Threading.Tasks;
using Graticula.Host.Network;
using Graticula.Host.Routing;
using Graticula.Network;
using Graticula.Platform.Catalog;
using Graticula.Platform.Admin;
using Graticula.Platform.Identity;
using Microsoft.Extensions.DependencyInjection;

namespace Graticula.Host;

/// <summary>
/// Answers what an analysis task asks about travel — times, routes, areas and streets within reach — from the
/// organisation's routing service: ADR-376 §5.6.
/// </summary>
/// <remarks>
/// <para>
/// <b>The task's process has no network</b> (ADR-223 §5.3), so it ends with its question and is started again with the
/// answer beside it. The question carries places and a limit; nothing the process wrote chooses an address.
/// </para>
/// <para>
/// <b>The service is the one chosen for the organisation</b> under Settings, a published street network (ADR-322) or the
/// operator's Valhalla (ADR-323); with none chosen, the Valhalla when there is one. Whether the caller may use it is
/// decided when the run is submitted, by the rule its own NAServer applies.
/// </para>
/// </remarks>
internal sealed class HostedTravel
{
    /// <summary>What the plan says when the operator's Valhalla answers.</summary>
    private const string Engine = "engine";

    /// <summary>Pairs one matrix request may hold: Valhalla's own default limit (<c>max_matrix_location_pairs</c>).</summary>
    private const int Pairs = 2500;

    /// <summary>Contours one isochrone request may hold: Valhalla's default (<c>max_contours</c>).</summary>
    private const int Contours = 4;

    private readonly ValhallaRouteEngine? _engine;
    private readonly BuiltNetwork? _network;

    private HostedTravel(ValhallaRouteEngine? engine, BuiltNetwork? network) => (_engine, _network) = (engine, network);

    /// <summary>Which service answers this caller's questions, for the plan; or why none does.</summary>
    internal static async Task<(string? Service, string? Why)> ChosenAsync(
        IServiceProvider services, RequestPrincipal current, CancellationToken cancellation)
    {
        const string none = "This server has no routing service, so travel along streets cannot be measured. An administrator can publish a "
            + "street network or connect a Valhalla router and choose it under Settings; StraightLine needs none.";
        string? chosen = (await services.GetRequiredService<IServerSettingStore>()
            .ReadAsync(NetworkServiceEndpoints.Setting, cancellation).ConfigureAwait(false))?.Value;
        RoutingSettings? routing = services.GetService<RoutingSettings>();

        if (string.IsNullOrEmpty(chosen) || chosen == RoutingSettings.SettingValue)
        {
            return routing is null ? (null, none)
                : RoutingNaServerEndpoints.Allowed(routing, current) ? (Engine, null)
                : (null, "The routing service is not shared with you.");
        }

        return services.GetService<INetworkServiceStore>() is { } store
            && await store.FindByNameAsync(chosen, cancellation).ConfigureAwait(false) is { } service
            && NaServerEndpoints.MayRead(service, current)
            ? (service.Name, null)
            : (null, "The organisation's routing service is not shared with you.");
    }

    /// <summary>The service a plan names, ready to be asked.</summary>
    internal static async Task<HostedTravel> OpenAsync(IServiceProvider services, string service, CancellationToken cancellation)
    {
        if (service == Engine)
        {
            return services.GetService<IRouteEngine>() is ValhallaRouteEngine engine
                ? new HostedTravel(engine, null)
                : throw new InvalidOperationException("The routing service was removed after the run was submitted.");
        }

        if (services.GetService<INetworkServiceStore>() is not { } store
            || await store.FindByNameAsync(service, cancellation).ConfigureAwait(false) is not { } held
            || await services.GetRequiredService<Graticula.Platform.Postgres.PostgresLayerCatalog>().FindByIdAsync(held.LayerId, cancellation).ConfigureAwait(false) is not { } layer)
        {
            throw new InvalidOperationException($"The network service '{service}' was removed after the run was submitted.");
        }

        return new HostedTravel(null, await services.GetRequiredService<NetworkGraphs>()
            .GetAsync(held, layer, force: false, cancellation).ConfigureAwait(false));
    }

    /// <summary>The answer to one question, or <c>{"error": …}</c> for the caller to read.</summary>
    internal async Task<JsonObject> AnswerAsync(JsonObject question, CancellationToken cancellation)
    {
        try
        {
            bool minutes = question["minutes"]?.GetValue<bool>() ?? true;
            string kind = question["kind"]!.GetValue<string>();

            if (_network is { } built && minutes && !built.Network.HasTime)
            {
                return Error("This network service's streets have no travel time, so it measures distance only. Choose a travel mode of distance.");
            }

            return kind switch
            {
                "matrix" => await MatrixAsync(question, minutes, cancellation).ConfigureAwait(false),
                "routes" => await RoutesAsync(question, minutes, cancellation).ConfigureAwait(false),
                "areas" => await AreasAsync(question, minutes, cancellation).ConfigureAwait(false),
                "streets" => await StreetsAsync(question, minutes, cancellation).ConfigureAwait(false),
                _ => Error($"'{kind}' is not a question about travel."),
            };
        }
        catch (RouteEngineUnavailableException unavailable)
        {
            return Error(unavailable.Message);
        }
    }

    private static JsonObject Error(string why) => new() { ["error"] = why };

    // ------------------------------------------------------------------ the operator's engine

    private ValhallaRouteEngine EngineFor(JsonObject question) => _engine!.With(
        question["vehicle"]?.GetValue<string>() switch
        {
            "AUTOMOBILE" => "auto",
            "TRUCK" => "truck",
            "WALK" => "pedestrian",
            _ => null,
        },
        [.. (question["areas"] as JsonArray ?? []).OfType<JsonArray>().Select(Positions)]);

    // ------------------------------------------------------------------ the organisation's network

    private NetworkSolver SolverFor(JsonObject question, bool minutes)
    {
        RoadNetwork network = _network!.Network;
        List<NetworkBarrier> barriers = [];

        foreach (RoutePosition at in Positions(question["avoid"] as JsonArray))
        {
            if (network.Locate(at.Lon, at.Lat, NaServerEndpoints.SearchTolerance) is { } located)
            {
                barriers.Add(new NetworkBarrier(located, true));
            }
        }

        foreach (JsonArray ring in (question["areas"] as JsonArray ?? []).OfType<JsonArray>())
        {
            barriers.AddRange(network.Crossings([.. Positions(ring).Select(p => (p.Lon, p.Lat))], true).Select(at => new NetworkBarrier(at, true)));
        }

        return new NetworkSolver(network, minutes ? NetworkCost.Minutes : NetworkCost.Meters, barriers);
    }

    private NetworkLocation?[] Locate(IEnumerable<RoutePosition> places) =>
        [.. places.Select(p => _network!.Network.Locate(p.Lon, p.Lat, NaServerEndpoints.SearchTolerance))];

    // ------------------------------------------------------------------ the four questions

    private async Task<JsonObject> MatrixAsync(JsonObject question, bool minutes, CancellationToken cancellation)
    {
        List<RoutePosition> sources = Positions(question["sources"] as JsonArray), targets = Positions(question["targets"] as JsonArray);
        double[,] times = new double[sources.Count, targets.Count], lengths = new double[sources.Count, targets.Count];

        for (int s = 0; s < sources.Count; s++)
        {
            for (int t = 0; t < targets.Count; t++)
            {
                times[s, t] = lengths[s, t] = double.NaN;
            }
        }

        if (_network is { } built)
        {
            NetworkSolver solver = SolverFor(question, minutes);
            NetworkLocation?[] from = Locate(sources), to = Locate(targets);
            int[] placed = [.. Enumerable.Range(0, to.Length).Where(t => to[t] is not null)];
            NetworkLocation[] ends = [.. placed.Select(t => to[t]!.Value)];

            for (int s = 0; s < from.Length && ends.Length > 0; s++)
            {
                cancellation.ThrowIfCancellationRequested();

                if (from[s] is not { } start)
                {
                    continue;
                }

                foreach ((int target, NetworkPath path) in solver.Closest(start, ends, ends.Length, double.PositiveInfinity, reverse: false))
                {
                    times[s, placed[target]] = built.Network.HasTime ? solver.Measure(path, NetworkCost.Minutes) : double.NaN;
                    lengths[s, placed[target]] = solver.Measure(path, NetworkCost.Meters);
                }
            }
        }
        else
        {
            ValhallaRouteEngine engine = EngineFor(question);
            IReadOnlyList<RoutePosition> avoid = Positions(question["avoid"] as JsonArray);

            // A square of at most fifty by fifty, or the whole short side of a long table.
            int across = Math.Min(targets.Count, Math.Max(50, Pairs / Math.Max(1, sources.Count)));
            int down = Math.Max(1, Pairs / Math.Max(1, across));

            for (int s = 0; s < sources.Count; s += down)
            {
                for (int t = 0; t < targets.Count; t += across)
                {
                    List<RoutePosition> some = sources.GetRange(s, Math.Min(down, sources.Count - s));
                    List<RoutePosition> others = targets.GetRange(t, Math.Min(across, targets.Count - t));
                    EngineCost[,] costs = await engine.MatrixAsync(
                        some, others, minutes ? RouteMetric.Minutes : RouteMetric.Meters, avoid, cancellation).ConfigureAwait(false);

                    for (int i = 0; i < some.Count; i++)
                    {
                        for (int j = 0; j < others.Count; j++)
                        {
                            times[s + i, t + j] = costs[i, j].Minutes;
                            lengths[s + i, t + j] = costs[i, j].Meters;
                        }
                    }
                }
            }
        }

        return new JsonObject { ["times"] = Table(times), ["lengths"] = Table(lengths) };
    }

    private async Task<JsonObject> RoutesAsync(JsonObject question, bool minutes, CancellationToken cancellation)
    {
        JsonArray routes = [];
        NetworkSolver? solver = _network is null ? null : SolverFor(question, minutes);
        ValhallaRouteEngine? engine = _engine is null ? null : EngineFor(question);
        IReadOnlyList<RoutePosition> avoid = Positions(question["avoid"] as JsonArray);

        foreach (JsonArray sent in (question["routes"] as JsonArray ?? []).OfType<JsonArray>())
        {
            cancellation.ThrowIfCancellationRequested();
            List<RoutePosition> stops = Positions(sent);

            if (engine is not null)
            {
                // Twenty stops at a time, the most Valhalla takes in one route by default; each part begins where the last ended.
                List<RoutePosition> line = [];
                double metres = 0, spent = 0;
                bool found = stops.Count > 1;

                for (int at = 0; found && at < stops.Count - 1; at += 19)
                {
                    EngineRoute? part = await engine.RouteAsync(
                        stops.GetRange(at, Math.Min(20, stops.Count - at)), minutes ? RouteMetric.Minutes : RouteMetric.Meters, avoid, null, cancellation)
                        .ConfigureAwait(false);
                    found = part is not null;

                    if (part is not null)
                    {
                        line.AddRange(line.Count > 0 ? part.Shape.Skip(1) : part.Shape);
                        metres += part.Meters;
                        spent += part.Minutes;
                    }
                }

                routes.Add(found ? Route(line.Select(p => (p.Lon, p.Lat)), spent, metres) : null);
                continue;
            }

            NetworkLocation?[] placed = Locate(stops);
            List<(double Lon, double Lat)> drawn = [];
            double time = 0, length = 0;
            bool whole = placed.Length > 1 && placed.All(p => p is not null);

            for (int i = 0; whole && i < placed.Length - 1; i++)
            {
                if (solver!.Route(placed[i]!.Value, placed[i + 1]!.Value) is not { } leg)
                {
                    whole = false;
                    break;
                }

                time += _network!.Network.HasTime ? solver.Measure(leg, NetworkCost.Minutes) : 0;
                length += solver.Measure(leg, NetworkCost.Meters);

                foreach (PathPiece piece in leg.Pieces)
                {
                    foreach ((double, double) point in _network.Network.Shape(piece.Edge, piece.FromFraction, piece.ToFraction))
                    {
                        if (drawn.Count == 0 || drawn[^1] != point)
                        {
                            drawn.Add(point);
                        }
                    }
                }
            }

            routes.Add(whole ? Route(drawn, time, length) : null);
        }

        return new JsonObject { ["routes"] = routes };
    }

    private async Task<JsonObject> AreasAsync(JsonObject question, bool minutes, CancellationToken cancellation)
    {
        double[] breaks = [.. (question["breaks"] as JsonArray ?? []).Select(b => b!.GetValue<double>())];
        bool towards = question["reverse"]?.GetValue<bool>() ?? false;
        List<RoutePosition> origins = Positions(question["origins"] as JsonArray);
        JsonArray areas = [];

        if (_network is { } built)
        {
            NetworkSolver solver = SolverFor(question, minutes);

            foreach (NetworkLocation? origin in Locate(origins))
            {
                cancellation.ThrowIfCancellationRequested();

                if (origin is not { } at)
                {
                    areas.Add(null);
                    continue;
                }

                // The trim NAServer draws a service area to (ADR-322 §5.5).
                IReadOnlyList<ReachedPiece> reached = solver.Reach(at, breaks[^1], towards);
                areas.Add(new JsonArray([.. ServiceAreaPolygons.Build(built.Network, reached, breaks, 100, split: false)
                    .Select(rings => (JsonNode)new JsonArray([.. rings.Select(ring => (JsonNode)Line(ring))]))]));
            }

            return new JsonObject { ["areas"] = areas };
        }

        ValhallaRouteEngine engine = EngineFor(question);
        IReadOnlyList<RoutePosition> avoid = Positions(question["avoid"] as JsonArray);

        foreach (RoutePosition origin in origins)
        {
            JsonArray? each = [];

            for (int k = 0; each is not null && k < breaks.Length; k += Contours)
            {
                double[] some = breaks[k..Math.Min(breaks.Length, k + Contours)];
                IReadOnlyList<EngineIsochrone>? answered = await engine.IsochronesAsync(
                    origin, some, minutes ? RouteMetric.Minutes : RouteMetric.Meters, towards, avoid, cancellation).ConfigureAwait(false);

                if (answered is null)
                {
                    each = null;
                    break;
                }

                foreach (double asked in some)
                {
                    EngineIsochrone? own = answered.FirstOrDefault(a => Math.Abs(a.Break - asked) <= Math.Max(1e-6, asked * 1e-3));
                    each.Add(new JsonArray([.. (own?.Rings ?? []).Select(ring => (JsonNode)Line(ring.Select(p => (p.Lon, p.Lat))))]));
                }
            }

            areas.Add(each);
        }

        return new JsonObject { ["areas"] = areas };
    }

    private async Task<JsonObject> StreetsAsync(JsonObject question, bool minutes, CancellationToken cancellation)
    {
        double limit = question["limit"]!.GetValue<double>();
        bool towards = question["reverse"]?.GetValue<bool>() ?? false;
        List<RoutePosition> origins = Positions(question["origins"] as JsonArray);
        JsonArray streets = [];

        if (_network is { } built)
        {
            NetworkSolver solver = SolverFor(question, minutes);

            foreach (NetworkLocation? origin in Locate(origins))
            {
                cancellation.ThrowIfCancellationRequested();
                streets.Add(origin is not { } at ? null : new JsonArray([.. solver.Reach(at, limit, towards).Select(piece => (JsonNode)new JsonObject
                {
                    ["line"] = Line(built.Network.Shape(piece.Edge, piece.FromFraction, piece.ToFraction)),
                    ["from"] = piece.FromCost,
                    ["to"] = piece.ToCost,
                    ["fromPosition"] = piece.FromFraction,
                    ["toPosition"] = piece.ToFraction,
                    ["source"] = built.Network.SourceOid(piece.Edge),
                    ["sourceName"] = built.Network.Name(piece.Edge),
                })]));
            }

            return new JsonObject { ["streets"] = streets };
        }

        ValhallaRouteEngine engine = EngineFor(question);
        IReadOnlyList<RoutePosition> avoid = Positions(question["avoid"] as JsonArray);

        foreach (RoutePosition origin in origins)
        {
            IReadOnlyList<(IReadOnlyList<RoutePosition> Line, double From, double To)>? reached = await engine.StreetsAsync(
                origin, limit, minutes ? RouteMetric.Minutes : RouteMetric.Meters, towards, avoid, cancellation).ConfigureAwait(false);
            streets.Add(reached is null ? null : new JsonArray([.. reached.Select(piece => (JsonNode)new JsonObject
            {
                ["line"] = Line(piece.Line.Select(p => (p.Lon, p.Lat))),
                ["from"] = piece.From,
                ["to"] = Math.Min(piece.To, limit),
            })]));
        }

        return new JsonObject { ["streets"] = streets };
    }

    // ------------------------------------------------------------------ reading and writing places

    private static List<RoutePosition> Positions(JsonArray? places) =>
        [.. (places ?? []).OfType<JsonArray>().Select(p => new RoutePosition(p[0]!.GetValue<double>(), p[1]!.GetValue<double>()))];

    private static JsonArray Line(IEnumerable<(double Lon, double Lat)> points) =>
        new([.. points.Select(p => (JsonNode)new JsonArray(p.Lon, p.Lat))]);

    private static JsonObject Route(IEnumerable<(double Lon, double Lat)> line, double minutes, double metres) =>
        new() { ["line"] = Line(line), ["minutes"] = minutes, ["metres"] = metres };

    private static JsonArray Table(double[,] values)
    {
        JsonArray rows = [];

        for (int i = 0; i < values.GetLength(0); i++)
        {
            JsonArray row = [];

            for (int j = 0; j < values.GetLength(1); j++)
            {
                row.Add(double.IsFinite(values[i, j]) ? JsonValue.Create(values[i, j]) : null);
            }

            rows.Add(row);
        }

        return rows;
    }
}
