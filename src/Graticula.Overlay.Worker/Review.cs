using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using NetTopologySuite.Geometries;
using NetTopologySuite.Geometries.Prepared;
using NetTopologySuite.Index.Strtree;
using NetTopologySuite.IO;
using NetTopologySuite.Operation.OverlayNG;
using NetTopologySuite.Operation.Overlay;
using NetTopologySuite.Operation.Valid;

namespace Graticula.Overlay.Worker;

/// <summary>What a data quality check asks of shapes — ADR-403 §5.4. Coordinates are in metres: the server scales them before it asks.</summary>
internal static partial class Program
{
    /// <summary>A millimetre. Two shapes drawn to the same line differ by less than this in the last digit of a number, and nothing was drawn wrong.</summary>
    private const double Hair = 1e-3;

    /// <summary>
    /// Looks at each of <paramref name="left"/> beside those of <paramref name="right"/> near it. <c>Pairs</c> names the two (the second -1
    /// where it is about one alone) and <c>Geometries</c> has the place of each.
    /// </summary>
    private static OverlayResponse Review(
        List<Geometry> left, List<Geometry> right, OverlayRequest request, GeometryFactory factory, Stopwatch clock)
    {
        List<int[]> pairs = [];
        List<string> places = [], words = [];
        WKBWriter writer = new();
        double by = Math.Max(0, request.Distance);

        void Wrong(int i, int j, Geometry where, string? word = null)
        {
            Point at = where as Point ?? where.InteriorPoint;
            pairs.Add([i, j]);
            places.Add(Convert.ToBase64String(writer.Write(at.IsEmpty ? left[i].EnvelopeInternal.Centre is { } c ? factory.CreatePoint(c) : at : at)));

            if (word is not null)
            {
                words.Add(word);
            }
        }

        if (request.Pattern == "invalid")
        {
            for (int i = 0; i < left.Count; i++)
            {
                IsValidOp op = new(left[i]);

                if (op.ValidationError is { } error)
                {
                    Wrong(i, -1, factory.CreatePoint(error.Coordinate), error.ErrorType.ToString());
                }
                else if (left[i].Dimension == Dimension.Curve && !left[i].IsSimple)
                {
                    Wrong(i, -1, factory.CreatePoint(new IsSimpleOp(left[i]).NonSimpleLocation), "CrossesItself");
                }
            }

            return Answer();
        }

        STRtree<int> near = new();

        for (int j = 0; j < right.Count; j++)
        {
            if (!right[j].IsEmpty)
            {
                near.Insert(right[j].EnvelopeInternal, j);
            }
        }

        // An invalid shape cannot be compared with others, and a rule of its own finds it: it is made valid here only to be compared.
        Dictionary<int, Geometry> sound = [];
        Geometry Sound(List<Geometry> of, int at, int key)
        {
            if (!sound.TryGetValue(key, out Geometry? made))
            {
                sound[key] = made = of[at].Dimension == Dimension.Surface && !of[at].IsValid ? NetTopologySuite.Geometries.Utilities.GeometryFixer.Fix(of[at]) : of[at];
            }

            return made;
        }

        for (int i = 0; i < left.Count; i++)
        {
            if (left[i].IsEmpty)
            {
                continue;
            }

            int self = request.Selves is { } selves ? selves[i] : -1;
            Envelope box = left[i].EnvelopeInternal.Copy();
            box.ExpandBy(Math.Max(by, Hair));
            Geometry mine = Sound(left, i, i);
            List<int> beside = [.. near.Query(box).Where(j => j != self).Order()];

            switch (request.Pattern)
            {
                // One finding for two features: the one that comes first has it.
                case "overlap":
                    foreach (int j in beside.Where(j => j > self))
                    {
                        Geometry other = Sound(right, j, ~j);

                        if (mine.Dimension != other.Dimension || !mine.EnvelopeInternal.Intersects(other.EnvelopeInternal) || !mine.Relate(other, mine.Dimension == Dimension.Curve ? "1********" : mine.Dimension == Dimension.Point ? "0********" : "2********"))
                        {
                            continue;
                        }

                        Geometry both = OverlayNGRobust.Overlay(mine, other, SpatialFunction.Intersection);

                        if ((Size(both, mine.Dimension) > by && !Thin(both, mine.Dimension)) || mine.Dimension == Dimension.Point)
                        {
                            Wrong(i, j, Largest(both, mine.Dimension));
                        }
                    }

                    break;

                case "equal":
                    foreach (int j in beside.Where(j => j > self))
                    {
                        if (by > 0 && mine.Dimension == Dimension.Point ? mine.IsWithinDistance(right[j], by) : mine.EqualsTopologically(Sound(right, j, ~j)))
                        {
                            Wrong(i, j, mine);
                        }
                    }

                    break;

                case "meets":
                    foreach (int j in beside)
                    {
                        Geometry other = Sound(right, j, ~j);

                        // Nearer than is let be, and not on one another.
                        if (by > 0 && !mine.Intersects(other))
                        {
                            if (mine.IsWithinDistance(other, by))
                            {
                                Wrong(i, j, factory.CreatePoint(NetTopologySuite.Operation.Distance.DistanceOp.NearestPoints(mine, other)[0]));
                                break;
                            }

                            continue;
                        }

                        // Sharing only an edge is not being on one another.
                        if (mine.Intersects(other) && !(by == 0 && mine.Dimension == Dimension.Surface && other.Dimension == Dimension.Surface && mine.Touches(other)))
                        {
                            Geometry both = OverlayNGRobust.Overlay(mine, other, SpatialFunction.Intersection);

                            if (by == 0 && mine.Dimension == Dimension.Surface && other.Dimension == Dimension.Surface && Thin(both, Dimension.Surface))
                            {
                                continue;
                            }

                            Wrong(i, j, both.IsEmpty ? mine : Largest(both, both.Dimension));
                            break;
                        }
                    }

                    break;

                case "uncovered":
                {
                    Geometry rest = mine;
                    double out_ = Math.Max(by, Hair);

                    if (!beside.Any(j => Sound(right, j, ~j) is var other && (other.Covers(mine) || (mine.IsWithinDistance(other, out_) && other.Buffer(out_).Covers(mine)))))
                    {
                        // Several may cover it together, as districts do a road.
                        Geometry[] over = [.. beside.Select(j => Sound(right, j, ~j).Buffer(out_))];
                        rest = over.Length == 0 ? mine : OverlayNGRobust.Overlay(mine, OverlayNGRobust.Union(over), SpatialFunction.Difference);

                        if (!rest.IsEmpty && (mine.Dimension == Dimension.Point || !Thin(rest, mine.Dimension)))
                        {
                            Wrong(i, -1, Largest(rest, mine.Dimension));
                        }
                    }

                    break;
                }

                case "apart":
                    if (!beside.Any(j => mine.IsWithinDistance(right[j], by)))
                    {
                        Wrong(i, -1, mine.Dimension == Dimension.Curve ? factory.CreatePoint(mine.Coordinates[mine.NumPoints / 2]) : mine);
                    }

                    break;

                case "loose":
                    for (int p = 0; p < mine.NumGeometries; p++)
                    {
                        if (mine.GetGeometryN(p) is not LineString { IsEmpty: false, IsClosed: false } line)
                        {
                            continue;
                        }

                        foreach (Point end in (Point[])[line.StartPoint, line.EndPoint])
                        {
                            bool meets = beside.Any(j => right[j].IsWithinDistance(end, Math.Max(by, Hair)))
                                || Enumerable.Range(0, mine.NumGeometries).Any(q => q != p && mine.GetGeometryN(q).IsWithinDistance(end, Math.Max(by, Hair)));

                            if (!meets)
                            {
                                Wrong(i, -1, end);
                            }
                        }
                    }

                    break;

                default:
                    return Refuse($"There is no review '{request.Pattern}'.");
            }
        }

        return Answer();

        OverlayResponse Answer() => new() { Pairs = pairs, Geometries = places, Words = words, Milliseconds = clock.ElapsedMilliseconds };
    }

    /// <summary>Whether what is left of two shapes is no wider, or no longer, than a hair.</summary>
    private static bool Thin(Geometry shape, Dimension dimension) =>
        dimension == Dimension.Surface ? shape.Area <= Hair * shape.Length / 2 : dimension == Dimension.Curve && shape.Length <= Hair;

    private static double Size(Geometry shape, Dimension dimension) =>
        dimension == Dimension.Surface ? shape.Area : dimension == Dimension.Curve ? shape.Length : shape.IsEmpty ? 0 : 1;

    /// <summary>The largest part of a dimension: where to go and look.</summary>
    private static Geometry Largest(Geometry shape, Dimension dimension)
    {
        IEnumerable<Geometry> parts = Enumerable.Range(0, shape.NumGeometries).Select(shape.GetGeometryN).Where(g => !g.IsEmpty);
        return parts.Where(g => g.Dimension == dimension).MaxBy(g => Size(g, dimension)) ?? parts.FirstOrDefault() ?? shape;
    }
}
