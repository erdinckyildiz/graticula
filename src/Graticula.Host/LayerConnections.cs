using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Graticula.Features;
using Graticula.Platform.Admin;
using Graticula.Platform.Catalog;
using Graticula.Platform.Postgres;
using Graticula.Providers.DuckDb;
using Graticula.Providers.PostGis;
using Graticula.Tiles;
using Npgsql;

namespace Graticula.Host;

/// <summary>
/// One connection pool per data source, shared by every layer that uses it.
/// </summary>
/// <remarks>
/// <para>
/// <b>Per data source, not per layer</b> — ADR-007 §4.8. A hundred layers over
/// one database is one pool, because the database's connection limit is the
/// scarce thing and it does not care how many services we have published on top.
/// Pooling per layer is the arithmetic that killed the process-per-service model.
/// </para>
/// <para>
/// <b>Two of the four things this did not do are done, and the other two are not.</b> The list was
/// shrink-to-zero when idle (§4.8), a global cap per worker, the circuit breaker N3 asked for, and the
/// quiesce path that lets a DBA run DDL without us holding their table open (§5b) — *each a real
/// requirement with a number attached that nobody has measured*. **Q-04 measured them on 2026-08-19**
/// ([connection-budget](../../benchmarks/connection-budget/RESULTS.md)): shrink-to-zero turned out to
/// already work, from Npgsql's own pruning rather than from anything here — 79 backends to zero in 184
/// seconds — and the cap is now <see cref="ConnectionBudget"/>, bounding requests per source and per
/// worker, which bounds the pools because a request holds at most one connection from a source at a
/// time. **The circuit breaker landed 2026-08-23** — <see cref="SourceBreaker"/>, after
/// [D-131](../../docs/architecture-debt.md) measured what its absence cost: 8.0 seconds a
/// refusal during an outage, every one of them holding a connection for its whole four
/// seconds. **Still absent: quiesce.** And the floor on an idle server is not
/// zero but eight, held open by our own job polling, which is D-110 and which a request budget cannot
/// reach.
/// </para>
/// </remarks>
/// <summary>
/// Where a feature source for a layer comes from.
/// </summary>
/// <remarks>
/// Extracted so <see cref="ServiceContexts"/> can be tested for how many times
/// it asks, which is the whole of what that class does. Testing it against a
/// real pool would test PostgreSQL's ability to answer the same question twice.
/// </remarks>
internal interface IServiceSources
{
    /// <summary>A feature source for one layer.</summary>
    /// <param name="layer">The layer.</param>
    /// <returns>The source.</returns>
    IFeatureSource SourceFor(PublishedLayer layer);
}

internal sealed class LayerConnections : IServiceSources, IDisposable
{
    private readonly ConnectionBudget _budget;
    private readonly SourceBreaker _breaker;
    private readonly SourceQuiesce? _quiesce;

    /// <summary>Creates the pool cache.</summary>
    /// <param name="budget">ADR-007 §4.8's bound on how much of a database this worker asks for.</param>
    /// <param name="breaker">§4.8's N3, which was the last of that section's four still absent.</param>
    /// <param name="quiesce">
    /// §4.8's fifth bullet, which was the actual last one — ADR-059.
    /// <para>
    /// <b>Optional, so the tests that build this directly do not have to care.</b> They are about
    /// pooling and the budget; a null register is a process where nothing is ever quiesced.
    /// </para>
    /// </param>
    /// <param name="geoParquet">
    /// The folders a GeoParquet layer is read from — ADR-066. Optional for the same reason, and a
    /// layer on a folder asked of a process without it is refused by name.
    /// </param>
    /// <param name="projector">The datastore's projector, which a GeoParquet layer projects through.</param>
    /// <param name="tiles">
    /// The tile cache a successful edit empties for its layer — ADR-069. Optional for the same
    /// reason as the others: a process without one has no tiles to go stale.
    /// </param>
    /// <param name="engine">The geometry engine a GeoParquet layer decides its wider relations with — D-263.</param>
    public LayerConnections(
        ConnectionBudget budget,
        SourceBreaker breaker,
        SourceQuiesce? quiesce = null,
        GeoParquetSources? geoParquet = null,
        Graticula.Geometries.IProjector? projector = null,
        ITileCache? tiles = null,
        Graticula.Geometries.IGeometryEngine? engine = null)
    {
        ArgumentNullException.ThrowIfNull(budget);
        ArgumentNullException.ThrowIfNull(breaker);

        _budget = budget;
        _breaker = breaker;
        _quiesce = quiesce;
        _geoParquet = geoParquet;
        _projector = projector;
        _tiles = tiles;
        _engine = engine;
    }

    /// <summary>The geometry engine a GeoParquet layer decides its wider relations with — D-263.</summary>
    private readonly Graticula.Geometries.IGeometryEngine? _engine;

    private readonly ITileCache? _tiles;

    /// <summary>
    /// The tiling scheme of a service, by its id, or null when it cannot be found — ADR-101 condition 4: an edit empties
    /// only the tiles it reached, in that scheme. Set once at start; unset, every edit empties its layers whole.
    /// </summary>
    public Func<Guid, CancellationToken, Task<Graticula.Tiles.VectorTileScheme?>>? SchemeOfService { get; set; }

    /// <summary>
    /// Records that these layers' rows changed now, for their documents' <c>editingInfo</c> (migration 127) — set at
    /// start, as <see cref="SchemeOfService"/> is; null records nothing.
    /// </summary>
    public Func<Guid[], CancellationToken, Task>? DataChanged { get; set; }

    /// <summary>
    /// Told each edit that committed, with what it kept, for the feature-service webhooks that listen (ADR-266) — set at
    /// start, as <see cref="DataChanged"/> is; null tells nothing. The moment is taken before the edit's transaction
    /// began, so a webhook's <c>changesUrl</c> window starts before the history stamps the edit (ADR-311 §5.11).
    /// </summary>
    public Func<PublishedLayer, EditOutcome, DateTimeOffset, CancellationToken, Task>? Edited { get; set; }

    private readonly GeoParquetSources? _geoParquet;
    private readonly Graticula.Geometries.IProjector? _projector;

    /// <summary>
    /// Closes this source's pool, so nothing of ours is holding its tables.
    /// </summary>
    /// <param name="connectionString">The source key, which is how the pools are keyed.</param>
    /// <returns>Whether a pool was open.</returns>
    /// <remarks>
    /// <para>
    /// <b>ADR-059 §5c — and this is not what frees the DBA's lock, which the ADR got backwards
    /// until it was measured.</b> An idle pooled connection does not block <c>ALTER TABLE</c> at
    /// all: 0.410 s with one held open, against 5.262 s to <c>lock_timeout</c> with a connection
    /// idle *in a transaction*. What frees the lock is the refusal — no new query starts and the
    /// running ones drain.
    /// </para>
    /// <para>
    /// <b>So this is here for three smaller reasons, all real.</b> A DBA verifies by looking at
    /// <c>pg_stat_activity</c> and cannot tell a source that is refusing from one that ignored
    /// them; a delegated query is idle-in-transaction and <i>does</i> block (A-036), so those are
    /// exactly the connections worth removing; and the connection count goes back, which matters
    /// on a database near <c>max_connections</c> at the moment somebody is working on it.
    /// </para>
    /// <para>
    /// <b>Removed from the cache as well as disposed.</b> The pool is keyed by connection string
    /// and rebuilt by <c>GetOrAdd</c> on the next request after the quiesce ends, which is the
    /// same path a cold start takes — so there is nothing to reopen and nothing to remember.
    /// </para>
    /// <para>
    /// <b>A request already in flight keeps its connection to the end.</b> Disposing a
    /// <c>NpgsqlDataSource</c> does not kill borrowed connections, and killing them would be
    /// [D-144](../../docs/architecture-debt.md)'s problem — a response part-written is worse than
    /// a lock held a few seconds longer. ADR-059 §4 states this as a cost rather than hiding it.
    /// </para>
    /// </remarks>
    public bool CloseSource(string connectionString)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(connectionString);

        bool closed = false;

        if (_pools.TryRemove(connectionString, out NpgsqlDataSource? pool))
        {
            pool.Dispose();
            closed = true;
        }

        // <b>The attachment pools too, and forgetting them would have been the whole defect.</b>
        // They are a second dictionary keyed the same way, opened by the attachment store, and a
        // source whose feature pool is closed while its attachment pool is open is a source still
        // holding the table.
        if (_attachmentPools.TryRemove(connectionString, out NpgsqlDataSource? attachments))
        {
            attachments.Dispose();
            closed = true;
        }

