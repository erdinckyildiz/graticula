using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;

namespace Graticula.Network;

/// <summary>Which ways an edge may be travelled — ADR-322 §5.1.</summary>
public enum EdgeTravel
{
    /// <summary>Both ways.</summary>
    Both,

    /// <summary>Only in the direction it was digitised, first vertex to last (ArcGIS's <c>FT</c>).</summary>
    FromTo,

    /// <summary>Only against it, last vertex to first (<c>TF</c>).</summary>
    ToFrom,

    /// <summary>Not at all (<c>N</c>).</summary>
    Closed,
}

/// <summary>A cost the solver minimises — ADR-322 §5.1.</summary>
public enum NetworkCost
{
    /// <summary>Length in metres; offered as <c>Kilometers</c> and <c>Miles</c>.</summary>
    Meters,

    /// <summary>Travel time in minutes; offered as <c>Minutes</c> and <c>TravelTime</c>.</summary>
    Minutes,
}

/// <summary>One line of the source layer, read: its shape in WGS 84 and what its fields said.</summary>
/// <param name="Shape">Its vertices, longitude then latitude.</param>
/// <param name="SourceOid">Its object id in the layer.</param>
/// <param name="Travel">Its one-way rule.</param>
/// <param name="Minutes">Its travel time when a minutes field is mapped, or null.</param>
/// <param name="SpeedKmh">Its speed in km/h when a speed field is mapped, or null.</param>
/// <param name="Name">Its street name, or null.</param>
public sealed record NetworkSegment(
    IReadOnlyList<(double Lon, double Lat)> Shape,
    long SourceOid,
    EdgeTravel Travel = EdgeTravel.Both,
    double? Minutes = null,
    double? SpeedKmh = null,
    string? Name = null);

/// <summary>How a network is built from its segments — ADR-322 §5.1.</summary>
/// <param name="SnapToleranceMeters">Endpoints closer than this are one junction; 0 to 50.</param>
/// <param name="DefaultSpeedKmh">The speed of a segment with no usable minutes or speed; null for none.</param>
/// <param name="TimeMapped">Whether the network offers a time cost at all.</param>
public sealed record NetworkBuildOptions(double SnapToleranceMeters = 1, double? DefaultSpeedKmh = null, bool TimeMapped = false);

/// <summary>What a build found — ADR-322 §5.3: answered at publish so a layer that will not route is known.</summary>
/// <param name="Edges">Edges built.</param>
/// <param name="Junctions">Junctions built.</param>
/// <param name="Parts">Connected parts, ignoring direction.</param>
/// <param name="LargestPart">Edges in the largest part.</param>
/// <param name="SkippedNoShape">Rows skipped because their shape has fewer than two distinct vertices.</param>
/// <param name="NoTime">Edges with no usable time, untraversable under <see cref="NetworkCost.Minutes"/>.</param>
/// <param name="Milliseconds">How long the build took.</param>
public sealed record NetworkBuildReport(
    int Edges, int Junctions, int Parts, int LargestPart, int SkippedNoShape, int NoTime, long Milliseconds);

/// <summary>Where a location sits on the network — ADR-322 §5.4.</summary>
/// <param name="Edge">The edge.</param>
/// <param name="Fraction">How far along it, by length, from its first vertex; 0 to 1.</param>
/// <param name="SnapLon">The point on the edge, longitude.</param>
/// <param name="SnapLat">The point on the edge, latitude.</param>
/// <param name="DistanceMeters">How far the location was from the edge.</param>
public readonly record struct NetworkLocation(int Edge, double Fraction, double SnapLon, double SnapLat, double DistanceMeters);

