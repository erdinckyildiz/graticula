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
    private readonly Channel<string> _relayed = Channel.CreateBounded<string>(
        new BoundedChannelOptions(10_000) { FullMode = BoundedChannelFullMode.DropOldest, SingleReader = true });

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

    /// <summary>Whether a stream's ingest may take another POST now, per ADR-324 §5.4: 50 a second, a burst of 100.</summary>
    /// <param name="streamId">The stream.</param>
    /// <param name="retryAfter">When to try again, when not.</param>
    /// <returns>True when it may.</returns>
    public bool Admit(string streamId, out TimeSpan retryAfter) =>
        _rates.GetOrAdd(streamId, _ => new RateBucket(50, 100)).TryTake(DateTimeOffset.UtcNow, out retryAfter);

    /// <summary>
    /// Sends observations accepted on this node to this node's subscribers and announces them to the site's others.
    /// </summary>
    /// <param name="streamId">The stream.</param>
    /// <param name="definition">Its definition.</param>
    /// <param name="features">The observations, numbered, in the stream's reference.</param>
    /// <param name="cancellation">Cancellation.</param>
    /// <returns>When this node's subscribers have them queued and the announcements are sent.</returns>
    public async Task PublishAsync(
        string streamId, StreamDefinition definition, IReadOnlyList<StreamFeature> features, CancellationToken cancellation)
    {
        await DeliverAsync(streamId, features, cancellation).ConfigureAwait(false);

        if (Site is not { } site)
        {
            return;
        }

        foreach (string batch in Batches(streamId, features.Select(f => StreamObservations.ToEsriJson(f, definition.Wkid))))
        {
            await site.AnnounceAsync(SiteAnnouncements.Stream, batch, SiteAnnouncements.MaximumStreamDetailBytes).ConfigureAwait(false);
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
        int overhead = Encoding.UTF8.GetByteCount(streamId) + 3; // the bar and the two brackets
        List<byte[]> batch = [];
        int size = overhead;
        foreach (byte[] feature in features)
        {
            int adding = feature.Length + (batch.Count > 0 ? 1 : 0);
            if (batch.Count > 0 && size + adding > SiteAnnouncements.MaximumStreamDetailBytes)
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
            _relayed.Writer.TryWrite(detail);
        }
    }

    /// <inheritdoc/>
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        try
        {
            await foreach (string detail in _relayed.Reader.ReadAllAsync(stoppingToken).ConfigureAwait(false))
            {
                try
                {
                    await DeliverRelayedAsync(detail, stoppingToken).ConfigureAwait(false);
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

    private async Task DeliverRelayedAsync(string detail, CancellationToken cancellation)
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
            if (StreamObservations.FromEsriJson(item, definition) is { } feature)
            {
                features.Add(feature);
            }
        }

        await DeliverAsync(streamId, features, cancellation).ConfigureAwait(false);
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
    }

    [LoggerMessage(EventId = 2930, Level = LogLevel.Warning,
        Message = "Another node's stream observations could not be read here ({Reason}); its subscribers here miss them (ADR-324).")]
    private static partial void NotRelayed(ILogger logger, string reason);
}
