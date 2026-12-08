using System;
using System.Collections.Generic;
using System.Linq;
using Graticula.Network;
using Xunit;

namespace Graticula.Core.Tests.Network;

/// <summary>ADR-322 condition 2: the solver, by hand-computed answers.</summary>
public sealed class NetworkSolverTests
{
    // A 3 × 3 grid, 100 m apart: junctions (0..2, 0..2) × 100 m.
    private static RoadNetwork Grid3(Func<long, EdgeTravel>? travel = null, Func<long, double?>? speed = null, bool time = false) =>
        RoadNetwork.Build(Streets.Grid(3, 100, travel, speed), new NetworkBuildOptions(DefaultSpeedKmh: 36, TimeMapped: time));

    [Fact]
    public void The_shortest_path_across_a_grid_is_its_manhattan_length()
    {
        RoadNetwork network = Grid3();
        NetworkSolver solver = new(network, NetworkCost.Meters);

        NetworkPath? path = solver.Route(Streets.Locate(network, 0, 0), Streets.Locate(network, 200, 200));

        Assert.NotNull(path);
        Assert.Equal(400, path.Cost, 0);
    }

    [Fact]
    public void A_location_mid_edge_starts_from_its_fraction_and_a_same_edge_route_goes_straight_along_it()
    {
        RoadNetwork network = Grid3();
        NetworkSolver solver = new(network, NetworkCost.Meters);

        NetworkPath? across = solver.Route(Streets.Locate(network, 50, 0), Streets.Locate(network, 200, 150));
        NetworkPath? along = solver.Route(Streets.Locate(network, 20, 0), Streets.Locate(network, 80, 0));

        Assert.Equal(150 + 150, across!.Cost, 0);
        Assert.Equal(60, along!.Cost, 1);
        Assert.Single(along.Pieces);
    }

    [Fact]
    public void A_one_way_street_is_travelled_only_its_way()
    {
        // Every edge of the bottom row runs west only (TF on a line digitised eastward).
        HashSet<long> bottom = [.. Streets.Grid(3, 100).Where(s => s.Name == "Row 0").Select(s => s.SourceOid)];
        RoadNetwork network = Grid3(oid => bottom.Contains(oid) ? EdgeTravel.ToFrom : EdgeTravel.Both);
        NetworkSolver solver = new(network, NetworkCost.Meters);

        NetworkPath? east = solver.Route(Streets.Locate(network, 0, 0), Streets.Locate(network, 200, 0));
        NetworkPath? west = solver.Route(Streets.Locate(network, 200, 0), Streets.Locate(network, 0, 0));

        // East must leave the bottom row: up, across, down.
        Assert.Equal(400, east!.Cost, 0);
        Assert.Equal(200, west!.Cost, 0);
    }

    [Fact]
    public void A_closed_street_is_not_travelled_at_all()
    {
        RoadNetwork network = RoadNetwork.Build(
            [Streets.Line(1, 0, 0, 100, 0, EdgeTravel.Closed), Streets.Line(2, 100, 0, 200, 0)], new NetworkBuildOptions());
        NetworkSolver solver = new(network, NetworkCost.Meters);

        Assert.Null(solver.Route(Streets.Locate(network, 150, 0), Streets.Locate(network, 50, 0)));
    }

    [Fact]
    public void Under_time_a_faster_detour_beats_a_shorter_slow_street()
    {
        // The direct bottom row is 10 km/h; everything else 36 km/h (600 m/min).
        HashSet<long> bottom = [.. Streets.Grid(3, 100).Where(s => s.Name == "Row 0").Select(s => s.SourceOid)];
        RoadNetwork network = Grid3(speed: oid => bottom.Contains(oid) ? 10 : 36, time: true);

        NetworkPath? byTime = new NetworkSolver(network, NetworkCost.Minutes).Route(Streets.Locate(network, 0, 0), Streets.Locate(network, 200, 0));
        NetworkPath? byLength = new NetworkSolver(network, NetworkCost.Meters).Route(Streets.Locate(network, 0, 0), Streets.Locate(network, 200, 0));

        // 400 m at 600 m/min = 0.6667 min, against 200 m at 166.7 m/min = 1.2 min.
        Assert.Equal(400 / 600.0, byTime!.Cost, 3);
        Assert.Equal(200, byLength!.Cost, 0);
        Assert.Equal(400, new NetworkSolver(network, NetworkCost.Minutes).Measure(byTime, NetworkCost.Meters), 0);
    }

