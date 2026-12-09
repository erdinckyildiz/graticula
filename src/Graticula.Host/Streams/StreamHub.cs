using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using System.Text.Json;
using System.Threading;
using System.Threading.Channels;
using System.Threading.Tasks;
using Graticula.Geometries;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;

namespace Graticula.Host.Streams;

/// <summary>
/// One subscriber's socket: its queue, its filter and the reference it receives in — ADR-324 §5.5.
/// </summary>
/// <remarks>
/// <b>A queue of its own, bounded, dropping the oldest.</b> A slow client falls behind on its own queue and nobody
/// else's; when the queue is full the oldest observation queued goes, because a stream is a live view and a track's
/// newer observation supersedes the older one. What was dropped is counted.
/// </remarks>
internal sealed class StreamSubscriber
{
    /// <summary>How many observations a subscriber's queue holds before it drops the oldest.</summary>
    public const int QueueBound = 1000;

    private readonly Channel<byte[]> _queue;
    private long _dropped;
    private long _queued;

    /// <summary>Creates a subscriber.</summary>
    /// <param name="streamId">The stream it subscribed to.</param>
    /// <param name="outWkid">The reference it receives features in, fixed for the connection.</param>
    /// <param name="filter">What it asked to see.</param>
    /// <param name="bound">Its queue's bound; <see cref="QueueBound"/> but in a test.</param>
    public StreamSubscriber(string streamId, int outWkid, StreamFilter filter, int bound = QueueBound)
    {
        StreamId = streamId;
        OutWkid = outWkid;
        Filter = filter;
        _queue = Channel.CreateBounded<byte[]>(
            new BoundedChannelOptions(bound) { FullMode = BoundedChannelFullMode.DropOldest, SingleReader = true },
            _ => Interlocked.Increment(ref _dropped));
    }

    /// <summary>The stream.</summary>
    public string StreamId { get; }

    /// <summary>The reference it receives features in.</summary>
    public int OutWkid { get; }

    /// <summary>What it asked to see; replaced whole by a filter message.</summary>
    public StreamFilter Filter { get; set; }

    /// <summary>How many observations its queue dropped because it fell behind.</summary>
    public long Dropped => Interlocked.Read(ref _dropped);

    /// <summary>How many observations were queued for it.</summary>
    public long Queued => Interlocked.Read(ref _queued);

    /// <summary>What its socket sends, in order.</summary>
    public ChannelReader<byte[]> Reader => _queue.Reader;

    /// <summary>Queues a message; when the queue is full the oldest one goes.</summary>
    /// <param name="message">The message.</param>
    public void Offer(byte[] message)
    {
        Interlocked.Increment(ref _queued);
        _queue.Writer.TryWrite(message);
    }

    /// <summary>Stops the queue: the socket's sender finishes.</summary>
    public void Complete() => _queue.Writer.TryComplete();
}

/// <summary>
/// The streams' subscribers on this node, and the way an observation reaches them from here or from another node —
/// ADR-324 §5.5, §5.6.
/// </summary>
internal sealed partial class StreamHub : BackgroundService
{
    private readonly ConcurrentDictionary<string, ConcurrentDictionary<StreamSubscriber, StreamDefinition>> _streams =
        new(StringComparer.Ordinal);

    private readonly ConcurrentDictionary<string, RateBucket> _rates = new(StringComparer.Ordinal);
    private readonly Channel<(string Detail, bool Replayed)> _relayed = Channel.CreateBounded<(string Detail, bool Replayed)>(
        new BoundedChannelOptions(10_000) { FullMode = BoundedChannelFullMode.DropOldest, SingleReader = true });

    /// <summary>How long this node keeps what it announced, to send again to a node whose ear was lost (D-518, INFERRED).</summary>
    public static readonly TimeSpan ReplayWindow = TimeSpan.FromSeconds(60);

    /// <summary>The most announced batches kept for a replay, each at most 7,400 bytes (D-518, INFERRED).</summary>
    public const int ReplayBatches = 512;

    /// <summary>How many observations delivered here are remembered, so a replay does not send one twice (D-518).</summary>
    public const int DeliveredMemory = 4096;

    /// <summary>
    /// How far back of the asking node's last-heard moment a replay reaches, for the two nodes' clocks (D-518, INFERRED).
    /// </summary>
    public static readonly TimeSpan ReplaySkew = TimeSpan.FromSeconds(2);

