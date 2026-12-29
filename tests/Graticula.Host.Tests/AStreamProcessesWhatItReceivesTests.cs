using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using System.Text.Json;
using Graticula.Geometries;
using Graticula.Host.Streams;
using Xunit;

namespace Graticula.Host.Tests;

/// <summary>ADR-381 §5.4, §5.5: what a stream's rules make of a batch, and what is refused when they are saved.</summary>
public sealed class AStreamProcessesWhatItReceivesTests
{
    private static readonly DateTimeOffset Noon = new(2026, 12, 29, 12, 0, 0, TimeSpan.Zero);
    private static readonly StreamLatest Zones = new("hosted/zones", 0);

    private static readonly StreamDefinition Bare = new(
        [
            new StreamField("id", "esriFieldTypeString", "id", false), new StreamField("pax", "esriFieldTypeInteger", "pax", true),
            new StreamField("at", "esriFieldTypeDate", "at", true),
        ], "esriGeometryPoint", 4326, "id", "at");

    /// <summary>One zone, from longitude 10 to 11 and latitude 0 to 1; null when the layer cannot be read.</summary>
    private sealed class Places(bool readable = true) : IStreamPlaces
    {
        private static readonly StreamPlace East = new("7", new Dictionary<string, object?>(StringComparer.OrdinalIgnoreCase) { ["name"] = "East" });

        public IReadOnlyList<StreamPlace>? At(StreamLatest layer, Geometry geometry) =>
            !readable ? null : geometry.Envelope is { MinX: >= 10 and <= 11, MinY: >= 0 and <= 1 } ? [East] : [];

        public StreamPlace? Of(StreamLatest layer, string id) => id == "7" ? East : null;
    }

    private sealed class Run(StreamRules sent, StreamDefinition? stream = null, bool fed = false)
    {
        private readonly Dictionary<string, StreamTrack> _tracks = new(StringComparer.Ordinal);

        public IStreamPlaces Places { get; set; } = new Places();

        public StreamOutcome Hear(double minute, double lon, double lat = 0.5, long? pax = null, string id = "a", bool timed = true)
        {
            Assert.Null(StreamRules.Tidy(sent, stream ?? Bare, out StreamRules rules, out StreamDefinition with));
            DateTimeOffset at = Noon.AddMinutes(minute);
            StreamFeature feature = new(1, new Point(lon, lat), new Dictionary<string, object?> { ["id"] = id, ["pax"] = pax, ["at"] = timed ? at.ToUnixTimeMilliseconds() : null });
            return StreamEngine.Run(rules, with, [new StreamArrival(feature, lon, lat)], Places, _tracks, at, fed);
        }
    }

    private static StreamRules Alert(StreamAlertRule alert) => new(Alerts: [alert]);

    [Fact]
    public void Speed_heading_and_distance_come_from_the_tracks_last_observation()
    {
        Run run = new(new StreamRules(Motion: new StreamMotion("speed", "kmh", "heading", "moved")));
        Assert.Null(run.Hear(0, 10).Kept[0].Attributes["speed"]);
        IReadOnlyDictionary<string, object?> second = run.Hear(1, 10.01, 0.5).Kept[0].Attributes;
        Assert.InRange((double)second["moved"]!, 1100, 1120);
        Assert.InRange((double)second["speed"]!, 66, 68);
        Assert.InRange((double)second["heading"]!, 89, 91);
        Assert.Null(run.Hear(0.5, 10.02).Kept[0].Attributes["speed"]);
    }

    [Fact]
    public void A_condition_may_use_what_was_computed_and_leaves_the_rest_out()
    {
        Run run = new(new StreamRules(Keep: "full > 50 AND zone = 'East'", Tags: [new StreamTag(Zones, "name", "zone")], Calculate: [new StreamCalculation("full", "pax / 40.0 * 100")]));
        StreamOutcome kept = run.Hear(0, 10.5, pax: 30);
        Assert.Equal(75.0, kept.Kept[0].Attributes["full"]);
        Assert.Equal("East", kept.Kept[0].Attributes["zone"]);
        Assert.Equal(1, run.Hear(1, 10.5, pax: 10).Dropped);
        Assert.Equal(1, run.Hear(2, 12, pax: 30).Dropped);
    }

    [Fact]
    public void Entering_and_leaving_are_said_once_and_a_first_observation_is_neither()
    {
        Run enter = new(Alert(new StreamAlertRule("in", "enter", Area: Zones, AreaName: "name")));
        Assert.Empty(enter.Hear(0, 10.5).Raised);
        Assert.Empty(enter.Hear(1, 9).Raised);
        StreamRaised said = Assert.Single(enter.Hear(2, 10.5).Raised);
        Assert.Equal(("East", "a"), (said.Area, said.Track));
        Assert.Empty(enter.Hear(3, 10.6).Raised);

        Run leave = new(Alert(new StreamAlertRule("out", "leave", Area: Zones, AreaName: "name")));
        Assert.Empty(leave.Hear(0, 10.5).Raised);
        Assert.Equal("East", Assert.Single(leave.Hear(1, 9).Raised).Area);
        Assert.Empty(leave.Hear(2, 9).Raised);
    }