    [Fact]
    public void A_star_agrees_with_Dijkstra_on_random_pairs()
    {
        Random random = new(322);
        List<NetworkSegment> segments = Streets.Grid(20, 150,
            oid => (oid % 7) switch { 0 => EdgeTravel.FromTo, 3 => EdgeTravel.ToFrom, _ => EdgeTravel.Both },
            oid => 20 + (oid * 37 % 70));
        RoadNetwork network = RoadNetwork.Build(segments, new NetworkBuildOptions(TimeMapped: true));

        foreach (NetworkCost cost in new[] { NetworkCost.Meters, NetworkCost.Minutes })
        {
            NetworkSolver solver = new(network, cost);

            for (int i = 0; i < 60; i++)
            {
                NetworkLocation a = Streets.Locate(network, random.NextDouble() * 2850, random.NextDouble() * 2850);
                NetworkLocation b = Streets.Locate(network, random.NextDouble() * 2850, random.NextDouble() * 2850);
                NetworkPath? guided = solver.Route(a, b, aStar: true);
                NetworkPath? plain = solver.Route(a, b, aStar: false);

                Assert.Equal(plain is null, guided is null);

                if (plain is not null)
                {
                    Assert.Equal(plain.Cost, guided!.Cost, 9);
                }
            }
        }
    }

    [Fact]
    public void A_path_s_pieces_add_up_to_its_cost()
    {
        RoadNetwork network = RoadNetwork.Build(Streets.Grid(6, 120), new NetworkBuildOptions());
        NetworkSolver solver = new(network, NetworkCost.Meters);

        NetworkPath path = solver.Route(Streets.Locate(network, 30, 10), Streets.Locate(network, 590, 470))!;

        Assert.Equal(path.Cost, solver.Measure(path, NetworkCost.Meters), 6);

        // Consecutive pieces meet at a junction.
        for (int i = 0; i + 1 < path.Pieces.Count; i++)
        {
            (double Lon, double Lat) end = network.Shape(path.Pieces[i].Edge, path.Pieces[i].FromFraction, path.Pieces[i].ToFraction)[^1];
            (double Lon, double Lat) start = network.Shape(path.Pieces[i + 1].Edge, path.Pieces[i + 1].FromFraction, path.Pieces[i + 1].ToFraction)[0];
            Assert.True(RoadNetwork.Haversine(end.Lon, end.Lat, start.Lon, start.Lat) < 0.01);
        }
    }

    [Fact]
    public void A_restriction_barrier_blocks_and_an_added_cost_barrier_adds()
    {
        RoadNetwork network = Grid3();
        NetworkLocation from = Streets.Locate(network, 0, 0), to = Streets.Locate(network, 200, 0);
        NetworkLocation middle = Streets.Locate(network, 150, 0);

        NetworkPath? blocked = new NetworkSolver(network, NetworkCost.Meters, [new NetworkBarrier(middle, true)]).Route(from, to);
        NetworkPath? costly = new NetworkSolver(network, NetworkCost.Meters, [new NetworkBarrier(middle, false, 50)]).Route(from, to);
        NetworkPath? dearer = new NetworkSolver(network, NetworkCost.Meters, [new NetworkBarrier(middle, false, 500)]).Route(from, to);

        Assert.Equal(400, blocked!.Cost, 0);
        Assert.Equal(250, costly!.Cost, 0);
        Assert.Equal(400, dearer!.Cost, 0);
    }

    [Fact]
    public void Closest_facility_ranks_by_cost_honours_the_count_and_the_cutoff()
    {
        RoadNetwork network = RoadNetwork.Build(Streets.Grid(5, 100), new NetworkBuildOptions());
        NetworkSolver solver = new(network, NetworkCost.Meters);
        NetworkLocation incident = Streets.Locate(network, 0, 0);
        NetworkLocation[] facilities =
        [
            Streets.Locate(network, 400, 400), // 800
            Streets.Locate(network, 100, 0),   // 100
            Streets.Locate(network, 200, 100), // 300
        ];

        IReadOnlyList<(int Target, NetworkPath Path)> two = solver.Closest(incident, facilities, 2, double.PositiveInfinity, reverse: false);
        IReadOnlyList<(int Target, NetworkPath Path)> cut = solver.Closest(incident, facilities, 3, 350, reverse: false);

        Assert.Equal([1, 2], two.Select(t => t.Target));
        Assert.Equal(100, two[0].Path.Cost, 0);
        Assert.Equal(300, two[1].Path.Cost, 0);
        Assert.Equal([1, 2], cut.Select(t => t.Target));
    }

