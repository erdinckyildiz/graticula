using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Graticula.Features;
using Graticula.Geometries;
using Graticula.Host.Quality;
using Microsoft.Extensions.Logging.Abstractions;
using Xunit;

namespace Graticula.Host.Tests;

/// <summary>A data quality rule is read, and finds what breaks it and nothing else — ADR-403.</summary>
public sealed class AQualityRuleFindsWhatBreaksItTests
{
    private static readonly LayerDescription Layer = new(
        [
            new FieldDescription("code", FieldType.Text, true, 20),
            new FieldDescription("size", FieldType.Double, true, null),
            new FieldDescription("built", FieldType.Date, true, null),
            new FieldDescription("repaired", FieldType.Date, true, null),
        ],
        null);

    private static readonly FeatureSchema Names = new(["code", "size", "built", "repaired"]);

    private static (QualityRule? Rule, string? Why) Read(string rule)
    {
        (QualityDefinition? check, string? why) = QualityDefinition.Read(
            $$"""{"rules":[{"id":"r","name":"N","layer":{"service":"s","layer":0},{{rule}}}]}""");
        return (check?.Rules[0], why);
    }

    private static string[] Broken(string rule, IReadOnlySet<string>? there, params object?[][] rows)
    {
        QualityValues values = new(Read(rule).Rule!, Layer, there);
        return [.. rows.SelectMany((r, i) => values.Look(new Feature((i + 1).ToString(CultureInfo.InvariantCulture), null, Names, [.. r, .. new object?[4 - r.Length]]))).Select(f => f.Feature)];
    }

    [Theory]
    [InlineData("\"kind\":\"required\",\"field\":\"code\"", new[] { "", null, "  ", "A" }, "1,2,3")]
    [InlineData("\"kind\":\"length\",\"field\":\"code\",\"max\":\"3\"", new[] { "abc", "abcd", null }, "2")]
    [InlineData("\"kind\":\"list\",\"field\":\"code\",\"values\":[\"A\",\"B\"]", new[] { "A", "C", "b", null }, "2,3")]
    [InlineData("\"kind\":\"pattern\",\"field\":\"code\",\"pattern\":\"[A-Z]+-[0-9]+\"", new[] { "TR-01", "xTR-01", "TR-" }, "2,3")]
    [InlineData("\"kind\":\"pattern\",\"field\":\"code\",\"pattern\":\"email\"", new[] { "a@b.co", "a.b" }, "2")]
    [InlineData("\"kind\":\"unique\",\"fields\":[\"code\"]", new[] { "A", "B", "A", null, null, "A" }, "1,3,6")]
    public void ATextIsHeldToItsRule(string rule, string?[] values, string broken) =>
        Assert.Equal(broken, string.Join(',', Broken(rule, null, [.. values.Select(v => new object?[] { v })])));

    [Fact]
    public void NumbersAndDatesAreComparedAsWhatTheyAre()
    {
        Assert.Equal(["2", "3"], Broken("\"kind\":\"range\",\"field\":\"size\",\"min\":\"2\",\"max\":\"10\"", null, [null, 9d], [null, 10.5], [null, 1d], [null, null]));
        DateTimeOffset may = new(2026, 5, 1, 0, 0, 0, TimeSpan.Zero);
        Assert.Equal(["2"], Broken("\"kind\":\"compare\",\"field\":\"built\",\"compare\":\"<=\",\"other\":\"repaired\"", null, [null, null, may, may], [null, null, may.AddDays(1), may], [null, null, may, null]));
        Assert.Equal(["2"], Broken("\"kind\":\"related\",\"field\":\"code\",\"against\":{\"service\":\"z\"},\"againstField\":\"id\"", new HashSet<string> { "A" }, ["A"], ["B"], [null]));
    }

    [Theory]
    [InlineData("\"kind\":\"sideways\"", "kind that is not known")]
    [InlineData("\"kind\":\"required\"", "needs 'field'")]
    [InlineData("\"kind\":\"range\",\"field\":\"size\"", "smallest or a largest")]
    [InlineData("\"kind\":\"pattern\",\"field\":\"code\",\"pattern\":\"(\"", "cannot be read")]
    [InlineData("\"kind\":\"compare\",\"field\":\"size\",\"other\":\"size\",\"compare\":\"~\"", "compares with")]
    public void ARuleThatCannotBeKeptSaysWhy(string rule, string why) => Assert.Contains(why, Read(rule).Why, StringComparison.Ordinal);

