using System;
using System.Collections.Generic;
using System.Linq;
using Graticula.Geometries;

namespace Graticula.Parcels;

/// <summary>How a parcel is divided.</summary>
public enum ParcelDivision
{
    /// <summary>Into parts of one size.</summary>
    ProportionalArea,

    /// <summary>Into parts of an area that is given.</summary>
    EqualArea,

    /// <summary>Into strips of a width that is given.</summary>
    EqualWidth,
}

/// <summary>What a division is asked for.</summary>
/// <param name="How">How.</param>
/// <param name="Parts">How many parts.</param>
/// <param name="Size">The area of a part, in the unit of area given, or its width, in the layers' unit.</param>
/// <param name="Bearing">The bearing of the lines that divide.</param>
/// <param name="FromLeft">Whether the first part is at the northern or western side.</param>
/// <param name="Distribute">Whether what is left over is shared out, or goes to the last strip, and is not a parcel of its own.</param>
/// <param name="WrittenBearing">The bearing to write on the lines that divide; null for the one they have.</param>
/// <param name="SplitLines">Whether the parcel's own lines are split where those lines meet them.</param>
public sealed record ParcelDivide(
    ParcelDivision How, int Parts, double Size, double Bearing, bool FromLeft = true, bool Distribute = false, double? WrittenBearing = null, bool SplitLines = true);

/// <content>The operations on parcels.</content>
public sealed partial class ParcelEditor
{
    /// <summary>The most parcels one build or duplication makes, as ArcGIS has it.</summary>
    public const int MostParcels = 1_000;

    /// <summary>The most seeds one operation makes, as ArcGIS has it.</summary>
    public const int MostSeeds = 2_000;

    // ------------------------------------------------------------------------------------------------ stated areas

    private static double? Stated(ParcelRow row, int unit) =>
        row.Number(ParcelField.StatedArea) is { } area && row.Number(ParcelField.StatedAreaUnit) is { } said ? ParcelMeasures.Convert(area, (int)said, unit) : null;

    /// <summary>The sum of stated areas; null as soon as one is missing, for a sum that leaves a parcel out is wrong.</summary>
    private static double? Stated(IEnumerable<ParcelRow> rows, int unit) => rows.Select(r => Stated(r, unit)).Aggregate((double?)0, (sum, one) => sum + one);

    private static void State(ParcelRow row, double? area, int unit)
    {
        row[ParcelField.StatedArea] = area;
        row[ParcelField.StatedAreaUnit] = area is null ? null : unit;
    }

    private static (Guid, Geometry?, double)[] As(IEnumerable<ParcelRow> rows) => [.. rows.Select(r => (r.Id, r.Shape, Floor(r)))];

    private static ParcelRow[] Each(IReadOnlyCollection<ParcelRef> parcels, Func<ParcelRef, ParcelRow> read, int least = 1)
    {
        ParcelRow[] rows = [.. parcels.Distinct().Select(read)];
        return rows.Length >= least ? rows : throw new ParcelException(least == 1 ? "No parcel was named." : $"This needs at least {least} parcels.");
    }

    // ------------------------------------------------------------------------------------------------ merge, clip, divide

    /// <summary>Makes one parcel of several.</summary>
    /// <param name="parents">The parcels.</param>
    /// <param name="record">The record that merges them.</param>
    /// <param name="targetLayerId">The parcel type of the one that is made.</param>
    /// <param name="into">The parcel the others are added to; without it a new one is made and they become historic.</param>
    /// <param name="unit">The unit of area.</param>
    /// <param name="overrides">Values for the parcel.</param>
    /// <returns>The parcel.</returns>
    public ParcelRow Merge(
        IReadOnlyCollection<ParcelRef> parents, Guid record, int targetLayerId, ParcelRef? into, int unit, IReadOnlyDictionary<string, object?>? overrides = null)
    {
        ArgumentNullException.ThrowIfNull(parents);
        ParcelType target = Type(targetLayerId);
        ParcelRow[] rows = Each(into is { } one ? [one, .. parents] : parents, Current, 2);
        MultiPolygon shape = Union(rows.Select(r => r.Shape)) ?? throw new ParcelException("The parcels cover nothing.");
        double? stated = Stated(rows, unit);

        if (into is not null)
        {
            ParcelRow kept = rows[0];

            if (rows.Any(r => r.LayerId != targetLayerId))
            {
                throw new ParcelException("Parcels are merged into one of their own type.");
            }

            (Guid, Geometry?, double)[] before = As(rows);

            foreach (ParcelRow gone in rows.Skip(1))
            {
                End(gone, null);
            }

            kept.Shape = shape;
            State(kept, stated, unit);
            Override(kept, overrides);
            Touch(kept.IdIn(ParcelField.CreatedByRecord));
            Settle(target, [kept], before, null);
            return kept;
        }

        Record(record);
        ParcelRow made = Make(targetLayerId, shape, record, rows[0]);
        State(made, stated, unit);
        Override(made, overrides);

        // Parcels of several types stay as they are: the new one is about the same ground in another sense.
        bool ends = rows.All(r => r.LayerId == targetLayerId);

        foreach (ParcelRow row in ends ? rows : [])
        {
            End(row, record);
        }

        Settle(target, [made], ends ? As(rows) : [], record);
        return made;
    }

    /// <summary>Takes from parcels the ground others cover, or all but that.</summary>
    /// <param name="parents">The parcels that are clipped.</param>
    /// <param name="record">The record that clips them.</param>
    /// <param name="clipping">The parcels that clip.</param>
    /// <param name="area">A shape that clips instead of parcels.</param>
    /// <param name="how">What stays.</param>
    /// <param name="unit">The unit of area.</param>
    /// <returns>The parcels that are left.</returns>
    public IReadOnlyList<ParcelRow> Clip(
        IReadOnlyCollection<ParcelRef> parents, Guid record, IReadOnlyCollection<ParcelRef> clipping, Geometry? area, ParcelClip how, int unit)
    {
        ArgumentNullException.ThrowIfNull(parents);
        ArgumentNullException.ThrowIfNull(clipping);
        Record(record);
        ParcelRow[] rows = Each(parents, Current), by = [.. clipping.Distinct().Select(Current)];
        MultiPolygon clip = Union(by.Length > 0 ? by.Select(b => b.Shape) : [area]) ?? throw new ParcelException("Name the parcels that clip, or give a shape.");

        if (by.Any(rows.Contains))
        {
            throw new ParcelException("A parcel cannot clip itself.");
        }

        // Another type is another sense of the ground, so what it does to a parcel is a correction and no history.
        Guid? history = by.Any(b => rows.Any(r => r.LayerId != b.LayerId)) ? null : record;
        List<ParcelRow> left = [];
        bool any = false;

        foreach (IGrouping<int, ParcelRow> kind in rows.GroupBy(r => r.LayerId))
        {
            List<ParcelRow> made = [], met = [];
            List<(Guid, Geometry?, double)> before = [];

            foreach (ParcelRow parent in kind)
            {
                MultiPolygon? both = Overlay([parent.Shape, clip], c => c[0] && c[1]), rest = Overlay([parent.Shape, clip], c => c[0] && !c[1]);

                if (AreaOf(both) <= Sliver(both))
                {
                    continue;
                }

                Geometry?[] kept = [.. (how switch
                {
                    ParcelClip.PreserveArea => (MultiPolygon?[])[both],
                    ParcelClip.DiscardArea => [rest],
                    _ => [rest, both],
                }).Where(k => AreaOf(k) > Sliver(k))];
                double whole = AreaOf(parent.Shape);
                double? stated = Stated(parent, unit);
                before.AddRange(As([parent]));
                met.Add(parent);

                for (int i = 0; i < kept.Length; i++)
                {
                    // Without history the parcel itself is what is left of it.
                    ParcelRow piece = history is null && i == 0 ? parent : Make(kind.Key, kept[i], history, parent);
                    double share = AreaOf(kept[i]) / whole;

                    if (piece == parent)
                    {
                        parent.Shape = kept[i];
                        Touch(parent.IdIn(ParcelField.CreatedByRecord));
                    }

                    if (stated is not null)
                    {
                        State(piece, stated * share, unit);
                    }

                    made.Add(piece);
                }

                if (history is not null || kept.Length == 0)
                {
                    End(parent, history);
                }
            }

            if (met.Count > 0)
            {
                Settle(Type(kind.Key), made, before, history);
                left.AddRange(made);
                any = true;
            }
        }

        return any ? left : throw new ParcelException("The parcels do not overlap.");
    }

