using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using Graticula.Features;
using Graticula.Platform.Catalog;

namespace Graticula.Host;

/// <summary>
/// Remembers what a table looks like, so the request path stops asking.
/// </summary>
/// <remarks>
/// <para>
/// <b>What this fixes (D-17).</b> Every FeatureServer request re-derived the
/// table's shape from the data source: the catalogue for the fields — it was
/// <c>information_schema.columns</c> then and is <c>pg_attribute</c> since 2026-09-09,
/// [D-231](../../docs/architecture-debt.md) — and <c>ST_EstimatedExtent</c> for the extent, two
/// round trips before any feature was read. Measured against a real layer on 2026-08-14, the fixed
/// rediscovery cost was <b>~4–6 ms per request</b> — 51–67% of a 100-row query
/// and 43% of a 1000-row query. The work is the same on every request and the
/// answer is the same on every request.
/// </para>
/// <para>
/// <b>A claim tested and refused.</b> The first justification written here was
/// that <c>information_schema.columns</c> degrades on a large database, because
/// it is a view over <c>pg_attribute</c>. That was measured — 1,500 tables and
/// 41,409 columns against 3,909 — and it is <b>false</b>: the timing did not
/// move, because the planner reaches <c>pg_class</c> by name through an index
/// rather than scanning. The justification for this cache is round-trip count
/// alone, which is a smaller claim than the one it replaced and is the one the
/// measurement supports.
/// </para>
/// <para>
/// <b>What is deliberately NOT cached: the catalogue entry.</b> A
/// <see cref="PublishedLayer"/> carries the sharing scope, the owner and the
/// started/stopped status — which is to say it carries the authorization
/// decision and the operational one. Caching those means a layer made private
/// stays readable, and a service stopped mid-incident keeps answering, for as
/// long as the entry lives. Across two servers on one platform store no local
/// invalidation can fix that, because the mutation happens in the other process.
/// So the catalogue is read on every request and only the <em>shape</em> is
/// remembered: two of the three round trips go away and the security-relevant
/// one stays. A cache that also held the sharing scope would be faster and would
/// be trading the wrong thing.
/// </para>
/// <para>
/// <b>The key is the identity of the table, not the name of the layer.</b> A
/// layer name can be unpublished and reused for a different table; keyed by
/// name, the new layer would inherit the old one's columns. Keyed by
/// <c>(connection, schema, table, geometry column)</c> that cannot happen — a
/// republish onto a different table is simply a different entry, and needs no
/// invalidation call that somebody has to remember to write.
/// </para>
/// </remarks>
internal sealed class ServiceContexts
{
    /// <summary>
    /// How long a remembered shape is trusted.
    /// </summary>
    /// <remarks>
    /// <para>
    /// <b>Bounded by a person, not by a benchmark.</b> The failure this backstops
    /// is a DBA altering a table underneath us: adding a column that clients then
    /// cannot see, or dropping one that queries then fail on with a database
    /// error instead of our own refusal. Nothing in this process learns of it, so
    /// the only bound is time. The bound that matters is how long somebody will
    /// wait before concluding the server is broken and restarting it — which is
    /// tens of seconds, not minutes.
    /// </para>
    /// <para>
    /// <b>And long enough to be worth having.</b> At one request a second this is
    /// a thirtyfold reduction in describes; at a hundred, three thousandfold. The
    /// curve is flat past this point, so a longer window buys almost nothing and
    /// costs the whole of the staleness above.
    /// </para>
    /// <para>
    /// <b>It is still a number chosen by argument rather than measured</b>, which
    /// is the weaker kind. It is written here with its reasoning so the reasoning
    /// can be disagreed with — the failure recorded in
    /// <see cref="AuthEndpoints.MinimumPasswordLength"/> was a number with no
    /// reasoning attached at all, and it survived for exactly that reason.
    /// </para>
    /// </remarks>
    public static readonly TimeSpan Lifetime = TimeSpan.FromSeconds(30);

