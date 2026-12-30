using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Graticula.Features;
using Graticula.Geometries;
using Graticula.Linear;
using Xunit;

namespace Graticula.Core.Tests;

/// <summary>
/// Linear referencing on a road small enough to work out by hand: lines ten long on the x axis, measured in metres
/// (ADR-378 §5.4 to §5.6).
/// </summary>
public sealed class LinearReferencingTests
{
    private const int Roads = 0, Lines = 1, Sequence = 2, Points = 3, Red = 4, Log = 5, Crashes = 6, Speeds = 7, Sections = 8, Whole = 9, Crossings = 10, Others = 11, Marks = 12;

    private static readonly DateTimeOffset Y2000 = new(2000, 1, 1, 0, 0, 0, TimeSpan.Zero);
    private static readonly DateTimeOffset Y2010 = new(2010, 1, 1, 0, 0, 0, TimeSpan.Zero);
    private static readonly DateTimeOffset Y2020 = new(2020, 1, 1, 0, 0, 0, TimeSpan.Zero);
    private static readonly IReadOnlyCollection<long> Straight = [];

    private readonly List<SheetRow> _stored = [];
    private long _next;

    private static LrsDefinition Definition_(IReadOnlyDictionary<RouteActivity, EventRule>? rules = null, IReadOnlyList<DominanceRule>? dominance = null) => new()
    {
        Id = Guid.Parse("11111111-1111-1111-1111-111111111111"),
        CenterlineLayerId = Lines, SequenceTableId = Sequence, CalibrationLayerId = Points, RedlineLayerId = Red, EditLogTableId = Log,
        Networks =
        [
            new LrsNetwork { Id = 1, Name = "Roads", LayerId = Roads, MakesRouteIds = false, Dominance = dominance ?? [] },
            new LrsNetwork { Id = 2, Name = "Sections", LayerId = Sections, MakesRouteIds = false, SupportsLines = true },
            new LrsNetwork { Id = 3, Name = "Whole", LayerId = Whole, MakesRouteIds = false, DerivedFrom = 2 },
        ],
        Events =
        [
            new LrsEvent { Name = "Crashes", LayerId = Crashes, NetworkId = 1, Rules = rules ?? new Dictionary<RouteActivity, EventRule>() },
            new LrsEvent { Name = "Speeds", LayerId = Speeds, NetworkId = 1, IsLine = true, Rules = rules ?? new Dictionary<RouteActivity, EventRule>() },
            new LrsEvent { Name = "Coating", LayerId = Others, NetworkId = 2, IsLine = true, Spans = true, HasDerived = true },
            new LrsEvent { Name = "Stations", LayerId = Marks, NetworkId = 1, HasStation = true },
        ],
        Intersections = [new LrsIntersections { Name = "Crossings", LayerId = Crossings, NetworkId = 1, RouteField = LrsField.RouteId, With = [new IntersectingLayer(Roads, LrsField.RouteId)] }],
    };

    private LrsEditor Editor(LrsDefinition? definition = null) => new(new LrsSheet(definition ?? Definition_(), (ask, _) => Task.FromResult<IReadOnlyList<SheetRow>>(
        [.. _stored.Where(r => r.LayerId == ask.LayerId
            && (ask.Values is null || (r.Text(ask.Field!) is { } v && ask.Values.Contains(v, StringComparer.OrdinalIgnoreCase)))
            && (ask.Network is null || r.Number(LrsField.NetworkId) == ask.Network)
            && (ask.ObjectIds is null || ask.ObjectIds.Contains(r.ObjectId))
            && (ask.Box is null || (r.Shape is { } s && s.Envelope.Intersects(ask.Box.Value))))])));

    private SheetRow Store(int layer, global::Graticula.Geometries.Geometry? shape, Dictionary<string, object?> values)
    {
        SheetRow row = new(layer, ++_next, Guid.NewGuid(), shape, values);
        _stored.Add(row);
        return row;
    }

    /// <summary>Writes what an editor changed, as the host does, and answers a new one that reads it.</summary>
    private LrsEditor Saved(LrsEditor editor)
    {
        foreach (SheetRow row in editor.Sheet.Changed.ToArray())
        {
            _stored.RemoveAll(r => r.Id == row.Id);

            if (!row.IsGone)
            {
                _stored.Add(new SheetRow(row.LayerId, row.IsNew ? ++_next : row.ObjectId, row.Id, row.Shape, row.Values));
            }
        }

        return Editor(editor.Definition);
    }

