using System;
using System.Collections.Generic;
using System.Linq;
using Graticula.Geometries;
using Graticula.Parcels;
using Xunit;

namespace Graticula.Core.Tests.Parcels;

/// <summary>The rules of a fabric, what is dirty, and an adjustment written and applied.</summary>
public sealed class ParcelTopologyTests
{
    private const int Records = 1, Points = 2, Connections = 3, Lots = 10, LotLines = 11, Adjusted = 20, Measured = 21, Vectors = 22;

    private readonly ParcelSheet _sheet = new(new ParcelDefinition
    {
        RecordsLayerId = Records, PointsLayerId = Points, ConnectionsLayerId = Connections, AdjustmentPointsLayerId = Adjusted, AdjustmentLinesLayerId = Measured,
        AdjustmentVectorsLayerId = Vectors, Types = [new("Lot", Lots, LotLines)],
    });

    private readonly ParcelEditor _edit;
    private readonly Guid _record;
    private long _next = 1;

    public ParcelTopologyTests()
    {
        _edit = new ParcelEditor(_sheet);
        _record = Put(Records, null).Id;
    }

    private ParcelRow Put(int layer, Graticula.Geometries.Geometry? shape, params (string Field, object? Value)[] values) =>
        _sheet.Put(new ParcelRow(layer, _next++, Guid.NewGuid(), shape, values.Select(v => KeyValuePair.Create(v.Field, v.Value))));

    private static MultiPolygon Shape(params double[] xy) => new([new Polygon(new LinearRing(XySequence.Wrap(xy)))]);

    private ParcelRow Line(params double[] xy) => Put(LotLines, new MultiLineString([new LineString(XySequence.Wrap(xy))]), (ParcelField.CreatedByRecord, _record),
        (ParcelField.Direction, ParcelMeasures.Bearing(xy[^2] - xy[0], xy[^1] - xy[1])), (ParcelField.Distance, Math.Sqrt(Math.Pow(xy[^2] - xy[0], 2) + Math.Pow(xy[^1] - xy[1], 2))));

    private Dictionary<ParcelRule, int> Faults(IReadOnlySet<(int, Guid)>? tested = null) => ParcelTopology.Check(_sheet, tested).GroupBy(f => f.Rule).ToDictionary(g => g.Key, g => g.Count());

    private ParcelSnapshot Snapshot()
    {
        ParcelSnapshot now = new();

        foreach (ParcelRow row in _sheet.All.Where(r => !r.IsGone))
        {
            now.Put(row);
        }

        return ParcelSnapshot.Read(now.Write());
    }

    [Fact]
    public void A_fabric_that_was_built_breaks_no_rule_and_one_that_was_not_breaks_three()
    {
        ParcelRow lot = Put(Lots, Shape(0, 0, 0, 30, 50, 30, 50, 0, 0, 0), (ParcelField.CreatedByRecord, _record), (ParcelField.IsSeed, 0));
        Assert.Equal(new() { [ParcelRule.AreaBoundaryCoveredByLine] = 1 }, Faults());
        _edit.Build(_record);
        Assert.Empty(Faults());

        ParcelRow loose = Line(50, 0, 80, 0);
        Dictionary<ParcelRule, int> all = Faults();
        Assert.Equal(new() { [ParcelRule.LineCoveredByAreaBoundary] = 1, [ParcelRule.LineEndpointCoveredByPoint] = 1, [ParcelRule.LineNoDangles] = 1 }, all);
        Assert.Empty(Faults(new HashSet<(int, Guid)> { (Lots, lot.Id) }));

        // A historic feature is asked nothing.
        loose[ParcelField.RetiredByRecord] = _record;
        Assert.Empty(Faults());
    }