        if (_geoParquet?.Close(connectionString) == true)
        {
            closed = true;
        }

        return closed;
    }

    /// <summary>How long a single statement may run before PostgreSQL stops it.</summary>
    public static readonly TimeSpan StatementTimeout = TimeSpan.FromSeconds(30);

    private readonly ConcurrentDictionary<string, NpgsqlDataSource> _pools = new(StringComparer.Ordinal);

    /// <summary>
    /// Closes every idle connection of every pool this holds — ADR-317: after a restore swapped the database under them,
    /// each idle connection is one the server ended, and the first request to take it would fail.
    /// </summary>
    public void ClearPools()
    {
        foreach (NpgsqlDataSource pool in _pools.Values)
        {
            pool.Clear();
        }

        foreach (NpgsqlDataSource pool in _attachmentPools.Values)
        {
            pool.Clear();
        }
    }

    /// <summary>
    /// The pool for one source, unless an operator has taken it out of service.
    /// </summary>
    /// <param name="connectionString">The source key.</param>
    /// <returns>The pool.</returns>
    /// <exception cref="SourceQuiescedException">When the source is quiesced.</exception>
    /// <remarks>
    /// <para>
    /// <b>Written 2026-09-08 on re-reading what had just been built, and it closes a hole that
    /// would have made ADR-059 fail at its own job.</b> The quiesce gate went into
    /// <see cref="BudgetedFeatureSource"/>, which is the *read* path. Writes, tiles and
    /// attachments each reached <c>_pools.GetOrAdd</c> directly — so a quiesced source still
    /// accepted `applyEdits`, and an edit runs in a transaction, which is precisely the thing
    /// that blocks a DBA's <c>ALTER TABLE</c>.
    /// </para>
    /// <para>
    /// <b>And <c>GetOrAdd</c> would have rebuilt the pool that had just been closed.</b> The next
    /// tile request after a quiesce would have reopened the connections §5c closes, which is the
    /// same defect wearing a second face: the operator's instruction would have been undone by
    /// the traffic it was meant to stop.
    /// </para>
    /// <para>
    /// <b>One place, because there are four callers and a fifth will be written.</b> A check
    /// repeated at each hand-out is a check the next hand-out forgets — which is exactly how this
    /// hole came to exist.
    /// </para>
    /// </remarks>
    private NpgsqlDataSource PoolFor(string connectionString)
    {
        if (_quiesce?.Holding(connectionString) is { } held)
        {
            throw new SourceQuiescedException(SourceQuiesce.Says(held), held.Until);
        }

        return _pools.GetOrAdd(connectionString, BuildPool);
    }


    private readonly ConcurrentDictionary<string, NpgsqlDataSource> _attachmentPools =
        new(StringComparer.Ordinal);
    private bool _disposed;

    /// <inheritdoc/>
    /// <remarks>Over a pool shared by every layer on the same data source.</remarks>
    public IFeatureSource SourceFor(PublishedLayer layer)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        ArgumentNullException.ThrowIfNull(layer);

        if (SqlEngines.For(layer.ConnectionString) is { } sql)
        {
            // <b>ADR-205, ADR-208 — a GeoParquet layer's gates, for the same reasons.</b> The driver keeps its own pool
            // per connection string; the budget, breaker and quiesce are this server's statements about its work.
            if (_quiesce?.Holding(layer.ConnectionString) is { } sqlHeld)
            {
                throw new SourceQuiescedException(SourceQuiesce.Says(sqlHeld), sqlHeld.Until);
            }

            if (_projector is null)
            {
                throw new InvalidOperationException(
                    $"Layer '{layer.Definition.Name}' is in a {sql.Name} database and this server was started without "
                    + "the projector it moves coordinates with.");
            }

            return new BudgetedFeatureSource(
                sql.Source(layer, _projector, Lowered(layer), _engine),
                _budget,
                layer.ConnectionString,
                _breaker,
                _quiesce);
        }

        if (GeoParquetLocator.Is(layer.ConnectionString))
        {
            // <b>ADR-066.</b> The same budget, breaker and quiesce as a database, because each of
            // them is a statement about this server's work rather than about PostgreSQL: a DuckDB
            // query holds threads and memory the way a connection holds a backend, and an operator
            // replacing the files needs the same way to take a source out of service.
            if (_quiesce?.Holding(layer.ConnectionString) is { } folderHeld)
            {
                throw new SourceQuiescedException(SourceQuiesce.Says(folderHeld), folderHeld.Until);
            }

            if (_geoParquet is null || _projector is null)
            {
                throw new InvalidOperationException(
                    $"Layer '{layer.Definition.Name}' is served from a GeoParquet folder and this "
                    + "server was started without the means to read one.");
            }

            // The same statement bound as a database layer's, lowered and never raised by the service.
            TimeSpan? lowered = Lowered(layer);

            return new BudgetedFeatureSource(
                new GeoParquetFeatureSource(
                    _geoParquet.FolderFor(layer.ConnectionString), layer.Definition, _projector, lowered, _engine),
                _budget,
                layer.ConnectionString,
                _breaker,
                _quiesce);
        }

        // <b>Through the gate like every other hand-out.</b> The read path's own refusal lives in
        // `BudgetedFeatureSource`, which fires when a query runs — but the *pool* was still taken
        // with `GetOrAdd`, so a quiesced source rebuilt the connections it had just closed on the
        // first request that came in to be refused. The gate closes both halves; the decorator's
        // check stays as the one that catches a quiesce beginning after this line.
        NpgsqlDataSource pool = PoolFor(layer.ConnectionString);

        // <b>Lowered here, never raised.</b> The pool's own 30 seconds is in the connection
        // options and cannot be opted out of (ADR-007 §4.8); a service asking for more than that
        // gets the pool's figure, which is ADR-031 §2a's *may only lower* rule applied at the one
        // place a statement is issued from.
        TimeSpan? asked = layer.StatementTimeout;

        // <b>Wrapped in the budget, keyed on the connection string — which is what makes the key the
        // data source rather than the layer.</b> Two layers in the same database share a pool and now
        // share a bound, which is the whole of ADR-007 §4.8's arithmetic.
        return new BudgetedFeatureSource(
            new PostGisFeatureSource(
                pool,
                layer.Definition,
                asked is { } wanted && wanted > TimeSpan.Zero && wanted < StatementTimeout
                    ? wanted
                    : null),
            _budget,
            layer.ConnectionString,
            _breaker,
            _quiesce);
    }

    /// <summary>
    /// The connection string with a statement timeout the registration cannot
    /// accidentally opt out of.
    /// </summary>
    /// <remarks>
    /// <para>
    /// ADR-007 §4.8 makes statement timeouts mandatory, and the reason is not
    /// politeness to the database: without one, a single expensive query holds a
    /// pooled connection until the client gives up, and enough of them exhaust
    /// the pool for every other layer sharing that data source.
    /// </para>
    /// <para>
    /// <b>And the sentence above describes a failure this does not prevent —
    /// measured 2026-08-24</b>
    /// (`benchmarks/slow-reader`). <em>Until the client gives up</em> is exactly
    /// the part that stays unbounded: a statement timeout bounds a
    /// <em>statement</em>, and a response is not one. Rows are pulled as the
    /// writer consumes them, so a client reading slowly restarts the clock on
    /// every round trip — one reader at 150 kB/s held a connection active for
    /// <b>115.7 s</b> against a service whose statement timeout was <b>one
    /// second</b>. Eight of them held eight of a source's twenty-four permits
    /// for 289 seconds. What this timeout buys is a bound on a pathological
    /// <em>query</em>, which is real and is not the same promise.
    /// </para>
    /// <para>
    /// <b>A wall-clock bound does cover it, and this paragraph used to imply
    /// nothing did.</b> <c>RequestDeadline</c> has put every request under a
    /// deadline since 2026-08-18 — installed before authentication, 600 s by
    /// default, lowerable per service and never raisable — and
    /// <c>BudgetedFeatureSource</c> holds its permit in a <c>using</c> around
    /// the enumeration, so the permit goes back when the deadline unwinds it.
    /// Ten minutes is a bound; against the 115.7 s and 289 s holds measured in
    /// <c>benchmarks/slow-reader</c> it is not a defence, which is a different
    /// complaint and the one worth carrying.
    /// </para>
    /// <para>
    /// The bound that would charge *slowness itself* is Kestrel's
    /// <c>MinResponseDataRate</c>, which this server does not set — so it is at
    /// the framework default of 240 bytes a second. Choosing a floor is
    /// [D-144](../../../docs/architecture-debt.md) and
    /// [Q-139](../../../docs/open-questions.md), and it is a decision rather
    /// than an omission because ending a response cannot say why it ended.
    /// </para>
    /// <para>
    /// <b>Applied server-side</b> via <c>options=-c statement_timeout</c> rather
    /// than through Npgsql's <c>CommandTimeout</c>, because the two do different
    /// things. <c>CommandTimeout</c> stops <em>us</em> waiting and then asks
    /// PostgreSQL to cancel — a request that races the query and can lose.
    /// <c>statement_timeout</c> is enforced by the server, so the work actually
    /// stops.
    /// </para>
    /// <para>
    /// <b>Thirty seconds is a guess.</b> Q-04 wants a measured number and has
    /// none. It is written here rather than left at the driver default so that
    /// the guess is visible and has a place to be corrected.
    /// </para>
    /// <para>
    /// <b>Corrected 2026-08-16 (D-42). The test used to be "is <c>Options</c>
    /// empty", and that made a mandatory control removable by an unrelated
    /// setting.</b> Deferring to an operator who set <c>statement_timeout</c>
    /// themselves is right — they may know something about this database that we do
    /// not. Deferring because they set <c>application_name</c> is not: the timeout
    /// then silently never applies, and ADR-007 §4.8 requires it because without
    /// one a single expensive query holds a pooled connection until the client
    /// gives up, and enough of them exhaust the pool for every other layer sharing
    /// that data source.
    /// </para>
    /// <para>
    /// So the question is whether <em>this</em> option is set, not whether any
    /// option is. Extracted from <c>BuildPool</c> to be testable without a
    /// database: the old form could only be checked by reading it, which is how it
    /// stayed wrong.
    /// </para>
    /// </remarks>
    internal static string WithStatementTimeout(string connectionString)
    {
        NpgsqlConnectionStringBuilder builder = new(connectionString);
        string options = builder.Options ?? string.Empty;

        if (!options.Contains("statement_timeout", StringComparison.OrdinalIgnoreCase))
        {
            string ours = $"-c statement_timeout={StatementTimeout.TotalMilliseconds:F0}";
            builder.Options = options.Length == 0 ? ours : options + " " + ours;
        }

        return builder.ConnectionString;
    }

    /// <summary>
    /// Names this pool in <c>pg_stat_activity</c>, unless the connection string already
    /// names it.
    /// </summary>
    /// <remarks>
    /// <para>
    /// <b>Every connection that reads a layer was anonymous until 2026-09-09</b>, while
    /// <see cref="PoolNames"/>'s own summary said <i>this server's connection pools</i>.
    /// <c>PoolNames.Of</c> was applied to the platform store and to the job pollers and to
    /// nothing else, so the pool an operator most needs to attribute — the one holding their
    /// database while a query runs — was the one with no name. Found while measuring
    /// [Q-139](../../docs/open-questions.md).
    /// </para>
    /// <para>
    /// <b>The operator's name wins, which is not the rule the statement timeout uses.</b>
    /// A timeout is a bound this server owes its own reliability, so it is imposed where
    /// unset; a name is a label on <em>somebody else's</em> server, and an operator who
    /// wrote one into a registered connection string wrote it for their own monitoring.
    /// Overwriting it would take away the answer to give them ours.
    /// </para>
    /// <para>
    /// Extracted rather than inlined for <c>WithStatementTimeout</c>'s reason: the old
    /// form could only be checked by reading it, which is how it stayed wrong.
    /// </para>
    /// </remarks>
    /// <param name="connectionString">The connection string.</param>
    /// <returns>The connection string, named.</returns>
    internal static string WithApplicationName(string connectionString)
    {
        NpgsqlConnectionStringBuilder builder = new(connectionString);

        if (string.IsNullOrWhiteSpace(builder.ApplicationName))
        {
            builder.ApplicationName = PoolNames.Of(PoolNames.Layers);
        }

        return builder.ConnectionString;
    }

    private static NpgsqlDataSource BuildPool(string connectionString) =>
        // ADR-319 §5.2: the datastore's row names the store's hosts, so a hosted layer is written on its primary.
        StoreHosts.Build(new NpgsqlDataSourceBuilder(
            WithApplicationName(WithStatementTimeout(InUtc(ResetOnClose(connectionString))))));

    /// <summary>
    /// A layer pool resets a connection returned to it, whatever the connection string says — ADR-300 §5.3.
    /// </summary>
    /// <remarks>
    /// <b>Forced, as the time zone and the statement bound are.</b> The member a statement is read for is set on the
    /// connection it runs on (<see cref="ReaderSession"/>), and Npgsql's reset on close is what takes it off before the
    /// next request borrows the connection. A registered connection string may say <c>No Reset On Close=true</c>, which
    /// is a speed-up an operator may reasonably have chosen and which would hand one member's name to the next request.
    /// </remarks>
    /// <param name="connectionString">The connection string.</param>
    /// <returns>The connection string, resetting on close.</returns>
    internal static string ResetOnClose(string connectionString) =>
        new NpgsqlConnectionStringBuilder(connectionString) { NoResetOnClose = false }.ConnectionString;

    /// <summary>
    /// A layer's session runs in UTC, whatever the database's own <c>TimeZone</c> is.
    /// </summary>
    /// <remarks>
    /// <b>2026-10-16, with <see cref="Graticula.Features.StoredTime"/>.</b> A client sends an instant; written into a
    /// <c>timestamp</c> column it is cast through the session's zone, so a database set to Europe/Istanbul stored a
    /// three-hours-later wall clock than one set to UTC. The layer document says UTC, so the session does too — imposed,
    /// as the statement timeout is, because it is what this server's answers mean rather than an operator's preference.
    /// </remarks>
    /// <param name="connectionString">The connection string.</param>
    /// <returns>The connection string, in UTC.</returns>
    internal static string InUtc(string connectionString) =>
        new NpgsqlConnectionStringBuilder(connectionString) { Timezone = "UTC" }.ConnectionString;

    /// <summary>A writer for one layer, over the same shared pool.</summary>
    /// <param name="layer">The layer.</param>
    /// <param name="fields">
    /// Its real columns, which the writer uses as the identifier whitelist
    /// ADR-008 §4.6 requires.
    /// </param>
    /// <param name="tracking">
    /// Which columns record edits — ADR-064, from the layer's description. Last and optional, so
    /// a caller that has none means an untracked layer.
    /// </param>
    /// <param name="subtypes">
    /// The layer's subtypes — ADR-065, from the layer's description — or null. Last and optional,
    /// like <paramref name="tracking"/>. The columns' own domains are on
    /// <paramref name="fields"/>.
    /// </param>
    public IFeatureWriter WriterFor(
        PublishedLayer layer,
        IReadOnlyList<FieldDescription> fields,
        Graticula.Catalog.EditorTracking? tracking = null,
        Graticula.Catalog.LayerSubtypes? subtypes = null)
    {
        IFeatureWriter writer = EngineWriterFor(layer, fields, tracking, subtypes);

        // ADR-266: every face's edit, whatever its engine, tells the service's webhooks once it has committed.
        // ADR-369 §5.8: an edit in a named version tells nobody until it is posted.
        return Edited is { } edited && layer.VersionId is null ? new EditTellingWriter(writer, layer, edited, DatabaseNowAsync) : writer;
    }

    /// <summary>
    /// The layer's database's clock, now, or this server's when the engine does not say or cannot be reached — D-471: a
    /// moment compared with the layer's history stamps is taken from the clock that made them.
    /// </summary>
    /// <param name="layer">The layer.</param>
    /// <param name="cancellationToken">Cancellation.</param>
    /// <returns>The moment.</returns>
    public async Task<DateTimeOffset> DatabaseNowAsync(PublishedLayer layer, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(layer);

        try
        {
            return await HistoryFor(layer).DatabaseNowAsync(cancellationToken).ConfigureAwait(false) ?? DateTimeOffset.UtcNow;
        }
        catch (Exception failure) when (failure is not OperationCanceledException)
        {
            return DateTimeOffset.UtcNow;
        }
    }

    private IFeatureWriter EngineWriterFor(
        PublishedLayer layer,
        IReadOnlyList<FieldDescription> fields,
        Graticula.Catalog.EditorTracking? tracking,
        Graticula.Catalog.LayerSubtypes? subtypes)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        ArgumentNullException.ThrowIfNull(layer);
        RefuseIfGeodatabase(layer, "edited");

        // <b>ADR-205 phase 2, ADR-208: another engine's table is edited by its own writer</b>, under the rules the
        // PostGIS one applies (EditColumns), behind the same quiesce. Not wrapped in TilePurgingWriter: a registered
        // layer has no tiles (ADR-206).
        if (SqlEngines.For(layer.ConnectionString) is { } sql)
        {
            if (_quiesce?.Holding(layer.ConnectionString) is { } held)
            {
                throw new SourceQuiescedException(SourceQuiesce.Says(held), held.Until);
            }

            if (_projector is null)
            {
                throw new InvalidOperationException(
                    $"Layer '{layer.Definition.Name}' is in a {sql.Name} database and this server was started without "
                    + "the projector an edit's geometry is moved with.");
            }

            return Removing(layer, sql.Writer(layer, fields, _projector, tracking, subtypes, Lowered(layer)));
        }

        // <b>ADR-211: a table of an attached DuckDB file or MotherDuck database is edited through its source's own
        // sandboxed DuckDB</b>, under the same rules and behind the same quiesce; a GeoParquet file is not.
        if (GeoParquetLocator.IsAttached(layer.ConnectionString) && _geoParquet is not null && _projector is not null)
        {
            if (_quiesce?.Holding(layer.ConnectionString) is { } attachedHeld)
            {
                throw new SourceQuiescedException(SourceQuiesce.Says(attachedHeld), attachedHeld.Until);
            }

            return Removing(layer, new Graticula.Providers.DuckDb.DuckDbFeatureWriter(
                _geoParquet.FolderFor(layer.ConnectionString), layer.Definition, fields, _projector, tracking, subtypes, Lowered(layer)));
        }

        RefuseIfFile(layer, "edited");

        IFeatureWriter writer = Removing(
            layer,
            new PostGisFeatureWriter(
                PoolFor(layer.ConnectionString), layer.Definition, fields,
                tracking ?? Graticula.Catalog.EditorTracking.None, subtypes, layer.GeometryType));

        // <b>Here, so every face that edits empties the tiles — not at each face.</b> ADR-069
        // said `ITileCache` is told to drop a layer's entries on an edit, and nothing told it:
        // the cache had only a read and a write, and `Purge` was called on unpublish and schema
        // change. A feature deleted through applyEdits went on being drawn from a cached tile for
        // the layer's whole lifetime — an hour by default, measured on the showcase as the same
        // ETag and the same bytes after the delete. The writer is the one object both editing
        // faces (ArcGIS and OGC API Features) already get from here.
        // ADR-101 condition 4: by address, when the layer's service's scheme can be found.
        // ADR-369 §5.8: tiles draw the default version, which an edit in another one does not change.
        return _tiles is null || layer.VersionId is not null
            ? writer
            : new TilePurgingWriter(
                writer, _tiles, [layer.Id, .. layer.ViewLayers],
                SchemeOfService is null ? null : cancellation => SchemeOfService(layer.ServiceId, cancellation),
                DataChanged);
    }

    /// <summary>
    /// Adds columns to a registered layer's table where they are not there — the editor-tracking columns, ADR-212 — through
    /// its own engine, and forgets the columns cached for it.
    /// </summary>
    /// <param name="layer">The registered layer.</param>
    /// <param name="columns">Each column, with whether it holds a moment (otherwise an account name).</param>
    /// <param name="cancellationToken">Cancellation.</param>
    /// <returns>The columns added.</returns>
    public async Task<IReadOnlyList<string>> AddColumnsAsync(
        PublishedLayer layer, IReadOnlyList<(string Name, bool Moment)> columns, CancellationToken cancellationToken)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        ArgumentNullException.ThrowIfNull(layer);
        ArgumentNullException.ThrowIfNull(columns);
        RefuseIfGeodatabase(layer, "given columns");

        if (_quiesce?.Holding(layer.ConnectionString) is { } held)
        {
            throw new SourceQuiescedException(SourceQuiesce.Says(held), held.Until);
        }

        if (SqlEngines.For(layer.ConnectionString) is { } sql)
        {
            try
            {
                return await sql.AddColumnsAsync(
                    layer.ConnectionString, layer.Definition.SchemaName, layer.Definition.TableName, columns, cancellationToken).ConfigureAwait(false);
            }
            finally
            {
                // A third column refused leaves two added: they are read again either way.
                sql.ColumnsChanged(layer);
            }
        }

        RefuseIfFile(layer, "given columns");

        List<string> added = [];
        await using NpgsqlConnection connection = await PoolFor(layer.ConnectionString).OpenConnectionAsync(cancellationToken).ConfigureAwait(false);

        // <b>Bounded, as the hosted path's ALTER is</b> (ADR-058 §5g): an ALTER waits for every reader of the table, and
        // every later query waits behind it — a long report would stall the layer. Refused quickly instead (55P03, a 409).
        await using (NpgsqlCommand bound = new("set lock_timeout = '5s'", connection))
        {
            await bound.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
        }

        // ADR-369: the views its versions are read through show the columns it had.
        await PostGisBranchVersions.DropViewsAsync(
            connection, null, layer.Definition.SchemaName, layer.Definition.TableName, cancellationToken).ConfigureAwait(false);

        foreach ((string name, bool moment) in columns)
        {
            await using NpgsqlCommand there = new(
                "select count(*) from information_schema.columns where table_schema = @s and table_name = @t and column_name = @c", connection);
            there.Parameters.AddWithValue("s", layer.Definition.SchemaName);
            there.Parameters.AddWithValue("t", layer.Definition.TableName);
            there.Parameters.AddWithValue("c", name);

            if ((long)(await there.ExecuteScalarAsync(cancellationToken).ConfigureAwait(false) ?? 0L) > 0)
            {
                continue;
            }

            await using NpgsqlCommand alter = new(
                $"alter table {layer.Definition.QuotedTable} add column if not exists "
                + $"{Graticula.Catalog.LayerDefinition.Quote(name)} {(moment ? "timestamptz" : "text")}",
                connection);
            await alter.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
            added.Add(name);
        }

        return added;
    }

    /// <summary>The object ids of the features carrying these GlobalIDs — <c>useGlobalIds=true</c>.</summary>
    /// <param name="layer">The layer.</param>
    /// <param name="globalIdColumn">Its GlobalID column.</param>
    /// <param name="globalIds">The GlobalIDs.</param>
    /// <param name="cancellationToken">Cancellation.</param>
    /// <returns>Each GlobalID found, with its object id.</returns>
    public Task<IReadOnlyDictionary<Guid, long>> ObjectIdsOfAsync(
        PublishedLayer layer, string globalIdColumn, IReadOnlyCollection<Guid> globalIds, CancellationToken cancellationToken)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        ArgumentNullException.ThrowIfNull(layer);

        // ADR-205, ADR-208: another engine's GlobalIDs are its own column's, looked up there.
        if (SqlEngines.For(layer.ConnectionString) is { } sql)
        {
            return sql.ObjectIdsOfAsync(layer, globalIdColumn, globalIds, cancellationToken);
        }

        if (GeoParquetLocator.IsAttached(layer.ConnectionString) && _geoParquet is not null)
        {
            GeoParquetFolder attached = _geoParquet.FolderFor(layer.ConnectionString);
            return Task.Run(() => Graticula.Providers.DuckDb.DuckDbFeatureWriter.ObjectIdsOf(attached, layer.Definition, globalIdColumn, globalIds), cancellationToken);
        }

        RefuseIfFile(layer, "edited");

        return PostGisFeatureWriter.ObjectIdsOfAsync(
            PoolFor(layer.ConnectionString), layer.Definition, globalIdColumn, globalIds, cancellationToken);
    }

    /// <summary>One layer's part of an edit that spans several.</summary>
    /// <param name="Layer">The layer.</param>
    /// <param name="Description">Its columns, tracking and subtypes.</param>
    /// <param name="Batch">Its edits.</param>
    internal sealed record LayerEdit(PublishedLayer Layer, LayerDescription Description, EditBatch Batch);

    /// <summary>
    /// Whether several layers' edits can be kept or discarded together: every one in the same
    /// PostgreSQL database, none of them a file or another engine.
    /// </summary>
    /// <param name="edits">The layers' edits.</param>
    /// <returns>Whether one transaction can hold them.</returns>
    /// <remarks>
    /// <b>Asks the kind, not "not a file" — ADR-205 condition 2.</b> Until 2026-10-20 this read every source that was
    /// not GeoParquet as PostgreSQL, so two Oracle layers would have been handed to one Npgsql transaction.
    /// </remarks>
    internal static bool OneTransactionHolds(IReadOnlyList<LayerEdit> edits) =>
        edits.Count > 0
        && (edits.All(e => GeoParquetLocator.KindOf(e.Layer.ConnectionString) == DataSourceKinds.PostGis)
            || (SqlEngines.For(edits[0].Layer.ConnectionString) is { } sql
                && edits.All(e => sql.Owns(e.Layer.ConnectionString))))
        && edits.Select(e => e.Layer.ConnectionString).Distinct(StringComparer.Ordinal).Count() == 1;

    /// <summary>
    /// Applies several layers' edits in one transaction, and keeps all of them or none when any of
    /// the batches asked for all or nothing.
    /// </summary>
    /// <param name="edits">The layers' edits, which must satisfy <see cref="OneTransactionHolds"/>.</param>
    /// <param name="cancellation">Cancellation.</param>
    /// <returns>Each layer's outcome, in order, every one rolled back if any was.</returns>
    /// <remarks>
    /// <para>
    /// <b>Written 2026-09-15 for the service-level <c>applyEdits</c></b>, which ArcGIS Runtime and
    /// Field Maps use to write a feature and its related records together. A request that asks for
    /// all or nothing and gets the first layer committed and the second refused has been given a
    /// half-applied edit, so the layers share one transaction or the request is not taken.
    /// </para>
    /// <para>
    /// <b>The tile cache is emptied for every layer that kept something</b>, as
    /// <see cref="TilePurgingWriter"/> does for one layer — once the transaction has committed, never
    /// before.
    /// </para>
    /// </remarks>
    internal async Task<IReadOnlyList<EditOutcome>> ApplyTogetherAsync(
        IReadOnlyList<LayerEdit> edits, CancellationToken cancellation)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        ArgumentNullException.ThrowIfNull(edits);

        foreach (LayerEdit edit in edits)
        {
            RefuseIfGeodatabase(edit.Layer, "edited");
        }

        // ADR-311 §5.11: before the transaction begins, for the webhooks' changesUrl — on the database's clock where a layer
        // tracks its changes (D-471), the clock its history stamps.
        DateTimeOffset began = edits.Count > 0 && WebhookRaiser.TracksChanges(edits[0].Layer)
            ? await DatabaseNowAsync(edits[0].Layer, cancellation).ConfigureAwait(false)
            : DateTimeOffset.UtcNow;

        if (!OneTransactionHolds(edits))
        {
            throw new InvalidOperationException("These layers are not in one database, so one transaction cannot hold their edits.");
        }

        // ADR-205, ADR-208: layers in one database of another engine share one transaction there, behind the same
        // quiesce as one layer's edit. No tiles to empty: a registered layer has none (ADR-206).
        if (SqlEngines.For(edits[0].Layer.ConnectionString) is { } sql)
        {
            if (_quiesce?.Holding(edits[0].Layer.ConnectionString) is { } held)
            {
                throw new SourceQuiescedException(SourceQuiesce.Says(held), held.Until);
            }

            IReadOnlyList<EditOutcome> together = await sql.ApplyTogetherAsync(
                    edits[0].Layer.ConnectionString,
                    edits,
                    _projector ?? throw new InvalidOperationException(
                        "This server was started without the projector an edit's geometry is moved with."),
                    Lowered(edits[0].Layer),
                    cancellation)
                .ConfigureAwait(false);

            await RemoveAttachmentsOfDeletedAsync(edits, together, cancellation).ConfigureAwait(false);
            await TellEditedAsync(edits, together, began, cancellation).ConfigureAwait(false);
            return together;
        }

        NpgsqlDataSource pool = PoolFor(edits[0].Layer.ConnectionString);

        // ADR-300 §5.3: the edits of one transaction read through a per-reader view as the caller, like every other write.
        await using NpgsqlConnection connection = await pool.OpenReaderConnectionAsync(cancellation).ConfigureAwait(false);
        await using NpgsqlTransaction transaction = await connection
            .BeginTransactionAsync(System.Data.IsolationLevel.ReadCommitted, cancellation)
            .ConfigureAwait(false);

        List<EditOutcome> outcomes = [];
        bool rollBack = false;

        // ADR-101 condition 4: where each layer's touched features were, read before the transaction changes them.
        List<(PostGisFeatureWriter Store, Graticula.Tiles.VectorTileScheme? Scheme, Graticula.Geometries.Envelope? Before)> extents = [];

        foreach (LayerEdit edit in edits)
        {
            PostGisFeatureWriter store = new(
                pool, edit.Layer.Definition, edit.Description.Fields,
                edit.Description.Tracking, edit.Description.Subtypes, edit.Layer.GeometryType);
            Graticula.Tiles.VectorTileScheme? scheme = SchemeOfService is null || _tiles is null || edit.Layer.VersionId is not null
                ? null
                : await SchemeOfService(edit.Layer.ServiceId, cancellation).ConfigureAwait(false);

            extents.Add((store, scheme,
                await TilePurgingWriter.BeforeAsync(store, scheme, edit.Batch, cancellation).ConfigureAwait(false)));
        }

        await LockEveryTableAsync(
                connection, transaction, [.. edits.Select(e => e.Layer.Definition.QuotedTable)], cancellation)
            .ConfigureAwait(false);

        foreach (LayerEdit edit in edits)
        {
            // With the geometry kind, so Q-153's polygon repair runs here as it does through WriterFor.
            PostGisFeatureWriter writer = new(
                pool, edit.Layer.Definition, edit.Description.Fields,
                edit.Description.Tracking, edit.Description.Subtypes, edit.Layer.GeometryType);

            EditOutcome outcome = await writer
                .ApplyWithinAsync(connection, transaction, edit.Batch, cancellation)
                .ConfigureAwait(false);

            rollBack |= PostGisFeatureWriter.MustRollBack(edit.Batch, outcome);
            outcomes.Add(outcome);
        }

        if (rollBack)
        {
            await transaction.RollbackAsync(cancellation).ConfigureAwait(false);
            return [.. outcomes.Select(o => o with { RolledBack = true })];
        }

        await transaction.CommitAsync(cancellation).ConfigureAwait(false);

        await RemoveAttachmentsOfDeletedAsync(edits, outcomes, cancellation).ConfigureAwait(false);

        if (_tiles is not null)
        {
            for (int i = 0; i < edits.Count; i++)
            {
                if (edits[i].Layer.VersionId is not null)
                {
                    continue;
                }

                // By address for the layer, whole for the same rows under a view or its source (ADR-113).
                await TilePurgingWriter.PurgeAfterAsync(
                        _tiles, extents[i].Store, extents[i].Scheme, [edits[i].Layer.Id, .. edits[i].Layer.ViewLayers],
                        extents[i].Before, outcomes[i], cancellation, DataChanged)
                    .ConfigureAwait(false);
            }
        }

        await TellEditedAsync(edits, outcomes, began, cancellation).ConfigureAwait(false);
        return outcomes;
    }

    /// <summary>
    /// The first statement of a transaction across layers: a writer's lock on every table it will write, so a sync of any
    /// of them counts it from its start rather than from when it reaches that table — D-498.
    /// </summary>
    /// <remarks>
    /// <para>
    /// <b>Why:</b> a history row is stamped with its transaction's start, and a sync closes its generation only at writers
    /// that hold one of its layers' tables, or began less than <c>OfflineReplicaEndpoints.OtherWritersFor</c> ago. A
    /// transaction that spent longer than that on its first layers would reach a later one with rows stamped before a
    /// generation already handed out. <c>ROW EXCLUSIVE</c> is the lock its writes take anyway, and conflicts with none of
    /// another writer's.
    /// </para>
    /// <para>
    /// <b>In a savepoint, and a refusal is not an error</b>: a role that may write only some of the tables, or a view whose
    /// owner may not be locked through, still gets each edit's own answer from the writes, as before.
    /// </para>
    /// </remarks>
    internal static async Task LockEveryTableAsync(
        NpgsqlConnection connection, NpgsqlTransaction transaction, IReadOnlyList<string> quotedTables, CancellationToken cancellation)
    {
        string[] tables = [.. quotedTables.Distinct(StringComparer.Ordinal)];

        if (tables.Length < 2)
        {
            return;
        }

        await transaction.SaveAsync("graticula_lock", cancellation).ConfigureAwait(false);

        try
        {
            await using NpgsqlCommand lockAll = new(
                $"lock table {string.Join(", ", tables)} in row exclusive mode", connection, transaction);
            await lockAll.ExecuteNonQueryAsync(cancellation).ConfigureAwait(false);
            await transaction.ReleaseAsync("graticula_lock", cancellation).ConfigureAwait(false);
        }
        catch (PostgresException)
        {
            await transaction.RollbackAsync("graticula_lock", cancellation).ConfigureAwait(false);
        }
    }

    /// <summary>After a transaction across layers commits, each layer's edit to the webhooks that listen (ADR-266).</summary>
    private async Task TellEditedAsync(
        IReadOnlyList<LayerEdit> edits, IReadOnlyList<EditOutcome> outcomes, DateTimeOffset began, CancellationToken cancellation)
    {
        if (Edited is not { } edited)
        {
            return;
        }

        for (int i = 0; i < edits.Count && i < outcomes.Count; i++)
        {
            if (edits[i].Layer.VersionId is not null)
            {
                continue;
            }

            await edited(edits[i].Layer, outcomes[i], began, cancellation).ConfigureAwait(false);
        }
    }

    /// <summary>After a transaction across layers commits, the attachments its deletes left in the datastore (ADR-207).</summary>
    private async Task RemoveAttachmentsOfDeletedAsync(
        IReadOnlyList<LayerEdit> edits, IReadOnlyList<EditOutcome> outcomes, CancellationToken cancellation)
    {
        for (int i = 0; i < edits.Count; i++)
        {
            long[] deleted = AttachmentRemovingWriter.Deleted(outcomes[i]);

            if (deleted.Length > 0)
            {
                await RemoveOrphanedAttachmentsAsync(edits[i].Layer, deleted, cancellation).ConfigureAwait(false);
            }
        }
    }

    /// <summary>A tile source for one datastore layer.</summary>
    /// <param name="layer">The layer.</param>
    /// <param name="attributes">
    /// The columns to carry into the tile, with their types, already checked against the layer's
    /// real columns — the same identifier whitelist ADR-008 §4.6 requires of the select list, for
    /// the same reason.
    /// </param>
    /// <param name="scheme">The grid the service is cut on, or null for Web Mercator — ADR-096.</param>
    /// <returns>The tile source.</returns>
    /// <remarks>
    /// <b>The datastore's only — ADR-206.</b> A registered layer of any kind is refused before it gets here, by
    /// <see cref="VectorTileEndpoints.Tileable"/>; this refuses it again rather than hand a GeoParquet folder's or an
    /// Oracle database's locator to Npgsql, which is what falling through to the pool would do.
    /// </remarks>
    public ITileSource TileSourceFor(
        PublishedLayer layer,
        IReadOnlyList<FieldDescription> attributes,

        // ADR-096: the grid the layer's service is cut on; null is Web Mercator, which is every caller
        // written before a service could choose.
        Graticula.Tiles.VectorTileScheme? scheme = null)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        ArgumentNullException.ThrowIfNull(layer);
        ArgumentNullException.ThrowIfNull(attributes);

        if (!VectorTileEndpoints.Tileable(layer))
        {
            throw new QueryNotSupportedException(
                $"Layer '{layer.Definition.Name}' is registered from a database or files this server does not own, and "
                + "vector tiles are drawn from the datastore only (ADR-206). Draw it through its FeatureServer, or "
                + "import it into the datastore.");
        }

        return new PostGisTileSource(
            PoolFor(layer.ConnectionString), layer.Definition,
            [.. attributes.Select(a => a.Name)], scheme,
            [.. attributes.Where(a => a.Type == FieldType.Double).Select(a => a.Name)]);
    }

    /// <summary>
    /// A permit to build one tile of a layer, taken exactly as a read takes one — for a seed and for
    /// a map's cold tile alike.
    /// </summary>
    /// <param name="layer">The layer about to be built.</param>
    /// <param name="cancellationToken">Cancellation.</param>
    /// <returns>The lease; dispose it when the build is over.</returns>
    /// <exception cref="SourceQuiescedException">An operator has taken the source out of service.</exception>
    /// <exception cref="SourceUnreachableException">The source's breaker is open.</exception>
    /// <exception cref="ConnectionBudgetFullException">The source, or this worker, is at its bound.</exception>
    /// <remarks>
    /// <para>
    /// <b>[ADR-010](../../docs/adr/ADR-010-caching.md) condition 3 and [ADR-011](../../docs/adr/ADR-011-job-system.md)
    /// §3.6, and it is <see cref="BudgetedFeatureSource.LeaseAsync"/>'s three steps, not a second
    /// limiter.</b> Quiesce first, then the breaker, then <see cref="ConnectionBudget"/>, keyed on the
    /// connection string — the same order and the same key every read path uses, so a seed and the
    /// requests it runs beside share one bound per source and one per worker. ADR-093 §5.5.
    /// </para>
    /// <para>
    /// <b>Serving a tile calls this too, since 2026-09-29 — [D-277](../../docs/architecture-debt.md),
    /// by owner decision.</b> Until then <see cref="TileSourceFor"/> handed a map's cold tile a source
    /// over the pool with no permit, so a burst of cold tiles was bounded by the pool and not by the
    /// per-source limit every feature read is held to, and a seed was more polite to a source than the
    /// maps beside it. The permit is taken inside the shared build
    /// (<c>VectorTileEndpoints.CachedOrBuiltAsync</c>), so a tile the cache answers takes none and the
    /// callers waiting on one build share its one permit. A refusal is answered as a query's is — 503
    /// with <c>Retry-After</c> — which means a map can now be refused a cold tile under load; the owner
    /// accepted that.
    /// </para>
    /// <para>
    /// <b>The source's breaker hears a seed's builds and not a map's</b>
    /// (<see cref="ObserveTileBuild"/>): serving takes the breaker's answer before a build and does not
    /// report the build's outcome to it, as it did not before. The layer's describe, which goes through
    /// <see cref="SourceFor"/>, still does.
    /// </para>
    /// </remarks>
    public async ValueTask<IDisposable> AdmitTileBuildAsync(PublishedLayer layer, CancellationToken cancellationToken)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        ArgumentNullException.ThrowIfNull(layer);

        if (_quiesce?.Holding(layer.ConnectionString) is { } held)
        {
            throw new SourceQuiescedException(SourceQuiesce.Says(held), held.Until);
        }

        if (_breaker.IsOpen(layer.ConnectionString))
        {
            throw new SourceUnreachableException();
        }

        return await _budget.EnterAsync(layer.ConnectionString, cancellationToken).ConfigureAwait(false);
    }

    /// <summary>
    /// Tells the source's breaker how a seed's build went, as a read path's result does.
    /// </summary>
    /// <param name="layer">The layer that was built.</param>
    /// <param name="failure">What the build threw, or null when it succeeded.</param>
    /// <returns>True when the failure means the source is unreachable — the seed pauses rather than
    /// counting the tile as failed.</returns>
    /// <remarks>
    /// <b><see cref="BudgetedFeatureSource.Observe"/>'s rule, for the same reason:</b> a database that
    /// answered with an error has not gone away, and must not trip a breaker every map is behind.
    /// </remarks>
    public bool ObserveTileBuild(PublishedLayer layer, Exception? failure)
    {
        ArgumentNullException.ThrowIfNull(layer);

        if (failure is null)
        {
            _breaker.Succeeded(layer.ConnectionString);
            return false;
        }

        return _breaker.Failed(layer.ConnectionString, failure);
    }

    /// <summary>
    /// Prunes the histories registered layers keep in their own databases to their keeping periods — ADR-207, beside
    /// HistoryRetention's sweep of the datastore. Each database is swept once, whatever number of layers it serves.
    /// </summary>
    /// <param name="layers">Every published layer.</param>
    /// <param name="cancellationToken">Cancellation.</param>
    /// <returns>What was deleted, by table.</returns>
    public async Task<IReadOnlyList<(string Table, long Versions)>> PruneRegisteredHistoryAsync(
        IReadOnlyList<PublishedLayer> layers, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(layers);

        List<(string Table, long Versions)> pruned = [];

        foreach (string source in layers
                     .Where(l => !l.Definition.IsHosted
                         && (GeoParquetLocator.KindOf(l.ConnectionString) == DataSourceKinds.PostGis
                             || SqlEngines.For(l.ConnectionString) is not null))
                     .Select(l => l.ConnectionString)
                     .Distinct(StringComparer.Ordinal))
        {
            pruned.AddRange(SqlEngines.For(source) is { } sql
                ? await sql.PruneHistoryAsync(source, cancellationToken).ConfigureAwait(false)
                : await PostGisFeatureHistory.PruneAsync(PoolFor(source), cancellationToken).ConfigureAwait(false));
        }

        return pruned;
    }

    /// <summary>A layer's history — ADR-078 — over the layer's own pool.</summary>
    /// <param name="layer">The layer.</param>
    /// <returns>Its history.</returns>
    /// <remarks>
    /// The query pool rather than a pool of its own: reading a history is a query, and switching it on
    /// is one administrator's transaction that lifts its own statement timeout.
    /// </remarks>
    public IFeatureHistory HistoryFor(PublishedLayer layer)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        ArgumentNullException.ThrowIfNull(layer);

        // ADR-207: another engine's layer's history is kept by that engine, beside its table.
        if (SqlEngines.For(layer.ConnectionString) is { } sql)
        {
            return sql.History(layer);
        }

        RefuseIfFile(layer, "given a history");

        return new PostGisFeatureHistory(PoolFor(layer.ConnectionString), layer.Definition);
    }

    /// <summary>The versions of one hosted layer's rows — ADR-369.</summary>
    /// <param name="layer">The layer, in any version.</param>
    /// <returns>The store. Every method names the layer it is about, so one store answers for a whole service.</returns>
    public PostGisBranchVersions BranchesFor(PublishedLayer layer)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        ArgumentNullException.ThrowIfNull(layer);
        return new PostGisBranchVersions(PoolFor(layer.ConnectionString));
    }

    /// <summary>Tells what reads the default version that a version was posted to it: its tiles, and the service's webhooks.</summary>
    /// <param name="layer">The layer, in the default version.</param>
    /// <param name="outcome">What was posted.</param>
    /// <param name="began">When the post began.</param>
    /// <param name="cancellation">Cancellation.</param>
    /// <returns>When it is told.</returns>
    public async Task PostedAsync(PublishedLayer layer, EditOutcome outcome, DateTimeOffset began, CancellationToken cancellation)
    {
        ArgumentNullException.ThrowIfNull(layer);

        if (_tiles is not null)
        {
            // Whole, not by address: where the replaced features were is not known once they are replaced.
            await TilePurgingWriter.PurgeAfterAsync(
                _tiles, null, null, [layer.Id, .. layer.ViewLayers], null, outcome, cancellation, DataChanged).ConfigureAwait(false);
        }

        if (Edited is { } edited)
        {
            await edited(layer, outcome, began, cancellation).ConfigureAwait(false);
        }
    }

    /// <summary>
    /// An attachment store for one layer, over a pool of its own.
    /// </summary>
    /// <param name="layer">The layer.</param>
    /// <returns>The store.</returns>
    /// <remarks>
    /// <b>A separate, small, bounded pool — ADR-013 §4b, and it is a condition
    /// rather than a nicety.</b> Streaming an attachment out of the database
    /// holds a pooled connection for as long as the client takes to read it, and
    /// a client reading one byte per second holds it indefinitely. That is
    /// slowloris pointed at the connection pool. Sharing the query pool means
    /// enough slow readers stop the <em>whole layer</em> serving; a separate one
    /// means they stop attachments, which is a bad afternoon rather than an
    /// outage.
    /// </remarks>
    public IAttachmentStore AttachmentsFor(PublishedLayer layer)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        ArgumentNullException.ThrowIfNull(layer);

        // ADR-369 §5.7: a version's are the default version's with its own changes over them.
        if (layer is { DefaultVersion: { } whole, VersionId: { } version })
        {
            return AttachmentsFor(whole) is PostGisAttachmentStore kept
                ? kept.InVersion(version)
                : throw new InvalidOperationException($"'{layer.Definition.Name}' has versions and keeps its attachments outside the datastore.");
        }

        if (GeoParquetLocator.Is(layer.ConnectionString))
        {
            RefuseIfFile(layer, "given attachments");
        }

        // <b>The same guard, on the second dictionary.</b> Attachments are a separate pool keyed
        // the same way — a quiesced source that still served them would still be holding the
        // database, which is what `CloseSource` empties both of.
        if (_quiesce?.Holding(layer.ConnectionString) is { } attachmentsHeld)
        {
            throw new SourceQuiescedException(
                SourceQuiesce.Says(attachmentsHeld), attachmentsHeld.Until);
        }

        // <b>ADR-207: a registered layer keeps them where an administrator said</b> — beside its table in its own
        // database, or in the datastore. A hosted layer keeps them beside its table, as it always has.
        if (!layer.Definition.IsHosted)
        {
            switch (layer.AttachmentsIn)
            {
                case AttachmentPlaces.Datastore:
                    return DatastoreAttachments(layer);

                case AttachmentPlaces.Source when SqlEngines.For(layer.ConnectionString) is { } sql:
                    return sql.Attachments(layer);

                case AttachmentPlaces.Source:
                    break;

                default:
                    throw new QueryNotSupportedException(
                        $"Layer '{layer.Definition.Name}' keeps no attachments. An administrator switches them on with "
                        + $"POST /admin/layers/{layer.Definition.Name}/attachments, beside its table or in the datastore "
                        + "(ADR-207).");
            }
        }

        return new PostGisAttachmentStore(
            _attachmentPools.GetOrAdd(layer.ConnectionString, BuildAttachmentPool),
            layer.Definition,
            layer.AttachmentQuotaBytes);
    }

    /// <summary>The datastore's connection string, for the attachments registered layers keep there — ADR-207.</summary>
    public string? DatastoreConnection { get; set; }

    /// <summary>A registered layer's attachments in the datastore, which ask the layer whether a feature is there.</summary>
    private PostGisAttachmentStore DatastoreAttachments(PublishedLayer layer)
    {
        string datastore = DatastoreConnection ?? throw new InvalidOperationException(
            "This server was started without the datastore's connection, which a layer's attachments kept there need.");

        return PostGisAttachmentStore.InDatastore(
            _attachmentPools.GetOrAdd(datastore, BuildAttachmentPool),
            layer.Id,
            layer.Definition,
            layer.AttachmentQuotaBytes,
            async (featureId, cancellation) =>
                await SourceFor(layer)
                    .CountAsync(new FeatureQuery(1, includeGeometry: false, identities: [featureId]), cancellation)
                    .ConfigureAwait(false) > 0);
    }

    /// <summary>
    /// Removes the attachments a registered layer keeps in the datastore for features that are gone — deleted by this
    /// server's edit (<paramref name="deleted"/>), or, when it is null, by any tool: a sweep asks the layer which of
    /// the features holding attachments are still there (ADR-207). Nothing for a layer that keeps them elsewhere,
    /// where the foreign key cascades.
    /// </summary>
    /// <param name="layer">The layer.</param>
    /// <param name="deleted">The features deleted, or null to sweep.</param>
    /// <param name="cancellationToken">Cancellation.</param>
    /// <returns>How many attachments went.</returns>
    public async Task<long> RemoveOrphanedAttachmentsAsync(
        PublishedLayer layer, IReadOnlyList<long>? deleted, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(layer);

        if (layer.Definition.IsHosted || layer.AttachmentsIn != AttachmentPlaces.Datastore)
        {
            return 0;
        }

        PostGisAttachmentStore store = DatastoreAttachments(layer);

        if (deleted is not null)
        {
            return await store.DeleteOfFeaturesAsync(deleted, cancellationToken).ConfigureAwait(false);
        }

        IReadOnlyList<long> holding = await store.FeaturesAsync(cancellationToken).ConfigureAwait(false);
        List<long> gone = [];

        foreach (long[] batch in holding.Chunk(1_000))
        {
            HashSet<long> there = [];

            await foreach (Feature feature in SourceFor(layer)
                               .ReadAsync(new FeatureQuery(batch.Length, fields: [], includeGeometry: false, identities: batch), cancellationToken)
                               .ConfigureAwait(false))
            {
                there.Add(long.Parse(feature.Id, System.Globalization.CultureInfo.InvariantCulture));
            }

            gone.AddRange(batch.Where(id => !there.Contains(id)));
        }

        return await store.DeleteOfFeaturesAsync(gone, cancellationToken).ConfigureAwait(false);
    }

    /// <summary>
    /// A pool for attachment traffic, deliberately small.
    /// </summary>
    /// <remarks>
    /// <b>Eight is a bound, not a capacity figure.</b> Nobody has measured what
    /// a real attachment workload needs, and the number that matters here is not
    /// how many concurrent downloads are comfortable — it is how many stuck ones
    /// the deployment can afford to have doing nothing. Eight is enough for
    /// ordinary use and few enough that exhausting them is survivable.
    ///
    /// <b>No statement timeout.</b> The query pool has one because an expensive
    /// query should be stopped; an attachment read is slow because the client is
    /// slow, and cutting it off after thirty seconds would refuse every large
    /// download on a domestic connection.
    /// </remarks>
    private static NpgsqlDataSource BuildAttachmentPool(string connectionString)
    {
        // <b>Named, and named differently from the feature pool.</b> Telling the two
        // apart is the whole reason this pool is separate: §4b splits it so slow
        // readers stop attachments rather than the layer, and an operator meeting
        // that needs `pg_stat_activity` to say which one is stuck. An operator who
        // named the registered connection themselves keeps their name, for
        // `WithApplicationName`'s reason.
        NpgsqlConnectionStringBuilder builder = new(connectionString)
        {
            MaxPoolSize = 8,
            MinPoolSize = 0,
            Timezone = "UTC",

            // ADR-300 §5.3, as BuildPool: attachments are read through a per-reader view's attachment views.
            NoResetOnClose = false,
        };

        if (string.IsNullOrWhiteSpace(builder.ApplicationName))
        {
            builder.ApplicationName = PoolNames.Of(PoolNames.Attachments);
        }

        return StoreHosts.Build(new NpgsqlDataSourceBuilder(builder.ConnectionString));
    }

    /// <summary>
    /// A related-records reader over two layers.
    /// </summary>
    /// <param name="origin">The layer the caller started from.</param>
    /// <param name="related">The layer being reached.</param>
    /// <returns>The reader.</returns>
    /// <remarks>
    /// <b>Whether both layers share a database is decided here</b>, by comparing
    /// their connection strings, because this is the only place that holds both.
    /// A join is one statement in one database; a relationship declared across
    /// two is refused at query time rather than at declaration time, since a
    /// data source can be re-registered elsewhere after the declaration.
    /// </remarks>
    public IRelatedRecords RelatedFor(PublishedLayer origin, PublishedLayer related)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        ArgumentNullException.ThrowIfNull(origin);
        ArgumentNullException.ThrowIfNull(related);

        // ADR-205, ADR-208: two layers of one database of another engine are joined there; one of them and a layer
        // anywhere else cannot be.
        if (SqlEngines.For(origin.ConnectionString) is not null || SqlEngines.For(related.ConnectionString) is not null)
        {
            ISqlEngine? engine = SqlEngines.For(origin.ConnectionString);

            if (engine is null || !engine.Owns(related.ConnectionString))
            {
                throw new QueryNotSupportedException(
                    $"'{origin.Definition.Name}' and '{related.Definition.Name}' are in different databases — at least one "
                    + "of them not PostgreSQL — so a relationship between them cannot be followed in one query.");
            }

            return engine.Related(
                origin, related, string.Equals(origin.ConnectionString, related.ConnectionString, StringComparison.Ordinal));
        }

        RefuseIfFile(origin, "related to another layer");
        RefuseIfFile(related, "related to another layer");

        bool same = string.Equals(
            origin.ConnectionString, related.ConnectionString, StringComparison.Ordinal);

        return new PostGisRelatedRecords(
            PoolFor(origin.ConnectionString),
            origin.Definition,
            related.Definition,
            same);
    }

    /// <summary>
    /// Refuses what only a database can do, for a layer served from a GeoParquet file.
    /// </summary>
    /// <remarks>
    /// <b>The last line, not the first.</b> Each face that reaches one of these already refuses a
    /// read-only or non-hosted layer in its own words — capabilities without Create, attachments
    /// gated on the hosted schema. This is here so that a face written later that forgets gets a
    /// sentence rather than an Npgsql parse error about a folder path.
    /// <para>
    /// <b>Tiling is refused before this, for every registered layer alike</b> — ADR-206, in
    /// <see cref="TileSourceFor"/>; from 2026-09-13 to 2026-10-20 a GeoParquet layer was tiled.
    /// </para>
    /// </remarks>
    /// <summary>
    /// A registered layer's writer, removing the attachments it keeps in the datastore of the features it deletes —
    /// ADR-207; any other layer's writer as it is.
    /// </summary>
    private IFeatureWriter Removing(PublishedLayer layer, IFeatureWriter writer) =>
        !layer.Definition.IsHosted && layer.AttachmentsIn == AttachmentPlaces.Datastore
            ? new AttachmentRemovingWriter(writer, (deleted, cancellation) => RemoveOrphanedAttachmentsAsync(layer, deleted, cancellation))
            : writer;

    /// <summary>
    /// Refuses to write to a class of an enterprise geodatabase, whichever door the write came through — ADR-389 §5.4.
    /// </summary>
    /// <remarks>
    /// <b>Beside the capabilities, not instead of them.</b> A layer that is not writable offers no editing, so a client that
    /// reads the layer's document never gets here; one that does not is refused before a statement is written rather than by
    /// what a direct edit of a branch-versioned table does to its history.
    /// </remarks>
    private static void RefuseIfGeodatabase(PublishedLayer layer, string what)
    {
        if (layer.Definition.Geodatabase is not null)
        {
            throw new QueryNotSupportedException(
                $"Layer '{layer.Definition.Name}' cannot be {what}: {GeodatabaseSources.ReadOnly}.");
        }
    }

    private static void RefuseIfFile(PublishedLayer layer, string what)
    {
        if (GeoParquetLocator.Is(layer.ConnectionString))
        {
            throw new QueryNotSupportedException(
                $"Layer '{layer.Definition.Name}' is served from a GeoParquet file, which cannot be "
                + $"{what}: the file is read in place and never written (ADR-066).");
        }

        // ADR-205: an Oracle layer's rows are edited in place (WriterFor), and nothing else is made for it — a history,
        // attachments or a GlobalID lookup would need tables in the customer's database, which this server never creates
        // (ADR-002 §4.2).
        if (SqlEngines.For(layer.ConnectionString) is { } sql)
        {
            throw new QueryNotSupportedException(
                $"Layer '{layer.Definition.Name}' is in a registered {sql.Name} database, which this server reaches through "
                + $"its own engine, so it cannot be {what} here (ADR-208).");
        }
    }

    /// <summary>
    /// A file's or an Oracle table's statement bound: the database layer's, lowered and never raised by the service.
    /// </summary>
    private static TimeSpan Lowered(PublishedLayer layer) =>
        layer.StatementTimeout is { } wanted && wanted > TimeSpan.Zero && wanted < StatementTimeout
            ? wanted
            : StatementTimeout;

    /// <inheritdoc/>
    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }

        _disposed = true;

        foreach (NpgsqlDataSource pool in _pools.Values)
        {
            pool.Dispose();
        }

        foreach (NpgsqlDataSource pool in _attachmentPools.Values)
        {
            pool.Dispose();
        }

        _pools.Clear();
    }
}

/// <summary>A layer's writer that tells the webhooks what each batch kept, after it was kept — ADR-266.</summary>
internal sealed class EditTellingWriter(
    IFeatureWriter inner, PublishedLayer layer, Func<PublishedLayer, EditOutcome, DateTimeOffset, CancellationToken, Task> edited,
    Func<PublishedLayer, CancellationToken, Task<DateTimeOffset>>? clock = null) : IFeatureWriter
{
    /// <inheritdoc/>
    public async Task<EditOutcome> ApplyAsync(EditBatch batch, CancellationToken cancellationToken)
    {
        // ADR-311 §5.11: before the inner writer's transaction begins — on the database's clock where the layer tracks its
        // changes, the one its history stamps the edit with (D-471).
        DateTimeOffset began = clock is not null && WebhookRaiser.TracksChanges(layer)
            ? await clock(layer, cancellationToken).ConfigureAwait(false)
            : DateTimeOffset.UtcNow;
        EditOutcome outcome = await inner.ApplyAsync(batch, cancellationToken).ConfigureAwait(false);
        await edited(layer, outcome, began, cancellationToken).ConfigureAwait(false);
        return outcome;
    }
}