/// <summary>
/// A directed street network built from a line layer — ADR-322: edges between shared endpoints, held as compact
/// arrays, with a grid to place a location on its nearest edge.
/// </summary>
/// <remarks>
/// <para>
/// <b>Every feature part is one edge</b> from its first vertex to its last; interior vertices are shape. Endpoints within
/// the snapping tolerance are one junction, found through a grid of the tolerance's size in a local equirectangular frame
/// around the network's centre, in metres. Length is geodesic (haversine per segment); the local frame is used only to
/// find neighbours and to draw service areas.
/// </para>
/// <para>
/// <b>Adjacency is CSR</b>: <c>_outStart[n]..&lt;_outStart[n+1]</c> index <c>_out</c>, each entry <c>edge*2 + d</c> where
/// <c>d</c> is 0 for travel along the edge (first vertex to last) and 1 against it. <c>_in</c> is the same for arriving
/// at a junction, which a reversed search walks.
/// </para>
/// </remarks>
public sealed class RoadNetwork
{
    /// <summary>Earth's mean radius, metres.</summary>
    public const double EarthRadius = 6_371_008.8;

    private const double Degree = Math.PI / 180;

    private readonly int[] _from;
    private readonly int[] _to;
    private readonly double[] _length;
    private readonly double[] _minutes;
    private readonly bool[] _forward;
    private readonly bool[] _backward;
    private readonly string?[] _name;
    private readonly long[] _oid;

    // Shapes: vertices of edge e are _shapeStart[e]..<_shapeStart[e+1] in the arrays below.
    private readonly int[] _shapeStart;
    private readonly double[] _lon;
    private readonly double[] _lat;
    private readonly double[] _x;
    private readonly double[] _y;
    private readonly double[] _along; // metres from the edge's first vertex

    private readonly int[] _outStart;
    private readonly int[] _out;
    private readonly int[] _inStart;
    private readonly int[] _in;

    private readonly double[] _nodeLon;
    private readonly double[] _nodeLat;

    private readonly double _lon0;
    private readonly double _lat0;
    private readonly double _cos0;

    private readonly double _cell;
    private readonly Dictionary<long, List<int>> _grid; // cell -> shape segment indices (index of its first vertex)
    private readonly int[] _segmentEdge;

    private RoadNetwork(
        List<int> from, List<int> to, List<double> length, List<double> minutes, List<bool> forward, List<bool> backward,
        List<string?> name, List<long> oid, List<int> shapeStart, List<double> lon, List<double> lat, List<double> x, List<double> y,
        List<double> along, double[] nodeLon, double[] nodeLat, double lon0, double lat0, double cos0, bool timeMapped,
        NetworkBuildReport report)
    {
        _from = [.. from];
        _to = [.. to];
        _length = [.. length];
        _minutes = [.. minutes];
        _forward = [.. forward];
        _backward = [.. backward];
        _name = [.. name];
        _oid = [.. oid];
        _shapeStart = [.. shapeStart];
        _lon = [.. lon];
        _lat = [.. lat];
        _x = [.. x];
        _y = [.. y];
        _along = [.. along];
        _nodeLon = nodeLon;
        _nodeLat = nodeLat;
        _lon0 = lon0;
        _lat0 = lat0;
        _cos0 = cos0;
        HasTime = timeMapped;
        Report = report;

        int nodes = nodeLon.Length;
        (_outStart, _out) = Adjacency(nodes, outgoing: true);
        (_inStart, _in) = Adjacency(nodes, outgoing: false);

        // Fastest speed, metres per minute, for A*'s time heuristic; and the grid for locating.
        double fastest = 0;

        for (int e = 0; e < _from.Length; e++)
        {
            if (!double.IsNaN(_minutes[e]) && _minutes[e] > 0)
            {
                fastest = Math.Max(fastest, _length[e] / _minutes[e]);
            }
        }

        FastestMetersPerMinute = fastest;

        _segmentEdge = new int[_lon.Length];
        _cell = 250;
        _grid = [];

        for (int e = 0; e < _from.Length; e++)
        {
            for (int v = _shapeStart[e]; v < _shapeStart[e + 1] - 1; v++)
            {
                _segmentEdge[v] = e;
                int cx0 = (int)Math.Floor(Math.Min(_x[v], _x[v + 1]) / _cell), cx1 = (int)Math.Floor(Math.Max(_x[v], _x[v + 1]) / _cell);
                int cy0 = (int)Math.Floor(Math.Min(_y[v], _y[v + 1]) / _cell), cy1 = (int)Math.Floor(Math.Max(_y[v], _y[v + 1]) / _cell);

                for (int cx = cx0; cx <= cx1; cx++)
                {
                    for (int cy = cy0; cy <= cy1; cy++)
                    {
                        long key = Key(cx, cy);

                        if (!_grid.TryGetValue(key, out List<int>? list))
                        {
                            _grid[key] = list = [];
                        }

                        list.Add(v);
                    }
                }
            }
        }
    }

