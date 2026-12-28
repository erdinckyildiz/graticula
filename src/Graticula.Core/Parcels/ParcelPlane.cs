using System;
using System.Collections.Generic;
using System.Linq;
using Graticula.Geometries;

namespace Graticula.Parcels;

/// <summary>
/// Lines and boundaries laid over each other: cut where they meet, with the faces they enclose — ADR-371 §5.3. Two ends
/// within the tolerance are one place, so that the corner of a parcel and the end of its line are the same corner.
/// </summary>
/// <remarks>
/// Every edge is two halves. Half <c>2e</c> goes along the edge as it was first met and <c>2e + 1</c> the other way; the face of a
/// half is the one on its left.
/// </remarks>
public sealed class ParcelPlane
{
    /// <summary>The face that has no end: everything outside.</summary>
    public const int Outside = -1;

    private const int MostRounds = 12;

    private readonly double _tolerance;
    private readonly double _ox;
    private readonly double _oy;
    private readonly List<(double X, double Y)> _nodes = [];
    private readonly Dictionary<(long, long), List<int>> _near = [];
    private readonly List<(int A, int B)> _edges = [];
    private readonly Dictionary<(int, int), int> _byEnds = [];
    private readonly List<int[]> _paths = [];
    private int[] _next = [];
    private int[] _face = [];
    private readonly List<(double Area, int First)> _faces = [];

    private ILookup<int, int>? _borders;
    private List<int>[] _around = [];

    private ParcelPlane(double tolerance, double ox, double oy)
    {
        _tolerance = tolerance;
        (_ox, _oy) = (ox, oy);
    }

    /// <summary>Lays paths over each other.</summary>
    /// <param name="paths">Them. A ring's first place is its last.</param>
    /// <param name="tolerance">How near two places are one.</param>
    /// <returns>The plane.</returns>
    public static ParcelPlane Of(IReadOnlyList<XySequence> paths, double tolerance)
    {
        ArgumentNullException.ThrowIfNull(paths);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(tolerance);
        XySequence first = paths.FirstOrDefault(p => p.Count > 0);
        ParcelPlane plane = new(tolerance, first.Count > 0 ? first.X(0) : 0, first.Count > 0 ? first.Y(0) : 0);
        List<List<int>> all = [];

        foreach (XySequence path in paths)
        {
            List<int> places = [];

            for (int i = 0; i < path.Count; i++)
            {
                int node = plane.Place(path.X(i) - plane._ox, path.Y(i) - plane._oy);

                if (places.Count == 0 || places[^1] != node)
                {
                    places.Add(node);
                }
            }

            all.Add(places);
        }

        for (int round = 0; round < MostRounds && plane.Cut(all); round++)
        {
        }

        plane.Index(all);
        plane.Walk();
        return plane;
    }

    /// <summary>How many edges there are.</summary>
    public int EdgeCount => _edges.Count;

    /// <summary>How many places there are.</summary>
    public int NodeCount => _nodes.Count;

    /// <summary>How many faces with an end there are.</summary>
    public int FaceCount => _faces.Count;

    /// <summary>The halves each path given became, in order; empty for one that is a single place.</summary>
    public IReadOnlyList<int[]> Paths => _paths;

    /// <summary>Where a place is.</summary>
    /// <param name="node">It.</param>
    /// <returns>Its coordinates.</returns>
    public (double X, double Y) At(int node) => (_nodes[node].X + _ox, _nodes[node].Y + _oy);

    /// <summary>Where a half begins.</summary>
    /// <param name="half">It.</param>
    /// <returns>The place.</returns>
    public int From(int half) => (half & 1) == 0 ? _edges[half >> 1].A : _edges[half >> 1].B;

    /// <summary>Where a half ends.</summary>
    /// <param name="half">It.</param>
    /// <returns>The place.</returns>
    public int To(int half) => From(half ^ 1);

