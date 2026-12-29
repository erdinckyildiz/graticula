using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Net.WebSockets;
using System.Text.Json.Nodes;
using System.Threading;
using System.Threading.Channels;
using System.Threading.Tasks;
using Graticula.Geometries;
using Graticula.Platform.Catalog;
using Graticula.Platform.Identity;
using Graticula.Platform.Secrets;
using Graticula.Platform.Tenancy;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;

namespace Graticula.Host.Streams;

/// <summary>
/// What a stream's rules need a clock for: feeds read when they are due, sockets kept open, tracks that fell silent, alerts sent
/// to their addresses, and old history deleted — ADR-381 §5.2, §5.5, §5.6.
/// </summary>
/// <remarks>
/// <para>
/// <b>One node of the site does it</b> (<see cref="SiteSingletons.StreamRules"/>); when it stops, another takes over within a
/// pass. What a feed sends goes the way a POST goes, so every node's subscribers get it.
/// </para>
/// <para>
/// <b>It asks on the pollers' pool</b>, not on the one requests use (D-110), and asks less often while no stream has a rule that
/// needs a clock.
/// </para>
/// </remarks>
internal sealed partial class StreamRunner : BackgroundService
{
    /// <summary>How long after each failed delivery the next is tried; after the last the alert stays unsent and says so.</summary>
    internal static readonly TimeSpan[] Backoff = WebhookDeliverer.Backoff;

    private static readonly TimeSpan Busy = TimeSpan.FromSeconds(2);
    private static readonly TimeSpan Idle = TimeSpan.FromSeconds(10);
    private static readonly TimeSpan SilentEvery = TimeSpan.FromSeconds(20);
    private static readonly TimeSpan PruneEvery = TimeSpan.FromHours(1);
    private const int AtOnce = 8;

    private readonly IServiceProvider _services;
    private readonly StreamRulesStore _poll;
    private readonly StreamRulesStore _store;
    private readonly StreamFeedReader _reader;
    private readonly StreamPipeline _pipeline;
    private readonly SecretProtector _protector;
    private readonly SiteSingletons? _site;
    private readonly TimeProvider _clock;
    private readonly ILogger<StreamRunner> _log;
    private readonly bool _allowPrivate;
    private readonly bool _webhooksPrivate;
    private readonly HttpClient _http;
    private readonly SemaphoreSlim _slots = new(AtOnce, AtOnce);

    // Both hold what runs now and nothing that ended: a read takes itself out, and a socket whose rules are gone is stopped.
    private readonly ConcurrentDictionary<Guid, Task> _reads = new();
    private readonly Dictionary<Guid, (long Version, CancellationTokenSource Stop, Task Run)> _sockets = [];

    public StreamRunner(
        IServiceProvider services, StreamRulesStore poll, StreamRulesStore store, StreamFeedReader reader, StreamPipeline pipeline, SecretProtector protector,
        HostSettings settings, TimeProvider clock, ILogger<StreamRunner> log, SiteSingletons? site = null)
    {
        ArgumentNullException.ThrowIfNull(settings);
        (_services, _poll, _store, _reader, _pipeline, _protector, _clock, _log, _site) = (services, poll, store, reader, pipeline, protector, clock, log, site);
        (_allowPrivate, _webhooksPrivate) = (settings.FeedsAllowPrivate, settings.WebhooksAllowPrivate);
        _http = new HttpClient(WebhookTargets.Handler(settings.WebhooksAllowPrivate), disposeHandler: true)
        {
            Timeout = WebhookTargets.RequestTimeout,
            MaxResponseContentBufferSize = 64 * 1024,
        };
        _http.DefaultRequestHeaders.UserAgent.ParseAdd("Graticula-Webhook/1");
    }

    /// <inheritdoc/>
    public override void Dispose()
    {
        _http.Dispose();
        _slots.Dispose();
        base.Dispose();
    }

    /// <inheritdoc/>
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        DateTimeOffset silent = DateTimeOffset.MinValue, pruned = _clock.GetUtcNow() - PruneEvery + TimeSpan.FromMinutes(5);

