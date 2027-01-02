using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.Linq;
using System.Diagnostics;
using System.IO;
using System.Text.Json;
using NetTopologySuite;
using NetTopologySuite.Geometries;
using NetTopologySuite.Geometries.Prepared;
using NetTopologySuite.Index.Strtree;
using NetTopologySuite.IO;
using NetTopologySuite.Operation.Overlay;
using NetTopologySuite.Operation.OverlayNG;
using NetTopologySuite.Simplify;
using NetTopologySuite.Operation.Buffer;
using NetTopologySuite.Operation.Distance;
using NetTopologySuite.Operation.Polygonize;
using NetTopologySuite.Geometries.Utilities;
using NetTopologySuite.LinearReferencing;
using NetTopologySuite.Operation.Linemerge;

namespace Graticula.Overlay.Worker;

/// <summary>
/// One overlay at a time, in a process the server can kill.
/// </summary>
/// <remarks>
/// <para>
/// <b>This is Q-97's answer, and the reason it is an executable.</b>
/// <see href="../../benchmarks/geometry-overlay/RESULTS.md">Measurement</see>
/// invalidated A-042: no property of the input bounds the cost of an overlay.
/// The only reliable bound is on execution, and .NET offers none in-process —
/// OverlayNG never checks for cancellation, and <c>Thread.Abort</c> does not
/// exist. A process can be killed and can be given a heap ceiling, so the work
/// happens in one.
/// </para>
/// <para>
/// <b>Long-lived and pooled, not one process per request.</b> A launch is tens
/// of milliseconds and the operations that matter are milliseconds, so
/// per-request spawning would make the common case slower than the work. The
/// worker handles requests in sequence until the server kills it or closes its
/// input.
/// </para>
/// <para>
/// <b>The protocol is deliberately dull:</b> a four-byte little-endian length,
/// then that many bytes of UTF-8 JSON, in both directions. Geometry travels as
/// WKB in base64, which <see cref="Graticula.Geometries.WkbReader"/> and
/// <see cref="Graticula.Geometries.WkbWriter"/> already produce and consume, so
/// no third format exists to disagree with the other two.
/// </para>
/// </remarks>
internal static partial class Program
{
    /// <summary>The largest request the worker will read, in bytes.</summary>
    /// <remarks>
    /// A worker that trusts its length prefix is a worker a corrupt pipe can
    /// make allocate two gigabytes. The server writes these frames, so this is
    /// a bug bound rather than an attack bound — which is exactly the kind that
    /// goes unnoticed without a number.
    /// </remarks>
    private const int MaximumFrame = 256 * 1024 * 1024;

    private static int Main()
    {
        using Stream input = Console.OpenStandardInput();
        using Stream output = Console.OpenStandardOutput();

        // Out of the loop: a stackalloc inside one accumulates on the frame
        // until the method returns, which for a loop that never returns is an
        // overflow with a very long fuse.
        byte[] length = new byte[4];

        while (true)
        {
            byte[]? frame = ReadFrame(input);

            if (frame is null)
            {
                // The server closed the pipe. An orderly end, not a failure.
                return 0;
            }

            byte[] response = Handle(frame);

            BinaryPrimitives.WriteInt32LittleEndian(length, response.Length);

            output.Write(length);
            output.Write(response);
            output.Flush();
        }
    }

    private static byte[]? ReadFrame(Stream input)
    {
        Span<byte> header = stackalloc byte[4];

        if (!ReadExactly(input, header))
        {
            return null;
        }

        int length = BinaryPrimitives.ReadInt32LittleEndian(header);

        if (length is < 0 or > MaximumFrame)
        {
            throw new InvalidDataException(
                $"The server sent a frame of {length} bytes, and the limit is {MaximumFrame}.");
        }

        byte[] frame = new byte[length];

        return ReadExactly(input, frame) ? frame : null;
    }

    /// <summary>Fills the span, or reports that the pipe ended.</summary>
    /// <remarks>
    /// A pipe read returns what is available, not what was asked for. Treating
    /// one read as the whole frame works on small messages and fails on the
    /// large ones — which here means the adversarial input, which is the case
    /// that must not behave differently.
    /// </remarks>
    private static bool ReadExactly(Stream input, Span<byte> destination)
    {
        int filled = 0;

        while (filled < destination.Length)
        {
            int read = input.Read(destination[filled..]);

            if (read == 0)
            {
                return false;
            }

            filled += read;
        }

        return true;
    }

    private static byte[] Handle(byte[] frame)
    {
        try
        {
            OverlayRequest request =
                JsonSerializer.Deserialize<OverlayRequest>(frame) ?? throw new InvalidDataException(
                    "The request was the JSON literal null.");

            return JsonSerializer.SerializeToUtf8Bytes(Compute(request));
        }
        catch (OutOfMemoryException)
        {
            // Reported rather than swallowed, but the process is no longer
            // trustworthy: the GC hard limit has been hit and the heap is in
            // whatever state that left it. The server retires this worker.
            return JsonSerializer.SerializeToUtf8Bytes(
                new OverlayResponse { Refusal = "OutOfMemory", Message = "The overlay ran out of memory." });
        }
        catch (Exception e)
        {
            return JsonSerializer.SerializeToUtf8Bytes(
                new OverlayResponse { Refusal = "Invalid", Message = e.Message });
        }
    }

