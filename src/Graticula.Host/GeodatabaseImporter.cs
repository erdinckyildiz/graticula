using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Threading;
using System.Threading.Channels;
using System.Threading.Tasks;
using Graticula.Api.ArcGis;
using Graticula.Api.ArcGis.Pbf;
using Graticula.Catalog;
using Graticula.Features;
using Graticula.Formats;
using Graticula.Geometries;
using Graticula.Platform.Admin;
using Graticula.Platform.Catalog;
using Graticula.Platform.Identity;
using Graticula.Platform.Jobs;
using Graticula.Platform.Postgres;
using Graticula.Providers.PostGis;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Npgsql;

namespace Graticula.Host;

/// <summary>
/// Publishes the layers chosen from a geodatabase into one service.
/// </summary>
/// <remarks>
/// <para>
/// <b>[ADR-038](../../docs/adr/ADR-038-how-a-geodatabase-becomes-a-service.md), on the owner's rule:</b>
/// *"servis ve katman ayrı şeyler. bir serviste n katman olabilir."* One archive becomes one service
/// holding N layers, each its own table. Which sounds like what the product already did and is not —
/// every other route into hosted data makes one service holding one layer, so the two words have been
/// interchangeable in practice until now.
/// </para>
/// <para>
/// <b>Per layer, and reported per layer.</b> Fifty-five layers is fifty-five chances to fail, and a job
/// that says only *failed* after importing forty is a job nobody can act on — which is what
/// <see cref="IJobStore"/> refuses. Each layer's outcome goes into the job's detail as it happens.
/// </para>
/// <para>
/// <b>The import streams as well as the pipe — ADR-038 condition 1, since 2026-10-13.</b> Until then the
/// features were streamed from the reader and then <b>held in memory</b> as an <see cref="ImportedDataset"/>,
/// so the 1,000,000-feature ceiling had not moved for this path, only changed owner (D-108). Now each layer is
/// read twice: once to learn the table's shape, keeping nothing, and once to copy each row into it as it
/// arrives. What this process holds for a layer is a channel of a few thousand rows.
/// </para>
/// </remarks>
internal sealed class GeodatabaseImporter : BackgroundService
{
    /// <summary>How long one layer has to arrive from the reader.</summary>
    /// <remarks>
    /// <b>Per layer rather than per archive, and generous.</b> Ten minutes against a measured 0.3 s for
    /// the owner's largest — three orders of magnitude, which is the same shape of headroom the
    /// inspection's two minutes has. It bounds a stuck process, not a large one.
    /// </remarks>
    public static readonly TimeSpan Deadline = TimeSpan.FromMinutes(10);

    /// <summary>
    /// How long to wait after a claim that found nothing, and how far that grows.
    /// </summary>
    /// <remarks>
    /// <para>
    /// <b>[D-110](../../docs/architecture-debt.md): two workers polling every two seconds held
    /// eight database sessions open for ever, on a server doing nothing.</b> The pools prune
    /// correctly; a pool that prunes correctly cannot prune one somebody keeps knocking on, and
    /// the minimum idle time across those sessions was the poll itself.
    /// </para>
    /// <para>
    /// <b>Two seconds is still the first wait, because responsiveness is why it was two.</b> It
    /// doubles only while the claims keep finding nothing, up to half a minute, and any work puts
    /// it back. So a busy server behaves exactly as before and an idle one stops knocking.
    /// </para>
    /// <para>
    /// <b>And the backoff costs no latency for work enqueued here</b>, because
    /// <see cref="JobSignal"/> wakes the wait. Half a minute is the worst case for a job enqueued
    /// by another node, which is the case this poll exists for.
    /// </para>
    /// </remarks>
    private static readonly TimeSpan Idle = TimeSpan.FromSeconds(2);

    /// <summary>The longest this worker waits between claims. D-110.</summary>
    private static readonly TimeSpan Patience = TimeSpan.FromSeconds(30);

    private TimeSpan _waiting = Idle;

    /// <summary>How a job's detail is read back.</summary>
    /// <remarks>
    /// <b>Case-insensitive, because the default is not, and the first real publish was the proof.</b>
    /// The endpoint writes an anonymous object — `archive`, `service`, `layers` — and
    /// <c>JsonSerializer</c>'s default options match property names exactly. So every constructor
    /// parameter on <see cref="Request"/> took its default: no layers, and a job that reported
    /// *published 0 of 0* after eight were asked for. It failed rather than claiming success, which is
    /// the only reason this was a puzzle for two minutes instead of a service quietly missing its data.
    /// </remarks>
    private static readonly JsonSerializerOptions AsWritten = new(JsonSerializerDefaults.Web);

    private readonly IJobStore _jobs;
    private readonly JobSignal _signal;

    /// <summary>What this worker calls itself when it claims a job.</summary>
    /// <remarks>
    /// <b>[D-96](../../docs/architecture-debt.md): a failure has to name a program
    /// somebody is running.</b> The machine and the process id are what an operator needs
    /// to find it — the row this was written for was claimed by a container nobody
    /// remembered starting, and the only clue was a Python traceback naming a field this
    /// server does not send.
    /// </remarks>
    private static readonly string Who =
        "graticula/import " + Environment.MachineName + "#" + Environment.ProcessId;

    /// <summary>The highest request shape this worker understands.</summary>
    /// <remarks>
    /// <b>One, because `detail` has had one shape since it existed.</b> The number earns
    /// its keep the day that changes: bump what the enqueuer writes and leave this behind,
    /// and an un-updated worker stops claiming instead of claiming and failing.
    /// </remarks>
    private const int Speaks = 1;

    private readonly GeodatabaseReader _reader;
    private readonly ImportScratch _scratch;
    private readonly PostGisImporter _importer;
    private readonly IAdminCatalog _catalog;
    private readonly IFieldDomainStore _domains;
    private readonly ILogger<GeodatabaseImporter> _log;

    private readonly RepeatedFailure _claims = new();

    public GeodatabaseImporter(
        IJobStore jobs,
        JobSignal signal,
        GeodatabaseReader reader,
        ImportScratch scratch,
        PostGisImporter importer,
        IAdminCatalog catalog,
        IFieldDomainStore domains,
        ILogger<GeodatabaseImporter> log,
        PostgresRelationshipCatalog relationships)
    {
        ArgumentNullException.ThrowIfNull(jobs);
        ArgumentNullException.ThrowIfNull(signal);
        ArgumentNullException.ThrowIfNull(reader);
        ArgumentNullException.ThrowIfNull(scratch);
        ArgumentNullException.ThrowIfNull(importer);
        ArgumentNullException.ThrowIfNull(catalog);
        ArgumentNullException.ThrowIfNull(domains);
        ArgumentNullException.ThrowIfNull(log);
        ArgumentNullException.ThrowIfNull(relationships);

        _jobs = jobs;
        _signal = signal;
        _reader = reader;
        _scratch = scratch;
        _importer = importer;
        _catalog = catalog;
        _domains = domains;
        _log = log;
        _relationships = relationships;
    }

    private readonly PostgresRelationshipCatalog _relationships;

