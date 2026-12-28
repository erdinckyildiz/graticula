using System;
using System.Collections.Generic;
using System.Linq;
using Graticula.Geometries;

namespace Graticula.Parcels;

/// <summary>Bearings, distances, arcs and areas of parcels — ADR-371 §5.4.</summary>
public static class ParcelMeasures
{
    /// <summary>A dimension that somebody entered from a document.</summary>
    public const int Entered = 1;

    /// <summary>A dimension measured on the shape.</summary>
    public const int FromGeometry = 2;

    /// <summary>A dimension worked out from others.</summary>
    public const int Computed = 3;

    /// <summary>The best misclosure ratio that is written: 1 in 100,000.</summary>
    public const double BestRatio = 100_000;

    // An arc drawn as a line of points: at least this many pieces, each turning no more than this.
    private const int LeastPieces = 4;
    private const double MostTurn = 20 * Math.PI / 180;

    /// <summary>The units an area may be stated in, by the code ArcGIS gives each, in square metres.</summary>
    public static IReadOnlyDictionary<int, (string Name, double SquareMetres)> AreaUnits { get; } = Units();

    private static Dictionary<int, (string, double)> Units()
    {
        const double UsFoot = 1200.0 / 3937;
        Dictionary<int, (string, double)> all = new()
        {
            [109401] = ("Hectare", 10_000), [109402] = ("Acre", 4046.8564224), [109403] = ("Acre US", 43_560 * UsFoot * UsFoot), [109463] = ("Are", 100),
        };

        // The others are the squares of a length in metres.
        foreach ((int code, string name, double side) in ((int, string, double)[])
        [
            (109404, "Square Meter", 1), (109405, "Square Foot", 0.3048), (109406, "Square Foot US", UsFoot), (109407, "Square Foot Clarke", 0.3047972654),
            (109408, "Square Fathom", 1.8288), (109409, "Square Nautical Mile", 1852), (109410, "Square Meter German", 1.0000135965), (109411, "Square Chain US", 66 * UsFoot),
            (109412, "Square Link US", 0.66 * UsFoot), (109413, "Square Mile US", 5280 * UsFoot), (109414, "Square Kilometer", 1000), (109415, "Square Yard Clarke", 0.9143917962),
            (109416, "Square Chain Clarke", 20.1166195164), (109417, "Square Link Clarke", 0.201166195164), (109418, "Square Yard Sears", 0.9143984146160287),
            (109419, "Square Foot Sears", 0.3047994715386762), (109420, "Square Chain Sears", 20.11676512155263), (109421, "Square Link Sears", 0.2011676512155263),
            (109422, "Square Yard Benoit A", 0.9143992), (109423, "Square Foot Benoit A", 0.9143992 / 3), (109424, "Square Chain Benoit A", 20.1167824),
            (109425, "Square Link Benoit A", 0.201167824), (109426, "Square Yard Benoit B", 0.9143992042898124), (109427, "Square Foot Benoit B", 0.3047997347632708),
            (109428, "Square Chain Benoit B", 20.11678249437587), (109429, "Square Link Benoit B", 0.2011678249437587), (109430, "Square Foot 1865", 0.3048008333333334),
            (109431, "Square Foot Indian", 0.3047995102481469), (109432, "Square Foot Indian 1937", 0.30479841), (109433, "Square Foot Indian 1962", 0.3047996),
            (109434, "Square Foot Indian 1975", 0.3047995), (109435, "Square Yard Indian", 0.9143985307444408), (109436, "Square Yard Indian 1937", 0.91439523),
            (109437, "Square Yard Indian 1962", 0.9143988), (109438, "Square Yard Indian 1975", 0.9143985), (109439, "Square Mile Statute", 1609.344),
            (109440, "Square Foot Gold Coast", 0.3047997101815088), (109441, "Square Foot British 1936", 0.3048007491), (109442, "Square Yard", 0.9144),
            (109443, "Square Yard US", 3 * UsFoot), (109444, "Square Chain", 20.1168), (109445, "Square Link", 0.201168), (109446, "Square Yard Sears 1922 Trunc", 0.914398),
            (109447, "Square Foot Sears 1922 Trunc", 0.914398 / 3), (109448, "Square Chain Sears 1922 Trunc", 20.116756), (109449, "Square Link Sears 1922 Trunc", 0.20116756),
            (109450, "Square Decimeter", 0.1), (109451, "Square Centimeter", 0.01), (109452, "Square Millimeter", 0.001), (109453, "Square Inch", 0.0254),
            (109454, "Square Inch US", 1 / 39.37), (109455, "Square Rod", 5.0292), (109456, "Square Rod US", 16.5 * UsFoot), (109457, "Square Nautical Mile US", 1853.248),
            (109458, "Square Nautical Mile UK", 1853.184), (109459, "Square Smoot", 1.7018), (109460, "Square Km50", 50_000), (109461, "Square Km150", 150_000),
            (109462, "Square Vara TX", 100.0 / 36 * UsFoot), (109464, "Square DTP Point", 0.0254 / 72), (109465, "Square Micrometer", 1e-6), (109466, "Square Nanometer", 1e-9),
        ])
        {
            all[code] = (name, side * side);
        }

        return all;
    }