    /// <summary>How many edges.</summary>
    public int EdgeCount => _from.Length;

    /// <summary>How many junctions.</summary>
    public int JunctionCount => _nodeLon.Length;

    /// <summary>Whether a time cost is offered.</summary>
    public bool HasTime { get; }

    /// <summary>What the build found.</summary>
    public NetworkBuildReport Report { get; }

    /// <summary>The fastest edge's speed in metres per minute; 0 when no edge has a time.</summary>
    public double FastestMetersPerMinute { get; }

    /// <summary>An edge's first junction.</summary>
    public int From(int edge) => _from[edge];

    /// <summary>An edge's last junction.</summary>
    public int To(int edge) => _to[edge];

    /// <summary>An edge's length in metres.</summary>
    public double Length(int edge) => _length[edge];

    /// <summary>An edge's travel time in minutes, or NaN when it has none.</summary>
    public double Minutes(int edge) => _minutes[edge];

    /// <summary>An edge's street name, or null.</summary>
    public string? Name(int edge) => _name[edge];

    /// <summary>The object id of the row an edge came from.</summary>
    public long SourceOid(int edge) => _oid[edge];

    /// <summary>Whether an edge may be travelled along its digitised direction.</summary>
    public bool Forward(int edge) => _forward[edge];

    /// <summary>Whether an edge may be travelled against its digitised direction.</summary>
    public bool Backward(int edge) => _backward[edge];

    /// <summary>A junction's position.</summary>
    public (double Lon, double Lat) Junction(int node) => (_nodeLon[node], _nodeLat[node]);

    /// <summary>An edge's cost under a cost, whole; <see cref="double.PositiveInfinity"/> when it has none.</summary>
    public double Cost(int edge, NetworkCost cost) =>
        cost == NetworkCost.Meters ? _length[edge] : double.IsNaN(_minutes[edge]) ? double.PositiveInfinity : _minutes[edge];

    /// <summary>The adjacency entries leaving a junction (<c>edge*2 + d</c>, d = 0 along, 1 against).</summary>
    public ReadOnlySpan<int> Leaving(int node) => _out.AsSpan(_outStart[node], _outStart[node + 1] - _outStart[node]);

    /// <summary>The adjacency entries arriving at a junction.</summary>
    public ReadOnlySpan<int> Arriving(int node) => _in.AsSpan(_inStart[node], _inStart[node + 1] - _inStart[node]);

