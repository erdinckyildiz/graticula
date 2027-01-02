using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text.Json.Nodes;
using System.Threading;
using System.Threading.Tasks;
using Graticula.Catalog;
using Graticula.Features;
using Graticula.Platform.Catalog;
using Microsoft.Extensions.Logging;

namespace Graticula.Host.Notifications;

/// <summary>
/// Turns what happened into notifications — ADR-400 §5.3. <b>Never fails the act that it tells of</b>: that has already happened, and a
/// notification that cannot be kept is logged.
/// </summary>
internal sealed partial class Notifier(NotificationStore store, ILogger<Notifier> log)
{
    private async Task TryAsync(string kind, Func<Task> tell)
    {
        try
        {
            await tell().ConfigureAwait(false);
        }
#pragma warning disable CA1031 // What happened stands whether or not anybody is told of it.
        catch (Exception failed) when (failed is not OperationCanceledException)
#pragma warning restore CA1031
        {
            Log.NotTold(log, kind, failed.Message);
        }
    }

    private static (string[] Names, Guid[] Groups) Split(IEnumerable<string> keys)
    {
        string[] all = [.. keys];
        return (
            [.. all.Where(k => k.StartsWith("m:", StringComparison.Ordinal)).Select(k => k[2..])],
            [.. all.Where(k => k.StartsWith("g:", StringComparison.Ordinal)).Select(k => Guid.TryParse(k[2..], out Guid g) ? g : Guid.Empty).Where(g => g != Guid.Empty)]);
    }

    /// <summary>
    /// A job moved: whoever a step waits on by name or by group is told, and those whom it no longer waits on have nothing left to read.
    /// A step that anybody may do tells nobody, since it would tell everybody.
    /// </summary>
    public Task JobMovedAsync(WorkflowJob job, WorkflowJobState? before, WorkflowJobState now, string? by, CancellationToken cancellation) =>
        TryAsync(NotificationKinds.Task, async () =>
        {
            WorkflowTemplate template = WorkflowDefinition.Snapshot(job.Template);
            Guid item = Guid.Parse(job.Item);
            string link = $"/studio/workflow.html?id={job.Item}#job={now.Number}", title = now.Title;

            foreach (string state in (string[])["active", "failed"])
            {
                string kind = state == "active" ? NotificationKinds.Task : NotificationKinds.Failed;

                foreach (string step in now.At.Concat(before?.At ?? []).Select(a => a.Step).Distinct())
                {
                    string subject = $"{job.Id:N}:{step}";
                    string[] was = Waiting(template, before, step, state), waits = Waiting(template, now, step, state);

                    if (waits.Length > 0 && waits.Except(was).Any())
                    {
                        (string[] names, Guid[] groups) = Split(waits.Except(was));
                        await store.TellNamedAsync(item, names, groups, kind, subject,
                            new JsonObject { ["step"] = template.Step(step)?.Name ?? step, ["job"] = $"#{now.Number} {title}" }, link, by, cancellation).ConfigureAwait(false);
                    }

                    if (was.Except(waits).Any())
                    {
                        (string[] names, Guid[] groups) = Split(waits);
                        await store.OverAsync(kind, subject, names, groups, cancellation).ConfigureAwait(false);
                    }
                }
            }
        });

    /// <summary>Whom one step waits on: the engine's own rule, asked about a job that is at that step alone.</summary>
    private static string[] Waiting(WorkflowTemplate template, WorkflowJobState? job, string step, string state) => job is null ? [] :
        [.. WorkflowEngine.WaitsOn(template, job with { At = job.At.RemoveAll(a => a.Step != step || a.State != state) }).Where(k => k.Length > 2)];

    /// <summary>A layer was edited: whoever follows its service is told how many records are new. Nobody is told of their own.</summary>
    public async Task EditedAsync(PublishedLayer layer, EditOutcome outcome, CancellationToken cancellation)
    {
        await TryAsync(NotificationKinds.Task, () => TasksAsync(layer, outcome, cancellation)).ConfigureAwait(false);
        await TryAsync(NotificationKinds.Records, async () =>
        {
            int added = outcome.RolledBack ? 0 : outcome.Adds.Count(a => a.Succeeded);

            // A record that arrives through a view, as a form's answers do, is the source's too.
            foreach (Guid service in new[] { layer.ServiceId, layer.ViewOf }.OfType<Guid>().Distinct())
            {
                if (added > 0 && await store.FollowedAsync(service, cancellation).ConfigureAwait(false))
                {
                    await store.TellFollowersAsync(service, owner: false, NotificationKinds.Records, service.ToString("N"), [],
                        $"/studio/item/{service:N}", added, Graticula.Providers.PostGis.ReaderSession.Name, cancellation).ConfigureAwait(false);
                }
            }
        }).ConfigureAwait(false);
    }

    private static readonly AsyncLocal<bool> Gathered = new();

    /// <summary>Until this is disposed, whoever an edit here gives tasks to is not told of each: whoever edits tells them of all at once.</summary>
    public static IDisposable Together()
    {
        Gathered.Value = true;
        return new Apart();
    }

    private sealed class Apart : IDisposable
    {
        public void Dispose() => Gathered.Value = false;
    }