        while (!stoppingToken.IsCancellationRequested)
        {
            TimeSpan wait = Idle;

            try
            {
                if (_site is null || await _site.LeadsAsync(SiteSingletons.StreamRules, stoppingToken).ConfigureAwait(false))
                {
                    DateTimeOffset now = _clock.GetUtcNow();
                    List<StreamRulesRow> rows = await _poll.TimedAsync(stoppingToken).ConfigureAwait(false);
                    Read(rows, now, stoppingToken);
                    Listen(rows, stoppingToken);

                    if (now - silent >= SilentEvery)
                    {
                        silent = now;
                        await EachAsync(rows.Where(r => r.Rules.Alerts?.Any(a => a.When == "silent") == true), _pipeline.SilentAsync, stoppingToken).ConfigureAwait(false);
                    }

                    int sent = await DeliverAsync(stoppingToken).ConfigureAwait(false);

                    if (now - pruned >= PruneEvery)
                    {
                        pruned = now;
                        await _poll.PruneAsync(stoppingToken).ConfigureAwait(false);
                        await EachAsync(rows.Where(r => r.Rules.History?.Days is not null), ForgetAsync, stoppingToken).ConfigureAwait(false);
                    }

                    wait = rows.Count > 0 || sent > 0 ? Busy : Idle;
                }
                else
                {
                    Listen([], stoppingToken);
                }
            }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
            {
                break;
            }
#pragma warning disable CA1031 // A failed pass is logged and the next is made.
            catch (Exception failed)
#pragma warning restore CA1031
            {
                PassFailed(_log, failed);
            }

            try
            {
                await Task.Delay(wait, stoppingToken).ConfigureAwait(false);
            }
            catch (OperationCanceledException)
            {
                break;
            }
        }