    /// <summary>Builds a network — ADR-322 §5.1.</summary>
    /// <param name="segments">The layer's rows, read.</param>
    /// <param name="options">The tolerance and the default speed.</param>
    /// <returns>The network.</returns>
    public static RoadNetwork Build(IReadOnlyList<NetworkSegment> segments, NetworkBuildOptions options)
    {
        ArgumentNullException.ThrowIfNull(segments);
        ArgumentNullException.ThrowIfNull(options);

        if (options.SnapToleranceMeters is < 0 or > 50 || double.IsNaN(options.SnapToleranceMeters))
        {
            throw new ArgumentOutOfRangeException(nameof(options), "The snapping tolerance is 0 to 50 metres.");
        }

        long started = Environment.TickCount64;

        // The frame's centre: the middle of the shapes' extent.
        double minLon = double.MaxValue, maxLon = double.MinValue, minLat = double.MaxValue, maxLat = double.MinValue;

        foreach (NetworkSegment s in segments)
        {
            foreach ((double vLon, double vLat) in s.Shape)
            {
                if (!double.IsFinite(vLon) || !double.IsFinite(vLat))
                {
                    continue;
                }

                minLon = Math.Min(minLon, vLon);
                maxLon = Math.Max(maxLon, vLon);
                minLat = Math.Min(minLat, vLat);
                maxLat = Math.Max(maxLat, vLat);
            }
        }

        double lon0 = minLon <= maxLon ? (minLon + maxLon) / 2 : 0;
        double lat0 = minLat <= maxLat ? (minLat + maxLat) / 2 : 0;
        double cos0 = Math.Cos(lat0 * Degree);

        List<int> from = [], to = [], shapeStart = [];
        List<double> length = [], minutes = [], lon = [], lat = [], x = [], y = [], along = [];
        List<bool> forward = [], backward = [];
        List<string?> name = [];
        List<long> oid = [];

        List<double> nodeLon = [], nodeLat = [], nodeX = [], nodeY = [];
        double snap = options.SnapToleranceMeters;
        double snapCell = Math.Max(snap, 0.01);
        Dictionary<long, List<int>> nodeGrid = [];
        int skipped = 0, noTime = 0;

        int NodeAt(double px, double py, double plon, double plat)
        {
            int cx = (int)Math.Floor(px / snapCell), cy = (int)Math.Floor(py / snapCell);
            int best = -1;
            double bestDistance = double.MaxValue;

            for (int dx = -1; dx <= 1; dx++)
            {
                for (int dy = -1; dy <= 1; dy++)
                {
                    if (!nodeGrid.TryGetValue(Key(cx + dx, cy + dy), out List<int>? near))
                    {
                        continue;
                    }

                    foreach (int n in near)
                    {
                        double d = Math.Sqrt(((nodeX[n] - px) * (nodeX[n] - px)) + ((nodeY[n] - py) * (nodeY[n] - py)));

                        if (d <= snap && d < bestDistance)
                        {
                            best = n;
                            bestDistance = d;
                        }
                    }
                }
            }

            if (best >= 0)
            {
                return best;
            }

            int made = nodeLon.Count;
            nodeLon.Add(plon);
            nodeLat.Add(plat);
            nodeX.Add(px);
            nodeY.Add(py);
            long key = Key(cx, cy);

            if (!nodeGrid.TryGetValue(key, out List<int>? cellNodes))
            {
                nodeGrid[key] = cellNodes = [];
            }

            cellNodes.Add(made);
            return made;
        }

        foreach (NetworkSegment s in segments)
        {
            // Drop non-finite and repeated vertices.
            List<(double Lon, double Lat)> shape = [];

            foreach ((double vlon, double vlat) in s.Shape)
            {
                if (double.IsFinite(vlon) && double.IsFinite(vlat) && (shape.Count == 0 || shape[^1] != (vlon, vlat)))
                {
                    shape.Add((vlon, vlat));
                }
            }

            if (shape.Count < 2)
            {
                skipped++;
                continue;
            }

            int e = from.Count;
            shapeStart.Add(lon.Count);
            double run = 0;

            for (int i = 0; i < shape.Count; i++)
            {
                if (i > 0)
                {
                    run += Haversine(shape[i - 1].Lon, shape[i - 1].Lat, shape[i].Lon, shape[i].Lat);
                }

                lon.Add(shape[i].Lon);
                lat.Add(shape[i].Lat);
                x.Add((shape[i].Lon - lon0) * Degree * EarthRadius * cos0);
                y.Add((shape[i].Lat - lat0) * Degree * EarthRadius);
                along.Add(run);
            }

            int first = shapeStart[e], last = lon.Count - 1;
            from.Add(NodeAt(x[first], y[first], lon[first], lat[first]));
            to.Add(NodeAt(x[last], y[last], lon[last], lat[last]));
            length.Add(run);

            double m = double.NaN;

            if (options.TimeMapped)
            {
                if (s.Minutes is { } given && double.IsFinite(given) && given > 0)
                {
                    m = given;
                }
                else if (s.SpeedKmh is { } speed && double.IsFinite(speed) && speed > 0)
                {
                    m = run / 1000 / speed * 60;
                }
                else if (options.DefaultSpeedKmh is { } fallback && fallback > 0)
                {
                    m = run / 1000 / fallback * 60;
                }
                else
                {
                    noTime++;
                }
            }

            minutes.Add(m);
            forward.Add(s.Travel is EdgeTravel.Both or EdgeTravel.FromTo);
            backward.Add(s.Travel is EdgeTravel.Both or EdgeTravel.ToFrom);
            name.Add(string.IsNullOrWhiteSpace(s.Name) ? null : s.Name.Trim());
            oid.Add(s.SourceOid);
        }

        shapeStart.Add(lon.Count);

        // Connected parts, ignoring direction: a union-find over the junctions.
        int[] parent = new int[nodeLon.Count];

        for (int i = 0; i < parent.Length; i++)
        {
            parent[i] = i;
        }

        int Find(int i)
        {
            while (parent[i] != i)
            {
                parent[i] = parent[parent[i]];
                i = parent[i];
            }

            return i;
        }

        for (int e = 0; e < from.Count; e++)
        {
            int a = Find(from[e]), b = Find(to[e]);

            if (a != b)
            {
                parent[a] = b;
            }
        }

        Dictionary<int, int> partEdges = [];

        for (int e = 0; e < from.Count; e++)
        {
            int root = Find(from[e]);
            partEdges[root] = partEdges.GetValueOrDefault(root) + 1;
        }

        int largest = 0;

        foreach (int count in partEdges.Values)
        {
            largest = Math.Max(largest, count);
        }

        NetworkBuildReport report = new(
            from.Count, nodeLon.Count, partEdges.Count, largest, skipped, noTime, Environment.TickCount64 - started);

        return new RoadNetwork(
            from, to, length, minutes, forward, backward, name, oid, shapeStart, lon, lat, x, y, along,
            [.. nodeLon], [.. nodeLat], lon0, lat0, cos0, options.TimeMapped, report);
    }

