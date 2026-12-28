using System;
using System.Collections.Generic;
using System.Linq;
using Graticula.Geometries;
using Graticula.Parcels;
using Xunit;

namespace Graticula.Core.Tests.Parcels;

/// <summary>The operations of a parcel fabric. The sums of the first test are the ones ArcGIS Pro 3.7 wrote for the same lines.</summary>
public sealed class ParcelEditorTests
{
    private const int Records = 1, Points = 2, Connections = 3, Lots = 10, LotLines = 11, Roads = 12, RoadLines = 13, Units = 14, UnitLines = 15;
    private const int SquareMetre = 109404;

    private readonly ParcelSheet _sheet = new(new ParcelDefinition
    {
        RecordsLayerId = Records,
        PointsLayerId = Points,
        ConnectionsLayerId = Connections,
        Types = [new("Lot", Lots, LotLines), new("Road", Roads, RoadLines), new("Unit", Units, UnitLines, Strata: true)],
    });

    private readonly ParcelEditor _edit;
    private readonly Guid _first, _second;
    private long _next = 1;

    public ParcelEditorTests()
    {
        _edit = new ParcelEditor(_sheet);
        (_first, _second) = (Put(Records, null, (ParcelField.Name, "Plan 1")).Id, Put(Records, null, (ParcelField.Name, "Plan 2")).Id);
    }

    private ParcelRow Put(int layer, Graticula.Geometries.Geometry? shape, params (string Field, object? Value)[] values) =>
        _sheet.Put(new ParcelRow(layer, _next++, Guid.NewGuid(), shape, values.Select(v => KeyValuePair.Create(v.Field, v.Value))));

    private static MultiLineString Line(params double[] xy) => new([new LineString(XySequence.Wrap(xy))]);

    private static MultiPolygon Box(double x0, double y0, double x1, double y1) => Shape(x0, y0, x1, y0, x1, y1, x0, y1, x0, y0);

    private static MultiPolygon Shape(params double[] xy) => new([new Polygon(new LinearRing(XySequence.Wrap(xy)))]);

    private ParcelRow Side(Guid record, double x0, double y0, double x1, double y1, double? distance = null, int layer = LotLines) => Put(
        layer, Line(x0, y0, x1, y1), (ParcelField.CreatedByRecord, record), (ParcelField.Direction, ParcelMeasures.Bearing(x1 - x0, y1 - y0)),
        (ParcelField.Distance, distance ?? Math.Sqrt(Math.Pow(x1 - x0, 2) + Math.Pow(y1 - y0, 2))), (ParcelField.CogoType, 1));

    /// <summary>A lot with its four lines and corners, as a build leaves it.</summary>
    private ParcelRow Lot(double x0, double y0, double x1, double y1, string name, double? stated = null)
    {
        ParcelRow lot = Put(Lots, Box(x0, y0, x1, y1), (ParcelField.Name, name), (ParcelField.CreatedByRecord, _first), (ParcelField.IsSeed, 0),
            (ParcelField.StatedArea, stated), (ParcelField.StatedAreaUnit, stated is null ? null : SquareMetre));
        _edit.Build(_first);
        Keep();
        return lot;
    }

    /// <summary>What was made becomes what was there: an operation deletes what it made itself, and retires only what it found.</summary>
    private void Keep()
    {
        foreach (ParcelRow row in _sheet.All.Where(r => r.IsNew && !r.IsGone).ToArray())
        {
            ParcelSheet.Remove(row);
            Put(row.LayerId, row.Shape, [.. row.Values.Select(v => (v.Key, v.Value))]);
        }
    }

    private ParcelRow[] Now(int layer) => [.. _sheet.Of(layer).Where(r => r.IsCurrent)];

    private static ParcelRef Ref(ParcelRow row) => new(row.LayerId, row.Id);

    private static double Area(ParcelRow row) => GeometryMeasures.Area(row.Shape!);

