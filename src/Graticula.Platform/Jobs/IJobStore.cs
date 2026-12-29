using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;

namespace Graticula.Platform.Jobs;

/// <summary>
/// Which of a kind's jobs a claim takes, by their subject — D-524. <see cref="Only"/> takes jobs with the subject;
/// <see cref="Except"/> takes every other, those with no subject among them.
/// </summary>
/// <param name="Subject">The subject, compared exactly.</param>
/// <param name="Excluded">True to take every job but those with it.</param>
public sealed record JobSubjectFilter(string Subject, bool Excluded)
{
    /// <summary>Jobs with this subject only.</summary>
    public static JobSubjectFilter Only(string subject) => new(subject, false);

    /// <summary>Every job but those with this subject.</summary>
    public static JobSubjectFilter Except(string subject) => new(subject, true);
}

/// <summary>What kind of long work a job is.</summary>
/// <remarks>
/// <b>One value, and the enumeration exists anyway.</b> The alternative is a bare string, and
/// <see href="../../../docs/architecture-debt.md">D-74</see> is about what happens when a set of
/// values has no single place that names them all: five parsers were left behind by one new sharing
/// scope. A closed set with a check constraint beside it costs nothing now and is the thing that makes
/// the second value cheap.
/// </remarks>
public enum JobKind
{
    /// <summary>
    /// Looking inside a File Geodatabase to see what it holds.
    /// </summary>
    /// <remarks>
    /// <b>Cheap, and separate from the import for that reason.</b> An operator cannot name a layer they
    /// have not seen — one of the owner's real archives holds 55 — so this answers *what is in here* and
    /// the import takes one of the answers. Listing reads headers; importing reads features, and making
    /// a screen wait for the second before offering the first would make choosing as slow as importing.
    /// </remarks>
    GeodatabaseInspect,

    /// <summary>
    /// Reading one layer of a File Geodatabase into the datastore — [ADR-037]'s first job.
    /// </summary>
    GeodatabaseImport,

    /// <summary>
    /// Filling a vector tile service's cache ahead of its callers —
    /// <see href="../../../docs/adr/ADR-093-seeding-the-tile-cache.md">ADR-093</see>,
    /// [ADR-010] §6.
    /// </summary>
    /// <remarks>
    /// <b>The first kind that reads a data source rather than a file</b>, which is the day
    /// [ADR-011] condition 1 said its vacuous half would stop being vacuous: every tile it builds
    /// takes a lease from <c>ConnectionBudget</c> against the layer's source, as a read does.
    /// </remarks>
    TileSeed,

    /// <summary>
    /// Writing a vector tile service's tiles into a package a client can take offline — a VTPK or a PMTiles
    /// archive — <see href="../../../docs/adr/ADR-098-vector-tiles-can-be-exported-as-a-package.md">ADR-098</see>.
    /// </summary>
    /// <remarks>
    /// <b>A seed's walk with a file at the end of it.</b> Every tile is the tile the route would serve, taken from
    /// the cache or built under the same permit a seed takes; what is new is that the bytes are also kept, and
    /// written into one file the caller downloads.
    /// </remarks>
    TileExport,

    /// <summary>
    /// Writing the rows of some of a service's layers into a file a caller can download — a GeoPackage, a
    /// Shapefile, a workbook and the rest —
    /// <see href="../../../docs/adr/ADR-106-a-layer-s-data-can-be-exported-as-a-file.md">ADR-106</see>.
    /// </summary>
    /// <remarks>
    /// <b>A tile export's shape with rows for tiles.</b> The claim, the lease, the checkpoint, the file with a lifetime
    /// and the one disk budget are ADR-098's; what is different is what is written — the host reads each layer through
    /// its feature source and the import reader's GDAL makes the format — and who may ask, which is any signed-in
    /// reader of a service that offers <c>Extract</c>, not only the people who manage it.
    /// </remarks>
    FeatureExport,

    /// <summary>
    /// A task of the Spatial Analysis Service run over hosted layers, its result a new hosted layer —
    /// <see href="../../../docs/adr/ADR-222-geoprocessing-is-built-in-analysis-tools.md">ADR-222</see>.
    /// </summary>
    Analysis,

