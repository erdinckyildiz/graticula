using System;
using System.Collections.Generic;

namespace Graticula.Network;

/// <summary>A point barrier placed on the network — ADR-322 §5.4.</summary>
/// <param name="Location">Where it is.</param>
/// <param name="Restriction">True to block travel past it (<c>BarrierType</c> 0); false to add a cost (2).</param>
/// <param name="AddedCost">The cost added to every path through it, in the solve's cost; 0 for a restriction.</param>
public sealed record NetworkBarrier(NetworkLocation Location, bool Restriction, double AddedCost = 0);

/// <summary>Part of an edge travelled, from one fraction to another (falling means against its digitised direction).</summary>
/// <param name="Edge">The edge.</param>
/// <param name="FromFraction">Where travel on it starts.</param>
/// <param name="ToFraction">Where it ends.</param>
public readonly record struct PathPiece(int Edge, double FromFraction, double ToFraction);

/// <summary>A path between two locations: its cost and the pieces travelled, in order.</summary>
/// <param name="Cost">Its cost in the solve's cost, barriers' added costs included.</param>
/// <param name="Pieces">The pieces travelled.</param>
public sealed record NetworkPath(double Cost, IReadOnlyList<PathPiece> Pieces);

/// <summary>A part of an edge reached within a cutoff, with the cost at each end — a service area's line.</summary>
/// <param name="Edge">The edge.</param>
/// <param name="FromFraction">The end nearer the facility, in travel cost.</param>
/// <param name="ToFraction">The far end.</param>
/// <param name="FromCost">The cost at the near end.</param>
/// <param name="ToCost">The cost at the far end.</param>
public readonly record struct ReachedPiece(int Edge, double FromFraction, double ToFraction, double FromCost, double ToCost);

/// <summary>
/// Shortest paths over a <see cref="RoadNetwork"/> under one cost — ADR-322 §5.7: Dijkstra with a binary heap and lazy
/// deletion, A* for a single pair, and a reversed search for travel toward a location.
/// </summary>
/// <remarks>
/// <para>
/// <b>A search starts and ends on edges, not junctions.</b> A location splits its edge: a search from it is seeded at the
/// edge's two junctions with the partial costs (and only the ways its one-way rule allows), and a target is finished
/// from its edge's junctions the same way — or directly along the edge when both are on the same one.
/// </para>
/// <para>
/// <b>Forward</b> finds paths <i>from</i> the origin; <b>reversed</b> walks the arriving adjacency and finds paths
/// <i>to</i> it. Closest facility <i>from the facility</i> and service area <i>to the facility</i> are reversed searches,
/// so each is one search per incident or facility rather than one per pair.
/// </para>
/// </remarks>
public sealed class NetworkSolver
{
    private readonly RoadNetwork _network;
    private readonly NetworkCost _cost;
    private readonly Dictionary<int, List<(double Fraction, bool Block, double Add)>> _barriers = [];

    /// <summary>A solver over a network, under a cost, with barriers.</summary>
    /// <param name="network">The network.</param>
    /// <param name="cost">The cost minimised.</param>
    /// <param name="barriers">Point barriers, or none.</param>
    public NetworkSolver(RoadNetwork network, NetworkCost cost, IReadOnlyList<NetworkBarrier>? barriers = null)
    {
        ArgumentNullException.ThrowIfNull(network);

        if (cost == NetworkCost.Minutes && !network.HasTime)
        {
            throw new ArgumentException("This network has no time cost.", nameof(cost));
        }

        _network = network;
        _cost = cost;

        foreach (NetworkBarrier barrier in barriers ?? [])
        {
            if (!_barriers.TryGetValue(barrier.Location.Edge, out List<(double, bool, double)>? list))
            {
                _barriers[barrier.Location.Edge] = list = [];
            }

            list.Add((barrier.Location.Fraction, barrier.Restriction, barrier.Restriction ? 0 : Math.Max(0, barrier.AddedCost)));
        }
    }

    /// <summary>The cost this solver minimises.</summary>
    public NetworkCost Cost => _cost;