    private long Line(params double[] xy) =>
        Store(Lines, new LineString(XySequence.Wrap(xy)), new() { [LrsField.CenterlineId] = Guid.NewGuid() }).ObjectId;

    private async Task<LrsEditor> RoadAsync(LrsEditor editor, string id, double from, params long[] lines)
    {
        await editor.CreateAsync(editor.Definition.Networks[0], new CreateRoute(lines, Straight, from, null, new Dictionary<string, object?>
        {
            [LrsField.RouteId] = id, [LrsField.RouteName] = id, [LrsField.FromDate] = Y2000,
        }), CancellationToken.None);
        return Saved(editor);
    }

    private static async Task<RouteLine> LineOfAsync(LrsEditor editor, string id, DateTimeOffset? at, int network = 0) =>
        RouteLine.Of((await editor.Sheet.RouteAsync(editor.Definition.Networks[network], id, at, CancellationToken.None))?.Shape);

    private static void Is(double from, double to, Stretch? range)
    {
        Assert.NotNull(range);
        Assert.Equal(from, range.Value.From, 6);
        Assert.Equal(to, range.Value.To, 6);
    }

    [Fact]
    public async Task A_route_is_measured_over_its_lines_whichever_way_they_were_drawn()
    {
        LrsEditor editor = await RoadAsync(Editor(), "A", 5, Line(0, 0, 10, 0), Line(20, 0, 10, 0));
        RouteLine line = await LineOfAsync(editor, "A", Y2010);
        Is(5, 25, line.Range);
        Assert.Single(line.Parts);
        Assert.Equal(0, line.At(5)!.Value.X, 6);
        Assert.Equal(20, line.At(25)!.Value.X, 6);
        Assert.Equal(13, line.At(18)!.Value.X, 6);
        Assert.Equal(2, _stored.Count(r => r.LayerId == Sequence));
        Assert.Single(_stored, r => r.LayerId == Red && r.Number(LrsField.ActivityType) == 1);
    }

    [Theory]
    [InlineData(CartoPoints.ProportionalSnap, 2)]
    [InlineData(CartoPoints.Ignore, 2)]
    [InlineData(CartoPoints.Delete, 1)]
    public async Task A_line_drawn_better_changes_the_route_and_not_its_measures(CartoPoints points, int left)
    {
        LrsEditor editor = await RoadAsync(Editor(), "A", 0, Line(0, 0, 10, 0));
        SheetRow line = Assert.Single(_stored, r => r.LayerId == Lines);
        SheetRow read = Assert.Single(await editor.Sheet.CenterlinesAsync([line.Text(LrsField.CenterlineId)!], CancellationToken.None));
        Assert.Equal(1, await editor.RedrawAsync([(read, new LineString(XySequence.Wrap([0, 0, 5, 5, 10, 5])))], points, CancellationToken.None));
        editor = Saved(editor);
        RouteLine now = await LineOfAsync(editor, "A", null);
        Assert.Equal(5, now.End.Y, 6);
        Assert.Equal(left, _stored.Count(r => r.LayerId == Points));

        if (points == CartoPoints.ProportionalSnap)
        {
            Is(0, 10, now.Range);
            Assert.Contains(_stored, r => r.LayerId == Points && r.Shape is Point { X: 10, Y: 5 });
        }

        await Assert.ThrowsAsync<LrsException>(() => editor.RedrawAsync([(line, new LineString(XySequence.Wrap([])))], points, CancellationToken.None));
    }

    [Fact]
    public async Task A_measure_rounded_beside_a_corner_leaves_no_sliver()
    {
        LrsEditor editor = await RoadAsync(Editor(), "A", 0, Line(0, 0, 10, 0), Line(10, 0, 20, 0));
        await editor.RetireAsync(editor.Definition.Networks[0], new RetireRoute("A", null, Y2010, 9.9999999, null), CancellationToken.None);
        editor = Saved(editor);
        RouteLine line = await LineOfAsync(editor, "A", null);
        Is(0, 10, line.Range);
        Assert.Equal(2, line.ToShape()!.CoordinateCount);
    }