    [Fact]
    public void A_build_makes_the_parcel_of_a_seed_with_the_area_and_misclose_ArcGIS_writes()
    {
        Side(_first, 0, 0, 50, 0, 50.02);
        Side(_first, 50, 0, 50, 30);
        Side(_first, 50, 30, 0, 30);
        Side(_first, 0, 30, 0, 0, 30.01);
        ParcelRow seed = Assert.Single(_edit.CreateSeeds(_first));
        Assert.True(seed.IsSeed);
        Assert.InRange(Area(seed), 3, Math.PI);
        Assert.Empty(_edit.CreateSeeds(_first));

        Assert.Equal(1, _edit.Build(_first));
        Assert.False(seed.IsSeed);
        Assert.Equal(1500, Area(seed), 6);
        Assert.Equal(1500.55, seed.Number(ParcelField.CalculatedArea)!.Value, 2);
        Assert.Equal(0.0224, seed.Number(ParcelField.MiscloseDistance)!.Value, 4);
        Assert.Equal(7156.76, seed.Number(ParcelField.MiscloseRatio)!.Value, 1);
        Assert.Equal(4, Now(Points).Length);
        Assert.Equal(4, Now(LotLines).Length);
        Assert.Contains(_first, _edit.TouchedRecords);
        _edit.Refresh(_first);
        Assert.Equal(1, _sheet.Find(Records, _first)!.Number(ParcelField.ParcelCount));
    }

    [Fact]
    public void Lines_that_close_nothing_leave_the_seed_a_seed()
    {
        Side(_first, 0, 0, 50, 0);
        Side(_first, 50, 0, 50, 30);
        Assert.Empty(_edit.CreateSeeds(_first));
        ParcelRow seed = Put(Lots, Box(10, 10, 11, 11), (ParcelField.CreatedByRecord, _first), (ParcelField.IsSeed, 1));
        Assert.Equal(0, _edit.Build(_first));
        Assert.True(seed.IsSeed);
    }

    [Fact]
    public void Drawn_parcels_get_their_lines_once_each_and_without_dimensions()
    {
        Lot(0, 0, 10, 10, "A");
        Lot(10, 0, 20, 10, "B");
        Assert.Equal(7, Now(LotLines).Length);
        Assert.Equal(6, Now(Points).Length);
        Assert.All(Now(LotLines), l => Assert.Null(l.Number(ParcelField.Distance)));
    }

    [Fact]
    public void Merging_retires_the_parents_and_the_line_between_them()
    {
        (ParcelRow a, ParcelRow b) = (Lot(0, 0, 10, 10, "A", 101), Lot(10, 0, 20, 10, "B", 99));
        ParcelRow made = _edit.Merge([Ref(a), Ref(b)], _second, Lots, null, SquareMetre, new Dictionary<string, object?> { [ParcelField.Name] = "AB" });

        Assert.Equal(200, Area(made), 6);
        Assert.Equal(200d, made.Number(ParcelField.StatedArea));
        Assert.Equal("AB", made[ParcelField.Name]);
        Assert.Equal(_second, a.IdIn(ParcelField.RetiredByRecord));
        Assert.Equal(_second, b.IdIn(ParcelField.RetiredByRecord));
        Assert.Equal(6, Now(LotLines).Length);
        Assert.Equal(_second, Assert.Single(_sheet.Of(LotLines), l => !l.IsCurrent).IdIn(ParcelField.RetiredByRecord));
        Assert.Equal(6, Now(Points).Length);
    }

    [Fact]
    public void Merging_into_a_parcel_keeps_it_and_leaves_no_history()
    {
        (ParcelRow a, ParcelRow b) = (Lot(0, 0, 10, 10, "A"), Lot(10, 0, 20, 10, "B"));
        ParcelRow kept = _edit.Merge([Ref(b)], _second, Lots, Ref(a), SquareMetre);
        Assert.Same(a, kept);
        Assert.Equal(200, Area(a), 6);
        Assert.True(b.IsGone);
        Assert.Null(a.Number(ParcelField.StatedArea));
        Assert.All(_sheet.Of(LotLines), l => Assert.True(l.IsCurrent));
        Assert.Equal(6, Now(LotLines).Length);
    }