    [Fact]
    public void AScheduleKeepsItsHourWhereItIsSaid()
    {
        // Windows without ICU, as this test host is, has only its own names.
        TimeZoneInfo berlin = TimeZoneInfo.FindSystemTimeZoneById(OperatingSystem.IsWindows() ? "W. Europe Standard Time" : "Europe/Berlin");
        Runs.RunSchedule weekly = new("week", new TimeOnly(2, 0), 1, berlin);
        Assert.Equal(new DateTimeOffset(2027, 1, 4, 1, 0, 0, TimeSpan.Zero), weekly.NextAfter(new DateTimeOffset(2027, 1, 2, 12, 0, 0, TimeSpan.Zero)));

        // 28 March 2027: two o'clock is left out, so it is three.
        Runs.RunSchedule daily = new("day", new TimeOnly(2, 0), 1, berlin);
        Assert.Equal(new DateTimeOffset(2027, 3, 28, 1, 0, 0, TimeSpan.Zero), daily.NextAfter(new DateTimeOffset(2027, 3, 27, 12, 0, 0, TimeSpan.Zero)));
    }

    private static QualityShapes.Shape Of(string id, Geometry shape) => new(id, shape, shape.Envelope);

    private static QualityShapes.Shape Square(string id, double x, double y, double side) => Of(id, new Polygon(new LinearRing(
        XySequence.Wrap([x, y, x + side, y, x + side, y + side, x, y + side, x, y])), []));

    private static QualityShapes.Shape Line(string id, params double[] at) => Of(id, new LineString(XySequence.Wrap(at)));

    private static async Task<string> Shapes(string rule, List<QualityShapes.Shape> own, List<QualityShapes.Shape>? against = null)
    {
        await using GeometryWorkerPool pool = new(GeometryWorkerPool.ExecutableBesideThisOne(), workers: 1, NullLoggerFactory.Instance);
        (List<QualityFault> faults, bool more) = await new QualityShapes(pool, 5254, new SpatialUnit("metres", 1)).LookAsync(Read(rule).Rule!, own, against, 100, CancellationToken.None);
        Assert.False(more);
        return string.Join(' ', faults.Select(f => f.Other is null ? f.Feature : $"{f.Feature}+{f.Other}"));
    }

    [Fact]
    public async Task NeighboursShareAnEdgeWithoutOverlapping()
    {
        // The third is 0.1 mm into the second: the way a parcel's corner is rounded when it is stored.
        List<QualityShapes.Shape> parcels = [Square("1", 0, 0, 10), Square("2", 10, 0, 10), Square("3", 19.9999, 0, 10), Square("4", 25, 0, 10)];
        Assert.Equal("3+4", await Shapes("\"kind\":\"overlap\"", parcels));
        Assert.Equal(string.Empty, await Shapes("\"kind\":\"overlap\",\"distance\":60", parcels));
    }

    [Fact]
    public async Task ABrokenOutlineAndALooseEndAreFound()
    {
        Assert.Equal("2", await Shapes("\"kind\":\"valid\"",
            [Square("1", 0, 0, 10), Of("2", new Polygon(new LinearRing(XySequence.Wrap([0, 0, 10, 10, 10, 0, 0, 10, 0, 0])), []))]));
        List<QualityShapes.Shape> pipes = [Line("1", 0, 0, 10, 0), Line("2", 10, 0, 10, 10, 0, 0.3), Line("3", 50, 0, 60, 0)];
        Assert.Equal("1 2 3 3", await Shapes("\"kind\":\"loose\"", pipes));
        Assert.Equal("3 3", await Shapes("\"kind\":\"loose\",\"distance\":0.5", pipes));
    }

    [Fact]
    public async Task AnotherLayerIsHeldAgainstIt()
    {
        List<QualityShapes.Shape> valves = [Of("1", new Point(5, 5)), Of("2", new Point(13, 5))], zone = [Square("z", 0, 0, 10)];
        Assert.Equal("2", await Shapes("\"kind\":\"within\",\"against\":{\"service\":\"z\"}", valves, zone));
        Assert.Equal(string.Empty, await Shapes("\"kind\":\"near\",\"distance\":5,\"against\":{\"service\":\"z\"}", valves, zone));
        Assert.Equal("2", await Shapes("\"kind\":\"near\",\"distance\":2,\"against\":{\"service\":\"z\"}", valves, zone));
        Assert.Equal("1+z", await Shapes("\"kind\":\"apart\",\"against\":{\"service\":\"z\"}", valves, zone));
        Assert.Equal("1+z 2+z", await Shapes("\"kind\":\"apart\",\"distance\":4,\"against\":{\"service\":\"z\"}", valves, zone));
    }
}
