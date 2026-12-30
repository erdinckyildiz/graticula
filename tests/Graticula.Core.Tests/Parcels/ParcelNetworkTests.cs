using System;
using System.Collections.Generic;
using System.Linq;
using Graticula.Parcels;
using Xunit;

namespace Graticula.Core.Tests.Parcels;

/// <summary>
/// The adjustment against ArcGIS Pro 3.7, which adjusted the same six points and ten lines in UTM zone 35N on 2026-12-28 with
/// <c>AnalyzeParcelsByLeastSquaresAdjustment</c>. Every expected number is what it wrote.
/// </summary>
public sealed class ParcelNetworkTests
{
    private const double X = 700_000, Y = 4_500_000;

    private static readonly (string Name, double X, double Y)[] Places = [("a", 0, 0), ("b", 3, 51), ("c", 41, 48), ("d", 38, -2), ("e", 80, 55), ("f", 84, 1)];

    /// <summary>The scale of a transverse Mercator at zone 35 near 40.6 degrees north, and its convergence.</summary>
    private static ParcelGround At(double x)
    {
        double off = (x - 500_000) / 0.9996;
        return new ParcelGround(29.3647, 40.627, 0.9996 * (1 + (off * off / 2 / (6_382_600.0 * 6_382_600.0))), off / 6_387_000 * Math.Tan(40.627 * Math.PI / 180) * 180 / Math.PI);
    }

    private static ParcelNetwork Network(bool free, double shift)
    {
        Guid first = Guid.NewGuid(), second = Guid.NewGuid();
        (string From, string To, Guid Record, double? Distance, double? Bearing)[] lines =
        [
            ("a", "b", first, 0.02, 0), ("b", "c", first, -0.01, 0.01), ("c", "d", first, 0, 0), ("d", "a", first, 0.03, -0.02), ("c", "e", second, 0.01, 0.7),
            ("e", "f", second, 0.9, 0.7), ("f", "d", second, -0.02, 0.7), ("d", "c", second, 0.02, 0.7), ("a", "f", second, null, 0.72), ("b", "e", second, 0.05, null),
        ];
        int At0(string name) => Array.FindIndex(Places, p => p.Name == name);
        ParcelCourse[] courses = [.. lines.Select((l, i) =>
        {
            (double dx, double dy) = (Places[At0(l.To)].X - Places[At0(l.From)].X, Places[At0(l.To)].Y - Places[At0(l.From)].Y);
            ParcelRow row = new(11, i + 1, Guid.NewGuid(), null, [KeyValuePair.Create(ParcelField.CreatedByRecord, (object?)l.Record)]);
            return new ParcelCourse(row, At0(l.From), At0(l.To), ParcelMeasures.Bearing(dx, dy) + l.Bearing, Math.Sqrt((dx * dx) + (dy * dy)) + l.Distance, i == 0 ? 20 : 30, i == 1 ? 0.05 : 0.15);
        })];
        return new ParcelNetwork([.. Places.Select(p => new ParcelStation(
            new ParcelRow(2, 1, Guid.NewGuid(), null, []), X + p.X + (p.Name == "a" ? 0.02 : p.Name == "f" ? shift : 0), Y + p.Y, p.Name == "a",
            p.Name == "b" ? 0.1 : p.Name == "f" ? 0.05 : null, At(X + p.X)))], courses, free);
    }

    private static ParcelObservation Of(ParcelNetwork n, ParcelMeasurement kind, string from, string to, string? back = null) => n.Observations.Single(o =>
        o.Kind == kind && Places[o.From].Name == from && Places[o.To].Name == to && (back is null ? o.Back is null : o.Back is { } b && Places[b].Name == back));