    [Fact]
    public void Clipping_with_a_shape_splits_the_parcel_and_shares_its_stated_area()
    {
        ParcelRow a = Lot(0, 0, 10, 10, "A", 120);
        IReadOnlyList<ParcelRow> left = _edit.Clip([Ref(a)], _second, [], Box(5, -5, 20, 20), ParcelClip.PreserveBothAreasSplit, SquareMetre);
        Assert.Equal([50, 50], left.Select(l => Math.Round(Area(l), 6)));
        Assert.All(left, l => Assert.Equal(60, l.Number(ParcelField.StatedArea)!.Value, 6));
        Assert.False(a.IsCurrent);
        Assert.Equal(7, Now(LotLines).Length);
        Assert.Equal(6, Now(Points).Length);
        Assert.Throws<ParcelException>(() => _edit.Clip([Ref(left[0])], _second, [], Box(500, 0, 510, 10), ParcelClip.DiscardArea, SquareMetre));
    }

    [Fact]
    public void Clipping_with_another_type_reshapes_the_parcel_without_history()
    {
        ParcelRow a = Lot(0, 0, 10, 10, "A");
        ParcelRow road = Put(Roads, Box(-5, 8, 15, 12), (ParcelField.CreatedByRecord, _second), (ParcelField.IsSeed, 0));
        Assert.Same(a, Assert.Single(_edit.Clip([Ref(a)], _second, [Ref(road)], null, ParcelClip.DiscardArea, SquareMetre)));
        Assert.Equal(80, Area(a), 6);
        Assert.True(a.IsCurrent);
        Assert.Equal(4, _sheet.Of(LotLines).Count());
        Assert.Equal(4, _sheet.Of(Points).Count());
    }

    [Fact]
    public void Dividing_makes_equal_parts_from_the_western_side()
    {
        ParcelRow a = Lot(0, 0, 30, 10, "A", 330);
        IReadOnlyList<ParcelRow> parts = _edit.Divide(a.Id, Lots, _second, new ParcelDivide(ParcelDivision.ProportionalArea, 3, 0, 0, WrittenBearing: 0.5), SquareMetre);
        Assert.Equal([0, 10, 20], parts.Select(p => Math.Round(ParcelMeasures.Box(p.Shape)!.Value.XMin, 4)));
        Assert.All(parts, p => Assert.Equal(110, p.Number(ParcelField.StatedArea)!.Value, 4));
        ParcelRow[] between = [.. Now(LotLines).Where(l => l.Number(ParcelField.Direction) is 0.5 or 180.5)];
        Assert.Equal(2, between.Length);

        // Two sides, twice three pieces of the long ones, two between.
        Assert.Equal(10, Now(LotLines).Length);
    }

    [Theory]
    [InlineData(false, new double[] { 40, 40, 20 })]
    [InlineData(true, new double[] { 50, 50 })]
    public void Dividing_by_area_keeps_or_shares_what_is_left(bool share, double[] expected)
    {
        ParcelRow a = Lot(0, 0, 10, 10, "A");
        IReadOnlyList<ParcelRow> parts = _edit.Divide(a.Id, Lots, _second, new ParcelDivide(ParcelDivision.EqualArea, 2, 40, 90, Distribute: share), SquareMetre);
        Assert.Equal(expected, parts.Select(p => Math.Round(Area(p), 4)));
        Assert.Equal(10, ParcelMeasures.Box(parts[0].Shape)!.Value.YMax, 6);
    }

    [Fact]
    public void Dividing_by_width_leaves_the_stated_area_empty_and_can_keep_the_long_lines_whole()
    {
        ParcelRow a = Lot(0, 0, 25, 10, "A", 250);
        IReadOnlyList<ParcelRow> parts = _edit.Divide(
            a.Id, Lots, _second, new ParcelDivide(ParcelDivision.EqualWidth, 2, 10, 0, FromLeft: false, Distribute: true, SplitLines: false), SquareMetre);
        Assert.Equal([100, 150], parts.Select(p => Math.Round(Area(p), 6)));
        Assert.Equal(15, ParcelMeasures.Box(parts[0].Shape)!.Value.XMin, 6);
        Assert.All(parts, p => Assert.Null(p.Number(ParcelField.StatedArea)));
        Assert.Equal(5, Now(LotLines).Length);
        Assert.Throws<ParcelException>(() => _edit.Divide(parts[0].Id, Lots, _second, new ParcelDivide(ParcelDivision.EqualWidth, 3, 9, 0), SquareMetre));
    }

