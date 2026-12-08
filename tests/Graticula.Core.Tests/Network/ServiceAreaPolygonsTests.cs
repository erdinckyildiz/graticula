using System;
using System.Collections.Generic;
using System.Linq;
using Graticula.Network;
using Xunit;

namespace Graticula.Core.Tests.Network;

/// <summary>ADR-322 §5.5 and condition 2: service-area polygons against areas computed by hand, and the directions.</summary>
public sealed class ServiceAreaPolygonsTests
{
    [Fact]
    public void A_straight_street_reached_end_to_end_is_a_stadium()
    {
        // 1,000 m reached whole from its west end, buffered 100 m: 2·d·L + π·d² = 231,416 m².
        RoadNetwork network = RoadNetwork.Build([Streets.Line(1, 0, 0, 1000, 0)], new NetworkBuildOptions());
        NetworkSolver solver = new(network, NetworkCost.Meters);
        IReadOnlyList<ReachedPiece> reached = solver.Reach(Streets.Locate(network, 0, 0), 5000, reverse: false);

        IReadOnlyList<IReadOnlyList<IReadOnlyList<(double Lon, double Lat)>>> polygons =
            ServiceAreaPolygons.Build(network, reached, [5000], 100, split: true);

        IReadOnlyList<(double Lon, double Lat)> ring = Assert.Single(polygons[0]);
        double area = ServiceAreaPolygons.ClockwiseArea(network, ring);
        double expected = (2 * 100 * 1000) + (Math.PI * 100 * 100);

        // Clockwise (positive) and within 3 % — the grid's cell is 20 m.
        Assert.InRange(area, expected * 0.97, expected * 1.03);
        Assert.Equal(ring[0], ring[^1]);
    }

    [Fact]
    public void Breaks_split_into_rings_or_stay_disks()
    {
        // 300 m and 600 m along one 1,000 m street from its west end, buffered 50 m.
        RoadNetwork network = RoadNetwork.Build([Streets.Line(1, 0, 0, 1000, 0)], new NetworkBuildOptions());
        IReadOnlyList<ReachedPiece> reached = new NetworkSolver(network, NetworkCost.Meters).Reach(Streets.Locate(network, 0, 0), 600, false);

        var rings = ServiceAreaPolygons.Build(network, reached, [300, 600], 50, split: true);
        var disks = ServiceAreaPolygons.Build(network, reached, [300, 600], 50, split: false);

        double inner = rings[0].Sum(r => ServiceAreaPolygons.ClockwiseArea(network, r));
        double outer = rings[1].Sum(r => ServiceAreaPolygons.ClockwiseArea(network, r));
        double whole = disks[1].Sum(r => ServiceAreaPolygons.ClockwiseArea(network, r));

        // Disk of 600: 2·50·600 + π·50² ≈ 67,854. The two rings partition it.
        Assert.InRange(whole, 67_854 * 0.95, 67_854 * 1.05);
        Assert.Equal(whole, inner + outer, 0);
        Assert.Equal(disks[0].Sum(r => ServiceAreaPolygons.ClockwiseArea(network, r)), inner, 0);
    }

    [Fact]
    public void A_ring_road_around_an_unreached_block_leaves_a_hole_wound_the_other_way()
    {
        // A 1 km square of streets, buffered 100 m: the middle 800 m square is a hole.
        RoadNetwork network = RoadNetwork.Build(
            [Streets.Line(1, 0, 0, 1000, 0), Streets.Line(2, 1000, 0, 1000, 1000), Streets.Line(3, 1000, 1000, 0, 1000), Streets.Line(4, 0, 1000, 0, 0)],
            new NetworkBuildOptions());
        IReadOnlyList<ReachedPiece> reached = new NetworkSolver(network, NetworkCost.Meters).Reach(Streets.Locate(network, 0, 0), 10_000, false);

        var polygons = ServiceAreaPolygons.Build(network, reached, [10_000], 100, split: true);

        Assert.Equal(2, polygons[0].Count);
        double[] areas = [.. polygons[0].Select(r => ServiceAreaPolygons.ClockwiseArea(network, r)).OrderBy(a => a)];
        Assert.True(areas[0] < 0, "the hole is counter-clockwise");
        Assert.True(areas[1] > 0, "the outer ring is clockwise");
        Assert.InRange(-areas[0], 800 * 800 * 0.97, 800 * 800 * 1.03);
    }