    private readonly ConcurrentDictionary<Key, Entry> _entries = new();

    /// <summary>
    /// The last shape each layer was known to have, for when the database will not say.
    /// </summary>
    /// <remarks>
    /// <para>
    /// <b>[D-127](../../docs/architecture-debt.md), the half that made the claim
    /// misleading.</b> [ADR-026](../../docs/adr/ADR-026-serving-through-a-platform-store-outage.md)
    /// answers Q-95 with fifteen minutes of degraded serving, and the failure gate stopped
    /// the database and measured **thirty seconds**. Two caches, one fallback:
    /// `CatalogFallback` remembers *which service exists* for fifteen minutes, and this
    /// class remembered *what shape it has* for thirty seconds with no fallback at all —
    /// so every document that needs a field list died at thirty seconds however fresh the
    /// catalogue memory was.
    /// </para>
    /// <para>
    /// <b>Separate from <c>_entries</c> rather than a longer <see cref="Lifetime"/>.</b>
    /// Those are different questions. <see cref="Lifetime"/> is *how long before I ask
    /// again*, and its thirty seconds is bounded by how long a DBA's `ALTER TABLE` may go
    /// unnoticed — lengthening it would serve a stale field list to a healthy server,
    /// which is the failure that number exists to prevent. This is *what do I say when
    /// asking is impossible*, and there the alternative is not a stale answer but no
    /// answer.
    /// </para>
    /// <para>
    /// <b>Only written from a success, and never expiring on its own.</b> A remembered
    /// shape has no upper age here because the thing that bounds it is
    /// `CatalogFallback`'s window: a service whose catalogue memory has gone stale is
    /// refused before anything asks for its shape, so a second window would be a second
    /// number to keep in step with the first.
    /// </para>
    /// </remarks>
    private readonly ConcurrentDictionary<Key, LayerDescription> _known = new();

    /// <summary>
    /// Each layer's measured time extent, and when it was measured.
    /// </summary>
    /// <remarks>
    /// <para>
    /// <b>Here rather than in the WMS face — [D-160](../../docs/architecture-debt.md).</b>
    /// It lived as a <c>static</c> dictionary in <c>WmsEndpoints</c>, keyed by layer id,
    /// read and written and <em>never</em> removed from: the five-minute staleness check
    /// answers *may I trust this* and nothing was asking *should this still be here*. A
    /// republished layer gets a new id ([D-34](../../docs/architecture-debt.md) makes
    /// republishing the ordinary way to correct a name), so the count grew with the
    /// number of publications a deployment had ever made and the entries for layers that
    /// no longer exist were unreachable and immortal.
    /// </para>
    /// <para>
    /// <b>Moving it here is the whole fix.</b> <see cref="Forget(PublishedLayer?)"/> is already called by
    /// the unpublish and refresh paths and already clears both other memories; putting
    /// this one beside them means it is cleared by code that was already clearing
    /// everything else, rather than by a second thing somebody has to remember.
    /// </para>
    /// <para>
    /// <b>Keyed by layer id rather than by <see cref="Key"/>.</b> The other two are keyed
    /// by table, because two layers over one table have one shape. A time extent is a
    /// property of the *layer*: two layers over the same table can declare different time
    /// columns ([Q-129](../../docs/open-questions.md)), so sharing the entry would give
    /// one of them the other's extent.
    /// </para>
    /// </remarks>
    private readonly ConcurrentDictionary<Guid, (Graticula.Api.Wms.TimeDimension Extent, DateTimeOffset Measured)>
        _times = new();

    private readonly IServiceSources _connections;
    private readonly TimeProvider _clock;

    /// <summary>Creates the cache.</summary>
    /// <param name="connections">Where feature sources come from.</param>
    /// <param name="clock">The clock, so expiry is testable without waiting.</param>
    public ServiceContexts(IServiceSources connections, TimeProvider clock)
    {
        _connections = connections;
        _clock = clock;
    }