    /// <summary>The bearing from one place to another: degrees from north, clockwise, 0 to 360.</summary>
    /// <param name="dx">How far east.</param>
    /// <param name="dy">How far north.</param>
    /// <returns>It.</returns>
    public static double Bearing(double dx, double dy) => Turned(Math.Atan2(dx, dy) * 180 / Math.PI);

    /// <summary>A bearing brought between 0 and 360.</summary>
    /// <param name="degrees">It.</param>
    /// <returns>It, brought there.</returns>
    public static double Turned(double degrees) => ((degrees % 360) + 360) % 360;

    /// <summary>A line's shape as one run of places; null when it is not one line.</summary>
    /// <param name="shape">The shape.</param>
    /// <returns>Its places.</returns>
    public static XySequence? Run(Geometry? shape) => shape switch
    {
        LineString { IsEmpty: false } l => l.Coordinates,
        MultiLineString { Parts: [{ IsEmpty: false } one] } => one.Coordinates,
        _ => null,
    };

    /// <summary>A parcel's rings.</summary>
    /// <param name="shape">Its shape.</param>
    /// <returns>Every shell and hole.</returns>
    public static IEnumerable<LinearRing> Rings(Geometry? shape) => shape switch
    {
        Polygon { IsEmpty: false } p => [p.Shell, .. p.Holes],
        MultiPolygon m => m.Parts.Where(p => !p.IsEmpty).SelectMany(p => (IEnumerable<LinearRing>)[p.Shell, .. p.Holes]),
        _ => [],
    };

    /// <summary>The box a shape is in.</summary>
    /// <param name="shape">The shape.</param>
    /// <returns>It, or null for an empty shape.</returns>
    public static (double XMin, double YMin, double XMax, double YMax)? Box(Geometry? shape)
    {
        (double XMin, double YMin, double XMax, double YMax) box = (double.MaxValue, double.MaxValue, double.MinValue, double.MinValue);

        void Take(double x, double y) => box = (Math.Min(box.XMin, x), Math.Min(box.YMin, y), Math.Max(box.XMax, x), Math.Max(box.YMax, y));

        void Each(XySequence s)
        {
            for (int i = 0; i < s.Count; i++)
            {
                Take(s.X(i), s.Y(i));
            }
        }

        switch (shape)
        {
            case Point { IsEmpty: false } p:
                Take(p.X, p.Y);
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
                foreach (LinearRing r in Rings(shape))
                {
                    Each(r.Coordinates);
                }

                break;
        }

        return box.XMin > box.XMax ? null : box;
    }

