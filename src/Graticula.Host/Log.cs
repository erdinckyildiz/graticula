using System;
using Microsoft.Extensions.Logging;

namespace Graticula.Host;

/// <summary>
/// Source-generated log messages.
/// </summary>
/// <remarks>
/// <para>
/// CA1848 flags <c>ILogger.LogWarning</c> and friends because each call boxes
/// its arguments and formats eagerly. On a startup path called three times that
/// is irrelevant — but this is a server where A-037 established allocation as
/// the binding constraint, and logging is exactly the thing that migrates from
/// the startup path to the request path without anyone deciding to move it.
/// </para>
/// <para>
/// Doing it the generated way from the start costs a few lines now and removes
/// the judgement call later.
/// </para>
/// </remarks>
internal static partial class Log
{
    // <b>An EventId is unique, and three of them were not.</b> Found 2026-08-19: 1008 named both
    // `AuthorizationIsPortalShaped` and `OverlayKilled`, 1010 named `SetupStillPending` and
    // `OverlayWorkersReclaimed`, and 1014 named three unrelated messages — a datastore refusal, a
    // query's timings and a configuration warning. An operator filtering on an id got two or three
    // things, which is worse than no id: the number reads as an identity.
    //
    // The first declaration of each shared number kept it, so a filter that already worked still
    // works, and the later ones moved to 1017 through 1020. **The check is
    // `LogEventIdTests`, not this comment** — the same lesson as the debt register, where a numbering
    // collision took three entries to notice and then got a tool.
    //
    // The next id is 1413 (2026-10-12; it said 1066 long after 1409 was taken) — so read the tail of this
    // file rather than trusting a number in a comment.

    /// <summary>
    /// One request, with its query string redacted.
    /// </summary>
    /// <remarks>
    /// <b>This replaces ASP.NET's own request logging, which writes the raw URL.</b>
    /// ADR-015 §4.1: a token may travel in the query string because Esri clients put
    /// it there, and *"redaction is the code path, and logging the raw query on a
    /// token-bearing route is the bug"*. The framework's line is filtered off in
    /// `Program`; this is what is written instead.
    /// </remarks>
    /// <param name="logger">The logger.</param>
    /// <param name="method">The HTTP method.</param>
    /// <param name="path">The path.</param>
    /// <param name="query">The query string, already redacted.</param>
    /// <param name="status">The status code answered.</param>
    /// <param name="connection">
    /// Kestrel's own connection id, which is the only thing that ties this line to what the
    /// transport did — [D-173](../../docs/architecture-debt.md).
    /// </param>
    [LoggerMessage(
        EventId = 1032,
        Level = LogLevel.Information,
        Message = "{Method} {Path}{Query} - {Status} [{Connection}]")]
    public static partial void Request(
        ILogger logger, string method, string? path, string query, int status, string connection);

    [LoggerMessage(
        EventId = 1024,
        Level = LogLevel.Information,
        Message = "The geodatabase inspector is not running: this deployment did not ship the reader, "
                + "so there is nothing it could claim. Uploading a File Geodatabase is refused at the "
                + "door with the same reason, and every other import is unaffected.")]
    public static partial void InspectorIdleWithoutReader(ILogger logger);

    [LoggerMessage(
        EventId = 1025,
        Level = LogLevel.Warning,
        Message = "The geodatabase inspector could not claim work and will try again shortly. The "
                + "platform database is the thing it asks, so this is usually that being briefly away "
                + "— the loop does not exit, because a worker that ends on a failed claim needs a "
                + "restart to come back.")]
    public static partial void InspectorClaimFailed(ILogger logger, System.Exception? exception);

    [LoggerMessage(
        EventId = 1046,
        Level = LogLevel.Warning,
        Message = "A worker has failed to claim work {Times} times over {Minutes:0.#} minutes, "
                + "with the same reason each time: {Reason}. The first one carries the stack "
                + "trace; this line exists so that a reader can tell *still away* from *the "
                + "worker died* without the log growing by a stack trace every three seconds "
                + "(D-133).")]
    public static partial void ClaimStillFailing(
        ILogger logger, int times, double minutes, string reason);

    [LoggerMessage(
        EventId = 1047,
        Level = LogLevel.Information,
        Message = "A worker is claiming work again after {Times} failures over {Minutes:0.#} "
                + "minutes. This is the line that closes an incident: whatever it was asking "
                + "for is back.")]
    public static partial void ClaimRecovered(ILogger logger, int times, double minutes);

    [LoggerMessage(
        EventId = 1048,
        Level = LogLevel.Warning,
        Message = "A data source failed to answer and is not being asked again for "
                + "{Seconds:0.#} s: {Source}. ADR-007 §4.8's N3 — without this, an outage "
                + "becomes a connection storm at exactly the moment recovery is being "
                + "attempted, and every refusal holds a connection for the whole of a "
                + "blackholed connect (D-131). What it said: {Reason}")]
    public static partial void SourceTripped(
        ILogger logger, double seconds, string source, string reason);