    [Fact]
    public void A_layer_that_cannot_be_read_says_nothing_and_forgets_nothing()
    {
        Run run = new(Alert(new StreamAlertRule("in", "enter", Area: Zones)));
        run.Hear(0, 9);
        run.Places = new Places(readable: false);
        Assert.Empty(run.Hear(1, 10.5).Raised);
        run.Places = new Places();
        Assert.Single(run.Hear(2, 10.5).Raised);
    }

    [Fact]
    public void Staying_inside_is_said_after_its_minutes_and_again_only_after_leaving()
    {
        Run run = new(Alert(new StreamAlertRule("stays", "inside", Area: Zones, AreaName: "name", Minutes: 5)));
        Assert.Empty(run.Hear(0, 10.5).Raised);
        Assert.Empty(run.Hear(4, 10.6).Raised);
        Assert.Equal("East", Assert.Single(run.Hear(5, 10.5).Raised).Area);
        Assert.Empty(run.Hear(20, 10.5).Raised);
        run.Hear(21, 9);
        Assert.Empty(run.Hear(22, 10.5).Raised);
        Assert.Single(run.Hear(27, 10.5).Raised);
    }

    [Fact]
    public void Standing_still_is_measured_from_where_the_track_came_to_rest()
    {
        Run run = new(Alert(new StreamAlertRule("still", "idle", Minutes: 10, Metres: 100)));
        run.Hear(0, 10);
        run.Hear(5, 10.0005);
        Assert.Single(run.Hear(10, 10.0002).Raised);
        Assert.Empty(run.Hear(15, 10.0002).Raised);
        Assert.Empty(run.Hear(16, 10.5).Raised);
        Assert.Single(run.Hear(26, 10.5).Raised);
    }

    [Fact]
    public void A_match_is_said_when_it_begins_and_not_again_while_it_is_quiet()
    {
        Run run = new(Alert(new StreamAlertRule("full", "match", Where: "pax > 30", QuietMinutes: 10)));
        Assert.Single(run.Hear(0, 10, pax: 31).Raised);
        Assert.Empty(run.Hear(1, 10, pax: 35).Raised);
        run.Hear(2, 10, pax: 1);
        Assert.Empty(run.Hear(3, 10, pax: 40).Raised);
        Assert.Single(run.Hear(11, 10, pax: 40).Raised);
    }

    [Fact]
    public void A_late_observation_goes_on_and_changes_nothing()
    {
        Run run = new(Alert(new StreamAlertRule("in", "enter", Area: Zones)));
        run.Hear(0, 9);
        run.Hear(10, 9);
        StreamOutcome late = run.Hear(5, 10.5);
        Assert.Single(late.Kept);
        Assert.Empty(late.Raised);
        Assert.Empty(late.Changed);
    }

    [Fact]
    public void A_feed_that_answers_the_same_again_is_not_sent_again_but_the_track_is_still_there()
    {
        StreamDefinition timeless = Bare with { StartTimeField = null };
        StreamRules rules = new(Feed: new StreamFeed("https://example.com/x"), Alerts: [new StreamAlertRule("still", "idle", Minutes: 10, Metres: 100)]);
        Run run = new(rules, timeless, fed: true);
        Assert.Single(run.Hear(0, 10, timed: false).Kept);
        StreamOutcome again = run.Hear(10, 10, timed: false);
        Assert.Equal((0, 1), (again.Kept.Count, again.Repeated));
        Assert.Single(again.Raised);

        // With a time of its own an older or equal one is not news of any kind.
        Run timed = new(rules, fed: true);
        timed.Hear(5, 10);
        Assert.Equal(1, timed.Hear(4, 10.5).Repeated);
    }