    /// <summary>The face on a half's left.</summary>
    /// <param name="half">It.</param>
    /// <returns>The face, or <see cref="Outside"/>.</returns>
    public int FaceOf(int half) => _face[half];

    /// <summary>The halves that begin at a place.</summary>
    /// <param name="node">It.</param>
    /// <returns>Them, counterclockwise.</returns>
    public IReadOnlyList<int> Around(int node) => _around[node];

    /// <summary>How long an edge is.</summary>
    /// <param name="half">Either of its halves.</param>
    /// <returns>Its length.</returns>
    public double Length(int half)
    {
        ((double ax, double ay), (double bx, double by)) = (_nodes[From(half)], _nodes[To(half)]);
        return Math.Sqrt(((bx - ax) * (bx - ax)) + ((by - ay) * (by - ay)));
    }

    /// <summary>The place nearest to one, within the tolerance.</summary>
    /// <param name="x">Easting.</param>
    /// <param name="y">Northing.</param>
    /// <returns>It, or -1.</returns>
    public int Find(double x, double y) => Nearest(x - _ox, y - _oy);

    // ------------------------------------------------------------------------------------------------ places

    private (long, long) Cell(double x, double y) => ((long)Math.Floor(x / (_tolerance * 2)), (long)Math.Floor(y / (_tolerance * 2)));

    private int Nearest(double x, double y)
    {
        (long cx, long cy) = Cell(x, y);
        double best = _tolerance * _tolerance;
        int found = -1;

        for (long i = cx - 1; i <= cx + 1; i++)
        {
            for (long j = cy - 1; j <= cy + 1; j++)
            {
                foreach (int node in _near.TryGetValue((i, j), out List<int>? there) ? there : [])
                {
                    double dx = _nodes[node].X - x, dy = _nodes[node].Y - y, away = (dx * dx) + (dy * dy);

                    if (away <= best)
                    {
                        (best, found) = (away, node);
                    }
                }
            }
        }

        return found;
    }

    private int Place(double x, double y)
    {
        int there = Nearest(x, y);

        if (there >= 0)
        {
            return there;
        }

        _nodes.Add((x, y));
        (long, long) cell = Cell(x, y);

        if (!_near.TryGetValue(cell, out List<int>? all))
        {
            _near[cell] = all = [];
        }

        all.Add(_nodes.Count - 1);
        return _nodes.Count - 1;
    }

    // ------------------------------------------------------------------------------------------------ cutting