    private static OverlayResponse Compute(OverlayRequest request)
    {
        Stopwatch clock = Stopwatch.StartNew();

        GeometryFactory factory = new(new PrecisionModel(), request.Srid);
        WKBReader reader = new(NtsGeometryServices.Instance) { HandleSRID = false };

        List<NetTopologySuite.Geometries.Geometry> left = Read(request.Left, reader, factory);
        List<NetTopologySuite.Geometries.Geometry> right = Read(request.Right, reader, factory);

        if (left.Count == 0)
        {
            return new OverlayResponse
            {
                Refusal = "Invalid",
                Message = "No geometry was given to overlay.",
            };
        }

        // Before the sets are combined: a review looks at each geometry of a large set beside its neighbours only.
        if (request.Operation == "Review")
        {
            return Review(left, right, request, factory, clock);
        }

        NetTopologySuite.Geometries.Geometry first = Combine(left, factory);

        NetTopologySuite.Geometries.Geometry? second =
            right.Count == 0 ? null : Combine(right, factory);

        // <b>The pre-flight, before any overlay arithmetic.</b> Counting segment
        // pairs whose boxes overlap is an R-tree build and query — no arithmetic
        // on the segments themselves. Finding 16 measured 83 ms foreseeing a
        // 17-second operation, and also measured it under-predicting the
        // adversarial case fourteenfold. It is a cheap filter, and the deadline
        // the server enforces is the actual bound.
        long candidates = second is null ? SelfPairs(first) : CandidatePairs(first, second);

        if (request.MaximumCandidatePairs > 0 && candidates > request.MaximumCandidatePairs)
        {
            return new OverlayResponse
            {
                Refusal = "TooLarge",
                Message =
                    $"The pre-flight counted {candidates:N0} candidate segment pairs and the limit "
                    + $"is {request.MaximumCandidatePairs:N0}. Overlay cost grows with crossings "
                    + "rather than with vertex count, so a small input can be an expensive one.",
                CandidatePairs = candidates,
                Milliseconds = clock.ElapsedMilliseconds,
            };
        }

        // <b>Two operations answer with a number rather than a shape,</b> and
        // they return before the geometry path below rather than pretending to
        // produce one.
        if (request.Operation == "Distance")
        {
            if (second is null)
            {
                return Refuse("Distance needs two geometries.");
            }

            return new OverlayResponse
            {
                Scalar = DistanceOp.Distance(first, second),
                CandidatePairs = candidates,
                Milliseconds = clock.ElapsedMilliseconds,
            };
        }

        // <b>A distance filter's exact half, pair by pair — D-263.</b> A GeoParquet layer's candidates arrive
        // already narrowed by a box widened by the distance; this answers which of them really are within it,
        // in the units of the reference, which is what `ST_DWithin` on a projected layer answers.
        if (request.Operation == "WithinDistance")
        {
            if (right.Count == 0 || request.Distance < 0 || double.IsNaN(request.Distance))
            {
                return Refuse("WithinDistance needs a second set of geometries and a distance that is not negative.");
            }

            List<int[]> near = [];

            for (int i = 0; i < left.Count; i++)
            {
                for (int j = 0; j < right.Count; j++)
                {
                    if (left[i].IsWithinDistance(right[j], request.Distance))
                    {
                        near.Add([i, j]);
                    }
                }
            }

            return new OverlayResponse
            {
                Pairs = near,
                CandidatePairs = candidates,
                Milliseconds = clock.ElapsedMilliseconds,
            };
        }

        if (request.Operation == "Relate")
        {
            if (right.Count == 0)
            {
                return Refuse("Relate needs a second set of geometries.");
            }

            // <b>The cross product happens here, not in the server.</b> ArcGIS's
            // 'relation' asks which pairs out of two sets satisfy a predicate,
            // and doing that a pair at a time would be one process round trip
            // per pair — for two sets of thirty, nine hundred of them. The
            // geometries are already decoded in this process; comparing them
            // here costs nothing extra.
            List<int[]> pairs = [];

            string? matrix = null;

            for (int i = 0; i < left.Count; i++)
            {
                for (int j = 0; j < right.Count; j++)
                {
                    IntersectionMatrix relation = left[i].Relate(right[j]);

                    // The first pair's matrix is reported whatever the pattern
                    // does, because a caller debugging a predicate that returns
                    // nothing needs to see what the relation actually was.
                    matrix ??= relation.ToString();

                    if (Satisfies(left[i], right[j], relation, request.Pattern))
                    {
                        pairs.Add([i, j]);
                    }
                }
            }

            return new OverlayResponse
            {
                Matrix = matrix,
                Pairs = pairs,
                CandidatePairs = candidates,
                Milliseconds = clock.ElapsedMilliseconds,
            };
        }

        // <b>Generalize answers per input, before the combining switch below —
        // [D-236](../../docs/architecture-debt.md).</b> Every operation after this point
        // combines its inputs into one geometry and flattens what comes out, which is right
        // for an overlay and wrong here: ArcGIS's `generalize` returns one geometry per input,
        // in order, and a multipolygon that went in as one must come back as one.
        //
        // <b>TopologyPreservingSimplifier, not DouglasPeuckerSimplifier, and that is the
        // decision rather than a detail.</b> Plain Douglas–Peucker is what this operation was
        // until 2026-09-11, computed in the host, and over 2,000 real polygons at 100 m it
        // produced 23 self-intersecting rings and deleted 348 features, while the query path's
        // PostGIS `ST_SimplifyPreserveTopology` produced neither. GEOS's simplifier is a port
        // of this one, so the Geometry Service and a query's `maxAllowableOffset` now run the
        // same algorithm — asserted against PostGIS rather than assumed from the lineage.
        if (request.Operation == "Generalize")
        {
            if (request.Distance < 0 || double.IsNaN(request.Distance))
            {
                return Refuse("A generalize tolerance cannot be negative.");
            }

            WKBWriter each = new();
            List<string> generalized = new(left.Count);

            foreach (NetTopologySuite.Geometries.Geometry input in left)
            {
                generalized.Add(Convert.ToBase64String(
                    each.Write(TopologyPreservingSimplifier.Simplify(input, request.Distance))));
            }

            return new OverlayResponse
            {
                Geometries = generalized,
                CandidatePairs = candidates,
                Milliseconds = clock.ElapsedMilliseconds,
            };
        }

        // <b>The three editing calculations — ADR-150, Q-99's answer: each takes every geometry in the request and returns
        // geometry, naming no layer.</b> Answered before the per-input block, since each reads its operands its own way.
        if (request.Operation is "AutoComplete" or "Reshape" or "TrimExtend")
        {
            WKBWriter each = new();
            List<NetTopologySuite.Geometries.Geometry> answers;

            try
            {
                answers = request.Operation switch
                {
                    "AutoComplete" => AutoComplete(left, right, factory),
                    "Reshape" => [Reshape(left[0], right.Count > 0 ? right[0] : null, factory)],
                    _ => [.. left.Select(line => TrimExtend(line, right.Count > 0 ? right[0] : null, factory))],
                };
            }
            catch (ArgumentException refused)
            {
                return Refuse(refused.Message);
            }

            return new OverlayResponse
            {
                Geometries = [.. answers.Select(a => Convert.ToBase64String(each.Write(a)))],
                CandidatePairs = candidates,
                Milliseconds = clock.ElapsedMilliseconds,
            };
        }

        // <b>One answer per input, in order — the ArcGIS reviewer's GeometryServer pass, 2026-10-03.</b> intersect,
        // difference, simplify, cut, and buffer unless unionResults asks otherwise, were computed on the inputs combined
        // into one: two polygons simplified came back as one multipolygon, a polygon inside another vanished, and a
        // client mapping results to its features by index mapped them to the wrong ones. Each input is now answered
        // alone, against the other operand combined, and keeps its place — empty where nothing is left of it.
        if (request.Operation is "Intersect" or "Difference" or "Simplify" or "Cut"
            || (request.Operation == "Buffer" && !request.UnionResults))
        {
            if (request.Operation is "Intersect" or "Difference" or "Cut" && second is null)
            {
                return Refuse($"{request.Operation} needs a second geometry.");
            }

            WKBWriter each = new();
            List<string> answers = [];
            List<int> indexes = [];

            for (int i = 0; i < left.Count; i++)
            {
                NetTopologySuite.Geometries.Geometry input = left[i];

                if (request.Operation == "Cut")
                {
                    // Every piece of each target, with the target it came from; a target the cutter misses is one piece.
                    foreach (NetTopologySuite.Geometries.Geometry piece in Flatten(Cut(input, second!, factory)))
                    {
                        answers.Add(Convert.ToBase64String(each.Write(piece)));
                        indexes.Add(i);
                    }

                    continue;
                }

                NetTopologySuite.Geometries.Geometry answer = request.Operation switch
                {
                    "Intersect" => OverlayNGRobust.Overlay(input, second, SpatialFunction.Intersection),
                    "Difference" => OverlayNGRobust.Overlay(input, second, SpatialFunction.Difference),
                    "Buffer" => input.Buffer(request.Distance),
                    _ => GeometryFixer.Fix(input),
                };

                // A buffer is an area whatever went in; the rest keep the input's dimension, as ArcGIS answers.
                Dimension dimension = request.Operation == "Buffer" ? Dimension.Surface : input.Dimension;
                answers.Add(Convert.ToBase64String(each.Write(OfDimension(answer, dimension, factory))));
                indexes.Add(i);
            }

            return new OverlayResponse
            {
                Geometries = answers,
                Indexes = indexes,
                CandidatePairs = candidates,
                Milliseconds = clock.ElapsedMilliseconds,
            };
        }

        NetTopologySuite.Geometries.Geometry result;

        switch (request.Operation)
        {
            case "Intersect":
                result = OverlayNGRobust.Overlay(first, second, SpatialFunction.Intersection);
                break;

            case "Difference":
                result = OverlayNGRobust.Overlay(first, second, SpatialFunction.Difference);
                break;

            case "Union":
                // <b>Within the spatial reference's resolution, as ArcGIS's union is.</b> Two areas that
                // share an edge but went through a projection on the way here can be 1e-15 of a degree
                // apart, and an exact union answers two parts with a seam between them where ArcGIS answers
                // one. Snapping to ArcGIS's default xy resolution (1e-9 of a degree, 0.0001 of a metre or
                // foot) closes such a seam and moves nothing a reader could see (ADR-361 §5.35 step 53).
                PrecisionModel grid = new(Geographic(request.Srid) ? 1e9 : 1e4);
                result = second is null
                    ? UnaryUnionNG.Union(first, grid)
                    : OverlayNG.Overlay(first, second, SpatialFunction.Union, grid);
                break;

            case "Buffer":
                result = first.Buffer(request.Distance);
                break;

            case "Offset":
                // <b>An offset curve is a line, and of one geometry at a
                // time.</b> OffsetCurve takes a single geometry rather than a
                // collection, so a caller sending several gets several curves --
                // handled here rather than by combining first, which would
                // offset the outline of the whole set instead.
                result = Offsets(left, request.Distance, factory);
                break;

            case "Simplify":
                // <b>ArcGIS 'simplify' is 'make this valid'.</b> GeometryFixer
                // is NTS's implementation of exactly that: it repairs
                // self-intersections, closes rings, drops zero-area slivers and
                // fixes ring orientation. It is not Douglas-Peucker, and the
                // server offers Douglas-Peucker under its own name.
                result = GeometryFixer.Fix(first);
                break;

            case "Cut":
                if (second is null)
                {
                    return Refuse("Cut needs a cutting geometry.");
                }

                result = Cut(first, second, factory);
                break;

            default:
                // <b>This used to be the union branch.</b> An operation the
                // worker did not recognise fell through to the discard pattern
                // and was silently computed as a union -- a typo in the server
                // would have returned a plausible wrong shape rather than an
                // error. Found while adding the operations above.
                return Refuse($"'{request.Operation}' is not an operation this worker knows.");
        }

        WKBWriter writer = new();

        List<string> geometries = [];

        // <b>Flattened, because an overlay legitimately returns mixed
        // dimensions and our model has no collection.</b> Two combs intersect in
        // squares where the teeth cross and in bare line segments where their
        // edges touch, which OverlayNG returns as a GeometryCollection —
        // and Graticula.Geometries deliberately does not model one
        // (WkbReader: "v1 serves homogeneous layers"). Emitting the parts
        // separately loses nothing: the ArcGIS response is a list of geometries
        // already. Discarding the lower-dimension pieces would be tidier and
        // would be throwing away part of the answer.
        foreach (NetTopologySuite.Geometries.Geometry part in Flatten(result))
        {
            geometries.Add(Convert.ToBase64String(writer.Write(part)));
        }

        return new OverlayResponse
        {
            Geometries = geometries,
            CandidatePairs = candidates,
            Milliseconds = clock.ElapsedMilliseconds,
        };
    }