        Listen([], stoppingToken);
        await Task.WhenAll(_reads.Values).ConfigureAwait(false);
    }

    // ------------------------------------------------------------------------------------------------------ in a stream's name

    private delegate Task Work(IServiceProvider services, Document stream, StreamDefinition definition, StreamRulesRow row, CancellationToken cancellation);

    /// <summary>Does something in a stream's organisation, with what the stream is now.</summary>
    private async Task WithAsync(StreamRulesRow row, Work work, CancellationToken cancellation)
    {
        using IDisposable job = TenantScope.EnterJob(row.Tenant);
        using IServiceScope scope = _services.CreateScope();
        IDocumentStore documents = scope.ServiceProvider.GetRequiredService<IDocumentStore>();
        string id = row.Stream.ToString("N");

        if (await documents.FindAsync(id, cancellation).ConfigureAwait(false) is not { } stream
            || await documents.ContentAsync(id, cancellation).ConfigureAwait(false) is not { } content || StreamDefinition.FromUtf8(content) is not { } definition)
        {
            return;
        }

        await work(scope.ServiceProvider, stream, definition, row, cancellation).ConfigureAwait(false);
    }

    private async Task EachAsync(IEnumerable<StreamRulesRow> rows, Work work, CancellationToken cancellation)
    {
        foreach (StreamRulesRow row in rows)
        {
            try
            {
                await WithAsync(row, work, cancellation).ConfigureAwait(false);
            }
#pragma warning disable CA1031 // One stream's failure does not stop the others.
            catch (Exception failed) when (!cancellation.IsCancellationRequested)
#pragma warning restore CA1031
            {
                StreamFailed(_log, row.Stream, failed);
            }
        }
    }

    // ------------------------------------------------------------------------------------------------------ feeds

    private void Read(List<StreamRulesRow> rows, DateTimeOffset now, CancellationToken cancellation)
    {
        foreach (StreamRulesRow row in rows.Where(r => r.Rules.Feed is { IsSocket: false } && r.Next <= now && !_reads.ContainsKey(r.Stream)))
        {
            if (!_slots.Wait(0, cancellation))
            {
                return;
            }

            _reads[row.Stream] = Task.Run(
                async () =>
                {
                    try
                    {
                        if (await _store.TakeTurnAsync(row, now, cancellation).ConfigureAwait(false))
                        {
                            await WithAsync(row, ReadAsync, cancellation).ConfigureAwait(false);
                        }
                    }
#pragma warning disable CA1031 // Said in the log; the feed is read again when it is due.
                    catch (Exception failed)
#pragma warning restore CA1031
                    {
                        if (!cancellation.IsCancellationRequested)
                        {
                            StreamFailed(_log, row.Stream, failed);
                            await FailedAsync(row, "The server could not take in what the address answered.", cancellation).ConfigureAwait(false);
                        }
                    }
                    finally
                    {
                        _reads.TryRemove(row.Stream, out _);
                        _slots.Release();
                    }
                },
                CancellationToken.None);
        }
    }

    private async Task ReadAsync(IServiceProvider services, Document stream, StreamDefinition definition, StreamRulesRow row, CancellationToken cancellation)
    {
        StreamFeed feed = row.Rules.Feed!;
        string? secret = StreamSecrets.Of(row, _protector).Feed;

        try
        {
            if (StreamFeedReader.Check(feed, secret, _allowPrivate, out Uri? url) is { } refused)
            {
                throw new StreamFeedException(refused);
            }

            byte[] body = await _reader.FetchAsync(url!, feed, secret, cancellation).ConfigureAwait(false);

            if (StreamFeedFormat.Rows(body, feed, definition.Wkid, out List<StreamFeedRow> rows) is { } unread)
            {
                throw new StreamFeedException(unread);
            }

            await TakeAsync(services, stream, definition, row, rows, cancellation).ConfigureAwait(false);
        }
        catch (StreamFeedException failed)
        {
            await FailedAsync(row, failed.Message, cancellation).ConfigureAwait(false);
        }
    }

    /// <summary>Sends rows on as the stream's observations, and records how it went.</summary>
    private async Task TakeAsync(
        IServiceProvider services, Document stream, StreamDefinition definition, StreamRulesRow row, List<StreamFeedRow> rows, CancellationToken cancellation)
    {
        StreamFeedRead read = StreamFeedFormat.Observations(rows, row.Rules.Feed!, definition);
        StreamHub hub = services.GetRequiredService<StreamHub>();
        IProjector projector = services.GetRequiredService<IProjector>();
        int skipped = read.Skipped, sent = 0;
        string? reason = read.Reason;

        foreach (StreamIncoming[] batch in read.Observations.Chunk(StreamObservations.MaximumFeatures))
        {
            List<StreamFeature> numbered = await StreamServerEndpoints.NumberAsync(hub, projector, definition, batch, cancellation).ConfigureAwait(false);
            int large = numbered.RemoveAll(f => StreamObservations.ToEsriJson(f, definition.Wkid).Length > StreamObservations.MaximumFeatureBytes);

            if (large > 0)
            {
                skipped += large;
                reason ??= $"An entry is larger than {StreamObservations.MaximumFeatureBytes} bytes.";
            }

            if (numbered.Count > 0)
            {
                sent += (await _pipeline.SendAsync(services, stream, definition, numbered, stream.OwnerName, admitted: false, fed: true, cancellation).ConfigureAwait(false)).Sent;
            }
        }

        await _store.NoteAsync(row.Stream, row.Version, new JsonObject
        {
            ["at"] = _clock.GetUtcNow().ToUnixTimeMilliseconds(),
            ["read"] = rows.Count,
            ["sent"] = sent,
            ["skipped"] = skipped,
            ["reason"] = reason,
            ["error"] = null,
            ["open"] = row.Rules.Feed!.IsSocket ? true : null,
        }, cancellation).ConfigureAwait(false);
    }

    private async Task FailedAsync(StreamRulesRow row, string why, CancellationToken cancellation)
    {
        FeedFailed(_log, row.Stream, why);
        using IDisposable job = TenantScope.EnterJob(row.Tenant);
        await _store.NoteAsync(row.Stream, row.Version, new JsonObject
        {
            ["at"] = _clock.GetUtcNow().ToUnixTimeMilliseconds(), ["error"] = why, ["open"] = row.Rules.Feed!.IsSocket ? false : null,
        }, cancellation).ConfigureAwait(false);
    }

    // ------------------------------------------------------------------------------------------------------ sockets

    /// <summary>Has a socket open for each stream that listens to one, and none for any other.</summary>
    private void Listen(List<StreamRulesRow> rows, CancellationToken cancellation)
    {
        Dictionary<Guid, StreamRulesRow> wanted = rows.Where(r => r.Rules.Feed is { IsSocket: true }).ToDictionary(r => r.Stream);

        foreach ((Guid stream, (long version, CancellationTokenSource stop, Task run)) in _sockets.ToList())
        {
            if (!wanted.TryGetValue(stream, out StreamRulesRow? row) || row.Version != version)
            {
                stop.Cancel();
                _sockets.Remove(stream);
                _ = run.ContinueWith(_ => stop.Dispose(), CancellationToken.None, TaskContinuationOptions.None, TaskScheduler.Default);
            }
        }

        foreach (StreamRulesRow row in wanted.Values.Where(r => !_sockets.ContainsKey(r.Stream)))
        {
            CancellationTokenSource stop = CancellationTokenSource.CreateLinkedTokenSource(cancellation);
            _sockets[row.Stream] = (row.Version, stop, Task.Run(() => HoldAsync(row, stop.Token), CancellationToken.None));
        }
    }

    /// <summary>Keeps one socket open until told to stop, waiting longer after each failure, a minute at the most.</summary>
    private async Task HoldAsync(StreamRulesRow row, CancellationToken cancellation)
    {
        StreamFeed feed = row.Rules.Feed!;
        TimeSpan wait = TimeSpan.FromSeconds(5);

        while (!cancellation.IsCancellationRequested)
        {
            DateTimeOffset opened = _clock.GetUtcNow();

            try
            {
                string? secret = StreamSecrets.Of(row, _protector).Feed;

                if (StreamFeedReader.Check(feed, secret, _allowPrivate, out Uri? url) is { } refused)
                {
                    throw new StreamFeedException(refused);
                }

                using ClientWebSocket socket = await _reader.OpenAsync(url!, feed, secret, cancellation).ConfigureAwait(false);
                await HearAsync(row, socket, cancellation).ConfigureAwait(false);
            }
            catch (OperationCanceledException) when (cancellation.IsCancellationRequested)
            {
                return;
            }
#pragma warning disable CA1031 // Said on the stream's page; the socket is opened again.
            catch (Exception failed)
#pragma warning restore CA1031
            {
                if (failed is not StreamFeedException)
                {
                    StreamFailed(_log, row.Stream, failed);
                }

                try
                {
                    await FailedAsync(row, failed is StreamFeedException ? failed.Message : "The server could not take in what the socket sent.", cancellation).ConfigureAwait(false);
                }
#pragma warning disable CA1031
                catch (Exception)
#pragma warning restore CA1031
                {
                    // The store did not answer either; the wait below comes first.
                }
            }

            wait = _clock.GetUtcNow() - opened > TimeSpan.FromMinutes(1) ? TimeSpan.FromSeconds(5) : TimeSpan.FromSeconds(Math.Min(60, wait.TotalSeconds * 2));

            try
            {
                await Task.Delay(wait, cancellation).ConfigureAwait(false);
            }
            catch (OperationCanceledException)
            {
                return;
            }
        }
    }

    /// <summary>Takes in what a socket sends, a second's worth at a time.</summary>
    private async Task HearAsync(StreamRulesRow row, ClientWebSocket socket, CancellationToken cancellation)
    {
        // Bounded: a socket that sends faster than its observations are taken in waits, as a slow reader makes any sender wait.
        Channel<byte[]> heard = Channel.CreateBounded<byte[]>(new BoundedChannelOptions(2000) { SingleReader = true, SingleWriter = true });
        using CancellationTokenSource end = CancellationTokenSource.CreateLinkedTokenSource(cancellation);

        Task hearing = Task.Run(
            async () =>
            {
                try
                {
                    while (await StreamFeedReader.NextAsync(socket, end.Token).ConfigureAwait(false) is { } message)
                    {
                        await heard.Writer.WriteAsync(message, end.Token).ConfigureAwait(false);
                    }

                    heard.Writer.Complete(new StreamFeedException("The other end closed the connection."));
                }
#pragma warning disable CA1031 // Handed to the reader of the channel, which throws it.
                catch (Exception failed)
#pragma warning restore CA1031
                {
                    heard.Writer.Complete(failed);
                }
            },
            CancellationToken.None);

        try
        {
            StreamFeed feed = row.Rules.Feed!;

            while (await heard.Reader.WaitToReadAsync(cancellation).ConfigureAwait(false))
            {
                List<StreamFeedRow> rows = [];
                string? wrong = null;

                await WithAsync(
                    row,
                    async (services, stream, definition, _, token) =>
                    {
                        while (rows.Count < StreamObservations.MaximumFeatures && heard.Reader.TryRead(out byte[]? message))
                        {
                            if (StreamFeedFormat.Rows(message, feed, definition.Wkid, out List<StreamFeedRow> read) is { } unread)
                            {
                                wrong ??= unread;
                            }

                            rows.AddRange(read);
                        }

                        if (rows.Count > 0)
                        {
                            await TakeAsync(services, stream, definition, row, rows, token).ConfigureAwait(false);
                        }
                        else if (wrong is not null)
                        {
                            await _store.NoteAsync(row.Stream, row.Version, new JsonObject
                            {
                                ["at"] = _clock.GetUtcNow().ToUnixTimeMilliseconds(), ["read"] = 0, ["sent"] = 0, ["skipped"] = 0, ["reason"] = wrong, ["error"] = null, ["open"] = true,
                            }, token).ConfigureAwait(false);
                        }
                    },
                    cancellation).ConfigureAwait(false);

                await Task.Delay(TimeSpan.FromSeconds(1), cancellation).ConfigureAwait(false);
            }

            await heard.Reader.Completion.ConfigureAwait(false);
        }
        finally
        {
            await end.CancelAsync().ConfigureAwait(false);
            await hearing.ConfigureAwait(false);
        }
    }

    // ------------------------------------------------------------------------------------------------------ alerts

    private async Task<int> DeliverAsync(CancellationToken cancellation)
    {
        List<StreamAlertRow> due = await _poll.DueAsync(20, cancellation).ConfigureAwait(false);

        await Parallel.ForEachAsync(due, new ParallelOptions { MaxDegreeOfParallelism = AtOnce, CancellationToken = cancellation }, async (alert, token) =>
        {
            using IDisposable job = TenantScope.EnterJob(alert.Tenant);
            string? error;
            bool again = true;

            try
            {
                (error, again) = await PostAsync(alert, token).ConfigureAwait(false);
            }
#pragma warning disable CA1031 // Why is recorded with the alert.
            catch (Exception failed) when (!token.IsCancellationRequested)
#pragma warning restore CA1031
            {
                error = failed is TaskCanceledException ? $"No answer in {WebhookTargets.RequestTimeout.TotalSeconds:0} seconds."
                    : failed.InnerException is WebhookTargetRefusedException refused ? refused.Message : (failed.InnerException ?? failed).Message;
            }

            DateTimeOffset? next = error is not null && again && alert.Attempts <= Backoff.Length ? _clock.GetUtcNow() + Backoff[alert.Attempts - 1] : null;
            await _store.DeliveredAsync(alert.Id, error is null ? null : error.Length > 500 ? error[..500] : error, next, token).ConfigureAwait(false);

            if (error is not null && next is null)
            {
                NotDelivered(_log, alert.Id, alert.Stream, error);
            }
        }).ConfigureAwait(false);

        return due.Count;
    }

    private async Task<(string? Error, bool Again)> PostAsync(StreamAlertRow alert, CancellationToken cancellation)
    {
        // Where it goes is what the rules say now: a mended address gets what the wrong one did not.
        if (await _store.FindAsync(alert.Stream, cancellation).ConfigureAwait(false) is not { } row
            || row.Rules.Alerts?.FirstOrDefault(a => string.Equals(a.Name, alert.Name, StringComparison.OrdinalIgnoreCase)) is not { Webhook: { } to })
        {
            return ("The alert no longer names an address.", false);
        }

        if (!WebhookTargets.TryCheck(to, _webhooksPrivate, out Uri? url, out string? refused))
        {
            return (refused, true);
        }

        using IServiceScope scope = _services.CreateScope();
        Document? stream = await scope.ServiceProvider.GetRequiredService<IDocumentStore>().FindAsync(alert.Stream.ToString("N"), cancellation).ConfigureAwait(false);

        if (stream is null || await StreamLayers.OwnerAsync(scope.ServiceProvider, stream, cancellation).ConfigureAwait(false) is null)
        {
            return ("The stream's owner is disabled or gone, so nothing is sent for it.", false);
        }

        byte[] body = StreamAlerts.Body(alert, stream.Title, row.Origin);
        using HttpRequestMessage request = new(HttpMethod.Post, url) { Content = new ByteArrayContent(body) };
        request.Content.Headers.ContentType = new MediaTypeHeaderValue("application/json") { CharSet = "utf-8" };

        if (StreamSecrets.Of(row, _protector).Webhook is { } secret)
        {
            request.Headers.TryAddWithoutValidation(WebhookPayload.SignatureHeader, WebhookPayload.Sign(secret, body));
        }

        using HttpResponseMessage answer = await _http.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, cancellation).ConfigureAwait(false);
        return answer.IsSuccessStatusCode ? (null, false) : ($"The address answered {((int)answer.StatusCode).ToString(CultureInfo.InvariantCulture)}.", true);
    }

    // ------------------------------------------------------------------------------------------------------ history

    private async Task ForgetAsync(IServiceProvider services, Document stream, StreamDefinition definition, StreamRulesRow row, CancellationToken cancellation)
    {
        if (row.Rules.History is not { Days: { } days } history || definition.StartTimeField is not { } time)
        {
            return;
        }

        string? wrong = await StreamLayers.OwnerAsync(services, stream, cancellation).ConfigureAwait(false) is { } owner
            ? await StreamLatestWriter.ForgetAsync(services, owner, history.Layer, time, _clock.GetUtcNow().AddDays(-days), cancellation).ConfigureAwait(false)
            : "The stream's owner is disabled or gone, so its history is not trimmed.";

        if (wrong is not null)
        {
            NotForgotten(_log, row.Stream, wrong);
        }
    }

    [LoggerMessage(EventId = 2941, Level = LogLevel.Warning, Message = "The streams' rules could not be looked at; tried again shortly.")]
    private static partial void PassFailed(ILogger logger, Exception failed);

    [LoggerMessage(EventId = 2942, Level = LogLevel.Warning, Message = "Stream {Stream}'s rules could not be carried out.")]
    private static partial void StreamFailed(ILogger logger, Guid stream, Exception failed);

    [LoggerMessage(EventId = 2943, Level = LogLevel.Information, Message = "Stream {Stream}'s feed could not be read: {Why}")]
    private static partial void FeedFailed(ILogger logger, Guid stream, string why);

    [LoggerMessage(EventId = 2944, Level = LogLevel.Warning, Message = "Alert {Alert} of stream {Stream} was not delivered: {Why}")]
    private static partial void NotDelivered(ILogger logger, long alert, Guid stream, string why);

    [LoggerMessage(EventId = 2945, Level = LogLevel.Warning, Message = "Stream {Stream}'s old history was not deleted: {Why}")]
    private static partial void NotForgotten(ILogger logger, Guid stream, string why);
}
