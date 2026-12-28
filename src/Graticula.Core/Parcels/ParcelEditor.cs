using System;
using System.Collections.Generic;
using System.Linq;
using Graticula.Geometries;

namespace Graticula.Parcels;

/// <summary>A feature an operation is given: its layer and its global id.</summary>
/// <param name="LayerId">The layer.</param>
/// <param name="Id">The global id.</param>
public readonly record struct ParcelRef(int LayerId, Guid Id);

/// <summary>What becomes of the ground two parcels share when one clips the other.</summary>
public enum ParcelClip
{
    /// <summary>What both cover stays; the rest goes.</summary>
    PreserveArea,

    /// <summary>What both cover goes; the rest stays.</summary>
    DiscardArea,

    /// <summary>Both stay, each a parcel.</summary>
    PreserveBothAreasSplit,
}

/// <summary>
/// The operations of a parcel fabric over the features that were read for them — ADR-371 §5.3. It writes nothing: what it changes is
/// in the sheet, for the caller to keep.
/// </summary>
/// <remarks>
/// <b>One rule holds the lines.</b> After an operation every parcel it made is bounded by lines, a line that bounds nothing any more is
/// ended, and a line that bounds only in part is replaced by its parts. A feature is ended by being retired by the operation's
/// record, or, without a record, by being deleted.
/// </remarks>
/// <param name="sheet">The features.</param>
public sealed partial class ParcelEditor(ParcelSheet sheet)
{
    private readonly HashSet<Guid> _records = [];
    private bool _building;

    private ParcelDefinition Fabric => sheet.Definition;

    private double Near => sheet.Definition.Tolerance;

    /// <summary>The records whose parcels changed, whose shapes and counts are to be made again.</summary>
    public IReadOnlyCollection<Guid> TouchedRecords => _records;

    // ------------------------------------------------------------------------------------------------ what every operation needs

    /// <summary>A parcel kind by the layer of its polygons, as clients name it.</summary>
    /// <param name="layerId">The layer.</param>
    /// <returns>It.</returns>
    /// <exception cref="ParcelException">The fabric has none.</exception>
    public ParcelType Type(int layerId) => Fabric.OfPolygons(layerId)
        ?? throw new ParcelException($"Layer {layerId} is not a parcel type. The types are {string.Join(", ", Fabric.Types.Select(t => $"{t.PolygonLayerId} ({t.Name})"))}.");

    private ParcelRow Row(ParcelRef one) => sheet.Find(one.LayerId, one.Id)
        ?? throw new ParcelException($"Layer {one.LayerId} has no feature {{{one.Id.ToString().ToUpperInvariant()}}}.");

    private ParcelRow Parcel(ParcelRef one)
    {
        Type(one.LayerId);
        ParcelRow row = Row(one);
        return row.IsSeed ? throw new ParcelException($"The parcel {Called(row)} is still a seed. Build it first.")
            : ParcelMeasures.Box(row.Shape) is null ? throw new ParcelException($"The parcel {Called(row)} has no shape.") : row;
    }

    private ParcelRow Current(ParcelRef one)
    {
        ParcelRow row = Parcel(one);
        return row.IsCurrent ? row : throw new ParcelException($"The parcel {Called(row)} is historic.");
    }

    private static string Called(ParcelRow row) =>
        row[ParcelField.Name]?.ToString() is { Length: > 0 } name ? $"'{name}'" : $"{{{row.Id.ToString().ToUpperInvariant()}}}";

    private ParcelRow Record(Guid id) => sheet.Find(Fabric.RecordsLayerId, id)
        ?? throw new ParcelException($"There is no record {{{id.ToString().ToUpperInvariant()}}}.");

    private void Touch(Guid? record)
    {
        if (record is { } id && id != Guid.Empty)
        {
            _records.Add(id);
        }
    }

    /// <summary>Ends a feature: retired by a record, or deleted without one.</summary>
    private void End(ParcelRow row, Guid? record)
    {
        if (record is { } id && !row.IsNew)
        {
            row[ParcelField.RetiredByRecord] = id;
            row[ParcelField.IsRetired] = 1;

            if (Fabric.OfPolygons(row.LayerId) is not null)
            {
                Touch(id);
            }

            return;
        }

        if (Fabric.OfPolygons(row.LayerId) is not null)
        {
            Touch(row.IdIn(ParcelField.CreatedByRecord));
            Touch(row.IdIn(ParcelField.RetiredByRecord));
        }

        ParcelSheet.Remove(row);
    }

