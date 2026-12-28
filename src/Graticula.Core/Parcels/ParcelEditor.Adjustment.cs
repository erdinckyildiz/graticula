using System;
using System.Collections.Generic;
using System.Linq;
using Graticula.Geometries;

namespace Graticula.Parcels;

/// <summary>The points and lines an adjustment is about, before the plane's place on the earth is known. Places are in the layers' units.</summary>
/// <param name="Points">The points.</param>
/// <param name="Places">Where each is said to be: the coordinates its owner gave it, or its shape.</param>
/// <param name="Lines">The lines, with the index of the point at each end.</param>
/// <param name="IsFree">Whether no point counts as known.</param>
public sealed record ParcelSurvey(
    IReadOnlyList<ParcelRow> Points, IReadOnlyList<(double X, double Y)> Places, IReadOnlyList<(ParcelRow Line, int From, int To)> Lines, bool IsFree);

/// <summary>What applying an adjustment came to.</summary>
/// <param name="Moved">How many points moved.</param>
/// <param name="Stayed">How many were near enough where they were.</param>
/// <param name="Held">How many were not to move.</param>
public sealed record ParcelApplied(int Moved, int Stayed, int Held);

public sealed partial class ParcelEditor
{
    /// <summary>What a consistency check writes as the source of its points.</summary>
    public const int FromCheck = 0;

    /// <summary>What an adjustment to control writes.</summary>
    public const int FromControl = 1;

    /// <summary>How far a point must move for the move to be applied, in metres, where nobody said.</summary>
    public const double Movement = 0.05;

    // An adjustment in the plane says nothing of heights; these are the numbers ArcGIS writes for them.
    private const double UpDeviation = 0.005, UpUncertainty = 0.0098;

    /// <summary>Gathers the measured lines of some features, or of the whole fabric, and the points they run between.</summary>
    /// <param name="features">Parcels, whose lines are meant, lines and connections. Points among them say nothing. None means every current line.</param>
    /// <param name="free">Whether the measurements are only tested against each other.</param>
    /// <returns>Them.</returns>
    /// <exception cref="ParcelException">A line ends without a point, or there is too little to adjust.</exception>
    public ParcelSurvey Survey(IReadOnlyCollection<ParcelRef> features, bool free)
    {
        ArgumentNullException.ThrowIfNull(features);
        ParcelRow[] rows = [.. features.Distinct().Select(Featured).Where(r => r.LayerId != Fabric.PointsLayerId)];
        ParcelRow[] lines = features.Count == 0
            ? [.. Fabric.Types.Select(t => t.LineLayerId).Append(Fabric.ConnectionsLayerId).Distinct().SelectMany(sheet.Of).Where(l => l.IsCurrent)]
            : [.. rows.Where(r => Fabric.OfPolygons(r.LayerId) is null).Concat(Fabric.Types.SelectMany(t => Around(t, [.. rows.Where(r => r.LayerId == t.PolygonLayerId)]))).Distinct()];
        double cell = Near * 2;
        Dictionary<(long, long), List<int>> there = [];
        List<ParcelRow> points = [];
        List<(double X, double Y)> places = [];
        List<(ParcelRow, int, int)> courses = [];
        ILookup<(long, long), ParcelRow> all = sheet.Of(Fabric.PointsLayerId).Where(p => p.Shape is Point { IsEmpty: false }).OrderByDescending(p => p.IsCurrent)
            .ToLookup(p => ((long)Math.Floor(((Point)p.Shape!).X / cell), (long)Math.Floor(((Point)p.Shape!).Y / cell)));

        IEnumerable<(long, long)> Cells(double x, double y)
        {
            (long cx, long cy) = ((long)Math.Floor(x / cell), (long)Math.Floor(y / cell));
            return Enumerable.Range(0, 9).Select(i => (cx - 1 + (i / 3), cy - 1 + (i % 3)));
        }

        int Station(double x, double y)
        {
            foreach ((long, long) key in Cells(x, y))
            {
                foreach (int i in there.TryGetValue(key, out List<int>? known) ? known : [])
                {
                    if (points[i].Shape is Point p && Same(p.X, p.Y, x, y))
                    {
                        return i;
                    }
                }
            }

            ParcelRow point = Cells(x, y).SelectMany(k => all[k]).Where(p => Same(((Point)p.Shape!).X, ((Point)p.Shape!).Y, x, y)).OrderByDescending(p => p.IsCurrent).FirstOrDefault()
                ?? throw new ParcelException($"A line ends at {x:0.###}, {y:0.###}, where there is no point. Build the parcels first.");
            Point at = (Point)point.Shape!;
            (long, long) mine = ((long)Math.Floor(at.X / cell), (long)Math.Floor(at.Y / cell));

            if (!there.TryGetValue(mine, out List<int>? here))
            {
                there[mine] = here = [];
            }

            here.Add(points.Count);
            points.Add(point);

            // Coordinates count where somebody says how good they are; on any other point they are a note.
            bool said = point.Number(ParcelField.AdjustmentConstraint) == Fixed || point.Number(ParcelField.XyAccuracy) is > 0;
            places.Add(said && point.Number(ParcelField.X) is { } gx && point.Number(ParcelField.Y) is { } gy ? (gx, gy) : (at.X, at.Y));
            return points.Count - 1;
        }

        foreach (ParcelRow line in lines)
        {
            if (ParcelMeasures.Run(line.Shape) is { } run && (Course(line) is var (bearing, distance)) && (bearing is not null || distance is not null))
            {
                (int from, int to) = (Station(run.X(0), run.Y(0)), Station(run.X(run.Count - 1), run.Y(run.Count - 1)));

                if (from != to)
                {
                    courses.Add((line, from, to));
                }
            }
        }

        if (courses.Count < 2)
        {
            throw new ParcelException("There are no two lines with a direction or a distance to adjust. Enter their dimensions first.");
        }

        if (!free && points.Count(p => p.Number(ParcelField.AdjustmentConstraint) == Fixed || p.Number(ParcelField.XyAccuracy) is > 0) < 2)
        {
            throw new ParcelException(
                "An adjustment to control needs at least two points whose place is known: constrained in X, Y and Z, or with an XY accuracy. Run a consistency check, or mark them.");
        }

        return new ParcelSurvey(points, places, courses, free);
    }