    [LoggerMessage(
        EventId = 1026,
        Level = LogLevel.Information,
        Message = "Job {Job} read a geodatabase and recorded what is in it. Its layers are in the "
                + "job's detail; publishing one is a second request naming the layer.")]
    public static partial void InspectFinished(ILogger logger, System.Guid job);

    [LoggerMessage(
        EventId = 1027,
        Level = LogLevel.Warning,
        Message = "Job {Job} failed: {Why} The archive has been deleted, so retrying means uploading "
                + "it again — which is deliberate: nothing here is kept across a container "
                + "replacement.")]
    public static partial void InspectRefused(
        ILogger logger, System.Guid job, string why, System.Exception? exception);

    [LoggerMessage(
        EventId = 1028,
        Level = LogLevel.Information,
        Message = "Job {Job} was claimed and the server is stopping, so it is left unfinished rather "
                + "than failed. Its lease stops being renewed, and whichever worker next idles once "
                + "it has lapsed will reclaim it — run again if the archive is still there, failed "
                + "with the reason if not (D-243).")]
    public static partial void InspectAbandoned(ILogger logger, System.Guid job);

    [LoggerMessage(
        EventId = 1029,
        Level = LogLevel.Error,
        Message = "Job {Job} failed with '{Why}' and the failure could not be written to the job "
                + "store either. It stays claimed until its lease lapses, and is then taken back "
                + "with a reason of its own (D-243). Both exceptions are here because the second "
                + "one hides the first.")]
    public static partial void InspectUnrecorded(
        ILogger logger, System.Guid job, string why, System.Exception? exception);

    [LoggerMessage(
        EventId = 1061,
        Level = LogLevel.Warning,
        Message = "Job {Job} ({Kind}) was taken back from {Worker}, which stopped renewing its "
                + "lease; it is now {Became}. A worker stops renewing when its process dies or "
                + "cannot reach the platform store for a minute (D-243).")]
    public static partial void JobReclaimed(
        ILogger logger,
        System.Guid job,
        Graticula.Platform.Jobs.JobKind kind,
        string worker,
        Graticula.Platform.Jobs.JobStatus became);

    [LoggerMessage(
        EventId = 1062,
        Level = LogLevel.Warning,
        Message = "Job {Job}'s lease was taken back while this worker held it, so it stops rather "
                + "than write over whoever holds the job now. Either the platform store was out of "
                + "reach for longer than the lease or another server swept it (D-243, ADR-011 §3.9).")]
    public static partial void JobLeaseLost(ILogger logger, System.Guid job);

    [LoggerMessage(
        EventId = 1022,
        Level = LogLevel.Information,
        Message = "Job {Job} kept a {Megabytes} MB archive at {Path} for a geodatabase reader to open. "
                + "It is deleted when the job finishes either way; an archive still here belongs to a "
                + "job that has not finished, and the two can be reconciled by id.")]
    public static partial void ImportArchiveKept(
        ILogger logger, System.Guid job, long megabytes, string path);

    [LoggerMessage(
        EventId = 1023,
        Level = LogLevel.Warning,
        Message = "The import archive at {Path} could not be deleted after its job finished. It still "
                + "counts against GisServer:ImportScratchBudgetMB, so enough of these will refuse the "
                + "next upload — delete it by hand, and look for what is holding it open.")]
    public static partial void ImportArchiveHeld(
        ILogger logger, string path, System.Exception? exception);

    [LoggerMessage(
        EventId = 1030,
        Level = LogLevel.Information,
        Message = "Job {Job} published {Landed} of {Asked} geodatabase layers into one service. Which "
                + "ones landed and why the rest did not is in the job's detail, per layer — fifty-five "
                + "layers is fifty-five chances to fail and a job saying only 'failed' is one nobody "
                + "can act on.")]
    public static partial void ImportFinished(
        ILogger logger, System.Guid job, int landed, int asked);

    [LoggerMessage(
        EventId = 1031,
        Level = LogLevel.Information,
        Message = "Swept the import archive {File} ({Megabytes} MB): nothing acted on it for long "
                + "enough that nobody is going to. An inspection keeps its archive so its layers can "
                + "be chosen from, and a publish releases it — this is the case where neither "
                + "happened, and without the sweep it would count against the scratch budget for ever.")]
    public static partial void ImportArchiveSwept(
        ILogger logger, string file, long megabytes);

    [LoggerMessage(
        EventId = 1021,
        Level = LogLevel.Debug,
        Message = "The geodatabase reader process had already exited when it was killed. This is the "
                + "ordinary race between checking and killing rather than a fault, and is logged at "
                + "Debug so that a run which hits it often is still visible to somebody looking.")]
    public static partial void ImportReaderAlreadyGone(
        ILogger logger, System.Exception? exception);

