using System;
using System.Collections.Generic;
using System.Linq;
using Graticula.Geometries;

namespace Graticula.Linear;

/// <summary>A place of a route: where it is and what it measures.</summary>
/// <param name="X">Across.</param>
/// <param name="Y">Up.</param>
/// <param name="Z">Its height; 0 where none is known.</param>
/// <param name="M">Its measure; not a number where none is known.</param>
public readonly record struct RouteVertex(double X, double Y, double Z, double M)
{
    /// <summary>The place between this one and another.</summary>
    /// <param name="to">The other.</param>
    /// <param name="t">How far along, 0 to 1.</param>
    /// <returns>It.</returns>
    public RouteVertex Towards(RouteVertex to, double t) =>
        new(X + (t * (to.X - X)), Y + (t * (to.Y - Y)), Z + (t * (to.Z - Z)), M + (t * (to.M - M)));

    /// <summary>How far another place is, its height counted.</summary>
    /// <param name="to">The other.</param>
    /// <returns>The distance.</returns>
    public double Far(RouteVertex to) => Math.Sqrt(((to.X - X) * (to.X - X)) + ((to.Y - Y) * (to.Y - Y)) + ((to.Z - Z) * (to.Z - Z)));

    /// <summary>How far another place is on the plane.</summary>
    /// <param name="to">The other.</param>
    /// <returns>The distance.</returns>
    public double Flat(RouteVertex to) => Math.Sqrt(((to.X - X) * (to.X - X)) + ((to.Y - Y) * (to.Y - Y)));
}

/// <summary>Where on a route something lies.</summary>
/// <param name="Part">The part of it.</param>
/// <param name="Segment">The segment of the part.</param>
/// <param name="T">How far along the segment, 0 to 1.</param>
/// <param name="Along">The distance from the start of the route, gaps not counted.</param>
/// <param name="Offset">How far from the route.</param>
public readonly record struct RoutePlace(int Part, int Segment, double T, double Along, double Offset);

/// <summary>A place a route's measure is given at.</summary>
/// <param name="At">Where, with the measure.</param>
/// <param name="Id">Whose it is, for the one who asks which did not lie on the route.</param>
public readonly record struct Calibration(RouteVertex At, Guid Id = default);

/// <summary>A stretch of a route by its measures; both the same for one place.</summary>
/// <param name="From">The smaller.</param>
/// <param name="To">The greater.</param>
public readonly record struct Stretch(double From, double To)
{
    /// <summary>Its length in measure.</summary>
    public double Length => To - From;
}

/// <summary>
/// The line of a route: parts that end at a physical gap, each a run of places with measures — ADR-378 §5.3. Between two calibration
/// points a measure is interpolated by distance, and beyond the first and the last it goes on by the nearest pair's ratio, which is the
/// published DISTANCE method of ArcGIS's Calibrate Routes.
/// </summary>
public sealed class RouteLine
{
    private readonly double[][] _along;

    /// <summary>A line of parts.</summary>
    /// <param name="parts">Them; those of fewer than two places are left out.</param>
    public RouteLine(IEnumerable<IReadOnlyList<RouteVertex>> parts)
    {
        ArgumentNullException.ThrowIfNull(parts);
        Parts = [.. parts.Where(p => p.Count >= 2)];
        _along = new double[Parts.Count][];
        double before = 0;

        for (int p = 0; p < Parts.Count; p++)
        {
            IReadOnlyList<RouteVertex> part = Parts[p];
            double[] along = _along[p] = new double[part.Count];
            along[0] = before;

            for (int i = 1; i < part.Count; i++)
            {
                along[i] = along[i - 1] + part[i - 1].Far(part[i]);
            }

            before = along[^1];
        }

        Length = before;
    }

    /// <summary>A line with nothing in it.</summary>
    public static RouteLine Empty { get; } = new([]);

    /// <summary>Its parts.</summary>
    public IReadOnlyList<IReadOnlyList<RouteVertex>> Parts { get; }

    /// <summary>Its length, gaps not counted.</summary>
    public double Length { get; }

