using System;
using System.Collections.Concurrent;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Npgsql;

namespace Graticula.Host;

/// <summary>
/// Tells a site's other nodes that something one node holds in memory has changed, and hears them say the same —
/// ADR-012 §5 phase 0 item 2.
/// </summary>
/// <remarks>
/// <para>
/// <b>PostgreSQL's <c>LISTEN</c>/<c>NOTIFY</c>, on a channel of its own beside the grants'.</b> A node that changes a
/// tenant, a table's remembered shape, the items' terms and categories, a pin or an image's overviews says so with
/// <see cref="Announce"/>; every node listening reloads the one thing named. The timers each of those already had stay
/// as the backstop for a change nothing announced — a DBA's <c>ALTER TABLE</c>, a missed notification while a listener
/// reconnects — so a lost announcement costs what it cost before this existed, never more.
/// </para>
/// <para>
/// <b>Each payload names the store's schema and the node that sent it.</b> The channel is database-wide, so another
/// deployment's store in the same database is heard too and ignored; and a node ignores its own, having already done
/// what it announced.
/// </para>
/// <para>
/// <b>One connection, outside every pool</b> — a <c>LISTEN</c> belongs to a session — counted with the site's lock
/// connection in the connection budget.
/// </para>
/// </remarks>
internal sealed partial class SiteAnnouncements : BackgroundService
{
    /// <summary>The channel.</summary>
    public const string Channel = "graticula_site";

    /// <summary>A tenant was made, changed or removed: every node reads the tenants again.</summary>
    public const string Tenants = "tenants";

    /// <summary>A layer's remembered shape was forgotten: the detail is its schema, table and geometry column.</summary>
    public const string Shape = "shape";

    /// <summary>Every remembered shape was forgotten.</summary>
    public const string Shapes = "shapes";

    /// <summary>The items' terms of use, categories or favourites changed.</summary>
    public const string Annotations = "annotations";

    /// <summary>A service was pinned or unpinned: every node warms the pinned services now.</summary>
    public const string Pins = "pins";

    /// <summary>An image was registered or changed: the node that builds overviews looks now.</summary>
    public const string Pyramids = "pyramids";

    /// <summary>A layer's cached tiles were emptied: the detail is the layer's id, and every node empties it too.</summary>
    public const string Tiles = "tiles";

    /// <summary>An administrator set a machine's state: the detail is its name, and that machine takes it up now.</summary>
    public const string Machine = "machine";

    /// <summary>
    /// A node is stopping on purpose: the detail is its name, and every other node stops counting it a witness of the store's
    /// failover at once, without reading the store (D-497, ADR-319 §5.4). Sent in the same statement as
    /// <see cref="Machine"/>, so a node of an older version, which does not know this kind, still hears that.
    /// </summary>
    public const string Left = "left";

    /// <summary>A webhook was made, changed or removed: every node forgets which services have one (ADR-266).</summary>
    public const string Webhooks = "webhooks";

    /// <summary>
    /// Observations accepted onto a stream service on another node: the detail is the stream's id, a bar, and a JSON array
    /// of features (ADR-324 §5.6). Taken up in the order heard, by a handler given to <see cref="OnInline"/>.
    /// </summary>
    public const string Stream = "stream";

    /// <summary>
    /// The longest detail a stream's announcement may carry, in UTF-8 bytes: PostgreSQL's payload limit is 8,000 bytes,
    /// and the schema, node and kind go before it (ADR-324 §5.6).
    /// </summary>
    public const int MaximumStreamDetailBytes = 7600;

    /// <summary>
    /// A node whose ear came back asks the others for the stream observations they sent while it was away: the detail is
    /// the asking node's name, a bar, and the Unix milliseconds from which it asks (D-518).
    /// </summary>
    public const string StreamReplay = "stream-replay";

    /// <summary>
    /// One batch sent again for a node that asked: the detail is the asking node's name, a bar, and a <see cref="Stream"/>
    /// detail. Every other node ignores it (D-518).
    /// </summary>
    public const string StreamReplayed = "stream-replayed";