    [LoggerMessage(
        EventId = 1000,
        Level = LogLevel.Warning,
        Message = "Serving plain HTTP. TLS is disabled by configuration, so credentials and data "
                + "cross the network in clear text. This is intended for local development only.")]
    public static partial void ServingPlainHttp(ILogger logger);

    [LoggerMessage(
        EventId = 1001,
        Level = LogLevel.Critical,
        Message = "The platform store is unreachable, so its schema version is unknown. The "
                + "server will not start against a store it cannot identify.")]
    public static partial void PlatformStoreUnreachable(ILogger logger, System.Exception exception);

    [LoggerMessage(EventId = 1002, Level = LogLevel.Critical, Message = "{Explanation}")]
    public static partial void SchemaIncompatible(ILogger logger, string explanation);

    [LoggerMessage(EventId = 1003, Level = LogLevel.Information, Message = "{Explanation}")]
    public static partial void SchemaCompatible(ILogger logger, string explanation);

    [LoggerMessage(
        EventId = 1004,
        Level = LogLevel.Warning,
        Message = "Every request is anonymous: authentication is designed (ADR-015) and not yet "
                + "implemented. Do not expose this server to a network you do not control.")]
    public static partial void AuthenticationNotImplemented(ILogger logger);

    // <b>Information, and two clauses shorter — 2026-09-11.</b> This said *groups are not
    // implemented, so an item is private, organisation-wide, or public* for three weeks after
    // ADR-036 implemented them, and *each layer's sharing scope* for longer than that, since
    // migration 11 put the scope on the service. It was a warning only because of the missing
    // groups; with them it is a statement of the model, which is what Information is for.
    // Program's own comment at the call site describes exactly this failure in the message it
    // replaced, which is the reason to keep the sentence short enough to stay true.
    [LoggerMessage(
        EventId = 1008,
        Level = LogLevel.Information,
        Message = "Authorization follows the ArcGIS Portal model: roles grant privileges, a user "
                + "type caps them, and reading is governed by each service's sharing scope — "
                + "private, the organisation, groups, or public — rather than by any privilege.")]
    public static partial void AuthorizationIsPortalShaped(ILogger logger);

    [LoggerMessage(
        EventId = 1011,
        Level = LogLevel.Information,
        Message = "Every published layer is private, so nothing is readable by anyone but its "
                + "owner. This is the ADR-018 sharing default. If these layers were readable "
                + "before an upgrade, that is expected and reversible: share them with the "
                + "organisation, or publicly, through the admin API.")]
    public static partial void NothingIsShared(ILogger logger);

    [LoggerMessage(
        EventId = 1014,
        Level = LogLevel.Error,
        Message = "The datastore could not be registered as a data source: {Reason}. Feature "
                + "services are unaffected. No layer is hosted until this succeeds, "
                + "because 'hosted' means 'in the datastore' and the datastore is this row.")]
    public static partial void DatastoreNotRegistered(ILogger logger, string reason);

    [LoggerMessage(
        EventId = 1015,
        Level = LogLevel.Information,
        Message = "Adopted {Entries} tiles ({Megabytes:F1} MB) left by a previous run. Without "
                + "this the budget would count from zero after every restart while the files "
                + "stayed, so the cache would grow without limit while appearing bounded.")]
    public static partial void TileCacheAdopted(ILogger logger, int entries, double megabytes);

    [LoggerMessage(
        EventId = 1016,
        Level = LogLevel.Warning,
        Message = "The tile cache is not working and is being bypassed: {Reason}. Tiles are still "
                + "served — they are rebuilt on every request, which is datastore load ADR-021 "
                + "expected the cache to absorb. This is logged once, not per request.")]
    public static partial void TileCacheDegraded(ILogger logger, string reason);

    [LoggerMessage(
        EventId = 1009,
        Level = LogLevel.Critical,
        // {Minimum} rather than a literal: this message stated 12 for a day
        // after the constant said 8, which is the kind of drift that teaches
        // people the messages are not worth reading.
        Message = "SETUP REQUIRED. This server has no administrator. One-time setup token, valid "
                + "for {Minutes} minutes:\n\n    {Token}\n\nPOST it to /rest/setup with a name "
                + "and a password of at least {Minimum} characters. Everything else is refused "
                + "until then. It is single-use and is not printed again.")]
    public static partial void SetupTokenIssued(
        ILogger logger, string token, int minutes, int minimum);

    [LoggerMessage(
        EventId = 1010,
        Level = LogLevel.Critical,
        Message = "SETUP REQUIRED, and a usable setup token has already been issued. It is not "
                + "reprinted: it went to the log of an earlier start, and issuing a second would "
                + "mean two live credentials for a one-time act. If it is lost, delete the row "
                + "from setup_token and restart.")]
    public static partial void SetupStillPending(ILogger logger);