    protected override async Task ExecuteAsync(CancellationToken stopping)
    {
        if (!_reader.Available)
        {
            return;
        }

        while (!stopping.IsCancellationRequested)
        {
            JobRecord? job;

            try
            {
                job = await _jobs
                    .ClaimAsync(JobKind.GeodatabaseImport, Who, Speaks, stopping)
                    .ConfigureAwait(false);
            }
            catch (OperationCanceledException) when (stopping.IsCancellationRequested)
            {
                return;
            }
            catch (Exception unreachable)
            {
                // <b>D-133: the first one in full, then a count.</b> This logged the whole
                // Npgsql stack on every retry, and at one attempt every three seconds a
                // seventeen-minute outage produced 338 warnings and 1.68 MB of identical
                // text. A log that grows fastest when the server is least well is a log
                // that fails at its own job, because the operator reading it during the
                // outage cannot find anything else that happened.
                Report(unreachable);

                await Wait(JobKind.GeodatabaseImport, stopping).ConfigureAwait(false);
                continue;
            }

            // <b>The claim worked, so if it had been failing say so.</b> Emitted here
            // rather than inside Report because a recovery is a different event: an
            // operator reads *it is back, after 338 failures over 17 minutes* as the line
            // that closes an incident, and a summary line cannot say it.
            Claimed();

            if (job is null)
            {
                // <b>D-243: take back what dead workers left, while there is nothing else to do.</b>
                await _sweep.SweepAsync(_jobs, _log, stopping).ConfigureAwait(false);

                await Wait(JobKind.GeodatabaseImport, stopping).ConfigureAwait(false);
                continue;
            }

            Busy();

            // <b>A full datastore budget is waited out, for up to ten minutes — owner decision 2026-10-13,
            // ADR-011 condition 1.</b> A request is refused at once when every permit is taken; an import
            // that has been running for an hour is not failed for a burst that passes in a second.
            using (ConnectionBudget.Patiently(TimeSpan.FromMinutes(10)))
            {
                // ADR-204: a job runs as the tenant it was started in, so what it writes is that tenant's.
                using (Graticula.Platform.Tenancy.TenantScope.EnterJob(job.Tenant))
                {
                    await RunAsync(job, stopping).ConfigureAwait(false);
                }
            }
        }
    }

    private readonly LeaseSweep _sweep = new();

    private async Task RunAsync(JobRecord job, CancellationToken stopping)
    {
        // <b>The lease is renewed beside the work for as long as it runs — D-243.</b> `working`
        // is cancelled when the server stops or when a renewal says the job is no longer this
        // worker's; either way the layer loop stops at its next checkpoint and the answer is left
        // to the sweep, which fails an import rather than running it again.
        await using JobLeaseKeeper lease = JobLeaseKeeper.Hold(_jobs, job.Id, Who, _log, stopping);
        CancellationToken working = lease.Working;

        Request asked;

        try
        {
            asked = JsonSerializer.Deserialize<Request>(job.Detail ?? "{}", AsWritten)
                ?? throw new InvalidOperationException("The job carries no request.");

            if (asked.Layers is not { Count: > 0 })
            {
                throw new InvalidOperationException(
                    "This job names no layers to publish, which the endpoint refuses to create — so "
                    + "either it was written by something else, or this server and the endpoint "
                    + "disagree about the shape of a request.");
            }

            if (string.IsNullOrWhiteSpace(asked.Service))
            {
                throw new InvalidOperationException(
                    "This job names no service to publish into, which the endpoint refuses to create.");
            }
        }
        catch (Exception malformed)
        {
            await _jobs.FinishAsync(
                job.Id, JobStatus.Failed, null,
                $"This job's own request could not be read: {malformed.Message}", stopping, Who)
                .ConfigureAwait(false);

            return;
        }

        string archive = _scratch.PathFor(asked.Archive);
        List<object> done = [];
        int landed = 0;
        int skipped = 0;

        // The hosted table each class landed in, for its attachments — which are read after every class, so a class's
        // attachment table may come before it in the archive's order.
        Dictionary<string, string> tables = new(StringComparer.OrdinalIgnoreCase);

        // The catalogue id each class landed as, for the archive's relationship classes (ADR-213 condition 3).
        Dictionary<string, Guid> published = new(StringComparer.OrdinalIgnoreCase);

        try
        {
            foreach (string layer in (asked.Layers ?? []).OrderBy(IsAttachmentTable))
            {
                if (working.IsCancellationRequested)
                {
                    break;
                }

                // <b>An attachment table becomes its class's attachments — ADR-213 condition 2.</b> ArcGIS Pro sends one
                // beside every feature class that keeps attachments; until 2026-10-21 any of them failed the whole publish,
                // and for a day after that they were skipped and the photos left behind. Its class has landed by now (the
                // order above puts every attachment table last); when it has not, there is nothing to attach to, and that
                // is said rather than failed, because the class's own failure is already in the report.
                if (IsAttachmentTable(layer))
                {
                    if (!tables.TryGetValue(AttachedTo(layer), out string? table))
                    {
                        skipped++;
                        done.Add(new
                        {
                            layer,
                            published = false,
                            skipped = true,
                            why = $"'{layer}' holds the attachments of '{AttachedTo(layer)}', which was not published, so "
                                + "there is nothing to attach them to.",
                        });

                        continue;
                    }

                    try
                    {
                        (int attached, int unmatched) = await AttachAsync(archive, layer, AttachedTo(layer), table, working)
                            .ConfigureAwait(false);

                        landed++;
                        done.Add(new
                        {
                            layer,
                            published = true,
                            attachmentsOf = AttachedTo(layer),
                            attachments = attached,

                            // Files whose feature is not in the class: the archive's own orphans, said and not stored.
                            unmatched = unmatched > 0 ? unmatched : (int?)null,
                        });
                    }
                    catch (OperationCanceledException) when (working.IsCancellationRequested)
                    {
                        break;
                    }
                    catch (Exception refused)
                    {
                        done.Add(new { layer, published = false, why = refused.Message });
                    }

                    continue;
                }

                try
                {
                    Landed made = await PublishAsync(asked, archive, layer, working)
                        .ConfigureAwait(false);

                    landed++;

                    if (made.Table is { } madeTable)
                    {
                        tables[layer] = madeTable;
                    }

                    published[layer] = made.LayerId;

                    // <b>`flattened` is in the report even when it is zero</b>, because *this layer
                    // kept its elevation* and *this server did not look* are different answers and a
                    // missing field cannot tell them apart.
                    done.Add(new
                    {
                        layer,
                        published = true,
                        rows = made.Rows,
                        flattened = made.Flattened,

                        // <b>What the table kept — ADR-080.</b> `Z`, `M`, `ZM`, or null for a layer that
                        // is two-dimensional at the source; beside `flattened`, which is now only what a
                        // layer could not keep because not every feature carried it.
                        kept = made.Kept switch
                        {
                            GeometryOrdinates.Z => "Z",
                            GeometryOrdinates.M => "M",
                            GeometryOrdinates.Z | GeometryOrdinates.M => "ZM",
                            _ => null,
                        },

                        // <b>Only when it is the whole story.</b> A layer with rows says nothing about
                        // being schema-only; a layer with none needs to, because otherwise *published,
                        // 0 features* reads as a failure somebody should investigate.
                        schemaOnly = made.Rows == 0 ? made.Declared : (int?)null,

                        // How many columns carry the archive's own label (ADR-063).
                        labelled = made.Labelled,

                        // <b>ADR-065: which columns carry the archive's own domain, whether its subtypes
                        // came with it, and what did not and why.</b> A domain the server refused to
                        // store is named here rather than dropped quietly, because the layer is
                        // published either way and nobody would otherwise know it lost a drop-down.
                        domains = made.Domains,
                        subtypes = made.Subtypes,

                        // ADR-312 §5.8: how many of the archive's contingent values came with it, when it had
                        // field groups. INFERRED key, as every key of this report is this server's own.
                        contingentValues = made.ContingentValues,
                        notCarried = made.NotCarried is { Count: > 0 } lost ? lost : null,
                    });
                }
                catch (OperationCanceledException) when (working.IsCancellationRequested)
                {
                    // Stopped or taken away mid-layer: not this layer's failure, so not recorded
                    // as one. The check below decides what happens to the job.
                    break;
                }
                catch (Exception refused)
                {
                    // <b>Named, and the rest continues.</b> One feature class with a geometry PostGIS
                    // refuses must not cost the other fifty-four — and *which* it was is the only thing
                    // that makes the failure actionable.
                    done.Add(new { layer, published = false, why = refused.Message });
                }

                // Progress after each, because a fifty-five layer import that reports nothing for
                // twenty minutes is indistinguishable from one that has stopped.
                await _jobs.ProgressAsync(
                    job.Id,
                    (int)Math.Round(100.0 * done.Count / Math.Max(1, (asked.Layers ?? []).Count)),
                    working).ConfigureAwait(false);
            }

            // <b>Stopped, or taken away — either way the answer is not this worker's to write.</b>
            // A finish now would report fewer layers than were asked as if that were the result, and
            // for a lost lease it would land on somebody else's claim. The sweep fails the job with
            // a sentence of its own once the lease lapses, and an import is never run twice (D-243).
            if (working.IsCancellationRequested)
            {
                return;
            }

            // Every layer landed, apart from the attachment tables skipped above — which are said in the report.
            bool all = landed > 0 && landed + skipped == done.Count;

            // ADR-213 condition 3: the archive's relationship classes between the classes that landed. Reported apart from
            // the layers, and never a reason the job failed — a layer without its relationship is still a layer.
            List<object> related = published.Count > 1
                ? await RelateAsync(archive, asked.Service!, published, working).ConfigureAwait(false)
                : [];

            await _jobs.FinishAsync(
                job.Id,
                all ? JobStatus.Done : JobStatus.Failed,
                JsonSerializer.Serialize(new
                {
                    service = asked.Service,
                    folder = asked.Folder,
                    published = landed,
                    of = done.Count,
                    layers = done,
                    relationships = related.Count > 0 ? related : null,
                }),
                all
                    ? null
                    : $"{landed} of {done.Count} layers were published. The rest are named in the "
                      + "detail with the reason each was refused.",
                stopping,
                Who).ConfigureAwait(false);

            Log.ImportFinished(_log, job.Id, landed, done.Count);
        }
        catch (OperationCanceledException) when (working.IsCancellationRequested)
        {
            // The same as the check above, reached from the bookkeeping between layers rather
            // than from a layer: left for the sweep.
            return;
        }
        catch (Exception failed)
        {
            await _jobs.FinishAsync(job.Id, JobStatus.Failed, null, failed.Message, stopping, Who)
                .ConfigureAwait(false);
        }
        finally
        {
            // <b>The archive goes when the import does, either way.</b> The inspection keeps it so the
            // operator can choose from what it found; this is the other end of that, and without it a
            // decision nobody made would hold a file for ever.
            _scratch.Release(archive);
        }
    }