    /// <summary>How many shapes are remembered for a database that will not answer.</summary>
    /// <remarks>
    /// Reported by <c>/admin/health</c> beside <see cref="Count"/>, because the two answer
    /// different questions during an outage: how much is fresh, and how much can still be
    /// served.
    /// </remarks>
    public int KnownCount => _known.Count;

    /// <summary>How many shapes are currently remembered.</summary>
    /// <remarks>Reported by <c>/admin/health</c> so the cache is observable.</remarks>
    public int Count => _entries.Count;

    /// <summary>How many time extents are currently remembered.</summary>
    /// <remarks>
    /// <b>Reported so the cache is observable, which is what D-160 was about.</b>
    /// [Q-64](../../docs/open-questions.md) wants growth without corresponding load to be
    /// the signal that separates a leak from a warm cache, and a structure nobody can
    /// count poisons that measurement before it is taken.
    /// </remarks>
    public int TimeCount => _times.Count;

    /// <summary>A layer's remembered time extent, if it is still fresh.</summary>
    /// <param name="layerId">The layer.</param>
    /// <param name="lifetime">How long a measurement is trusted.</param>
    /// <param name="now">The clock.</param>
    /// <returns>The extent, or null to measure again.</returns>
    public Graticula.Api.Wms.TimeDimension? RememberedTime(Guid layerId, TimeSpan lifetime, DateTimeOffset now) =>
        _times.TryGetValue(
            layerId, out (Graticula.Api.Wms.TimeDimension Extent, DateTimeOffset Measured) held)
        && now - held.Measured < lifetime
            ? held.Extent
            : null;

    /// <summary>Remembers a layer's measured time extent.</summary>
    /// <param name="layerId">The layer.</param>
    /// <param name="extent">What was measured.</param>
    /// <param name="now">When.</param>
    public void RememberTime(
        Guid layerId, Graticula.Api.Wms.TimeDimension extent, DateTimeOffset now) =>
        _times[layerId] = (extent, now);

    /// <summary>
    /// The feature source and described shape for a layer.
    /// </summary>
    /// <param name="layer">The layer, freshly read from the catalogue.</param>
    /// <param name="cancellation">Cancellation.</param>
    /// <returns>The source and its shape.</returns>
    /// <remarks>
    /// <b>One describe per cold layer, not one per concurrent request.</b> The
    /// task is stored before it completes, so a burst against a layer nobody has
    /// touched yet produces a single round trip and N waiters. Storing the
    /// finished value instead would let a hundred simultaneous requests each
    /// issue their own describe — the stampede that makes a cache miss worse than
    /// no cache at all.
    /// </remarks>
    public async Task<(IFeatureSource Source, LayerDescription Description)> GetAsync(
        PublishedLayer layer, CancellationToken cancellation)
    {
        ArgumentNullException.ThrowIfNull(layer);

        (IFeatureSource source, LayerDescription table) =
            await TableAsync(layer, cancellation).ConfigureAwait(false);

        // <b>ADR-063's overrides, applied here and nowhere else.</b> Every face takes its
        // column names from this description — three document writers, the query path, the
        // write path, the filter readers, the tile attributes — so a hidden column removed
        // here is refused by each of them with the words it already uses for an unknown one,
        // and none of them has to know the decision exists.
        //
        // <b>After the cache and never inside it, and that is forced rather than chosen.</b>
        // The cache is keyed by the table, not the layer — see the class remarks — so two
        // layers over one table share one entry, and since migration 40 two services may
        // publish the same table with different labels. Overrides applied inside the cache
        // would give the second layer the first one's hidden columns. The catalogue entry is
        // read on every request, so a changed override is seen on the next one. For a layer
        // with none this returns the same instance and allocates nothing.
        LayerDescription described = FieldOverrides.Apply(table, layer.FieldOverrides);

        // <b>A layer that does not offer Query states no extent — found 2026-11-09.</b> The extent is read from the
        // rows, and over few rows it is where they are: a form's public, Create-only `_submit` view put the one
        // submitted point's coordinates in its FeatureServer, MapServer and VectorTileServer documents for anyone to
        // read. Here, beside the hidden columns and for the same reason, so that no face has to remember it. Null is
        // *unknown*, which is the truth for a caller who may not look.
        //
        // <b>Nor does a per-reader view — ADR-300 §5.4.</b> Its rows are each reader's own, and the description is
        // cached per table: the extent the first reader's rows had would be every later reader's.
        return (source, (CapabilityCeilings.Refuses(layer, "Query") || layer.IsPerReader) && described.Extent is not null
            ? described with { Extent = null }
            : described);
    }