    [LoggerMessage(
        EventId = 2595,
        Level = LogLevel.Warning,
        Message = "This site has no administrator yet. The setup token is in the log of a machine that answers clients; "
                + "this one runs notebooks, and starts by itself when the administrator has been made.")]
    public static partial void SetupIsElsewhere(ILogger logger);

    /// <summary>Startup could not tell whether anything is shared, and carried on.</summary>
    /// <remarks>
    /// <b>[D-152](../../docs/architecture-debt.md).</b> This aside used to be able to stop the
    /// server: it listed every layer, which decrypted every credential, and one unopenable
    /// credential ended <c>Main</c>. It counts now and needs no credential, so reaching here
    /// means the platform store itself is unreadable — worth saying, and not worth refusing to
    /// start over.
    /// </remarks>
    [LoggerMessage(
        EventId = 1049,
        Level = LogLevel.Warning,
        Message = "Could not determine whether anything on this server is shared. The server is "
                + "starting anyway: this is a startup note, not a capability. Check "
                + "/healthz/ready and /admin/health.")]
    public static partial void SharingUnknownAtStartup(ILogger logger, Exception failure);

    [LoggerMessage(
        EventId = 1012,
        Level = LogLevel.Critical,
        Message = "NO ADMINISTRATOR. This store has user accounts but no principal holds "
                + "'administrator', so nobody can grant a role, create an account or "
                + "operate this server. The setup flow does not run, because setup is for a store "
                + "with no users at all. Recover with one statement against the platform store: "
                + "insert into principal_role (principal_id, role_name) select id, "
                + "'administrator' from principal where name = 'YOUR-ACCOUNT';")]
    public static partial void NoAdministrator(ILogger logger);

    /// <summary>Where one feature query spent its time.</summary>
    /// <remarks>
    /// <b>D-30. Debug, and the level is the switch.</b> Nothing is timed unless
    /// this logger is enabled for Debug — the caller asks first and skips
    /// the whole mechanism otherwise — so leaving it in production costs a
    /// level check per query. Turn it on with
    /// <c>Logging:LogLevel:query = Debug</c> and every query answers with its
    /// own decomposition instead of a number nobody can explain.
    /// </remarks>
    [LoggerMessage(
        EventId = 1019,
        Level = LogLevel.Debug,
        Message = "query {Layer}: {TotalUs}us total = {LookupUs} lookup + {PrepareUs} prepare "
                + "+ {SqlUs} driver + {DecodeUs} decode + {SerialiseUs} serialise, {Rows} rows, "
                + "{Vertices} vertices, {Bytes} bytes out. Lookup is the per-request catalogue "
                + "read, which is a second round trip to Postgres (D-17); prepare is "
                + "authorization, the described shape and parameter parsing; serialise is the "
                + "remainder of the body \u2014 JSON writing and the flush to the socket.")]
    public static partial void QueryTimings(
        ILogger logger,
        string layer,
        long totalUs,
        long lookupUs,
        long prepareUs,
        long sqlUs,
        long decodeUs,
        long serialiseUs,
        long rows,
        long vertices,
        long bytes);

    [LoggerMessage(
        EventId = 1013,
        Level = LogLevel.Debug,
        Message = "'{Parameter}' on {Layer} was accepted and ignored: {Reason}. If ignoring it "
                + "could ever change an answer, that is the silent degradation ADR-008 forbids.")]
    public static partial void QueryParameterIgnored(
        ILogger logger, string parameter, string layer, string reason);

    [LoggerMessage(
        EventId = 1006,
        Level = LogLevel.Error,
        Message = "{Path} failed and was answered with {Status}.")]
    public static partial void RequestFailed(
        ILogger logger, int status, Microsoft.AspNetCore.Http.PathString path,
        System.Exception exception);

    [LoggerMessage(
        EventId = 1007,
        Level = LogLevel.Error,
        Message = "A response failed after the body had begun, so the client received a truncated "
                + "document and no status. The connection was aborted, which is the only signal "
                + "available once bytes are on the wire.")]
    public static partial void FailedMidResponse(ILogger logger, System.Exception exception);

    [LoggerMessage(
        EventId = 1020,
        Level = LogLevel.Warning,
        Message = "Configured under the former product name: {Keys}. The product is Graticula "
                + "since 2026-08-17 (ADR-032) and the same settings are read as Graticula__*. "
                + "The old names still work and this is not an error — but they are a "
                + "compatibility path, and one nobody is told about is one nobody stops relying "
                + "on.")]
    public static partial void ConfiguredUnderTheFormerName(ILogger logger, string keys);