    /// <summary>
    /// Reports a failed claim: in full the first time, as a count thereafter.
    /// </summary>
    /// <remarks>
    /// See <see cref="RepeatedFailure"/> for why. The recovery line is emitted from the
    /// success path rather than here, because a recovery is a different event and an
    /// operator reads it as one.
    /// </remarks>
    private void Report(Exception unreachable)
    {
        DateTimeOffset now = DateTimeOffset.UtcNow;

        switch (_claims.Failed(unreachable.Message, now))
        {
            case RepeatedFailure.Action.InFull:
                Log.InspectorClaimFailed(_log, unreachable);
                break;

            case RepeatedFailure.Action.Summarise:
                Log.ClaimStillFailing(
                    _log,
                    _claims.Times,
                    _claims.For(now).TotalMinutes,
                    unreachable.Message);
                break;

            default:
                break;
        }
    }

    /// <summary>
    /// Notes that a claim worked, and says so if it had been failing.
    /// </summary>
    private void Claimed()
    {
        DateTimeOffset now = DateTimeOffset.UtcNow;

        int failures = _claims.Recovered(now, out TimeSpan over);

        if (failures > 0)
        {
            Log.ClaimRecovered(_log, failures, over.TotalMinutes);
        }
    }

    /// <summary>What one published layer turned out to be.</summary>
    /// <param name="Rows">How many features landed.</param>
    /// <param name="Flattened">
    /// How many of them carried a Z or M the table could not keep, because not every feature carried it — ADR-080.
    /// </param>
    /// <param name="Declared">
    /// How many columns came from the archive's own declaration rather than from reading rows — zero
    /// unless the layer was empty, which is D-106's case and worth reporting because *published with no
    /// features* and *failed* look the same from a distance.
    /// </param>
    /// <param name="Labelled">How many columns were given the archive's own alias as their label (ADR-063).</param>
    /// <param name="Domains">The columns that carry the archive's own domain (ADR-065).</param>
    /// <param name="Subtypes">The subtype column, when the archive's subtypes came with the layer.</param>
    /// <param name="NotCarried">What the archive said about values and the layer does not, with why.</param>
    /// <param name="Kept">The Z and M the table's column declares — ADR-080.</param>
    private readonly record struct Landed(
        int Rows,
        int Flattened,
        int Declared = 0,
        int Labelled = 0,
        IReadOnlyList<string>? Domains = null,
        string? Subtypes = null,
        IReadOnlyList<string>? NotCarried = null,
        GeometryOrdinates Kept = GeometryOrdinates.None)
    {
        /// <summary>The hosted table the layer was made in — where its attachments go (ADR-213 condition 2).</summary>
        public string? Table { get; init; }

        /// <summary>How many of the archive's contingent values came with the layer, or null when it declared none (D-473).</summary>
        public int? ContingentValues { get; init; }

        /// <summary>The published layer's catalogue id — what a relationship names (ADR-213 condition 3).</summary>
        public Guid LayerId { get; init; }
    }

    /// <summary>What a layer's header said about values: each field's domain, and the table's subtypes.</summary>
    /// <param name="Domains">Each source field's domain, by the archive's own field name.</param>
    /// <param name="Subtypes">The subtypes object, still keyed by the archive's field names, or null.</param>
    /// <param name="Unread">Why the archive's catalogue could not be read, when it could not.</param>
    /// <param name="ContingentValues">
    /// The table's field groups and contingent values as the reader found them — <c>{fieldGroups, definition}</c>,
    /// still keyed by the archive's field names — or null (ADR-312 §5.8, D-473).
    /// </param>
    private sealed record Declared(
        IReadOnlyDictionary<string, JsonElement> Domains, JsonElement? Subtypes, string? Unread, JsonElement? ContingentValues = null);