    /// <summary>Cuts every edge at the places on it and at its crossings. False when there was nothing to cut.</summary>
    private bool Cut(List<List<int>> paths)
    {
        HashSet<(int, int)> distinct = [];

        foreach (List<int> path in paths)
        {
            for (int i = 1; i < path.Count; i++)
            {
                distinct.Add(path[i - 1] < path[i] ? (path[i - 1], path[i]) : (path[i], path[i - 1]));
            }
        }

        (int A, int B, double X1, double Y1, double X2, double Y2)[] edges =
        [
            .. distinct.Select(e =>
            {
                ((double ax, double ay), (double bx, double by)) = (_nodes[e.Item1], _nodes[e.Item2]);
                return (e.Item1, e.Item2, Math.Min(ax, bx), Math.Min(ay, by), Math.Max(ax, bx), Math.Max(ay, by));
            }).OrderBy(e => e.Item3).ThenBy(e => e.Item1).ThenBy(e => e.Item2),
        ];
        Dictionary<(int, int), SortedList<double, int>> cuts = [];

        void Put((int A, int B, double, double, double, double) e, int node)
        {
            if (node == e.A || node == e.B)
            {
                return;
            }

            if (!cuts.TryGetValue((e.A, e.B), out SortedList<double, int>? on))
            {
                cuts[(e.A, e.B)] = on = [];
            }

            if (!on.ContainsValue(node))
            {
                on.TryAdd(Along(e.A, e.B, _nodes[node]), node);
            }
        }

        // Places on an edge that is not theirs.
        int[] byX = [.. Enumerable.Range(0, _nodes.Count).OrderBy(n => _nodes[n].X)];
        double[] xs = [.. byX.Select(n => _nodes[n].X)];
        double wide = _tolerance;

        foreach ((int A, int B, double X1, double Y1, double X2, double Y2) e in edges)
        {
            int at = Array.BinarySearch(xs, e.X1 - wide);
            at = at < 0 ? ~at : at;

            while (at > 0 && xs[at - 1] >= e.X1 - wide)
            {
                at--;
            }

            for (; at < xs.Length && xs[at] <= e.X2 + wide; at++)
            {
                int node = byX[at];
                (double x, double y) = _nodes[node];

                if (node != e.A && node != e.B && y >= e.Y1 - wide && y <= e.Y2 + wide && Along(e.A, e.B, (x, y)) is > 0 and < 1 && Away(e.A, e.B, (x, y)) <= wide)
                {
                    Put(e, node);
                }
            }
        }

        // Crossings. One that falls at a place is a place already, and the round above or the next one cuts there.
        for (int i = 0; i < edges.Length; i++)
        {
            (int A, int B, double X1, double Y1, double X2, double Y2) e = edges[i];

            for (int j = i + 1; j < edges.Length && edges[j].X1 <= e.X2; j++)
            {
                (int A, int B, double X1, double Y1, double X2, double Y2) f = edges[j];

                if (f.Y1 > e.Y2 || f.Y2 < e.Y1 || e.A == f.A || e.A == f.B || e.B == f.A || e.B == f.B)
                {
                    continue;
                }

                ((double ax, double ay), (double bx, double by), (double cx, double cy), (double dx, double dy)) = (_nodes[e.A], _nodes[e.B], _nodes[f.A], _nodes[f.B]);
                double cross = ((bx - ax) * (dy - cy)) - ((by - ay) * (dx - cx));

                if (cross == 0)
                {
                    continue;
                }

                double s = (((cx - ax) * (dy - cy)) - ((cy - ay) * (dx - cx))) / cross, t = (((cx - ax) * (by - ay)) - ((cy - ay) * (bx - ax))) / cross;

                if (s is <= 0 or >= 1 || t is <= 0 or >= 1)
                {
                    continue;
                }

                int node = Place(ax + (s * (bx - ax)), ay + (s * (by - ay)));
                Put(e, node);
                Put(f, node);
            }
        }

        if (cuts.Count == 0)
        {
            return false;
        }

        foreach (List<int> path in paths)
        {
            List<int> cut = path.Count > 0 ? [path[0]] : [];

            for (int i = 1; i < path.Count; i++)
            {
                bool forward = path[i - 1] < path[i];

                if (cuts.TryGetValue(forward ? (path[i - 1], path[i]) : (path[i], path[i - 1]), out SortedList<double, int>? on))
                {
                    foreach (int node in forward ? on.Values : on.Values.Reverse())
                    {
                        if (cut[^1] != node)
                        {
                            cut.Add(node);
                        }
                    }
                }

                if (cut[^1] != path[i])
                {
                    cut.Add(path[i]);
                }
            }

            path.Clear();
            path.AddRange(cut);
        }

        return true;
    }

    private double Along(int a, int b, (double X, double Y) p)
    {
        ((double ax, double ay), (double bx, double by)) = (_nodes[a], _nodes[b]);
        double dx = bx - ax, dy = by - ay, long2 = (dx * dx) + (dy * dy);
        return long2 == 0 ? 0 : (((p.X - ax) * dx) + ((p.Y - ay) * dy)) / long2;
    }

    private double Away(int a, int b, (double X, double Y) p)
    {
        ((double ax, double ay), (double bx, double by)) = (_nodes[a], _nodes[b]);
        double t = Math.Clamp(Along(a, b, p), 0, 1), dx = ax + (t * (bx - ax)) - p.X, dy = ay + (t * (by - ay)) - p.Y;
        return Math.Sqrt((dx * dx) + (dy * dy));
    }