    /// <summary>
    /// The parts of a result of one dimension, as one geometry — a multipolygon of the polygons where two polygons met,
    /// leaving out the lines where they only touched — and an empty one of that dimension when nothing is left.
    /// </summary>
    private static NetTopologySuite.Geometries.Geometry OfDimension(
        NetTopologySuite.Geometries.Geometry result, Dimension dimension, GeometryFactory factory)
    {
        List<NetTopologySuite.Geometries.Geometry> parts = [.. Flatten(result).Where(p => p.Dimension == dimension && !p.IsEmpty)];

        return dimension switch
        {
            Dimension.Surface => parts.Count == 1 ? parts[0]
                : factory.CreateMultiPolygon([.. parts.SelectMany(p => p is MultiPolygon m ? m.Geometries.Cast<Polygon>() : [(Polygon)p])]),
            Dimension.Curve => parts.Count == 1 ? parts[0]
                : factory.CreateMultiLineString([.. parts.SelectMany(p => p is MultiLineString m ? m.Geometries.Cast<LineString>() : [(LineString)p])]),
            _ => parts.Count == 1 ? parts[0]
                : factory.CreateMultiPoint([.. parts.SelectMany(p => p is MultiPoint m ? m.Geometries.Cast<Point>() : [(Point)p])]),
        };
    }