    /// <summary>
    /// A POST to a stream was admitted by a node's rate limit: the detail is the stream's id, and every other node takes
    /// a token from its own bucket for it, so the limit holds for the site (D-517).
    /// </summary>
    public const string StreamAdmitted = "stream-admitted";

    private static readonly TimeSpan Heartbeat = TimeSpan.FromSeconds(30);
    private static readonly TimeSpan Retry = TimeSpan.FromSeconds(5);

    private readonly NpgsqlDataSource _store;
    private readonly string _listenConnection;
    private readonly string _node;
    private readonly ILogger<SiteAnnouncements> _log;
    private readonly ConcurrentDictionary<string, Func<string, Task>> _handlers = new(StringComparer.Ordinal);
    private readonly ConcurrentDictionary<string, Action<string>> _inline = new(StringComparer.Ordinal);
    private string? _schema;
    private long _heard;
    private long _aliveTicks;

    /// <summary>Creates the announcer and its ear.</summary>
    /// <param name="store">The platform store's pool, which sends.</param>
    /// <param name="connectionString">The platform store, for the listening session.</param>
    /// <param name="node">This node's name, which every payload carries.</param>
    /// <param name="log">Where a lost subscription is said.</param>
    public SiteAnnouncements(NpgsqlDataSource store, string connectionString, string node, ILogger<SiteAnnouncements> log)
    {
        ArgumentNullException.ThrowIfNull(store);
        ArgumentException.ThrowIfNullOrWhiteSpace(connectionString);
        ArgumentException.ThrowIfNullOrWhiteSpace(node);
        ArgumentNullException.ThrowIfNull(log);

        _store = store;
        // ADR-319 §5.2: on a primary-and-standby store, the primary — a NOTIFY is never heard on a standby (D-495).
        _listenConnection = Graticula.Platform.Postgres.StoreHosts.ForConnection(new NpgsqlConnectionStringBuilder(connectionString)
        {
            Pooling = false,
            ApplicationName = PoolNames.Of(PoolNames.Site),
        }.ConnectionString);
        _node = node;
        _log = log;
    }

    /// <summary>Whether the ear is connected now.</summary>
    public bool Listening { get; private set; }

    /// <summary>How many announcements from other nodes this node has acted on — for the Site screen and the tests.</summary>
    public long Heard => Interlocked.Read(ref _heard);

    /// <summary>This node's name, as every payload carries it.</summary>
    public string Node => _node;

    /// <summary>
    /// Called when the ear is connected again after it was lost, with the last moment it was known to hear — the last
    /// notification or heartbeat answered on the lost session. What other nodes sent after that may not have been heard
    /// (D-518). Never called for the first connection. Must return at once.
    /// </summary>
    public Action<DateTimeOffset>? Reconnected { get; set; }

    private void MarkAlive() => Interlocked.Exchange(ref _aliveTicks, DateTimeOffset.UtcNow.UtcTicks);

    /// <summary>What to do when another node announces a kind of change.</summary>
    /// <param name="kind">One of this type's constants.</param>
    /// <param name="handler">Given the announcement's detail.</param>
    public void On(string kind, Func<string, Task> handler) => _handlers[kind] = handler;

    /// <summary>
    /// What to do when another node announces a kind of change, called on the listening session's own thread in the
    /// order the announcements arrive — for a kind whose order matters (ADR-324's streams). The handler must return at
    /// once: it holds up every announcement behind it.
    /// </summary>
    /// <param name="kind">One of this type's constants.</param>
    /// <param name="handler">Given the announcement's detail.</param>
    public void OnInline(string kind, Action<string> handler) => _inline[kind] = handler;

    /// <summary>Says to every other node that something changed. Never throws: a lost announcement waits for a timer.</summary>
    /// <param name="kind">One of this type's constants.</param>
    /// <param name="detail">What, where the kind needs it; never a secret, since every listening session hears it.</param>
    /// <param name="maximumDetail">
    /// The longest detail sent, in UTF-8 bytes; a longer one is sent empty. 1,000 for every kind but a stream's
    /// (<see cref="MaximumStreamDetailBytes"/>).
    /// </param>
    public void Announce(string kind, string detail = "", int maximumDetail = 1000) => _ = SendAsync(kind, detail, maximumDetail);