    // ------------------------------------------------------------------------------------------------ edges and faces

    private void Index(List<List<int>> paths)
    {
        foreach (List<int> path in paths)
        {
            int[] halves = new int[Math.Max(0, path.Count - 1)];

            for (int i = 1; i < path.Count; i++)
            {
                (int a, int b) = (path[i - 1], path[i]);
                (int, int) key = a < b ? (a, b) : (b, a);

                if (!_byEnds.TryGetValue(key, out int edge))
                {
                    _byEnds[key] = edge = _edges.Count;
                    _edges.Add((a, b));
                }

                halves[i - 1] = (edge * 2) + (_edges[edge].A == a ? 0 : 1);
            }

            _paths.Add(halves);
        }
    }

    private void Walk()
    {
        _around = new List<int>[_nodes.Count];

        for (int n = 0; n < _nodes.Count; n++)
        {
            _around[n] = [];
        }

        for (int h = 0; h < _edges.Count * 2; h++)
        {
            _around[From(h)].Add(h);
        }

        double Angle(int h) => Math.Atan2(_nodes[To(h)].Y - _nodes[From(h)].Y, _nodes[To(h)].X - _nodes[From(h)].X);
        int[] place = new int[_edges.Count * 2];

        foreach (List<int> at in _around)
        {
            double[] angles = [.. at.Select(Angle)];
            int[] order = [.. at];
            Array.Sort(angles, order);
            at.Clear();
            at.AddRange(order);

            for (int i = 0; i < at.Count; i++)
            {
                place[at[i]] = i;
            }
        }

        _next = new int[_edges.Count * 2];

        for (int h = 0; h < _next.Length; h++)
        {
            List<int> at = _around[To(h)];
            _next[h] = at[(place[h ^ 1] + at.Count - 1) % at.Count];
        }

        int[] cycle = new int[_next.Length];
        Array.Fill(cycle, -1);
        List<(double Area, int First)> cycles = [];

        for (int h = 0; h < _next.Length; h++)
        {
            if (cycle[h] >= 0)
            {
                continue;
            }

            double area = 0;

            for (int at = h; cycle[at] < 0; at = _next[at])
            {
                cycle[at] = cycles.Count;
                ((double ax, double ay), (double bx, double by)) = (_nodes[From(at)], _nodes[To(at)]);
                area += (ax * by) - (bx * ay);
            }

            cycles.Add((area / 2, h));
        }

        int[] faceOf = new int[cycles.Count];
        double least = _tolerance * _tolerance;

        for (int c = 0; c < cycles.Count; c++)
        {
            if (cycles[c].Area > least)
            {
                faceOf[c] = _faces.Count;
                _faces.Add(cycles[c]);
            }
            else
            {
                faceOf[c] = Outside;
            }
        }

        // What runs the other way is the outer side of a group of lines: the face it stands in, if it stands in one.
        for (int c = 0; c < cycles.Count; c++)
        {
            if (faceOf[c] == Outside)
            {
                (double x, double y) = _nodes[From(cycles[c].First)];
                double best = double.MaxValue;

                for (int f = 0; f < _faces.Count; f++)
                {
                    if (_faces[f].Area < best && cycle[_faces[f].First] != c && !Touches(_faces[f].First, From(cycles[c].First)) && Holds(_faces[f].First, x, y))
                    {
                        (best, faceOf[c]) = (_faces[f].Area, f);
                    }
                }
            }
        }

        _face = [.. cycle.Select(c => faceOf[c])];
    }

    private IEnumerable<int> Cycle(int first)
    {
        int at = first;

        do
        {
            yield return at;
            at = _next[at];
        }
        while (at != first);
    }

    private bool Touches(int first, int node) => Cycle(first).Any(h => From(h) == node);