    /// <summary>The constraint of a point that an adjustment may move: "XY free, Z constrained".</summary>
    public const int Free = 1;

    /// <summary>The constraint of a point that it may not: "XYZ constrained".</summary>
    public const int Fixed = 2;

    /// <summary>How good a direction is taken to be where nobody said, in seconds of arc.</summary>
    public const double DirectionAccuracy = 30;

    /// <summary>How good a distance is taken to be where nobody said, in metres.</summary>
    public const double DistanceAccuracy = 0.15;

    private static readonly string[] NotCarried =
    [
        ParcelField.CreatedByRecord, ParcelField.RetiredByRecord, ParcelField.CalculatedArea, ParcelField.MiscloseDistance, ParcelField.MiscloseRatio,
        ParcelField.IsSeed, ParcelField.IsRetired,
    ];

    /// <summary>Makes a parcel with the values of another, which are its owner's; the ones the fabric keeps itself are made again.</summary>
    private ParcelRow Make(int layerId, Geometry? shape, Guid? record, ParcelRow? like, IReadOnlyDictionary<string, object?>? overrides = null)
    {
        ParcelRow made = sheet.Add(layerId, shape);

        foreach ((string field, object? value) in like?.Values ?? new Dictionary<string, object?>())
        {
            if (value is not null && !NotCarried.Contains(field, StringComparer.OrdinalIgnoreCase))
            {
                made[field] = value;
            }
        }

        made[ParcelField.CreatedByRecord] = record ?? like?.IdIn(ParcelField.CreatedByRecord);
        made[ParcelField.IsSeed] = 0;
        made[ParcelField.IsRetired] = 0;
        Override(made, overrides);
        Touch(made.IdIn(ParcelField.CreatedByRecord));
        return made;
    }

    private static void Override(ParcelRow row, IReadOnlyDictionary<string, object?>? overrides)
    {
        foreach ((string field, object? value) in overrides ?? new Dictionary<string, object?>())
        {
            row[field] = value;
        }
    }

    // ------------------------------------------------------------------------------------------------ shapes laid over each other

    /// <summary>The part of some shapes a rule keeps, told for every face which of them cover it.</summary>
    private MultiPolygon? Overlay(IReadOnlyList<Geometry?> shapes, Func<bool[], bool> keeps)
    {
        List<XySequence> paths = [];
        List<int> of = [];

        for (int i = 0; i < shapes.Count; i++)
        {
            foreach (LinearRing ring in ParcelMeasures.Rings(shapes[i]))
            {
                paths.Add(ring.Coordinates);
                of.Add(i);
            }
        }

        if (paths.Count == 0)
        {
            return null;
        }

        ParcelPlane plane = ParcelPlane.Of(paths, Near);
        bool[][] inside = [.. shapes.Select((_, i) => plane.Inside(plane.Paths.Where((_, p) => of[p] == i).SelectMany(h => h)))];
        return plane.Assemble(f => keeps([.. inside.Select(s => s[f])]));
    }

    private MultiPolygon? Union(IEnumerable<Geometry?> shapes) => Overlay([.. shapes], c => c.Any(one => one));

    private static double AreaOf(Geometry? shape) => shape is null ? 0 : GeometryMeasures.Area(shape);

    /// <summary>The smallest area that is ground and not the width of a line.</summary>
    private double Sliver(Geometry? shape) => shape is null ? 0 : Math.Max(Near * GeometryMeasures.Length(shape), Near * Near);

    private bool Meets(ParcelRow row, (double XMin, double YMin, double XMax, double YMax) box) =>
        ParcelMeasures.Box(row.Shape) is { } b && b.XMin <= box.XMax + Near && b.XMax >= box.XMin - Near && b.YMin <= box.YMax + Near && b.YMax >= box.YMin - Near;