    /// <summary>
    /// The room a batch leaves in its announcement's detail for the asking node's name when it is sent again (D-518).
    /// </summary>
    public const int ReplayHeadroom = 200;

    private readonly Queue<(DateTimeOffset At, string Detail)> _sent = new();
    private readonly Queue<(string Stream, long ObjectId, string? Track)> _delivered = new();
    private long _replayedFeatures;
    private long _replayRequests;

    private readonly IProjector _projector;
    private readonly ILogger<StreamHub> _log;
    private long _objectIds = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds() * 1024;

    /// <summary>Creates the hub.</summary>
    /// <param name="projector">Projects an observation into a subscriber's reference.</param>
    /// <param name="log">Where a relay that cannot be read is said.</param>
    public StreamHub(IProjector projector, ILogger<StreamHub> log)
    {
        _projector = projector;
        _log = log;
    }

    /// <summary>The site's announcements, when this node is one of several (always, in a server).</summary>
    public SiteAnnouncements? Site { get; set; }

    /// <summary>How many subscribers this node holds on a stream.</summary>
    /// <param name="streamId">The stream.</param>
    /// <returns>The count.</returns>
    public int Subscribers(string streamId) => _streams.TryGetValue(streamId, out var held) ? held.Count : 0;

    /// <summary>Adds a subscriber.</summary>
    /// <param name="subscriber">The subscriber.</param>
    /// <param name="definition">Its stream's definition, as read when it connected.</param>
    public void Add(StreamSubscriber subscriber, StreamDefinition definition) =>
        _streams.GetOrAdd(subscriber.StreamId, _ => new ConcurrentDictionary<StreamSubscriber, StreamDefinition>())[subscriber] = definition;

    /// <summary>Removes a subscriber.</summary>
    /// <param name="subscriber">The subscriber.</param>
    public void Remove(StreamSubscriber subscriber)
    {
        if (_streams.TryGetValue(subscriber.StreamId, out var held))
        {
            held.TryRemove(subscriber, out _);
        }

        subscriber.Complete();
    }

    /// <summary>A new object id, unique on this node and, by starting from the clock, across a site's nodes in practice.</summary>
    public long NextObjectId() => Interlocked.Increment(ref _objectIds);

    /// <summary>
    /// Whether a stream's ingest may take another POST now, per ADR-324 §5.4: 50 a second, a burst of 100, for the site.
    /// </summary>
    /// <remarks>
    /// <b>Site-wide by telling the others (D-517).</b> Each node keeps its own bucket; a POST it admits is announced as
    /// <see cref="SiteAnnouncements.StreamAdmitted"/> — in the same statement as its first batch (<see cref="PublishAsync"/>),
    /// or alone by <see cref="Admitted"/> when it is refused after the door — and every other node takes a token from its
    /// bucket for that stream (<see cref="Charge"/>). So every bucket counts the POSTs the whole site admitted, without a store read on the
    /// request's path. What can still pass the figure is what two nodes admit inside the relay's latency (about a
    /// millisecond, ADR-324 §4), and everything while a node does not hear the site — then its bucket is its own, as before.
    /// </remarks>
    /// <param name="streamId">The stream.</param>
    /// <param name="retryAfter">When to try again, when not.</param>
    /// <returns>True when it may.</returns>
    public bool Admit(string streamId, out TimeSpan retryAfter)
    {
        return _rates.GetOrAdd(streamId, _ => new RateBucket(50, 100)).TryTake(DateTimeOffset.UtcNow, out retryAfter);
    }

    /// <summary>
    /// Tells the site's other nodes this node admitted a POST that published nothing — one refused after the door — so
    /// their buckets pay for it as for one that did (D-517).
    /// </summary>
    /// <param name="streamId">The stream.</param>
    public void Admitted(string streamId) => Site?.Announce(SiteAnnouncements.StreamAdmitted, streamId);

    /// <summary>Another node admitted a POST to a stream: this node's bucket for it pays the token too (D-517).</summary>
    /// <param name="streamId">The stream's id, as the announcement carries it.</param>
    public void Charge(string streamId)
    {
        if (streamId.Length is > 0 and <= 64)
        {
            _rates.GetOrAdd(streamId, _ => new RateBucket(50, 100)).Charge(DateTimeOffset.UtcNow);
        }
    }