    private bool Holds(int first, double x, double y)
    {
        bool inside = false;

        foreach (int h in Cycle(first))
        {
            ((double ax, double ay), (double bx, double by)) = (_nodes[From(h)], _nodes[To(h)]);

            if (ay > y != by > y && x < ((bx - ax) * (y - ay) / (by - ay)) + ax)
            {
                inside = !inside;
            }
        }

        return inside;
    }

    // ------------------------------------------------------------------------------------------------ shapes

    /// <summary>The shape of some faces together.</summary>
    /// <param name="chosen">Whether a face is one of them.</param>
    /// <returns>Their shape, or null when none is chosen.</returns>
    public MultiPolygon? Assemble(Func<int, bool> chosen)
    {
        ArgumentNullException.ThrowIfNull(chosen);
        HashSet<int> take = [.. Enumerable.Range(0, _faces.Count).Where(chosen)];
        return Assemble(take, [.. Enumerable.Range(0, _next.Length).Where(h => take.Contains(_face[h]) && !take.Contains(_face[h ^ 1]))]);
    }

    /// <summary>The shape of a few faces together, without looking at the others.</summary>
    /// <param name="faces">Them.</param>
    /// <returns>Their shape, or null when there is none.</returns>
    public MultiPolygon? Assemble(IReadOnlySet<int> faces)
    {
        ArgumentNullException.ThrowIfNull(faces);
        _borders ??= Enumerable.Range(0, _face.Length).ToLookup(h => _face[h]);
        return Assemble(faces, [.. faces.SelectMany(f => _borders[f]).Where(h => !faces.Contains(_face[h ^ 1]))]);
    }

    private MultiPolygon? Assemble(IReadOnlySet<int> take, HashSet<int> left)
    {
        bool Bounds(int h) => take.Contains(_face[h]) && !take.Contains(_face[h ^ 1]);
        List<(List<int> Halves, double Area)> rings = [];

        foreach (int first in left.Order().ToArray())
        {
            if (!left.Contains(first))
            {
                continue;
            }

            List<int> ring = [];
            double area = 0;

            for (int at = first; left.Remove(at);)
            {
                ring.Add(at);
                ((double ax, double ay), (double bx, double by)) = (_nodes[From(at)], _nodes[To(at)]);
                area += (ax * by) - (bx * ay);

                // The first bounding half met clockwise keeps the same shape on the left.
                int next = _next[at];

                while (!Bounds(next))
                {
                    next = _next[next ^ 1];
                }

                at = next;
            }

            rings.Add((ring, area / 2));
        }

        (List<int> Halves, double Area)[] shells = [.. rings.Where(r => r.Area > 0).OrderBy(r => r.Area)];

        if (shells.Length == 0)
        {
            return null;
        }

        List<LinearRing>[] holes = [.. shells.Select(_ => new List<LinearRing>())];

        foreach ((List<int> hole, double area) in rings.Where(r => r.Area <= 0))
        {
            ((double ax, double ay), (double bx, double by)) = (_nodes[From(hole[0])], _nodes[To(hole[0])]);

            for (int s = 0; s < shells.Length; s++)
            {
                if (shells[s].Area > -area && In(shells[s].Halves, (ax + bx) / 2, (ay + by) / 2))
                {
                    holes[s].Add(Ring(hole));
                    break;
                }
            }
        }

        return new MultiPolygon([.. shells.Select((s, i) => new Polygon(Ring(s.Halves), holes[i]))]);
    }

    private bool In(List<int> ring, double x, double y)
    {
        bool inside = false;

        foreach (int h in ring)
        {
            ((double ax, double ay), (double bx, double by)) = (_nodes[From(h)], _nodes[To(h)]);

            if (ay > y != by > y && x < ((bx - ax) * (y - ay) / (by - ay)) + ax)
            {
                inside = !inside;
            }
        }

        return inside;
    }