    /// <summary>Divides a parcel by lines of one bearing.</summary>
    /// <param name="id">The parcel's global id.</param>
    /// <param name="targetLayerId">The parcel type of the parts.</param>
    /// <param name="record">The record that divides it.</param>
    /// <param name="asked">How.</param>
    /// <param name="unit">The unit of area.</param>
    /// <returns>The parts, from the side the division begins at.</returns>
    public IReadOnlyList<ParcelRow> Divide(Guid id, int targetLayerId, Guid record, ParcelDivide asked, int unit)
    {
        ArgumentNullException.ThrowIfNull(asked);
        ParcelType target = Type(targetLayerId);
        Record(record);
        int layer = Fabric.Types.Select(t => t.PolygonLayerId).OrderBy(l => l == targetLayerId ? 0 : 1).FirstOrDefault(l => sheet.Find(l, id) is not null, targetLayerId);
        ParcelRow parent = Current(new ParcelRef(layer, id));

        if (asked.Parts is < 1 or > MostParcels || (asked.Parts == 1 && asked.How == ParcelDivision.ProportionalArea))
        {
            throw new ParcelException($"A parcel is divided into 2 to {MostParcels} parts.");
        }

        if (asked.How != ParcelDivision.ProportionalArea && !(asked.Size > 0))
        {
            throw new ParcelException(asked.How == ParcelDivision.EqualArea ? "Give the area of a part." : "Give the width of a part.");
        }

        // How far a place lies across the lines, from the side the division begins at. A bearing under 180 has north and west on its left.
        double at = asked.Bearing % 180, turn = (at < 0 ? at + 180 : at) * Math.PI / 180, way = asked.FromLeft ? 1 : -1;
        double nx = way * Math.Cos(turn), ny = -way * Math.Sin(turn);
        ((double ox, double oy, double ex, double ey), double total) = (ParcelMeasures.Box(parent.Shape)!.Value, AreaOf(parent.Shape));
        double Across(double x, double y) => ((x - ox) * nx) + ((y - oy) * ny);
        double[] places = [.. ParcelMeasures.Rings(parent.Shape).SelectMany(r => ParcelMeasures.Places(r.Coordinates)).Select(p => Across(p.X, p.Y))];
        (double low, double high) = (places.Min(), places.Max());
        double? stated = Stated(parent, unit);
        double part = asked.How switch
        {
            ParcelDivision.ProportionalArea => total / asked.Parts,

            // An area is meant in the terms the parcel is stated in, whose ground may measure otherwise.
            ParcelDivision.EqualArea => stated is > 0 and { } all ? asked.Size / all * total
                : asked.Size * ParcelMeasures.Convert(1, unit, SquareMetre) / (Fabric.MetresPerUnit * Fabric.MetresPerUnit),
            _ => 0,
        };

        if (asked.How == ParcelDivision.EqualArea && part * asked.Parts > total * (1 + 1e-9))
        {
            throw new ParcelException($"{asked.Parts} parts of that area are more than the parcel has.");
        }

        if (asked.How == ParcelDivision.EqualWidth && low + (asked.Size * (asked.Parts - 1)) >= high - Near)
        {
            throw new ParcelException($"{asked.Parts} parts of that width are wider than the parcel, which is {high - low:0.###} across.");
        }

        bool shared = asked.Distribute || asked.How == ParcelDivision.ProportionalArea;
        double each = shared && asked.How == ParcelDivision.EqualArea ? total / asked.Parts : part;
        List<double> cuts = [];

        for (int k = 1; k <= asked.Parts; k++)
        {
            double cut = asked.How == ParcelDivision.EqualWidth ? low + (asked.Size * k) : Where(k * each);

            if ((k < asked.Parts || !shared) && cut < high - Near)
            {
                cuts.Add(cut);
            }
        }

        double reach = Math.Sqrt(Math.Pow(ex - ox, 2) + Math.Pow(ey - oy, 2)) * 2;
        XySequence[] lines = [.. cuts.Select(c => XySequence.Wrap(
            [ox + (nx * c) + (ny * reach), oy + (ny * c) - (nx * reach), ox + (nx * c) - (ny * reach), oy + (ny * c) + (nx * reach)]))];
        MultiPolygon?[] pieces = Split(parent.Shape!, lines, cuts.Count + 1, (x, y) => cuts.Count(c => c < Across(x, y)));
        List<ParcelRow> made = [];

        foreach (MultiPolygon? piece in pieces)
        {
            if (AreaOf(piece) <= Sliver(piece))
            {
                continue;
            }

            ParcelRow one = Make(targetLayerId, piece, record, parent);

            // A strip has no stated area: nobody said how much of the parcel's it is.
            State(one, asked.How == ParcelDivision.EqualWidth ? null : stated * AreaOf(piece) / total, unit);
            made.Add(one);
        }

        if (layer == targetLayerId)
        {
            End(parent, record);
        }

        Settle(target, made, layer == targetLayerId ? As([parent]) : [], record, asked.SplitLines, asked.WrittenBearing ?? asked.Bearing);
        return made;

        double Where(double wanted)
        {
            (double from, double to) = (low, high);

            for (int i = 0; i < 80 && to - from > Near * 1e-6; i++)
            {
                double middle = (from + to) / 2;
                (from, to) = Below(parent.Shape!, Across, middle) < wanted ? (middle, to) : (from, middle);
            }

            return (from + to) / 2;
        }
    }

    private const int SquareMetre = 109404;

    /// <summary>How much of a shape lies on the near side of a line across it.</summary>
    private static double Below(Geometry shape, Func<double, double, double> across, double at)
    {
        double Of(LinearRing ring)
        {
            (double X, double Y)[] all = ParcelMeasures.Places(ring.Coordinates);
            (double x0, double y0) = all[0];
            List<(double X, double Y)> kept = [];

            for (int i = 1; i < all.Length; i++)
            {
                ((double ax, double ay), (double bx, double by)) = (all[i - 1], all[i]);
                (double a, double b) = (across(ax, ay) - at, across(bx, by) - at);

                if (a <= 0)
                {
                    kept.Add((ax - x0, ay - y0));
                }

                if (a < 0 != b < 0 && a != b)
                {
                    double t = a / (a - b);
                    kept.Add((ax + (t * (bx - ax)) - x0, ay + (t * (by - ay)) - y0));
                }
            }

            double twice = 0;

            for (int i = 0; i < kept.Count; i++)
            {
                ((double ax, double ay), (double bx, double by)) = (kept[i], kept[(i + 1) % kept.Count]);
                twice += (ax * by) - (bx * ay);
            }

            return Math.Abs(twice / 2);
        }

        return (shape switch { Polygon p => [p], MultiPolygon m => m.Parts, _ => (IReadOnlyList<Polygon>)[] }).Where(p => !p.IsEmpty).Sum(p => Of(p.Shell) - p.Holes.Sum(Of));
    }

    /// <summary>Cuts a shape by lines, and puts the pieces together again by the part each belongs to.</summary>
    private MultiPolygon?[] Split(Geometry shape, IReadOnlyList<XySequence> lines, int parts, Func<double, double, int> part)
    {
        XySequence[] rings = [.. ParcelMeasures.Rings(shape).Select(r => r.Coordinates)];
        ParcelPlane plane = ParcelPlane.Of([.. rings, .. lines], Near);
        bool[] inside = plane.Inside(plane.Paths.Take(rings.Length).SelectMany(h => h));
        int[] of = [.. inside.Select((mine, f) => mine && plane.Assemble(g => g == f) is { } face && GeometryMeasures.LabelPoint(face) is { } p ? part(p.X, p.Y) : -1)];
        return [.. Enumerable.Range(0, parts).Select(i => plane.Assemble(f => of[f] == i))];
    }

    // ------------------------------------------------------------------------------------------------ copies, types, deletion

    /// <summary>Copies the lines that bound some parcels, each once.</summary>
    /// <param name="parcels">The parcels, of one type.</param>
    /// <param name="source">Their type.</param>
    /// <param name="target">The type the copies are of.</param>
    /// <param name="record">The record of the copies; null for the one each line has.</param>
    /// <param name="attributes">Whether the copies have the lines' values, or only their shapes.</param>
    /// <param name="bound">The lines that were copied, or a part of them.</param>
    /// <returns>The copies.</returns>
    private List<ParcelRow> Copies(ParcelRow[] parcels, ParcelType source, ParcelType target, Guid? record, bool attributes, out List<ParcelRow> bound)
    {
        List<ParcelRow> made = [];
        bound = [];

        foreach (IGrouping<(double Floor, bool Current), ParcelRow> level in parcels.GroupBy(p => (Floor(p), p.IsCurrent)))
        {
            if (Around(level.Select(p => p.Shape)) is not { } box)
            {
                continue;
            }

            XySequence[] rings = [.. level.SelectMany(p => ParcelMeasures.Rings(p.Shape)).Select(r => r.Coordinates)];
            ParcelRow[] lines = [.. sheet.Of(source.LineLayerId).Where(l => l.IsCurrent == level.Key.Current && Floor(l) == level.Key.Floor && ParcelMeasures.Run(l.Shape) is not null && Meets(l, box))];
            ParcelPlane plane = ParcelPlane.Of([.. rings, .. lines.Select(l => ParcelMeasures.Run(l.Shape)!.Value)], Near);
            HashSet<int> around = [.. plane.Paths.Take(rings.Length).SelectMany(p => p).Select(h => h >> 1)], done = [];

            for (int i = 0; i < lines.Length; i++)
            {
                int[] halves = plane.Paths[rings.Length + i];
                double whole = halves.Sum(plane.Length);

                for (int from = 0; from < halves.Length;)
                {
                    int to = from;

                    while (to < halves.Length && around.Contains(halves[to] >> 1) && !done.Contains(halves[to] >> 1))
                    {
                        to++;
                    }

                    if (to == from)
                    {
                        from++;
                        continue;
                    }

                    int[] run = halves[from..to];
                    done.UnionWith(run.Select(h => h >> 1));
                    bool all = run.Length == halves.Length;
                    ParcelRow copy = Part(lines[i], all ? lines[i].Shape! : plane.Line(run), all ? 1 : run.Sum(plane.Length) / whole, record, target.LineLayerId);

                    if (!level.Key.Current && record is null)
                    {
                        copy[ParcelField.RetiredByRecord] = lines[i].IdIn(ParcelField.RetiredByRecord);
                    }

                    if (!attributes)
                    {
                        foreach (string field in lines[i].Values.Keys.Where(f => !Kept.Contains(f, StringComparer.OrdinalIgnoreCase)))
                        {
                            copy[field] = null;
                        }

                        ParcelMeasures.Measure(copy, Near);
                    }

                    made.Add(copy);
                    from = to;
                }

                if (halves.Any(h => around.Contains(h >> 1)))
                {
                    bound.Add(lines[i]);
                }
            }
        }

        return made;
    }