    /// <summary>
    /// Sends observations accepted on this node to this node's subscribers and announces them to the site's others.
    /// </summary>
    /// <param name="streamId">The stream.</param>
    /// <param name="definition">Its definition.</param>
    /// <param name="features">The observations, numbered, in the stream's reference.</param>
    /// <param name="cancellation">Cancellation.</param>
    /// <param name="admitted">
    /// True when the POST was admitted by this node's rate limit and the others are to pay its token: said in the first
    /// batch's statement, so it costs no round trip of its own (D-517).
    /// </param>
    /// <returns>When this node's subscribers have them queued and the announcements are sent.</returns>
    public async Task PublishAsync(
        string streamId, StreamDefinition definition, IReadOnlyList<StreamFeature> features, CancellationToken cancellation,
        bool admitted = false)
    {
        await DeliverAsync(streamId, features, cancellation).ConfigureAwait(false);

        if (Site is not { } site)
        {
            return;
        }

        foreach (string batch in Batches(streamId, features.Select(f => StreamObservations.ToEsriJson(f, definition.Wkid))))
        {
            Remember(batch);
            await site.AnnounceAsync(SiteAnnouncements.Stream, batch, SiteAnnouncements.MaximumStreamDetailBytes,
                admitted ? SiteAnnouncements.StreamAdmitted : null, streamId).ConfigureAwait(false);
            admitted = false;
        }

        if (admitted)
        {
            await site.AnnounceAsync(SiteAnnouncements.StreamAdmitted, streamId, 1000).ConfigureAwait(false);
        }
    }

    /// <summary>How many observations this node received again after its ear was lost and found (D-518).</summary>
    public long ReplayedFeatures => Interlocked.Read(ref _replayedFeatures);

    /// <summary>How many times this node asked the others to send again what it may have missed (D-518).</summary>
    public long ReplayRequests => Interlocked.Read(ref _replayRequests);

    /// <summary>Keeps an announced batch for <see cref="ReplayWindow"/>, at most <see cref="ReplayBatches"/> of them.</summary>
    private void Remember(string batch)
    {
        DateTimeOffset now = DateTimeOffset.UtcNow;
        lock (_sent)
        {
            _sent.Enqueue((now, batch));
            while (_sent.Count > ReplayBatches || (_sent.Count > 0 && now - _sent.Peek().At > ReplayWindow))
            {
                _sent.Dequeue();
            }
        }
    }

    /// <summary>
    /// This node's ear came back after it was lost (D-518): asks the site's other nodes to send again what they announced
    /// since <paramref name="lastHeard"/>, less <see cref="ReplaySkew"/>. Nothing is asked when nobody here subscribes.
    /// </summary>
    /// <param name="lastHeard">The last moment the lost session was known to hear.</param>
    public void AskReplay(DateTimeOffset lastHeard)
    {
        if (Site is not { } site || _streams.Values.All(held => held.IsEmpty))
        {
            return;
        }

        Interlocked.Increment(ref _replayRequests);
        long since = (lastHeard - ReplaySkew).ToUnixTimeMilliseconds();
        site.Announce(SiteAnnouncements.StreamReplay,
            site.Node + "|" + since.ToString(System.Globalization.CultureInfo.InvariantCulture));
    }

    /// <summary>
    /// Another node asked for what was announced since a moment (D-518): each batch this node announced since then, still
    /// kept, is sent again addressed to it.
    /// </summary>
    /// <param name="detail">The asking node's name, a bar, Unix milliseconds.</param>
    /// <returns>When the batches are sent.</returns>
    public async Task ReplayAskedAsync(string detail)
    {
        int bar = detail.LastIndexOf('|');
        if (Site is not { } site || bar <= 0
            || !long.TryParse(detail.AsSpan(bar + 1), System.Globalization.NumberStyles.Integer, System.Globalization.CultureInfo.InvariantCulture, out long sinceMs))
        {
            return;
        }

        string asking = detail[..bar];
        DateTimeOffset since = DateTimeOffset.FromUnixTimeMilliseconds(sinceMs);
        List<string> again;
        lock (_sent)
        {
            again = [.. _sent.Where(s => s.At >= since).Select(s => s.Detail)];
        }

        foreach (string batch in again)
        {
            await site.AnnounceAsync(SiteAnnouncements.StreamReplayed, asking + "|" + batch, SiteAnnouncements.MaximumStreamDetailBytes)
                .ConfigureAwait(false);
        }
    }

