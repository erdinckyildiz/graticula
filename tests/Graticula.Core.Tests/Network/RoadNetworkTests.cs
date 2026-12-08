using System;
using System.Collections.Generic;
using System.Linq;
using Graticula.Network;
using Xunit;

namespace Graticula.Core.Tests.Network;

/// <summary>Builds small networks in metres around a point, for the network tests — ADR-322.</summary>
internal static class Streets
{
    public const double Lon0 = 32.85, Lat0 = 39.92;

    public static (double Lon, double Lat) At(double x, double y) =>
        (Lon0 + (x / (Math.PI / 180 * RoadNetwork.EarthRadius * Math.Cos(Lat0 * Math.PI / 180))),
         Lat0 + (y / (Math.PI / 180 * RoadNetwork.EarthRadius)));

    public static NetworkSegment Line(long oid, double x1, double y1, double x2, double y2,
        EdgeTravel travel = EdgeTravel.Both, double? speed = null, string? name = null) =>
        new([At(x1, y1), At(x2, y2)], oid, travel, SpeedKmh: speed, Name: name);

    /// <summary>A square grid of n × n junctions, spacing metres apart, both ways unless a rule says otherwise.</summary>
    public static List<NetworkSegment> Grid(int n, double spacing, Func<long, EdgeTravel>? travel = null, Func<long, double?>? speed = null)
    {
        List<NetworkSegment> segments = [];
        long oid = 1;

        for (int i = 0; i < n; i++)
        {
            for (int j = 0; j < n; j++)
            {
                if (i + 1 < n)
                {
                    segments.Add(Line(oid, i * spacing, j * spacing, (i + 1) * spacing, j * spacing,
                        travel?.Invoke(oid) ?? EdgeTravel.Both, speed?.Invoke(oid), $"Row {j}"));
                    oid++;
                }

                if (j + 1 < n)
                {
                    segments.Add(Line(oid, i * spacing, j * spacing, i * spacing, (j + 1) * spacing,
                        travel?.Invoke(oid) ?? EdgeTravel.Both, speed?.Invoke(oid), $"Column {i}"));
                    oid++;
                }
            }
        }

        return segments;
    }

    public static NetworkLocation Locate(RoadNetwork network, double x, double y) =>
        network.Locate(At(x, y).Lon, At(x, y).Lat, 5000) ?? throw new InvalidOperationException("not located");
}

/// <summary>ADR-322 condition 1: how a network is built from a line layer.</summary>
public sealed class RoadNetworkTests
{
    [Fact]
    public void Endpoints_within_the_tolerance_are_one_junction_and_farther_ones_are_not()
    {
        List<NetworkSegment> lines =
        [
            Streets.Line(1, 0, 0, 100, 0),
            Streets.Line(2, 100.4, 0, 200, 0),
        ];

        RoadNetwork joined = RoadNetwork.Build(lines, new NetworkBuildOptions(SnapToleranceMeters: 1));
        RoadNetwork apart = RoadNetwork.Build(lines, new NetworkBuildOptions(SnapToleranceMeters: 0.1));

        Assert.Equal(3, joined.JunctionCount);
        Assert.Equal(1, joined.Report.Parts);
        Assert.Equal(4, apart.JunctionCount);
        Assert.Equal(2, apart.Report.Parts);
    }

    [Fact]
    public void Lines_crossing_without_a_shared_endpoint_do_not_connect()
    {
        // A bridge over a street: drawn crossing, and it must not be a junction.
        RoadNetwork network = RoadNetwork.Build(
            [Streets.Line(1, -100, 0, 100, 0), Streets.Line(2, 0, -100, 0, 100)], new NetworkBuildOptions());

        Assert.Equal(4, network.JunctionCount);
        Assert.Equal(2, network.Report.Parts);
    }