    /// <summary>What a copied line keeps when it is not to have the values of the line it is of.</summary>
    private static readonly string[] Kept =
        [ParcelField.CreatedByRecord, ParcelField.ParentLineId, ParcelField.FloorOrder, ParcelField.LabelPosition, ParcelField.IsRetired, ParcelField.DirectionAccuracy, ParcelField.DistanceAccuracy];

    /// <summary>Makes copies of parcels.</summary>
    /// <param name="parcels">The parcels.</param>
    /// <param name="targetLayerId">The parcel type of the copies.</param>
    /// <param name="record">The record of the copies.</param>
    /// <param name="times">How many copies of each.</param>
    /// <param name="updated">The field that counts the copies, such as the floor; null for none.</param>
    /// <param name="start">Its value in the first copy.</param>
    /// <param name="step">How much it grows by.</param>
    /// <param name="overrides">Values for every copy.</param>
    /// <returns>The copies.</returns>
    public IReadOnlyList<ParcelRow> Duplicate(
        IReadOnlyCollection<ParcelRef> parcels, int targetLayerId, Guid record, int times = 1, string? updated = null, double start = 0, double step = 1,
        IReadOnlyDictionary<string, object?>? overrides = null)
    {
        ArgumentNullException.ThrowIfNull(parcels);
        ParcelType target = Type(targetLayerId);
        Record(record);
        ParcelRow[] rows = Each(parcels, Current);

        if (times < 1 || (long)times * rows.Length > MostParcels)
        {
            throw new ParcelException($"Between 1 and {MostParcels:N0} parcels are made at once.");
        }

        bool floors = string.Equals(updated, ParcelField.FloorOrder, StringComparison.OrdinalIgnoreCase);

        if (floors && !target.Strata)
        {
            throw new ParcelException($"The parcel type '{target.Name}' has no floors.");
        }

        List<ParcelRow> made = [];

        for (int k = 0; k < times; k++)
        {
            foreach (IGrouping<int, ParcelRow> kind in rows.GroupBy(r => r.LayerId))
            {
                List<ParcelRow> here = [];

                foreach (ParcelRow row in kind)
                {
                    ParcelRow copy = Make(targetLayerId, row.Shape, record, row, overrides);

                    // The copy's dimensions are the parcel's.
                    foreach (string field in (string[])[ParcelField.CalculatedArea, ParcelField.MiscloseDistance, ParcelField.MiscloseRatio])
                    {
                        copy[field] = row[field];
                    }

                    if (updated is not null)
                    {
                        double value = start + (k * step);
                        copy[updated] = value;
                    }

                    here.Add(copy);
                }

                // In its own type a copy lies on the same lines, unless it is on another floor.
                if (kind.Key != targetLayerId || floors)
                {
                    foreach (ParcelRow line in Copies([.. kind], Type(kind.Key), target, record, true, out _))
                    {
                        if (floors)
                        {
                            line[ParcelField.FloorOrder] = start + (k * step);
                        }
                    }

                    Settle(target, here, [], record);
                }

                made.AddRange(here);
            }
        }

        return made;
    }

    /// <summary>Moves parcels to another parcel type, with their lines. Records and history stay as they are.</summary>
    /// <param name="parcels">The parcels.</param>
    /// <param name="targetLayerId">The parcel type.</param>
    /// <param name="overrides">Values for the parcels, such as their subtype.</param>
    /// <returns>The parcels.</returns>
    public IReadOnlyList<ParcelRow> ChangeType(IReadOnlyCollection<ParcelRef> parcels, int targetLayerId, IReadOnlyDictionary<string, object?>? overrides = null)
    {
        ArgumentNullException.ThrowIfNull(parcels);
        ParcelType target = Type(targetLayerId);
        List<ParcelRow> changed = [];

        foreach (IGrouping<int, ParcelRow> kind in Each(parcels, p => { Type(p.LayerId); return Row(p); }).GroupBy(r => r.LayerId))
        {
            if (kind.Key == targetLayerId)
            {
                foreach (ParcelRow row in kind)
                {
                    Override(row, overrides);
                    changed.Add(row);
                }

                continue;
            }

            ParcelType source = Type(kind.Key);
            ParcelRow[] rows = [.. kind], built = [.. rows.Where(r => !r.IsSeed)];
            Copies(built, source, target, null, true, out _);
            List<ParcelRow> made = [];

            foreach (ParcelRow row in rows)
            {
                ParcelRow one = sheet.Add(targetLayerId, row.Shape, row.Values);
                Override(one, row.Values);
                Override(one, overrides);
                made.Add(one);
            }

            Take(source, rows);
            Settle(target, [.. made.Where(m => m.IsCurrent && !m.IsSeed)], [], null);
            changed.AddRange(made);
        }

        return changed;
    }

    /// <summary>Deletes parcels, with the lines and corners that nothing else uses.</summary>
    /// <param name="parcels">The parcels.</param>
    public void Delete(IReadOnlyCollection<ParcelRef> parcels)
    {
        ArgumentNullException.ThrowIfNull(parcels);

        foreach (IGrouping<int, ParcelRow> kind in Each(parcels, p => { Type(p.LayerId); return Row(p); }).GroupBy(r => r.LayerId))
        {
            Take(Type(kind.Key), [.. kind]);
        }
    }

    /// <summary>Takes parcels of a type away, historic ones and seeds too, and what only they used.</summary>
    private void Take(ParcelType type, ParcelRow[] rows)
    {
        (Guid, Geometry?, double)[] current = As(rows.Where(r => r.IsCurrent && !r.IsSeed));
        ParcelRow[] past = [.. rows.Where(r => !r.IsCurrent && !r.IsSeed)];

        foreach (ParcelRow row in rows)
        {
            End(row, null);
        }

        if (current.Length > 0)
        {
            Settle(type, [], current, null);
        }

        if (past.Length == 0 || Around(past.Select(p => p.Shape)) is not { } box)
        {
            return;
        }

        // A line of the past goes with the last parcel, of any time, that it bounds.
        XySequence[] gone = [.. past.SelectMany(p => ParcelMeasures.Rings(p.Shape)).Select(r => r.Coordinates)];
        XySequence[] stay = [.. sheet.Of(type.PolygonLayerId).Where(p => !p.IsSeed && Meets(p, box)).SelectMany(p => ParcelMeasures.Rings(p.Shape)).Select(r => r.Coordinates)];
        ParcelRow[] lines = [.. sheet.Of(type.LineLayerId).Where(l => !l.IsCurrent && ParcelMeasures.Run(l.Shape) is not null && Meets(l, box))];
        ParcelPlane plane = ParcelPlane.Of([.. gone, .. stay, .. lines.Select(l => ParcelMeasures.Run(l.Shape)!.Value)], Near);
        HashSet<int> theirs = [.. plane.Paths.Take(gone.Length).SelectMany(p => p).Select(h => h >> 1)];
        theirs.ExceptWith(plane.Paths.Skip(gone.Length).Take(stay.Length).SelectMany(p => p).Select(h => h >> 1));
        HashSet<int> loose = [];

        for (int i = 0; i < lines.Length; i++)
        {
            int[] halves = plane.Paths[gone.Length + stay.Length + i];

            if (halves.Length > 0 && halves.All(h => theirs.Contains(h >> 1)))
            {
                End(lines[i], null);
                loose.Add(plane.From(halves[0]));
                loose.Add(plane.To(halves[^1]));
            }
        }

        foreach (ParcelRow point in sheet.Of(Fabric.PointsLayerId).Where(p => !p.IsCurrent && !p.Yes(ParcelField.Preserve) && p.Shape is Point { IsEmpty: false }).ToArray())
        {
            Point at = (Point)point.Shape!;

            if (plane.Find(at.X, at.Y) is >= 0 and int node && loose.Contains(node) && !Ends(at.X, at.Y))
            {
                End(point, null);
            }
        }

        bool Ends(double x, double y) => Fabric.Types.Select(t => t.LineLayerId).Append(Fabric.ConnectionsLayerId).Distinct().SelectMany(sheet.Of).Any(l =>
            ParcelMeasures.Run(l.Shape) is { } run && (Same(run.X(0), run.Y(0), x, y) || Same(run.X(run.Count - 1), run.Y(run.Count - 1), x, y)));
    }