    private static (double? Bearing, double? Distance) Course(ParcelRow line)
    {
        double? distance = line.Number(ParcelField.Radius) is { } radius && radius != 0 && line.Number(ParcelField.ArcLength) is > 0 and { } arc
            ? 2 * Math.Abs(radius) * Math.Abs(Math.Sin(arc / Math.Abs(radius) / 2)) : line.Number(ParcelField.Distance) is > 0 and { } said ? said : null;
        return (line.Number(ParcelField.Direction), distance);
    }

    /// <summary>The lines that lie on the edges of parcels: current ones of current parcels, historic ones of historic.</summary>
    private IEnumerable<ParcelRow> Around(ParcelType type, ParcelRow[] parcels)
    {
        foreach (IGrouping<(double Floor, bool Current), ParcelRow> level in parcels.Where(p => !p.IsSeed).GroupBy(p => (Floor(p), p.IsCurrent)))
        {
            if (Around(level.Select(p => p.Shape)) is not { } box)
            {
                continue;
            }

            XySequence[] rings = [.. level.SelectMany(p => ParcelMeasures.Rings(p.Shape)).Select(r => r.Coordinates)];
            ParcelRow[] lines = [.. sheet.Of(type.LineLayerId).Where(l => l.IsCurrent == level.Key.Current && Floor(l) == level.Key.Floor && ParcelMeasures.Run(l.Shape) is not null && Meets(l, box))];
            ParcelPlane plane = ParcelPlane.Of([.. rings, .. lines.Select(l => ParcelMeasures.Run(l.Shape)!.Value)], Near);
            HashSet<int> edges = [.. plane.Paths.Take(rings.Length).SelectMany(p => p).Select(h => h >> 1)];

            for (int i = 0; i < lines.Length; i++)
            {
                if (plane.Paths[rings.Length + i].Any(h => edges.Contains(h >> 1)))
                {
                    yield return lines[i];
                }
            }
        }
    }