    [Theory]
    [InlineData("""{"keep":"nosuch = 1"}""", "Which observations to keep")]
    [InlineData("""{"calculate":[{"field":"id","expression":"1"}]}""", "names the track")]
    [InlineData("""{"calculate":[{"field":"q","expression":"nosuch + 1"}]}""", "The expression for 'q'")]
    [InlineData("""{"motion":{"speed":"s","heading":"S"}}""", "a field each")]
    [InlineData("""{"motion":{"speed":"id"}}""", "names the track")]
    [InlineData("""{"alerts":[{"name":"a","when":"enter"}]}""", "needs a polygon layer")]
    [InlineData("""{"alerts":[{"name":"a","when":"idle","minutes":5}]}""", "metres")]
    [InlineData("""{"alerts":[{"name":"a","when":"silent"}]}""", "how many minutes")]
    [InlineData("""{"alerts":[{"name":"a","when":"match"}]}""", "needs a condition")]
    [InlineData("""{"alerts":[{"name":"a","when":"match","where":"pax>1"},{"name":"A","when":"match","where":"pax>1"}]}""", "Two alerts")]
    [InlineData("""{"feed":{"url":"https://x.test/","everySeconds":1}}""", "every 10 seconds")]
    [InlineData("""{"feed":{"url":"https://x.test/","headerName":"Host"}}""", "not a header")]
    [InlineData("""{"feed":{"url":"https://x.test/","message":"hi"}}""", "ws://")]
    [InlineData("""{"feed":{"url":"https://x.test/","xField":"lon"}}""", "both the x and the y")]
    [InlineData("""{"feed":{"url":"https://x.test/","map":{"nosuch":"a"}}}""", "no field 'nosuch'")]
    [InlineData("""{"history":{"layer":{"service":"hosted/h","layer":0},"days":0}}""", "1 to 36,500")]
    public void Rules_that_cannot_be_carried_out_are_refused_in_a_sentence(string rules, string why) =>
        Assert.Contains(why, StreamRules.Tidy(StreamRules.Read(rules)!, Bare, out _, out _)!.Message, StringComparison.Ordinal);

    [Fact]
    public void Rules_make_the_fields_they_write_to_and_come_back_as_they_were()
    {
        StreamRules sent = new(Motion: new StreamMotion("speed"), Calculate: [new StreamCalculation("label", "concat(id, '!')")], Tags: [new StreamTag(Zones, "name", "zone")]);
        Assert.Null(StreamRules.Tidy(sent, Bare, out StreamRules tidy, out StreamDefinition with));
        Assert.Equal(["speed", "zone", "label"], with.Fields.Skip(3).Select(f => f.Name));
        Assert.Equal(["esriFieldTypeDouble", "esriFieldTypeString", "esriFieldTypeString"], with.Fields.Skip(3).Select(f => f.Type));
        Assert.Equal(tidy.ToJson(), StreamRules.Read(tidy.ToJson())!.ToJson());
        Assert.True(StreamRules.Read("{}")!.Empty);
    }

    // ------------------------------------------------------------------------------------------------------ feeds

    private static List<StreamFeedRow> Rows(string answer, StreamFeed? feed = null)
    {
        Assert.Null(StreamFeedFormat.Rows(Encoding.UTF8.GetBytes(answer), feed ?? new StreamFeed("https://x.test/"), 4326, out List<StreamFeedRow> rows));
        return rows;
    }

    [Theory]
    [InlineData("""{"ok":true,"data":{"buses":[{"id":"a","pos":{"lng":10.5,"lat":0.5},"pax":3}]}}""")]
    [InlineData("""{"type":"FeatureCollection","features":[{"type":"Feature","geometry":{"type":"Point","coordinates":[10.5,0.5]},"properties":{"id":"a","pax":3}}]}""")]
    [InlineData("""{"features":[{"attributes":{"id":"a","pax":3},"geometry":{"x":10.5,"y":0.5}}]}""")]
    [InlineData("""[{"id":"a","pax":"3","where":{"type":"Point","coordinates":[10.5,0.5]}}]""")]
    [InlineData("{\"id\":\"a\",\"lon\":10.5,\"lat\":0.5,\"pax\":3}\n{\"id\":\"b\",\"lon\":1,\"lat\":2,\"pax\":4}")]
    [InlineData("id;pax;longitude;latitude\r\na;3;10.5;0.5\r\n")]
    [InlineData("""<rss xmlns:g="http://www.georss.org/georss"><channel><item><id>a</id><pax>3</pax><g:point>0.5 10.5</g:point></item></channel></rss>""")]
    public void Every_published_format_reads_into_the_same_observation(string answer)
    {
        StreamFeedRead read = StreamFeedFormat.Observations(Rows(answer), new StreamFeed("https://x.test/"), Bare);
        StreamIncoming first = read.Observations[0];
        Assert.Equal(0, read.Skipped);
        Assert.Equal((10.5, 0.5, 4326), (first.Geometry.Envelope.MinX, first.Geometry.Envelope.MinY, first.Srid));
        Assert.Equal("a", first.Attributes["id"]);
        Assert.Equal(3L, first.Attributes["pax"]);
    }