    [Fact]
    public void Reversed_closest_facility_measures_the_way_toward_the_origin()
    {
        // One street, one way eastward: from 0 to 300 is 300 m; toward 0 from 300 is impossible.
        RoadNetwork network = RoadNetwork.Build(
            [Streets.Line(1, 0, 0, 300, 0, EdgeTravel.FromTo)], new NetworkBuildOptions());
        NetworkSolver solver = new(network, NetworkCost.Meters);
        NetworkLocation west = Streets.Locate(network, 0, 0), east = Streets.Locate(network, 300, 0);

        Assert.Single(solver.Closest(west, [east], 1, double.PositiveInfinity, reverse: false));
        Assert.Empty(solver.Closest(west, [east], 1, double.PositiveInfinity, reverse: true));
        Assert.Single(solver.Closest(east, [west], 1, double.PositiveInfinity, reverse: true));
    }

    [Fact]
    public void A_service_area_reaches_exactly_the_cutoff_along_each_street()
    {
        // A cross: four 1,000 m arms from the centre. A 300 m cutoff from the centre reaches 300 m of each.
        RoadNetwork network = RoadNetwork.Build(
            [
                Streets.Line(1, 0, 0, 1000, 0), Streets.Line(2, 0, 0, -1000, 0),
                Streets.Line(3, 0, 0, 0, 1000), Streets.Line(4, 0, 0, 0, -1000, EdgeTravel.ToFrom),
            ],
            new NetworkBuildOptions());
        NetworkSolver solver = new(network, NetworkCost.Meters);

        IReadOnlyList<ReachedPiece> outward = solver.Reach(Streets.Locate(network, 0, 0), 300, reverse: false);
        IReadOnlyList<ReachedPiece> inward = solver.Reach(Streets.Locate(network, 0, 0), 300, reverse: true);

        // The south arm runs toward the centre only: travel out of the centre cannot use it, travel in can.
        Assert.Equal(900, outward.Sum(p => Math.Abs(p.ToFraction - p.FromFraction) * network.Length(p.Edge)), 0);
        Assert.Equal(1200, inward.Sum(p => Math.Abs(p.ToFraction - p.FromFraction) * network.Length(p.Edge)), 0);
        Assert.All(outward, p => Assert.True(p.ToCost <= 300 + 1e-9));
    }

    [Fact]
    public void A_service_area_does_not_cross_a_restriction()
    {
        RoadNetwork network = RoadNetwork.Build([Streets.Line(1, 0, 0, 1000, 0)], new NetworkBuildOptions());
        NetworkSolver solver = new(network, NetworkCost.Meters, [new NetworkBarrier(Streets.Locate(network, 600, 0), true)]);

        IReadOnlyList<ReachedPiece> reached = solver.Reach(Streets.Locate(network, 500, 0), 400, reverse: false);

        // West 400 m (to 100), east 100 m (to the barrier at 600).
        Assert.Equal(500, reached.Sum(p => Math.Abs(p.ToFraction - p.FromFraction) * network.Length(p.Edge)), 0);
    }

    [Fact]
    public void Two_ends_reaching_into_one_street_meet_once()
    {
        // A loop: a 200 m street whose both ends are reached; with a cutoff of 1,000 the whole street counts once.
        RoadNetwork network = RoadNetwork.Build(
            [Streets.Line(1, 0, 0, 100, 0), Streets.Line(2, 100, 0, 100, 100), Streets.Line(3, 100, 100, 0, 100), Streets.Line(4, 0, 100, 0, 0)],
            new NetworkBuildOptions());

        IReadOnlyList<ReachedPiece> reached = new NetworkSolver(network, NetworkCost.Meters).Reach(Streets.Locate(network, 0, 0), 1000, false);

        Assert.Equal(400, reached.Sum(p => Math.Abs(p.ToFraction - p.FromFraction) * network.Length(p.Edge)), 0);
    }
}