    /// <summary>
    /// Gives the published layer the archive's own field aliases as its labels — ADR-063 — and its
    /// own domains and subtypes — ADR-065.
    /// </summary>
    /// <returns>What was carried, and what was not with the reason.</returns>
    /// <remarks>
    /// <para>
    /// <b>Keyed by the column the importer made, not by the field's own name.</b> The importer
    /// lowercases and replaces what PostgreSQL would need quoted, so `Visit Count` becomes
    /// `visit_count`; a label keyed by the source name would name no column — inert, reported, and
    /// the label lost. <see cref="PostGisImporter.ColumnNameFor"/> is the one rule both use.
    /// </para>
    /// <para>
    /// <b>Only a real alias.</b> An alias equal to the column name says nothing, and the archive's
    /// field name is not treated as an alias either: that would be this server inventing a label
    /// the archive's owner never chose.
    /// </para>
    /// <para>
    /// <b>After the publish and outside it</b>, so a layer is never lost for the sake of its
    /// labels: if writing them fails the layer is served with its column names, which is exactly
    /// what every import did before this, and the failure propagates to the per-layer report.
    /// </para>
    /// <para>
    /// <b>A domain or a set of subtypes is judged by the rules the admin surface uses</b>, against
    /// the columns this import actually made — <see cref="DomainRules"/>, so an archive cannot put
    /// a domain on a layer that the Fields page would have refused. What does not fit is left off
    /// the layer and named in the report: a range on a column the rows turned into text, or a
    /// subtype default its own domain does not allow, is the archive's to fix and the operator's to
    /// know about, and neither is a reason to lose the layer.
    /// </para>
    /// </remarks>
    private async Task<Landed> OverridesAsync(
        Guid owner,
        Guid layerId,
        IReadOnlyList<FieldDescription> declared,
        LayerDescription table,
        Declared values,
        Landed landed,
        CancellationToken stopping)
    {
        Dictionary<string, FieldOverride> overrides = new(StringComparer.Ordinal);
        List<string> notCarried = [];

        FieldOverride For(string column) =>
            overrides.TryGetValue(column, out FieldOverride said) ? said : new FieldOverride(column, null, Hidden: false);

        foreach (FieldDescription field in declared)
        {
            if (string.IsNullOrWhiteSpace(field.Alias))
            {
                continue;
            }

            string column = PostGisImporter.ColumnNameFor(field.Name);

            if (!string.Equals(field.Alias, column, StringComparison.Ordinal))
            {
                overrides[column] = For(column) with { Alias = field.Alias.Trim() };
            }
        }

        int labelled = overrides.Count;

        foreach ((string source, JsonElement given) in values.Domains)
        {
            string column = PostGisImporter.ColumnNameFor(source);

            if (FieldDomainJson.ReadDomain(given, out string? unreadable) is not { } domain)
            {
                notCarried.Add($"the domain on '{source}' could not be read: {unreadable}");
                continue;
            }

            if (table.Find(column) is not { } target)
            {
                notCarried.Add($"the domain '{domain.Name}' on '{source}': the layer has no column '{column}'.");
                continue;
            }

            if (DomainRules.Refuse(domain, target.Type, target.MaxLength) is { } unfit)
            {
                notCarried.Add($"the domain '{domain.Name}' on '{source}': {unfit}");
                continue;
            }

            overrides[column] = For(column) with { Domain = domain };
        }

        string? subtypeColumn = null;

        if (values.Subtypes is { ValueKind: JsonValueKind.Object } declaredSubtypes)
        {
            string sourceField = declaredSubtypes.TryGetProperty("field", out JsonElement f) && f.ValueKind == JsonValueKind.String
                ? f.GetString()!
                : string.Empty;

            string column = PostGisImporter.ColumnNameFor(sourceField);

            if (FieldDomainJson.ReadSubtypes(column, declaredSubtypes, out string? unreadable) is not { } read)
            {
                notCarried.Add($"the subtypes on '{sourceField}' could not be read: {unreadable}");
            }
            else
            {
                // Keyed by the columns this import made, which is the one rule the labels use too.
                LayerSubtypes subtypes = read with
                {
                    Types = [.. read.Types.Select(t => t with
                    {
                        Defaults = t.Defaults.ToDictionary(
                            d => PostGisImporter.ColumnNameFor(d.Key), d => d.Value, StringComparer.Ordinal),
                        Domains = t.Domains.ToDictionary(
                            d => PostGisImporter.ColumnNameFor(d.Key), d => d.Value, StringComparer.Ordinal),
                    })],
                };

                string? refused = DomainRules.Refuse(
                    subtypes,
                    table,
                    name => string.Equals(name, "objectid", StringComparison.Ordinal)
                        ? "it is the object id this import creates."
                        : null,
                    name => overrides.TryGetValue(name, out FieldOverride said) ? said.Domain : null);

                if (refused is null && overrides.TryGetValue(column, out FieldOverride onField) && onField.Domain is { } clash)
                {
                    // The archive gave the subtype column a domain as well; the subtypes are its domain.
                    notCarried.Add($"the domain '{clash.Name}' on '{sourceField}': it is the subtype column, "
                        + "and its subtypes are its domain.");
                    overrides[column] = onField with { Domain = null };
                }

                if (refused is not null)
                {
                    notCarried.Add($"the subtypes on '{sourceField}': {refused}");
                }
                else
                {
                    overrides[column] = For(column) with { Subtypes = subtypes };
                    subtypeColumn = column;
                }
            }
        }

        if (values.Unread is { Length: > 0 } unread)
        {
            notCarried.Add($"domains and subtypes: {unread}");
        }

        // ADR-087: each of the archive's domains lands once, as a shared domain every field using it points at.
        List<FieldOverride> stored = await SharedDomainImport.ShareAsync(
                overrides.Values.Where(o => o.SaysSomething), _domains, owner, notCarried, stopping)
            .ConfigureAwait(false);

        if (stored.Count > 0)
        {
            await _catalog.SetFieldOverridesAsync(layerId, stored, stopping).ConfigureAwait(false);
        }

        int? contingent = null;

        if (values.ContingentValues is { ValueKind: JsonValueKind.Object } declaredContingent)
        {
            (contingent, string? lost) = await CarryContingentValuesAsync(
                    layerId, declaredContingent, FieldOverrides.Apply(table, stored), stopping)
                .ConfigureAwait(false);

            if (lost is not null)
            {
                notCarried.Add($"the field groups and contingent values: {lost}");
            }
        }

        return landed with
        {
            ContingentValues = contingent,
            Labelled = labelled,
            Domains = [.. stored.Where(o => o.Domain is not null).Select(o => o.Column)],
            Subtypes = subtypeColumn,
            NotCarried = notCarried,
        };
    }

    /// <summary>
    /// Gives the published layer the archive's own field groups and contingent values — ADR-312 §5.8, D-473.
    /// </summary>
    /// <param name="layerId">The published layer.</param>
    /// <param name="declared">What the reader found: <c>{fieldGroups: [{name, restrictive, fields}], definition}</c>.</param>
    /// <param name="described">The layer as a client sees it once its labels, domains and subtypes are stored.</param>
    /// <param name="stopping">Cancellation.</param>
    /// <returns>How many values were stored, or 0 with why nothing was.</returns>
    /// <remarks>
    /// <b>All or nothing, judged by the rule the admin surface and <c>addToDefinition</c> use</b> —
    /// <see cref="ContingentValues.Refusal"/>, against the columns, domains and subtypes this import actually stored.
    /// Storing the groups without some of their values would allow combinations the archive's owner ruled out, so a
    /// definition that does not fit is left off whole and named in the report, and the layer is published either way.
    /// </remarks>
    private async Task<(int Stored, string? Lost)> CarryContingentValuesAsync(
        Guid layerId, JsonElement declared, LayerDescription described, CancellationToken stopping)
    {
        List<FieldGroup> groups = [];

        if (declared.TryGetProperty("fieldGroups", out JsonElement given) && given.ValueKind == JsonValueKind.Array)
        {
            foreach (JsonElement group in given.EnumerateArray())
            {
                string name = group.TryGetProperty("name", out JsonElement n) && n.ValueKind == JsonValueKind.String
                    ? n.GetString()!
                    : string.Empty;
                bool restrictive = group.TryGetProperty("restrictive", out JsonElement r) && r.ValueKind == JsonValueKind.True;
                List<string> fields = group.TryGetProperty("fields", out JsonElement f) && f.ValueKind == JsonValueKind.Array
                    ? [.. f.EnumerateArray().Where(e => e.ValueKind == JsonValueKind.String)
                        .Select(e => PostGisImporter.ColumnNameFor(e.GetString()!))]
                    : [];
                groups.Add(new FieldGroup(name, restrictive, fields));
            }
        }

        if (groups.Count == 0)
        {
            return (0, null);
        }

        IReadOnlyList<ContingentValue> read = [];

        if (declared.TryGetProperty("definition", out JsonElement blob) && blob.ValueKind == JsonValueKind.String)
        {
            try
            {
                read = ContingentValuesPbf.ReadDefinition(
                    Convert.FromBase64String(blob.GetString()!),
                    groups,
                    column => described.Find(column) is { } field ? FeatureServerMetadataWriter.TypeName(field.Type) : null,
                    described.Subtypes is not null);
            }
            catch (Exception e) when (e is FormatException or OverflowException)
            {
                return (0, $"the archive's values could not be read: {e.Message}");
            }
        }

        ContingentValues wanted = new(groups, read);

        if (wanted.Refusal(described.Fields, described.Subtypes, "objectid") is { } wrong)
        {
            return (0, wrong);
        }

        return await _catalog.SetContingentValuesAsync(layerId, wanted, stopping).ConfigureAwait(false)
            ? (read.Count, null)
            : (0, "the layer was not found to store them on.");
    }