    private LinearRing Ring(List<int> halves)
    {
        double[] xy = new double[(halves.Count + 1) * 2];

        for (int i = 0; i <= halves.Count; i++)
        {
            (xy[i * 2], xy[(i * 2) + 1]) = At(From(halves[i % halves.Count]));
        }

        return new LinearRing(XySequence.Wrap(xy));
    }

    /// <summary>The line some halves make, one after the other.</summary>
    /// <param name="halves">Them, each beginning where the one before ends.</param>
    /// <returns>It.</returns>
    public LineString Line(IReadOnlyList<int> halves)
    {
        ArgumentNullException.ThrowIfNull(halves);
        double[] xy = new double[(halves.Count + 1) * 2];
        (xy[0], xy[1]) = At(From(halves[0]));

        for (int i = 0; i < halves.Count; i++)
        {
            (xy[(i * 2) + 2], xy[(i * 2) + 3]) = At(To(halves[i]));
        }

        return new LineString(XySequence.Wrap(xy));
    }

    /// <summary>The faces inside a shape whose boundary was laid in the plane.</summary>
    /// <param name="halves">Its boundary: every ring's halves.</param>
    /// <returns>For each face, whether it is inside.</returns>
    public bool[] Inside(IEnumerable<int> halves) => [.. Covers([halves]).Select(c => c.Length > 0)];

    /// <summary>Which shapes each face is inside of, when their boundaries were laid in the plane.</summary>
    /// <param name="shapes">The boundary of each: every ring's halves.</param>
    /// <returns>For each face, the shapes by their place in the list, in order.</returns>
    public int[][] Covers(IReadOnlyList<IEnumerable<int>> shapes)
    {
        ArgumentNullException.ThrowIfNull(shapes);

        // Crossing an edge of a boundary goes in or out; an edge that is run along twice, as at a hole's bridge, does neither.
        Dictionary<int, List<int>> turns = [];

        for (int s = 0; s < shapes.Count; s++)
        {
            foreach (int h in shapes[s])
            {
                if (!turns.TryGetValue(h >> 1, out List<int>? there))
                {
                    turns[h >> 1] = there = [];
                }

                if (!there.Remove(s))
                {
                    there.Add(s);
                }
            }
        }

        int[] Across(int[] from, int h) => turns.TryGetValue(h >> 1, out List<int>? there) && there.Count > 0
            ? [.. from.Except(there).Concat(there.Except(from)).Order()] : from;

        int[]?[] known = new int[]?[_faces.Count];
        List<int>[] borders = [.. _faces.Select(_ => new List<int>())];
        Queue<int> next = new();

        for (int h = 0; h < _face.Length; h++)
        {
            if (_face[h] >= 0)
            {
                borders[_face[h]].Add(h);
            }
        }

        for (int h = 0; h < _face.Length; h++)
        {
            if (_face[h] == Outside && _face[h ^ 1] >= 0 && known[_face[h ^ 1]] is null)
            {
                known[_face[h ^ 1]] = Across([], h);
                next.Enqueue(_face[h ^ 1]);
            }
        }

        while (next.TryDequeue(out int face))
        {
            foreach (int h in borders[face])
            {
                int beyond = _face[h ^ 1];

                if (beyond >= 0 && known[beyond] is null)
                {
                    known[beyond] = Across(known[face]!, h);
                    next.Enqueue(beyond);
                }
            }
        }

        return [.. known.Select(k => k ?? [])];
    }

    /// <summary>The face a point is in.</summary>
    /// <param name="x">Easting.</param>
    /// <param name="y">Northing.</param>
    /// <returns>It, or <see cref="Outside"/>.</returns>
    public int FaceAt(double x, double y)
    {
        (double px, double py) = (x - _ox, y - _oy);
        double best = double.MaxValue;
        int found = Outside;

        for (int f = 0; f < _faces.Count; f++)
        {
            if (_faces[f].Area < best && Holds(_faces[f].First, px, py))
            {
                (best, found) = (_faces[f].Area, f);
            }
        }

        return found;
    }
}
