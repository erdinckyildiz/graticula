using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Graticula.Features;
using Graticula.Geometries;

namespace Graticula.Host.Quality;

/// <summary>Looks at where a layer's features are, for one rule — ADR-403 §5.4. The comparing is the geometry engine's.</summary>
/// <param name="engine">The engine.</param>
/// <param name="srid">The reference the shapes are in.</param>
/// <param name="unit">Its unit.</param>
internal sealed class QualityShapes(IGeometryEngine engine, int srid, SpatialUnit unit)
{
    /// <summary>A feature with its shape and the box around it.</summary>
    internal readonly record struct Shape(string Id, Graticula.Geometries.Geometry Geometry, Envelope Box);

    private const int MostTogether = 500;
    private const long MostVertices = 150_000;
    private const double EarthRadius = 6378137;

    /// <summary>How much a unit of the reference is in metres at a place, across and along.</summary>
    private (double X, double Y) Metres(double y)
    {
        if (unit.Name == "degrees")
        {
            double latitude = Math.Clamp(y, -89.5, 89.5) * Math.PI / 180;
            return (unit.Metres * Math.Cos(latitude), 111_132.95 - (559.85 * Math.Cos(2 * latitude)));
        }

        if (srid is 3857 or 102100 or 900913)
        {
            double scale = 1 / Math.Cosh(Math.Clamp(y / EarthRadius, -4, 4));
            return (scale, scale);
        }

        return (unit.Metres, unit.Metres);
    }

    /// <summary>A shape's area in square metres or its length in metres; null for a point.</summary>
    public double? Size(Graticula.Geometries.Geometry shape)
    {
        Envelope box = shape.Envelope;
        (double x, double y) = Metres((box.MinY + box.MaxY) / 2);
        Graticula.Geometries.Geometry local = Scaled(shape, (box.MinX + box.MaxX) / 2, (box.MinY + box.MaxY) / 2, x, y);
        return shape switch
        {
            Polygon or MultiPolygon => Math.Abs(GeometryMeasures.Area(local)),
            LineString or MultiLineString => GeometryMeasures.Length(local),
            _ => null,
        };
    }

    /// <summary>The faults of one rule about shapes, at most so many.</summary>
    public async Task<(List<QualityFault> Faults, bool More)> LookAsync(
        QualityRule rule, List<Shape> own, List<Shape>? against, int most, CancellationToken cancellation)
    {
        List<QualityFault> faults = [];
        string pattern = rule.Kind switch
        {
            "valid" => "invalid",
            "duplicate" => "equal",
            "overlap" => "overlap",
            "loose" => "loose",
            "within" => "uncovered",
            "near" => "apart",
            _ => "meets",
        };
        bool alone = pattern == "invalid";
        List<Shape> others = alone ? [] : against ?? own;
        bool itself = against is null && !alone;

        foreach (List<int> together in Together(own))
        {
            cancellation.ThrowIfCancellationRequested();

            double minX = together.Min(i => own[i].Box.MinX), maxX = together.Max(i => own[i].Box.MaxX);
            double minY = together.Min(i => own[i].Box.MinY), maxY = together.Max(i => own[i].Box.MaxY);
            double cx = (minX + maxX) / 2, cy = (minY + maxY) / 2;
            (double x, double y) = Metres(cy);

            // Nearer the pole a degree is shorter, so the reach is taken a little wider than it needs to be.
            double reachX = rule.Distance / x * 1.1, reachY = rule.Distance / y * 1.1;
            List<Graticula.Geometries.Geometry> left = [.. together.Select(i => Scaled(own[i].Geometry, cx, cy, x, y))];
            List<Graticula.Geometries.Geometry> right = [];
            List<int> rights = [];
            Dictionary<int, int> places = [];

            for (int j = 0; j < others.Count; j++)
            {
                Envelope box = others[j].Box;

                if (box.MaxX >= minX - reachX && box.MinX <= maxX + reachX && box.MaxY >= minY - reachY && box.MinY <= maxY + reachY)
                {
                    places[j] = right.Count;
                    rights.Add(j);
                    right.Add(Scaled(others[j].Geometry, cx, cy, x, y));
                }
            }

            EngineResult result = await engine.ComputeAsync(
                new EngineRequest(EngineOperation.Review, left, right, srid)
                {
                    Pattern = pattern,
                    Distance = rule.Distance,
                    Selves = itself ? [.. together.Select(i => places.GetValueOrDefault(i, -1))] : null,
                    Deadline = TimeSpan.FromMinutes(2),
                    Wait = TimeSpan.FromMinutes(5),
                    PreflightPairs = long.MaxValue,
                }, cancellation).ConfigureAwait(false);

            if (result.Refusal != EngineRefusal.None)
            {
                throw new QualityException($"The shapes could not be compared: {result.Message ?? result.Refusal.ToString()}");
            }

            for (int n = 0; n < (result.Pairs?.Count ?? 0); n++)
            {
                int[] pair = result.Pairs![n];
                string? other = pair[1] < 0 ? null : others[rights[pair[1]]].Id;
                Point? place = result.Geometries[n] is Point { IsEmpty: false } at ? new Point((at.X / x) + cx, (at.Y / y) + cy) : null;
                faults.Add(new QualityFault(own[together[pair[0]]].Id, result.Words is { } words && n < words.Count ? words[n] : null, other, place));

                if (faults.Count >= most)
                {
                    return (faults, true);
                }
            }
        }

        return (faults, false);
    }