    /// <summary>Streams one layer out of the archive and publishes it into the service.</summary>
    private async Task<Landed> PublishAsync(
        Request asked, string archive, string layer, CancellationToken stopping)
    {
        Dictionary<string, InferredColumn> columns = new(StringComparer.Ordinal);
        // <b>The first geometry decides, because `GeometryKind` has no unknown member.</b>
        // `GeoJsonFeatures` unifies the kinds it sees the same way; a layer whose features disagree is
        // the importer's problem to refuse, not this reader's to average.
        GeometryKind? kind = null;

        // <b>Why the first geometry was refused, kept rather than discarded.</b> The first version
        // discarded it, and the refusal then said only *none of them carries a geometry this server
        // could read* for all eight of the archive's layers — true, useless, and it cost a measurement
        // to turn into a reason. Whatever the geometry reader said is what a person needs.
        string? unread = null;
        int shapeless = 0;

        // <b>Counted and observed, and not kept — ADR-038 condition 1, D-108.</b> Until 2026-10-13 every feature
        // was collected into a list here and handed to the importer whole, so the wire streamed and the import did
        // not, and a layer was bounded by this process's memory. The table's shape — each column's type, the
        // geometry column's kind and dimensionality — is a fact about every row and has to be known before the
        // first row is copied, so this pass learns it and keeps nothing; the second reads the layer again and
        // copies each row as it arrives.
        int count = 0;
        GeometryOrdinates? common = null;

        ImportedFeature Read(JsonElement root)
        {
            Geometry? geometry = null;

            if (!root.TryGetProperty("g", out JsonElement shape)
                || shape.ValueKind != JsonValueKind.String)
            {
                shapeless++;
            }
            else
            {
                try
                {
                    // <b>WKB rather than GeoJSON on this wire, and ADR-038 §4B records the
                    // reversal.</b> GeoJSON's coordinates are WGS 84 by definition, which is why
                    // `GeoJsonGeometry` refuses a position outside ±180/±90 — and the first real
                    // archive is EPSG:2952, so every feature in it was refused by a check that was
                    // doing its job. WKB has no opinion about the coordinate system; the header
                    // declares it, and the importer decides what to store.
                    // <b>Z and M are kept — ADR-080, closing D-107.</b> Six of the owner's eight
                    // layers are `25D`; their elevations were read, counted and dropped until hosted
                    // tables could hold them. The importer decides what the column declares.
                    geometry = WkbReader.Read(
                        Convert.FromBase64String(shape.GetString() ?? string.Empty),
                        GeometryOrdinates.Z | GeometryOrdinates.M,
                        out _);
                }
                catch (Exception refused)
                    when (refused is WkbFormatException or FormatException
                          or ArgumentException or NotSupportedException)
                {
                    unread ??= refused.Message;
                }
            }

            Dictionary<string, JsonElement> values = new(StringComparer.Ordinal);

            if (root.TryGetProperty("v", out JsonElement carried)
                && carried.ValueKind == JsonValueKind.Object)
            {
                foreach (JsonProperty property in carried.EnumerateObject())
                {
                    // Cloned, because the document this element belongs to is disposed when the
                    // line is — and a row holding freed memory is a defect that looks like data
                    // corruption.
                    values[property.Name] = property.Value.Clone();
                }
            }

            return new ImportedFeature(geometry, values);
        }

        (JsonDocument? header, JsonDocument? trailer) = await _reader.StreamAsync(
            new { op = "features", archive, layer },
            Deadline,
            line =>
            {
                ImportedFeature feature = Read(line.RootElement);
                count++;

                if (feature.Geometry is { } geometry)
                {
                    kind ??= geometry.Kind;

                    // ADR-080's rule, the one `Ordinates.Common` applies to a list, applied a row at a time.
                    if (!geometry.IsEmpty)
                    {
                        common = (common ?? (GeometryOrdinates.Z | GeometryOrdinates.M)) & Ordinates.Of(geometry);
                    }
                }

                foreach ((string name, JsonElement value) in feature.Values)
                {
                    if (!columns.TryGetValue(name, out InferredColumn? column))
                    {
                        column = new InferredColumn { Name = name };
                        columns[name] = column;
                    }

                    column.Observe(value);
                }
            },
            stopping).ConfigureAwait(false);

        int srid = header is not null
            && header.RootElement.TryGetProperty("srid", out JsonElement code)
            && code.ValueKind == JsonValueKind.Number
            ? code.GetInt32()
            : 0;

        // <b>A table — ADR-213 — is what the archive itself calls one</b>: OGR reports `wkbNone` for a class with no
        // geometry column. Read from the header rather than inferred from rows, because a feature class whose shapes
        // this reader could not read is not a table, and publishing it as one would drop every shape in it silently.
        bool table = header is not null
            && header.RootElement.TryGetProperty("geometry", out JsonElement saidGeometry)
            && saidGeometry.GetString() == "wkbNone";

        // <b>The header's own schema, kept before the document is disposed.</b> It is what makes an
        // empty feature class publishable — see below — and reading it out here rather than inside the
        // branch keeps the lifetime of `header` in one place.
        List<FieldDescription> declared = [];
        GeometryKind? declaredKind = null;
        GeometryOrdinates declaredOrdinates = GeometryOrdinates.None;

        // ADR-065: what the header says about values, cloned out of the document before it goes.
        Dictionary<string, JsonElement> declaredDomains = new(StringComparer.Ordinal);
        JsonElement? declaredSubtypes = null;
        JsonElement? declaredContingent = null;
        string? catalogUnread = null;

        if (header is not null)
        {
            // A date, a double or a text the archive declares stays one, whatever its values look like (DeclaredFields).
            DeclaredFields.Declare(header.RootElement, columns);

            if (header.RootElement.TryGetProperty("fields", out JsonElement fields)
                && fields.ValueKind == JsonValueKind.Array)
            {
                foreach (JsonElement field in fields.EnumerateArray())
                {
                    if (field.TryGetProperty("name", out JsonElement named)
                        && named.GetString() is { Length: > 0 } name)
                    {
                        if (field.TryGetProperty("domain", out JsonElement domain)
                            && domain.ValueKind == JsonValueKind.Object)
                        {
                            declaredDomains[name] = domain.Clone();
                        }

                        declared.Add(new FieldDescription(
                            name,
                            FieldTypeOf(field.TryGetProperty("type", out JsonElement declaredType)
                                ? declaredType.GetString()
                                : null),

                            // <b>Nullable, always, and not because we do not know.</b> OGR reports a
                            // field's nullability and a geodatabase's *required* flag is Esri's own
                            // notion, enforced by Esri's editors rather than by the data — so a column
                            // declared `not null` here would refuse rows the source itself holds. The
                            // one import path that does honour a `not null` is the designed one, where
                            // a person chose it.
                            Nullable: true,
                            MaxLength: null,

                            // The archive's own label for the field, when it has one (ADR-063).
                            Alias: field.TryGetProperty("alias", out JsonElement alias)
                                && alias.ValueKind == JsonValueKind.String
                                    ? alias.GetString()
                                    : null));
                    }
                }
            }

            string? headerType = header.RootElement.TryGetProperty("geometry", out JsonElement geometry)
                ? geometry.GetString()
                : null;

            declaredKind = GeometryKindOf(headerType);
            declaredOrdinates = OrdinatesOf(headerType);

            if (header.RootElement.TryGetProperty("subtypes", out JsonElement subtypes)
                && subtypes.ValueKind == JsonValueKind.Object)
            {
                declaredSubtypes = subtypes.Clone();
            }

            // ADR-312 §5.8, D-473: the table's field groups and contingent values.
            if (header.RootElement.TryGetProperty("contingentValues", out JsonElement contingent)
                && contingent.ValueKind == JsonValueKind.Object)
            {
                declaredContingent = contingent.Clone();
            }

            if (header.RootElement.TryGetProperty("catalogUnread", out JsonElement catalogSaid)
                && catalogSaid.ValueKind == JsonValueKind.String)
            {
                catalogUnread = catalogSaid.GetString();
            }
        }

        Declared values = new(declaredDomains, declaredSubtypes, catalogUnread, declaredContingent);

        header?.Dispose();
        trailer?.Dispose();

        if (table)
        {
            return await PublishTableAsync(asked, archive, layer, count, declared, columns, values, Read, stopping)
                .ConfigureAwait(false);
        }

        if (srid <= 0)
        {
            throw new InvalidOperationException(
                $"'{layer}' declares a coordinate system this server could not resolve to an EPSG code, "
                + "so it is refused rather than stored as a guess. ADR-024's rule, applied to a "
                + "geodatabase: a layer must not declare a system it is not in.");
        }

        if (count == 0)
        {
            // <b>D-106: the archive declares its schema, so an empty feature class is publishable.</b>
            // Every other import path in this server infers columns from the rows it read, which is the
            // only thing a GeoJSON file offers — so an empty layer was refused, and the owner's
            // 55-layer archive holds one (`AECOM_Monitoring_Well_Inventory`). A geodatabase is not
            // GeoJSON: the reader's header carries the field list with types and the geometry type,
            // which is exactly what `DefineAsync` takes. ArcGIS publishes these; a survey layer
            // exported before anybody had filled it in is the ordinary case.
            //
            // <b>Refused only when the header is silent.</b> No geometry type means there is nothing to
            // declare the column as, and a layer with no fields and no geometry is not a layer.
            if (declaredKind is null)
            {
                throw new InvalidOperationException(
                    $"'{layer}' holds no features and declares no geometry type this server stores, "
                    + "so there is nothing to create the geometry column as. An attachment table "
                    + "looks like this, and the inspection lists those and says so.");
            }

            ImportResult defined = await _importer
                .DefineAsync(declared, declaredKind.Value, srid, layer, declaredOrdinates, stopping)
                .ConfigureAwait(false);

            PublishedLayerAddress emptyAt = await _catalog.PublishLayerAsync(
                new LayerPublication(
                    layer,
                    asked.Datastore,
                    defined.SchemaName,
                    defined.TableName,
                    "geom",
                    "objectid",
                    "objectid",
                    srid,
                    declaredKind.Value,
                    Enum.TryParse(asked.Sharing, ignoreCase: true, out SharingScope emptyScope)
                        ? emptyScope
                        : SharingScope.Private,
                    ServiceName: asked.Service,
                    Folder: asked.Folder ?? "hosted"),
                asked.Owner,
                stopping).ConfigureAwait(false);

            // The columns `DefineAsync` made are the declared ones, under the names the one rule gives.
            LayerDescription definedColumns = new(
                [
                    new FieldDescription("objectid", FieldType.Integer, false, null),
                    .. declared.Select(d => d with { Name = PostGisImporter.ColumnNameFor(d.Name) }),
                ],
                null);

            return (await OverridesAsync(
                    asked.Owner, emptyAt.Id, declared, definedColumns, values, new Landed(0, 0, Declared: declared.Count, Kept: defined.Stored), stopping)
                .ConfigureAwait(false)) with { Table = defined.TableName, LayerId = emptyAt.Id };
        }

        if (kind is null)
        {
            throw new InvalidOperationException(
                $"'{layer}' holds {count} feature(s) and none of them carries a geometry this "
                + "server could read, so there is no geometry type to declare. "
                + (unread is not null
                    ? $"The first one it refused: {unread}"
                    : $"{shapeless} of them carry no geometry at all, which is what an attachment or "
                      + "relationship table looks like — the inspection lists those and says so."));
        }

        ImportedDataset dataset = new([], [.. columns.Values], kind.Value, srid);

        ImportResult made = await CopyAgainAsync(archive, layer, dataset, common ?? GeometryOrdinates.None, Read, stopping)
            .ConfigureAwait(false);

        // <b>Into the named service, at the next free index.</b> This is the mechanism the
        // registered-table form has always used and the geodatabase import is its first other caller —
        // which is what makes one archive one service rather than N.
        PublishedLayerAddress at = await _catalog.PublishLayerAsync(
            new LayerPublication(
                layer,
                asked.Datastore,
                made.SchemaName,
                made.TableName,
                "geom",
                "objectid",
                "objectid",
                made.StoredSrid,
                dataset.GeometryType,

                // The scope arrives as the word the API takes and is parsed here rather than trusted:
                // an unrecognised value becomes `private`, which is the narrowest, for the reason
                // `ReadVisibility` gives — a scope this build does not understand must not read as the
                // widest.
                Enum.TryParse(asked.Sharing, ignoreCase: true, out SharingScope scope)
                    ? scope
                    : SharingScope.Private,
                ServiceName: asked.Service,
                Folder: asked.Folder ?? "hosted"),
            asked.Owner,
            stopping).ConfigureAwait(false);

        // The columns `ImportAsync` made: one per property the rows carried, typed by what the rows held — and nullable,
        // as the table it made has them (PostGisImporter.CreateTable writes no `not null`). Until 2026-12-11 this said
        // `not null` of a column no row left empty, which the table never was, and ADR-312 §5.3 then refused an
        // archive's whole contingent-values definition for a value offering NULL there (D-601).
        LayerDescription madeColumns = new(
            [
                new FieldDescription("objectid", FieldType.Integer, false, null),
                .. dataset.Columns.Select(c => new FieldDescription(
                    PostGisImporter.ColumnNameFor(c.Name), c.Type, Nullable: true, null)),
            ],
            null);

        return (await OverridesAsync(asked.Owner, at.Id, declared, madeColumns, values, new Landed(made.Rows, made.Flattened, Kept: made.Stored), stopping)
            .ConfigureAwait(false)) with { Table = made.TableName, LayerId = at.Id };
    }