    [Fact]
    public void A_list_of_lists_is_read_by_position_and_the_map_names_the_fields()
    {
        StreamFeed feed = new("https://x.test/", XField: "2", YField: "3", Map: new Dictionary<string, string> { ["id"] = "0", ["at"] = "1" });
        List<StreamFeedRow> rows = Rows("""{"time":1,"states":[["a",1798545600,10.5,0.5],["b",1798545600,null,null],[null,1,1,1]]}""", feed);
        StreamFeedRead read = StreamFeedFormat.Observations(rows, feed, Bare);
        Assert.Equal(1_798_545_600_000L, Assert.Single(read.Observations).Attributes["at"]);
        Assert.Equal((2, "An entry has no position."), (read.Skipped, read.Reason));
    }

    [Theory]
    [InlineData("<!DOCTYPE html><html></html>", "a web page")]
    [InlineData("<kml></kml>", "not RSS or Atom")]
    [InlineData("{\"a\":", "not JSON")]
    [InlineData("  ", "empty")]
    [InlineData("""{"error":{"code":499,"message":"Token required"}}""", "Token required")]
    public void An_answer_that_is_not_data_is_said_to_be_what_it_is(string answer, string why) =>
        Assert.Contains(why, StreamFeedFormat.Rows(Encoding.UTF8.GetBytes(answer), new StreamFeed("https://x.test/"), 4326, out _), StringComparison.Ordinal);

    [Fact]
    public void An_entity_in_a_feed_is_not_expanded() =>
        Assert.NotNull(StreamFeedFormat.Rows("<!DOCTYPE r [<!ENTITY e SYSTEM \"file:///etc/passwd\">]><rss><item><t>&e;</t></item></rss>"u8.ToArray(), new StreamFeed("https://x.test/"), 4326, out _));

    [Fact]
    public void A_stream_is_guessed_from_what_an_address_answers()
    {
        StreamFeedFormat.Guess guess = StreamFeedFormat.Schema(Rows(
            """[{"Araç No":"A1","seen_at":1798545600,"line":12,"speed":3.5,"lon":10.5,"lat":0.5,"objectid":4},{"Araç No":"A2","seen_at":1798545601,"line":12,"speed":4,"lon":10.6,"lat":0.5,"objectid":5}]"""));
        Assert.Equal(["Arac_No", "seen_at", "line", "speed", "objectid_2"], guess.Fields.Select(f => f.Name));
        Assert.Equal(["esriFieldTypeString", "esriFieldTypeDate", "esriFieldTypeInteger", "esriFieldTypeDouble", "esriFieldTypeInteger"], guess.Fields.Select(f => f.Type));
        Assert.Equal(("Arac_No", "seen_at", "lon", "lat", "esriGeometryPoint"), (guess.TrackIdField, guess.StartTimeField, guess.XField, guess.YField, guess.GeometryType));
    }

    [Theory]
    [InlineData("https://10.0.0.5/x", false, "Graticula:FeedsAllowPrivate")]
    [InlineData("wss://127.0.0.1/x", false, "Graticula:FeedsAllowPrivate")]
    [InlineData("ws://93.184.216.34/x", true, "public address")]
    [InlineData("https://u:p@93.184.216.34/x", false, "user name or password")]
    [InlineData("https://93.184.216.34/x?k={secret}", false, "Enter the feed's secret")]
    [InlineData("file:///etc/passwd", true, "https://")]
    public void An_address_is_held_to_the_outbound_rule(string url, bool allowPrivate, string why) =>
        Assert.Contains(why, StreamFeedReader.Check(new StreamFeed(url), null, allowPrivate, out _), StringComparison.Ordinal);

    [Fact]
    public void A_secret_is_written_into_the_address_escaped()
    {
        Assert.Null(StreamFeedReader.Check(new StreamFeed("wss://93.184.216.34/x?k={secret}"), "a b&c", false, out Uri? url));
        Assert.Equal("wss://93.184.216.34/x?k=a%20b%26c", url!.AbsoluteUri);
    }

    [Fact]
    public void An_alerts_body_carries_the_observation_and_its_place()
    {
        Run run = new(Alert(new StreamAlertRule("full", "match", Where: "pax > 30")));
        StreamRaised raised = Assert.Single(run.Hear(0, 10.5, pax: 31).Raised);
        StreamAlertRow row = new(5, Guid.Empty, Guid.Empty, "full", "match", "a", null, Noon, Noon, StreamAlerts.Detail(raised), "waiting", 1, null);
        using JsonDocument body = JsonDocument.Parse(StreamAlerts.Body(row, "Buses", "https://maps.example"));
        Assert.Equal(31, body.RootElement.GetProperty("attributes").GetProperty("pax").GetInt32());
        Assert.Equal(10.5, body.RootElement.GetProperty("geometry").GetProperty("x").GetDouble());
        Assert.StartsWith("https://maps.example/studio/stream.html?id=", body.RootElement.GetProperty("stream").GetProperty("url").GetString(), StringComparison.Ordinal);
    }
}