    /// <summary>
    /// A sibling executable this build should have shipped and did not.
    /// </summary>
    /// <remarks>
    /// <para>
    /// <b>`GeometryWorkerPool` promised this line and nothing wrote it.</b> Its remarks
    /// say <i>checked once at startup rather than on the first request, so a packaging
    /// mistake is a line in the log at boot instead of a 503 the first time somebody uses
    /// the feature</i> — and `Available` was read only inside `ComputeAsync`. Written
    /// 2026-09-09, when a publish was measured and found to carry **neither** sibling:
    /// 49 entries, no `overlay/` and no `importer/`.
    /// </para>
    /// <para>
    /// <b>A warning rather than a refusal to start</b>, because a deployment that only
    /// serves features from PostGIS is complete without either of them, and refusing to
    /// boot would take a working server off the air over a feature nobody there uses.
    /// What it must not do is stay silent until somebody meets the 501.
    /// [D-235](../../docs/architecture-debt.md).
    /// </para>
    /// </remarks>
    /// <param name="logger">The log.</param>
    /// <param name="component">What is missing, in the operator's words.</param>
    /// <param name="path">Where it was looked for.</param>
    /// <param name="cost">What this deployment cannot do without it.</param>
    [LoggerMessage(
        EventId = 1060,
        Level = LogLevel.Warning,
        Message = "{Component} is not installed at {Path}, so this deployment cannot "
                + "{Cost}. Neither that file nor the portable assembly beside it is "
                + "there — a deployment that shipped the sibling has one of the two, "
                + "and the published image has the assembly (D-235).")]
    public static partial void SiblingMissing(
        ILogger logger, string component, string path, string cost);

    [LoggerMessage(
        EventId = 1005,
        Level = LogLevel.Information,
        Message = "Listening on {Scheme}://{Address}:{Port}")]
    public static partial void Listening(
        ILogger logger, string scheme, System.Net.IPAddress address, int port);

    [LoggerMessage(
        EventId = 1017,
        Level = LogLevel.Warning,
        Message = "An overlay ran past its {DeadlineMs} ms deadline and its worker process was "
                + "killed. This is the designed bound rather than a fault (Q-97): no property of "
                + "the input predicts overlay cost, so the only reliable limit is on execution.")]
    public static partial void OverlayKilled(
        ILogger logger, long deadlineMs, System.Exception? exception);

    [LoggerMessage(
        EventId = 1018,
        Level = LogLevel.Information,
        Message = "Reclaimed {Workers} geometry worker process(es) idle for more than "
                + "{IdleSeconds} s. Each holds a heap that may have grown to its 1 GB ceiling, "
                + "so an unused pool is memory a deployment is not getting back. Information "
                + "rather than a warning: this is the designed behaviour, and the next request "
                + "pays one process start, which is warmed outside its deadline.")]
    public static partial void OverlayWorkersReclaimed(
        ILogger logger, int workers, long idleSeconds, System.Exception? exception);

    [LoggerMessage(
        EventId = 1050,
        Level = LogLevel.Warning,
        Message = "No font on this machine can draw U+{CodePoint} ({Sample}), so labels in that "
                + "script are drawn as boxes. Q-15: this is the air-gap font gap, and it is a "
                + "packaging decision rather than a fault — an image built with no system fonts "
                + "carries Skia's own face, which is Latin. Said once per script. Install a face "
                + "that covers it, or mount one into the image.")]
    public static partial void NoFontForScript(ILogger logger, string codePoint, string sample);

    [LoggerMessage(
        EventId = 1051,
        Level = LogLevel.Warning,
        Message = "Layer '{Layer}' is stored in EPSG:{StoredAs} and was served as "
                + "EPSG:{ServedAs}, which crosses a datum. {Caution} Q-141: said once per "
                + "layer and target reference, to you rather than to the client — the caller "
                + "cannot install shift grids and a protobuf tile has nowhere to carry a "
                + "caution. The same list is on /admin/health under datumShifts.")]
    public static partial void DatumShiftServed(
        ILogger logger, string layer, int storedAs, int servedAs, string caution);

    [LoggerMessage(
        EventId = 1052,
        Level = LogLevel.Debug,
        Message = "Could not determine whether serving '{Layer}' as EPSG:{ServedAs} crosses a "
                + "datum. Debug rather than a warning: the request itself is answering "
                + "normally, this is an aside about it, and the usual cause is the projection "
                + "database being briefly unreachable — the next request asks again.")]
    public static partial void DatumShiftUnknown(
        ILogger logger, string layer, int servedAs, System.Exception exception);

    [LoggerMessage(
        EventId = 1053,
        Level = LogLevel.Debug,
        Message = "The map area asked for is outside what layer '{Layer}' can be projected "
                + "into from EPSG:{Srid}, so that layer drew nothing. D-163: WMS says the "
                + "part of a bounding box outside its reference is blank rather than an "
                + "error. Debug rather than a warning: a client panning past the pole is "
                + "doing something ordinary, and the map it gets back is correct.")]
    public static partial void MapAreaOutsideReference(ILogger logger, string layer, int srid);
    [LoggerMessage(
        EventId = 1054,
        Level = LogLevel.Information,
        Message = "Watching '{Path}' -- a replacement certificate takes effect on the next "
                + "handshake, with no restart (ADR-014 2b).")]
    public static partial void WatchingCertificate(ILogger logger, string path);

