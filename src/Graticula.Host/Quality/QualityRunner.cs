using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.Linq;
using System.Text;
using System.Text.Json.Nodes;
using System.Threading;
using System.Threading.Tasks;
using Graticula.Features;
using Graticula.Geometries;
using Graticula.Host.Notifications;
using Graticula.Host.Runs;
using Graticula.Platform.Catalog;
using Graticula.Platform.Identity;
using Graticula.Platform.Tenancy;
using Graticula.Providers.PostGis;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;

namespace Graticula.Host.Quality;

/// <summary>Runs data quality checks, those asked for and those whose time has come — ADR-403 §5.5.</summary>
internal sealed partial class QualityRunner(QualityStore store, IServiceProvider services, ILogger<QualityRunner> log, SiteSingletons? site = null)
    : ItemRunner(store, services, SiteSingletons.Quality, site)
{
    [LoggerMessage(EventId = 2634, Level = LogLevel.Warning, Message = "Data quality checks could not be looked for: {Reason}")]
    protected override partial void LookFailed(string reason);

    [LoggerMessage(EventId = 2635, Level = LogLevel.Warning, Message = "The data quality check {Item} failed unexpectedly.")]
    protected override partial void RunFailed(string item, Exception failure);

    /// <inheritdoc/>
    protected override string Unexpected => "The server failed at this check. Its log says more.";

    /// <inheritdoc/>
    protected override RunSchedule? ScheduleOf(string content) => QualityDefinition.Read(content).Check?.Schedule;

    /// <inheritdoc/>
    protected override async Task WorkAsync(IServiceProvider scope, ItemRun run, RunResults results, CancellationToken cancellation)
    {
        byte[] content = await ContentAsync(run.Item, cancellation).ConfigureAwait(false) ?? throw new QualityException("The check has no content.");
        (QualityDefinition? check, string? unread) = QualityDefinition.Read(Encoding.UTF8.GetString(content));

        if (check is null)
        {
            throw new QualityException(unread!);
        }

        string author = (await store.AuthorAsync(run.Item, QualityDesk.Hash(content), cancellation).ConfigureAwait(false))?.Name
            ?? throw new QualityException("It is not known with whose rights to run this check. Open it and save it.");
        RequestPrincipal who = await ActorAsync(scope, author, "'{0}' saved this check and may no longer sign in. Somebody else has to save it.", cancellation).ConfigureAwait(false);

        using IDisposable reader = ReaderSession.Enter(who.QualifiedName);
        QualityLook look = new(scope, who);
        QualityFindings? findings = check.Findings is { } kept ? await QualityFindings.OpenAsync(scope, look, who, kept, cancellation).ConfigureAwait(false) : null;

        if (check.Rules.Count == 0)
        {
            throw new QualityException("The check has no rules yet.");
        }

        JsonObject[] said = [.. check.Rules.Select(r => new JsonObject { ["id"] = r.Id, ["name"] = r.Name, ["state"] = "waiting" })];
        Array.ForEach(said, results.Add);
        Dictionary<string, int> given = new(StringComparer.Ordinal);

        for (int i = 0; i < check.Rules.Count; i++)
        {
            QualityRule rule = check.Rules[i];
            JsonObject mine = said[i];
            Stopwatch clock = Stopwatch.StartNew();
            results.Set(mine, r => r["state"] = "running");

            try
            {
                QualityLooked looked = await look.LookAsync(rule, QualityLook.MostFaults, cancellation).ConfigureAwait(false);
                QualityKept? kept_ = findings is null ? null : await findings.KeepAsync(rule, looked, check, given, cancellation).ConfigureAwait(false);
                results.Set(mine, r =>
                {
                    r["state"] = "done";
                    r["checked"] = looked.Checked;
                    r["found"] = looked.Faults.Count;
                    r["more"] = looked.More ? true : null;

                    if (kept_ is { } k)
                    {
                        r["new"] = k.New;
                        r["back"] = k.Back;
                        r["gone"] = k.Gone;
                        r["accepted"] = k.Accepted;
                        r["why"] = k.Problem;
                    }
                });
            }
            catch (QualityException wrong)
            {
                results.Set(mine, r => (r["state"], r["why"]) = ("failed", wrong.Message));
            }
            catch (Exception failed) when (failed is not OperationCanceledException)
            {
                RunFailed(run.Item, failed);
                results.Set(mine, r => (r["state"], r["why"]) = ("failed", "The server failed at this rule. Its log says more."));
            }

            results.Set(mine, r => r["ms"] = clock.ElapsedMilliseconds);
        }

        if (findings is not null)
        {
            await findings.WithdrawAsync([.. check.Rules.Select(r => r.Id)], cancellation).ConfigureAwait(false);

            if (given.Count > 0 && Guid.TryParse(run.Item, out Guid item))
            {
                Document? document = await scope.GetRequiredService<IDocumentStore>().FindAsync(run.Item, cancellation).ConfigureAwait(false);

                foreach ((string member, int count) in given.Where(g => g.Value > QualityFindings.ToldOneByOne))
                {
                    await scope.GetRequiredService<Notifier>().ManyAsync(findings.Service, member, $"quality:{item:N}", count, document?.Title ?? string.Empty,
                        $"/studio/quality.html?id={item:N}", cancellation).ConfigureAwait(false);
                }
            }
        }
    }
}