    /// <summary>
    /// The layer's table as the table describes it, before the layer's overrides.
    /// </summary>
    /// <remarks>
    /// <para>
    /// <b>For the admin surface, and it is the one door around ADR-063 on purpose.</b> An
    /// operator has to see a hidden column in order to unhide it, and has to see which
    /// overrides name nothing (condition 3) — neither is possible from a description with
    /// the hidden columns already removed.
    /// </para>
    /// <para>
    /// <b>Nothing that serves data may call this.</b> A face that took its columns from here
    /// would serve every hidden column, which is the leak the decision is built to make
    /// impossible. It is named for what it returns rather than for its caller so that a
    /// reader reaching for it has to read that.
    /// </para>
    /// </remarks>
    public async Task<(IFeatureSource Source, LayerDescription Description)> TableAsync(
        PublishedLayer layer, CancellationToken cancellation)
    {
        ArgumentNullException.ThrowIfNull(layer);

        // ADR-369 §5.3: a version has its table's columns, described once from the table; its rows come from its own view.
        if (layer.DefaultVersion is { } standing)
        {
            (_, LayerDescription table) = await TableAsync(standing, cancellation).ConfigureAwait(false);
            return (_connections.SourceFor(layer), table with { Archived = false, ArchivedSince = null, Extent = null });
        }

        IFeatureSource source = _connections.SourceFor(layer);
        Key key = Key.Of(layer);
        DateTimeOffset now = _clock.GetUtcNow();

        Entry entry = _entries.GetOrAdd(key, _ => NewEntry(source, now));

        if (entry.ExpiresAt <= now)
        {
            // Replace only the entry we actually looked at. If another thread
            // renewed it first this loses the race and takes their entry, which
            // is the right outcome — two renewals of the same expired shape is
            // the stampede in slow motion.
            Entry renewed = NewEntry(source, now);

            entry = _entries.TryUpdate(key, renewed, entry)
                ? renewed
                : _entries.TryGetValue(key, out Entry? current) ? current : renewed;
        }

        try
        {
            LayerDescription described = await entry.Description.Value.ConfigureAwait(false);

            _known[key] = described;

            return (source, described);
        }
        catch (Exception failure) when (Unreachable(failure) && _known.ContainsKey(key))
        {
            /*
              <b>The database will not say, so this says what it last said.</b> D-127: the
              alternative here is not a stale field list, it is no document at all — every
              face that needs a shape refuses, which is what made ADR-026's fifteen minutes
              thirty seconds in practice.

              <b>The entry is still forgotten</b>, by the same reasoning as the catch below:
              a failed describe must not be remembered as the *current* answer, or one
              refused connection becomes a whole lifetime of refusals for a database that
              recovered immediately. What is kept is the older successful answer, which is
              a different thing.

              <b>Only for a source that could not be reached.</b> A database that answered
              and said the table is gone is telling the truth, and serving a remembered
              field list over it would present a dropped column as present — the failure
              `Lifetime` exists to bound, arriving through the door marked resilience.
            */
            _entries.TryRemove(new KeyValuePair<Key, Entry>(key, entry));

            // The remembered shape is the table's, and `GetAsync` applies the overrides to it
            // exactly as to a fresh one — an outage must not un-hide a hidden column.
            return (source, _known[key]);
        }
        catch
        {
            // A failed describe must not be remembered. Caching the failure
            // would turn one refused connection into a whole lifetime of
            // refusals for a database that recovered immediately — and the
            // caller who triggered it would be the only one to see a real
            // error. Removed by identity, so a renewal that has already
            // succeeded is not thrown away by a straggler's exception.
            _entries.TryRemove(new KeyValuePair<Key, Entry>(key, entry));
            throw;
        }
    }