    private bool Same(double ax, double ay, double bx, double by) => ((ax - bx) * (ax - bx)) + ((ay - by) * (ay - by)) <= Near * Near * 1.0001;

    /// <summary>Copies the lines of parcels, to build new parcels of them, with a seed in every loop they make.</summary>
    /// <param name="parents">The parcels.</param>
    /// <param name="record">The record of the copies.</param>
    /// <param name="targetLayerId">The parcel type the copies are of.</param>
    /// <param name="retire">Whether the parcels and their lines become historic.</param>
    /// <param name="lineValues">Whether the copies have the lines' values.</param>
    /// <param name="parcelValues">Whether the seeds have the parcels' values.</param>
    /// <param name="overrides">Values for the copies of the lines.</param>
    /// <param name="seeds">Values for the seeds, such as their subtype.</param>
    /// <returns>The copies and the seeds.</returns>
    public IReadOnlyList<ParcelRow> CopyLines(
        IReadOnlyCollection<ParcelRef> parents, Guid record, int targetLayerId, bool retire, bool lineValues, bool parcelValues,
        IReadOnlyDictionary<string, object?>? overrides = null, IReadOnlyDictionary<string, object?>? seeds = null)
    {
        ArgumentNullException.ThrowIfNull(parents);
        ParcelType target = Type(targetLayerId);
        Record(record);
        ParcelRow[] rows = Each(parents, Current);
        List<ParcelRow> lines = [];

        foreach (IGrouping<int, ParcelRow> kind in rows.GroupBy(r => r.LayerId))
        {
            List<ParcelRow> copies = Copies([.. kind], Type(kind.Key), target, record, lineValues, out List<ParcelRow> bound);

            // A line that bounds a neighbour too is retired with them: a build that leaves it as it was makes it current again.
            foreach (ParcelRow row in retire ? [.. kind, .. bound] : (IEnumerable<ParcelRow>)[])
            {
                End(row, record);
            }

            lines.AddRange(copies);
        }

        foreach (ParcelRow line in lines)
        {
            Override(line, overrides);
        }

        Corners([.. lines.Select(l => ParcelMeasures.Run(l.Shape)!.Value).SelectMany(Ends)], record);
        return [.. lines, .. Seeds(target, lines, record, null, parcelValues ? rows : [], seeds)];
    }

    // ------------------------------------------------------------------------------------------------ seeds and building

    /// <summary>Makes a seed in every loop that the lines of a record close.</summary>
    /// <param name="record">The record.</param>
    /// <param name="extent">The box the loops are in; null for all of them.</param>
    /// <returns>The seeds.</returns>
    public IReadOnlyList<ParcelRow> CreateSeeds(Guid record, (double XMin, double YMin, double XMax, double YMax)? extent = null)
    {
        Record(record);
        return [.. Fabric.Types.SelectMany(t => Seeds(t, [.. sheet.Of(t.LineLayerId).Where(l => l.IsCurrent && l.IdIn(ParcelField.CreatedByRecord) == record)], record, extent, []))];
    }

    private List<ParcelRow> Seeds(
        ParcelType type, IReadOnlyList<ParcelRow> lines, Guid record, (double XMin, double YMin, double XMax, double YMax)? extent, IReadOnlyList<ParcelRow> like,
        IReadOnlyDictionary<string, object?>? overrides = null)
    {
        List<ParcelRow> made = [];

        // Lines without a floor are on one floor together, and not on the ground floor.
        foreach (IGrouping<double?, ParcelRow> level in lines.Where(l => ParcelMeasures.Run(l.Shape) is not null).GroupBy(l => l.Number(ParcelField.FloorOrder)))
        {
            ParcelPlane plane = ParcelPlane.Of([.. level.Select(l => ParcelMeasures.Run(l.Shape)!.Value)], Near);
            HashSet<int> taken = [.. sheet.Of(type.PolygonLayerId).Where(p => p.IsCurrent && p.IdIn(ParcelField.CreatedByRecord) == record && Floor(p) == (level.Key ?? 0))
                .Select(p => p.Shape is null ? null : GeometryMeasures.LabelPoint(p.Shape)).Where(p => p is not null).Select(p => plane.FaceAt(p!.X, p.Y))];

            for (int f = 0; f < plane.FaceCount; f++)
            {
                if (taken.Contains(f) || plane.Assemble(g => g == f) is not { } shape || GeometryMeasures.LabelPoint(shape) is not { } at
                    || (extent is { } e && ParcelMeasures.Box(shape) is { } b && (b.XMin > e.XMax || b.XMax < e.XMin || b.YMin > e.YMax || b.YMax < e.YMin)))
                {
                    continue;
                }

                if (made.Count == MostSeeds)
                {
                    throw new ParcelException($"The lines close more than {MostSeeds:N0} loops. Give an extent, and make the seeds part by part.");
                }

                ParcelRow? parent = like.FirstOrDefault(p => Floor(p) == (level.Key ?? 0) && Overlay([p.Shape, shape], c => c[0] && c[1]) is { } both && AreaOf(both) > AreaOf(shape) / 2);
                ParcelRow seed = Make(type.PolygonLayerId, Seed(shape, at), record, parent, overrides);
                seed[ParcelField.IsSeed] = 1;

                if (type.Strata && level.Key is { } floor)
                {
                    seed[ParcelField.FloorOrder] = floor;
                }

                made.Add(seed);
            }
        }

        return made;
    }

    /// <summary>The small circle that stands for a parcel until it is built: a metre around the middle, or less where there is no room.</summary>
    private MultiPolygon Seed(Geometry shape, Point at)
    {
        double room = double.MaxValue;

        foreach (LinearRing ring in ParcelMeasures.Rings(shape))
        {
            (double X, double Y)[] places = ParcelMeasures.Places(ring.Coordinates);

            for (int i = 1; i < places.Length; i++)
            {
                room = Math.Min(room, Away(at.X, at.Y, places[i - 1], places[i]));
            }
        }

        const int Sides = 24;
        double radius = Math.Min(1 / Fabric.MetresPerUnit, room / 2);
        double[] xy = new double[(Sides + 1) * 2];

        for (int i = 0; i <= Sides; i++)
        {
            double turn = i % Sides * 2 * Math.PI / Sides;
            (xy[i * 2], xy[(i * 2) + 1]) = (at.X + (radius * Math.Cos(turn)), at.Y + (radius * Math.Sin(turn)));
        }

        return new MultiPolygon([new Polygon(new LinearRing(XySequence.Wrap(xy)))]);
    }

    /// <summary>How far a place is from a straight line between two others.</summary>
    private static double Away(double x, double y, (double X, double Y) a, (double X, double Y) b)
    {
        double dx = b.X - a.X, dy = b.Y - a.Y, all = (dx * dx) + (dy * dy);
        double t = all == 0 ? 0 : Math.Clamp((((x - a.X) * dx) + ((y - a.Y) * dy)) / all, 0, 1);
        return Math.Sqrt(Math.Pow(x - a.X - (t * dx), 2) + Math.Pow(y - a.Y - (t * dy), 2));
    }