    [Fact]
    public void A_line_over_itself_and_two_points_in_one_place_are_faults()
    {
        Line(0, 0, 40, 0, 40, 10, 20, 10, 20, -10);
        Put(Points, new Point(0, 0));
        Put(Points, new Point(0.0005, 0));
        Dictionary<ParcelRule, int> all = Faults();
        Assert.Equal((1, 2), (all[ParcelRule.LineNoSelfIntersect], all[ParcelRule.PointDisjoint]));
        Assert.False(all.ContainsKey(ParcelRule.LineNoSelfOverlap));
        Line(0, 100, 10, 100, 5, 100);
        Assert.Equal(1, Faults()[ParcelRule.LineNoSelfOverlap]);
    }

    [Fact]
    public void Parcels_that_cover_the_same_ground_are_a_fault_of_the_smaller_one()
    {
        ParcelRow big = Put(Lots, Shape(0, 0, 0, 30, 50, 30, 50, 0, 0, 0)), beside = Put(Lots, Shape(50, 0, 50, 30, 80, 30, 80, 0, 50, 0));
        Assert.False(Faults().ContainsKey(ParcelRule.AreaNoOverlap));

        // One inside another, one half over two, and one there twice.
        ParcelRow inside = Put(Lots, Shape(10, 10, 10, 20, 20, 20, 20, 10, 10, 10)), over = Put(Lots, Shape(45, 5, 45, 15, 55, 15, 55, 5, 45, 5));
        ParcelRow twin = Put(Lots, Shape(200, 0, 200, 10, 210, 10, 210, 0, 200, 0)), other = Put(Lots, Shape(200, 0, 200, 10, 210, 10, 210, 0, 200, 0));
        ParcelFault[] all = [.. ParcelTopology.Check(_sheet, null).Where(f => f.Rule == ParcelRule.AreaNoOverlap)];
        Assert.Equal(4, all.Length);
        ParcelFault Of(ParcelRow row, ParcelRow with) => Assert.Single(all, f => f.Row == row && f.With == with);
        Assert.Equal((10d, 10d, 20d, 20d), ParcelMeasures.Box(Of(inside, big).Shape));
        Assert.Equal((45d, 5d, 50d, 15d), ParcelMeasures.Box(Of(over, big).Shape));
        Assert.Equal((50d, 5d, 55d, 15d), ParcelMeasures.Box(Of(over, beside).Shape));
        Assert.Single(all, f => (f.Row, f.With) == (twin, other) || (f.Row, f.With) == (other, twin));

        // Only of what is asked about; a historic parcel and a seed cover nothing.
        Assert.Equal(2, Faults(new HashSet<(int, Guid)> { (Lots, over.Id), (Lots, big.Id) })[ParcelRule.AreaNoOverlap]);
        inside[ParcelField.RetiredByRecord] = _record;
        over[ParcelField.IsSeed] = 1;
        Assert.Equal(1, Faults()[ParcelRule.AreaNoOverlap]);
    }

    [Fact]
    public void What_changed_since_it_was_validated_is_dirty_and_undone_it_is_not()
    {
        ParcelRow line = Line(0, 0, 10, 0), other = Line(0, 0, 0, 10);
        ParcelSnapshot was = Snapshot();
        Graticula.Geometries.Geometry before = line.Shape!;
        line.Shape = new MultiLineString([new LineString(XySequence.Wrap([0, 0, 20, 0]))]);
        ParcelSheet.Remove(other);
        ParcelSnapshot now = Snapshot();
        IReadOnlyList<ParcelDirty> dirty = was.Changed(now);
        Assert.Equal(2, dirty.Count);
        Assert.Equal((10, 20), (dirty.Single(d => d.Id == line.Id).Before!.Value.XMax, dirty.Single(d => d.Id == line.Id).After!.Value.XMax));
        Assert.Null(dirty.Single(d => d.Id == other.Id).After);
        Assert.Equal(other.Id, Assert.Single(was.With(now, dirty.Where(d => d.Id == line.Id)).Changed(now)).Id);
        Assert.Equal(2, was.Known(now, now).Count);
        line.Shape = before;
        Assert.Single(was.Changed(Snapshot()));
    }