    /// <summary>
    /// An entry whose describe has not started yet.
    /// </summary>
    /// <remarks>
    /// <b>Lazy, because <c>GetOrAdd</c> is not atomic.</b> Its factory may run on
    /// several threads at once and all but one result is discarded — so a factory
    /// that started the round trip would start several and throw most away, at
    /// the exact moment the database is least able to take them. Wrapping the
    /// task in a <see cref="Lazy{T}"/> means the discarded entries never touch
    /// <c>.Value</c> and never issue anything: the losers cost an allocation, not
    /// a query. <c>ExecutionAndPublication</c> is the default and is the mode
    /// that guarantees the factory runs once.
    /// </remarks>
    private static Lazy<Task<LayerDescription>> Describe(IFeatureSource source) =>
        new(() => source.DescribeAsync(CancellationToken.None));

    /// <summary>
    /// Describes a layer's table again and replaces its entry once the answer is in — ADR-218, for a pinned service.
    /// </summary>
    /// <remarks>
    /// <b>Replaced after, never removed before.</b> A request arriving while this runs reads the entry it would have
    /// read, so renewing ahead of <see cref="Lifetime"/> means no request ever meets an expired one. A failure leaves
    /// the old entry, which expires as it would have, and is thrown to the caller.
    /// </remarks>
    public async Task RenewAsync(PublishedLayer layer)
    {
        ArgumentNullException.ThrowIfNull(layer);

        IFeatureSource source = _connections.SourceFor(layer.DefaultVersion ?? layer);
        Key key = Key.Of(layer);
        Entry renewed = NewEntry(source, _clock.GetUtcNow());

        LayerDescription described = await renewed.Description.Value.ConfigureAwait(false);

        _entries[key] = renewed;
        _known[key] = described;
    }

    /// <summary>A fresh entry for a source, valid from now.</summary>
    /// <remarks>
    /// <b>The describe is not given the caller's cancellation token</b>, and that
    /// is deliberate. One task is shared by every waiter, so cancelling it
    /// because the first caller closed their browser would fail everybody else
    /// waiting on the same round trip. The statement timeout on the pool
    /// (<see cref="LayerConnections.StatementTimeout"/>) is what bounds it
    /// instead, and that one cannot be lost to a race.
    /// </remarks>
    private static Entry NewEntry(IFeatureSource source, DateTimeOffset now) =>
        new(Describe(source), now + Lifetime);

    /// <summary>Whether a failure means the source could not be reached.</summary>
    /// <remarks>
    /// <b>The same discriminator <see cref="SourceBreaker.Unreachable"/> uses, called
    /// rather than repeated.</b> Two copies of *what counts as an outage* is two places
    /// for a `PostgresException` to start being treated as one, and the consequence here
    /// is worse than there: this one would serve a remembered field list over a table that
    /// really had changed.
    /// </remarks>
    private static bool Unreachable(Exception failure) =>
        failure is not OperationCanceledException && SourceBreaker.Unreachable(failure);