    /// <summary>Says it as <see cref="Announce"/> does, and finishes when the store has taken it — for a caller that measures.</summary>
    /// <param name="kind">One of this type's constants.</param>
    /// <param name="detail">What.</param>
    /// <param name="maximumDetail">The longest detail sent, in UTF-8 bytes.</param>
    /// <returns>When it was sent, or failed and was logged.</returns>
    public Task AnnounceAsync(string kind, string detail, int maximumDetail) => SendAsync(kind, detail, maximumDetail);

    /// <summary>
    /// Says two things in one statement — one round trip and one connection — as <see cref="AnnounceAsync(string, string, int)"/>
    /// says one; the second only when <paramref name="alsoKind"/> is given (D-517: a stream's batch and its admission).
    /// </summary>
    /// <param name="kind">The first kind.</param>
    /// <param name="detail">Its detail.</param>
    /// <param name="maximumDetail">The longest first detail sent, in UTF-8 bytes.</param>
    /// <param name="alsoKind">The second kind, or null for none.</param>
    /// <param name="alsoDetail">Its detail, at most 1,000 bytes.</param>
    /// <returns>When both were sent, or failed and were logged.</returns>
    public Task AnnounceAsync(string kind, string detail, int maximumDetail, string? alsoKind, string alsoDetail) =>
        SendAsync(kind, detail, maximumDetail, alsoKind, alsoDetail);

    private async Task SendAsync(string kind, string detail, int maximumDetail = 1000, string? alsoKind = null, string alsoDetail = "")
    {
        try
        {
            const string One = "pg_notify(@channel, current_schema() || '|' || @node || '|' || @kind || '|' || @detail)";
            await using NpgsqlCommand command = _store.CreateCommand(alsoKind is null
                ? "select " + One
                : "select " + One + ", pg_notify(@channel, current_schema() || '|' || @node || '|' || @kind2 || '|' || @detail2)");
            command.Parameters.AddWithValue("channel", Channel);
            command.Parameters.AddWithValue("node", _node);
            command.Parameters.AddWithValue("kind", kind);
            command.Parameters.AddWithValue("detail", System.Text.Encoding.UTF8.GetByteCount(detail) > maximumDetail ? "" : detail);
            if (alsoKind is not null)
            {
                command.Parameters.AddWithValue("kind2", alsoKind);
                command.Parameters.AddWithValue("detail2", System.Text.Encoding.UTF8.GetByteCount(alsoDetail) > 1000 ? "" : alsoDetail);
            }

            await command.ExecuteNonQueryAsync().ConfigureAwait(false);
        }
#pragma warning disable CA1031
        catch (Exception failure)
#pragma warning restore CA1031
        {
            // The other nodes' timers still bring them round; the change itself has already been made here.
            NotSent(_log, kind, failure.Message);
        }
    }

    /// <inheritdoc/>
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        bool reported = false;

        while (!stoppingToken.IsCancellationRequested)
        {
            try
            {
                await ListenAsync(stoppingToken).ConfigureAwait(false);
            }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
            {
                break;
            }
#pragma warning disable CA1031
            catch (Exception failure)
#pragma warning restore CA1031
            {
                // Broad for the grants listener's reason: this guards the host, and a lost ear costs only freshness.
                if (!reported)
                {
                    Lost(_log, failure.Message);
                    reported = true;
                }
            }
            finally
            {
                Listening = false;
            }

            try
            {
                await Task.Delay(Retry, stoppingToken).ConfigureAwait(false);
            }
            catch (OperationCanceledException)
            {
                break;
            }
        }