    /// <summary>Places a position on its nearest edge within a distance — ADR-322 §5.4.</summary>
    /// <param name="lon">Longitude.</param>
    /// <param name="lat">Latitude.</param>
    /// <param name="toleranceMeters">How far to look.</param>
    /// <returns>The location, or null when no edge is that near.</returns>
    public NetworkLocation? Locate(double lon, double lat, double toleranceMeters)
    {
        if (_from.Length == 0 || !double.IsFinite(lon) || !double.IsFinite(lat))
        {
            return null;
        }

        (double px, double py) = ToLocal(lon, lat);
        int cx = (int)Math.Floor(px / _cell), cy = (int)Math.Floor(py / _cell);
        int rings = (int)Math.Ceiling(toleranceMeters / _cell) + 1;
        int bestSegment = -1;
        double bestDistance = double.MaxValue, bestT = 0;
        HashSet<int> seen = [];

        for (int r = 0; r <= rings; r++)
        {
            // A ring r cells out holds nothing nearer than (r - 1) cells; once the best is nearer, stop.
            if (bestSegment >= 0 && bestDistance <= (r - 1) * _cell)
            {
                break;
            }

            for (int dx = -r; dx <= r; dx++)
            {
                for (int dy = -r; dy <= r; dy++)
                {
                    if (Math.Abs(dx) != r && Math.Abs(dy) != r)
                    {
                        continue;
                    }

                    if (!_grid.TryGetValue(Key(cx + dx, cy + dy), out List<int>? list))
                    {
                        continue;
                    }

                    foreach (int v in list)
                    {
                        if (!seen.Add(v))
                        {
                            continue;
                        }

                        double d = SegmentDistance(px, py, _x[v], _y[v], _x[v + 1], _y[v + 1], out double t);

                        if (d < bestDistance)
                        {
                            bestDistance = d;
                            bestSegment = v;
                            bestT = t;
                        }
                    }
                }
            }
        }

        if (bestSegment < 0)
        {
            return null;
        }

        int edge = _segmentEdge[bestSegment];
        double snapLon = _lon[bestSegment] + ((_lon[bestSegment + 1] - _lon[bestSegment]) * bestT);
        double snapLat = _lat[bestSegment] + ((_lat[bestSegment + 1] - _lat[bestSegment]) * bestT);
        double distance = Haversine(lon, lat, snapLon, snapLat);

        if (distance > toleranceMeters)
        {
            return null;
        }

        double alongHere = _along[bestSegment] + ((_along[bestSegment + 1] - _along[bestSegment]) * bestT);
        double fraction = _length[edge] > 0 ? Math.Clamp(alongHere / _length[edge], 0, 1) : 0;

        return new NetworkLocation(edge, fraction, snapLon, snapLat, distance);
    }