    /// <summary>The cheapest path from one location to another, or null when there is none.</summary>
    /// <param name="from">Where it starts.</param>
    /// <param name="to">Where it ends.</param>
    /// <param name="aStar">Whether to guide the search toward the target (A*); the answer is the same.</param>
    /// <returns>The path, or null.</returns>
    public NetworkPath? Route(NetworkLocation from, NetworkLocation to, bool aStar = true)
    {
        List<(int Target, NetworkPath Path)> found = Search(from, [to], 1, double.PositiveInfinity, reverse: false, aStar);
        return found.Count == 0 ? null : found[0].Path;
    }

    /// <summary>
    /// The <paramref name="count"/> cheapest targets from (or, reversed, to) an origin within a cutoff, cheapest first —
    /// closest facility's many-to-many, one search per origin.
    /// </summary>
    /// <param name="origin">The origin.</param>
    /// <param name="targets">The targets.</param>
    /// <param name="count">How many to find.</param>
    /// <param name="cutoff">The most a path may cost; <see cref="double.PositiveInfinity"/> for no limit.</param>
    /// <param name="reverse">True for paths from each target to the origin.</param>
    /// <returns>Each target found, by its index, with its path, cheapest first.</returns>
    public IReadOnlyList<(int Target, NetworkPath Path)> Closest(
        NetworkLocation origin, IReadOnlyList<NetworkLocation> targets, int count, double cutoff, bool reverse)
    {
        ArgumentNullException.ThrowIfNull(targets);
        return Search(origin, targets, Math.Min(count, targets.Count), cutoff, reverse, aStar: false);
    }

    /// <summary>The cost of a path under another cost, without barriers' added costs.</summary>
    /// <param name="path">The path.</param>
    /// <param name="cost">The cost to measure it in.</param>
    /// <returns>The cost; infinity when an edge has none under it.</returns>
    public double Measure(NetworkPath path, NetworkCost cost)
    {
        ArgumentNullException.ThrowIfNull(path);
        double total = 0;

        foreach (PathPiece piece in path.Pieces)
        {
            total += Math.Abs(piece.ToFraction - piece.FromFraction) * _network.Cost(piece.Edge, cost);
        }

        return total;
    }

    /// <summary>
    /// Everything reachable from (or, reversed, that can reach) an origin within a cutoff — service area's network.
    /// </summary>
    /// <param name="origin">The facility.</param>
    /// <param name="cutoff">The largest break.</param>
    /// <param name="reverse">True for travel toward the facility.</param>
    /// <returns>The pieces of edges reached, with the cost at each end.</returns>
    public IReadOnlyList<ReachedPiece> Reach(NetworkLocation origin, double cutoff, bool reverse)
    {
        double[] dist = Tree(origin, reverse, cutoff, null, out int[] pred, out _);
        List<ReachedPiece> reached = [];
        int edge0 = origin.Edge;
        double t = origin.Fraction;

        for (int e = 0; e < _network.EdgeCount; e++)
        {
            int from = _network.From(e), to = _network.To(e);

            // Reached from the first junction (travel along it forward; reversed, the point reaches the origin by
            // travelling against it to the first junction).
            bool fromSide = reverse ? _network.Backward(e) : _network.Forward(e);
            bool toSide = reverse ? _network.Forward(e) : _network.Backward(e);
            // A junction reached by the origin's own edge is not a second start onto that edge: it is the same stretch.
            bool fromBySeed = e == edge0 && pred[from] == -1;
            bool toBySeed = e == edge0 && pred[to] == -2;
            ReachedPiece? a = fromSide && !fromBySeed && dist[from] <= cutoff ? Along(e, 0, +1, dist[from], cutoff) : null;
            ReachedPiece? b = toSide && !toBySeed && dist[to] <= cutoff ? Along(e, 1, -1, dist[to], cutoff) : null;

            if (e == edge0)
            {
                // The origin's own edge, both ways from the origin.
                bool up = reverse ? _network.Backward(e) : _network.Forward(e);
                bool down = reverse ? _network.Forward(e) : _network.Backward(e);
                ReachedPiece? c = up ? Along(e, t, +1, 0, cutoff) : null;
                ReachedPiece? d = down ? Along(e, t, -1, 0, cutoff) : null;
                Add(reached, c);
                Add(reached, d);
            }

            // Two ends reaching into the middle: each is cut where the two costs meet, so no stretch is counted twice.
            if (a is { } pa && b is { } pb && pa.ToFraction > pb.ToFraction)
            {
                double meet = Meet(pa, pb);
                a = pa with { ToFraction = meet, ToCost = Interpolate(pa, meet) };
                b = pb with { ToFraction = meet, ToCost = Interpolate(pb, meet) };
            }

            Add(reached, a);
            Add(reached, b);
        }

        return reached;

        static void Add(List<ReachedPiece> list, ReachedPiece? piece)
        {
            if (piece is { } p && Math.Abs(p.ToFraction - p.FromFraction) > 1e-12)
            {
                list.Add(p);
            }
        }

        static double Meet(ReachedPiece a, ReachedPiece b)
        {
            // a runs upward from a.From; b runs downward from b.From. Costs are linear in the fraction on each.
            double ka = (a.ToCost - a.FromCost) / Math.Max(1e-12, a.ToFraction - a.FromFraction);
            double kb = (b.ToCost - b.FromCost) / Math.Max(1e-12, b.FromFraction - b.ToFraction);
            double x = ((b.FromCost - a.FromCost) + (ka * a.FromFraction) + (kb * b.FromFraction)) / Math.Max(1e-12, ka + kb);
            return Math.Clamp(x, b.ToFraction, a.ToFraction);
        }

        static double Interpolate(ReachedPiece p, double at)
        {
            double span = p.ToFraction - p.FromFraction;
            return Math.Abs(span) < 1e-12 ? p.FromCost : p.FromCost + ((p.ToCost - p.FromCost) * (at - p.FromFraction) / span);
        }
    }