    private static void Point(ParcelNetwork n, int i, double x, double y, double east, double north, double major, double minor, double bearing, double uncertainty, double within)
    {
        ParcelStation s = n.Stations[i];
        Assert.InRange(s.Now.X - X - x, -within, within);
        Assert.InRange(s.Now.Y - Y - y, -within, within);
        Assert.InRange(s.East / east, 0.997, 1.003);
        Assert.InRange(s.North / north, 0.997, 1.003);
        Assert.InRange(s.Major / major, 0.997, 1.003);
        Assert.InRange(s.Minor / minor, 0.997, 1.003);
        Assert.InRange(s.Uncertainty / uncertainty, 0.997, 1.003);
        Assert.InRange(s.Bearing - bearing, -0.1, 0.1);
    }

    [Fact]
    public void A_consistency_check_finds_what_ArcGIS_finds()
    {
        ParcelNetwork n = Network(true, 0.3);
        n.Adjust(0.0001);
        Assert.Equal((18, 12, 6), (n.Measurements, n.Unknowns, n.Freedom));
        Assert.Equal(2.384, n.Sigma!.Value, 3);
        Point(n, 0, 0.04844, -0.15166, 4.7289, 5.7526, 15.2459, 9.9944, 149.51, 13.1861, 0.0002);
        Point(n, 4, 80.02191, 55.14153, 4.9391, 5.6221, 15.3529, 9.9947, 144.28, 13.2607, 0.0002);

        ParcelObservation wrong = Of(n, ParcelMeasurement.Distance, "e", "f");
        Assert.Equal(54.3693, wrong.Adjusted!.Value, 3);
        Assert.Equal(-0.6786, wrong.Correction!.Value, 3);
        Assert.Equal(-5.22, wrong.Normal!.Value, 1);
        Assert.Equal(-2.19, wrong.Student!.Value, 1);
        Assert.Equal(1.15, wrong.Reliability!.Value, 2);
        Assert.True(wrong.IsOutlier);

        ParcelObservation turn = Of(n, ParcelMeasurement.Direction, "f", "a", "d");
        Assert.Equal(42.4264, turn.Deviation, 3);
        Assert.Equal(23.8815, turn.AdjustedDeviation!.Value, 1);
        Assert.Equal(35.0667, turn.CorrectionDeviation!.Value, 1);
        Assert.Equal(-2.35, turn.Normal!.Value, 1);
        Assert.Equal(2.1, Of(n, ParcelMeasurement.Direction, "f", "e", "d").Normal!.Value, 1);
        Assert.Equal(3, n.Observations.Count(o => o.IsOutlier));
    }

    [Fact]
    public void An_adjustment_to_control_puts_the_points_where_ArcGIS_puts_them()
    {
        ParcelNetwork n = Network(false, 0.03);
        n.Adjust(0.05);
        Assert.Equal((22, 10, 12), (n.Measurements, n.Unknowns, n.Freedom));
        Assert.InRange(n.Sigma!.Value, 1.779, 1.789);

        // ArcGIS holds a known point tighter to the east than its accuracy says, by the cosine of its latitude; that is these millimetres.
        (double X, double Y)[] theirs = [(0.01946, -0.00091), (3.03292, 51.15238), (41.04865, 48.14371), (38.04129, -1.99414), (80.01365, 55.14286), (84.0344, 1.00812)];
        Assert.All(n.Stations.Zip(theirs), p => Assert.InRange(Math.Sqrt(Math.Pow(p.First.Now.X - X - p.Second.X, 2) + Math.Pow(p.First.Now.Y - Y - p.Second.Y, 2)), 0, 0.0055));
        Assert.Equal(0.01225, n.Stations[0].Uncertainty, 4);

        ParcelObservation north = n.Observations.Single(o => o.Kind == ParcelMeasurement.Latitude && o.From == 1);
        Assert.Equal(0.0032, north.Deviation, 4);
        Assert.Equal(0.0019, north.AdjustedDeviation!.Value, 4);
        Assert.Equal(0.0026, north.CorrectionDeviation!.Value, 4);
        Assert.Equal(1.92, north.Normal!.Value, 1);
        Assert.False(north.IsOutlier);
    }
}
