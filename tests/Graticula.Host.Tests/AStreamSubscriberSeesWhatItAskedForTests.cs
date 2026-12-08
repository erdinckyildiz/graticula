using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Threading;
using System.Threading.Tasks;
using Graticula.Geometries;
using Graticula.Host.Streams;
using Microsoft.Extensions.Logging.Abstractions;
using Xunit;

namespace Graticula.Host.Tests;

/// <summary>
/// ADR-324 §5.5, condition 4: a subscriber's where, geometry and outFields filters, its filter messages, and the bound on
/// its queue — a slow subscriber loses its oldest observations, and only its own.
/// </summary>
public sealed class AStreamSubscriberSeesWhatItAskedForTests
{
    private static readonly StreamDefinition Vehicles = AStreamChecksWhatItIsSentTests.Vehicles();

    private static StreamFeature Feature(long oid, string track, double? speed, double x = 29, double y = 41, long? heading = null) =>
        new(oid, new Point(x, y), new Dictionary<string, object?>
        {
            ["track_id"] = track, ["speed"] = speed, ["heading"] = heading, ["observed"] = null, ["unit"] = null,
        });

    private static StreamFilter Where(string clause)
    {
        List<string> errors = [];
        StreamFilter? filter = StreamFilter.All.With(Vehicles, clause, StreamFilter.KeepNode, StreamFilter.Keep, null, errors);
        Assert.Empty(errors);
        return filter!;
    }

    [Theory]
    [InlineData("speed > 10", true)]
    [InlineData("speed <= 10", false)]
    [InlineData("speed != 12.5", false)]
    [InlineData("speed <> 1 AND track_id = 'bus-1'", true)]
    [InlineData("track_id = 'BUS-1'", false)]
    [InlineData("UPPER(track_id) = 'BUS-1'", true)]
    [InlineData("track_id IN ('bus-1', 'bus-2')", true)]
    [InlineData("track_id NOT IN ('bus-1')", false)]
    [InlineData("track_id LIKE 'bus%'", true)]
    [InlineData("track_id LIKE 'b_s-_'", true)]
    [InlineData("track_id LIKE 'car%'", false)]
    [InlineData("heading IS NULL", true)]
    [InlineData("heading IS NOT NULL", false)]
    [InlineData("heading > 0", false)]
    [InlineData("NOT (speed < 5) OR heading = 1", true)]
    [InlineData("speed BETWEEN 10 AND 20", true)]
    [InlineData("objectid = 7", true)]
    [InlineData("1=1", true)]
    public void A_where_clause_is_evaluated_on_each_observation(string clause, bool passes) =>
        Assert.Equal(passes, Where(clause).Passes(Feature(7, "bus-1", 12.5)));

    [Fact]
    public void A_field_may_be_compared_with_another_field()
    {
        StreamDefinition withLimit = Vehicles with
        {
            Fields = [.. Vehicles.Fields, new StreamField("limit", "esriFieldTypeDouble", "Limit", true)],
        };
        List<string> errors = [];
        StreamFilter filter = StreamFilter.All.With(withLimit, "speed > limit", StreamFilter.KeepNode, StreamFilter.Keep, null, errors)!;
        Assert.Empty(errors);

        StreamFeature fast = new(1, new Point(0, 0), new Dictionary<string, object?> { ["track_id"] = "a", ["speed"] = 90.0, ["limit"] = 50.0 });
        StreamFeature slow = new(2, new Point(0, 0), new Dictionary<string, object?> { ["track_id"] = "b", ["speed"] = 30.0, ["limit"] = 50.0 });
        Assert.True(filter.Passes(fast));
        Assert.False(filter.Passes(slow));
    }

    [Theory]
    [InlineData("nosuch = 1", "nosuch")]
    [InlineData("speed * 2 > 10", "functions, arithmetic and casts are not evaluated")]
    [InlineData("speed > 1; drop table x", "cannot be read")]
    public void A_clause_the_stream_cannot_evaluate_is_refused_by_name(string clause, string said)
    {
        List<string> errors = [];
        Assert.Null(StreamFilter.All.With(Vehicles, clause, StreamFilter.KeepNode, StreamFilter.Keep, null, errors));
        Assert.Contains(said, Assert.Single(errors));
    }