    private static (double XMin, double YMin, double XMax, double YMax)? Around(IEnumerable<Geometry?> shapes)
    {
        (double XMin, double YMin, double XMax, double YMax)? all = null;

        foreach (Geometry? shape in shapes)
        {
            if (ParcelMeasures.Box(shape) is { } b)
            {
                all = all is { } a ? (Math.Min(a.XMin, b.XMin), Math.Min(a.YMin, b.YMin), Math.Max(a.XMax, b.XMax), Math.Max(a.YMax, b.YMax)) : b;
            }
        }

        return all;
    }

    private static double Floor(ParcelRow row) => row.Number(ParcelField.FloorOrder) ?? 0;

    // ------------------------------------------------------------------------------------------------ the lines around parcels

    /// <summary>Which parcels bound on each edge, before an operation and after it.</summary>
    private sealed class Sides(int edges)
    {
        private readonly HashSet<Guid>?[] _on = new HashSet<Guid>?[edges];

        public HashSet<Guid> Of(int half) => _on[half >> 1] ?? [];

        public void Put(int half, Guid id) => (_on[half >> 1] ??= []).Add(id);

        public bool Any(int half) => _on[half >> 1] is not null;

        public bool Same(int one, int other) => Of(one).SetEquals(Of(other));
    }

    /// <summary>Makes the lines and corners fit the parcels an operation made and the ones it ended.</summary>
    /// <param name="type">The parcel type.</param>
    /// <param name="made">The parcels made or reshaped.</param>
    /// <param name="before">What was there before, with the ids of the parcels it was.</param>
    /// <param name="record">The record, or null for an edit that keeps no history.</param>
    /// <param name="split">Whether a line is broken where only the parcel beside it changes.</param>
    /// <param name="bearing">The bearing to write on lines between two of the parcels made.</param>
    private void Settle(
        ParcelType type, IReadOnlyCollection<ParcelRow> made, IReadOnlyCollection<(Guid Id, Geometry? Shape, double Floor)> before, Guid? record,
        bool split = true, double? bearing = null)
    {
        foreach (double floor in made.Select(Floor).Concat(before.Select(b => b.Floor)).Distinct().ToArray())
        {
            SettleFloor(type, [.. made.Where(m => Floor(m) == floor)], [.. before.Where(b => b.Floor == floor)], record, split, bearing, floor);
        }
    }

    private void SettleFloor(
        ParcelType type, ParcelRow[] made, (Guid Id, Geometry? Shape, double Floor)[] before, Guid? record, bool split, double? bearing, double floor)
    {
        if (Around(made.Select(m => m.Shape).Concat(before.Select(b => b.Shape))) is not { } box)
        {
            return;
        }

        HashSet<Guid> mine = [.. made.Select(m => m.Id)];
        ParcelRow[] others = [.. sheet.Of(type.PolygonLayerId).Where(p => p.IsCurrent && !p.IsSeed && !mine.Contains(p.Id) && Floor(p) == floor && Meets(p, box))];
        ParcelRow[] lines = [.. sheet.Of(type.LineLayerId).Where(l => l.IsCurrent && Floor(l) == floor && ParcelMeasures.Run(l.Shape) is not null && Meets(l, box))];
        List<XySequence> paths = [];
        List<(Guid Id, bool Before, bool After)> rings = [];

        void Rings(Guid id, Geometry? shape, bool was, bool stays)
        {
            foreach (LinearRing ring in ParcelMeasures.Rings(shape))
            {
                paths.Add(ring.Coordinates);
                rings.Add((id, was, stays));
            }
        }

        foreach (ParcelRow other in others)
        {
            Rings(other.Id, other.Shape, true, true);
        }

        foreach (ParcelRow one in made)
        {
            Rings(one.Id, one.Shape, false, true);
        }

        foreach ((Guid id, Geometry? shape, _) in before)
        {
            Rings(id, shape, true, false);
        }

        int lineAt = paths.Count;
        paths.AddRange(lines.Select(l => ParcelMeasures.Run(l.Shape)!.Value));
        ParcelPlane plane = ParcelPlane.Of(paths, Near);
        Sides was = new(plane.EdgeCount), now = new(plane.EdgeCount);
        bool[] mineOn = new bool[plane.EdgeCount], lined = new bool[plane.EdgeCount];

        for (int p = 0; p < rings.Count; p++)
        {
            foreach (int h in plane.Paths[p])
            {
                if (rings[p].Before)
                {
                    was.Put(h, rings[p].Id);
                }

                if (rings[p].After)
                {
                    now.Put(h, rings[p].Id);
                }

                mineOn[h >> 1] |= rings[p].Before != rings[p].After;
            }
        }

        List<(double X, double Y)> ends = [];

        for (int i = 0; i < lines.Length; i++)
        {
            Fit(plane, plane.Paths[lineAt + i], lines[i], was, now, mineOn, lined, record, split, ends);
        }

        HashSet<Guid> beside = [.. made.Where(m => m.IsNew).Select(m => m.Id)];

        for (int p = 0; p < rings.Count; p++)
        {
            if (rings[p].After && mine.Contains(rings[p].Id))
            {
                Enclose(plane, plane.Paths[p], type, made.First(m => m.Id == rings[p].Id), now, lined, record, bearing, beside, floor, ends);
            }
        }

        Corners(ends, record, made.Select(m => m.IdIn(ParcelField.CreatedByRecord)).FirstOrDefault(r => r is not null));
        Score(type, made);
    }