    [Fact]
    public void Copies_in_the_type_share_the_lines_and_copies_on_floors_have_their_own()
    {
        ParcelRow a = Lot(0, 0, 10, 10, "A");
        Assert.Single(_edit.Duplicate([Ref(a)], Lots, _second));
        Assert.Equal(4, Now(LotLines).Length);

        IReadOnlyList<ParcelRow> floors = _edit.Duplicate([Ref(a)], Units, _second, 3, ParcelField.FloorOrder, 1, 1);
        Assert.Equal([1d, 2d, 3d], floors.Select(f => f.Number(ParcelField.FloorOrder)!.Value));
        Assert.Equal(12, Now(UnitLines).Length);
        Assert.Equal(4, Now(Points).Length);
        Assert.Throws<ParcelException>(() => _edit.Duplicate([Ref(a)], Lots, _second, 2, ParcelField.FloorOrder));
    }

    [Fact]
    public void Changing_the_type_takes_the_lines_along_and_leaves_the_neighbour_its_own()
    {
        (ParcelRow a, ParcelRow b) = (Lot(0, 0, 10, 10, "A"), Lot(10, 0, 20, 10, "B"));
        ParcelRow road = Assert.Single(_edit.ChangeType([Ref(a)], Roads));
        Assert.Equal("A", road[ParcelField.Name]);
        Assert.Equal(_first, road.IdIn(ParcelField.CreatedByRecord));
        Assert.True(a.IsGone);
        Assert.True(b.IsCurrent);
        Assert.Equal(4, Now(RoadLines).Length);
        Assert.Equal(4, Now(LotLines).Length);
        Assert.Equal(6, Now(Points).Length);
    }

    [Fact]
    public void Deleting_takes_only_what_nothing_else_uses()
    {
        (ParcelRow a, _) = (Lot(0, 0, 10, 10, "A"), Lot(10, 0, 20, 10, "B"));
        _edit.Delete([Ref(a)]);
        Assert.Equal(4, _sheet.Of(LotLines).Count());
        Assert.Equal(4, _sheet.Of(Points).Count());
    }

    [Fact]
    public void Deleting_a_historic_parcel_takes_the_lines_of_the_past()
    {
        (ParcelRow a, ParcelRow b) = (Lot(0, 0, 10, 10, "A"), Lot(10, 0, 20, 10, "B"));
        _edit.Merge([Ref(a), Ref(b)], _second, Lots, null, SquareMetre);
        _edit.Delete([Ref(a)]);
        Assert.Single(_sheet.Of(LotLines), l => !l.IsCurrent);
        _edit.Delete([Ref(b)]);
        Assert.DoesNotContain(_sheet.Of(LotLines), l => !l.IsCurrent);
        Assert.Equal(6, Now(LotLines).Length);
    }

    [Fact]
    public void Copied_lines_are_built_and_the_unchanged_ones_give_way_to_the_old()
    {
        ParcelRow a = Lot(0, 0, 10, 10, "A");
        ParcelRow[] old = Now(LotLines);
        IReadOnlyList<ParcelRow> copies = _edit.CopyLines([Ref(a)], _second, Lots, true, true, true);
        Assert.Equal(5, copies.Count);
        Assert.Equal("A", copies[^1][ParcelField.Name]);
        Assert.All(old, l => Assert.False(l.IsCurrent));

        Assert.Equal(1, _edit.Build(_second));
        Assert.All(old, l => Assert.True(l.IsCurrent));
        Assert.Equal(4, _sheet.Of(LotLines).Count());
        Assert.Equal(100, Area(copies[^1]), 6);
    }