        async Task ListenAsync(CancellationToken cancellation)
        {
            // ADR-319 §5.3 on this session too, not only on the pools' (D-495): a returned old primary is passed over.
            await using NpgsqlConnection connection = await Graticula.Platform.Postgres.StoreHosts
                .OpenSessionAsync(_listenConnection, cancellation).ConfigureAwait(false);

            await using (NpgsqlCommand where = new("select current_schema()", connection))
            {
                _schema = (string)(await where.ExecuteScalarAsync(cancellation).ConfigureAwait(false))!;
            }

            connection.Notification += (_, announced) =>
            {
                MarkAlive();
                Dispatch(announced.Payload);
            };

            await using (NpgsqlCommand listen = new($"listen {Channel}", connection))
            {
                await listen.ExecuteNonQueryAsync(cancellation).ConfigureAwait(false);
            }

            long before = Interlocked.Read(ref _aliveTicks);
            MarkAlive();
            Listening = true;

            // D-518: the ear was lost and is back; whatever was sent between the last moment it heard and now was not.
            if (before != 0 && Reconnected is { } reconnected)
            {
                try
                {
                    reconnected(new DateTimeOffset(before, TimeSpan.Zero));
                }
#pragma warning disable CA1031
                catch (Exception failure)
#pragma warning restore CA1031
                {
                    NotActedOn(_log, StreamReplay, failure.Message);
                }
            }

            if (reported)
            {
                Restored(_log);
                reported = false;
            }

            DateTimeOffset checkedAt = DateTimeOffset.UtcNow;

            while (!cancellation.IsCancellationRequested)
            {
                bool heard = await connection.WaitAsync(Heartbeat, cancellation).ConfigureAwait(false);

                // Re-checked against the epoch at least once a heartbeat, quiet or not (D-495): a session that outlived
                // its primary hears nothing, and the check's throw sends the retry to the host the pools now use.
                if (!heard || DateTimeOffset.UtcNow - checkedAt >= Heartbeat)
                {
                    await Graticula.Platform.Postgres.StoreHosts.StillCurrentAsync(connection, _listenConnection).ConfigureAwait(false);

                    if (!heard)
                    {
                        await using NpgsqlCommand alive = new("select 1", connection);
                        await alive.ExecuteScalarAsync(cancellation).ConfigureAwait(false);
                    }

                    MarkAlive();
                    checkedAt = DateTimeOffset.UtcNow;
                }
            }
        }
    }

    private void Dispatch(string payload)
    {
        string[] parts = payload.Split('|', 4);

        if (parts.Length < 4
            || !string.Equals(parts[0], _schema, StringComparison.Ordinal)
            || string.Equals(parts[1], _node, StringComparison.Ordinal))
        {
            return;
        }

        if (_inline.TryGetValue(parts[2], out Action<string>? inline))
        {
            Interlocked.Increment(ref _heard);
            try
            {
                inline(parts[3]);
            }
#pragma warning disable CA1031
            catch (Exception failure)
#pragma warning restore CA1031
            {
                NotActedOn(_log, parts[2], failure.Message);
            }

            return;
        }

        if (!_handlers.TryGetValue(parts[2], out Func<string, Task>? handler))
        {
            return;
        }

        Interlocked.Increment(ref _heard);
        string kind = parts[2];

        _ = Task.Run(async () =>
        {
            try
            {
                await handler(parts[3]).ConfigureAwait(false);
            }
#pragma warning disable CA1031
            catch (Exception failure)
#pragma warning restore CA1031
            {
                NotActedOn(_log, kind, failure.Message);
            }
        });
    }

    [LoggerMessage(EventId = 2512, Level = LogLevel.Warning,
        Message = "Not hearing the site's announcements ({Reason}); what other nodes change reaches this one by its timers "
            + "until the subscription is back. Retrying every five seconds (ADR-012).")]
    private static partial void Lost(ILogger logger, string reason);

    [LoggerMessage(EventId = 2513, Level = LogLevel.Information, Message = "Hearing the site's announcements again (ADR-012).")]
    private static partial void Restored(ILogger logger);

    [LoggerMessage(EventId = 2514, Level = LogLevel.Warning,
        Message = "A '{Kind}' change could not be announced to the site's other nodes ({Reason}); they learn of it by their timers (ADR-012).")]
    private static partial void NotSent(ILogger logger, string kind, string reason);

    [LoggerMessage(EventId = 2515, Level = LogLevel.Warning,
        Message = "Another node's '{Kind}' change could not be taken up here ({Reason}); the timer brings it round (ADR-012).")]
    private static partial void NotActedOn(ILogger logger, string kind, string reason);
}