    /// <summary>Whether places are the points an arc is drawn with, and which arc.</summary>
    /// <param name="at">The places.</param>
    /// <param name="tolerance">How far from the arc a place may be.</param>
    /// <returns>Its radius, negative when it turns left, and its length; null when they are not.</returns>
    public static (double Radius, double Length)? Arc(IReadOnlyList<(double X, double Y)> at, double tolerance)
    {
        ArgumentNullException.ThrowIfNull(at);

        if (at.Count <= LeastPieces)
        {
            return null;
        }

        ((double x1, double y1), (double x2, double y2), (double x3, double y3)) = (at[0], at[at.Count / 2], at[^1]);
        double d = 2 * (((x2 - x1) * (y3 - y1)) - ((y2 - y1) * (x3 - x1)));

        if (Math.Abs(d) < 1e-12)
        {
            return null;
        }

        double b = ((x2 - x1) * (x2 - x1)) + ((y2 - y1) * (y2 - y1)), c = ((x3 - x1) * (x3 - x1)) + ((y3 - y1) * (y3 - y1));
        double ux = (((y3 - y1) * b) - ((y2 - y1) * c)) / d, uy = (((x2 - x1) * c) - ((x3 - x1) * b)) / d;
        double cx = x1 + ux, cy = y1 + uy, radius = Math.Sqrt((ux * ux) + (uy * uy)), swept = 0;

        for (int i = 0; i < at.Count; i++)
        {
            if (Math.Abs(Math.Sqrt(Math.Pow(at[i].X - cx, 2) + Math.Pow(at[i].Y - cy, 2)) - radius) > tolerance)
            {
                return null;
            }

            if (i > 0)
            {
                double turn = Math.Atan2(at[i].Y - cy, at[i].X - cx) - Math.Atan2(at[i - 1].Y - cy, at[i - 1].X - cx);
                turn = Math.IEEERemainder(turn, 2 * Math.PI);

                // Every piece turns the same way, and none so far that the points are corners.
                if (Math.Abs(turn) > MostTurn || (swept != 0 && Math.Sign(turn) != Math.Sign(swept)))
                {
                    return null;
                }

                swept += turn;
            }
        }

        // An arc that hardly leaves its chord is a straight line with points on it.
        double sagitta = radius * (1 - Math.Cos(Math.Min(Math.Abs(swept), Math.PI) / 2));
        return sagitta <= tolerance * 2 ? null : (swept > 0 ? -radius : radius, radius * Math.Abs(swept));
    }

    /// <summary>Writes a line's dimensions as its shape has them.</summary>
    /// <param name="line">The line.</param>
    /// <param name="tolerance">How near two places are one.</param>
    /// <param name="how">Where the dimensions come from: <see cref="FromGeometry"/> or <see cref="Computed"/>.</param>
    public static void Measure(ParcelRow line, double tolerance, int how = FromGeometry)
    {
        ArgumentNullException.ThrowIfNull(line);

        if (Run(line.Shape) is not { } run)
        {
            return;
        }

        (double X, double Y)[] at = Places(run);
        double dx = at[^1].X - at[0].X, dy = at[^1].Y - at[0].Y;
        line[ParcelField.Direction] = Bearing(dx, dy);
        (double Radius, double Length)? arc = Arc(at, Math.Max(tolerance, 1e-9) * 2);
        line[ParcelField.Distance] = arc is null ? GeometryMeasures.Length(line.Shape!) : null;
        line[ParcelField.Radius] = arc?.Radius;
        line[ParcelField.ArcLength] = arc?.Length;
        line[ParcelField.CogoType] = how;
    }

    /// <summary>A run's places.</summary>
    /// <param name="run">It.</param>
    /// <returns>Them.</returns>
    public static (double X, double Y)[] Places(XySequence run)
    {
        (double, double)[] at = new (double, double)[run.Count];

        for (int i = 0; i < at.Length; i++)
        {
            at[i] = (run.X(i), run.Y(i));
        }

        return at;
    }