    /// <summary>
    /// The shape a layer's table last described itself as, with the layer's overrides applied — without asking
    /// the source — or null when this process has never had a successful answer, or has been told to forget it.
    /// </summary>
    /// <param name="layer">The layer.</param>
    /// <returns>The shape, or null.</returns>
    /// <remarks>
    /// <para>
    /// <b>For a tile served stale while its source refuses — ADR-010 §5.1a, owner decision 2026-09-29.</b> A tile's
    /// cache key is built from the layer's columns, so finding the expired copy needs the shape; and the source
    /// that cannot build the tile cannot describe itself either. <see cref="TableAsync"/> already answers from
    /// <c>_known</c> when the source is unreachable; a quiesced source or a full budget refuses before that fallback
    /// is reached — <see cref="LayerConnections.SourceFor"/> throws for a quiesced one — so the tile route asks
    /// here instead, and only after its own build was refused.
    /// </para>
    /// <para>
    /// <b>The overrides are applied as <see cref="GetAsync"/> applies them</b>, so a column hidden since the shape
    /// was read stays hidden, and the key built from this is the key the layer has now: a tile built before the
    /// override changed is under another key and is not found.
    /// </para>
    /// <para>
    /// <b>What it cannot know</b> is a change the table went through while the source was refusing — the DBA's
    /// <c>ALTER TABLE</c> a quiesce is taken for. The tiles found under this shape were right when they were built,
    /// and the first describe after the source answers again moves the key, as it does after any change.
    /// </para>
    /// </remarks>
    public LayerDescription? Remembered(PublishedLayer layer)
    {
        ArgumentNullException.ThrowIfNull(layer);

        return _known.TryGetValue(Key.Of(layer), out LayerDescription? known)
            ? FieldOverrides.Apply(known, layer.FieldOverrides)
            : null;
    }

    /// <summary>
    /// The table's columns as this server last read them and as the source answers now — ADR-017 §3.1 step 3,
    /// <i>has the source changed</i>.
    /// </summary>
    /// <remarks>
    /// <b>Asked, not polled.</b> A-023 asked whether a fingerprint could be polled cheaply and the product took the
    /// fallback — a shape is read again after <see cref="Lifetime"/> and on an error — so between those this server
    /// does not know a table moved. An operator meeting <i>the map is showing old data</i> can ask, and this reads the
    /// table once, now, beside what is remembered. Neither is the overridden shape a face serves: this compares
    /// tables, which is what a DBA changes. Nothing is forgotten or replaced by asking.
    /// </remarks>
    /// <param name="layer">The layer.</param>
    /// <param name="cancellation">Cancellation.</param>
    /// <returns>What was remembered (null when nothing has read it since start), what the source says now (null when
    /// it would not say), and why not.</returns>
    public async Task<(LayerDescription? Remembered, LayerDescription? Now, string? Error)> CompareAsync(
        PublishedLayer layer, CancellationToken cancellation)
    {
        ArgumentNullException.ThrowIfNull(layer);

        _known.TryGetValue(Key.Of(layer), out LayerDescription? remembered);

        try
        {
            LayerDescription now = await _connections.SourceFor(layer).DescribeAsync(cancellation).ConfigureAwait(false);
            return (remembered, now, null);
        }
        catch (Exception failure) when (failure is not OperationCanceledException)
        {
            return (remembered, null, failure.Message);
        }
    }

    /// <summary>
    /// Forgets a layer's shape.
    /// </summary>
    /// <param name="layer">The layer, or null to forget everything.</param>
    /// <remarks>
    /// Called by the admin path after anything that could have changed a table.
    /// Republishing onto a different table does not need this — that is a
    /// different key — but an operator who has just altered a table and does not
    /// want to wait out <see cref="Lifetime"/> does.
    /// </remarks>
    public void Forget(PublishedLayer? layer)
    {
        // ADR-012 phase 0 item 2: what this node forgets, the site's other nodes forget too. The detail names the table
        // and never the connection, which carries a password and is heard by every listening session.
        Announcer?.Announce(
            layer is null ? SiteAnnouncements.Shapes : SiteAnnouncements.Shape,
            layer is null ? "" : $"{layer.Id:N}|{layer.Definition.SchemaName}|{layer.Definition.TableName}|{layer.Definition.GeometryColumn}");

        ForgetHere(layer);
    }