    /// <summary>Whether there is nothing in it.</summary>
    public bool IsEmpty => Parts.Count == 0;

    /// <summary>Its first place.</summary>
    public RouteVertex Start => Parts[0][0];

    /// <summary>Its last place.</summary>
    public RouteVertex End => Parts[^1][^1];

    /// <summary>The smallest and greatest measure; null when it has none.</summary>
    public Stretch? Range
    {
        get
        {
            (double lo, double hi) = (double.PositiveInfinity, double.NegativeInfinity);

            foreach (RouteVertex v in Parts.SelectMany(p => p))
            {
                if (!double.IsNaN(v.M))
                {
                    (lo, hi) = (Math.Min(lo, v.M), Math.Max(hi, v.M));
                }
            }

            return lo <= hi ? new Stretch(lo, hi) : null;
        }
    }

    /// <summary>Reads a line's parts.</summary>
    /// <param name="shape">A line, or lines; anything else is an empty line.</param>
    /// <returns>It.</returns>
    public static RouteLine Of(Geometry? shape) => new(shape switch
    {
        LineString one => [Places(one)],
        MultiLineString many => many.Parts.Select(Places),
        _ => [],
    });

    private static RouteVertex[] Places(LineString line)
    {
        XySequence at = line.Coordinates;
        RouteVertex[] places = new RouteVertex[at.Count];

        for (int i = 0; i < places.Length; i++)
        {
            places[i] = new RouteVertex(at.X(i), at.Y(i), at.HasZ && double.IsFinite(at.Z(i)) ? at.Z(i) : 0, at.HasM ? at.M(i) : double.NaN);
        }

        return places;
    }

    /// <summary>It as a feature's shape.</summary>
    /// <returns>Lines with heights and measures; null when it is empty.</returns>
    public MultiLineString? ToShape()
    {
        if (IsEmpty)
        {
            return null;
        }

        List<LineString> lines = [];

        foreach (IReadOnlyList<RouteVertex> part in Parts)
        {
            double[] xy = new double[part.Count * 2];
            double[] z = new double[part.Count];
            double[] m = new double[part.Count];

            for (int i = 0; i < part.Count; i++)
            {
                (xy[2 * i], xy[(2 * i) + 1], z[i], m[i]) = (part[i].X, part[i].Y, part[i].Z, part[i].M);
            }

            lines.Add(new LineString(XySequence.Wrap(xy, z, m)));
        }

        return new MultiLineString(lines);
    }

    /// <summary>It the other way round.</summary>
    /// <returns>A line whose first place is this one's last.</returns>
    public RouteLine Turned() => new(Parts.Reverse().Select(p => (IReadOnlyList<RouteVertex>)[.. p.Reverse()]));

    /// <summary>It with other measures.</summary>
    /// <param name="measure">A measure out of the one there was.</param>
    /// <returns>It.</returns>
    public RouteLine Measured(Func<double, double> measure) =>
        new(Parts.Select(p => (IReadOnlyList<RouteVertex>)[.. p.Select(v => v with { M = measure(v.M) })]));

    /// <summary>Its parts with another's after them.</summary>
    /// <param name="other">The other.</param>
    /// <returns>Both.</returns>
    public RouteLine With(RouteLine other)
    {
        ArgumentNullException.ThrowIfNull(other);
        return new RouteLine(Parts.Concat(other.Parts));
    }

    // ---- putting a route together ------------------------------------------------------------------------------------