    [Fact]
    public void Nothing_reached_is_an_empty_polygon()
    {
        RoadNetwork network = RoadNetwork.Build([Streets.Line(1, 0, 0, 1000, 0)], new NetworkBuildOptions());

        var polygons = ServiceAreaPolygons.Build(network, [], [5, 10], 100, split: true);

        Assert.All(polygons, Assert.Empty);
    }

    [Fact]
    public void Directions_name_the_turn_between_two_streets()
    {
        // East along Atatürk Caddesi, then north on Gazi Sokak: a left turn.
        RoadNetwork network = RoadNetwork.Build(
            [Streets.Line(1, 0, 0, 500, 0, name: "Atatürk Caddesi"), Streets.Line(2, 500, 0, 500, 400, name: "Gazi Sokak"),
             Streets.Line(3, 500, 0, 500, -400, name: "Bahar Sokak")],
            new NetworkBuildOptions(DefaultSpeedKmh: 30, TimeMapped: true));
        NetworkSolver solver = new(network, NetworkCost.Minutes);
        NetworkPath path = solver.Route(Streets.Locate(network, 100, 0), Streets.Locate(network, 500, 300))!;

        IReadOnlyList<NetworkManeuver> english = NetworkDirections.Build(network, path, "Depot", "Clinic", "en");
        IReadOnlyList<NetworkManeuver> turkish = NetworkDirections.Build(network, path, "Depo", "Klinik", "tr");

        Assert.Equal(["esriDMTDepart", "esriDMTStraight", "esriDMTTurnLeft", "esriDMTStop"], english.Select(m => m.Type));
        Assert.Equal("Start at Depot", english[0].Text);
        Assert.Equal("Go east on Atatürk Caddesi", english[1].Text);
        Assert.Equal("Turn left on Gazi Sokak", english[2].Text);
        Assert.Equal("Finish at Clinic", english[3].Text);
        Assert.Equal(400, english[1].LengthMeters, 0);
        Assert.Equal(300, english[2].LengthMeters, 0);
        Assert.Equal(0.6, english[2].Minutes, 3);
        Assert.Equal("Sola dönün: Gazi Sokak", turkish[2].Text);
        Assert.Equal("Atatürk Caddesi üzerinde doğu yönünde ilerleyin", turkish[1].Text);
    }

    [Fact]
    public void A_stop_on_a_junction_does_not_announce_the_street_it_snapped_to()
    {
        // The finish is the junction itself, snapped to the end of Gazi Sokak: the path ends with a piece of no length on
        // a street the route never drives. Seen on the fixture as "Turn left on Column 2", 0.0000000008 km long.
        RoadNetwork network = RoadNetwork.Build(
            [Streets.Line(1, 0, 0, 500, 0, name: "Atatürk Caddesi"), Streets.Line(2, 500, 0, 500, 400, name: "Gazi Sokak")],
            new NetworkBuildOptions(DefaultSpeedKmh: 30, TimeMapped: true));
        NetworkPath path = new(0.8, [new PathPiece(0, 0.2, 1), new PathPiece(1, 0, 1e-15)]);

        IReadOnlyList<NetworkManeuver> steps = NetworkDirections.Build(network, path, "Depot", "Corner", "en");

        Assert.Equal(["esriDMTDepart", "esriDMTStraight", "esriDMTStop"], steps.Select(m => m.Type));
        Assert.Equal(400, steps[1].LengthMeters, 0);
    }

    [Theory]
    [InlineData(10, "esriDMTStraight")]
    [InlineData(30, "esriDMTBearRight")]
    [InlineData(-30, "esriDMTBearLeft")]
    [InlineData(90, "esriDMTTurnRight")]
    [InlineData(150, "esriDMTSharpRight")]
    [InlineData(-150, "esriDMTSharpLeft")]
    [InlineData(178, "esriDMTUTurn")]
    public void The_bearing_change_names_the_manoeuvre(double change, string type)
    {
        Assert.Equal(type, NetworkDirections.Turn(change, "X", tr: false).Type);
    }
}