    [Fact]
    public void A_build_retires_the_older_parcel_it_covers()
    {
        ParcelRow old = Lot(0, 0, 10, 10, "Old");
        Side(_second, 0, 0, 10, 0);
        Side(_second, 10, 0, 10, 10);
        Side(_second, 10, 10, 0, 10);
        Side(_second, 0, 10, 0, 0);
        Side(_second, 5, 0, 5, 10);
        Assert.Equal(2, _edit.CreateSeeds(_second).Count);
        Assert.Equal(2, _edit.Build(_second));
        Assert.Equal(_second, old.IdIn(ParcelField.RetiredByRecord));
    }

    [Fact]
    public void A_shrunk_parcel_is_made_again_from_its_seed()
    {
        ParcelRow a = Lot(0, 0, 10, 10, "A");
        _edit.ShrinkToSeed([Ref(a)]);
        Assert.True(a.IsSeed);
        Assert.InRange(Area(a), 3, Math.PI);
        Assert.Equal(1, _edit.Reconstruct((-1, -1, 11, 11)));
        Assert.Equal(100, Area(a), 6);
        Assert.False(a.IsSeed);
    }

    [Fact]
    public void Records_are_assigned_moved_and_taken_back()
    {
        ParcelRow a = Lot(0, 0, 10, 10, "A");
        _edit.Assign([Ref(a)], _second, true);
        Assert.False(a.IsCurrent);
        _edit.SetHistory([Ref(a)], false, _second);
        Assert.True(a.IsCurrent);
        Assert.Equal(_second, a.IdIn(ParcelField.CreatedByRecord));
        _edit.Reassign(_first, _second, true);
        Assert.Null(_sheet.Find(Records, _first));
        Assert.All(Now(LotLines), l => Assert.Equal(_second, l.IdIn(ParcelField.CreatedByRecord)));
    }

    [Fact]
    public void Labels_stand_on_the_side_of_the_parcel_and_on_a_shared_line()
    {
        // The lines run round the first lot from right to left, so it is on their left.
        ParcelRow[] around = [Side(_first, 0, 0, 10, 0), Side(_first, 10, 0, 10, 10), Side(_first, 10, 10, 0, 10), Side(_first, 0, 0, 0, 10)];
        ParcelRow a = Lot(0, 0, 10, 10, "A");
        Lot(10, 0, 20, 10, "B");
        Assert.Equal(7, Now(LotLines).Length);
        _edit.PlaceLabels([Ref(a)]);
        Assert.Equal([2d, 3d, 2d, 1d], around.Select(l => l.Number(ParcelField.LabelPosition)!.Value));
    }

    [Fact]
    public void Transferred_land_leaves_one_parcel_and_joins_the_other()
    {
        (ParcelRow a, ParcelRow b) = (Lot(0, 0, 10, 10, "A", 100), Lot(10, 0, 20, 10, "B", 100));
        ParcelRow piece = Put(Lots, Box(8, 0, 10, 10), (ParcelField.CreatedByRecord, _second), (ParcelField.IsSeed, 0), (ParcelField.StatedArea, 20d), (ParcelField.StatedAreaUnit, SquareMetre));
        IReadOnlyList<ParcelRow> made = _edit.Transfer(Ref(piece), [Ref(a)], [Ref(b)], _second, SquareMetre);
        Assert.Equal([80, 120], made.Select(m => Math.Round(Area(m), 6)));
        Assert.Equal([80, 120], made.Select(m => Math.Round(m.Number(ParcelField.StatedArea)!.Value, 6)));
        Assert.False(a.IsCurrent || b.IsCurrent || piece.IsCurrent);
        Assert.Equal(["A", "B"], made.Select(m => m[ParcelField.Name]));
        Assert.Equal(7, Now(LotLines).Length);
    }