    [LoggerMessage(
        EventId = 1055,
        Level = LogLevel.Warning,
        Message = "Serving certificate replaced from '{Path}' without a restart. Now serving "
                + "{Subject}, expiring {NotAfter}; it replaces {Previous}. Connections "
                + "already open finish on the old one. Warning rather than information "
                + "because the serving identity of this server changed, and that is worth "
                + "seeing in a log somebody reads.")]
    public static partial void CertificateRotated(
        ILogger logger, string path, string subject, string notAfter, string previous);

    [LoggerMessage(
        EventId = 1056,
        Level = LogLevel.Error,
        Message = "The certificate at '{Path}' changed and could not be loaded after "
                + "{Attempts} attempts. The certificate already running is unchanged and this "
                + "server is still answering; nothing has been rotated. A wrong password and "
                + "a half-written file both look like this.")]
    public static partial void CertificateReloadFailed(
        ILogger logger, string path, int attempts, System.Exception exception);

    [LoggerMessage(
        EventId = 1057,
        Level = LogLevel.Warning,
        Message = "The certificate at '{Path}' is not in a directory that can be watched, so "
                + "a replacement will need a restart. That is ADR-014 2b's whole subject.")]
    public static partial void CertificateNotWatchable(ILogger logger, string path);
    [LoggerMessage(
        EventId = 1058,
        Level = LogLevel.Information,
        Message = "This server may hold up to {Ceiling} database connections at once and the "
                + "platform store allows {Usable} of its {Allowed} (the rest are reserved for "
                + "superusers). It fits.")]
    public static partial void ConnectionCeilingFits(
        ILogger logger, int ceiling, int usable, int allowed);

    [LoggerMessage(
        EventId = 1059,
        Level = LogLevel.Warning,
        Message = "This server may hold up to {Ceiling} database connections at once and the "
                + "platform store allows only {Usable} of its {Allowed} (the rest are "
                + "reserved for superusers). Under load it will be refused with '53300: sorry, "
                + "too many clients already', which is not a defect in whatever request "
                + "happens to be next -- that request is refused, the source breaker opens, "
                + "and unrelated requests answer 503 for the next ten seconds. Raise "
                + "max_connections on the database, or lower Graticula:PerSourceConcurrency "
                + "and Graticula:WorkerConcurrency. D-196.")]
    public static partial void ConnectionCeilingExceedsTheDatabase(
        ILogger logger, int ceiling, int usable, int allowed);

    [LoggerMessage(
        EventId = 2522,
        Level = LogLevel.Information,
        Message = "This site's {Nodes} nodes may hold up to {Ceiling} database connections at once between them and the "
                + "platform store allows {Usable} of its {Allowed} (the rest are reserved for superusers). It fits (ADR-012).")]
    public static partial void SiteConnectionCeilingFits(
        ILogger logger, int nodes, int ceiling, int usable, int allowed);

    [LoggerMessage(
        EventId = 2523,
        Level = LogLevel.Warning,
        Message = "This site's {Nodes} nodes may hold up to {Ceiling} database connections at once between them and the "
                + "platform store allows only {Usable} of its {Allowed} (the rest are reserved for superusers). Under load "
                + "a node will be refused with '53300: sorry, too many clients already', its source breaker opens, and "
                + "unrelated requests answer 503 for ten seconds. Raise max_connections, or lower "
                + "Graticula:PerSourceConcurrency and Graticula:WorkerConcurrency on every node (ADR-012, D-196).")]
    public static partial void SiteConnectionCeilingExceedsTheDatabase(
        ILogger logger, int nodes, int ceiling, int usable, int allowed);

    [LoggerMessage(
        EventId = 2521,
        Level = LogLevel.Critical,
        Message = "{Reason}")]
    public static partial void NodeRefused(ILogger logger, string reason);

    /// <summary>A layer could not be described, so a listing document was written without it — V-43.</summary>
    /// <param name="logger">The logger.</param>
    /// <param name="layer">The layer, qualified by folder and service.</param>
    /// <param name="face">The document it was left out of.</param>
    /// <param name="kind">The exception's type.</param>
    /// <param name="reason">The exception's message.</param>
    [LoggerMessage(
        EventId = 1065,
        Level = LogLevel.Warning,
        Message = "Layer '{Layer}' was left out of {Face} because it could not be described ({Kind}: {Reason}). "
                + "The rest of the document was written; the layer's own address still answers with the error. "
                + "One broken source used to take the whole document down, which from QGIS hid every layer on "
                + "the server (V-43).")]
    public static partial void LayerLeftOutOfListing(
        ILogger logger, string layer, string face, string kind, string reason);