    /// <summary>
    /// Declares the archive's relationship classes between the classes this job published — ADR-213 condition 3.
    /// </summary>
    /// <returns>One entry per relationship class: declared, or why not.</returns>
    /// <remarks>
    /// <para>
    /// <b>As a declaration on this server's own catalogue</b>, the one an administrator makes with
    /// <c>POST /admin/relationships</c>, so the layer documents list it and <c>queryRelatedRecords</c> follows it.
    /// The keys are the importer's column names for the archive's fields (<see cref="PostGisImporter.ColumnNameFor"/>).
    /// </para>
    /// <para>
    /// <b>What this server cannot hold is said, not dropped</b>: a many-to-many class (it needs its mapping table and a
    /// second declaration, ADR-013 §3), and composite behaviour (D-26 — declared as a simple relationship, with the
    /// cascade named as not carried). An attachment relationship is not a relationship here; its files arrived as
    /// attachments.
    /// </para>
    /// <para>
    /// <b>Named after the service as well as the class</b>, because a relationship's name is unique on this server and
    /// two imports of one archive would otherwise collide.
    /// </para>
    /// </remarks>
    private async Task<List<object>> RelateAsync(
        string archive, string service, Dictionary<string, Guid> published, CancellationToken stopping)
    {
        List<object> said = [];
        JsonDocument answer;

        try
        {
            answer = await _reader.AskAsync(new { op = "relationships", archive }, Deadline, stopping).ConfigureAwait(false);
        }
        catch (InvalidOperationException unread)
        {
            said.Add(new { declared = false, why = $"The archive's relationship classes could not be read: {unread.Message}" });
            return said;
        }

        using (answer)
        {
            if (!answer.RootElement.TryGetProperty("relationships", out JsonElement found))
            {
                return said;
            }

            foreach (JsonElement one in found.EnumerateArray())
            {
                string name = one.GetProperty("name").GetString() ?? "relationship";
                string left = one.GetProperty("left").GetString() ?? string.Empty;
                string right = one.GetProperty("right").GetString() ?? string.Empty;
                string cardinality = one.GetProperty("cardinality").GetString() ?? string.Empty;
                string kind = one.GetProperty("kind").GetString() ?? string.Empty;
                string[] leftKeys = [.. one.GetProperty("leftFields").EnumerateArray().Select(f => f.GetString() ?? string.Empty)];
                string[] rightKeys = [.. one.GetProperty("rightFields").EnumerateArray().Select(f => f.GetString() ?? string.Empty)];

                if (IsAttachmentTable(right) || IsAttachmentTable(left))
                {
                    continue;
                }

                string? refused = cardinality switch
                {
                    "GRC_MANY_TO_MANY" => "it is many-to-many, which needs its mapping table and a second declaration this "
                        + "server does not make (ADR-013 §3)",
                    _ when !published.ContainsKey(left) || !published.ContainsKey(right)
                        => $"'{(published.ContainsKey(left) ? right : left)}' was not published in this service",
                    _ when leftKeys.Length != 1 || rightKeys.Length != 1
                        => "it joins on more than one field, and a declared relationship joins on one",
                    _ => null,
                };

                if (refused is not null)
                {
                    said.Add(new { relationship = name, declared = false, why = refused });
                    continue;
                }

                // GDAL's many-to-one has the many on the left: the one side is the origin, as ArcGIS's origin is.
                bool flipped = cardinality == "GRC_MANY_TO_ONE";
                string origin = flipped ? right : left;
                string destination = flipped ? left : right;

                LayerRelationship declaration = new(
                    Guid.Empty,
                    $"{service}_{name}",
                    published[origin],
                    PostGisImporter.ColumnNameFor(flipped ? rightKeys[0] : leftKeys[0]),
                    published[destination],
                    PostGisImporter.ColumnNameFor(flipped ? leftKeys[0] : rightKeys[0]),
                    cardinality == "GRC_ONE_TO_ONE" ? RelationshipCardinality.OneToOne : RelationshipCardinality.OneToMany,
                    Composite: false);

                try
                {
                    await _relationships.DeclareAsync(declaration, stopping).ConfigureAwait(false);

                    said.Add(new
                    {
                        relationship = declaration.Name,
                        declared = true,
                        origin,
                        related = destination,
                        cardinality = declaration.Cardinality.ToString(),

                        // D-26: a composite relationship's cascade is not something this server does, and the archive's is
                        // said rather than silently dropped.
                        notCarried = kind == "GRT_COMPOSITE"
                            ? "composite: deleting an origin feature does not delete its related rows here (D-26)"
                            : null,
                    });
                }
                catch (PostgresException e) when (e.SqlState == PostgresErrorCodes.UniqueViolation)
                {
                    said.Add(new { relationship = declaration.Name, declared = false, why = "a relationship of that name already exists" });
                }
            }
        }

        return said;
    }