    /// <summary>
    /// The polygons that fill the gaps the lines close against the polygons — ArcGIS's <c>autoComplete</c>: the polygons'
    /// boundaries and the lines noded together and polygonized, keeping only the faces that are not already a polygon.
    /// </summary>
    private static List<NetTopologySuite.Geometries.Geometry> AutoComplete(
        List<NetTopologySuite.Geometries.Geometry> polygons, List<NetTopologySuite.Geometries.Geometry> lines, GeometryFactory factory)
    {
        if (polygons.Count == 0 || lines.Count == 0)
        {
            throw new ArgumentException("autoComplete takes polygons and the polylines that close gaps against them.");
        }

        List<NetTopologySuite.Geometries.Geometry> edges = [.. polygons.Select(p => p.Boundary), .. lines];
        NetTopologySuite.Geometries.Geometry noded = OverlayNGRobust.Union(factory.BuildGeometry(edges));
        Polygonizer polygonizer = new();
        polygonizer.Add(noded);
        NetTopologySuite.Geometries.Geometry existing = OverlayNGRobust.Union(factory.BuildGeometry(polygons));

        return [.. polygonizer.GetPolygons().Where(face => !existing.Covers(face.InteriorPoint))];
    }

    /// <summary>
    /// A line or a polygon with part of it replaced by a reshaping line — ArcGIS's <c>reshape</c>. The reshaper must cross
    /// the target twice; what lies between its first and last crossing replaces the target's part between them. Of a
    /// polygon's two possible results, the larger is kept, as ArcGIS keeps it.
    /// </summary>
    private static NetTopologySuite.Geometries.Geometry Reshape(
        NetTopologySuite.Geometries.Geometry target, NetTopologySuite.Geometries.Geometry? reshaper, GeometryFactory factory)
    {
        if (reshaper is not LineString line)
        {
            throw new ArgumentException("reshape takes one polyline as the reshaper.");
        }

        LineString boundary = target switch
        {
            LineString path => path,
            Polygon polygon => polygon.Shell,
            _ => throw new ArgumentException("reshape takes a polyline or a polygon as the target."),
        };

        // The crossings, ordered along the reshaper.
        LengthIndexedLine alongReshaper = new(line);
        List<Coordinate> crossings = [.. boundary.Intersection(line).Coordinates
            .Distinct()
            .OrderBy(c => alongReshaper.IndexOf(c))];

        if (crossings.Count < 2)
        {
            throw new ArgumentException("The reshaper crosses the target fewer than twice, so there is no part of it to replace.");
        }

        Coordinate first = crossings[0], last = crossings[^1];
        LineString replacement = (LineString)alongReshaper.ExtractLine(alongReshaper.IndexOf(first), alongReshaper.IndexOf(last));
        LengthIndexedLine alongTarget = new(boundary);
        double a = alongTarget.IndexOf(first), b = alongTarget.IndexOf(last);

        if (target is LineString)
        {
            // In the target's direction: its start to the earlier crossing, the reshaper between them, then on to its end.
            bool reversed = a > b;
            LineString middle = reversed ? (LineString)replacement.Reverse() : replacement;
            Coordinate[] head = alongTarget.ExtractLine(0, Math.Min(a, b)).Coordinates;
            Coordinate[] tail = alongTarget.ExtractLine(Math.Max(a, b), boundary.Length).Coordinates;
            return factory.CreateLineString(Join(head, middle.Coordinates, tail));
        }

        // A polygon: the shell's two arcs between the crossings, each closed by the replacement.
        double length = boundary.Length;
        Coordinate[] forward = a <= b
            ? alongTarget.ExtractLine(a, b).Coordinates
            : Join(alongTarget.ExtractLine(a, length).Coordinates, alongTarget.ExtractLine(0, b).Coordinates);
        Coordinate[] backward = a <= b
            ? Join(alongTarget.ExtractLine(b, length).Coordinates, alongTarget.ExtractLine(0, a).Coordinates)
            : alongTarget.ExtractLine(b, a).Coordinates;

        // forward runs first → last along the shell; the replacement runs first → last too, so it is reversed to close it.
        Polygon one = Closed(Join(forward, replacement.Reverse().Coordinates), factory);
        Polygon two = Closed(Join(backward, replacement.Coordinates), factory);
        Polygon kept = (one.IsValid ? one.Area : 0) >= (two.IsValid ? two.Area : 0) ? one : two;

        // Holes the reshaped shell still holds are kept.
        LinearRing[] holes = [.. ((Polygon)target).Holes.Where(h => kept.Contains(factory.CreatePolygon(h)))];
        return factory.CreatePolygon(kept.Shell, holes);
    }