    [Fact]
    public async Task A_gap_adds_its_straight_length()
    {
        LrsEditor editor = await RoadAsync(Editor(), "A", 0, Line(0, 0, 10, 0), Line(13, 0, 20, 0));
        RouteLine line = await LineOfAsync(editor, "A", Y2010);
        Assert.Equal(2, line.Parts.Count);
        Is(0, 20, line.Range);
        Assert.Equal(new Stretch(10, 13), Assert.Single(LrsQueries.GapsOf(line)));
    }

    [Fact]
    public async Task An_extension_holds_from_its_date_and_what_was_before_stays()
    {
        LrsEditor editor = await RoadAsync(Editor(), "A", 0, Line(0, 0, 10, 0));
        await editor.ExtendAsync(editor.Definition.Networks[0], new ExtendRoute("A", Y2010, [Line(10, 0, 15, 0)], Straight, null, null, true), CancellationToken.None);
        editor = Saved(editor);
        Is(0, 10, (await LineOfAsync(editor, "A", Y2000)).Range);
        Is(0, 15, (await LineOfAsync(editor, "A", Y2010)).Range);

        // Before the start the whole route moves on.
        await editor.ExtendAsync(editor.Definition.Networks[0], new ExtendRoute("A", Y2020, [Line(-4, 0, 0, 0)], Straight, null, null, false), CancellationToken.None);
        editor = Saved(editor);
        RouteLine line = await LineOfAsync(editor, "A", null);
        Is(0, 19, line.Range);
        Assert.Equal(-4, line.At(0)!.Value.X, 6);
        Assert.Equal(3, _stored.Count(r => r.LayerId == Roads));
    }

    [Fact]
    public async Task Retiring_the_middle_leaves_a_gap_and_retiring_all_ends_the_route()
    {
        LrsEditor editor = await RoadAsync(Editor(), "A", 0, Line(0, 0, 30, 0));
        await editor.RetireAsync(editor.Definition.Networks[0], new RetireRoute("A", null, Y2010, 10, 20, Recalibrates: false), CancellationToken.None);
        editor = Saved(editor);
        RouteLine line = await LineOfAsync(editor, "A", Y2010);
        Assert.Equal(2, line.Parts.Count);
        Assert.Equal(new Stretch(10, 20), Assert.Single(LrsQueries.GapsOf(line)));
        Assert.Equal(25, line.At(25)!.Value.X, 6);

        await editor.RetireAsync(editor.Definition.Networks[0], new RetireRoute("A", null, Y2020, null, null), CancellationToken.None);
        editor = Saved(editor);
        Assert.Null(await editor.Sheet.RouteAsync(editor.Definition.Networks[0], "A", Y2020, CancellationToken.None));
        Assert.NotNull(await editor.Sheet.RouteAsync(editor.Definition.Networks[0], "A", Y2010, CancellationToken.None));
    }

    [Fact]
    public async Task A_realignment_runs_elsewhere_and_what_comes_after_moves_with_it()
    {
        LrsEditor editor = await RoadAsync(Editor(), "A", 0, Line(0, 0, 30, 0));
        await editor.RealignAsync(editor.Definition.Networks[0], new RealignRoute("A", null, Y2010, [Line(10, 0, 10, 5, 20, 5, 20, 0)], Straight, 10, 20, null, null), CancellationToken.None);
        editor = Saved(editor);
        RouteLine line = await LineOfAsync(editor, "A", Y2010);
        Is(0, 40, line.Range);
        Assert.Single(line.Parts);
        Assert.Equal(5, line.At(20)!.Value.Y, 6);
        Assert.Equal(25, line.At(35)!.Value.X, 6);
        Is(0, 30, (await LineOfAsync(editor, "A", Y2000)).Range);
    }

    [Fact]
    public async Task A_stretch_goes_to_another_route_and_measures_on_there()
    {
        LrsEditor editor = await RoadAsync(Editor(), "A", 0, Line(0, 0, 20, 0));
        editor = await RoadAsync(editor, "B", 100, Line(20, 0, 30, 0));
        IReadOnlyList<string> went = await editor.ReassignAsync(
            editor.Definition.Networks[0], new ReassignRoute("A", null, Y2010, 10, 20, false, null, null, false, "B", true, null, null), CancellationToken.None);
        editor = Saved(editor);
        Assert.Equal(["B"], went);
        Is(0, 10, (await LineOfAsync(editor, "A", Y2010)).Range);
        RouteLine b = await LineOfAsync(editor, "B", Y2010);
        Is(100, 120, b.Range);
        Assert.Equal(10, b.At(100)!.Value.X, 6);
        Assert.Equal(25, b.At(115)!.Value.X, 6);
    }