    /// <summary>
    /// The cost of travelling an edge from one fraction to another, barriers included; infinity when its one-way rule,
    /// a restriction or a missing cost forbids it.
    /// </summary>
    internal double PartCost(int edge, double from, double to)
    {
        if (from == to)
        {
            return 0;
        }

        if (to > from ? !_network.Forward(edge) : !_network.Backward(edge))
        {
            return double.PositiveInfinity;
        }

        double c = _network.Cost(edge, _cost);

        if (double.IsInfinity(c))
        {
            return c;
        }

        double total = Math.Abs(to - from) * c;

        if (_barriers.Count > 0 && _barriers.TryGetValue(edge, out List<(double Fraction, bool Block, double Add)>? here))
        {
            double lo = Math.Min(from, to), hi = Math.Max(from, to);

            foreach ((double fraction, bool block, double add) in here)
            {
                if (fraction >= lo && fraction <= hi)
                {
                    if (block)
                    {
                        return double.PositiveInfinity;
                    }

                    total += add;
                }
            }
        }

        return total;
    }

    /// <summary>
    /// How far along an edge a budget reaches from a fraction, in a direction — barriers stop it or spend it.
    /// </summary>
    private ReachedPiece? Along(int edge, double start, int direction, double startCost, double cutoff)
    {
        double c = _network.Cost(edge, _cost);

        if (double.IsInfinity(c) || startCost > cutoff)
        {
            return null;
        }

        double budget = cutoff - startCost;
        double end = direction > 0 ? 1 : 0;
        double spent = 0;

        if (_barriers.TryGetValue(edge, out List<(double Fraction, bool Block, double Add)>? here))
        {
            List<(double Fraction, bool Block, double Add)> ordered = [.. here];
            ordered.Sort((x, y) => direction > 0 ? x.Fraction.CompareTo(y.Fraction) : y.Fraction.CompareTo(x.Fraction));

            foreach ((double fraction, bool block, double add) in ordered)
            {
                if (direction > 0 ? fraction < start : fraction > start)
                {
                    continue;
                }

                double costThere = (Math.Abs(fraction - start) * c) + spent;

                if (costThere > budget)
                {
                    break;
                }

                // A restriction stops travel at it; an added cost not affordable here stops it there too.
                if (block || costThere + add > budget)
                {
                    end = fraction;
                    break;
                }

                spent += add;
            }
        }

        double reachable = c > 0 ? Math.Max(0, (budget - spent) / c) : double.PositiveInfinity;
        double far = direction > 0 ? Math.Min(end, start + reachable) : Math.Max(end, start - reachable);
        double farCost = startCost + (Math.Abs(far - start) * c) + spent;
        return new ReachedPiece(edge, start, far, startCost, Math.Min(farCost, cutoff));
    }