    /// <summary>
    /// Where a line barrier, or an area barrier's ring, meets the network — ADR-322 §5.6 as amended 2026-12-24: each place
    /// a network segment crosses the barrier's line, and for a ring also the first vertex of each segment inside it, so an
    /// edge wholly inside an area is closed as well as the edges that cross its edge.
    /// </summary>
    /// <param name="shape">The barrier's vertices, longitude then latitude; a ring may repeat its first vertex or not.</param>
    /// <param name="ring">Whether it is an area's ring.</param>
    /// <param name="maxCells">The most grid cells looked in, so an area the size of a country does not walk the world.</param>
    /// <returns>A location for each, on the edge it closes; the same edge may appear more than once.</returns>
    public List<NetworkLocation> Crossings(IReadOnlyList<(double Lon, double Lat)> shape, bool ring, int maxCells = 400_000)
    {
        List<NetworkLocation> found = [];

        if (_from.Length == 0 || shape is null || shape.Count < 2)
        {
            return found;
        }

        List<(double X, double Y)> local = [.. shape.Where(p => double.IsFinite(p.Lon) && double.IsFinite(p.Lat)).Select(p => ToLocal(p.Lon, p.Lat))];

        if (ring && local.Count > 2 && local[0] != local[^1])
        {
            local.Add(local[0]);
        }

        if (local.Count < 2 || (ring && local.Count < 4))
        {
            return found;
        }

        double minX = local.Min(p => p.X), maxX = local.Max(p => p.X), minY = local.Min(p => p.Y), maxY = local.Max(p => p.Y);
        int cx0 = (int)Math.Floor(minX / _cell), cx1 = (int)Math.Floor(maxX / _cell);
        int cy0 = (int)Math.Floor(minY / _cell), cy1 = (int)Math.Floor(maxY / _cell);
        HashSet<int> candidates = [];

        if ((long)(cx1 - cx0 + 1) * (cy1 - cy0 + 1) <= maxCells)
        {
            for (int cx = cx0; cx <= cx1; cx++)
            {
                for (int cy = cy0; cy <= cy1; cy++)
                {
                    if (_grid.TryGetValue(Key(cx, cy), out List<int>? list))
                    {
                        candidates.UnionWith(list);
                    }
                }
            }
        }
        else
        {
            foreach (List<int> list in _grid.Values)
            {
                candidates.UnionWith(list);
            }
        }

        foreach (int v in candidates)
        {
            double ax = _x[v], ay = _y[v], bx = _x[v + 1], by = _y[v + 1];

            if (Math.Max(ax, bx) < minX || Math.Min(ax, bx) > maxX || Math.Max(ay, by) < minY || Math.Min(ay, by) > maxY)
            {
                continue;
            }

            for (int i = 0; i + 1 < local.Count; i++)
            {
                if (Intersect(ax, ay, bx, by, local[i].X, local[i].Y, local[i + 1].X, local[i + 1].Y, out double t))
                {
                    found.Add(At(v, t));
                }
            }

            if (ring && Inside(local, ax, ay))
            {
                found.Add(At(v, 0));
            }
        }

        return found;

        NetworkLocation At(int v, double t)
        {
            int edge = _segmentEdge[v];
            double lon = _lon[v] + ((_lon[v + 1] - _lon[v]) * t), lat = _lat[v] + ((_lat[v + 1] - _lat[v]) * t);
            double along = _along[v] + ((_along[v + 1] - _along[v]) * t);
            return new NetworkLocation(edge, _length[edge] > 0 ? Math.Clamp(along / _length[edge], 0, 1) : 0, lon, lat, 0);
        }
    }