    [Fact]
    public async Task A_route_turned_round_measures_from_its_other_end()
    {
        LrsEditor editor = await RoadAsync(Editor(), "A", 0, Line(0, 0, 10, 0));
        await editor.ReverseAsync(editor.Definition.Networks[0], "A", Y2010, CancellationToken.None);
        RouteLine line = await LineOfAsync(Saved(editor), "A", Y2010);
        Assert.Equal(10, line.At(0)!.Value.X, 6);
        Assert.Equal(0, line.Start.M, 6);
    }

    [Fact]
    public async Task A_calibration_point_shares_out_the_measures_on_both_its_sides()
    {
        LrsEditor editor = await RoadAsync(Editor(), "A", 0, Line(0, 0, 10, 0));
        await editor.CalibrateAsync(editor.Definition.Networks[0], "A", new RouteVertex(5, 0, 0, 8), Y2010, null, false, false, CancellationToken.None);
        RouteLine line = await LineOfAsync(Saved(editor), "A", Y2010);
        Assert.Equal(2.5, line.At(4)!.Value.X, 6);
        Assert.Equal(7.5, line.At(9)!.Value.X, 6);
    }

    [Fact]
    public async Task Lines_are_split_merged_and_told_apart_without_the_routes_moving()
    {
        long one = Line(0, 0, 20, 0);
        LrsEditor editor = await RoadAsync(Editor(), "A", 0, one);
        SheetRow second = await editor.SplitCenterlineAsync(one, 5, 0, CancellationToken.None);
        Guid id = second.Id;
        editor = Saved(editor);
        long[] both = [.. _stored.Where(r => r.LayerId == Lines).Select(r => r.ObjectId)];
        Assert.Equal(2, both.Length);
        Assert.Equal(15, RouteLine.Of(_stored.Single(r => r.Id == id).Shape).Length, 6);
        Is(0, 20, (await editor.BuildAsync(editor.Definition.Networks[0], "A", Y2010, CancellationToken.None)).Line.Range);

        await editor.MergeCenterlinesAsync(both, CancellationToken.None);
        editor = Saved(editor);
        Assert.Equal(20, RouteLine.Of(Assert.Single(_stored, r => r.LayerId == Lines).Shape).Length, 6);

        // A second road drawn over a part of the first: three lines, the middle one of both.
        editor = await RoadAsync(editor, "B", 0, Line(10, 0, 30, 0));
        SheetRow shared = Assert.Single(await editor.SeparateCenterlinesAsync([.. _stored.Where(r => r.LayerId == Lines)], CancellationToken.None));
        Assert.Equal(10, RouteLine.Of(shared.Shape).Length, 6);
        editor = Saved(editor);
        Assert.Equal(3, _stored.Count(r => r.LayerId == Lines));
        Is(0, 20, (await editor.BuildAsync(editor.Definition.Networks[0], "A", Y2010, CancellationToken.None)).Line.Range);
        Is(0, 20, (await editor.BuildAsync(editor.Definition.Networks[0], "B", Y2010, CancellationToken.None)).Line.Range);
    }

    private static Dictionary<string, object?> Speed(string route, double from, double to, string id, int limit = 50) => new()
    {
        [LrsField.RouteId] = route, [LrsField.FromMeasure] = from, [LrsField.ToMeasure] = to, [LrsField.EventId] = id, [LrsField.FromDate] = Y2000, ["limit"] = limit,
    };

    private (double, double)[] Speeds_(DateTimeOffset? at) => [.. _stored.Where(r => r.LayerId == Speeds && LrsSheet.Active(r, at))
        .Select(r => (Math.Round(r.Number(LrsField.FromMeasure)!.Value, 6), Math.Round(r.Number(LrsField.ToMeasure)!.Value, 6))).Order()];