    /// <summary>
    /// A layer just made carries the attachment quota migration 8 gives every layer's row by default — 1 GiB — and the
    /// archive's files are stored under it, as an upload through <c>addAttachment</c> would be.
    /// </summary>
    private const long NewLayerAttachmentQuota = 1L << 30;

    /// <summary>
    /// Reads an attachment table and stores each file on the feature it names, in the class's hosted table — ADR-213
    /// condition 2.
    /// </summary>
    /// <returns>How many were attached, and how many named a feature the class does not have.</returns>
    /// <remarks>
    /// <b>One file at a time from the stream</b>, each its own transaction in the attachment store, so a large archive's
    /// photographs are never held together; a failure part-way leaves the ones before it attached and is reported with
    /// the layer.
    /// </remarks>
    private async Task<(int Attached, int Unmatched)> AttachAsync(
        string archive, string layer, string parent, string table, CancellationToken stopping)
    {
        List<(string? GlobalId, long? Position, string Name, string Type, byte[] Data)> pending = [];
        int attached = 0;
        int unmatched = 0;

        async Task FlushAsync()
        {
            foreach ((string? globalId, long? position, string name, string type, byte[] data) in pending)
            {
                long? feature = globalId is { Length: > 0 }
                    ? await _importer.FeatureByGlobalIdAsync(PostGisImporter.HostedSchema, table, globalId, stopping)
                        .ConfigureAwait(false)
                    : position;

                if (feature is not { } id)
                {
                    unmatched++;
                    continue;
                }

                using MemoryStream content = new(data, writable: false);

                try
                {
                    await _importer.AttachAsync(
                            PostGisImporter.HostedSchema, table, id, name, type, content, NewLayerAttachmentQuota, stopping)
                        .ConfigureAwait(false);
                    attached++;
                }
                catch (AttachmentFeatureMissingException)
                {
                    unmatched++;
                }
                catch (PostgresException e) when (e.SqlState == PostgresErrorCodes.ForeignKeyViolation)
                {
                    // A position past the class's last row: the archive named a feature it does not have.
                    unmatched++;
                }
            }

            pending.Clear();
        }

        // Read and written in small batches, so the reader's pipe and the store's transactions move together without
        // this process holding more than a few files.
        (JsonDocument? header, JsonDocument? trailer) = await _reader.StreamAsync(
            new { op = "attachments", archive, layer, parent },
            Deadline,
            async line =>
            {
                JsonElement root = line.RootElement;

                pending.Add((
                    root.TryGetProperty("globalId", out JsonElement g) && g.ValueKind == JsonValueKind.String ? g.GetString() : null,
                    root.TryGetProperty("position", out JsonElement p) && p.ValueKind == JsonValueKind.Number ? p.GetInt64() : null,
                    root.TryGetProperty("name", out JsonElement n) && n.GetString() is { Length: > 0 } named ? named : "attachment",
                    root.TryGetProperty("type", out JsonElement t) && t.GetString() is { Length: > 0 } typed ? typed : "application/octet-stream",
                    Convert.FromBase64String(root.GetProperty("data").GetString() ?? string.Empty)));

                if (pending.Count >= 16)
                {
                    await FlushAsync().ConfigureAwait(false);
                }
            },
            stopping).ConfigureAwait(false);

        await FlushAsync().ConfigureAwait(false);

        header?.Dispose();
        trailer?.Dispose();

        return (attached, unmatched);
    }

    /// <summary>What a geodatabase names a feature class's attachment table with, after the class's own name.</summary>
    /// <remarks>
    /// <b>One underscore, not ArcGIS's two</b>: ArcGIS makes <c>&lt;class&gt;__ATTACH</c>, and one of the owner's archives
    /// holds six named <c>&lt;class&gt;_ATTACH</c> after an export — so the shorter suffix, which covers both, is the rule.
    /// </remarks>
    private const string AttachmentSuffix = "_ATTACH";

    /// <summary>Whether a class is a feature class's attachment table rather than a table of its own — ADR-213.</summary>
    internal static bool IsAttachmentTable(string layer) =>
        layer.Length > AttachmentSuffix.Length && layer.EndsWith(AttachmentSuffix, StringComparison.OrdinalIgnoreCase);

    /// <summary>The class an attachment table belongs to — its name without the suffix, and without ArcGIS's second underscore.</summary>
    private static string AttachedTo(string layer) => layer[..^AttachmentSuffix.Length].TrimEnd('_');

    /// <summary>
    /// Publishes a class with no geometry as a table — ADR-213: created from the archive's declared fields when it is
    /// empty, and copied row by row otherwise, into the same service as the archive's layers.
    /// </summary>
    /// <remarks>
    /// <para>
    /// <b>An attachment table is not a table here.</b> A geodatabase keeps a feature class's attachments in a class
    /// named after it with <c>__ATTACH</c> (or, exported, <c>_ATTACH</c>) on the end, and publishing that as a table would hand a client a list of
    /// blobs beside a layer whose own attachments are empty. It is skipped by the job, and refused here by name, until attachments are
    /// carried over as attachments (ADR-213 §5f).
    /// </para>
    /// <para>
    /// <b>No reference is asked for</b>, because a table has none; it carries <see cref="LayerDefinition.TableSrid"/>,
    /// which nothing reads.
    /// </para>
    /// </remarks>
    private async Task<Landed> PublishTableAsync(
        Request asked,
        string archive,
        string layer,
        int count,
        List<FieldDescription> declared,
        IReadOnlyDictionary<string, InferredColumn> columns,
        Declared values,
        Func<JsonElement, ImportedFeature> read,
        CancellationToken stopping)
    {
        if (IsAttachmentTable(layer))
        {
            throw new InvalidOperationException(
                $"'{layer}' is a geodatabase attachment table: it holds the files attached to "
                + $"'{AttachedTo(layer)}', not rows of its own. This server does not yet carry a "
                + "geodatabase's attachments over, and publishing them as a table would put the files beside the layer "
                + "instead of on it (ADR-213).");
        }

        SharingScope scope = Enum.TryParse(asked.Sharing, ignoreCase: true, out SharingScope parsed)
            ? parsed
            : SharingScope.Private;

        ImportResult made;
        LayerDescription madeColumns;
        Landed landed;

        if (count == 0)
        {
            made = await _importer
                .DefineAsync(declared, geometryType: null, LayerDefinition.TableSrid, layer, GeometryOrdinates.None, stopping)
                .ConfigureAwait(false);

            madeColumns = new(
                [
                    new FieldDescription("objectid", FieldType.Integer, false, null),
                    .. declared.Select(d => d with { Name = PostGisImporter.ColumnNameFor(d.Name) }),
                ],
                null);

            landed = new Landed(0, 0, Declared: declared.Count);
        }
        else
        {
            ImportedDataset dataset = new([], [.. columns.Values], GeometryType: null, LayerDefinition.TableSrid);

            made = await CopyAgainAsync(archive, layer, dataset, GeometryOrdinates.None, read, stopping)
                .ConfigureAwait(false);

            // Nullable, as the table it made has them (D-601; see the feature path).
            madeColumns = new(
                [
                    new FieldDescription("objectid", FieldType.Integer, false, null),
                    .. dataset.Columns.Select(c => new FieldDescription(
                        PostGisImporter.ColumnNameFor(c.Name), c.Type, Nullable: true, null)),
                ],
                null);

            landed = new Landed(made.Rows, 0);
        }

        PublishedLayerAddress at = await _catalog.PublishLayerAsync(
            new LayerPublication(
                layer,
                asked.Datastore,
                made.SchemaName,
                made.TableName,
                GeometryColumn: null,
                "objectid",
                "objectid",
                LayerDefinition.TableSrid,
                GeometryType: null,
                scope,
                ServiceName: asked.Service,
                Folder: asked.Folder ?? "hosted"),
            asked.Owner,
            stopping).ConfigureAwait(false);

        return (await OverridesAsync(asked.Owner, at.Id, declared, madeColumns, values, landed, stopping)
            .ConfigureAwait(false)) with { Table = made.TableName, LayerId = at.Id };
    }