    /// <summary>Makes parcels of seeds and the lines around them, and the lines and corners that parcels lack.</summary>
    /// <param name="record">The record whose parcels are built; null for those in an extent, whatever their record.</param>
    /// <param name="extent">The extent.</param>
    /// <param name="only">Only these parcels, of those; null for all of them.</param>
    /// <returns>How many parcels were built.</returns>
    public int Build(Guid? record, (double XMin, double YMin, double XMax, double YMax)? extent = null, IReadOnlySet<Guid>? only = null)
    {
        if (record is { } id)
        {
            Record(id);
            Touch(id);
        }

        bool Mine(ParcelRow p) => p.IsCurrent && only?.Contains(p.Id) != false && (record is null || p.IdIn(ParcelField.CreatedByRecord) == record)
            && (extent is not { } e || (ParcelMeasures.Box(p.Shape) is { } b && b.XMin <= e.XMax && b.XMax >= e.XMin && b.YMin <= e.YMax && b.YMax >= e.YMin));

        int count = Fabric.Types.Sum(t => sheet.Of(t.PolygonLayerId).Count(Mine));

        if (count > MostParcels)
        {
            throw new ParcelException($"{count:N0} parcels are more than the {MostParcels:N0} that are built at once. Build them by extent, part by part.");
        }

        int built = 0;
        HashSet<Guid> theirs = record is { } asked ? [asked] : [];

        foreach (ParcelType type in Fabric.Types)
        {
            foreach (IGrouping<Guid?, ParcelRow> group in sheet.Of(type.PolygonLayerId).Where(Mine).ToArray().GroupBy(p => p.IdIn(ParcelField.CreatedByRecord)))
            {
                ParcelRow[] rows = [.. group];
                ParcelRow[] grown = Grow(type, [.. rows.Where(r => r.IsSeed)], l => l.IdIn(ParcelField.CreatedByRecord) == group.Key);
                ParcelRow[] replaced = group.Key is { } by ? Replaced(type, grown, by) : [];
                (Guid, Geometry?, double)[] before = As(replaced);

                foreach (ParcelRow old in replaced)
                {
                    End(old, group.Key);
                }

                if (group.Key is { } own)
                {
                    Unchanged(type, own);
                    theirs.Add(own);
                }

                ParcelRow[] made = [.. rows.Where(r => !r.IsSeed && ParcelMeasures.Box(r.Shape) is not null)];
                _building = true;
                Settle(type, made, before, group.Key, split: false);
                _building = false;
                Touch(group.Key);
                built += made.Length;

                if (group.Key is { } known && sheet.Find(Fabric.RecordsLayerId, known)?[ParcelField.CogoAccuracy] is { } accuracy)
                {
                    foreach (ParcelRow line in sheet.Of(type.LineLayerId).Where(l => l.IdIn(ParcelField.CreatedByRecord) == known))
                    {
                        line[ParcelField.CogoAccuracy] = accuracy;
                    }
                }
            }
        }

        // Beside parcels that were named, lines are here whose ends lie past what was read; what they lack is not known.
        if (only is not null)
        {
            return built;
        }

        // A line has a corner at each end, whether or not it bounds a parcel yet.
        foreach (IGrouping<Guid, ParcelRow> lines in Fabric.Types.Select(t => t.LineLayerId).Append(Fabric.ConnectionsLayerId).Distinct().SelectMany(sheet.Of)
            .Where(l => l.IsCurrent && l.IdIn(ParcelField.CreatedByRecord) is { } by && theirs.Contains(by) && (extent is not { } e || Meets(l, e)))
            .GroupBy(l => l.IdIn(ParcelField.CreatedByRecord)!.Value).ToArray())
        {
            Corners([.. lines.Select(l => ParcelMeasures.Run(l.Shape)).OfType<XySequence>().SelectMany(Ends)], lines.Key);
        }

        return built;
    }

    private static (double, double)[] Ends(XySequence run) => [(run.X(0), run.Y(0)), (run.X(run.Count - 1), run.Y(run.Count - 1))];

    /// <summary>Makes parcels again of the seeds in an extent, of whatever lines are around them.</summary>
    /// <param name="extent">The extent.</param>
    /// <returns>How many parcels were made.</returns>
    public int Reconstruct((double XMin, double YMin, double XMax, double YMax) extent)
    {
        int built = 0;

        foreach (ParcelType type in Fabric.Types)
        {
            ParcelRow[] seeds = [.. sheet.Of(type.PolygonLayerId).Where(p => p.IsSeed && p.IsCurrent
                && ParcelMeasures.Box(p.Shape) is { } b && b.XMin <= extent.XMax && b.XMax >= extent.XMin && b.YMin <= extent.YMax && b.YMax >= extent.YMin)];
            ParcelRow[] grown = Grow(type, seeds, _ => true);
            _building = true;
            Settle(type, grown, [], null, split: false);
            _building = false;
            built += grown.Length;

            foreach (ParcelRow one in grown)
            {
                Touch(one.IdIn(ParcelField.CreatedByRecord));
            }
        }

        return built;
    }

    /// <summary>Gives seeds the shape of the loop each is in. One that is in none, or in another's, stays a seed.</summary>
    private ParcelRow[] Grow(ParcelType type, ParcelRow[] seeds, Func<ParcelRow, bool> with)
    {
        List<ParcelRow> grown = [];

        foreach (IGrouping<double, ParcelRow> level in seeds.GroupBy(Floor))
        {
            ParcelRow[] lines = [.. sheet.Of(type.LineLayerId).Where(l => l.IsCurrent && Floor(l) == level.Key && ParcelMeasures.Run(l.Shape) is not null && with(l))];

            if (lines.Length == 0)
            {
                continue;
            }

            ParcelPlane plane = ParcelPlane.Of([.. lines.Select(l => ParcelMeasures.Run(l.Shape)!.Value)], Near);
            HashSet<int> taken = [];

            foreach (ParcelRow seed in level)
            {
                // A seed of several parts is a parcel of several parts.
                HashSet<int> faces = [.. (seed.Shape switch { MultiPolygon m => m.Parts, Polygon p => [p], _ => (IReadOnlyList<Polygon>)[] })
                    .Where(p => !p.IsEmpty).Select(p => GeometryMeasures.LabelPoint(p)!).Select(p => plane.FaceAt(p.X, p.Y))];

                if (faces.Count == 0 || faces.Contains(ParcelPlane.Outside) || faces.Overlaps(taken))
                {
                    continue;
                }

                taken.UnionWith(faces);
                seed.Shape = plane.Assemble(faces.Contains);
                seed[ParcelField.IsSeed] = 0;
                grown.Add(seed);
            }
        }

        return [.. grown];
    }

    /// <summary>The older parcels whose ground the parcels just made cover whole.</summary>
    private ParcelRow[] Replaced(ParcelType type, ParcelRow[] grown, Guid record)
    {
        List<ParcelRow> all = [];

        foreach (IGrouping<double, ParcelRow> level in grown.GroupBy(Floor))
        {
            if (Around(level.Select(g => g.Shape)) is not { } box || Union(level.Select(g => g.Shape)) is not { } ground)
            {
                continue;
            }

            all.AddRange(sheet.Of(type.PolygonLayerId).Where(p => p.IsCurrent && !p.IsSeed && p.IdIn(ParcelField.CreatedByRecord) != record && Floor(p) == level.Key
                && Meets(p, box) && Overlay([p.Shape, ground], c => c[0] && !c[1]) is var rest && AreaOf(rest) <= Sliver(rest)));
        }

        return [.. all];
    }

    /// <summary>Gives back the lines that were retired to be copied, where the copy was not changed.</summary>
    private void Unchanged(ParcelType type, Guid record)
    {
        foreach (ParcelRow copy in sheet.Of(type.LineLayerId).Where(l => l.IdIn(ParcelField.CreatedByRecord) == record && l.IsCurrent && l.IdIn(ParcelField.ParentLineId) is not null).ToArray())
        {
            if (sheet.Find(type.LineLayerId, copy.IdIn(ParcelField.ParentLineId)!.Value) is { } first && first.IdIn(ParcelField.RetiredByRecord) == record
                && ParcelMeasures.Run(copy.Shape) is { } a && ParcelMeasures.Run(first.Shape) is { } b && a.Count == b.Count
                && Enumerable.Range(0, a.Count).All(i => Same(a.X(i), a.Y(i), b.X(i), b.Y(i)))
                && ((string[])[ParcelField.Direction, ParcelField.Distance, ParcelField.Radius, ParcelField.ArcLength]).All(f => copy.Number(f) == first.Number(f)))
            {
                first[ParcelField.RetiredByRecord] = null;
                first[ParcelField.IsRetired] = 0;
                End(copy, null);
            }
        }
    }

    /// <summary>Makes parcels seeds again, and leaves their lines to be edited.</summary>
    /// <param name="parcels">The parcels.</param>
    public void ShrinkToSeed(IReadOnlyCollection<ParcelRef> parcels)
    {
        ArgumentNullException.ThrowIfNull(parcels);

        foreach (ParcelRow row in Each(parcels, Current))
        {
            row.Shape = Seed(row.Shape!, GeometryMeasures.LabelPoint(row.Shape!)!);
            row[ParcelField.IsSeed] = 1;
            row[ParcelField.CalculatedArea] = row[ParcelField.MiscloseDistance] = row[ParcelField.MiscloseRatio] = null;
            Touch(row.IdIn(ParcelField.CreatedByRecord));
        }
    }

    // ------------------------------------------------------------------------------------------------ records and history

    /// <summary>Gives features to a record.</summary>
    /// <param name="features">The features.</param>
    /// <param name="record">The record.</param>
    /// <param name="retires">Whether the record is the one that retired them, and not the one that made them.</param>
    public void Assign(IReadOnlyCollection<ParcelRef> features, Guid record, bool retires)
    {
        ArgumentNullException.ThrowIfNull(features);
        Record(record);

        foreach (ParcelRow row in Each(features, Featured))
        {
            string field = retires ? ParcelField.RetiredByRecord : ParcelField.CreatedByRecord;

            if (Fabric.OfPolygons(row.LayerId) is not null)
            {
                Touch(row.IdIn(field));
                Touch(record);
            }

            row[field] = record;

            if (retires)
            {
                row[ParcelField.IsRetired] = 1;
            }
        }
    }