    [Fact]
    public async Task An_added_event_is_drawn_merged_with_its_like_and_ends_what_lies_under_it()
    {
        LrsEditor editor = await RoadAsync(Editor(), "A", 0, Line(0, 0, 30, 0));
        LrsEvent speeds = editor.Definition.EventsOf(Speeds)!;
        SheetRow first = await editor.AddEventAsync(speeds, Speed("A", 0, 10, "s"), new EventAdding(), CancellationToken.None);
        Assert.Equal(LrsEditor.Found, first.Text(LrsField.LocError));
        Assert.Equal(10, RouteLine.Of(first.Shape).Length, 6);
        editor = Saved(editor);

        await editor.AddEventAsync(speeds, Speed("A", 10, 20, "s"), new EventAdding(Merges: true), CancellationToken.None);
        editor = Saved(editor);
        Assert.Equal([(0, 20)], Speeds_(null));

        Dictionary<string, object?> later = Speed("A", 5, 8, "t", 30);
        later[LrsField.FromDate] = Y2010;
        await editor.AddEventAsync(speeds, later, new EventAdding(RetiresOverlaps: true), CancellationToken.None);
        editor = Saved(editor);
        Assert.Equal([(0, 20)], Speeds_(Y2000));
        Assert.Equal([(0, 5), (5, 8), (8, 20)], Speeds_(null));

        await Assert.ThrowsAsync<LrsException>(() => editor.AddEventAsync(speeds, Speed("A", 40, 50, "u"), new EventAdding(), CancellationToken.None));
        await Assert.ThrowsAsync<LrsException>(() => editor.AddEventAsync(speeds, Speed("Z", 0, 5, "u"), new EventAdding(), CancellationToken.None));
    }

    [Fact]
    public async Task Events_are_split_and_merged_for_a_time()
    {
        LrsEditor editor = await RoadAsync(Editor(), "A", 0, Line(0, 0, 30, 0));
        LrsEvent speeds = editor.Definition.EventsOf(Speeds)!;
        await editor.AddEventAsync(speeds, Speed("A", 0, 10, "s"), new EventAdding(), CancellationToken.None);
        editor = Saved(editor);
        long id = _stored.Single(r => r.LayerId == Speeds).ObjectId;
        IReadOnlyList<SheetRow> two = await editor.SplitEventAsync(speeds, id, null, 4, Y2010, null, null, new Dictionary<string, object?> { ["limit"] = 70 }, CancellationToken.None);
        Assert.Equal(70, two[1].Number("limit"));
        Assert.Equal("s", two[0].Text(LrsField.EventId));
        Assert.NotEqual("s", two[1].Text(LrsField.EventId));
        editor = Saved(editor);
        Assert.Equal([(0, 10)], Speeds_(Y2000));
        Assert.Equal([(0, 4), (4, 10)], Speeds_(null));

        long[] ids = [.. _stored.Where(r => r.LayerId == Speeds && LrsSheet.Active(r, null)).Select(r => r.ObjectId)];
        await editor.MergeEventsAsync(speeds, ids, ids[0], Y2020, null, null, CancellationToken.None);
        editor = Saved(editor);
        Assert.Equal([(0, 4), (4, 10)], Speeds_(Y2010));
        Assert.Equal([(0, 10)], Speeds_(null));
    }

    [Theory]
    [InlineData(EventRule.StayPut, "0-10;30-40")]
    [InlineData(EventRule.Cover, "0-40")]
    [InlineData(EventRule.Move, "0-30")]
    [InlineData(EventRule.Retire, "")]
    [InlineData(EventRule.Snap, "0-10;0-10;30-40")]
    public async Task An_event_follows_a_realignment_by_its_rule(EventRule rule, string expected)
    {
        LrsDefinition system = Definition_(new Dictionary<RouteActivity, EventRule> { [RouteActivity.Realign] = rule });
        LrsEditor editor = await RoadAsync(Editor(system), "A", 0, Line(0, 0, 30, 0));

        // The old road stays as B, for what snaps to it.
        editor = await RoadAsync(editor, "B", 0, Line(10, 0, 20, 0));
        LrsEvent speeds = editor.Definition.EventsOf(Speeds)!;
        await editor.AddEventAsync(speeds, Speed("A", 0, 30, "s"), new EventAdding(), CancellationToken.None);
        editor = Saved(editor);
        await editor.RealignAsync(system.Networks[0], new RealignRoute("A", null, Y2010, [Line(10, 0, 10, 5, 20, 5, 20, 0)], Straight, 10, 20, null, null), CancellationToken.None);
        RouteEdit edit = Assert.Single(editor.Edits);

        // Through the log and back, as the server does it.
        SheetRow logged = new(Log, 1, Guid.NewGuid(), null, LrsEditLog.Row(edit, system, "{T}", "ci", Y2020));
        editor = Saved(editor);
        await editor.FollowAsync(speeds, LrsEditLog.Read(system, logged)!, CancellationToken.None);
        editor = Saved(editor);
        Assert.Equal([(0, 30)], Speeds_(Y2000));
        Assert.Equal(expected, string.Join(';', Speeds_(null).Select(s => $"{s.Item1}-{s.Item2}")));

        if (rule == EventRule.Snap)
        {
            Assert.Single(_stored, r => r.LayerId == Speeds && r.Text(LrsField.RouteId) == "B");
        }
    }