    [Fact]
    public void An_envelope_passes_what_it_intersects_and_reads_as_numbers_or_JSON_but_never_as_another_shape()
    {
        Assert.True(StreamFilter.TryReadEnvelope("28,40,30,42", null, out Envelope box, out int? wkid, out _, out _));
        Assert.Null(wkid);
        List<string> errors = [];
        StreamFilter filter = StreamFilter.All.With(Vehicles, StreamFilter.Keep, JsonNode.Parse("{}"), StreamFilter.Keep, box, errors)!;
        Assert.True(filter.Passes(Feature(1, "a", 1, 29, 41)));
        Assert.False(filter.Passes(Feature(2, "b", 1, 31, 41)));

        Assert.True(StreamFilter.TryReadEnvelope("""{"xmin":1,"ymin":2,"xmax":3,"ymax":4,"spatialReference":{"wkid":3857}}""", null, out _, out wkid, out _, out _));
        Assert.Equal(3857, wkid);

        Assert.False(StreamFilter.TryReadEnvelope("""{"rings":[[[0,0],[1,0],[1,1],[0,0]]]}""", null, out _, out _, out _, out string? error));
        Assert.Contains("only an envelope", error);
        Assert.False(StreamFilter.TryReadEnvelope("3,4,1,2", null, out _, out _, out _, out _));
    }

    [Fact]
    public void OutFields_keep_the_object_id_and_the_track_and_refuse_a_field_the_schema_does_not_have()
    {
        List<string> errors = [];
        StreamFilter filter = StreamFilter.All.With(Vehicles, StreamFilter.Keep, StreamFilter.KeepNode, "SPEED", null, errors)!;
        Assert.Equal(["objectid", "speed", "track_id"], filter.OutFields!.OrderBy(f => f, StringComparer.Ordinal));

        Assert.Null(StreamFilter.All.With(Vehicles, StreamFilter.Keep, StreamFilter.KeepNode, "speed,Invalid_Field_Name", null, errors = []));
        Assert.Equal("The field \"Invalid_Field_Name\" does not exist in this Stream Service's schema.", Assert.Single(errors));
    }

    [Fact]
    public async Task A_filter_message_changes_only_the_parts_it_names_clears_those_set_to_null_and_says_what_is_in_force()
    {
        StreamSubscriber subscriber = new("s", 4326, StreamFilter.All);
        ThrowingProjector projector = new();

        JsonObject answer = await Send(subscriber, projector, """{"filter":{"where":"speed > 10","outFields":"speed"}}""");
        Assert.Null(answer["error"]);
        Assert.Equal("speed > 10", answer["filter"]!["where"]!.GetValue<string>());

        // The SDK sends the envelope as a JSON string (measured on 4.34); a part left out stays.
        answer = await Send(subscriber, projector, """{"filter":{"geometry":"{\"xmin\":28,\"ymin\":40,\"xmax\":30,\"ymax\":42}"}}""");
        Assert.Null(answer["error"]);
        Assert.Equal("speed > 10", answer["filter"]!["where"]!.GetValue<string>());
        Assert.Equal(28, answer["filter"]!["geometry"]!["xmin"]!.GetValue<double>());

        answer = await Send(subscriber, projector, """{"filter":{"where":null}}""");
        Assert.False(answer["filter"]!.AsObject().ContainsKey("where"));
        Assert.True(answer["filter"]!.AsObject().ContainsKey("geometry"));

        answer = await Send(subscriber, projector, """{"filter":{"outFields":"Invalid_Field_Name"}}""");
        Assert.Equal("The field \"Invalid_Field_Name\" does not exist in this Stream Service's schema.", answer["error"]![0]!.GetValue<string>());
        Assert.Equal("speed", answer["filter"]!["outFields"]!.GetValue<string>());

        answer = await Send(subscriber, projector, """{"filter":null}""");
        Assert.Empty(answer["filter"]!.AsObject());
        Assert.Same(StreamFilter.All, subscriber.Filter);
    }

    private static Task<JsonObject> Send(StreamSubscriber subscriber, ThrowingProjector projector, string message) =>
        StreamServerEndpoints.FilterMessageAsync(Encoding.UTF8.GetBytes(message), subscriber, Vehicles, projector, CancellationToken.None);

    [Fact]
    public async Task A_full_queue_drops_its_oldest_observations_and_counts_them()
    {
        StreamSubscriber subscriber = new("s", 4326, StreamFilter.All, bound: 3);
        for (int i = 1; i <= 5; i++)
        {
            subscriber.Offer([(byte)i]);
        }

        Assert.Equal(2, subscriber.Dropped);
        Assert.Equal(5, subscriber.Queued);
        subscriber.Complete();
        List<byte> kept = [];
        await foreach (byte[] message in subscriber.Reader.ReadAllAsync())
        {
            kept.Add(message[0]);
        }

        Assert.Equal([3, 4, 5], kept);
    }