    private void Fit(
        ParcelPlane plane, int[] halves, ParcelRow line, Sides was, Sides now, bool[] mine, bool[] lined, Guid? record, bool split, List<(double, double)> ends)
    {
        // A build cuts only the lines of what it replaced: a line that goes on past its parcel is somebody's work not finished.
        if (halves.Length == 0 || !halves.Any(h => mine[h >> 1]) || (_building && halves.All(h => !was.Any(h) || now.Any(h))))
        {
            foreach (int h in halves)
            {
                lined[h >> 1] = true;
            }

            return;
        }

        List<List<int>> pieces = [[halves[0]]];

        for (int k = 1; k < halves.Length; k++)
        {
            (int one, int next) = (halves[k - 1], halves[k]);

            // Where the parcels beside it had already changed before, the line was whole and stays so.
            if (now.Any(one) != now.Any(next) || (split && now.Any(one) && !now.Same(one, next) && was.Same(one, next)))
            {
                pieces.Add([]);
            }

            pieces[^1].Add(next);
        }

        if (pieces.Count == 1 && now.Any(halves[0]))
        {
            foreach (int h in halves)
            {
                lined[h >> 1] = true;
            }

            return;
        }

        ends.Add(plane.At(plane.From(halves[0])));
        ends.Add(plane.At(plane.To(halves[^1])));
        double whole = halves.Sum(plane.Length);

        foreach (List<int> piece in pieces.Where(p => now.Any(p[0])))
        {
            Part(line, plane.Line(piece), piece.Sum(plane.Length) / whole, record);

            foreach (int h in piece)
            {
                lined[h >> 1] = true;
            }

            ends.Add(plane.At(plane.From(piece[0])));
            ends.Add(plane.At(plane.To(piece[^1])));
        }

        End(line, record);
    }

    /// <summary>A part of a line, or all of it, with its share of the line's dimensions.</summary>
    private ParcelRow Part(ParcelRow line, Geometry shape, double share, Guid? record, int? layerId = null)
    {
        ParcelRow part = sheet.Add(layerId ?? line.LayerId, shape);

        foreach ((string field, object? value) in line.Values)
        {
            if (value is not null && !field.Equals(ParcelField.RetiredByRecord, StringComparison.OrdinalIgnoreCase))
            {
                part[field] = value;
            }
        }

        part[ParcelField.CreatedByRecord] = record ?? line.IdIn(ParcelField.CreatedByRecord);
        part[ParcelField.ParentLineId] = line.Id;

        if (share > 1 - 1e-9)
        {
            return part;
        }

        part[ParcelField.CogoType] = ParcelMeasures.Computed;

        foreach (string length in (string[])[ParcelField.Distance, ParcelField.ArcLength])
        {
            if (line.Number(length) is { } all)
            {
                part[length] = all * share;
            }
        }

        if (line.Number(ParcelField.Direction) is { } direction && line.Number(ParcelField.Radius) is not null && ParcelMeasures.Run(line.Shape) is { } whole
            && ParcelMeasures.Run(shape) is { } mine)
        {
            // The chord of a part of an arc turns with it.
            static double Of(XySequence s) => ParcelMeasures.Bearing(s.X(s.Count - 1) - s.X(0), s.Y(s.Count - 1) - s.Y(0));
            part[ParcelField.Direction] = ParcelMeasures.Turned(direction + Of(mine) - Of(whole));
        }

        if (line.Number(ParcelField.Direction) is null && line.Number(ParcelField.Distance) is null && line.Number(ParcelField.ArcLength) is null)
        {
            ParcelMeasures.Measure(part, Near);
        }

        return part;
    }