    /// <summary>Tells the site's other nodes of what this one forgets — ADR-012; set at startup.</summary>
    public SiteAnnouncements? Announcer { get; set; }

    /// <summary>What another node announced it forgot: every connection's entry for that table, and the layer's times.</summary>
    /// <param name="detail">The layer id, schema, table and geometry column, separated by <c>|</c>.</param>
    public void ForgetAnnounced(string detail)
    {
        string[] parts = detail.Split('|');

        if (parts.Length < 4 || !Guid.TryParse(parts[0], out Guid id))
        {
            ForgetHere(null);
            return;
        }

        string? geometry = parts[3].Length == 0 ? null : parts[3];

        foreach (Key key in _entries.Keys)
        {
            if (key.Schema == parts[1] && key.Table == parts[2] && key.Geometry == geometry)
            {
                _entries.TryRemove(key, out _);
            }
        }

        foreach (Key key in _known.Keys)
        {
            if (key.Schema == parts[1] && key.Table == parts[2] && key.Geometry == geometry)
            {
                _known.TryRemove(key, out _);
            }
        }

        _times.TryRemove(id, out _);
    }

    /// <summary>Forgets on this node only.</summary>
    /// <param name="layer">The layer, or null for every one.</param>
    public void ForgetHere(PublishedLayer? layer)
    {
        if (layer is null)
        {
            _entries.Clear();
            _known.Clear();
            _times.Clear();
            return;
        }

        Key key = Key.Of(layer);

        _entries.TryRemove(key, out _);

        // <b>D-160: the time extent goes with them.</b> It used to live in the WMS face
        // and outlive every layer it described, because nothing on this path knew it
        // existed.
        _times.TryRemove(layer.Id, out _);

        // <b>Both, and the second one is the point.</b> An operator who has just altered a
        // table and asked the server to forget it must not have the old shape served back
        // to them the next time the database hiccups. Forgetting one of two memories is
        // not forgetting.
        _known.TryRemove(key, out _);
    }

    /// <summary>
    /// Forgets what was measured about one layer by id, when the layer itself is already gone.
    /// </summary>
    /// <param name="layerId">The layer that no longer exists.</param>
    /// <remarks>
    /// <b>For the replacement path, which deletes rows before anything can be handed a
    /// <see cref="PublishedLayer"/> for them.</b> ADR-057 §5e replaces a whole composition in one
    /// transaction and reports the ids it removed; those ids are all that is left of the layers,
    /// and <see cref="_times"/> is the memory keyed by them. Leaving them is
    /// [D-160](../../docs/architecture-debt.md) exactly — entries for layers that no longer exist,
    /// unreachable and immortal — reached this time by a path that did not exist when that was
    /// fixed.
    /// <para>
    /// The two table-keyed memories are deliberately untouched. They describe a <i>table</i>, and
    /// a replaced composition usually serves the same tables: dropping them would throw away a
    /// correct answer and buy a round trip.
    /// </para>
    /// </remarks>
    public void Forget(Guid layerId) => _times.TryRemove(layerId, out _);

    /// <summary>What makes two layers the same table.</summary>
    private readonly record struct Key(string Connection, string Schema, string Table, string? Geometry)
    {
        public static Key Of(PublishedLayer layer) => new(
            layer.ConnectionString,
            (layer.DefaultVersion ?? layer).Definition.SchemaName,
            (layer.DefaultVersion ?? layer).Definition.TableName,
            layer.Definition.GeometryColumn);
    }

    /// <summary>A remembered shape and when to stop trusting it.</summary>
    private sealed record Entry(Lazy<Task<LayerDescription>> Description, DateTimeOffset ExpiresAt);
}