    [Fact]
    public void An_adjustment_to_control_is_written_and_applied()
    {
        ParcelRow lot = Put(Lots, Shape(0, 0, 0, 30, 50, 30, 50, 0, 0, 0), (ParcelField.CreatedByRecord, _record), (ParcelField.IsSeed, 0));

        foreach (double[] side in (double[][])[[0, 0, 0, 30], [0, 30, 50, 30], [50, 30, 50, 0], [50, 0, 0, 0]])
        {
            Line(side);
        }

        _edit.Build(_record);
        ParcelRow At(double x, double y) => _sheet.Of(Points).Single(p => p.Shape is Point q && Math.Abs(q.X - x) < 0.01 && Math.Abs(q.Y - y) < 0.01);
        ParcelRef[] asked = [new(Lots, lot.Id)];
        Assert.Contains("two points", Assert.Throws<ParcelException>(() => _edit.Survey(asked, false)).Message);
        (ParcelRow a, ParcelRow b, ParcelRow c) = (At(0, 0), At(0, 30), At(50, 30));

        // The control says that the lot lies a metre to the east.
        foreach ((ParcelRow p, double x, double y) in ((ParcelRow, double, double)[])[(a, 1, 0), (b, 1, 30)])
        {
            (p[ParcelField.AdjustmentConstraint], p[ParcelField.X], p[ParcelField.Y]) = (ParcelEditor.Fixed, x, y);
        }

        ParcelSurvey free = _edit.Survey(asked, true);
        Assert.Equal((4, 4), (free.Points.Count, free.Lines.Count));
        _edit.Analyze(free, [.. free.Points.Select(_ => ParcelGround.Flat)], 0.05);
        Assert.Contains("consistency check", Assert.Throws<ParcelException>(() => _edit.Apply(0.05, true)).Message);

        ParcelSurvey survey = _edit.Survey(asked, false);
        ParcelNetwork network = _edit.Analyze(survey, [.. survey.Points.Select(_ => ParcelGround.Flat)], 0.0001);
        Assert.InRange(network.Sigma!.Value, 0, 0.01);
        Assert.Equal((4, 4), (_sheet.Of(Adjusted).Count(), _sheet.Of(Vectors).Count()));
        Assert.Equal(12, _sheet.Of(Measured).Count());
        Assert.Equal(["CCC", "CCC", "FFC", "FFC"], _sheet.Of(Adjusted).Select(p => (string)p["Constrained"]!).Order());

        Assert.Equal(new ParcelApplied(4, 0, 0), _edit.Apply(0.05, true));
        Assert.InRange(((Point)c.Shape!).X, 50.999, 51.001);
        Assert.Equal((1d, 0d), (((Point)a.Shape!).X, ((Point)a.Shape!).Y));
        Assert.True(c.Number(ParcelField.XyUncertainty) > 0);
        Assert.Equal(1, ParcelMeasures.Box(lot.Shape)!.Value.XMin, 6);
        Assert.Empty(Faults());
        Assert.Equal(new ParcelApplied(0, 4, 0), _edit.Apply(0.05, true));
    }

    [Fact]
    public void A_line_drawn_with_bends_keeps_them_when_its_ends_move()
    {
        ParcelRow bank = Line(0, 0, 10, 3, 20, -2, 30, 0);
        ParcelRow a = Put(Points, new Point(0, 0)), b = Put(Points, new Point(0, 5));
        Put(Points, new Point(30, 0));
        _edit.MergePoints([a.Id, b.Id], a.Id, b.Id, false);
        (double X, double Y)[] at = ParcelMeasures.Places(ParcelMeasures.Run(bank.Shape)!.Value);
        Assert.Equal((0d, 5d), at[0]);
        Assert.Equal((30d, 0d), at[3]);
        Assert.Equal(10 + (3 * 5 / 30.0), at[1].X, 9);
        Assert.Equal(5 + 3 - (10 * 5 / 30.0), at[1].Y, 9);
    }
}