    /// <summary>
    /// One tool of a user's Python toolbox, run in a fenced process —
    /// <see href="../../../docs/adr/ADR-223-user-tools-run-sandboxed-on-grapy.md">ADR-223</see>. Its parameters,
    /// results and messages are kept where an analysis's are; the kind is what keeps the two runners apart.
    /// </summary>
    Tool,

    /// <summary>
    /// Packing a group's items into one file, or putting the items of such a file into a group —
    /// <see href="../../../docs/adr/ADR-383-a-group-s-content-can-be-carried-to-another-deployment.md">ADR-383</see>.
    /// </summary>
    GroupPackage,

    /// <summary>
    /// A notebook's Python process, held while its cells are run —
    /// <see href="../../../docs/adr/ADR-385-studio-runs-notebooks.md">ADR-385</see>.
    /// </summary>
    Notebook,
}

/// <summary>Where a job has got to.</summary>
/// <remarks>
/// <para>
/// <b>Five states, and <see cref="Cancelled"/> is reached by three kinds only.</b> It is in the schema
/// because a job somebody can watch is a job somebody will want to stop, and widening a check
/// constraint later is cheaper than discovering the state was needed. **A tile seed can be cancelled
/// since ADR-093, a tile export since ADR-098 and a feature export since ADR-106; nothing else can**, because stopping a worker
/// mid-write needs a decision about what it leaves behind. A seed leaves cached tiles, each of which
/// is exactly what serving would have written; an export leaves those too, and its half-written
/// package is deleted — nobody can download it, so there is nothing to keep. An import leaves a
/// half-filled table, and that decision has not been taken. Until 2026-09-29 this paragraph said
/// the state was reachable by nothing.
/// </para>
/// <para>
/// <b>There is no <c>retrying</c>.</b> A job that failed is failed; asking again is a new job with a
/// new record, because a status that means *failed once and is now running* cannot answer *when did
/// this succeed*.
/// </para>
/// </remarks>
public enum JobStatus
{
    /// <summary>Recorded, not yet picked up.</summary>
    Queued,

    /// <summary>A worker has it.</summary>
    Running,

    /// <summary>It finished and did what it said.</summary>
    Done,

    /// <summary>It stopped and <see cref="JobRecord.Failure"/> says why.</summary>
    Failed,

    /// <summary>Stopped on purpose. <b>Only a tile seed, a tile export or a feature export can reach this state</b> — see the type's remarks.</summary>
    Cancelled,
}

/// <summary>One piece of long work, as the store holds it.</summary>
/// <param name="Id">Its identity, and its address under <c>/admin/jobs</c>.</param>
/// <param name="Kind">What sort of work.</param>
/// <param name="Status">Where it has got to.</param>
/// <param name="Progress">
/// How far along, 0–100. <b>A report rather than a promise</b> — a worker that cannot say leaves it at
/// zero, which is honest, and the store refuses a figure outside the range because a worker that
/// counted features instead of fractions would otherwise report 140%.
/// </param>
/// <param name="Owner">Whose job it is. Never null; see <see cref="IJobStore"/>.</param>
/// <param name="Subject">
/// What the work is about, in one string a person can read — for an import, the layer being made.
/// Deliberately not structured: a screen shows it, nothing parses it.
/// </param>
/// <param name="Detail">What was asked for and what came of it, as JSON, or null.</param>
/// <param name="Failure">Why it stopped, when it did.</param>
/// <param name="Created">When it was recorded.</param>
/// <param name="Started">When a worker took it, or null.</param>
/// <param name="Finished">When it stopped, either way, or null.</param>
/// <param name="ClaimedBy">
/// Which worker took it, or null while it is still queued.
/// <b>[D-96](../../../docs/architecture-debt.md): a failure has to name a program somebody
/// is running.</b> `for update skip locked` gives the row to whoever asks first, which is
/// ADR-011 §3.2 working as designed; what the table could not say is who that was.
/// </param>
/// <param name="Protocol">
/// Which version of the request shape <paramref name="Detail"/> is written in. A worker
/// claims a job only when it speaks that version or later.
/// </param>
/// <param name="Tenant">
/// The tenant it was started in — ADR-204; read on a claim only, so its worker runs as that tenant.
/// </param>
public sealed record JobRecord(
    Guid Id,
    JobKind Kind,
    JobStatus Status,
    int Progress,
    Guid Owner,
    string? Subject,
    string? Detail,
    string? Failure,
    DateTimeOffset Created,
    DateTimeOffset? Started,
    DateTimeOffset? Finished,
    string? ClaimedBy = null,
    int Protocol = 1,
    Guid? Tenant = null);