    /// <summary>
    /// Lines joined where the end of one is the end of exactly one other; a part ends at a gap and where more than two ends meet.
    /// </summary>
    /// <param name="lines">Them.</param>
    /// <param name="tolerance">How near two ends are one.</param>
    /// <returns>The parts, the first line's first, and going its way.</returns>
    public static RouteLine Joined(IEnumerable<RouteLine> lines, double tolerance)
    {
        ArgumentNullException.ThrowIfNull(lines);
        List<IReadOnlyList<RouteVertex>> pieces = [.. lines.SelectMany(l => l.Parts)];
        List<(double X, double Y)> nodes = [];
        List<int> degree = [];
        int[] from = new int[pieces.Count];
        int[] to = new int[pieces.Count];

        for (int i = 0; i < pieces.Count; i++)
        {
            from[i] = Node(pieces[i][0]);
            to[i] = Node(pieces[i][^1]);
        }

        bool[] used = new bool[pieces.Count];
        List<IReadOnlyList<RouteVertex>> joined = [];

        for (int first = 0; first < pieces.Count; first++)
        {
            if (used[first])
            {
                continue;
            }

            used[first] = true;
            LinkedList<(int Piece, bool Turned)> run = new([(first, false)]);
            (int head, int tail) = (from[first], to[first]);

            while (head != tail && degree[tail] == 2 && Next(tail) is { } next)
            {
                bool turned = from[next] != tail;
                run.AddLast((next, turned));
                tail = turned ? from[next] : to[next];
            }

            while (head != tail && degree[head] == 2 && Next(head) is { } previous)
            {
                bool turned = to[previous] != head;
                run.AddFirst((previous, turned));
                head = turned ? to[previous] : from[previous];
            }

            List<RouteVertex> all = [];

            foreach ((int piece, bool turned) in run)
            {
                IEnumerable<RouteVertex> places = turned ? pieces[piece].Reverse() : pieces[piece];
                all.AddRange(all.Count == 0 ? places : places.Skip(1));
            }

            joined.Add(all);
        }

        return new RouteLine(joined);

        int? Next(int node)
        {
            for (int i = 0; i < pieces.Count; i++)
            {
                if (!used[i] && from[i] != to[i] && (from[i] == node || to[i] == node))
                {
                    used[i] = true;
                    return i;
                }
            }

            return null;
        }

        int Node(RouteVertex at)
        {
            for (int i = 0; i < nodes.Count; i++)
            {
                if (Math.Abs(nodes[i].X - at.X) <= tolerance && Math.Abs(nodes[i].Y - at.Y) <= tolerance)
                {
                    degree[i]++;
                    return i;
                }
            }

            nodes.Add((at.X, at.Y));
            degree.Add(1);
            return nodes.Count - 1;
        }
    }

    /// <summary>
    /// A route out of its joined parts and its calibration points: each part turned the way its measures grow, the parts in the order
    /// of their measures, a place added where a point falls between two, and every place measured.
    /// </summary>
    /// <param name="points">The calibration points.</param>
    /// <param name="tolerance">How near a point must be.</param>
    /// <param name="off">The points that do not lie on it.</param>
    /// <returns>The route.</returns>
    public RouteLine Calibrated(IReadOnlyList<Calibration> points, double tolerance, out IReadOnlyList<Calibration> off)
    {
        ArgumentNullException.ThrowIfNull(points);
        RouteLine turned = Oriented(points, tolerance);
        List<(RoutePlace At, double M)> placed = [];
        List<Calibration> missing = [];
        (int, double) last = (-1, double.NegativeInfinity);

        // By measure, each at the first place that is not before the last one's, so that the start and the end of a loop are told apart.
        foreach (Calibration point in points.OrderBy(p => p.At.M))
        {
            IReadOnlyList<RoutePlace> near = turned.Near(point.At.X, point.At.Y, tolerance);

            if (near.Count == 0)
            {
                missing.Add(point);
                continue;
            }

            RoutePlace at = near.Any(n => (n.Part, n.Along).CompareTo(last) >= 0)
                ? near.First(n => (n.Part, n.Along).CompareTo(last) >= 0)
                : near.MinBy(n => n.Offset);
            placed.Add((at, point.At.M));
            last = (at.Part, at.Along);
        }

        off = missing;
        placed.Sort((a, b) => (a.At.Part, a.At.Along).CompareTo((b.At.Part, b.At.Along)));

        if (placed.Count == 0)
        {
            return turned.Measured(_ => double.NaN);
        }

        List<IReadOnlyList<RouteVertex>> measured = [];

        for (int p = 0; p < turned.Parts.Count; p++)
        {
            IReadOnlyList<RouteVertex> part = turned.Parts[p];
            double[] along = turned._along[p];
            List<RouteVertex> places = [part[0] with { M = Measure(p, along[0]) }];

            for (int i = 1; i < part.Count; i++)
            {
                foreach (double inside in placed.Where(c => c.At.Part == p && c.At.Along > along[i - 1] + 1e-9 && c.At.Along < along[i] - 1e-9)
                             .Select(c => c.At.Along).Distinct())
                {
                    places.Add(part[i - 1].Towards(part[i], (inside - along[i - 1]) / (along[i] - along[i - 1])) with { M = Measure(p, inside) });
                }

                places.Add(part[i] with { M = Measure(p, along[i]) });
            }

            measured.Add(places);
        }

        return new RouteLine(measured);

        double Measure(int part, double along)
        {
            foreach ((RoutePlace at, double m) in placed)
            {
                if (at.Part == part && Math.Abs(at.Along - along) < 1e-9)
                {
                    return m;
                }
            }

            int after = placed.FindIndex(c => (c.At.Part, c.At.Along).CompareTo((part, along)) > 0);

            if (placed.Count == 1)
            {
                return placed[0].M + (along - placed[0].At.Along);
            }

            int second = after < 0 ? placed.Count - 1 : Math.Max(after, 1);
            (double d0, double m0) = (placed[second - 1].At.Along, placed[second - 1].M);
            (double d1, double m1) = (placed[second].At.Along, placed[second].M);
            return d1 == d0 ? m0 + (after > 0 ? 0 : along - d0) : m0 + ((along - d0) * (m1 - m0) / (d1 - d0));
        }
    }