    /// <summary>Adjusts a survey and writes what came of it to the adjustment layers, in place of what they had. Nothing of the fabric moves.</summary>
    /// <param name="survey">The survey.</param>
    /// <param name="ground">Where each of its places is on the earth.</param>
    /// <param name="tolerance">How small the last corrections must be, in metres.</param>
    /// <returns>The adjusted network.</returns>
    public ParcelNetwork Analyze(ParcelSurvey survey, IReadOnlyList<ParcelGround> ground, double tolerance)
    {
        ArgumentNullException.ThrowIfNull(survey);
        ArgumentNullException.ThrowIfNull(ground);
        double metres = Fabric.MetresPerUnit;

        ParcelStation[] stations = [.. survey.Points.Select((p, i) => new ParcelStation(
            p, survey.Places[i].X * metres, survey.Places[i].Y * metres, p.Number(ParcelField.AdjustmentConstraint) == Fixed,
            p.Number(ParcelField.XyAccuracy) is > 0 and { } a ? a * metres : null, ground[i]))];

        ParcelCourse[] courses = [.. survey.Lines.Select(l =>
        {
            (double? bearing, double? distance) = Course(l.Line);
            double Height(int i) => survey.Points[i].Number(ParcelField.Z) ?? 0;
            double height = (Height(l.From) + Height(l.To)) / 2;

            if (height == 0 && l.Line.IdIn(ParcelField.CreatedByRecord) is { } id && sheet.Find(Fabric.RecordsLayerId, id)?.Number("AverageHeight") is { } said)
            {
                height = said;
            }

            return new ParcelCourse(
                l.Line, l.From, l.To, bearing, distance * metres,
                l.Line.Number(ParcelField.DirectionAccuracy) is > 0 and { } da ? da : DirectionAccuracy,
                l.Line.Number(ParcelField.DistanceAccuracy) is > 0 and { } sa ? sa * metres : DistanceAccuracy, height * metres);
        })];

        ParcelNetwork network = new(stations, courses, survey.IsFree);

        if (network.Freedom < 0)
        {
            throw new ParcelException(
                $"There are {network.Measurements:N0} measurements for {network.Unknowns:N0} unknown coordinates, too few to adjust. Add lines with directions and distances, or known points.");
        }

        network.Adjust(tolerance);

        foreach (ParcelRow old in ((int[])[Fabric.AdjustmentPointsLayerId, Fabric.AdjustmentLinesLayerId, Fabric.AdjustmentVectorsLayerId]).SelectMany(sheet.Of).ToArray())
        {
            ParcelSheet.Remove(old);
        }

        foreach (ParcelStation s in network.Stations)
        {
            WriteStation(s, survey.IsFree);
        }

        foreach (ParcelObservation one in network.Observations)
        {
            WriteObservation(network, one);
        }

        return network;
    }

    private void WriteStation(ParcelStation s, bool free)
    {
        double metres = Fabric.MetresPerUnit;
        (double x, double y) = (s.Now.X / metres, s.Now.Y / metres);
        Point was = (Point)s.Row.Shape!;
        ParcelRow row = sheet.Add(Fabric.AdjustmentPointsLayerId, new Point(x, y));

        foreach ((string field, object? value) in ((string, object?)[])
        [
            ("PointID", s.Row.Id), (ParcelField.Name, s.Row[ParcelField.Name]), ("Constrained", s.IsFixed && !free ? "CCC" : "FFC"),
            (ParcelField.X, s.Row.Number(ParcelField.X)), (ParcelField.Y, s.Row.Number(ParcelField.Y)), (ParcelField.Z, s.Row.Number(ParcelField.Z)),
            ("AdjustedX", x), ("AdjustedY", y), ("AdjustedZ", s.Row.Number(ParcelField.Z)), (ParcelField.XyAccuracy, s.Row.Number(ParcelField.XyAccuracy)),
            ("ZAccuracy", s.Row.Number("ZAccuracy")), (ParcelField.XyUncertainty, s.Uncertainty / metres), ("ZUncertainty", UpUncertainty / metres),
            ("StdDevE", s.East / metres), ("StdDevN", s.North / metres), ("StdDevUp", UpDeviation / metres), (ParcelField.EllipseMajor, s.Major / metres),
            (ParcelField.EllipseMinor, s.Minor / metres), (ParcelField.EllipseDirection, s.Bearing), ("UpdateSource", free ? FromCheck : FromControl),
        ])
        {
            row[field] = value;
        }

        if (!Same(was.X, was.Y, x, y))
        {
            sheet.Add(Fabric.AdjustmentVectorsLayerId, new MultiLineString([new LineString(XySequence.Wrap([was.X, was.Y, x, y]))]))["PointID"] = s.Row.Id;
        }
    }

