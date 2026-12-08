using System.Diagnostics;
using Graticula.Network;

// A perturbed grid of streets around Ankara: n x n junctions 100 m apart, each street with three interior vertices,
// 10 % one-way, speeds 30-90 km/h, named by row and column. n = 224 gives 99,904 segments.
int n = args.Length > 0 ? int.Parse(args[0]) : 224;
Random random = new(322);
const double lon0 = 32.85, lat0 = 39.92, deg = Math.PI / 180, r = 6_371_008.8;
double cos0 = Math.Cos(lat0 * deg);
(double, double) At(double x, double y) => (lon0 + x / (deg * r * cos0), lat0 + y / (deg * r));
double J(int i) => i * 100.0;
double Jitter() => (random.NextDouble() - 0.5) * 30;

List<NetworkSegment> segments = new();
long oid = 1;
for (int i = 0; i < n; i++)
for (int j = 0; j < n; j++)
{
    foreach ((int di, int dj, string name) in new[] { (1, 0, $"Row {j}"), (0, 1, $"Column {i}") })
    {
        if (i + di >= n || j + dj >= n) continue;
        var shape = new List<(double, double)> { At(J(i), J(j)) };
        for (int k = 1; k <= 3; k++)
            shape.Add(At(J(i) + di * 25 * k + (dj == 1 ? Jitter() : 0), J(j) + dj * 25 * k + (di == 1 ? Jitter() : 0)));
        shape.Add(At(J(i + di), J(j + dj)));
        double p = random.NextDouble();
        EdgeTravel travel = p < 0.05 ? EdgeTravel.FromTo : p < 0.10 ? EdgeTravel.ToFrom : EdgeTravel.Both;
        segments.Add(new NetworkSegment(shape, oid++, travel, SpeedKmh: 30 + random.Next(0, 61), Name: name));
    }
}

long before = GC.GetTotalMemory(true);
Stopwatch watch = Stopwatch.StartNew();
RoadNetwork network = RoadNetwork.Build(segments, new NetworkBuildOptions(1, 50, true));
double buildMs = watch.Elapsed.TotalMilliseconds;
long after = GC.GetTotalMemory(true);
GC.KeepAlive(segments);
Console.WriteLine($"segments {segments.Count:N0} edges {network.EdgeCount:N0} junctions {network.JunctionCount:N0} parts {network.Report.Parts}");
Console.WriteLine($"build {buildMs:N0} ms; graph memory {(after - before) / 1048576.0:N1} MB");

NetworkLocation Random1()
{
    while (true)
    {
        (double lon, double lat) = At(random.NextDouble() * J(n - 1), random.NextDouble() * J(n - 1));
        if (network.Locate(lon, lat, 5000) is { } l) return l;
    }
}

foreach (NetworkCost cost in new[] { NetworkCost.Minutes, NetworkCost.Meters })
{
    NetworkSolver solver = new(network, cost);
    foreach (bool aStar in new[] { true, false })
    {
        List<double> times = new();
        for (int k = 0; k < 100; k++)
        {
            NetworkLocation a = Random1(), b = Random1();
            watch.Restart();
            NetworkPath? path = solver.Route(a, b, aStar);
            times.Add(watch.Elapsed.TotalMilliseconds);
            if (path is not null && k == 0) _ = NetworkDirections.Build(network, path, "A", "B", "en");
        }
        times.Sort();
        Console.WriteLine($"route {cost} {(aStar ? "A*" : "Dijkstra")}: median {times[50]:N1} ms p95 {times[95]:N1} ms max {times[^1]:N1} ms");
    }
}

{
    NetworkSolver solver = new(network, NetworkCost.Minutes);
    List<double> reach = new(), poly = new();
    for (int k = 0; k < 20; k++)
    {
        NetworkLocation f = Random1();
        watch.Restart();
        var pieces = solver.Reach(f, 10, false);
        reach.Add(watch.Elapsed.TotalMilliseconds);
        watch.Restart();
        var polygons = ServiceAreaPolygons.Build(network, pieces, new double[] { 5, 10 }, 100, true);
        poly.Add(watch.Elapsed.TotalMilliseconds);
        if (k == 0) Console.WriteLine($"service area 10 min: {pieces.Count:N0} pieces, rings {polygons[0].Count}+{polygons[1].Count}");
    }
    reach.Sort(); poly.Sort();
    Console.WriteLine($"service area 5,10 min: reach median {reach[10]:N1} ms max {reach[^1]:N1}; polygons median {poly[10]:N1} ms max {poly[^1]:N1}");

    NetworkLocation[] facilities = Enumerable.Range(0, 10).Select(_ => Random1()).ToArray();
    watch.Restart();
    for (int k = 0; k < 100; k++) solver.Closest(Random1(), facilities, 1, double.PositiveInfinity, false);
    Console.WriteLine($"closest facility, 100 incidents x 10 facilities, nearest 1: {watch.Elapsed.TotalMilliseconds:N0} ms total");
    watch.Restart();
    for (int k = 0; k < 100; k++) solver.Closest(Random1(), facilities, 3, double.PositiveInfinity, true);
    Console.WriteLine($"closest facility, reversed, nearest 3: {watch.Elapsed.TotalMilliseconds:N0} ms total");
}