    /// <summary>
    /// The parts each turned so that the points on it grow along it, and in the order of their smallest measure. A part with no
    /// point keeps its direction and comes after the others.
    /// </summary>
    private RouteLine Oriented(IReadOnlyList<Calibration> points, double tolerance)
    {
        List<(int Rank, double M, int Order, IReadOnlyList<RouteVertex> Part)> keyed = [];

        for (int k = 0; k < Parts.Count; k++)
        {
            RouteLine alone = new([Parts[k]]);
            List<(double Along, double M)> on = [];

            foreach (Calibration point in points)
            {
                IReadOnlyList<RoutePlace> near = alone.Near(point.At.X, point.At.Y, tolerance);

                if (near.Count == 1)
                {
                    on.Add((near[0].Along, point.At.M));
                }
            }

            if (on.Count == 0)
            {
                keyed.Add((1, 0, k, Parts[k]));
                continue;
            }

            double alongMean = on.Average(o => o.Along);
            double measureMean = on.Average(o => o.M);
            bool turn = on.Sum(o => (o.Along - alongMean) * (o.M - measureMean)) < 0;
            keyed.Add((0, on.Min(o => o.M), k, turn ? [.. Parts[k].Reverse()] : Parts[k]));
        }

        return new RouteLine(keyed.OrderBy(k => k.Rank).ThenBy(k => k.M).ThenBy(k => k.Order).Select(k => k.Part));
    }

    // ---- reading it --------------------------------------------------------------------------------------------------