    private ParcelRow Featured(ParcelRef one) => Fabric.FeatureLayers.Contains(one.LayerId) ? Row(one)
        : throw new ParcelException($"Layer {one.LayerId} has no parcels, lines or points of the fabric.");

    /// <summary>Gives everything one record made or retired to another.</summary>
    /// <param name="from">The record.</param>
    /// <param name="to">The other.</param>
    /// <param name="delete">Whether the first is deleted.</param>
    public void Reassign(Guid from, Guid to, bool delete)
    {
        ParcelRow source = Record(from);
        Record(to);

        if (from == to)
        {
            throw new ParcelException("The two records are one.");
        }

        foreach (ParcelRow row in Fabric.FeatureLayers.SelectMany(sheet.Of))
        {
            foreach (string field in (string[])[ParcelField.CreatedByRecord, ParcelField.RetiredByRecord])
            {
                if (row.IdIn(field) == from)
                {
                    row[field] = to;
                }
            }
        }

        Touch(to);

        if (delete)
        {
            ParcelSheet.Remove(source);
        }
        else
        {
            Touch(from);
        }
    }

    /// <summary>Makes features historic, or current again.</summary>
    /// <param name="features">The features.</param>
    /// <param name="historic">Whether they become historic.</param>
    /// <param name="record">The record that retires them, or that they are current by.</param>
    public void SetHistory(IReadOnlyCollection<ParcelRef> features, bool historic, Guid record)
    {
        ArgumentNullException.ThrowIfNull(features);
        Record(record);

        foreach (ParcelRow row in Each(features, Featured))
        {
            if (Fabric.OfPolygons(row.LayerId) is not null)
            {
                Touch(row.IdIn(ParcelField.CreatedByRecord));
                Touch(row.IdIn(ParcelField.RetiredByRecord));
                Touch(record);
            }

            row[historic ? ParcelField.RetiredByRecord : ParcelField.CreatedByRecord] = record;
            row[ParcelField.IsRetired] = historic ? 1 : 0;

            if (!historic)
            {
                row[ParcelField.RetiredByRecord] = null;
            }
        }
    }

    /// <summary>Puts the labels of lines on the side of the one parcel they bound, and on the line where they bound two.</summary>
    /// <param name="features">The lines, or parcels whose lines are meant.</param>
    public void PlaceLabels(IReadOnlyCollection<ParcelRef> features)
    {
        ArgumentNullException.ThrowIfNull(features);
        ParcelRow[] rows = Each(features, Featured);

        foreach (ParcelType type in Fabric.Types)
        {
            ParcelRow[] of = [.. rows.Where(r => r.LayerId == type.PolygonLayerId && !r.IsSeed)];

            foreach (IGrouping<double, ParcelRow> level in rows.Where(r => r.LayerId == type.LineLayerId).Concat(of).GroupBy(Floor))
            {
                if (Around(level.Select(r => r.Shape)) is not { } box)
                {
                    continue;
                }

                HashSet<ParcelRow> asked = [.. level];
                ParcelRow[] lines = [.. sheet.Of(type.LineLayerId).Where(l => (asked.Contains(l) || (l.IsCurrent && level.Any(r => r.LayerId == type.PolygonLayerId))) && Floor(l) == level.Key && Meets(l, box) && ParcelMeasures.Run(l.Shape) is not null)];
                ParcelRow[] parcels = [.. sheet.Of(type.PolygonLayerId).Where(p => p.IsCurrent && !p.IsSeed && Floor(p) == level.Key && Meets(p, box))];
                List<XySequence> rings = [];
                List<ParcelRow> owners = [];

                foreach (ParcelRow parcel in parcels)
                {
                    foreach (LinearRing ring in ParcelMeasures.Rings(parcel.Shape))
                    {
                        rings.Add(ring.Coordinates);
                        owners.Add(parcel);
                    }
                }

                ParcelPlane plane = ParcelPlane.Of([.. rings, .. lines.Select(l => ParcelMeasures.Run(l.Shape)!.Value)], Near);
                bool[][] inside = [.. parcels.Select(p => plane.Inside(owners.Select((o, i) => (o, i)).Where(x => x.o == p).SelectMany(x => plane.Paths[x.i])))];
                HashSet<int> wanted = [.. owners.Select((o, i) => (o, i)).Where(x => asked.Contains(x.o)).SelectMany(x => plane.Paths[x.i]).Select(h => h >> 1)];

                for (int i = 0; i < lines.Length; i++)
                {
                    int[] halves = plane.Paths[rings.Count + i];

                    if (halves.Length == 0 || (!asked.Contains(lines[i]) && !halves.Any(h => wanted.Contains(h >> 1))))
                    {
                        continue;
                    }

                    bool On(int half) => plane.FaceOf(half) is >= 0 and int face && inside.Any(p => p[face]);
                    double left = halves.Where(On).Sum(plane.Length), right = halves.Where(h => On(h ^ 1)).Sum(plane.Length);

                    if (left > 0 || right > 0)
                    {
                        lines[i][ParcelField.LabelPosition] = left > 0 && right > 0 ? 3 : left > 0 ? 2 : 1;
                    }
                }
            }
        }
    }

    // ------------------------------------------------------------------------------------------------ moving ground and corners

    /// <summary>Takes a piece of land from some parcels and gives it to others.</summary>
    /// <param name="land">The parcel that is the piece.</param>
    /// <param name="sources">The parcels it is taken from; none where it was nobody's.</param>
    /// <param name="targets">The parcels it goes to.</param>
    /// <param name="record">The record that transfers it.</param>
    /// <param name="unit">The unit of area.</param>
    /// <returns>The parcels made.</returns>
    public IReadOnlyList<ParcelRow> Transfer(ParcelRef land, IReadOnlyCollection<ParcelRef> sources, IReadOnlyCollection<ParcelRef> targets, Guid record, int unit)
    {
        ArgumentNullException.ThrowIfNull(sources);
        ArgumentNullException.ThrowIfNull(targets);
        Record(record);
        ParcelRow piece = Current(land);
        ParcelRow[] from = [.. sources.Distinct().Select(Current)], to = Each(targets, Current);

        if (from.Select(f => f.LayerId).Distinct().Count() > 1 || to.Select(t => t.LayerId).Distinct().Count() > 1)
        {
            throw new ParcelException("The parcels the land comes from are of one type, and so are those it goes to.");
        }

        if (from.Length > 1 && to.Length > 1)
        {
            throw new ParcelException("Land that comes from several parcels goes to one.");
        }

        if (from.Intersect(to).Any() || from.Contains(piece) || to.Contains(piece))
        {
            throw new ParcelException("The land, the parcels it comes from and those it goes to are different parcels.");
        }

        List<(ParcelType Type, ParcelRow Row)> made = [];
        List<(ParcelType Type, ParcelRow Row)> ended = [];

        foreach (ParcelRow source in from)
        {
            MultiPolygon? taken = Overlay([source.Shape, piece.Shape], c => c[0] && c[1]), rest = Overlay([source.Shape, piece.Shape], c => c[0] && !c[1]);

            if (AreaOf(taken) <= Sliver(taken))
            {
                throw new ParcelException($"The land does not overlap the parcel {Called(source)}.");
            }

            ended.Add((Type(source.LayerId), source));

            if (AreaOf(rest) > Sliver(rest))
            {
                ParcelRow left = Make(source.LayerId, rest, record, source);

                if (Stated(source, unit) is { } area)
                {
                    State(left, area * AreaOf(rest) / AreaOf(source.Shape), unit);
                }

                made.Add((Type(source.LayerId), left));
            }
        }

        MultiPolygon?[] shares = to.Length == 1 ? [Union([piece.Shape])] : Among(piece.Shape!, [.. to.Select(t => t.Shape!)]);

        for (int i = 0; i < to.Length; i++)
        {
            if (AreaOf(shares[i]) <= Sliver(shares[i]))
            {
                continue;
            }

            ParcelRow grown = Make(to[i].LayerId, Union([to[i].Shape, shares[i]]), record, to[i]);
            State(grown, Stated(to[i], unit) + (Stated(piece, unit) * AreaOf(shares[i]) / AreaOf(piece.Shape)), unit);
            made.Add((Type(to[i].LayerId), grown));
            ended.Add((Type(to[i].LayerId), to[i]));
        }

        // The piece is part of the parcels it went to now. Of another type, it goes on saying what was transferred.
        if (piece.LayerId == to[0].LayerId || (from.Length > 0 && piece.LayerId == from[0].LayerId))
        {
            ended.Add((Type(piece.LayerId), piece));
        }

        Dictionary<ParcelType, (Guid, Geometry?, double)[]> before = ended.GroupBy(e => e.Type).ToDictionary(g => g.Key, g => As(g.Select(e => e.Row)));

        foreach ((_, ParcelRow row) in ended)
        {
            End(row, record);
        }

        foreach (ParcelType type in ended.Concat(made).Select(m => m.Type).Distinct().ToArray())
        {
            Settle(type, [.. made.Where(m => m.Type == type).Select(m => m.Row)], before.GetValueOrDefault(type, []), record);
        }

        return [.. made.Select(m => m.Row)];
    }

