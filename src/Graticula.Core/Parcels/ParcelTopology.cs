using System;
using System.Collections.Generic;
using System.IO;
using System.IO.Compression;
using System.Linq;
using Graticula.Geometries;

namespace Graticula.Parcels;

/// <summary>The rules a parcel fabric keeps, by the number ArcGIS's public enumeration of topology rules gives each — ADR-371 §5.5.</summary>
public enum ParcelRule
{
    /// <summary>Two parcels of a type do not cover the same ground.</summary>
    AreaNoOverlap = 3,

    /// <summary>A line of a parcel type lies on the boundary of a parcel of the type.</summary>
    LineCoveredByAreaBoundary = 10,

    /// <summary>A line's end meets another line of its type.</summary>
    LineNoDangles = 21,

    /// <summary>No two points are in one place.</summary>
    PointDisjoint = 34,

    /// <summary>A parcel's boundary has lines of its type all along it.</summary>
    AreaBoundaryCoveredByLine = 37,

    /// <summary>A line does not run over itself.</summary>
    LineNoSelfOverlap = 39,

    /// <summary>A line does not cross or touch itself.</summary>
    LineNoSelfIntersect = 40,

    /// <summary>There is a point where a line ends.</summary>
    LineEndpointCoveredByPoint = 42,
}

/// <summary>A feature that breaks a rule.</summary>
/// <param name="Rule">The rule.</param>
/// <param name="Row">The feature.</param>
/// <param name="Other">The layer of the features it should have agreed with; 0 for the feature's own.</param>
/// <param name="Shape">Where.</param>
/// <param name="With">The other feature, where there is one.</param>
public sealed record ParcelFault(ParcelRule Rule, ParcelRow Row, int Other, Geometry Shape, ParcelRow? With = null)
{
    /// <summary>The rule in words, as ArcGIS puts it.</summary>
    public string Message => Rule switch
    {
        ParcelRule.AreaNoOverlap => "Parcels must not overlap.",
        ParcelRule.LineCoveredByAreaBoundary => "Lines must be covered by boundary.",
        ParcelRule.LineNoDangles => "Boundary lines must not have dangles.",
        ParcelRule.PointDisjoint => "Points must be disjoint.",
        ParcelRule.AreaBoundaryCoveredByLine => "Boundary must be covered by lines.",
        ParcelRule.LineNoSelfOverlap => "Boundary must not self-overlap.",
        ParcelRule.LineNoSelfIntersect => "Boundary lines must not self-intersect.",
        _ => "Boundary lines must be covered by point.",
    };
}

/// <summary>A feature that changed since it was last validated.</summary>
/// <param name="LayerId">Its layer.</param>
/// <param name="Id">Its global id.</param>
/// <param name="Before">The box it was in, or null when it was not there.</param>
/// <param name="After">The box it is in, or null when it is gone.</param>
public sealed record ParcelDirty(
    int LayerId, Guid Id, (double XMin, double YMin, double XMax, double YMax)? Before, (double XMin, double YMin, double XMax, double YMax)? After);

/// <summary>What a fabric's current features were when they were validated: a mark of each one's shape, and its box.</summary>
public sealed class ParcelSnapshot
{
    private const int Version = 1;

    private readonly Dictionary<(int Layer, Guid Id), (ulong Mark, double XMin, double YMin, double XMax, double YMax)> _marks = [];

    /// <summary>How many features it has.</summary>
    public int Count => _marks.Count;

    /// <summary>Whether a feature is among them.</summary>
    /// <param name="layerId">Its layer.</param>
    /// <param name="id">Its global id.</param>
    /// <returns>Whether it is.</returns>
    public bool Has(int layerId, Guid id) => _marks.ContainsKey((layerId, id));