    /// <summary>The features in groups of near ones, each small enough to be asked of the engine at once.</summary>
    private static IEnumerable<List<int>> Together(List<Shape> shapes)
    {
        if (shapes.Count == 0)
        {
            yield break;
        }

        double minX = shapes.Min(s => s.Box.MinX), minY = shapes.Min(s => s.Box.MinY);
        double width = Math.Max(1e-12, shapes.Max(s => s.Box.MaxX) - minX), height = Math.Max(1e-12, shapes.Max(s => s.Box.MaxY) - minY);

        // Along a curve that stays near itself: the bits of the two places laced into one number.
        uint Key(Shape s)
        {
            uint a = Spread((uint)(((s.Box.MinX + s.Box.MaxX) / 2 - minX) / width * 65535)), b = Spread((uint)(((s.Box.MinY + s.Box.MaxY) / 2 - minY) / height * 65535));
            return a | (b << 1);
        }

        List<int> group = [];
        long vertices = 0;

        foreach (int i in Enumerable.Range(0, shapes.Count).OrderBy(i => Key(shapes[i])).ThenBy(i => i))
        {
            long count = GeometryMeasures.CoordinateCount(shapes[i].Geometry);

            if (group.Count > 0 && (group.Count >= MostTogether || vertices + count > MostVertices))
            {
                yield return group;
                group = [];
                vertices = 0;
            }

            group.Add(i);
            vertices += count;
        }

        yield return group;
    }

    private static uint Spread(uint v)
    {
        v = (v | (v << 8)) & 0x00FF00FF;
        v = (v | (v << 4)) & 0x0F0F0F0F;
        v = (v | (v << 2)) & 0x33333333;
        return (v | (v << 1)) & 0x55555555;
    }

    /// <summary>A shape moved to where <paramref name="cx"/>, <paramref name="cy"/> is nothing, and made as large as it is in metres.</summary>
    private static Graticula.Geometries.Geometry Scaled(Graticula.Geometries.Geometry shape, double cx, double cy, double x, double y)
    {
        XySequence Of(XySequence from)
        {
            double[] to = new double[from.Count * 2];

            for (int i = 0; i < from.Count; i++)
            {
                to[2 * i] = (from.X(i) - cx) * x;
                to[(2 * i) + 1] = (from.Y(i) - cy) * y;
            }

            return XySequence.Wrap(to);
        }

        Polygon Surface(Polygon p) => new(new LinearRing(Of(p.Shell.Coordinates)), [.. p.Holes.Select(h => new LinearRing(Of(h.Coordinates)))]);

        return shape switch
        {
            Point p => p.IsEmpty ? p : new Point((p.X - cx) * x, (p.Y - cy) * y),
            Polygon p => Surface(p),
            LineString l => new LineString(Of(l.Coordinates)),
            MultiPoint m => new MultiPoint([.. m.Parts.Select(p => new Point((p.X - cx) * x, (p.Y - cy) * y))]),
            MultiLineString m => new MultiLineString([.. m.Parts.Select(l => new LineString(Of(l.Coordinates)))]),
            MultiPolygon m => new MultiPolygon([.. m.Parts.Select(Surface)]),
            _ => throw new QualityException(string.Create(CultureInfo.InvariantCulture, $"A shape of the kind {shape.GetType().Name} is not compared.")),
        };
    }
}