    /// <summary>A batch sent again (D-518): taken when it is addressed to this node, queued as a relayed one marked replayed.</summary>
    /// <param name="detail">The asking node's name, a bar, a stream detail.</param>
    public void HeardReplay(string detail)
    {
        if (Site is not { } site || !detail.StartsWith(site.Node + "|", StringComparison.Ordinal))
        {
            return;
        }

        string batch = detail[(site.Node.Length + 1)..];
        int bar = batch.IndexOf('|', StringComparison.Ordinal);
        if (bar > 0 && Subscribers(batch[..bar]) > 0)
        {
            _relayed.Writer.TryWrite((batch, true));
        }
    }

    /// <summary>
    /// The announcements a set of features is cut into: <c>{id}|[feature,…]</c>, each at most
    /// <see cref="SiteAnnouncements.MaximumStreamDetailBytes"/> in UTF-8.
    /// </summary>
    /// <param name="streamId">The stream.</param>
    /// <param name="features">Each feature's JSON, each at most <see cref="StreamObservations.MaximumFeatureBytes"/>.</param>
    /// <returns>The details to announce.</returns>
    internal static IEnumerable<string> Batches(string streamId, IEnumerable<byte[]> features)
    {
        // D-518: a batch may be sent again with the asking node's name before it, so it leaves room for one.
        const int Limit = SiteAnnouncements.MaximumStreamDetailBytes - ReplayHeadroom;
        int overhead = Encoding.UTF8.GetByteCount(streamId) + 3; // the bar and the two brackets
        List<byte[]> batch = [];
        int size = overhead;
        foreach (byte[] feature in features)
        {
            int adding = feature.Length + (batch.Count > 0 ? 1 : 0);
            if (batch.Count > 0 && size + adding > Limit)
            {
                yield return streamId + "|" + StreamObservations.ArrayOf(batch);
                batch = [];
                size = overhead;
                adding = feature.Length;
            }

            batch.Add(feature);
            size += adding;
        }

        if (batch.Count > 0)
        {
            yield return streamId + "|" + StreamObservations.ArrayOf(batch);
        }
    }

    /// <summary>Takes another node's announcement: queued at once, delivered in order by <see cref="ExecuteAsync"/>.</summary>
    /// <param name="detail">The announcement's detail.</param>
    public void Heard(string detail)
    {
        int bar = detail.IndexOf('|', StringComparison.Ordinal);

        // Nobody here is subscribed to it: nothing to parse.
        if (bar > 0 && Subscribers(detail[..bar]) > 0)
        {
            _relayed.Writer.TryWrite((detail, false));
        }
    }