    /// <summary>Marks a feature, when it is current and has a shape.</summary>
    /// <param name="row">The feature.</param>
    public void Put(ParcelRow row)
    {
        ArgumentNullException.ThrowIfNull(row);

        if (row.IsCurrent && ParcelMeasures.Box(row.Shape) is { } b)
        {
            _marks[(row.LayerId, row.Id)] = (Mark(row), b.XMin, b.YMin, b.XMax, b.YMax);
        }
    }

    private static ulong Mark(ParcelRow row)
    {
        ulong mark = 14695981039346656037;

        void Take(double value) => mark = unchecked((mark ^ (ulong)BitConverter.DoubleToInt64Bits(value)) * 1099511628211);

        void Each(XySequence s)
        {
            for (int i = 0; i < s.Count; i++)
            {
                Take(s.X(i));
                Take(s.Y(i));
            }

            Take(s.Count);
        }

        switch (row.Shape)
        {
            case Point p:
                Take(p.X);
                Take(p.Y);
                break;
            case LineString l:
                Each(l.Coordinates);
                break;
            case MultiLineString m:
                foreach (LineString l in m.Parts)
                {
                    Each(l.Coordinates);
                }

                break;
            default:
                foreach (LinearRing r in ParcelMeasures.Rings(row.Shape))
                {
                    Each(r.Coordinates);
                }

                break;
        }

        return mark;
    }

    private (double, double, double, double)? Box((int, Guid) key) => _marks.TryGetValue(key, out var m) ? (m.XMin, m.YMin, m.XMax, m.YMax) : null;

    /// <summary>What differs in another.</summary>
    /// <param name="now">The other, later.</param>
    /// <returns>The features.</returns>
    public IReadOnlyList<ParcelDirty> Changed(ParcelSnapshot now)
    {
        ArgumentNullException.ThrowIfNull(now);
        List<ParcelDirty> all = [];

        foreach (((int Layer, Guid Id) key, (ulong Mark, double, double, double, double) is_) in now._marks)
        {
            if (!_marks.TryGetValue(key, out (ulong Mark, double, double, double, double) was) || was.Mark != is_.Mark)
            {
                all.Add(new ParcelDirty(key.Layer, key.Id, Box(key), now.Box(key)));
            }
        }

        all.AddRange(_marks.Keys.Where(k => !now._marks.ContainsKey(k)).Select(k => new ParcelDirty(k.Layer, k.Id, Box(k), null)));
        return all;
    }

    /// <summary>This one, with some features as they are in another.</summary>
    /// <param name="now">The other.</param>
    /// <param name="taken">The features.</param>
    /// <returns>A new one.</returns>
    public ParcelSnapshot With(ParcelSnapshot now, IEnumerable<ParcelDirty> taken)
    {
        ArgumentNullException.ThrowIfNull(now);
        ArgumentNullException.ThrowIfNull(taken);
        ParcelSnapshot made = new();

        foreach ((var key, var mark) in _marks)
        {
            made._marks[key] = mark;
        }

        foreach (ParcelDirty one in taken)
        {
            if (now._marks.TryGetValue((one.LayerId, one.Id), out var mark))
            {
                made._marks[(one.LayerId, one.Id)] = mark;
            }
            else
            {
                made._marks.Remove((one.LayerId, one.Id));
            }
        }

        return made;
    }

    /// <summary>Of what differs from this in some rows, what another snapshot has as the rows are: it was validated there.</summary>
    /// <param name="now">The rows as they are.</param>
    /// <param name="other">Where they came from.</param>
    /// <returns>The features.</returns>
    public IReadOnlyList<ParcelDirty> Known(ParcelSnapshot now, ParcelSnapshot other)
    {
        ArgumentNullException.ThrowIfNull(now);
        ArgumentNullException.ThrowIfNull(other);
        return [.. Changed(now).Where(d => now._marks.TryGetValue((d.LayerId, d.Id), out var is_)
            ? other._marks.TryGetValue((d.LayerId, d.Id), out var theirs) && theirs.Mark == is_.Mark : !other._marks.ContainsKey((d.LayerId, d.Id)))];
    }