    /// <summary>Every place of the route near a point, in the route's order; a corner answers once.</summary>
    /// <param name="x">Across.</param>
    /// <param name="y">Up.</param>
    /// <param name="tolerance">How near.</param>
    /// <returns>The places.</returns>
    public IReadOnlyList<RoutePlace> Near(double x, double y, double tolerance)
    {
        List<RoutePlace> near = [];

        for (int p = 0; p < Parts.Count; p++)
        {
            IReadOnlyList<RouteVertex> part = Parts[p];

            for (int i = 0; i + 1 < part.Count; i++)
            {
                (RouteVertex a, RouteVertex b) = (part[i], part[i + 1]);
                (double dx, double dy) = (b.X - a.X, b.Y - a.Y);
                double span = (dx * dx) + (dy * dy);
                double t = span == 0 ? 0 : Math.Clamp((((x - a.X) * dx) + ((y - a.Y) * dy)) / span, 0, 1);
                double offset = Math.Sqrt(Math.Pow(a.X + (t * dx) - x, 2) + Math.Pow(a.Y + (t * dy) - y, 2));

                if (offset > tolerance)
                {
                    continue;
                }

                RoutePlace here = new(p, i, t, _along[p][i] + (t * (_along[p][i + 1] - _along[p][i])), offset);

                // Two segments that meet near the point are one place, and the nearer of the two is it.
                if (near.Count > 0 && near[^1].Part == p && near[^1].Segment == i - 1 && here.Along - near[^1].Along <= Math.Max(tolerance, 1e-9) * 2)
                {
                    near[^1] = near[^1].Offset <= offset ? near[^1] with { Segment = near[^1].Segment } : here;
                }
                else
                {
                    near.Add(here);
                }
            }
        }

        return near;
    }

    /// <summary>The nearest place to a point; null when none is near enough.</summary>
    /// <param name="x">Across.</param>
    /// <param name="y">Up.</param>
    /// <param name="tolerance">How near.</param>
    /// <returns>It.</returns>
    public RoutePlace? Nearest(double x, double y, double tolerance)
    {
        IReadOnlyList<RoutePlace> near = Near(x, y, tolerance);
        return near.Count == 0 ? null : near.MinBy(n => n.Offset);
    }

    /// <summary>What is at a place.</summary>
    /// <param name="at">The place.</param>
    /// <returns>Where it is and its measure.</returns>
    public RouteVertex At(RoutePlace at) => Parts[at.Part][at.Segment].Towards(Parts[at.Part][at.Segment + 1], at.T);

    /// <summary>The first place in the route's order that has a measure.</summary>
    /// <param name="measure">The measure.</param>
    /// <returns>It, or null when the route does not reach it or a gap holds it.</returns>
    public RouteVertex? At(double measure) => Everywhere(measure).Select(v => (RouteVertex?)v).FirstOrDefault();

    /// <summary>Every place that has a measure: two where a gap keeps the measure.</summary>
    /// <param name="measure">The measure.</param>
    /// <returns>Them.</returns>
    public IEnumerable<RouteVertex> Everywhere(double measure)
    {
        foreach (IReadOnlyList<RouteVertex> part in Parts)
        {
            RouteVertex? last = null;

            for (int i = 0; i + 1 < part.Count; i++)
            {
                (double m0, double m1) = (part[i].M, part[i + 1].M);

                if (double.IsNaN(m0) || double.IsNaN(m1) || measure < Math.Min(m0, m1) - 1e-9 || measure > Math.Max(m0, m1) + 1e-9)
                {
                    continue;
                }

                RouteVertex found = part[i].Towards(part[i + 1], m1 == m0 ? 0 : Math.Clamp((measure - m0) / (m1 - m0), 0, 1)) with { M = measure };

                if (last is not { } before || before.Flat(found) > 1e-9)
                {
                    yield return found;
                }

                last = found;
            }
        }
    }

    /// <summary>The route between two distances from its start.</summary>
    /// <param name="from">The smaller.</param>
    /// <param name="to">The greater.</param>
    /// <returns>It, gaps kept.</returns>
    public RouteLine Along(double from, double to) => Cut((p, i) => (_along[p][i], _along[p][i + 1]), from, to);

    /// <summary>The route between two measures, going the route's way.</summary>
    /// <param name="a">One.</param>
    /// <param name="b">The other.</param>
    /// <returns>It; empty when the route does not reach them.</returns>
    public RouteLine Between(double a, double b) => Cut((p, i) => (Parts[p][i].M, Parts[p][i + 1].M), Math.Min(a, b), Math.Max(a, b));