    /// <summary>
    /// Shares a piece of land among the parcels beside it: each has the ground that is nearest to where it meets the piece. Along a
    /// road that is given up, that is up to the middle, and between two lots straight across from their common corner.
    /// </summary>
    private MultiPolygon?[] Among(Geometry land, Geometry[] parcels)
    {
        XySequence[] own = [.. ParcelMeasures.Rings(land).Select(r => r.Coordinates)];
        List<XySequence> paths = [.. own];
        List<int> of = [];

        for (int i = 0; i < parcels.Length; i++)
        {
            foreach (LinearRing ring in ParcelMeasures.Rings(parcels[i]))
            {
                paths.Add(ring.Coordinates);
                of.Add(i);
            }
        }

        ParcelPlane plane = ParcelPlane.Of(paths, Near);
        Dictionary<int, int> beside = [];

        for (int i = 0; i < of.Count; i++)
        {
            foreach (int h in plane.Paths[own.Length + i])
            {
                beside.TryAdd(h >> 1, of[i]);
            }
        }

        List<(int Of, (double X, double Y) A, (double X, double Y) B)> fronts = [];
        List<XySequence> cuts = [];
        (double XMin, double YMin, double XMax, double YMax) box = ParcelMeasures.Box(land)!.Value;
        double reach = 2 * Math.Sqrt(Math.Pow(box.XMax - box.XMin, 2) + Math.Pow(box.YMax - box.YMin, 2));

        void Cut(double x, double y, double dx, double dy)
        {
            double d = Math.Sqrt((dx * dx) + (dy * dy));

            if (d > 0)
            {
                cuts.Add(XySequence.Wrap([x - (dx / d * reach), y - (dy / d * reach), x + (dx / d * reach), y + (dy / d * reach)]));
            }
        }

        foreach (int[] ring in plane.Paths.Take(own.Length))
        {
            int[] owner = [.. ring.Select(h => beside.GetValueOrDefault(h >> 1, -1))];

            for (int i = 0; i < ring.Length; i++)
            {
                int next = (i + 1) % ring.Length;
                ((double X, double Y) a, (double X, double Y) b, (double X, double Y) c) = (plane.At(plane.From(ring[i])), plane.At(plane.To(ring[i])), plane.At(plane.To(ring[next])));

                if (owner[i] >= 0)
                {
                    fronts.Add((owner[i], a, b));
                }

                // From a corner where one parcel ends and another begins, the line that halves the angle there.
                if (owner[i] >= 0 && owner[next] >= 0 && owner[i] != owner[next])
                {
                    double one = Math.Atan2(b.Y - a.Y, b.X - a.X), other = Math.Atan2(c.Y - b.Y, c.X - b.X);
                    double middle = one + (Math.IEEERemainder(other - one, 2 * Math.PI) / 2) + (Math.PI / 2);
                    Cut(b.X, b.Y, Math.Cos(middle), Math.Sin(middle));
                }
            }
        }

        if (Enumerable.Range(0, parcels.Length).FirstOrDefault(i => fronts.All(f => f.Of != i), -1) is >= 0 and int lost)
        {
            throw new ParcelException($"The land does not touch parcel {lost + 1} of those it goes to. Land that goes to several parcels borders on each.");
        }

        // Between two fronts that face each other, the line halfway.
        HashSet<(long, long, long)> seen = [];

        for (int i = 0; i < fronts.Count; i++)
        {
            for (int j = i + 1; j < fronts.Count; j++)
            {
                (int p, (double X, double Y) a, (double X, double Y) b) = fronts[i];
                (int q, (double X, double Y) c, (double X, double Y) d) = fronts[j];
                double one = Math.Atan2(b.Y - a.Y, b.X - a.X), back = Math.Atan2(c.Y - d.Y, c.X - d.X), turn = Math.IEEERemainder(back - one, 2 * Math.PI);

                if (p == q || Math.Abs(turn) > Math.PI / 4)
                {
                    continue;
                }

                double way = one + (turn / 2), dx = Math.Cos(way), dy = Math.Sin(way);

                // A place as far from the one as from the other: where they would meet, or halfway where they never do.
                double cross = (Math.Cos(one) * Math.Sin(back)) - (Math.Sin(one) * Math.Cos(back)), x = (a.X + c.X) / 2, y = (a.Y + c.Y) / 2;

                if (Math.Abs(cross) > 1e-9)
                {
                    double t = (((c.X - a.X) * Math.Sin(back)) - ((c.Y - a.Y) * Math.Cos(back))) / cross;
                    (x, y) = (a.X + (t * Math.Cos(one)), a.Y + (t * Math.Sin(one)));
                }

                double off = ((x - box.XMin) * -dy) + ((y - box.YMin) * dx);

                if (seen.Count < 200 && seen.Add(((long)Math.Round(off / Near / 10), (long)Math.Round(dx * 1e6), (long)Math.Round(dy * 1e6))))
                {
                    // The place may be far away, where the two directions all but meet.
                    double along = ((box.XMin - x) * dx) + ((box.YMin - y) * dy);
                    Cut(x + (along * dx), y + (along * dy), dx, dy);
                }
            }
        }

        return Split(land, cuts, parcels.Length, (x, y) => fronts.MinBy(f => Away(x, y, f.A, f.B)).Of);
    }

    /// <summary>Makes one corner of several, and moves what ends at them.</summary>
    /// <param name="points">The points.</param>
    /// <param name="preserve">The point that stays, with its values.</param>
    /// <param name="location">The point whose place it has.</param>
    /// <param name="collapse">Whether lines and parcels between the points may go.</param>
    /// <param name="overrides">Values for the point.</param>
    /// <returns>The point.</returns>
    public ParcelRow MergePoints(
        IReadOnlyCollection<Guid> points, Guid preserve, Guid location, bool collapse, IReadOnlyDictionary<string, object?>? overrides = null)
    {
        ArgumentNullException.ThrowIfNull(points);
        ParcelRow[] rows = [.. points.Append(preserve).Append(location).Distinct().Select(p => Row(new ParcelRef(Fabric.PointsLayerId, p)))];

        if (rows.Length < 2)
        {
            throw new ParcelException("Name at least two points.");
        }

        if (rows.FirstOrDefault(r => r.Shape is not Point { IsEmpty: false } || !r.IsCurrent) is { } bad)
        {
            throw new ParcelException($"The point {Called(bad)} is {(bad.IsCurrent ? "without a shape" : "historic")}.");
        }

        Point at = (Point)rows.First(r => r.Id == location).Shape!;
        ParcelRow kept = rows.First(r => r.Id == preserve);
        ParcelRow[] moved = Moved([.. rows.Where(r => r.Id != location).Select(r => (Point)r.Shape!).Select(p => ((p.X, p.Y), (at.X, at.Y)))]);
        ParcelRow[] flat = [.. moved.Where(m => Fabric.OfPolygons(m.LayerId) is null ? m.LayerId != Fabric.PointsLayerId && Short(m) : AreaOf(m.Shape) <= Sliver(m.Shape))];

        // Two sides of a sliver that closed lie on each other: one of them is enough.
        ParcelRow[] twice = [.. moved.Except(flat).Where(m => Fabric.OfPolygons(m.LayerId) is null && m.LayerId != Fabric.PointsLayerId).Where(m =>
            sheet.Of(m.LayerId).Any(o => o != m && o.IsCurrent && Floor(o) == Floor(m) && !flat.Contains(o) && Alike(o, m) && (!moved.Contains(o) || o.Id.CompareTo(m.Id) < 0)))];

        if ((flat.Length > 0 || twice.Length > 0) && !collapse)
        {
            throw new ParcelException("There are lines or parcels between these points that would have no length or no area. Allow them to be removed.");
        }

        foreach (ParcelRow gone in flat.Concat(twice).Concat(rows.Where(r => r != kept)))
        {
            End(gone, null);
        }

        kept.Shape = new Point(at.X, at.Y);
        Override(kept, overrides);
        return kept;

        bool Short(ParcelRow line) => GeometryMeasures.Length(line.Shape!) <= Near * 2;

        bool Alike(ParcelRow one, ParcelRow other) => ParcelMeasures.Run(one.Shape) is { } a && ParcelMeasures.Run(other.Shape) is { } b && a.Count == b.Count
            && (Enumerable.Range(0, a.Count).All(i => Same(a.X(i), a.Y(i), b.X(i), b.Y(i))) || Enumerable.Range(0, a.Count).All(i => Same(a.X(i), a.Y(i), b.X(b.Count - 1 - i), b.Y(b.Count - 1 - i))));
    }