    private static Polygon Closed(Coordinate[] ring, GeometryFactory factory)
    {
        List<Coordinate> points = [.. ring];

        if (!points[0].Equals2D(points[^1]))
        {
            points.Add(points[0].Copy());
        }

        return points.Count < 4 ? factory.CreatePolygon() : factory.CreatePolygon([.. points]);
    }

    private static Coordinate[] Join(params Coordinate[][] parts)
    {
        List<Coordinate> joined = [];

        foreach (Coordinate[] part in parts)
        {
            foreach (Coordinate c in part)
            {
                if (joined.Count == 0 || !joined[^1].Equals2D(c))
                {
                    joined.Add(c);
                }
            }
        }

        return [.. joined];
    }

    /// <summary>
    /// A line trimmed or extended against a guide line — ArcGIS's <c>trimExtend</c>: crossed by it, the part to the left of
    /// the guide's direction is kept; not crossed, each end is extended along its last segment to the guide, where that
    /// reaches it; neither, an empty line, as the specification answers.
    /// </summary>
    private static NetTopologySuite.Geometries.Geometry TrimExtend(
        NetTopologySuite.Geometries.Geometry polyline, NetTopologySuite.Geometries.Geometry? guide, GeometryFactory factory)
    {
        if (guide is not LineString to)
        {
            throw new ArgumentException("trimExtend takes one polyline to trim or extend to, as trimExtendTo.");
        }

        if (polyline is not LineString line)
        {
            throw new ArgumentException("trimExtend trims and extends polylines.");
        }

        if (line.Crosses(to) || line.Intersects(to) && !line.Touches(to))
        {
            List<LineString> kept = [];

            // Split where the guide meets it: a line's difference with a line is the line unsplit, so the pieces are
            // cut at the crossings' positions along it.
            LengthIndexedLine along = new(line);
            List<double> cuts = [0, .. line.Intersection(to).Coordinates.Select(along.IndexOf), line.Length];
            cuts = [.. cuts.Distinct().Order()];
            List<NetTopologySuite.Geometries.Geometry> parts = [];

            for (int i = 1; i < cuts.Count; i++)
            {
                if (cuts[i] > cuts[i - 1])
                {
                    parts.Add(along.ExtractLine(cuts[i - 1], cuts[i]));
                }
            }

            foreach (NetTopologySuite.Geometries.Geometry part in parts)
            {
                // A piece is on one side of the guide throughout, so its middle by length says which.
                if (part is LineString piece && !piece.IsEmpty
                    && LeftOf(to, new LengthIndexedLine(piece).ExtractPoint(piece.Length / 2)))
                {
                    kept.Add(piece);
                }
            }

            if (kept.Count == 0)
            {
                return factory.CreateLineString();
            }

            LineMerger merger = new();
            merger.Add(kept);
            List<LineString> merged = [.. merger.GetMergedLineStrings().Cast<LineString>()];
            return merged.Count == 1 ? merged[0] : factory.CreateMultiLineString([.. merged]);
        }

        Coordinate[] points = line.Coordinates;
        double reach = (line.EnvelopeInternal.Diameter + to.EnvelopeInternal.Diameter
            + line.EnvelopeInternal.Centre.Distance(to.EnvelopeInternal.Centre)) * 2;

        Coordinate? Extend(Coordinate end, Coordinate before)
        {
            double dx = end.X - before.X, dy = end.Y - before.Y, size = Math.Sqrt((dx * dx) + (dy * dy));

            if (size == 0)
            {
                return null;
            }

            LineString ray = factory.CreateLineString([end, new Coordinate(end.X + (dx / size * reach), end.Y + (dy / size * reach))]);
            return ray.Intersection(to).Coordinates
                .Where(c => !c.Equals2D(end))
                .OrderBy(c => c.Distance(end))
                .FirstOrDefault();
        }

        Coordinate? atStart = Extend(points[0], points[1]);
        Coordinate? atEnd = Extend(points[^1], points[^2]);

        if (atStart is null && atEnd is null)
        {
            return factory.CreateLineString();
        }

        List<Coordinate> extended = [.. points];

        if (atStart is not null)
        {
            extended.Insert(0, atStart);
        }

        if (atEnd is not null)
        {
            extended.Add(atEnd);
        }

        return factory.CreateLineString([.. extended]);
    }