    // ---- ADR-088: signing in through an OpenID Connect provider ----

    [LoggerMessage(
        EventId = 1066,
        Level = LogLevel.Warning,
        Message = "A sign-in through {Provider} could not start: {Why}")]
    public static partial void OidcStartFailed(ILogger logger, string provider, string why);

    [LoggerMessage(
        EventId = 1067,
        Level = LogLevel.Warning,
        Message = "A sign-in through {Provider} did not complete: {Why}")]
    public static partial void OidcSignInFailed(ILogger logger, string provider, string why);

    [LoggerMessage(
        EventId = 1068,
        Level = LogLevel.Information,
        Message = "An account {Account} was made for {Username} at its first sign-in through {Provider}.")]
    public static partial void OidcAccountMade(ILogger logger, string account, string username, string provider);

    [LoggerMessage(
        EventId = 1069,
        Level = LogLevel.Warning,
        Message = "The directory {Provider} could not be asked about a sign-in: {Why}")]
    public static partial void LdapUnreachable(ILogger logger, string provider, string why);

    [LoggerMessage(
        EventId = 1070,
        Level = LogLevel.Warning,
        Message = "The SAML metadata of {Provider} could not be read again, so the copy held is used: {Why}")]
    public static partial void SamlMetadataKept(ILogger logger, string provider, string why);

    [LoggerMessage(
        EventId = 1071,
        Level = LogLevel.Warning,
        Message = "A SAML response from {Provider} was refused: {Why}")]
    public static partial void SamlRefused(ILogger logger, string provider, string why);

    [LoggerMessage(
        EventId = 1072,
        Level = LogLevel.Warning,
        Message = "The stored style of service {Service} no longer fits its layers, so the generated one is served: {Why} "
                + "Replace or delete the style on the service's Style page.")]
    public static partial void StyleStale(ILogger logger, string service, string why);

    [LoggerMessage(
        EventId = 1073,
        Level = LogLevel.Warning,
        Message = "The tile seeder could not claim work and will try again shortly. The platform "
                + "database is the thing it asks, so this is usually that being briefly away.")]
    public static partial void SeederClaimFailed(ILogger logger, System.Exception? exception);

    [LoggerMessage(
        EventId = 1074,
        Level = LogLevel.Information,
        Message = "Seed {Job} of {Service} started: {Tiles} tiles over levels {From} to {To}, {Done} "
                + "already done by an earlier run.")]
    public static partial void SeedStarted(
        ILogger logger, System.Guid job, string service, long tiles, int from, int to, long done);

    [LoggerMessage(
        EventId = 1075,
        Level = LogLevel.Information,
        Message = "Seed {Job} of {Service} finished: {Built} built, {Present} already cached, {Empty} "
                + "empty, {Failed} failed, {Skipped} at levels no layer draws at.")]
    public static partial void SeedFinished(
        ILogger logger, System.Guid job, string service, long built, long present, long empty,
        long failed, long skipped);

    [LoggerMessage(
        EventId = 1076,
        Level = LogLevel.Warning,
        Message = "Seed {Job} is waiting {Seconds:0} seconds for its source before trying again: {Why}")]
    public static partial void SeedPaused(ILogger logger, System.Guid job, double seconds, string why);

    [LoggerMessage(
        EventId = 1077,
        Level = LogLevel.Warning,
        Message = "Seed {Job} could not build tile {Tile}; it is counted as failed and the seed goes "
                + "on: {Why}")]
    public static partial void SeedTileFailed(
        ILogger logger, System.Guid job, string tile, string why, System.Exception? exception);

    [LoggerMessage(
        EventId = 1078,
        Level = LogLevel.Information,
        Message = "Seed {Job} stopped: it was cancelled, or its job was taken back by another worker.")]
    public static partial void SeedReleased(ILogger logger, System.Guid job);

    [LoggerMessage(
        EventId = 1079,
        Level = LogLevel.Warning,
        Message = "Seed {Job} failed before it built anything: {Why}")]
    public static partial void SeedRefused(ILogger logger, System.Guid job, string why, System.Exception? exception);

    [LoggerMessage(
        EventId = 1080,
        Level = LogLevel.Warning,
        Message = "Layer '{Layer}' is being tiled from a table with no spatial index on its geometry column, "
                + "so every cold tile reads the whole table. The tiles are correct and slow. A GiST index on that "
                + "column is the fix, and it is the database owner's to create: this server writes no schema into a "
                + "registered database (ADR-002 §4.2). Said once per layer; the list is on /admin/health under "
                + "unindexedLayers. ADR-095 §5.2.")]
    public static partial void TiledWithoutSpatialIndex(ILogger logger, string layer);