    /// <summary>It as the store keeps it.</summary>
    /// <returns>The bytes.</returns>
    public byte[] Write()
    {
        using MemoryStream buffer = new();

        using (BrotliStream packed = new(buffer, CompressionLevel.Fastest, leaveOpen: true))
        using (BinaryWriter writer = new(packed))
        {
            writer.Write(Version);
            writer.Write(_marks.Count);

            foreach (((int layer, Guid id), (ulong mark, double x1, double y1, double x2, double y2)) in _marks)
            {
                writer.Write(layer);
                writer.Write(id.ToByteArray());
                writer.Write(mark);
                writer.Write(x1);
                writer.Write(y1);
                writer.Write(x2);
                writer.Write(y2);
            }
        }

        return buffer.ToArray();
    }

    /// <summary>Reads what was kept.</summary>
    /// <param name="body">The bytes.</param>
    /// <returns>It.</returns>
    public static ParcelSnapshot Read(byte[] body)
    {
        using MemoryStream buffer = new(body);
        using BrotliStream packed = new(buffer, CompressionMode.Decompress);
        using BinaryReader reader = new(packed);
        ParcelSnapshot read = new();

        if (reader.ReadInt32() != Version)
        {
            // Another writing of it: nothing is known to be validated, which a validation puts right.
            return read;
        }

        for (int left = reader.ReadInt32(); left > 0; left--)
        {
            (int layer, Guid id) = (reader.ReadInt32(), new Guid(reader.ReadBytes(16)));
            read._marks[(layer, id)] = (reader.ReadUInt64(), reader.ReadDouble(), reader.ReadDouble(), reader.ReadDouble(), reader.ReadDouble());
        }

        return read;
    }
}

/// <summary>The rules of a parcel fabric, asked of its current features — ADR-371 §5.5.</summary>
public static class ParcelTopology
{
    /// <summary>What breaks a rule.</summary>
    /// <param name="sheet">The fabric's features, or all of those around the tested ones.</param>
    /// <param name="tested">Which features are asked about; null for all.</param>
    /// <returns>The faults.</returns>
    public static IReadOnlyList<ParcelFault> Check(ParcelSheet sheet, IReadOnlySet<(int Layer, Guid Id)>? tested)
    {
        ArgumentNullException.ThrowIfNull(sheet);
        ParcelDefinition fabric = sheet.Definition;
        double near = fabric.Tolerance;
        List<ParcelFault> all = [];
        bool Asked(ParcelRow row) => tested?.Contains((row.LayerId, row.Id)) ?? true;
        Places points = new(near);

        foreach (ParcelRow point in sheet.Of(fabric.PointsLayerId).Where(p => p.IsCurrent && p.Shape is Point { IsEmpty: false }))
        {
            points.Put(((Point)point.Shape!).X, ((Point)point.Shape!).Y, point);
        }

        foreach (ParcelRow point in sheet.Of(fabric.PointsLayerId).Where(p => p.IsCurrent && p.Shape is Point { IsEmpty: false } && Asked(p)))
        {
            Point at = (Point)point.Shape!;

            if (points.At(at.X, at.Y).Any(o => o != point))
            {
                all.Add(new ParcelFault(ParcelRule.PointDisjoint, point, 0, new Point(at.X, at.Y)));
            }
        }

        foreach (ParcelType type in fabric.Types)
        {
            Type(sheet, type, Asked, points, near, all);
        }

        return all;
    }