    [Fact]
    public async Task A_line_of_routes_is_measured_as_one_and_an_event_spans_them()
    {
        LrsEditor editor = Editor();
        LrsNetwork sections = editor.Definition.Networks[1];

        foreach ((string id, long line) in new[] { ("S1", Line(0, 0, 10, 0)), ("S2", Line(10, 0, 20, 0)), ("S3", Line(20, 0, 30, 0)) })
        {
            await editor.CreateAsync(sections, new CreateRoute([line], Straight, null, null, new Dictionary<string, object?>
            {
                [LrsField.RouteId] = id, [LrsField.RouteName] = id, [LrsField.LineName] = "Main", [LrsField.FromDate] = Y2000,
            }), CancellationToken.None);
            await editor.DeriveAsync(null, CancellationToken.None);
            editor = Saved(editor);
        }

        SheetRow whole = Assert.Single(_stored, r => r.LayerId == Whole);
        Is(0, 30, RouteLine.Of(whole.Shape).Range);
        Assert.Equal("Main", whole.Text(LrsField.RouteName));

        LrsEvent coating = editor.Definition.EventsOf(Others)!;
        SheetRow row = await editor.AddEventAsync(coating, new Dictionary<string, object?>
        {
            [LrsField.RouteId] = "S1", [LrsField.ToRouteId] = "S3", [LrsField.FromMeasure] = 6.0, [LrsField.ToMeasure] = 4.0, [LrsField.EventId] = "c", [LrsField.FromDate] = Y2000,
        }, new EventAdding(), CancellationToken.None);
        Assert.Equal(18, RouteLine.Of(row.Shape).Length, 6);
        Assert.True(await editor.DeriveMeasuresAsync(coating, row, CancellationToken.None));
        Assert.Equal(6, row.Number(LrsField.DerivedFromMeasure)!.Value, 6);
        Assert.Equal(24, row.Number(LrsField.DerivedToMeasure)!.Value, 6);
        editor = Saved(editor);

        // Asked again, it reads the routes of one moment and answers the same.
        SheetRow again = Assert.Single(await editor.Sheet.ReadAsync(new LrsAsk(Others), CancellationToken.None));
        await editor.DeriveMeasuresAsync(coating, again, CancellationToken.None);
        Assert.Equal(24, again.Number(LrsField.DerivedToMeasure)!.Value, 6);

        // The middle route goes: the event runs from the first to what is now the next, over the gap.
        await editor.RetireAsync(sections, new RetireRoute("S2", null, Y2010, null, null), CancellationToken.None);
        RouteEdit edit = Assert.Single(editor.Edits);
        await editor.DeriveAsync(null, CancellationToken.None);
        editor = Saved(editor);
        await editor.FollowAsync(coating, edit, CancellationToken.None);
        editor = Saved(editor);
        Assert.Equal(["S1:6-S3:4 8"], _stored.Where(r => r.LayerId == Others && LrsSheet.Active(r, null))
            .Select(r => $"{r.Text(LrsField.RouteId)}:{r.Number(LrsField.FromMeasure)}-{r.Text(LrsField.ToRouteId)}:{r.Number(LrsField.ToMeasure)} {RouteLine.Of(r.Shape).Length:0.##}").Order());
        Assert.Equal(2, _stored.Count(r => r.LayerId == Whole));

        // Loading puts one back between them.
        await editor.AppendRoutesAsync(sections, [new LoadedRoute("S9", Y2020, null, new LineString(XySequence.Wrap([10, 0, 20, 0])), new Dictionary<string, object?>
        {
            [LrsField.RouteName] = "S9", [LrsField.LineName] = "Main", [LrsField.LineOrder] = 200L,
        })], RouteLoading.Add, false, false, false, CancellationToken.None);
        await editor.AppendPointsAsync(
            sections, [.. editor.PointsFor(sections, new LineString(XySequence.Wrap([10, 0, 20, 0])), false, CalibrationSource.Range, 100, 200).Select(p => new LoadedPoint("S9", p, Y2020, null))],
            true, CancellationToken.None);
        editor = Saved(editor);
        Is(100, 200, (await LineOfAsync(editor, "S9", null, 1)).Range);
    }