    /// <summary>
    /// Reads the layer a second time and copies each row into the table as it arrives — ADR-038 condition 1.
    /// </summary>
    /// <remarks>
    /// <para>
    /// <b>A bounded channel between the reader and the copy</b>, so neither outruns the other by more than a few
    /// thousand rows: the reader waits when the copy is behind (<see cref="GeodatabaseReader.StreamAsync(object,
    /// TimeSpan, Func{JsonDocument, ValueTask}, CancellationToken)"/> waits for each line to be taken), and the copy
    /// waits when the reader is. What this process holds for a layer is the channel, not the layer.
    /// </para>
    /// <para>
    /// <b>Either side failing stops the other.</b> A reader that dies completes the channel with its exception, which
    /// the copy meets as its next row and fails on — inside the transaction, so nothing is left. A copy that fails
    /// cancels the reader, which kills the child.
    /// </para>
    /// </remarks>
    private async Task<ImportResult> CopyAgainAsync(
        string archive,
        string layer,
        ImportedDataset schema,
        GeometryOrdinates stored,
        Func<JsonElement, ImportedFeature> read,
        CancellationToken stopping)
    {
        Channel<ImportedFeature> rows = Channel.CreateBounded<ImportedFeature>(
            new BoundedChannelOptions(4096) { SingleReader = true, SingleWriter = true });

        using CancellationTokenSource both = CancellationTokenSource.CreateLinkedTokenSource(stopping);

        Task reading = Task.Run(async () =>
        {
            try
            {
                (JsonDocument? header, JsonDocument? trailer) = await _reader.StreamAsync(
                    new { op = "features", archive, layer },
                    Deadline,
                    line => rows.Writer.WriteAsync(read(line.RootElement), both.Token),
                    both.Token).ConfigureAwait(false);

                header?.Dispose();
                trailer?.Dispose();
                rows.Writer.TryComplete();
            }
            catch (Exception failed)
            {
                rows.Writer.TryComplete(failed);
            }
        }, CancellationToken.None);

        try
        {
            return await _importer
                .ImportAsync(schema, stored, rows.Reader.ReadAllAsync(both.Token), layer, stopping)
                .ConfigureAwait(false);
        }
        catch
        {
            await both.CancelAsync().ConfigureAwait(false);
            throw;
        }
        finally
        {
            await reading.ConfigureAwait(false);
        }
    }

    /// <summary>
    /// An OGR field type name as this server's own field type.
    /// </summary>
    /// <remarks>
    /// <b>The names are GDAL's `OGR_GetFieldTypeName` output, and the fallback is text.</b> A type this
    /// map does not know becomes `Text`, which is what `FieldType.Unknown` already means everywhere
    /// else in this server — *rendered as text* — rather than a refusal. A geodatabase's exotic field
    /// types (raster, blob, XML) do carry values a client can be shown; refusing the whole layer over a
    /// column nobody asked about would be the wrong trade.
    /// </remarks>
    private static FieldType FieldTypeOf(string? ogr) => ogr switch
    {
        "Integer" => FieldType.Integer,
        "Integer64" => FieldType.BigInteger,
        "Real" => FieldType.Double,
        "Date" or "Time" or "DateTime" => FieldType.Date,
        "Binary" => FieldType.Binary,

        // Includes "String", "IntegerList", "RealList", "StringList" and anything new: a list has no
        // column type here and its text form is what a client can read.
        _ => FieldType.Text,
    };

    /// <summary>
    /// A WKB geometry type name as this server's own geometry kind, or null when it stores none.
    /// </summary>
    /// <remarks>
    /// <b>The ordinate suffix is removed here and read by <see cref="OrdinatesOf"/></b> — `25D` and `Z` for an
    /// elevation, `M`, `ZM`. An empty layer declared `wkbMultiPolygon25D` becomes a `MultiPolygonZ` column
    /// (ADR-080), which is the answer the non-empty path reaches from its features.
    ///
    /// <b>`wkbNone` and anything unrecognised are null</b> — an attachment table, or a curve type
    /// ADR-005 §3.3c refuses. Null is a refusal with a sentence, not a guess.
    /// </remarks>
    private static GeometryKind? GeometryKindOf(string? wkb) =>
        Bare(wkb) switch
        {
            "wkbPoint" => GeometryKind.Point,
            "wkbMultiPoint" => GeometryKind.MultiPoint,
            "wkbLineString" => GeometryKind.LineString,
            "wkbMultiLineString" => GeometryKind.MultiLineString,
            "wkbPolygon" => GeometryKind.Polygon,
            "wkbMultiPolygon" => GeometryKind.MultiPolygon,
            _ => null,
        };

    /// <summary>An OGR geometry type name without its ordinate suffix — `wkbPoint25D`, `wkbPointZM` → `wkbPoint`.</summary>
    private static string Bare(string? wkb)
    {
        string name = (wkb ?? string.Empty).Replace("25D", string.Empty, StringComparison.Ordinal);

        return name.EndsWith("ZM", StringComparison.Ordinal) ? name[..^2]
            : name.EndsWith('Z') || name.EndsWith('M') ? name[..^1]
            : name;
    }

    /// <summary>What an OGR geometry type name declares beyond x and y — ADR-080.</summary>
    private static GeometryOrdinates OrdinatesOf(string? wkb)
    {
        string name = wkb ?? string.Empty;

        return name.EndsWith("ZM", StringComparison.Ordinal) ? GeometryOrdinates.Z | GeometryOrdinates.M
            : name.EndsWith("25D", StringComparison.Ordinal) || name.EndsWith('Z') ? GeometryOrdinates.Z
            : name.EndsWith('M') ? GeometryOrdinates.M
            : GeometryOrdinates.None;
    }

    /// <summary>Waits for work, for as long as this worker's patience has grown to.</summary>
    /// <remarks>
    /// <b>Woken rather than only timed out.</b> A job enqueued in this process releases the
    /// signal at once, so the backoff below never delays work this node was asked to do. D-110.
    /// </remarks>
    private async Task Wait(JobKind kind, CancellationToken stopping)
    {
        bool woken = await _signal.WaitAsync(kind, _waiting, stopping).ConfigureAwait(false);

        // <b>Doubling, and reset by anything that arrives.</b> Growing on a wake as well would
        // punish a server that is being used.
        _waiting = woken
            ? Idle
            : TimeSpan.FromTicks(Math.Min(_waiting.Ticks * 2, Patience.Ticks));
    }

    /// <summary>Back to the short wait, because there was work.</summary>
    private void Busy() => _waiting = Idle;

    /// <summary>What the endpoint put in the job, read back here.</summary>
    /// <remarks>
    /// <b>The archive is an id, not a path.</b> `ImportScratch` names the file after it, so the path is
    /// computed rather than carried — and a job's detail is returned to its owner verbatim, which is not
    /// somewhere this server's directory layout belongs.
    /// </remarks>
    private sealed record Request(
        Guid Archive,
        Guid Owner,
        Guid Datastore,
        string Service,
        string? Folder,
        string? Sharing,
        List<string>? Layers);
}