    [Fact]
    public void A_road_given_up_goes_to_the_middle_and_across_from_the_common_corner()
    {
        ParcelRow[] beside = [Lot(0, 10, 10, 20, "N1"), Lot(10, 10, 20, 20, "N2"), Lot(0, -10, 20, 0, "S")];
        ParcelRow road = Put(Roads, Box(0, 0, 20, 10), (ParcelField.CreatedByRecord, _first), (ParcelField.IsSeed, 0));
        IReadOnlyList<ParcelRow> made = _edit.Transfer(Ref(road), [], [.. beside.Select(Ref)], _second, SquareMetre);
        Assert.Equal([150, 150, 300], made.Select(m => Math.Round(Area(m), 4)));
        Assert.True(road.IsCurrent);
    }

    [Fact]
    public void Merged_points_take_the_lines_and_parcels_with_them()
    {
        ParcelRow a = Lot(0, 0, 10, 10, "A");
        ParcelRow b = Lot(10.05, 0, 20, 10, "B");
        ParcelRow At(double x, double y) => Now(Points).Single(p => ((Point)p.Shape!).X == x && ((Point)p.Shape!).Y == y);
        _edit.MergePoints([At(10, 0).Id], At(10, 0).Id, At(10.05, 0).Id, false);
        Assert.Equal(100.25, Area(a), 6);
        Guid kept = At(10, 10).Id;
        Assert.Throws<ParcelException>(() => _edit.MergePoints([kept], kept, At(10.05, 10).Id, false));
        Assert.Equal(99.5, Area(b), 6);
    }

    [Fact]
    public void A_corner_that_moves_on_the_side_of_a_neighbour_takes_the_side_with_it()
    {
        ParcelRow whole = Lot(0, 0, 10, 20, "Whole"), upper = Lot(10, 10, 20, 20, "Upper"), lower = Lot(10, 0, 20, 10, "Lower");
        Assert.Equal(200, Area(whole), 6);
        Move(10, 10, 11, 10);
        Assert.Equal(210, Area(whole), 6);
        Assert.Equal(400, Area(whole) + Area(upper) + Area(lower), 6);
        Move(10, 20, 10, 21);
        Assert.Equal(410, Area(whole) + Area(upper) + Area(lower), 6);

        void Move(double x, double y, double toX, double toY)
        {
            Guid at = Now(Points).Single(p => ((Point)p.Shape!).X == x && ((Point)p.Shape!).Y == y).Id;
            Guid to = Put(Points, new Point(toX, toY), (ParcelField.CreatedByRecord, _first)).Id;
            _edit.MergePoints([at, to], to, to, false);
        }
    }

    [Fact]
    public void Merged_points_take_away_the_lines_between_them_when_allowed()
    {
        ParcelRow a = Lot(0, 0, 10, 10, "A");
        ParcelRow Corner(double x, double y) => Now(Points).Single(p => ((Point)p.Shape!).X == x && ((Point)p.Shape!).Y == y);
        _edit.MergePoints([Corner(0, 0).Id], Corner(10, 0).Id, Corner(10, 0).Id, true);
        Assert.Equal(50, Area(a), 6);
        Assert.Equal(3, _sheet.Of(LotLines).Count());
        Assert.Equal(3, _sheet.Of(Points).Count());
    }

    [Fact]
    public void What_is_historic_or_missing_or_a_seed_is_refused_in_words()
    {
        ParcelRow a = Lot(0, 0, 10, 10, "A");
        ParcelRow seed = Put(Lots, Box(4, 4, 5, 5), (ParcelField.IsSeed, 1), (ParcelField.Name, "S"));
        Assert.Contains("still a seed", Assert.Throws<ParcelException>(() => _edit.Merge([Ref(a), Ref(seed)], _second, Lots, null, SquareMetre)).Message, StringComparison.Ordinal);
        _edit.Assign([Ref(a)], _second, true);
        Assert.Contains("historic", Assert.Throws<ParcelException>(() => _edit.Duplicate([Ref(a)], Lots, _second)).Message, StringComparison.Ordinal);
        Assert.Contains("no record", Assert.Throws<ParcelException>(() => _edit.Build(Guid.NewGuid())).Message, StringComparison.Ordinal);
    }
}