    /// <summary>Makes the lines a parcel's ring still lacks.</summary>
    private void Enclose(
        ParcelPlane plane, int[] ring, ParcelType type, ParcelRow parcel, Sides now, bool[] lined, Guid? record, double? bearing, HashSet<Guid> beside, double floor,
        List<(double, double)> ends)
    {
        if (ring.Length == 0 || ring.All(h => lined[h >> 1]))
        {
            return;
        }

        bool Joins(int node) => plane.Around(node).Count(h => now.Any(h)) != 2;

        bool Breaks(int one, int next) => lined[one >> 1] != lined[next >> 1] || Joins(plane.From(next)) || !now.Same(one, next);

        bool Turns(int one, int next)
        {
            ((double ax, double ay), (double bx, double by), (double cx, double cy)) = (plane.At(plane.From(one)), plane.At(plane.To(one)), plane.At(plane.To(next)));
            return Math.Abs(Math.IEEERemainder(Math.Atan2(cy - by, cx - bx) - Math.Atan2(by - ay, bx - ax), 2 * Math.PI)) > 0.36;
        }

        // Begin at a break, or at a corner, so that no line begins in the middle of a side.
        int from = Enumerable.Range(0, ring.Length).FirstOrDefault(i => Breaks(ring[(i + ring.Length - 1) % ring.Length], ring[i]), -1);
        from = from >= 0 ? from : Math.Max(0, Enumerable.Range(0, ring.Length).FirstOrDefault(i => Turns(ring[(i + ring.Length - 1) % ring.Length], ring[i]), -1));
        int[] around = [.. ring.Skip(from), .. ring.Take(from)];

        for (int i = 0; i < around.Length;)
        {
            int end = i + 1;

            while (end < around.Length && !Breaks(around[end - 1], around[end]))
            {
                end++;
            }

            if (!lined[around[i] >> 1])
            {
                int[] run = around[i..end];
                (double X, double Y)[] at = [plane.At(plane.From(run[0])), .. run.Select(h => plane.At(plane.To(h)))];

                foreach ((int first, int last) in ParcelMeasures.Courses(at, Near))
                {
                    int[] course = run[first..last];
                    ParcelRow line = sheet.Add(type.LineLayerId, plane.Line(course));
                    line[ParcelField.CreatedByRecord] = record ?? parcel.IdIn(ParcelField.CreatedByRecord);
                    line[ParcelField.IsRetired] = 0;
                    line[ParcelField.LabelPosition] = 1;
                    line[ParcelField.DirectionAccuracy] = DirectionAccuracy;
                    line[ParcelField.DistanceAccuracy] = DistanceAccuracy / Fabric.MetresPerUnit;

                    // A line made of a polygon that somebody drew has no dimensions: nobody measured it.
                    if (!_building)
                    {
                        ParcelMeasures.Measure(line, Near);
                    }

                    if (type.Strata)
                    {
                        line[ParcelField.FloorOrder] = floor;
                    }

                    // The line that divides lies between two of the parcels made.
                    if (bearing is { } said && now.Of(course[0]).Count(beside.Contains) > 1 && line.Number(ParcelField.Direction) is { } measured)
                    {
                        double back = ParcelMeasures.Turned(said + 180);
                        line[ParcelField.Direction] = Math.Abs(Math.IEEERemainder(measured - said, 360)) <= 90 ? ParcelMeasures.Turned(said) : back;
                        line[ParcelField.CogoType] = ParcelMeasures.Computed;
                    }

                    foreach (int h in course)
                    {
                        lined[h >> 1] = true;
                    }

                    ends.Add(at[first]);
                    ends.Add(at[last]);
                }
            }

            i = end;
        }
    }