    /// <summary>Whether a point is to the left of a line's direction, at the line's nearest segment.</summary>
    private static bool LeftOf(LineString line, Coordinate point)
    {
        Coordinate[] c = line.Coordinates;
        double best = double.MaxValue, side = 0;

        for (int i = 1; i < c.Length; i++)
        {
            NetTopologySuite.Geometries.LineSegment segment = new(c[i - 1], c[i]);
            double distance = segment.Distance(point);

            if (distance < best)
            {
                best = distance;
                side = ((c[i].X - c[i - 1].X) * (point.Y - c[i - 1].Y)) - ((c[i].Y - c[i - 1].Y) * (point.X - c[i - 1].X));
            }
        }

        return side > 0;
    }

    private static OverlayResponse Refuse(string message) =>
        new() { Refusal = "Invalid", Message = message };

    /// <summary>
    /// Whether a pair satisfies an Esri relation name or a DE-9IM pattern.
    /// </summary>
    /// <remarks>
    /// <b>Three of Esri's names have no single DE-9IM pattern, which is why this
    /// is a switch and not a lookup table.</b> "Intersects" is the negation of
    /// disjoint and needs four patterns OR-ed; "touches" needs three. Writing
    /// them out as one pattern each would have been wrong in exactly the cases
    /// the predicate exists to catch, and NTS already implements all of them
    /// correctly.
    /// </remarks>
    private static bool Satisfies(
        NetTopologySuite.Geometries.Geometry a,
        NetTopologySuite.Geometries.Geometry b,
        IntersectionMatrix relation,
        string? pattern) => pattern switch
        {
            null or "" => true,
            "esriGeometryRelationDisjoint" => a.Disjoint(b),
            "esriGeometryRelationIntersection" => a.Intersects(b),
            "esriGeometryRelationIn" or "esriGeometryRelationWithin" => a.Within(b),
            "esriGeometryRelationTouch" => a.Touches(b),
            "esriGeometryRelationCross" => a.Crosses(b),
            "esriGeometryRelationOverlap" => a.Overlaps(b),
            _ => relation.Matches(pattern),
        };

