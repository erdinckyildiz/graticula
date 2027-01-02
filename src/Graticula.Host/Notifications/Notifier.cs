using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json.Nodes;
using System.Threading;
using System.Threading.Tasks;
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
    public Task EditedAsync(PublishedLayer layer, EditOutcome outcome, CancellationToken cancellation) =>
        TryAsync(NotificationKinds.Records, async () =>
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
        });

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