    private static void Type(ParcelSheet sheet, ParcelType type, Func<ParcelRow, bool> asked, Places points, double near, List<ParcelFault> all)
    {
        ParcelRow[] lines = [.. sheet.Of(type.LineLayerId).Where(l => l.IsCurrent && ParcelMeasures.Run(l.Shape) is not null)];
        ParcelRow[] parcels = [.. sheet.Of(type.PolygonLayerId).Where(p => p.IsCurrent)];
        (ParcelRow Parcel, LinearRing Ring)[] rings = [.. parcels.SelectMany(p => ParcelMeasures.Rings(p.Shape).Select(r => (p, r)))];

        if (!lines.Any(asked) && !parcels.Any(asked))
        {
            return;
        }

        ParcelPlane plane = ParcelPlane.Of([.. rings.Select(r => r.Ring.Coordinates), .. lines.Select(l => ParcelMeasures.Run(l.Shape)!.Value)], near);

        // A seed stands for a parcel and is none: it covers no line, and as long as it is there its own edge has none.
        bool[] bounded = new bool[plane.EdgeCount], lined = new bool[plane.EdgeCount];
        int[] meets = new int[plane.NodeCount];

        for (int r = 0; r < rings.Length; r++)
        {
            foreach (int h in rings[r].Parcel.IsSeed ? [] : plane.Paths[r])
            {
                bounded[h >> 1] = true;
            }
        }

        for (int l = 0; l < lines.Length; l++)
        {
            foreach (int node in Nodes(plane, plane.Paths[rings.Length + l]).Distinct())
            {
                meets[node]++;
            }

            foreach (int h in plane.Paths[rings.Length + l])
            {
                lined[h >> 1] = true;
            }
        }

        for (int l = 0; l < lines.Length; l++)
        {
            ParcelRow line = lines[l];
            int[] halves = plane.Paths[rings.Length + l];

            if (halves.Length == 0 || !asked(line))
            {
                continue;
            }

            int[] nodes = Nodes(plane, halves);
            bool closed = nodes[0] == nodes[^1];

            foreach (int end in closed ? [nodes[0]] : (int[])[nodes[0], nodes[^1]])
            {
                (double x, double y) = plane.At(end);

                if (!points.At(x, y).Any())
                {
                    all.Add(new ParcelFault(ParcelRule.LineEndpointCoveredByPoint, line, sheet.Definition.PointsLayerId, new Point(x, y)));
                }

                if (!closed && meets[end] < 2)
                {
                    all.Add(new ParcelFault(ParcelRule.LineNoDangles, line, 0, new Point(x, y)));
                }
            }

            HashSet<int> seen = [];
            int[] twice = [.. halves.Where(h => !seen.Add(h >> 1))];

            if (twice.Length > 0)
            {
                all.Add(new ParcelFault(ParcelRule.LineNoSelfOverlap, line, 0, Lines(plane, twice)));
            }

            HashSet<int> passed = [], over = [.. twice.SelectMany(h => (int[])[plane.From(h), plane.To(h)])];

            foreach (int node in nodes[..^1].Append(closed ? -1 : nodes[^1]).Where(n => n >= 0 && !passed.Add(n) && !over.Contains(n)).Distinct())
            {
                (double x, double y) = plane.At(node);
                all.Add(new ParcelFault(ParcelRule.LineNoSelfIntersect, line, 0, new Point(x, y)));
            }

            if (halves.Any(h => !bounded[h >> 1]))
            {
                all.Add(new ParcelFault(ParcelRule.LineCoveredByAreaBoundary, line, type.PolygonLayerId, Lines(plane, halves.Where(h => !bounded[h >> 1]))));
            }
        }

        foreach (IGrouping<ParcelRow, int> parcel in rings.Select((r, i) => (r.Parcel, i)).GroupBy(r => r.Parcel, r => r.i))
        {
            int[] bare = asked(parcel.Key) ? [.. parcel.SelectMany(r => plane.Paths[r]).Where(h => !lined[h >> 1])] : [];

            if (bare.Length > 0)
            {
                all.Add(new ParcelFault(ParcelRule.AreaBoundaryCoveredByLine, parcel.Key, type.LineLayerId, Lines(plane, bare)));
            }
        }

        if (!type.Strata)
        {
            Overlaps(plane, rings, asked, all);
        }
    }