    /// <summary>
    /// The pieces <paramref name="target"/> splits into along <paramref name="cutter"/>.
    /// </summary>
    /// <remarks>
    /// <para>
    /// <b>Polygons are cut by re-polygonising, lines by difference.</b> Noding
    /// the target's boundary together with the cutter and running the
    /// polygonizer produces every face the two together enclose; the faces that
    /// lie inside the original are the pieces, and the ones outside are what the
    /// cutter closed off against nothing and must be dropped.
    /// </para>
    /// <para>
    /// <b>An interior point decides membership, not a centroid.</b> The centroid
    /// of a C-shaped piece can fall outside the piece, and the containment test
    /// would then reject a real one. <c>InteriorPoint</c> is guaranteed to be
    /// inside.
    /// </para>
    /// <para>
    /// <b>A cutter that misses returns the target unchanged, as one piece.</b>
    /// ArcGIS reports that case through cut indexes we do not model; returning
    /// the input says the same thing in a shape the caller already reads.
    /// </para>
    /// </remarks>
    private static NetTopologySuite.Geometries.Geometry Cut(
        NetTopologySuite.Geometries.Geometry target,
        NetTopologySuite.Geometries.Geometry cutter,
        GeometryFactory factory)
    {
        if (target.Dimension != Dimension.Surface)
        {
            // Lines and points: what is left after removing the cutter, which is
            // what ArcGIS does to them.
            return target.Difference(cutter);
        }

        Polygonizer polygonizer = new();

        polygonizer.Add(target.Boundary.Union(cutter));

        List<NetTopologySuite.Geometries.Geometry> pieces = [];

        foreach (NetTopologySuite.Geometries.Geometry piece in polygonizer.GetPolygons())
        {
            if (target.Contains(piece.InteriorPoint))
            {
                pieces.Add(piece);
            }
        }

        // <b>A collection, not BuildGeometry.</b> BuildGeometry turns a list of
        // polygons into a MultiPolygon, which Flatten deliberately keeps whole —
        // so a square cut in two came back as one geometry with two rings, and
        // the caller had no way to tell the pieces apart. A cut's whole output is
        // the separateness of the pieces.
        return pieces.Count == 0
            ? target
            : factory.CreateGeometryCollection([.. pieces]);
    }

    /// <summary>One offset curve per input geometry.</summary>
    private static NetTopologySuite.Geometries.Geometry Offsets(
        List<NetTopologySuite.Geometries.Geometry> inputs,
        double distance,
        GeometryFactory factory)
    {
        List<NetTopologySuite.Geometries.Geometry> curves = [];

        foreach (NetTopologySuite.Geometries.Geometry input in inputs)
        {
            NetTopologySuite.Geometries.Geometry curve = OffsetCurve.GetCurve(input, distance);

            if (!curve.IsEmpty)
            {
                curves.Add(curve);
            }
        }

        return curves.Count == 1 ? curves[0] : factory.BuildGeometry(curves);
    }

    /// <summary>
    /// A result as parts our geometry model can carry.
    /// </summary>
    /// <remarks>
    /// <b>Only <c>GeometryCollection</c> is broken up.</b> A MultiPolygon is a
    /// single geometry in our model and stays one; splitting it would turn one
    /// answer into fifty and lose the fact that they are one feature's worth of
    /// shape.
    /// </remarks>
    /// <summary>Whether a spatial reference counts in degrees: EPSG's geographic systems are 4000 to 4999.</summary>
    private static bool Geographic(int srid) => srid is >= 4000 and < 5000;

    private static IEnumerable<NetTopologySuite.Geometries.Geometry> Flatten(
        NetTopologySuite.Geometries.Geometry geometry)
    {
        if (geometry.IsEmpty)
        {
            yield break;
        }

        // GetType() rather than a pattern: MultiPolygon and the rest derive from
        // GeometryCollection, and matching on the base type would split them too.
        if (geometry.GetType() == typeof(GeometryCollection))
        {
            foreach (NetTopologySuite.Geometries.Geometry part in
                ((GeometryCollection)geometry).Geometries)
            {
                foreach (NetTopologySuite.Geometries.Geometry inner in Flatten(part))
                {
                    yield return inner;
                }
            }

            yield break;
        }

        yield return geometry;
    }

    private static List<NetTopologySuite.Geometries.Geometry> Read(
        string[]? encoded, WKBReader reader, GeometryFactory factory)
    {
        List<NetTopologySuite.Geometries.Geometry> geometries = [];

        foreach (string wkb in encoded ?? [])
        {
            NetTopologySuite.Geometries.Geometry geometry = reader.Read(Convert.FromBase64String(wkb));
            geometry.SRID = factory.SRID;
            geometries.Add(geometry);
        }

        return geometries;
    }

    private static NetTopologySuite.Geometries.Geometry Combine(
        List<NetTopologySuite.Geometries.Geometry> parts, GeometryFactory factory) =>
        parts.Count == 1 ? parts[0] : factory.BuildGeometry(parts);