/// <summary>What became of a rule's findings.</summary>
internal sealed record QualityKept(int New, int Back, int Gone, int Accepted, string? Problem);

/// <summary>The layer a check's findings are kept in, and what a run changes in it — ADR-403 §5.1, §5.5.</summary>
internal sealed class QualityFindings
{
    /// <summary>Up to so many findings given at once, each is told by itself.</summary>
    public const int ToldOneByOne = 20;
    private const int Batch = 200;

    /// <summary>The columns of the findings themselves, beside a task's.</summary>
    public static readonly string[] Own = ["finding_key", "rule_id", "rule_name", "source_layer", "feature_id", "other_id", "found_value", "outcome", "found_at", "closed_at", "reopened"];

    private readonly PublishedLayer _layer;
    private readonly LayerDescription _described;
    private readonly IFeatureWriter _writer;
    private readonly string _editor;
    private readonly Dictionary<string, string> _names;
    private readonly Dictionary<string, Dictionary<string, Row>> _rows = new(StringComparer.Ordinal);

    private sealed record Row(long Id, int Status, string? Outcome, string? Value, int Reopened, string? Assignee);

    private QualityFindings(PublishedLayer layer, LayerDescription described, IFeatureWriter writer, string editor, Dictionary<string, string> names) =>
        (_layer, _described, _writer, _editor, _names) = (layer, described, writer, editor, names);

    /// <summary>The service the findings are in.</summary>
    public Guid Service => _layer.ServiceId;

    /// <summary>The findings as they are, read once.</summary>
    /// <exception cref="QualityException">The layer is not one that findings are kept in.</exception>
    public static async Task<QualityFindings> OpenAsync(IServiceProvider services, QualityLook look, RequestPrincipal who, QualityLayer named, CancellationToken cancellation)
    {
        PublishedLayer layer = await look.LayerAsync(named, edit: true, cancellation).ConfigureAwait(false);
        (_, LayerDescription described) = await services.GetRequiredService<ServiceContexts>().GetAsync(layer, cancellation).ConfigureAwait(false);
        Dictionary<string, string> names = new(StringComparer.Ordinal);

        foreach (string name in Own.Concat(FieldMapsTasks.Fields.Select(f => f.Name)))
        {
            names[name] = described.Fields.Select(f => f.Name).FirstOrDefault(f => f.Equals(name, StringComparison.OrdinalIgnoreCase))
                ?? throw new QualityException($"'{named}' is not a layer that findings are kept in: it has no field '{name}'. Set up the findings again.");
        }

        QualityFindings findings = new(layer, described,
            services.GetRequiredService<LayerConnections>().WriterFor(layer, described.Fields, described.Tracking, described.Subtypes), who.QualifiedName, names);
        string[] read = [.. new[] { "finding_key", "rule_id", "outcome", "found_value", "reopened", FieldMapsTasks.StatusField, FieldMapsTasks.AssigneeField }.Select(n => names[n])];

        await foreach (Feature row in look.RowsAsync(layer, null, read, shapes: false, null, cancellation).ConfigureAwait(false))
        {
            string? Text(string name) => row[names[name]] is string { Length: > 0 } text ? text : null;
            int Number(string name) => row[names[name]] is { } value and not DBNull ? Convert.ToInt32(value, CultureInfo.InvariantCulture) : 0;

            if (Text("rule_id") is { } rule && Text("finding_key") is { } key)
            {
                if (!findings._rows.TryGetValue(rule, out Dictionary<string, Row>? of))
                {
                    findings._rows[rule] = of = new(StringComparer.Ordinal);
                }

                // The ids go up, so the last of two that say the same is the newer.
                of[key] = new Row(long.Parse(row.Id, CultureInfo.InvariantCulture), Number(FieldMapsTasks.StatusField), Text("outcome"), Text("found_value"), Number("reopened"), Text(FieldMapsTasks.AssigneeField));
            }
        }

        return findings;
    }