    private RouteLine Cut(Func<int, int, (double, double)> value, double lo, double hi)
    {
        List<IReadOnlyList<RouteVertex>> found = [];

        for (int p = 0; p < Parts.Count; p++)
        {
            List<RouteVertex> run = [];

            for (int i = 0; i + 1 < Parts[p].Count; i++)
            {
                (double v0, double v1) = value(p, i);
                (double least, double most) = (Math.Min(v0, v1), Math.Max(v0, v1));

                if (double.IsNaN(v0) || double.IsNaN(v1) || most < lo || least > hi || (most > least && (most == lo || least == hi)))
                {
                    Close();
                    continue;
                }

                double t0 = v1 == v0 ? 0 : Math.Clamp(((v1 > v0 ? lo : hi) - v0) / (v1 - v0), 0, 1);
                double t1 = v1 == v0 ? 1 : Math.Clamp(((v1 > v0 ? hi : lo) - v0) / (v1 - v0), 0, 1);
                (RouteVertex a, RouteVertex b) = (Parts[p][i], Parts[p][i + 1]);

                if (t0 > 0 || run.Count == 0)
                {
                    Close();
                    run.Add(t0 == 0 ? a : a.Towards(b, t0));
                }

                run.Add(t1 == 1 ? b : a.Towards(b, t1));

                if (t1 < 1)
                {
                    Close();
                }
            }

            Close();

            void Close()
            {
                if (run.Count >= 2 && run.Zip(run.Skip(1)).Any(s => s.First.Far(s.Second) > 0))
                {
                    found.Add([.. run]);
                }

                run.Clear();
            }
        }

        return new RouteLine(found);
    }

    /// <summary>Whether its measures reach both ends of a stretch.</summary>
    /// <param name="a">One end.</param>
    /// <param name="b">The other.</param>
    /// <returns>Whether they do.</returns>
    public bool Reaches(double a, double b) =>
        Range is { } range && range.From - 1e-6 <= Math.Min(a, b) && Math.Max(a, b) <= range.To + 1e-6;

    /// <summary>The distance from the start at a measure; null when the route does not reach it.</summary>
    /// <param name="measure">The measure.</param>
    /// <returns>It.</returns>
    public double? AlongAt(double measure)
    {
        for (int p = 0; p < Parts.Count; p++)
        {
            for (int i = 0; i + 1 < Parts[p].Count; i++)
            {
                (double m0, double m1) = (Parts[p][i].M, Parts[p][i + 1].M);

                if (measure >= Math.Min(m0, m1) - 1e-9 && measure <= Math.Max(m0, m1) + 1e-9)
                {
                    double t = m1 == m0 ? 0 : Math.Clamp((measure - m0) / (m1 - m0), 0, 1);
                    return _along[p][i] + (t * (_along[p][i + 1] - _along[p][i]));
                }
            }
        }

        return null;
    }

    /// <summary>
    /// Where another line lies on this route: the stretches of this route's length within the tolerance of the other. A stretch goes
    /// on over a gap of the route when the other line is there on both its sides.
    /// </summary>
    /// <param name="other">The other line.</param>
    /// <param name="tolerance">How near.</param>
    /// <returns>Stretches of distance along the route, in its order.</returns>
    public IReadOnlyList<Stretch> Shared(RouteLine other, double tolerance)
    {
        ArgumentNullException.ThrowIfNull(other);
        List<Stretch> found = [];

        for (int p = 0; p < Parts.Count; p++)
        {
            for (int i = 0; i + 1 < Parts[p].Count; i++)
            {
                (RouteVertex a, RouteVertex b) = (Parts[p][i], Parts[p][i + 1]);
                double flat = a.Flat(b);

                if (flat == 0)
                {
                    continue;
                }

                foreach (IReadOnlyList<RouteVertex> part in other.Parts)
                {
                    for (int j = 0; j + 1 < part.Count; j++)
                    {
                        if (Beside(a, b, flat, part[j], part[j + 1], tolerance) is { } beside)
                        {
                            double span = _along[p][i + 1] - _along[p][i];
                            found.Add(new Stretch(_along[p][i] + (beside.From * span), _along[p][i] + (beside.To * span)));
                        }
                    }
                }
            }
        }

        return [.. Merged(found, Math.Max(tolerance, 1e-9)).Where(s => s.Length > tolerance)];
    }