/// <summary>
/// A record of long work, so a request that cannot be answered now can be answered later.
/// </summary>
/// <remarks>
/// <para>
/// <b>[ADR-037], and the first increment of [ADR-011] rather than its implementation.</b> ADR-011
/// describes fair-shared scheduling, an OGC API Processes surface and one engine two subsystems share.
/// **None of that is here.** What is here is a row per request with a status somebody can poll, because
/// reading a File Geodatabase takes minutes and cannot be answered on the request that asks for it.
/// </para>
/// <para>
/// <b>Naming it a record rather than a queue is the point.</b> Building the queue to hold one job type
/// would decide ADR-011's open questions by accident, which is what §82 exists to prevent and what
/// <see href="../../../docs/architecture-debt.md">D-46</see> records happening to the UI. When there is
/// a second job kind and they contend, that is the evidence the queue needs — and it will be evidence
/// rather than a guess.
/// </para>
/// <para>
/// <b>Every method takes who is asking, and the owner is not nullable.</b> A job is somebody's: the
/// status surface shows a caller their own and an administrator everybody's, which is the same two-axis
/// shape <see cref="Identity.IGroupDirectory"/> uses. A nullable owner would make *whose is this*
/// unanswerable for exactly the rows where it matters — an import that wrote a table into somebody's
/// content.
/// </para>
/// <para>
/// <b>Claiming is here, and the first version of this file argued it should not be.</b> That version
/// said the absence of a <c>TakeNextAsync</c> was load-bearing, and that adding one later would be *a
/// decision*. It was already decided: [ADR-011] §3.2 chose
/// <c>SELECT … FOR UPDATE SKIP LOCKED</c> on PostgreSQL on 2026-08-12, and §3.3 chose
/// <c>LISTEN</c>/<c>NOTIFY</c> for wake-up with polling as the fallback. **So the comment was not
/// cautious, it was uninformed** — it presented a settled question as an open one, which is worse than
/// either answer because the next reader would have believed it.
/// </para>
/// <para>
/// <b>What is still not here is the rest of ADR-011:</b> no fair-shared scheduling, no job classes,
/// no OGC API Processes surface. The lease and its reclaim sweep are here since migration 45
/// ([D-243](../../../docs/architecture-debt.md)); this sentence listed them as absent until then. `SKIP LOCKED` is the one mechanism a second worker
/// needs in order not to take the same row, and it is here because the deployment has the worker in a
/// **separate container** ([ADR-016](../../../docs/adr/ADR-016-packaging-deployment-upgrade.md) §2) —
/// so *one process creates a job and the same process runs it*, which the old comment assumed, was
/// never the shape.
/// </para>
/// </remarks>
public interface IJobStore
{
    /// <summary>Records a job as queued.</summary>
    /// <param name="owner">Whose it is.</param>
    /// <param name="kind">What sort of work.</param>
    /// <param name="subject">What it is about, for a person to read.</param>
    /// <param name="detail">What was asked for, as JSON, or null.</param>
    /// <param name="cancellationToken">Cancellation.</param>
    /// <returns>The record, as stored.</returns>
    /// <param name="protocol">
    /// Which version of the request shape <paramref name="detail"/> is written in. A worker
    /// claims a job only when it speaks that version or later —
    /// [D-96](../../../docs/architecture-debt.md).
    /// </param>
    Task<JobRecord> CreateAsync(
        Guid owner,
        JobKind kind,
        string? subject,
        string? detail,
        CancellationToken cancellationToken,
        int protocol = 1);