    /// <summary>Whether segment a–b meets segment c–d, and where along a–b (0 to 1).</summary>
    private static bool Intersect(double ax, double ay, double bx, double by, double cx, double cy, double dx, double dy, out double t)
    {
        t = 0;
        double rx = bx - ax, ry = by - ay, sx = dx - cx, sy = dy - cy;
        double denominator = (rx * sy) - (ry * sx);

        if (Math.Abs(denominator) < 1e-12)
        {
            return false;
        }

        t = (((cx - ax) * sy) - ((cy - ay) * sx)) / denominator;
        double u = (((cx - ax) * ry) - ((cy - ay) * rx)) / denominator;
        return t >= 0 && t <= 1 && u >= 0 && u <= 1;
    }

    /// <summary>Whether a point is inside a closed ring, by the even–odd rule.</summary>
    private static bool Inside(List<(double X, double Y)> ring, double x, double y)
    {
        bool inside = false;

        for (int i = 0, j = ring.Count - 1; i < ring.Count; j = i++)
        {
            if ((ring[i].Y > y) != (ring[j].Y > y)
                && x < ((ring[j].X - ring[i].X) * (y - ring[i].Y) / (ring[j].Y - ring[i].Y)) + ring[i].X)
            {
                inside = !inside;
            }
        }

        return inside;
    }

    /// <summary>The part of an edge's shape between two fractions, in travel order (a falling pair walks it backwards).</summary>
    /// <param name="edge">The edge.</param>
    /// <param name="fromFraction">Where travel starts on it.</param>
    /// <param name="toFraction">Where it ends.</param>
    /// <returns>Its vertices, longitude then latitude.</returns>
    public List<(double Lon, double Lat)> Shape(int edge, double fromFraction, double toFraction)
    {
        bool reversed = toFraction < fromFraction;
        double a = Math.Min(fromFraction, toFraction) * _length[edge];
        double b = Math.Max(fromFraction, toFraction) * _length[edge];
        int s = _shapeStart[edge], end = _shapeStart[edge + 1];
        List<(double, double)> points = [PointAt(edge, a)];

        for (int v = s; v < end; v++)
        {
            if (_along[v] > a && _along[v] < b)
            {
                points.Add((_lon[v], _lat[v]));
            }
        }

        points.Add(PointAt(edge, b));

        if (reversed)
        {
            points.Reverse();
        }

        return points;
    }

    /// <summary>The part of an edge's shape between two fractions, in the local metric frame.</summary>
    internal List<(double X, double Y)> LocalShape(int edge, double fromFraction, double toFraction)
    {
        List<(double X, double Y)> local = [];

        foreach ((double plon, double plat) in Shape(edge, fromFraction, toFraction))
        {
            local.Add(ToLocal(plon, plat));
        }

        return local;
    }

    /// <summary>A position in the local metric frame.</summary>
    public (double X, double Y) ToLocal(double lon, double lat) =>
        ((lon - _lon0) * Degree * EarthRadius * _cos0, (lat - _lat0) * Degree * EarthRadius);

    /// <summary>A position of the local metric frame in longitude and latitude.</summary>
    public (double Lon, double Lat) FromLocal(double x, double y) =>
        (_lon0 + (x / (Degree * EarthRadius * _cos0)), _lat0 + (y / (Degree * EarthRadius)));