    /// <inheritdoc/>
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        try
        {
            await foreach ((string detail, bool replayed) in _relayed.Reader.ReadAllAsync(stoppingToken).ConfigureAwait(false))
            {
                try
                {
                    await DeliverRelayedAsync(detail, replayed, stoppingToken).ConfigureAwait(false);
                }
#pragma warning disable CA1031
                catch (Exception failure) when (failure is not OperationCanceledException)
#pragma warning restore CA1031
                {
                    // One unreadable announcement costs its observations, never the relay.
                    NotRelayed(_log, failure.Message);
                }
            }
        }
        catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
        {
        }
    }

    private async Task DeliverRelayedAsync(string detail, bool replayed, CancellationToken cancellation)
    {
        int bar = detail.IndexOf('|', StringComparison.Ordinal);
        string streamId = detail[..bar];
        if (!_streams.TryGetValue(streamId, out var held) || held.IsEmpty)
        {
            return;
        }

        StreamDefinition definition = held.Values.First();
        using JsonDocument batch = JsonDocument.Parse(detail.AsMemory(bar + 1));
        List<StreamFeature> features = [];
        foreach (JsonElement item in batch.RootElement.EnumerateArray())
        {
            if (StreamObservations.FromEsriJson(item, definition) is { } feature
                && (!replayed || !AlreadyOvertaken(streamId, feature, definition)))
            {
                features.Add(feature);
            }
        }

        if (replayed)
        {
            Interlocked.Add(ref _replayedFeatures, features.Count);
        }

        await DeliverAsync(streamId, features, cancellation).ConfigureAwait(false);
    }

    private static string? TrackOf(StreamFeature feature, StreamDefinition? definition) =>
        definition?.Field(definition.TrackIdField)?.Name is { } field && feature.Attributes.TryGetValue(field, out object? value) && value is not null
            ? Convert.ToString(value, System.Globalization.CultureInfo.InvariantCulture)
            : null;

    /// <summary>
    /// Whether a feature sent again was delivered here already, or its track has a newer observation delivered here — in
    /// either case its subscribers are not sent it (D-518).
    /// </summary>
    private bool AlreadyOvertaken(string streamId, StreamFeature feature, StreamDefinition definition)
    {
        string? track = TrackOf(feature, definition);
        lock (_delivered)
        {
            foreach ((string stream, long objectId, string? seenTrack) in _delivered)
            {
                if (string.Equals(stream, streamId, StringComparison.Ordinal)
                    && (objectId == feature.ObjectId || (track is not null && objectId > feature.ObjectId && string.Equals(seenTrack, track, StringComparison.Ordinal))))
                {
                    return true;
                }
            }
        }

        return false;
    }

    /// <summary>Queues observations for each of this node's subscribers to a stream that its filter passes.</summary>
    /// <param name="streamId">The stream.</param>
    /// <param name="features">The observations, in the stream's reference.</param>
    /// <param name="cancellation">Cancellation.</param>
    /// <returns>When they are queued.</returns>
    internal async Task DeliverAsync(string streamId, IReadOnlyList<StreamFeature> features, CancellationToken cancellation)
    {
        if (features.Count == 0 || !_streams.TryGetValue(streamId, out var held) || held.IsEmpty)
        {
            return;
        }

        // D-518: what reached this node's subscribers, so a replay sends none of it again nor an older one of its track.
        StreamDefinition? known = held.Values.FirstOrDefault();
        lock (_delivered)
        {
            foreach (StreamFeature feature in features)
            {
                _delivered.Enqueue((streamId, feature.ObjectId, TrackOf(feature, known)));
                if (_delivered.Count > DeliveredMemory)
                {
                    _delivered.Dequeue();
                }
            }
        }

        foreach (IGrouping<int, KeyValuePair<StreamSubscriber, StreamDefinition>> group in held.GroupBy(h => h.Key.OutWkid))
        {
            int streamWkid = group.First().Value.Wkid;
            IReadOnlyList<Geometry> geometries = features.Select(f => f.Geometry).ToList();
            if (group.Key != streamWkid)
            {
                (geometries, _) = await _projector.ProjectAsync(geometries, streamWkid, group.Key, cancellation).ConfigureAwait(false);
            }

            foreach ((StreamSubscriber subscriber, _) in group)
            {
                StreamFilter filter = subscriber.Filter;
                for (int i = 0; i < features.Count; i++)
                {
                    if (filter.Passes(features[i]))
                    {
                        subscriber.Offer(StreamObservations.ToEsriJson(
                            features[i] with { Geometry = geometries[i] }, group.Key, filter.OutFields));
                    }
                }
            }
        }
    }

    /// <summary>A token bucket: <c>rate</c> a second, up to <c>burst</c> at once.</summary>
    internal sealed class RateBucket(double rate, double burst)
    {
        private readonly object _gate = new();
        private readonly double _burst = burst;
        private double _tokens = burst;
        private DateTimeOffset _at = DateTimeOffset.MinValue;

        public bool TryTake(DateTimeOffset now, out TimeSpan retryAfter)
        {
            lock (_gate)
            {
                if (_at != DateTimeOffset.MinValue)
                {
                    _tokens = Math.Min(_burst, _tokens + ((now - _at).TotalSeconds * rate));
                }

                _at = now;
                if (_tokens >= 1)
                {
                    _tokens--;
                    retryAfter = TimeSpan.Zero;
                    return true;
                }

                retryAfter = TimeSpan.FromSeconds((1 - _tokens) / rate);
                return false;
            }
        }

        /// <summary>
        /// Takes a token another node has already spent, refused or not: the bucket may go below zero, down to minus its
        /// burst, so what the site admitted is paid back before this node admits again (D-517).
        /// </summary>
        public void Charge(DateTimeOffset now)
        {
            lock (_gate)
            {
                if (_at != DateTimeOffset.MinValue)
                {
                    _tokens = Math.Min(_burst, _tokens + ((now - _at).TotalSeconds * rate));
                }

                _at = now;
                _tokens = Math.Max(-_burst, _tokens - 1);
            }
        }
    }

    [LoggerMessage(EventId = 2930, Level = LogLevel.Warning,
        Message = "Another node's stream observations could not be read here ({Reason}); its subscribers here miss them (ADR-324).")]
    private static partial void NotRelayed(ILogger logger, string reason);
}