    private List<(int Target, NetworkPath Path)> Search(
        NetworkLocation origin, IReadOnlyList<NetworkLocation> targets, int needed, double cutoff, bool reverse, bool aStar)
    {
        List<(int Target, NetworkPath Path)> answer = [];

        if (needed <= 0)
        {
            return answer;
        }

        // Each target's ways to finish: from a junction with a partial cost, or directly along the origin's edge.
        int n = targets.Count;
        double[] best = new double[n];
        int[] bestNode = new int[n];
        PathPiece[] bestPiece = new PathPiece[n];
        Array.Fill(best, double.PositiveInfinity);
        Array.Fill(bestNode, -1);
        Dictionary<int, List<(int Target, double Extra, PathPiece Piece)>> watch = [];
        PriorityQueue<int, double> pending = new();

        for (int i = 0; i < n; i++)
        {
            NetworkLocation target = targets[i];
            int f = target.Edge;
            double s = target.Fraction;

            if (f == origin.Edge)
            {
                double direct = reverse ? PartCost(f, s, origin.Fraction) : PartCost(f, origin.Fraction, s);

                if (direct < best[i])
                {
                    best[i] = direct;
                    bestNode[i] = -1;
                    bestPiece[i] = reverse ? new PathPiece(f, s, origin.Fraction) : new PathPiece(f, origin.Fraction, s);
                }
            }

            // Forward: arrive at the target from its edge's ends. Reversed: leave the target to its edge's ends.
            Watch(watch, _network.From(f), i, reverse ? PartCost(f, s, 0) : PartCost(f, 0, s), reverse ? new PathPiece(f, s, 0) : new PathPiece(f, 0, s));
            Watch(watch, _network.To(f), i, reverse ? PartCost(f, s, 1) : PartCost(f, 1, s), reverse ? new PathPiece(f, s, 1) : new PathPiece(f, 1, s));

            if (!double.IsInfinity(best[i]))
            {
                pending.Enqueue(i, best[i]);
            }
        }

        Func<int, double>? heuristic = null;

        if (aStar && n == 1)
        {
            double perMeter = _cost == NetworkCost.Meters ? 1
                : _network.FastestMetersPerMinute > 0 ? 1 / _network.FastestMetersPerMinute : 0;
            NetworkLocation goal = targets[0];

            if (perMeter > 0)
            {
                heuristic = node =>
                {
                    (double lon, double lat) = _network.Junction(node);
                    return RoadNetwork.Haversine(lon, lat, goal.SnapLon, goal.SnapLat) * perMeter * 0.999999;
                };
            }
        }

        bool[] final = new bool[n];
        int finals = 0;

        double[] dist = Tree(origin, reverse, cutoff, heuristic, out int[] pred, out PathPiece[] seedPieces, (node, key, reached) =>
        {
            if (watch.TryGetValue(node, out List<(int Target, double Extra, PathPiece Piece)>? here))
            {
                foreach ((int target, double extra, PathPiece piece) in here)
                {
                    double candidate = reached + extra;

                    if (candidate < best[target])
                    {
                        best[target] = candidate;
                        bestNode[target] = node;
                        bestPiece[target] = piece;
                        pending.Enqueue(target, candidate);
                    }
                }
            }

            // A target whose best is no more than the smallest key left cannot improve: it is final.
            while (pending.TryPeek(out int t, out double value) && value <= key)
            {
                pending.Dequeue();

                if (final[t] || value > best[t])
                {
                    continue;
                }

                final[t] = true;

                if (++finals >= needed)
                {
                    return true;
                }
            }

            return false;
        });

        // Whatever is left in the queue when the search ran dry is final too.
        List<int> order = [];

        for (int i = 0; i < n; i++)
        {
            if (best[i] <= cutoff && !double.IsInfinity(best[i]))
            {
                order.Add(i);
            }
        }

        order.Sort((a, b) => best[a].CompareTo(best[b]));

        foreach (int i in order)
        {
            if (answer.Count >= needed)
            {
                break;
            }

            answer.Add((i, new NetworkPath(best[i], Reconstruct(i))));
        }

        return answer;

        List<PathPiece> Reconstruct(int target)
        {
            List<PathPiece> pieces = [];

            if (bestNode[target] < 0)
            {
                pieces.Add(bestPiece[target]);
                return Clean(pieces);
            }

            int node = bestNode[target];
            List<PathPiece> chain = [];

            while (pred[node] >= 0)
            {
                int entry = pred[node];
                int e = entry >> 1;
                bool along = (entry & 1) == 0;
                chain.Add(along ? new PathPiece(e, 0, 1) : new PathPiece(e, 1, 0));

                // Forward: we came from the entry's tail. Reversed: we go on to its head.
                node = reverse
                    ? (along ? _network.To(e) : _network.From(e))
                    : (along ? _network.From(e) : _network.To(e));
            }

            PathPiece seed = seedPieces[-1 - pred[node]];

            if (reverse)
            {
                pieces.Add(bestPiece[target]);
                pieces.AddRange(chain);
                pieces.Add(seed);
            }
            else
            {
                pieces.Add(seed);
                chain.Reverse();
                pieces.AddRange(chain);
                pieces.Add(bestPiece[target]);
            }

            return Clean(pieces);
        }

        static List<PathPiece> Clean(List<PathPiece> pieces) =>
            pieces.FindAll(p => Math.Abs(p.ToFraction - p.FromFraction) > 1e-12);
    }