    /// <summary>The part of segment ab, 0 to 1, that is within a distance of segment cd; null when none is.</summary>
    private static Stretch? Beside(RouteVertex a, RouteVertex b, double flat, RouteVertex c, RouteVertex d, double tolerance)
    {
        (double ux, double uy) = ((b.X - a.X) / flat, (b.Y - a.Y) / flat);
        (double c0, double c1) = (((c.X - a.X) * ux) + ((c.Y - a.Y) * uy), ((c.Y - a.Y) * ux) - ((c.X - a.X) * uy));
        (double d0, double d1) = (((d.X - a.X) * ux) + ((d.Y - a.Y) * uy), ((d.Y - a.Y) * ux) - ((d.X - a.X) * uy));

        if (c0 > d0)
        {
            (c0, c1, d0, d1) = (d0, d1, c0, c1);
        }

        // Where the other segment is within the tolerance across, as a stretch along this one.
        (double from, double to) = (c0, d0);

        if (d0 - c0 <= 1e-12)
        {
            return null;
        }

        double slope = (d1 - c1) / (d0 - c0);

        if (Math.Abs(slope) < 1e-12)
        {
            if (Math.Abs(c1) > tolerance)
            {
                return null;
            }
        }
        else
        {
            double one = c0 + ((-tolerance - c1) / slope);
            double two = c0 + ((tolerance - c1) / slope);
            (from, to) = (Math.Max(from, Math.Min(one, two)), Math.Min(to, Math.Max(one, two)));
        }

        // A line that only crosses is within the tolerance for a moment and is not beside it.
        if (Math.Abs(slope) > 0.5)
        {
            return null;
        }

        (from, to) = (Math.Max(from, 0), Math.Min(to, flat));
        return to > from ? new Stretch(from / flat, to / flat) : null;
    }

    /// <summary>Stretches put in order, and those that touch made one.</summary>
    /// <param name="stretches">Them.</param>
    /// <param name="gap">How far apart two may be and still touch.</param>
    /// <returns>The fewest there are.</returns>
    public static IReadOnlyList<Stretch> Merged(IEnumerable<Stretch> stretches, double gap)
    {
        List<Stretch> merged = [];

        foreach (Stretch s in stretches.OrderBy(s => s.From).ThenBy(s => s.To))
        {
            if (merged.Count > 0 && s.From <= merged[^1].To + gap)
            {
                merged[^1] = merged[^1] with { To = Math.Max(merged[^1].To, s.To) };
            }
            else
            {
                merged.Add(s);
            }
        }

        return merged;
    }

    /// <summary>What of a stretch is in none of others.</summary>
    /// <param name="whole">The stretch.</param>
    /// <param name="others">The others.</param>
    /// <returns>What is left.</returns>
    public static IReadOnlyList<Stretch> Without(Stretch whole, IEnumerable<Stretch> others)
    {
        List<Stretch> left = [];
        double at = whole.From;

        foreach (Stretch o in Merged(others, 0))
        {
            if (o.To <= at)
            {
                continue;
            }

            if (o.From >= whole.To)
            {
                break;
            }

            if (o.From > at)
            {
                left.Add(new Stretch(at, o.From));
            }

            at = Math.Max(at, o.To);
        }

        if (at < whole.To)
        {
            left.Add(whole with { From = at });
        }

        return left;
    }

    /// <summary>The measures where another line lies on this route.</summary>
    /// <param name="other">The other line.</param>
    /// <param name="tolerance">How near.</param>
    /// <returns>Stretches of measure, the smaller first.</returns>
    public IReadOnlyList<Stretch> Locate(RouteLine other, double tolerance)
    {
        List<Stretch> found = [];

        foreach (Stretch s in Shared(other, tolerance))
        {
            if (Along(s.From, s.To).Range is { } range)
            {
                found.Add(range);
            }
        }

        return [.. found.OrderBy(s => s.From)];
    }
}