    /// <summary>Moves places, with every current point, line and parcel that has a corner there. Dimensions stay: only the drawing moves.</summary>
    /// <param name="moves">From where, and to where.</param>
    /// <returns>The features that moved.</returns>
    internal ParcelRow[] Moved(IReadOnlyList<((double X, double Y) From, (double X, double Y) To)> moves)
    {
        double cell = Near * 2;
        Dictionary<(long, long), List<((double X, double Y) From, (double X, double Y) To)>> there = [];

        void Put((double X, double Y) from, (double X, double Y) to)
        {
            (long, long) key = ((long)Math.Floor(from.X / cell), (long)Math.Floor(from.Y / cell));

            if (!there.TryGetValue(key, out List<((double, double), (double, double))>? all))
            {
                there[key] = all = [];
            }

            all.Add((from, to));
        }

        (double X, double Y)? At(double x, double y)
        {
            (long cx, long cy) = ((long)Math.Floor(x / cell), (long)Math.Floor(y / cell));

            for (long i = cx - 1; i <= cx + 1; i++)
            {
                for (long j = cy - 1; j <= cy + 1; j++)
                {
                    foreach (((double X, double Y) from, (double X, double Y) to) in there.TryGetValue((i, j), out List<((double X, double Y) From, (double X, double Y) To)>? all) ? all : [])
                    {
                        if (Same(from.X, from.Y, x, y))
                        {
                            return to;
                        }
                    }
                }
            }

            return null;
        }

        foreach (((double, double) from, (double, double) to) in moves)
        {
            Put(from, to);
        }

        // A corner that stays holds what passes through it.
        foreach (ParcelRow point in sheet.Of(Fabric.PointsLayerId).Where(p => p.IsCurrent))
        {
            if (point.Shape is Point { IsEmpty: false } p && At(p.X, p.Y) is null)
            {
                Put((p.X, p.Y), (p.X, p.Y));
            }
        }

        List<ParcelRow> moved = [];
        List<((double, double), (double, double))> inner = [];
        PassedPlaces passed = new([.. there.Values.SelectMany(v => v).Select(v => v.From)], Near);

        // Where a corner lies on the side of a parcel that has no corner of its own there, as beside a neighbour that was
        // divided, the side gets one: it is held or taken along there, and no gap opens between the two.
        (double X, double Y)[] Through((double X, double Y)[] places)
        {
            List<(double X, double Y)> all = [places[0]];

            for (int i = 1; i < places.Length; i++)
            {
                (double X, double Y)[] on = passed.On(places[i - 1], places[i]);

                if (on.Append(places[i - 1]).Append(places[i]).Any(p => At(p.X, p.Y) is { } to && to != p))
                {
                    all.AddRange(on);
                }

                all.Add(places[i]);
            }

            return [.. all];
        }

        foreach (ParcelRow line in Fabric.Types.Select(t => t.LineLayerId).Append(Fabric.ConnectionsLayerId).Distinct().SelectMany(sheet.Of).Where(l => l.IsCurrent))
        {
            if (ParcelMeasures.Run(line.Shape) is not { } run)
            {
                continue;
            }

            (double X, double Y)[] was = Through(ParcelMeasures.Places(run));
            (double X, double Y)?[] to = [.. was.Select(p => At(p.X, p.Y))];
            (double X, double Y)[] now = [.. was.Select((p, i) => to[i] ?? p)];

            if (was.SequenceEqual(now))
            {
                continue;
            }

            // What a line is drawn with between its ends turns and stretches with them: an arc stays an arc, and a river bank its shape.
            ((double ax, double ay), (double bx, double by), (double cx, double cy), (double dx, double dy)) = (was[0], was[^1], now[0], now[^1]);
            double all = Math.Pow(bx - ax, 2) + Math.Pow(by - ay, 2);

            if (was.Length > 2 && all > Near * Near)
            {
                double re = (((dx - cx) * (bx - ax)) + ((dy - cy) * (by - ay))) / all, im = (((dy - cy) * (bx - ax)) - ((dx - cx) * (by - ay))) / all;

                for (int i = 1; i < was.Length - 1; i++)
                {
                    if (to[i] is not null)
                    {
                        continue;
                    }

                    (double x, double y) = (was[i].X - ax, was[i].Y - ay);
                    now[i] = (cx + (re * x) - (im * y), cy + (im * x) + (re * y));
                    inner.Add((was[i], now[i]));
                }
            }

            line.Shape = new MultiLineString([new LineString(Sequence(now))]);
            moved.Add(line);
        }

        foreach (((double, double) from, (double, double) to) in inner)
        {
            Put(from, to);
        }

        foreach (ParcelRow parcel in Fabric.Types.SelectMany(t => sheet.Of(t.PolygonLayerId)).Where(p => p.IsCurrent && !p.IsSeed))
        {
            bool any = false;
            List<Polygon> parts = [];

            foreach (Polygon part in parcel.Shape switch { MultiPolygon m => m.Parts, Polygon p => [p], _ => (IReadOnlyList<Polygon>)[] })
            {
                LinearRing?[] rings = [.. ((IEnumerable<LinearRing>)[part.Shell, .. part.Holes]).Select(Ring)];

                if (rings[0] is { } shell)
                {
                    parts.Add(new Polygon(shell, [.. rings.Skip(1).OfType<LinearRing>()]));
                }
            }

            if (any)
            {
                parcel.Shape = new MultiPolygon([.. parts]);
                Touch(parcel.IdIn(ParcelField.CreatedByRecord));
                moved.Add(parcel);
            }

            LinearRing? Ring(LinearRing ring)
            {
                List<(double X, double Y)> places = [];

                foreach ((double x, double y) in Through(ParcelMeasures.Places(ring.Coordinates)))
                {
                    (double X, double Y)? to = At(x, y);
                    any |= to is { } t && t != (x, y);
                    (double X, double Y) place = to ?? (x, y);

                    if (places.Count == 0 || places[^1] != place)
                    {
                        places.Add(place);
                    }
                }

                return places.Count >= LinearRing.MinimumCoordinates ? new LinearRing(Sequence(places)) : null;
            }
        }

        foreach (ParcelRow point in sheet.Of(Fabric.PointsLayerId).Where(p => p.IsCurrent && p.Shape is Point { IsEmpty: false }))
        {
            Point p = (Point)point.Shape!;

            if (At(p.X, p.Y) is { } to && to != (p.X, p.Y))
            {
                point.Shape = new Point(to.X, to.Y);
                moved.Add(point);
            }
        }

        return [.. moved];

        static XySequence Sequence(IReadOnlyList<(double X, double Y)> places) => XySequence.Wrap([.. places.SelectMany(p => (double[])[p.X, p.Y])]);
    }

    /// <summary>Places, found by the straight line that passes through them.</summary>
    private sealed class PassedPlaces
    {
        private readonly Dictionary<(long, long), List<(double X, double Y)>> _cells = [];
        private readonly double _cell, _near, _x, _y;

        public PassedPlaces((double X, double Y)[] all, double near)
        {
            _near = near;

            if (all.Length == 0)
            {
                _cell = 1;
                return;
            }

            (_x, _y) = (all.Min(p => p.X), all.Min(p => p.Y));
            _cell = Math.Max(Math.Max(all.Max(p => p.X) - _x, all.Max(p => p.Y) - _y) / Math.Sqrt(all.Length), near * 4);

            foreach ((double X, double Y) place in all)
            {
                (long, long) key = (Cell(place.X - _x), Cell(place.Y - _y));

                if (!_cells.TryGetValue(key, out List<(double, double)>? there))
                {
                    _cells[key] = there = [];
                }

                there.Add(place);
            }
        }

        private long Cell(double along) => (long)Math.Floor(along / _cell);

        /// <summary>The places between two others, in the order they are passed.</summary>
        public (double X, double Y)[] On((double X, double Y) a, (double X, double Y) b)
        {
            (double dx, double dy) = (b.X - a.X, b.Y - a.Y);
            double length = Math.Sqrt((dx * dx) + (dy * dy));

            if (length <= _near * 2 || _cells.Count == 0)
            {
                return [];
            }

            List<(double Along, (double X, double Y) Place)> found = [];

            for (long i = Cell(Math.Min(a.X, b.X) - _near - _x); i <= Cell(Math.Max(a.X, b.X) + _near - _x); i++)
            {
                for (long j = Cell(Math.Min(a.Y, b.Y) - _near - _y); j <= Cell(Math.Max(a.Y, b.Y) + _near - _y); j++)
                {
                    foreach ((double X, double Y) p in _cells.TryGetValue((i, j), out List<(double X, double Y)>? all) ? all : [])
                    {
                        double along = (((p.X - a.X) * dx) + ((p.Y - a.Y) * dy)) / length, off = Math.Abs(((p.X - a.X) * dy) - ((p.Y - a.Y) * dx)) / length;

                        if (off <= _near && along > _near && along < length - _near && found.All(f => Math.Abs(f.Along - along) > _near))
                        {
                            found.Add((along, p));
                        }
                    }
                }
            }

            return [.. found.OrderBy(f => f.Along).Select(f => f.Place)];
        }
    }
}