    /// <summary>
    /// The ground that two parcels of a type cover both. One fault for each pair, on the smaller parcel: an edit of either is at its
    /// boundary, so that the fault is asked about again whichever of them is corrected.
    /// </summary>
    private static void Overlaps(ParcelPlane plane, (ParcelRow Parcel, LinearRing Ring)[] rings, Func<ParcelRow, bool> asked, List<ParcelFault> all)
    {
        (ParcelRow Parcel, int[] Halves)[] parcels =
            [.. rings.Select((r, i) => (r.Parcel, i)).Where(r => !r.Parcel.IsSeed).GroupBy(r => r.Parcel, r => r.i).Select(g => (g.Key, (int[])[.. g.SelectMany(r => plane.Paths[r])]))];
        Dictionary<(int, int), HashSet<int>> shared = [];
        int[][] covers = plane.Covers([.. parcels.Select(p => p.Halves)]);

        for (int face = 0; face < covers.Length; face++)
        {
            for (int a = 0; a < covers[face].Length; a++)
            {
                for (int b = a + 1; b < covers[face].Length; b++)
                {
                    if (!shared.TryGetValue((covers[face][a], covers[face][b]), out HashSet<int>? faces))
                    {
                        shared[(covers[face][a], covers[face][b])] = faces = [];
                    }

                    faces.Add(face);
                }
            }
        }

        foreach (((int a, int b), HashSet<int> faces) in shared)
        {
            (ParcelRow one, ParcelRow other) = (parcels[a].Parcel, parcels[b].Parcel);
            int order = Size(one).CompareTo(Size(other));

            if (order > 0 || (order == 0 && one.Id.CompareTo(other.Id) > 0))
            {
                (one, other) = (other, one);
            }

            if (asked(one) && plane.Assemble(faces) is { } shape)
            {
                all.Add(new ParcelFault(ParcelRule.AreaNoOverlap, one, 0, shape, other));
            }
        }

        static double Size(ParcelRow parcel) => ParcelMeasures.Box(parcel.Shape) is { } box ? (box.XMax - box.XMin) * (box.YMax - box.YMin) : 0;
    }

    private static int[] Nodes(ParcelPlane plane, int[] halves) => halves.Length == 0 ? [] : [plane.From(halves[0]), .. halves.Select(plane.To)];

    /// <summary>Halves as lines, each run of them one line.</summary>
    private static MultiLineString Lines(ParcelPlane plane, IEnumerable<int> halves)
    {
        List<List<int>> runs = [];

        foreach (int h in halves)
        {
            if (runs.Count == 0 || plane.To(runs[^1][^1]) != plane.From(h))
            {
                runs.Add([]);
            }

            runs[^1].Add(h);
        }

        return new MultiLineString([.. runs.Select(r => plane.Line(r))]);
    }

    /// <summary>Places found by where they are.</summary>
    private sealed class Places(double near)
    {
        private readonly double _cell = near * 2;
        private readonly Dictionary<(long, long), List<(double X, double Y, ParcelRow Row)>> _there = [];

        public void Put(double x, double y, ParcelRow row)
        {
            (long, long) key = ((long)Math.Floor(x / _cell), (long)Math.Floor(y / _cell));

            if (!_there.TryGetValue(key, out List<(double, double, ParcelRow)>? here))
            {
                _there[key] = here = [];
            }

            here.Add((x, y, row));
        }

        public IEnumerable<ParcelRow> At(double x, double y)
        {
            (long cx, long cy) = ((long)Math.Floor(x / _cell), (long)Math.Floor(y / _cell));

            for (long i = cx - 1; i <= cx + 1; i++)
            {
                for (long j = cy - 1; j <= cy + 1; j++)
                {
                    foreach ((double px, double py, ParcelRow row) in _there.TryGetValue((i, j), out List<(double X, double Y, ParcelRow Row)>? here) ? here : [])
                    {
                        if (Math.Pow(px - x, 2) + Math.Pow(py - y, 2) <= near * near * 1.0001)
                        {
                            yield return row;
                        }
                    }
                }
            }
        }
    }
}