    /// <summary>
    /// Segment pairs whose bounding boxes overlap, across two geometries.
    /// </summary>
    /// <remarks>
    /// <b>An R-tree build and query, which is O((n+m) log n)</b> and touches no
    /// segment arithmetic. That is what makes it affordable on every request;
    /// the overlay it predicts is the expensive part.
    /// </remarks>
    private static long CandidatePairs(
        NetTopologySuite.Geometries.Geometry a, NetTopologySuite.Geometries.Geometry b)
    {
        STRtree<Envelope> tree = new();

        foreach (Envelope segment in Segments(a))
        {
            tree.Insert(segment, segment);
        }

        if (tree.Count == 0)
        {
            return 0;
        }

        tree.Build();

        long pairs = 0;

        foreach (Envelope segment in Segments(b))
        {
            pairs += tree.Query(segment).Count;
        }

        return pairs;
    }

    /// <summary>
    /// Segment pairs a self-union would have to resolve.
    /// </summary>
    /// <remarks>
    /// A union of one geometry still noded against itself, so the same estimate
    /// applies with the geometry on both sides — minus each segment's match with
    /// itself, which is not a crossing.
    /// </remarks>
    private static long SelfPairs(NetTopologySuite.Geometries.Geometry a)
    {
        long pairs = CandidatePairs(a, a);
        long segments = 0;

        foreach (Envelope _ in Segments(a))
        {
            segments++;
        }

        return Math.Max(0, pairs - segments);
    }

    private static IEnumerable<Envelope> Segments(NetTopologySuite.Geometries.Geometry geometry)
    {
        foreach (Coordinate[] ring in Rings(geometry))
        {
            for (int i = 1; i < ring.Length; i++)
            {
                yield return new Envelope(ring[i - 1], ring[i]);
            }
        }
    }

    private static IEnumerable<Coordinate[]> Rings(NetTopologySuite.Geometries.Geometry geometry)
    {
        switch (geometry)
        {
            case GeometryCollection collection:
                foreach (NetTopologySuite.Geometries.Geometry part in collection.Geometries)
                {
                    foreach (Coordinate[] ring in Rings(part))
                    {
                        yield return ring;
                    }
                }

                break;

            case NetTopologySuite.Geometries.Polygon polygon:
                yield return polygon.ExteriorRing.Coordinates;

                foreach (LineString hole in polygon.InteriorRings)
                {
                    yield return hole.Coordinates;
                }

                break;

            case LineString line:
                yield return line.Coordinates;
                break;

            default:
                // A point has no segments, which is the honest answer rather
                // than an error: overlaying with a point is cheap.
                break;
        }
    }
}

/// <summary>One request, as the server writes it.</summary>
internal sealed class OverlayRequest
{
    /// <summary>The member name of <c>EngineOperation</c>.</summary>
    public string Operation { get; set; } = "Intersect";

    /// <summary>The first operand, WKB in base64.</summary>
    public string[]? Left { get; set; }

    /// <summary>The second operand, WKB in base64.</summary>
    public string[]? Right { get; set; }

    /// <summary>The reference both are in.</summary>
    public int Srid { get; set; }

    /// <summary>The pre-flight threshold, or zero for none.</summary>
    public long MaximumCandidatePairs { get; set; }

    /// <summary>Buffer and offset distance, in the reference's units.</summary>
    public double Distance { get; set; }

    /// <summary>A DE-9IM pattern for Relate, or null for the matrix.</summary>
    public string? Pattern { get; set; }

    /// <summary>Whether a buffer's results are merged into one — ArcGIS's <c>unionResults</c>.</summary>
    public bool UnionResults { get; set; }

    /// <summary>For a review, the place of each of Left in Right, or -1.</summary>
    public int[]? Selves { get; set; }
}

/// <summary>One response, as the server reads it.</summary>
internal sealed class OverlayResponse
{
    /// <summary>What came back, WKB in base64.</summary>
    public List<string> Geometries { get; set; } = [];

    /// <summary>Empty when it worked.</summary>
    public string Refusal { get; set; } = string.Empty;

    /// <summary>A sentence for the caller.</summary>
    public string? Message { get; set; }

    /// <summary>What the pre-flight counted.</summary>
    public long CandidatePairs { get; set; }

    /// <summary>How long it took inside the worker.</summary>
    public long Milliseconds { get; set; }

    /// <summary>The distance, when that is what was asked for.</summary>
    public double? Scalar { get; set; }

    /// <summary>The DE-9IM matrix, when that is what was asked for.</summary>
    public string? Matrix { get; set; }

    /// <summary>
    /// Index pairs into Left and Right that satisfied the pattern.
    /// </summary>
    public List<int[]>? Pairs { get; set; }

    /// <summary>For each geometry answered per input, the input it answers — ArcGIS's <c>cutIndexes</c> for a cut.</summary>
    public List<int>? Indexes { get; set; }

    /// <summary>For a review of validity, what is wrong with each.</summary>
    public List<string>? Words { get; set; }
}