    /// <summary>
    /// The shortest-path tree from (or to) an origin: distances to every junction within the cutoff, each junction's
    /// predecessor entry (or <c>-1 - seed</c>), and the seeds' pieces. <paramref name="settled"/> is told each junction
    /// as it is settled, with the search's current key and the junction's distance, and stops the search by answering
    /// true.
    /// </summary>
    private double[] Tree(
        NetworkLocation origin, bool reverse, double cutoff, Func<int, double>? heuristic,
        out int[] pred, out PathPiece[] seeds, Func<int, double, double, bool>? settled = null)
    {
        int nodes = _network.JunctionCount;
        double[] dist = new double[nodes];
        Array.Fill(dist, double.PositiveInfinity);
        pred = new int[nodes];
        Array.Fill(pred, int.MinValue);
        bool[] done = new bool[nodes];
        PriorityQueue<int, double> queue = new();

        int e0 = origin.Edge;
        double t = origin.Fraction;

        // Forward: leave the origin toward its edge's ends. Reversed: arrive at it from them.
        seeds =
        [
            reverse ? new PathPiece(e0, 0, t) : new PathPiece(e0, t, 0),
            reverse ? new PathPiece(e0, 1, t) : new PathPiece(e0, t, 1),
        ];
        int[] seedNodes = [_network.From(e0), _network.To(e0)];

        for (int i = 0; i < 2; i++)
        {
            double c = PartCost(e0, seeds[i].FromFraction, seeds[i].ToFraction);
            int node = seedNodes[i];

            if (c < dist[node] && c <= cutoff)
            {
                dist[node] = c;
                pred[node] = -1 - i;
                queue.Enqueue(node, c + (heuristic?.Invoke(node) ?? 0));
            }
        }

        {
            while (queue.TryDequeue(out int node, out double key))
            {
                if (done[node])
                {
                    continue;
                }

                done[node] = true;

                if (settled is not null && settled(node, key, dist[node]))
                {
                    break;
                }

                double here = dist[node];
                ReadOnlySpan<int> entries = reverse ? _network.Arriving(node) : _network.Leaving(node);

                foreach (int entry in entries)
                {
                    int e = entry >> 1;
                    bool along = (entry & 1) == 0;
                    int next = reverse
                        ? (along ? _network.From(e) : _network.To(e))
                        : (along ? _network.To(e) : _network.From(e));

                    if (done[next])
                    {
                        continue;
                    }

                    double step = _barriers.Count == 0
                        ? _network.Cost(e, _cost)
                        : (along ? PartCost(e, 0, 1) : PartCost(e, 1, 0));
                    double candidate = here + step;

                    if (candidate < dist[next] && candidate <= cutoff)
                    {
                        dist[next] = candidate;
                        pred[next] = entry;
                        queue.Enqueue(next, candidate + (heuristic?.Invoke(next) ?? 0));
                    }
                }
            }

            // The queue ran dry: tell the caller once more with an infinite key, so every target left is final.
            settled?.Invoke(-1, double.PositiveInfinity, double.PositiveInfinity);
        }

        return dist;
    }

    private static void Watch(
        Dictionary<int, List<(int Target, double Extra, PathPiece Piece)>> watch, int node, int target, double extra, PathPiece piece)
    {
        if (double.IsInfinity(extra))
        {
            return;
        }

        if (!watch.TryGetValue(node, out List<(int, double, PathPiece)>? list))
        {
            watch[node] = list = [];
        }

        list.Add((target, extra, piece));
    }
}