    [Fact]
    public async Task An_event_that_waits_for_its_route_is_placed_when_the_route_is_there()
    {
        LrsDefinition system = Definition_();
        LrsEvent marks = system.EventsOf(Marks)!;

        foreach ((string id, double at) in new[] { ("on", 10.0), ("beyond", 90.0) })
        {
            Store(Marks, null, new Dictionary<string, object?>
            {
                [LrsField.RouteId] = "A", [marks.From] = at, [LrsField.EventId] = id, [LrsField.LocError] = LrsEditor.NoRoute,
            });
        }

        LrsEditor editor = await RoadAsync(Editor(system), "B", 0, Line(0, 5, 30, 5));
        Assert.Equal(0, await editor.PlaceWaitingAsync(CancellationToken.None));
        editor = Editor(system);
        LineString road = new(XySequence.Wrap([0, 0, 30, 0]));
        LrsNetwork network = system.Networks[0];
        await editor.AppendRoutesAsync(network, [new LoadedRoute("A", null, null, road, new Dictionary<string, object?>())], RouteLoading.Add, false, false, false, CancellationToken.None);
        await editor.AppendPointsAsync(network, [.. editor.PointsFor(network, road, false, CalibrationSource.Length, null, null).Select(p => new LoadedPoint("A", p, null, null))],
            true, CancellationToken.None);
        Assert.Equal(1, await editor.PlaceWaitingAsync(CancellationToken.None));
        Saved(editor);
        Assert.Equal([$"beyond {LrsEditor.NoMatch} False", $"on {LrsEditor.Found} True"],
            _stored.Where(r => r.LayerId == Marks).Select(r => $"{r.Text(LrsField.EventId)} {r.Text(LrsField.LocError)} {r.Shape is not null}").Order());
    }