    [Theory]
    [InlineData("FT", EdgeTravel.FromTo, true)]
    [InlineData("ft", EdgeTravel.FromTo, true)]
    [InlineData("TF", EdgeTravel.ToFrom, true)]
    [InlineData("N", EdgeTravel.Closed, true)]
    [InlineData("B", EdgeTravel.Both, true)]
    [InlineData("", EdgeTravel.Both, true)]
    [InlineData(null, EdgeTravel.Both, true)]
    [InlineData("yes", EdgeTravel.FromTo, true)]
    [InlineData("-1", EdgeTravel.ToFrom, true)]
    [InlineData("no", EdgeTravel.Both, true)]
    [InlineData("sideways", EdgeTravel.Both, false)]
    public void One_way_codes_are_read_as_ArcGIS_and_OpenStreetMap_write_them(string? value, EdgeTravel expected, bool known)
    {
        Assert.Equal(expected, RoadNetwork.OneWay(value, out bool wasKnown));
        Assert.Equal(known, wasKnown);
    }

    [Fact]
    public void A_numeric_one_way_code_is_read_too()
    {
        Assert.Equal(EdgeTravel.FromTo, RoadNetwork.OneWay(1, out _));
        Assert.Equal(EdgeTravel.ToFrom, RoadNetwork.OneWay(-1L, out _));
    }

    [Fact]
    public void A_line_with_one_distinct_vertex_is_skipped_and_counted()
    {
        RoadNetwork network = RoadNetwork.Build(
            [Streets.Line(1, 0, 0, 100, 0), new NetworkSegment([Streets.At(5, 5), Streets.At(5, 5)], 2)],
            new NetworkBuildOptions());

        Assert.Equal(1, network.EdgeCount);
        Assert.Equal(1, network.Report.SkippedNoShape);
    }

    [Fact]
    public void Length_is_geodesic_and_time_comes_from_speed_minutes_or_the_default()
    {
        RoadNetwork network = RoadNetwork.Build(
            [
                Streets.Line(1, 0, 0, 1000, 0, speed: 60),
                new NetworkSegment([Streets.At(1000, 0), Streets.At(2000, 0)], 2, Minutes: 3),
                Streets.Line(3, 2000, 0, 3000, 0),
            ],
            new NetworkBuildOptions(DefaultSpeedKmh: 30, TimeMapped: true));

        Assert.Equal(1000, network.Length(0), 0);
        Assert.Equal(1.0, network.Minutes(0), 3);
        Assert.Equal(3.0, network.Minutes(1), 6);
        Assert.Equal(2.0, network.Minutes(2), 3);
        Assert.Equal(0, network.Report.NoTime);
    }

    [Fact]
    public void Without_a_default_speed_a_row_with_no_time_is_not_travelled_by_time_and_is_counted()
    {
        RoadNetwork network = RoadNetwork.Build(
            [Streets.Line(1, 0, 0, 1000, 0, speed: 60), Streets.Line(2, 1000, 0, 2000, 0)],
            new NetworkBuildOptions(TimeMapped: true));

        Assert.Equal(1, network.Report.NoTime);
        Assert.True(double.IsNaN(network.Minutes(1)));
        Assert.True(double.IsPositiveInfinity(network.Cost(1, NetworkCost.Minutes)));
    }

    [Fact]
    public void A_location_is_placed_on_the_nearest_edge_at_its_fraction()
    {
        RoadNetwork network = RoadNetwork.Build([Streets.Line(1, 0, 0, 1000, 0), Streets.Line(2, 0, 500, 1000, 500)], new NetworkBuildOptions());

        NetworkLocation located = Streets.Locate(network, 250, 40);

        Assert.Equal(0, located.Edge);
        Assert.Equal(0.25, located.Fraction, 3);
        Assert.Equal(40, located.DistanceMeters, 0);
        Assert.Null(network.Locate(Streets.At(250, 9000).Lon, Streets.At(250, 9000).Lat, 5000));
    }
}