    /// <summary>Makes a corner where a line ends without one, and ends the corners that no line ends at any more.</summary>
    private void Corners(IEnumerable<(double X, double Y)> places, Guid? record, Guid? otherwise = null)
    {
        double cell = Near * 2;
        (long, long) Cell(double x, double y) => ((long)Math.Floor(x / cell), (long)Math.Floor(y / cell));
        Dictionary<(long, long), List<(double X, double Y, ParcelRow Row)>> there = [];

        void Put(double x, double y, ParcelRow row)
        {
            (long, long) at = Cell(x, y);

            if (!there.TryGetValue(at, out List<(double, double, ParcelRow)>? all))
            {
                there[at] = all = [];
            }

            all.Add((x, y, row));
        }

        IEnumerable<ParcelRow> Here(double x, double y)
        {
            (long cx, long cy) = Cell(x, y);

            for (long i = cx - 1; i <= cx + 1; i++)
            {
                for (long j = cy - 1; j <= cy + 1; j++)
                {
                    foreach ((double X, double Y, ParcelRow Row) one in there.TryGetValue((i, j), out List<(double X, double Y, ParcelRow Row)>? all) ? all : [])
                    {
                        if (Math.Pow(one.X - x, 2) + Math.Pow(one.Y - y, 2) <= Near * Near * 1.0001)
                        {
                            yield return one.Row;
                        }
                    }
                }
            }
        }

        foreach (ParcelRow line in Fabric.Types.Select(t => t.LineLayerId).Append(Fabric.ConnectionsLayerId).Distinct().SelectMany(sheet.Of).Where(l => l.IsCurrent))
        {
            if (ParcelMeasures.Run(line.Shape) is { } run)
            {
                Put(run.X(0), run.Y(0), line);
                Put(run.X(run.Count - 1), run.Y(run.Count - 1), line);
            }
        }

        foreach (ParcelRow point in sheet.Of(Fabric.PointsLayerId).Where(p => p.IsCurrent))
        {
            if (point.Shape is Point { IsEmpty: false } at)
            {
                Put(at.X, at.Y, point);
            }
        }

        foreach ((double x, double y) in places)
        {
            ParcelRow[] here = [.. Here(x, y)];
            ParcelRow? ends = here.FirstOrDefault(r => r.LayerId != Fabric.PointsLayerId);
            ParcelRow[] points = [.. here.Where(r => r.LayerId == Fabric.PointsLayerId && r.IsCurrent)];

            if (ends is not null && points.Length == 0)
            {
                Put(x, y, Corner(x, y, record ?? ends.IdIn(ParcelField.CreatedByRecord) ?? otherwise));
            }
            else if (ends is null)
            {
                foreach (ParcelRow point in points.Where(p => !p.Yes(ParcelField.Preserve)))
                {
                    End(point, record);
                }
            }
        }
    }

    private ParcelRow Corner(double x, double y, Guid? record)
    {
        ParcelRow point = sheet.Add(Fabric.PointsLayerId, new Point(x, y));
        point[ParcelField.CreatedByRecord] = record;
        point[ParcelField.IsFixed] = 0;
        point[ParcelField.AdjustmentConstraint] = Free;
        point[ParcelField.IsRetired] = 0;
        return point;
    }