    [Fact]
    public async Task A_slow_subscriber_falls_behind_alone_and_each_sees_only_what_its_filter_passes()
    {
        StreamHub hub = new(new ThrowingProjector(), NullLogger<StreamHub>.Instance);
        StreamSubscriber slow = new("s", 4326, StreamFilter.All, bound: 2);
        StreamSubscriber fast = new("s", 4326, Where("speed > 10"));
        StreamSubscriber elsewhere = new("other", 4326, StreamFilter.All);
        hub.Add(slow, Vehicles);
        hub.Add(fast, Vehicles);
        hub.Add(elsewhere, Vehicles);

        await hub.DeliverAsync("s", [.. Enumerable.Range(1, 6).Select(i => Feature(i, "t" + i, i * 3.0))], CancellationToken.None);

        Assert.Equal(4, slow.Dropped);
        Assert.Equal(0, fast.Dropped);
        Assert.Equal(3, fast.Queued); // 12, 15, 18
        Assert.Equal(0, elsewhere.Queued);
        Assert.Equal(2, hub.Subscribers("s"));

        hub.Remove(slow);
        Assert.Equal(1, hub.Subscribers("s"));
    }

    [Fact]
    public void Announcements_are_cut_to_fit_a_NOTIFY_and_carry_every_feature_once()
    {
        StreamFeature big = Feature(1, new string('x', 250), 1);
        byte[][] features = [.. Enumerable.Range(0, 200).Select(i => StreamObservations.ToEsriJson(big with { ObjectId = i }, 4326))];

        List<string> batches = [.. StreamHub.Batches("0123456789abcdef0123456789abcdef", features)];

        Assert.True(batches.Count > 1);
        Assert.All(batches, b => Assert.True(Encoding.UTF8.GetByteCount(b) <= SiteAnnouncements.MaximumStreamDetailBytes, $"{Encoding.UTF8.GetByteCount(b)} bytes"));
        long[] carried = [.. batches.SelectMany(b =>
        {
            using JsonDocument array = JsonDocument.Parse(b[(b.IndexOf('|', StringComparison.Ordinal) + 1)..]);
            return array.RootElement.EnumerateArray().Select(f => f.GetProperty("attributes").GetProperty("objectid").GetInt64()).ToList();
        })];
        Assert.Equal(Enumerable.Range(0, 200).Select(i => (long)i), carried);
    }

    [Fact]
    public void Ingest_takes_a_burst_of_a_hundred_then_fifty_a_second()
    {
        StreamHub.RateBucket bucket = new(50, 100);
        DateTimeOffset now = DateTimeOffset.UnixEpoch;
        Assert.All(Enumerable.Range(0, 100), i => Assert.True(bucket.TryTake(now, out _), $"take {i}"));
        Assert.False(bucket.TryTake(now, out TimeSpan wait));
        Assert.Equal(20, wait.TotalMilliseconds, 3);
        Assert.True(bucket.TryTake(now.AddMilliseconds(20), out _));
        Assert.False(bucket.TryTake(now.AddMilliseconds(20), out _));
    }

    private sealed class ThrowingProjector : IProjector
    {
        public Task<(IReadOnlyList<Geometry> Projected, ProjectionProvenance Provenance)> ProjectAsync(
            IReadOnlyList<Geometry> geometries, int fromSrid, int toSrid, CancellationToken cancellationToken) =>
            throw new InvalidOperationException("Nothing here needs another reference.");

        public Task<IReadOnlyList<Geometry>?> ProjectToDefinitionAsync(
            IReadOnlyList<Geometry> geometries, int fromSrid, string definition, CancellationToken cancellationToken) =>
            throw new InvalidOperationException("Nothing here needs another reference.");

        public Task<IReadOnlyList<Geometry>> GeneralizeAsync(
            IReadOnlyList<Geometry> geometries, int fromSrid, int toSrid, double tolerance, CancellationToken cancellationToken) =>
            throw new InvalidOperationException("Nothing here needs another reference.");

        public Task<bool> KnowsAsync(int srid, CancellationToken cancellationToken) => Task.FromResult(srid == 4326);

        public Task<Envelope?> DomainOfAsync(int srid, CancellationToken cancellationToken) => Task.FromResult<Envelope?>(null);

        public Task<IReadOnlyList<KnownReference>> ReferencesAsync(CancellationToken cancellationToken) =>
            Task.FromResult<IReadOnlyList<KnownReference>>([]);

        public Task<ProjectionProvenance> DescribeAsync(int fromSrid, int toSrid, CancellationToken cancellationToken) =>
            throw new InvalidOperationException("Nothing here needs another reference.");
    }
}