    /// <summary>Writes what a rule came to: the new ones, those that came back, those that are gone.</summary>
    public async Task<QualityKept> KeepAsync(QualityRule rule, QualityLooked looked, QualityDefinition check, Dictionary<string, int> given, CancellationToken cancellation)
    {
        Dictionary<string, Row> before = _rows.GetValueOrDefault(rule.Id) ?? [];
        DateTime now = DateTime.UtcNow;
        HashSet<string> found = new(StringComparer.Ordinal);
        List<FeatureAdd> adds = [];
        List<FeatureUpdate> updates = [];
        int accepted = 0, back = 0, gone = 0;
        string description = Cut(string.Join("\n", new[] { rule.Name, rule.Help }.OfType<string>()), 4000);
        int type = rule.Against is not null ? 2 : rule.OfShape ? 1 : 0;
        string layer = rule.Layer.ToString();

        foreach (QualityFault fault in looked.Faults)
        {
            string key = $"{rule.Id}:{fault.Feature}:{fault.Other}";

            // A line may be loose at both of its ends.
            for (int n = 2; !found.Add(key); n++)
            {
                key = $"{rule.Id}:{fault.Feature}:{fault.Other}#{n}";
            }

            string? value = fault.Value is { } v ? Cut(v, 500) : null;

            if (!before.TryGetValue(key, out Row? was))
            {
                adds.Add(new FeatureAdd(Columns(
                    ("finding_key", key), ("rule_id", rule.Id), ("rule_name", rule.Name), ("source_layer", layer), ("feature_id", fault.Feature), ("other_id", fault.Other), ("found_value", value),
                    ("outcome", null), ("found_at", now), ("closed_at", null), ("reopened", 0), (FieldMapsTasks.TypeField, type), (FieldMapsTasks.PriorityField, rule.Severity),
                    (FieldMapsTasks.DescriptionField, description), (FieldMapsTasks.AssigneeField, check.Assign), (FieldMapsTasks.StatusField, check.Assign is null ? 0 : 1),
                    (FieldMapsTasks.DueDateField, check.DueDays is { } days ? now.Date.AddDays(days) : null)),
                    fault.Place, looked.Srid));
                continue;
            }

            if (was.Outcome == "accepted")
            {
                accepted++;
            }
            else if (was.Status == 3)
            {
                back++;
                updates.Add(new FeatureUpdate(was.Id, Columns(
                    ("found_value", value), ("outcome", null), ("closed_at", null), ("reopened", was.Reopened + 1), (FieldMapsTasks.StatusField, was.Assignee is null ? 0 : 1)), fault.Place, fault.Place is null ? null : looked.Srid));
            }
            else if (was.Value != value)
            {
                updates.Add(new FeatureUpdate(was.Id, Columns(("found_value", value)), null));
            }
        }

        // What was cut off after so many says nothing about the rest.
        foreach ((string key, Row was) in looked.More ? [] : before.Where(b => !found.Contains(b.Key)))
        {
            if (was.Status != 3)
            {
                gone++;
            }

            if (was.Status != 3 || was.Outcome is null)
            {
                updates.Add(new FeatureUpdate(was.Id, Columns(("outcome", "fixed"), ("closed_at", now), (FieldMapsTasks.StatusField, 3)), null));
            }
        }

        string? problem = null;

        // Many given at once are told in one notice, at the end of the run.
        bool many = check.Assign is not null && adds.Count > ToldOneByOne;

        using (many ? Notifier.Together() : null)
        {
            foreach (FeatureAdd[] some in adds.Chunk(Batch))
            {
                problem ??= await ApplyAsync(new EditBatch(some, [], [], RollbackOnFailure: false, Editor: _editor), cancellation).ConfigureAwait(false);
            }
        }

        foreach (FeatureUpdate[] some in updates.Chunk(Batch))
        {
            problem ??= await ApplyAsync(new EditBatch([], some, [], RollbackOnFailure: false, Editor: _editor), cancellation).ConfigureAwait(false);
        }

        if (many)
        {
            given[check.Assign!] = given.GetValueOrDefault(check.Assign!) + adds.Count;
        }

        return new QualityKept(adds.Count, back, gone, accepted, problem);
    }

    /// <summary>Closes the findings of rules that are no longer in the check.</summary>
    public async Task WithdrawAsync(HashSet<string> rules, CancellationToken cancellation)
    {
        FeatureUpdate[] over = [.. _rows.Where(r => !rules.Contains(r.Key)).SelectMany(r => r.Value.Values).Where(r => r.Status != 3)
            .Select(r => new FeatureUpdate(r.Id, Columns(("outcome", "withdrawn"), ("closed_at", DateTime.UtcNow), (FieldMapsTasks.StatusField, 3)), null))];

        foreach (FeatureUpdate[] some in over.Chunk(Batch))
        {
            await ApplyAsync(new EditBatch([], some, [], RollbackOnFailure: false, Editor: _editor), cancellation).ConfigureAwait(false);
        }
    }

    private async Task<string?> ApplyAsync(EditBatch batch, CancellationToken cancellation)
    {
        EditOutcome outcome = await _writer.ApplyAsync(batch, cancellation).ConfigureAwait(false);
        return outcome.Adds.Concat(outcome.Updates).Where(r => !r.Succeeded).Select(r => $"Some findings could not be written: {r.Error}").FirstOrDefault();
    }

    private Dictionary<string, object?> Columns(params (string Name, object? Value)[] values)
    {
        Dictionary<string, object?> columns = new(StringComparer.Ordinal);

        foreach ((string name, object? value) in values)
        {
            FieldDescription field = _described.Fields.First(f => f.Name == _names[name]);
            columns[field.Name] = value switch
            {
                int number => field.Type switch { FieldType.SmallInteger => (short)number, FieldType.BigInteger => (long)number, FieldType.Double => (double)number, _ => number },
                string text when field.MaxLength is { } most and > 0 => Cut(text, most),
                _ => value,
            };
        }

        return columns;
    }

    private static string Cut(string text, int most) => text.Length <= most ? text : text[..(most - 1)] + "…";
}