    /// <summary>Great-circle distance in metres.</summary>
    public static double Haversine(double lon1, double lat1, double lon2, double lat2)
    {
        double dLat = (lat2 - lat1) * Degree, dLon = (lon2 - lon1) * Degree;
        double h = (Math.Sin(dLat / 2) * Math.Sin(dLat / 2))
            + (Math.Cos(lat1 * Degree) * Math.Cos(lat2 * Degree) * Math.Sin(dLon / 2) * Math.Sin(dLon / 2));
        return 2 * EarthRadius * Math.Asin(Math.Min(1, Math.Sqrt(h)));
    }

    /// <summary>Reads a one-way code — ADR-322 §5.1 (INFERRED b).</summary>
    /// <param name="value">The field's value, any type.</param>
    /// <param name="known">Whether the value was one of the codes (an empty value is known: both ways).</param>
    /// <returns>The rule; anything unknown is both ways.</returns>
    public static EdgeTravel OneWay(object? value, out bool known)
    {
        string text = value switch
        {
            null => string.Empty,
            string s => s,
            IFormattable f => f.ToString(null, CultureInfo.InvariantCulture),
            _ => value.ToString() ?? string.Empty,
        };

        known = true;

        switch (text.Trim().ToUpperInvariant())
        {
            case "" or "B" or "NO" or "0" or "FALSE":
                return EdgeTravel.Both;
            case "FT" or "YES" or "1" or "TRUE":
                return EdgeTravel.FromTo;
            case "TF" or "-1":
                return EdgeTravel.ToFrom;
            case "N":
                return EdgeTravel.Closed;
            default:
                known = false;
                return EdgeTravel.Both;
        }
    }

    private (double Lon, double Lat) PointAt(int edge, double alongMeters)
    {
        int s = _shapeStart[edge], end = _shapeStart[edge + 1];

        if (alongMeters <= 0)
        {
            return (_lon[s], _lat[s]);
        }

        for (int v = s; v < end - 1; v++)
        {
            if (alongMeters <= _along[v + 1])
            {
                double span = _along[v + 1] - _along[v];
                double t = span > 0 ? (alongMeters - _along[v]) / span : 0;
                return (_lon[v] + ((_lon[v + 1] - _lon[v]) * t), _lat[v] + ((_lat[v + 1] - _lat[v]) * t));
            }
        }

        return (_lon[end - 1], _lat[end - 1]);
    }

    private (int[] Start, int[] Entries) Adjacency(int nodes, bool outgoing)
    {
        int[] count = new int[nodes + 1];

        for (int e = 0; e < _from.Length; e++)
        {
            // Along the edge: leaves From, arrives at To. Against: leaves To, arrives at From.
            if (_forward[e])
            {
                count[outgoing ? _from[e] : _to[e]]++;
            }

            if (_backward[e])
            {
                count[outgoing ? _to[e] : _from[e]]++;
            }
        }

        int[] start = new int[nodes + 1];

        for (int n = 0; n < nodes; n++)
        {
            start[n + 1] = start[n] + count[n];
        }

        int[] fill = (int[])start.Clone();
        int[] entries = new int[start[nodes]];

        for (int e = 0; e < _from.Length; e++)
        {
            if (_forward[e])
            {
                entries[fill[outgoing ? _from[e] : _to[e]]++] = e * 2;
            }

            if (_backward[e])
            {
                entries[fill[outgoing ? _to[e] : _from[e]]++] = (e * 2) + 1;
            }
        }

        return (start, entries);
    }

    private static long Key(int cx, int cy) => ((long)cx << 32) | (uint)cy;

    private static double SegmentDistance(double px, double py, double ax, double ay, double bx, double by, out double t)
    {
        double dx = bx - ax, dy = by - ay;
        double len2 = (dx * dx) + (dy * dy);
        t = len2 > 0 ? Math.Clamp((((px - ax) * dx) + ((py - ay) * dy)) / len2, 0, 1) : 0;
        double qx = ax + (t * dx) - px, qy = ay + (t * dy) - py;
        return Math.Sqrt((qx * qx) + (qy * qy));
    }
}