    /// <summary>The chord of a line's own dimensions, along it: how far east and north, and the area between an arc and its chord.</summary>
    /// <param name="line">The line.</param>
    /// <returns>It, or null when the line lacks a dimension. The area is positive when the arc turns left.</returns>
    public static (double East, double North, double Segment)? Chord(ParcelRow line)
    {
        ArgumentNullException.ThrowIfNull(line);

        if (line.Number(ParcelField.Direction) is not { } direction)
        {
            return null;
        }

        double chord, segment = 0;

        if (line.Number(ParcelField.Radius) is { } radius && radius != 0 && line.Number(ParcelField.ArcLength) is > 0 and { } arc)
        {
            double r = Math.Abs(radius), turn = arc / r;
            chord = 2 * r * Math.Sin(turn / 2);

            // What a left-turning arc adds lies on the right of its chord, outside a ring that runs the same way.
            segment = -Math.Sign(radius) * (r * r / 2 * (turn - Math.Sin(turn)));
        }
        else if (line.Number(ParcelField.Distance) is > 0 and { } distance)
        {
            chord = distance;
        }
        else
        {
            return null;
        }

        double scale = line.Yes(ParcelField.IsCogoGround) && line.Number(ParcelField.Scale) is > 0 and { } s ? s : 1;
        double at = (direction + (line.Yes(ParcelField.IsCogoGround) ? line.Number(ParcelField.Rotation) ?? 0 : 0)) * Math.PI / 180;
        return (chord * scale * Math.Sin(at), chord * scale * Math.Cos(at), segment * scale * scale);
    }

    /// <summary>What a parcel's own dimensions say of it, walked around once.</summary>
    /// <param name="sides">Its lines in order, each with whether it is walked from its start to its end.</param>
    /// <returns>The area they enclose, how far the end misses the start, and how long the walk is; null when a line lacks a dimension.</returns>
    public static (double Area, double Misclose, double Perimeter)? Traverse(IReadOnlyList<(ParcelRow Line, bool Forward)> sides)
    {
        ArgumentNullException.ThrowIfNull(sides);
        double x = 0, y = 0, bulge = 0, length = 0;
        List<(double X, double Y, double At)> places = [(0, 0, 0)];

        foreach ((ParcelRow line, bool forward) in sides)
        {
            if (Chord(line) is not { } chord)
            {
                return null;
            }

            double way = forward ? 1 : -1;
            (x, y) = (x + (way * chord.East), y + (way * chord.North));
            bulge += way * chord.Segment;
            length += line.Number(ParcelField.ArcLength) ?? line.Number(ParcelField.Distance) ?? 0;
            places.Add((x, y, length));
        }

        // What does not close is shared out by the compass rule, in proportion to the way walked, before the area is taken.
        double area = 0;

        for (int i = 1; i < places.Count; i++)
        {
            (double X, double Y) Closed(int k) => (places[k].X - (x * places[k].At / length), places[k].Y - (y * places[k].At / length));
            ((double ax, double ay), (double bx, double by)) = (Closed(i - 1), Closed(i));
            area += (ax * by) - (bx * ay);
        }

        return (Math.Abs((area / 2) + bulge), Math.Sqrt((x * x) + (y * y)), length);
    }

    /// <summary>An area in one unit, in another.</summary>
    /// <param name="area">It.</param>
    /// <param name="from">The code of the unit it is in.</param>
    /// <param name="to">The code of the unit wanted.</param>
    /// <returns>It.</returns>
    public static double Convert(double area, int from, int to) => from == to ? area
        : area * (AreaUnits.TryGetValue(from, out (string, double Of) a) ? a.Of : throw new ParcelException($"{from} is not the code of a unit of area."))
            / (AreaUnits.TryGetValue(to, out (string, double Of) b) ? b.Of : throw new ParcelException($"{to} is not the code of a unit of area."));

    /// <summary>
    /// Where a run of places is to be broken into lines: at every corner, with the points an arc is drawn with left inside
    /// one line.
    /// </summary>
    /// <param name="at">The places.</param>
    /// <param name="tolerance">How near two places are one.</param>
    /// <returns>The first and last place of every line, in order.</returns>
    public static IReadOnlyList<(int First, int Last)> Courses(IReadOnlyList<(double X, double Y)> at, double tolerance)
    {
        ArgumentNullException.ThrowIfNull(at);
        List<(int, int)> all = [];

        for (int first = 0; first < at.Count - 1;)
        {
            int last = first + 1;

            for (int end = first + LeastPieces; end < at.Count && Arc([.. at.Skip(first).Take(end - first + 1)], tolerance * 2) is not null; end++)
            {
                last = end;
            }

            all.Add((first, last));
            first = last;
        }

        return all;
    }
}