    /// <summary>Many tasks of one layer were given to somebody at once: one notice for all of them (ADR-403 §5.6).</summary>
    public Task ManyAsync(Guid service, string who, string subject, int many, string of, string link, CancellationToken cancellation) =>
        TryAsync(NotificationKinds.Task, async () =>
        {
            // The notice of the run before says nothing of these.
            await store.OverAsync(NotificationKinds.Task, [subject], cancellation).ConfigureAwait(false);
            await store.AssignedAsync(service, who, subject, new JsonObject { ["many"] = many, ["job"] = of }, link,
                Graticula.Providers.PostGis.ReaderSession.Name, cancellation).ConfigureAwait(false);
        });

    /// <summary>Reads a layer's rows; set at start, since what reads them is what tells of their edits.</summary>
    public Func<PublishedLayer, IFeatureSource>? Rows { get; set; }

    /// <summary>The most tasks of one edit whose assignees are told: an office assigns a day's work at once, and an import is not an assignment.</summary>
    private const int MostTasks = 200;

    /// <summary>
    /// The tasks of a map that an edit reached — ADR-401 §5.7: whoever a task is now assigned to is told once, and whoever it no longer
    /// waits on has nothing left to read. Asked of the rows as they are after the edit, since an edit names only what it changed.
    /// </summary>
    private async Task TasksAsync(PublishedLayer layer, EditOutcome outcome, CancellationToken cancellation)
    {
        if (outcome.RolledBack || Rows is not { } rows)
        {
            return;
        }

        IFeatureSource source = rows(layer);
        LayerDescription description = FieldOverrides.Apply(await source.DescribeAsync(cancellation).ConfigureAwait(false), layer.FieldOverrides);
        string? Column(string name) => description.Fields.Select(f => f.Name).FirstOrDefault(f => f.Equals(name, StringComparison.OrdinalIgnoreCase));

        if (Column(FieldMapsTasks.AssigneeField) is not { } assignee || Column(FieldMapsTasks.StatusField) is not { } status)
        {
            return;
        }

        string Subject(long row) => $"{layer.ViewOf ?? layer.ServiceId:N}:{layer.Definition.Name}:{row}";
        string[] removed = [.. outcome.Deletes.Where(d => d.Succeeded).Select(d => Subject(d.Identity))];

        if (removed.Length > 0)
        {
            await store.OverAsync(NotificationKinds.Task, removed, cancellation).ConfigureAwait(false);
        }

        long[] touched = [.. outcome.Adds.Concat(outcome.Updates).Where(e => e.Succeeded && e.Identity >= 0).Select(e => e.Identity).Distinct()];

        if (touched.Length is 0 or > MostTasks)
        {
            return;
        }

        string? words = Column(FieldMapsTasks.DescriptionField), type = Column(FieldMapsTasks.TypeField);
        FieldDomain? types = description.Fields.Where(f => f.Name == type).Select(f => f.Domain).FirstOrDefault();

        await foreach (Feature row in source.ReadAsync(
            new FeatureQuery(touched.Length, fields: [.. new[] { assignee, status, words, type }.OfType<string>()], includeGeometry: false, identities: touched), cancellation).ConfigureAwait(false))
        {
            long id = long.Parse(row.Id, CultureInfo.InvariantCulture);
            string? who = row[assignee] as string;

            if (string.IsNullOrWhiteSpace(who) || Code(row[status]) == 3)
            {
                await store.OverAsync(NotificationKinds.Task, [Subject(id)], cancellation).ConfigureAwait(false);
                continue;
            }

            if (Gathered.Value)
            {
                continue;
            }

            string? said = words is null ? null : (row[words] as string)?.Trim();
            string step = said is { Length: > 0 } ? said.Length > 120 ? said[..119] + "…" : said
                : type is not null && Code(row[type]) is { } code && types?.NameOf(DomainValue.Of(code)) is { Length: > 0 } named ? named : $"#{id}";
            await store.AssignedAsync(layer.ServiceId, who, Subject(id), new JsonObject { ["step"] = step, ["job"] = layer.DisplayName },
                $"/studio/item/{layer.ServiceId:N}#task={layer.LayerIndex}:{id}", Graticula.Providers.PostGis.ReaderSession.Name, cancellation).ConfigureAwait(false);
        }
    }

    private static decimal? Code(object? value) => value switch
    {
        null or DBNull => null,
        IConvertible number when value is not string => number.ToDecimal(CultureInfo.InvariantCulture),
        string text when decimal.TryParse(text, NumberStyles.Integer, CultureInfo.InvariantCulture, out decimal n) => n,
        _ => null,
    };

    /// <summary>A stream raised an alert: whoever follows the stream is told.</summary>
    public Task AlertAsync(Guid stream, string alert, string track, CancellationToken cancellation) =>
        TryAsync(NotificationKinds.Alert, () => store.TellFollowersAsync(stream, owner: false, NotificationKinds.Alert, $"{stream:N}:{alert}",
            new JsonObject { ["alert"] = alert, ["track"] = track }, $"/studio/stream.html?id={stream:N}", 1, null, cancellation));

    /// <summary>Somebody commented on an item: its owner and whoever follows it are told.</summary>
    public Task CommentedAsync(Guid item, string who, CancellationToken cancellation) =>
        TryAsync(NotificationKinds.Comment, () => store.TellFollowersAsync(item, owner: true, NotificationKinds.Comment, item.ToString("N"),
            new JsonObject { ["who"] = who }, $"/studio/item/{item:N}", 1, who, cancellation));

    private static partial class Log
    {
        [LoggerMessage(EventId = 2631, Level = LogLevel.Warning, Message = "Members could not be told of a {Kind}: {Reason}")]
        public static partial void NotTold(ILogger logger, string kind, string reason);
    }
}