    [Fact]
    public async Task Questions_are_answered_from_the_routes()
    {
        LrsDefinition system = Definition_(dominance: [new DominanceRule("Limit", ["limit"], Speeds, Greater: true, Numeric: true)]);
        LrsEditor editor = await RoadAsync(Editor(system), "A", 0, Line(0, 0, 30, 0));
        editor = await RoadAsync(editor, "B", 100, Line(10, 0, 20, 0));
        editor = await RoadAsync(editor, "C", 0, Line(5, -5, 5, 5));
        LrsEvent speeds = system.EventsOf(Speeds)!;
        await editor.AddEventAsync(speeds, Speed("A", 0, 18, "s"), new EventAdding(), CancellationToken.None);
        await editor.AddEventAsync(speeds, Speed("A", 15, 25, "t", 30), new EventAdding(), CancellationToken.None);
        await editor.AddEventAsync(speeds, Speed("B", 100, 110, "u", 90), new EventAdding(), CancellationToken.None);
        await editor.AddEventAsync(system.EventsOf(Marks)!, new Dictionary<string, object?>
        {
            [LrsField.RouteId] = "A", [LrsField.Measure] = 10.0, [LrsField.EventId] = "m", [LrsField.FromDate] = Y2000, [LrsField.Station] = "7+05.12",
        }, new EventAdding(), CancellationToken.None);
        Assert.Equal(1, await editor.IntersectAsync(system.Intersections[0], await editor.Sheet.RoutesAsync(system.Networks[0], ["C"], CancellationToken.None), CancellationToken.None));
        editor = Saved(editor);
        LrsQueries ask = new(editor);
        LrsNetwork roads = system.Networks[0];

        Assert.Equal(LrsQueries.Ok, (await ask.ToShapeAsync(roads, new RouteAsk("A", Measure: 7), Y2010, CancellationToken.None)).Status);
        Assert.Equal("esriLocatingToPartialMatch", (await ask.ToShapeAsync(roads, new RouteAsk("A", From: 7, To: 99), Y2010, CancellationToken.None)).Status);
        Assert.Equal("esriLocatingCannotFindRoute", (await ask.ToShapeAsync(roads, new RouteAsk("Q", Measure: 7), Y2010, CancellationToken.None)).Status);

        (string status, IReadOnlyList<OnRoute> places) = await ask.NearAsync(roads, null, 12, 0.5, 1, Y2010, CancellationToken.None);
        Assert.Equal(LrsQueries.Several, status);
        Assert.Equal([12, 102], places.Select(p => Math.Round(p.At.M, 6)));

        Assert.Equal(("7+07.12", "m"), await ask.StationAsync(system.EventsOf(Marks)!, "A", 12, Y2010, CancellationToken.None));
        Assert.Equal(12, Assert.Single(await ask.MeasuresAsync(system.EventsOf(Marks)!, "A", "7+07.12", Y2010, CancellationToken.None)).Measure, 6);

        IReadOnlyList<Concurrent> shared = (await ask.ConcurrentAsync(roads, new RouteAsk("A"), Y2010, Y2010, CancellationToken.None)).Shared;
        Assert.Equal(["A 10-20 False", "B 100-110 True"], shared.Select(s => $"{s.Route.Text(LrsField.RouteId)} {s.From:0.##}-{s.To:0.##} {s.IsDominant}"));

        Assert.Equal("Gap 25-30;Overlap 15-18", string.Join(';', (await ask.FaultsAsync(speeds, new RouteAsk("A"), true, true, true, Y2010, CancellationToken.None))
            .Select(f => $"{f.Type} {f.From:0.##}-{f.To:0.##}")));

        IReadOnlyList<Segment> segments = await ask.SegmentsAsync(roads, new RouteAsk("A"), [Speeds, Marks], Y2010, CancellationToken.None);
        Assert.Equal(
            ["0-10 s", "10-10 s m", "10-15 s", "15-18 s", "15-18 t", "18-25 t", "25-30 "],
            segments.Select(s => $"{s.From:0.##}-{s.To:0.##} {string.Join(' ', s.Rows.Where(r => r is not null).Select(r => r!.Text(LrsField.EventId)))}"));

        OnRoute here = (await ask.NearAsync(roads, "A", 9, 0, 0, Y2010, CancellationToken.None)).Places[0];
        (SheetRow crossing, RouteVertex there, bool gap) = (await ask.ReferentAsync(Crossings, here, false, 1, Y2010, CancellationToken.None))!.Value;
        Assert.Equal((5.0, false), (Math.Round(there.M, 6), gap));
        Assert.Equal("C & A", crossing.Text(LrsField.IntersectionName));

        OnNetwork on = (await editor.OnNetworkAsync(roads, new LineString(XySequence.Wrap([22, 0.2, 28, 0.2])), Y2010, 0.5, false, CancellationToken.None))!;
        Assert.Equal(("A", 22.0, 28.0), (on.Route.Text(LrsField.RouteId), Math.Round(on.From, 6), Math.Round(on.To!.Value, 6)));
    }

    [Theory]
    [InlineData("7+05.12", 705.12, "7+05.12")]
    [InlineData("1+234", 1234, "1+234")]
    [InlineData("-0+50.0", -50, "-0+50.0")]
    [InlineData("42.5", 42.5, "42.5")]
    public void A_station_is_read_and_written_the_same(string text, double value, string written)
    {
        (double read, int digits, int decimals) = LrsQueries.ReadStation(text)!.Value;
        Assert.Equal(value, read, 9);
        Assert.Equal(written, LrsQueries.SayStation(read, digits, decimals));
    }

    [Fact]
    public void A_system_is_kept_and_read_back()
    {
        LrsDefinition system = Definition_(new Dictionary<RouteActivity, EventRule> { [RouteActivity.Extend] = EventRule.Cover });
        LrsDefinition read = LrsDefinition.Read(system.Write());
        Assert.Equal(EventRule.Cover, read.EventsOf(Speeds)!.After(RouteActivity.Extend));
        Assert.Equal(EventRule.HonorRouteMeasure, read.EventsOf(Crashes)!.After(RouteActivity.CartoRealign));
        Assert.Equal(system.Write(), read.Write());
    }
}