    [LoggerMessage(
        EventId = 1081,
        Level = LogLevel.Warning,
        Message = "The tile exporter could not claim work and will try again shortly. The platform "
                + "database is the thing it asks, so this is usually that being briefly away.")]
    public static partial void ExporterClaimFailed(ILogger logger, System.Exception? exception);

    [LoggerMessage(
        EventId = 1082,
        Level = LogLevel.Information,
        Message = "Export {Job} of {Service} started: a {Format} of {Tiles} tiles over levels {From} to {To}.")]
    public static partial void ExportStarted(
        ILogger logger, System.Guid job, string service, string format, long tiles, int from, int to);

    [LoggerMessage(
        EventId = 1083,
        Level = LogLevel.Information,
        Message = "Export {Job} of {Service} is written: {Stored} tiles with something in them, {Bytes} bytes. It is "
                + "kept until {Expires:u}.")]
    public static partial void ExportFinished(
        ILogger logger, System.Guid job, string service, long stored, long bytes, System.DateTimeOffset expires);

    [LoggerMessage(
        EventId = 1084,
        Level = LogLevel.Warning,
        Message = "Export {Job} failed and its partial package was deleted: {Why}")]
    public static partial void ExportFailed(ILogger logger, System.Guid job, string why, System.Exception? exception);

    [LoggerMessage(
        EventId = 1475,
        Level = LogLevel.Information,
        Message = "Export {Job} was kept as a package of map area {Area}: its file is the area's now, and no longer an export's.")]
    public static partial void PackageAdopted(ILogger logger, System.Guid job, System.Guid area);

    [LoggerMessage(
        EventId = 1476,
        Level = LogLevel.Warning,
        Message = "Export {Job}'s package could not be kept for its map area: {Why}")]
    public static partial void PackageNotAdopted(ILogger logger, System.Guid job, string why, System.Exception? exception);

    [LoggerMessage(
        EventId = 1085,
        Level = LogLevel.Information,
        Message = "Export {Job} stopped: it was cancelled, or its job was taken back by another worker. Its partial "
                + "package was deleted.")]
    public static partial void ExportReleased(ILogger logger, System.Guid job);

    [LoggerMessage(
        EventId = 1086,
        Level = LogLevel.Warning,
        Message = "Export {Job} could not build tile {Tile}: {Why}")]
    public static partial void ExportTileFailed(
        ILogger logger, System.Guid job, string tile, string why, System.Exception? exception);

    [LoggerMessage(
        EventId = 1087,
        Level = LogLevel.Information,
        Message = "Removed the package of export {Job}: it expired, or its export ended without one.")]
    public static partial void ExportRemoved(ILogger logger, System.Guid job);

    [LoggerMessage(
        EventId = 1088,
        Level = LogLevel.Warning,
        Message = "The package file {Path} could not be deleted and will be tried again: {Why}")]
    public static partial void ExportFileStuck(ILogger logger, string path, string why);

    [LoggerMessage(
        EventId = 1089,
        Level = LogLevel.Warning,
        Message = "Service '{Service}' is being served stale tiles: its source refused to build them ({Why}), and "
                + "copies past their lifetime are standing in, marked X-Tile-Cache: STALE. {Count} so far. Said at "
                + "most once a minute per service; the count is on the service's cache read-back, GET /admin/services/.../cache. ADR-010 §5.1a.")]
    public static partial void TilesServedStale(ILogger logger, string service, string why, long count);

    [LoggerMessage(
        EventId = 1090,
        Level = LogLevel.Warning,
        Message = "The overviews of the uploaded image {Path} could not be built, so it is served without them and a "
                + "zoomed-out picture of it reads every pixel: {Why}. ADR-139.")]
    public static partial void PyramidNotBuilt(ILogger logger, string path, string why);

    [LoggerMessage(
        EventId = 1094,
        Level = LogLevel.Warning,
        Message = "The platform store is reached as '{Role}', which {Why}, so row-level security does not bind it: a policy "
                + "on a catalogue table is not applied to this server's own reads. Nothing depends on that while this "
                + "deployment holds one organisation; ADR-204 refuses to serve a second over this connection. Connect as "
                + "a role that is neither a superuser nor BYPASSRLS and owns the database -- docs/deployment.md, "
                + "'The role the server connects as'. ADR-204 condition 9.")]
    public static partial void PlatformStoreRoleIsNotBound(ILogger logger, string role, string why);

    [LoggerMessage(
        EventId = 1095,
        Level = LogLevel.Critical,
        Message = "The platform store holds {Organisations} organisations and is reached as a role row-level security "
                + "does not bind (event 1094 names it), so every organisation would read every other's rows. The server "
                + "will not start this way. Connect as the serving role the store was handed to -- docs/deployment.md, "
                + "'The role the server connects as'. ADR-204 condition 9.")]
    public static partial void SeveralOrganisationsOverAnUnboundRole(ILogger logger, int organisations);
}