    private void WriteObservation(ParcelNetwork network, ParcelObservation one)
    {
        // Angles are degrees and their deviations seconds, whatever the layers' unit is.
        double unit = one.Kind == ParcelMeasurement.Distance ? Fabric.MetresPerUnit : 1;
        bool point = one.Kind >= ParcelMeasurement.Latitude;
        ParcelRow At(int i) => network.Stations[i].Row;
        string? Name(int i) => At(i)[ParcelField.Name]?.ToString();
        ParcelRow row = sheet.Add(Fabric.AdjustmentLinesLayerId, one.Line?.Shape);

        foreach ((string field, object? value) in ((string, object?)[])
        [
            ("PointID", one.Kind == ParcelMeasurement.Distance ? null : At(one.From).Id), ("LineID", one.Line?.Id),
            ("Source", point ? "Points" : Fabric.OfLines(one.Line!.LayerId)?.Name ?? "Connections"), ("MeasurementType", (int)one.Kind),
            ("Point1Name", Name(one.From)), ("Point2Name", point ? null : Name(one.Back ?? one.To)), ("Point3Name", one.Back is null ? null : Name(one.To)),
            ("Measurement", one.Measured / unit), ("AdjustedMeasurement", one.Adjusted / unit), ("MeasurementCorrection", one.Correction / unit),
            ("MeasurementStdDev", one.Adjusted is null ? null : one.Deviation / unit), ("AdjustedStdDev", one.AdjustedDeviation / unit),
            ("Residual", one.CorrectionDeviation / unit), ("NormalStatistic", one.Normal), ("StudentStatistic", one.Student),
            ("PelzerReliablity", one.Reliability), ("Outlier", one.IsOutlier ? 1 : 0),
        ])
        {
            row[field] = value;
        }
    }

    /// <summary>Moves the fabric's points to where the last adjustment to control put them, with the lines and parcels at them.</summary>
    /// <param name="tolerance">How far a point must be from there to be moved, in the layers' units.</param>
    /// <param name="attributes">Whether how well each is known is written on it.</param>
    /// <returns>What it came to.</returns>
    /// <exception cref="ParcelException">There is no such adjustment.</exception>
    public ParcelApplied Apply(double tolerance, bool attributes)
    {
        ParcelRow[] results = [.. sheet.Of(Fabric.AdjustmentPointsLayerId)];

        if (results.Length == 0)
        {
            throw new ParcelException("There is no adjustment to apply. Run a weighted least squares analysis first.");
        }

        if (results.Any(r => r.Number("UpdateSource") != FromControl))
        {
            throw new ParcelException("The last analysis was a consistency check, whose places are not to be used. Run a weighted least squares analysis first.");
        }

        List<((double, double), (double, double))> moves = [];
        (int stayed, int held) = (0, 0);

        foreach (ParcelRow result in results)
        {
            if (result.IdIn("PointID") is not { } id || sheet.Find(Fabric.PointsLayerId, id) is not { IsCurrent: true, Shape: Point { IsEmpty: false } at } point)
            {
                continue;
            }

            if (attributes)
            {
                foreach (string field in (string[])[ParcelField.XyUncertainty, ParcelField.EllipseMajor, ParcelField.EllipseMinor, ParcelField.EllipseDirection])
                {
                    point[field] = result.Number(field);
                }
            }

            (double x, double y) = (result.Number("AdjustedX") ?? at.X, result.Number("AdjustedY") ?? at.Y);

            if (point.Number(ParcelField.AdjustmentConstraint) == Fixed)
            {
                (x, y) = (point.Number(ParcelField.X) ?? at.X, point.Number(ParcelField.Y) ?? at.Y);
            }

            if (point.Yes(ParcelField.IsFixed))
            {
                held++;
            }
            else if (Math.Sqrt(Math.Pow(x - at.X, 2) + Math.Pow(y - at.Y, 2)) <= tolerance)
            {
                stayed++;
            }
            else
            {
                moves.Add(((at.X, at.Y), (x, y)));
            }
        }

        Moved(moves);
        return new ParcelApplied(moves.Count, stayed, held);
    }
}