    /// <summary>One job, or null when there is none with that id.</summary>
    /// <param name="id">Which job.</param>
    /// <param name="asking">Who wants to know.</param>
    /// <param name="administrator">Whether they may see anybody's.</param>
    /// <param name="cancellationToken">Cancellation.</param>
    /// <returns>The job, or null.</returns>
    /// <remarks>
    /// <b>Null for *not yours* as well as for *not there*, and that is deliberate.</b> A 404 and a 403
    /// on a job id are the same answer to the caller who should not have it — ADR-018's reasoning for
    /// private content, applied here: a 403 on an id confirms the job exists, which turns this into a
    /// way to learn what other people are doing.
    /// </remarks>
    Task<JobRecord?> FindAsync(
        Guid id, Guid asking, bool administrator, CancellationToken cancellationToken);

    /// <summary>Jobs this caller may see, newest first.</summary>
    /// <param name="asking">Who is asking.</param>
    /// <param name="all">True to list everybody's, which the caller must have earned.</param>
    /// <param name="unfinishedOnly">True for only what is queued or running.</param>
    /// <param name="cancellationToken">Cancellation.</param>
    /// <returns>The jobs.</returns>
    Task<IReadOnlyList<JobRecord>> ListAsync(
        Guid asking, bool all, bool unfinishedOnly, CancellationToken cancellationToken);

    /// <summary>Marks a job as taken by a worker.</summary>
    /// <param name="id">Which job.</param>
    /// <param name="cancellationToken">Cancellation.</param>
    /// <returns>True when it moved from queued to running.</returns>
    /// <remarks>
    /// <b>False when it was not queued, rather than an exception.</b> The caller's question is *may I
    /// run this*, and *somebody already is* is an answer to it.
    /// </remarks>
    Task<bool> StartAsync(Guid id, CancellationToken cancellationToken);

    /// <summary>
    /// Takes the oldest queued job of a kind, and marks it running in the same breath.
    /// </summary>
    /// <param name="kind">Which sort of work this worker can do.</param>
    /// <param name="cancellationToken">Cancellation.</param>
    /// <returns>The job, now running, or null when there is nothing queued.</returns>
    /// <remarks>
    /// <para>
    /// <b>[ADR-011] §3.2's mechanism, not a new one:</b> <c>SELECT … FOR UPDATE SKIP LOCKED</c>, chosen
    /// there because the platform store is PostgreSQL only (Q-70) and two workers must not take the
    /// same row. `SKIP LOCKED` is the part that matters — without it the second worker waits on the
    /// first one's lock and the pool serialises itself while looking like it is running in parallel.
    /// </para>
    /// <para>
    /// <b>Filtered by kind, because a worker can only do what it carries.</b> The reader process
    /// reads geodatabases; handing it something else would be a job that fails for a reason nobody
    /// chose. <b>It is a .NET child process with GDAL linked in, not a Python image</b> — ADR-037
    /// §5a reversed that on 2026-08-19 and this sentence said otherwise until 2026-09-09.
    /// </para>
    /// <para>
    /// <b>And it takes a lease — D-243, migration 45.</b> This paragraph said until 2026-09-11 that the
    /// lease was *deliberately absent*, and that building one would be *guessing at a timeout with
    /// nothing measured behind it*. The guess turned out not to be the hard part: the lease is renewed
    /// on its own clock beside the work (<see cref="JobLease"/>), so its length is a statement about
    /// how long a dead worker may hold a job rather than about how long work takes — and that is a
    /// number to choose and write down, which ADR-011 §3.4 now does. See
    /// <see cref="RenewAsync"/> and <see cref="ReclaimAsync"/>.
    /// </para>
    /// </remarks>
    /// <param name="worker">
    /// What this claimant is, written onto the row it takes.
    /// <b>[D-96](../../../docs/architecture-debt.md): a Python worker built and reversed earlier
    /// the same day was still running in a container three hours later, still polling this
    /// table.</b> It claimed a real upload and failed it with `KeyError: 'archive'` — a
    /// failure describing a program nobody was running, which took about forty minutes to trace.
    /// `for update skip locked` gives the row to whoever asks first, which is ADR-011 §3.2
    /// working as designed; what the table could not say is who that was.
    /// </param>
    /// <param name="speaks">
    /// The highest request-shape version this claimant understands. A job written in a later
    /// shape is left alone rather than claimed and failed.
    /// <b>This binds only workers that read it.</b> A foreign worker ignoring the column claims
    /// as before, and is diagnosed by <paramref name="worker"/> rather than prevented —
    /// stating otherwise would be a guarantee this store cannot keep.
    /// </param>
    /// <param name="subject">
    /// Which of the kind's jobs to take by their subject, or null for any — D-524: a server runs a GenerateRaster run and
    /// a spatial analysis side by side, each claimed by the slot that is free.
    /// </param>
    Task<JobRecord?> ClaimAsync(
        JobKind kind, string worker, int speaks, CancellationToken cancellationToken, JobSubjectFilter? subject = null);