    /// <summary>Works out how well the dimensions of parcels close, and the area they enclose.</summary>
    private void Score(ParcelType type, IReadOnlyCollection<ParcelRow> parcels)
    {
        if (Around(parcels.Select(p => p.Shape)) is not { } box)
        {
            return;
        }

        ParcelRow[] lines = [.. sheet.Of(type.LineLayerId).Where(l => l.IsCurrent && ParcelMeasures.Run(l.Shape) is not null && Meets(l, box))];
        ParcelRow[] each = [.. parcels];
        LinearRing[][] rings = [.. each.Select(p => ParcelMeasures.Rings(p.Shape).ToArray())];
        ParcelPlane plane = ParcelPlane.Of(
            [.. rings.Where(r => r.Length > 0).Select(r => r[0].Coordinates), .. lines.Select(l => ParcelMeasures.Run(l.Shape)!.Value)], Near);
        int shells = rings.Count(r => r.Length > 0);
        Dictionary<int, List<(int Line, bool Forward)>> on = [];

        for (int i = 0; i < lines.Length; i++)
        {
            foreach (int h in plane.Paths[shells + i])
            {
                if (!on.TryGetValue(h >> 1, out List<(int, bool)>? here))
                {
                    on[h >> 1] = here = [];
                }

                here.Add((i, (h & 1) == 0));
            }
        }

        for (int p = 0, path = 0; p < each.Length; p++)
        {
            if (rings[p].Length == 0)
            {
                continue;
            }

            (double Area, double Misclose, double Perimeter)? sum = Sides(plane.Paths[path++], Floor(each[p])) is { } sides ? ParcelMeasures.Traverse(sides) : null;
            each[p][ParcelField.CalculatedArea] = sum is { } s && rings[p].Length == 1 ? s.Area : null;
            each[p][ParcelField.MiscloseDistance] = sum?.Misclose;
            each[p][ParcelField.MiscloseRatio] = sum is not { } t ? null
                : t.Misclose * ParcelMeasures.BestRatio <= t.Perimeter ? ParcelMeasures.BestRatio : t.Perimeter / t.Misclose;
        }

        List<(ParcelRow, bool)>? Sides(int[] ring, double floor)
        {
            List<(ParcelRow Line, bool Forward)> sides = [];
            HashSet<int> done = [];

            foreach (int h in ring)
            {
                (int line, bool forward) = (on.TryGetValue(h >> 1, out List<(int Line, bool Forward)>? here) ? here : [])
                    .Where(l => Floor(lines[l.Line]) == floor).DefaultIfEmpty((-1, false)).First();

                if (line < 0)
                {
                    return null;
                }

                if (done.Add(line))
                {
                    sides.Add((lines[line], forward == ((h & 1) == 0)));
                }
            }

            // A line that goes on past the parcel has the dimensions of more than its side.
            HashSet<int> mine = [.. ring.Select(h => h >> 1)];
            return done.All(l => plane.Paths[shells + l].All(h => mine.Contains(h >> 1))) ? sides : null;
        }
    }

    // ------------------------------------------------------------------------------------------------ records

    /// <summary>Asks for a record to be counted and drawn again.</summary>
    /// <param name="id">The record.</param>
    /// <param name="otherwise">The shape it has where its parcels are too many to join.</param>
    public void Recount(Guid id, Geometry otherwise)
    {
        Record(id).Shape = otherwise;
        Touch(id);
    }

    /// <summary>Makes a record's shape and counts again from the parcels it has, all of which are in the sheet.</summary>
    /// <param name="id">The record.</param>
    /// <param name="most">The most parcels whose shapes are joined; past them the record keeps the shape it has.</param>
    public void Refresh(Guid id, int most = 2_000)
    {
        if (sheet.Find(Fabric.RecordsLayerId, id) is not { } record)
        {
            return;
        }

        ParcelRow[] made = [.. Fabric.Types.SelectMany(t => sheet.Of(t.PolygonLayerId)).Where(p => !p.IsSeed && p.IdIn(ParcelField.CreatedByRecord) == id)];
        int retired = Fabric.Types.SelectMany(t => sheet.Of(t.PolygonLayerId)).Count(p => p.IdIn(ParcelField.RetiredByRecord) == id);
        record[ParcelField.ParcelCount] = made.Length;
        record[ParcelField.RetiredParcelCount] = retired;

        if (made.Length > most)
        {
            return;
        }

        Geometry? shape = made.Length > 0 ? Union(made.Select(m => m.Shape)) : Around(
            sheet.Of(Fabric.ConnectionsLayerId).Where(l => l.IdIn(ParcelField.CreatedByRecord) == id).Select(l => l.Shape)) is { } box
            && box.XMax - box.XMin > Near && box.YMax - box.YMin > Near
                ? new MultiPolygon([new Polygon(new LinearRing(XySequence.Wrap(
                    [box.XMin, box.YMin, box.XMax, box.YMin, box.XMax, box.YMax, box.XMin, box.YMax, box.XMin, box.YMin])))]) : null;

        if (shape is not null || record.Shape is not null)
        {
            record.Shape = shape;
        }
    }
}