    /// <summary>Reports how far along a running job is.</summary>
    /// <param name="id">Which job.</param>
    /// <param name="percent">0–100. Outside that range is refused rather than clamped.</param>
    /// <param name="cancellationToken">Cancellation.</param>
    /// <remarks>
    /// <b>Refused rather than clamped, because a clamp hides the bug.</b> A worker reporting 140% has
    /// counted the wrong thing, and silently storing 100 would make it look finished.
    /// </remarks>
    Task ProgressAsync(Guid id, int percent, CancellationToken cancellationToken);

    /// <summary>Marks a job finished, one way or the other.</summary>
    /// <param name="id">Which job.</param>
    /// <param name="status">
    /// <see cref="JobStatus.Done"/> or <see cref="JobStatus.Failed"/>, or <see cref="JobStatus.Cancelled"/> for an
    /// analysis or a tool run (D-531), which lands on no other kind. Anything else is refused.
    /// </param>
    /// <param name="detail">What came of it, as JSON, or null to leave what is there.</param>
    /// <param name="failure">Why it stopped, when it failed.</param>
    /// <param name="cancellationToken">Cancellation.</param>
    /// <remarks>
    /// <b>A failure must carry a reason.</b> A job that says only *failed* is a job nobody can act on,
    /// and the store refuses one rather than trusting every caller to remember.
    /// </remarks>
    /// <param name="worker">
    /// The claimant finishing it, or null for a caller that is not a worker. <b>When given, the
    /// finish lands only while that worker still holds the job</b> — D-243: a worker whose lease
    /// lapsed and whose job was reclaimed and claimed again elsewhere must not overwrite the new
    /// claimant's answer with its own late one.
    /// </param>
    Task FinishAsync(
        Guid id,
        JobStatus status,
        string? detail,
        string? failure,
        CancellationToken cancellationToken,
        string? worker = null);

    /// <summary>Extends the lease a worker holds on a running job — D-243.</summary>
    /// <param name="id">Which job.</param>
    /// <param name="worker">The claimant, as it named itself when it claimed.</param>
    /// <param name="cancellationToken">Cancellation.</param>
    /// <returns>
    /// True while the worker still holds the job. <b>False means it has been reclaimed</b>, and
    /// the worker should stop at its next checkpoint rather than keep writing — ADR-011 §3.9 and
    /// A-030: a partitioned worker must find out, and this is how.
    /// </returns>
    Task<bool> RenewAsync(Guid id, string worker, CancellationToken cancellationToken);

    /// <summary>
    /// Takes back every running job whose lease has lapsed, and says what became of each — D-243.
    /// </summary>
    /// <param name="cancellationToken">Cancellation.</param>
    /// <returns>The jobs reclaimed, and whether each was queued again or failed.</returns>
    /// <remarks>
    /// <para>
    /// <b>What happens is the kind's declared re-run behaviour, ADR-011 §3.4.</b> A
    /// <see cref="JobRerun.Harmless"/> kind is queued again, once; the second loss fails it. Any
    /// other kind is failed with a sentence naming the worker that lost it, because running it
    /// again is either refused or unsafe — an import re-run leaves a filled table behind the
    /// refusal.
    /// </para>
    /// <para>
    /// <b>A row claimed by a build that sets no lease</b> is treated as lost an hour after it
    /// started — <see cref="JobLease.UnleasedGrace"/> — and is failed rather than queued, since
    /// nothing can say whether its worker is still at it.
    /// </para>
    /// </remarks>
    Task<IReadOnlyList<JobReclaim>> ReclaimAsync(CancellationToken cancellationToken);
}
