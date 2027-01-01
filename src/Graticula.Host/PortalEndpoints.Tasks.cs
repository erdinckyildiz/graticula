using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Threading;
using System.Threading.Tasks;
using Graticula.Host.Notebooks;
using Graticula.Platform.Admin;
using Graticula.Platform.Catalog;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.DependencyInjection;

namespace Graticula.Host;

/// <summary>
/// The portal's scheduled tasks, <c>community/users/{username}/tasks</c> — ADR-385 §5.6: a notebook run on a schedule.
/// </summary>
/// <remarks>
/// <b>A task runs with what its member may do</b>, so only that member makes one or changes what it runs. An administrator sees it,
/// turns it off and removes it.
/// </remarks>
internal static partial class PortalEndpoints
{
    /// <summary>The one kind of task there is here.</summary>
    private const string ExecuteNotebook = "ExecuteNotebook";

    /// <summary>The shortest time between two runs of a task.</summary>
    private static readonly TimeSpan BetweenRuns = TimeSpan.FromMinutes(15);

    private const int TasksPerMember = 50;

    private static void MapTasks(WebApplication app)
    {
        string root = $"{Path}/community/users/{{username}}";
        Discoverable(app, $"{root}/tasks", ListTasksAsync).Governed(SharingGovernedExtensions.ByOwnership);
        Discoverable(app, $"{root}/tasks/{{taskId}}", OneTaskAsync).Governed(SharingGovernedExtensions.ByOwnership);
        Discoverable(app, $"{root}/tasks/{{taskId}}/runs", TaskRunsAsync).Governed(SharingGovernedExtensions.ByOwnership);
        app.MapPost($"{root}/createTask", (HttpContext c, string username, CancellationToken t) => WriteTaskAsync(c, username, null, t))
            .Governed(SharingGovernedExtensions.ByOwnership).DisableAntiforgery();
        app.MapPost($"{root}/tasks/{{taskId}}/update", (HttpContext c, string username, string taskId, CancellationToken t) => WriteTaskAsync(c, username, taskId, t))
            .Governed(SharingGovernedExtensions.ByOwnership).DisableAntiforgery();
        app.MapPost($"{root}/tasks/{{taskId}}/delete", DeleteTaskAsync).Governed(SharingGovernedExtensions.ByOwnership).DisableAntiforgery();
        app.MapPost($"{root}/tasks/{{taskId}}/run", RunTaskNowAsync).Governed(SharingGovernedExtensions.ByOwnership).DisableAntiforgery();
    }

    private static async Task<IResult> ListTasksAsync(HttpContext context, string username, CancellationToken cancellation)
    {
        if (await ActingForAsync(context, username, cancellation).ConfigureAwait(false) is not { } acting)
        {
            return Unknown("User");
        }

        int start = int.TryParse(context.Request.Query["start"], out int s) && s > 0 ? s : 1;
        int num = int.TryParse(context.Request.Query["num"], out int n) ? Math.Clamp(n, 1, 100) : 10;
        string? item = context.Request.Query["item"].ToString() is { Length: > 0 } named ? named : null;
        PortalTask[] all = [.. (await context.RequestServices.GetRequiredService<INotebookStore>().TasksAsync(acting.Owner, cancellation).ConfigureAwait(false))
            .Select(t => t.Task).Where(t => item is null || string.Equals(t.Item, item, StringComparison.OrdinalIgnoreCase))];
        object[] page = [.. all.Skip(start - 1).Take(num).Select(Say)];

        return Results.Ok(new { total = all.Length, start, num = page.Length, nextStart = start - 1 + page.Length < all.Length ? start + page.Length : -1, tasks = page });
    }

    /// <summary>The task a path names, when it is that member's and the caller may see it.</summary>
    private static async Task<(PortalTask? Task, bool Own)> TaskOfAsync(HttpContext context, string username, string id, CancellationToken cancellation) =>
        await ActingForAsync(context, username, cancellation).ConfigureAwait(false) is { } acting && Guid.TryParse(id, out Guid named)
            && await context.RequestServices.GetRequiredService<INotebookStore>().TaskAsync(named, cancellation).ConfigureAwait(false) is { } task
            && task.Owner == acting.Owner
            ? (task, acting.Caller.Principal.Id == acting.Owner)
            : (null, false);

    private static async Task<IResult> OneTaskAsync(HttpContext context, string username, string taskId, CancellationToken cancellation) =>
        (await TaskOfAsync(context, username, taskId, cancellation).ConfigureAwait(false)).Task is { } task ? Results.Ok(Say(task)) : Unknown("Task");

    private static async Task<IResult> TaskRunsAsync(HttpContext context, string username, string taskId, CancellationToken cancellation)
    {
        if ((await TaskOfAsync(context, username, taskId, cancellation).ConfigureAwait(false)).Task is not { } task)
        {
            return Unknown("Task");
        }

        IReadOnlyList<NotebookSession> runs = await context.RequestServices.GetRequiredService<INotebookStore>()
            .RunsAsync(null, task.Id, 100, cancellation).ConfigureAwait(false);

        return Results.Ok(new
        {
            total = runs.Count, start = 1, num = runs.Count, nextStart = -1,
            runs = runs.Select(r => new
            {
                runId = r.Id.ToString("N"), taskId = task.Id.ToString("N"), itemId = r.Item,
                status = r.State == "starting" ? "pending" : r.State == "ready" ? "executing" : r.Failed ? "failed" : "completed",
                created = r.Created.ToUnixTimeMilliseconds(), startTime = r.Created.ToUnixTimeMilliseconds(),
                endTime = r.Ended?.ToUnixTimeMilliseconds(), result = r.Why is null ? null : new { message = r.Why },
            }),
        });
    }

    private static object Say(PortalTask task)
    {
        string[] cron = task.Cron.Split(' ');
        DateTimeOffset now = DateTimeOffset.UtcNow;

        return new
        {
            id = task.Id.ToString("N"), title = task.Title, userId = task.Owner.ToString("N"), username = task.OwnerName, itemId = task.Item, type = task.Type,
            parameters = JsonNode.Parse(task.Parameters),
            cronSchedule = new { minute = cron[1], hour = cron[2], dayOfMonth = cron[3], month = cron[4], dayOfWeek = cron[5] },
            maxOccurrences = task.Most, occurrences = task.Times, taskState = task.Active ? "active" : "paused",
            created = task.Created.ToUnixTimeMilliseconds(), modified = task.Changed.ToUnixTimeMilliseconds(), lastRun = task.LastRun?.ToUnixTimeMilliseconds(),
            nextRun = task.Active && QuartzCron.TryParse(task.Cron, out QuartzCron when, out _) ? when.NextAfter(now)?.ToUnixTimeMilliseconds() : null,
        };
    }

    private static async Task<IResult> WriteTaskAsync(HttpContext context, string username, string? taskId, CancellationToken cancellation)
    {
        if (VectorTileExportEndpoints.CrossSiteByCookie(context) is not null)
        {
            return PortalError(403, "Send a token to change your tasks from another site.");
        }

        INotebookStore notebooks = context.RequestServices.GetRequiredService<INotebookStore>();
        PortalTask? before = null;
        bool own = true;

        if (taskId is not null)
        {
            (before, own) = await TaskOfAsync(context, username, taskId, cancellation).ConfigureAwait(false);

            if (before is null)
            {
                return Unknown("Task");
            }
        }
        else if (await ActingForAsync(context, username, cancellation).ConfigureAwait(false) is not { } acting)
        {
            return Unknown("User");
        }
        else if (acting.Caller.Principal.Id != acting.Owner)
        {
            return PortalError(403, "A task runs with what its member may do, so members make their own.");
        }

        IFormCollection form = await context.Request.ReadFormAsync(cancellation).ConfigureAwait(false);
        string? Given(string key) => First(form, context, key) is { Length: > 0 } sent ? sent.Trim() : null;
        string? state = Given("taskState")?.ToUpperInvariant();

        if (state is not (null or "ACTIVE" or "PAUSED" or "INACTIVE"))
        {
            return PortalError(400, "'taskState' is active or paused.");
        }

        if (!own && (state is not ("PAUSED" or "INACTIVE") || form.Keys.Any(k => k is not ("taskState" or "f" or "token"))))
        {
            return PortalError(403, "A task runs with what its member may do, so only they change it. You may pause it or remove it.");
        }

        if (state is not ("PAUSED" or "INACTIVE") && await NotebookEndpoints.MayNotAsync(context, cancellation).ConfigureAwait(false) is { } not)
        {
            return PortalError(403, not);
        }

        if ((Given("type") ?? before?.Type ?? ExecuteNotebook) != ExecuteNotebook)
        {
            return PortalError(400, $"The one type of task here is {ExecuteNotebook}.");
        }

        string? item = before?.Item ?? Given("item") ?? Given("itemId");

        if (item is null || await ReadableDocumentAsync(context, item, cancellation).ConfigureAwait(false) is not { } notebook || !Documents.IsNotebook(notebook.Kind))
        {
            return own ? PortalError(400, "'item' is the id of a notebook that you may open.") : Unknown("Item");
        }

        string title = Given("title") ?? before?.Title ?? notebook.Title;

        if (title.Length > WebMaps.MaximumTitleLength)
        {
            return PortalError(400, $"A title is at most {WebMaps.MaximumTitleLength} characters.");
        }

        (string? cron, string? badCron) = CronOf(Given, before?.Cron);

        if (cron is null)
        {
            return PortalError(400, badCron!);
        }

        string parameters = before?.Parameters ?? "{}";

        if (Given("parameters") is { } sentParameters)
        {
            JsonObject? read = null;

            try
            {
                read = sentParameters.Length <= 65536 ? JsonNode.Parse(sentParameters) as JsonObject : null;
            }
            catch (JsonException)
            {
            }

            if (read is null)
            {
                return PortalError(400, "'parameters' is a JSON object of at most 64 KB: {\"notebookParameters\": {…}, \"saveInstances\": true}.");
            }

            if (read["notebookParameters"] is { } values
                && (values is not JsonObject named ? "'notebookParameters' is a JSON object of names and values." : NotebookDocument.ParametersRefusal(named)) is { } badValues)
            {
                return PortalError(400, badValues);
            }

            parameters = read.ToJsonString();
        }

        int? most = before?.Most;

        if (First(form, context, "maxOccurrences") is { } sentMost && (form.ContainsKey("maxOccurrences") || context.Request.Query.ContainsKey("maxOccurrences")))
        {
            if (sentMost.Trim().Length == 0)
            {
                most = null;
            }
            else if (!int.TryParse(sentMost, NumberStyles.None, CultureInfo.InvariantCulture, out int counted) || counted < 1)
            {
                return PortalError(400, "'maxOccurrences' is a whole number from 1, or empty for no end.");
            }
            else
            {
                most = counted;
            }
        }

        bool active = state is null ? before?.Active ?? true : state == "ACTIVE";

        if (active && most is { } ends && before is not null && before.Times >= ends)
        {
            return PortalError(400, $"The task has run {before.Times} times, which is as many as it may. Raise 'maxOccurrences' to turn it on again.");
        }

        if (before is null && (await notebooks.TasksAsync(context.Features.Get<RequestPrincipal>()!.Principal.Id, cancellation).ConfigureAwait(false)).Count >= TasksPerMember)
        {
            return PortalError(400, $"A member has at most {TasksPerMember} tasks. Remove one first.");
        }

        RequestPrincipal caller = context.Features.Get<RequestPrincipal>()!;
        DateTimeOffset now = DateTimeOffset.UtcNow;
        PortalTask task = new(before?.Id ?? Guid.NewGuid(), before?.Owner ?? caller.Principal.Id, before?.OwnerName ?? caller.Principal.Name, title, ExecuteNotebook,
            notebook.Id, cron, parameters, most, before?.Times ?? 0, active, own ? TileFaces.Origin(context) : before!.Origin, before?.Created ?? now, now, before?.LastRun);
        await notebooks.WriteTaskAsync(task, cancellation).ConfigureAwait(false);
        await AdminEndpoints.AuditAsync(context, context.RequestServices.GetRequiredService<IAuditLog>(), before is null ? "notebook.schedule" : "notebook.reschedule",
            notebook.Id, AdminEndpoints.Detail(new { task = task.Id, title, cron, active }), succeeded: true, cancellation).ConfigureAwait(false);

        return Results.Ok(new { success = true, taskId = task.Id.ToString("N"), task = Say(task) });
    }

    /// <summary>The Quartz expression of a task's five fields, those not sent as they were; or why it is not one.</summary>
    internal static (string? Cron, string? Why) CronOf(Func<string, string?> given, string? before)
    {
        // ArcGIS sends the fields one by one, and its Python library also as one JSON object.
        JsonObject? together = null;

        if (given("cronSchedule") is { } sent)
        {
            try
            {
                together = JsonNode.Parse(sent) as JsonObject;
            }
            catch (JsonException)
            {
                return (null, "'cronSchedule' is a JSON object: {\"minute\": \"0\", \"hour\": \"2\", \"dayOfMonth\": \"*\", \"month\": \"*\", \"dayOfWeek\": \"?\"}.");
            }
        }

        string[] was = before?.Split(' ') ?? [];
        string? Field(string name, int at) => (given(name) ?? together?[name]?.ToString() ?? (was.Length == 6 ? was[at] : null))?.Replace(" ", string.Empty, StringComparison.Ordinal);
        string? minute = Field("minute", 1), hour = Field("hour", 2);

        if (minute is not { Length: > 0 } || hour is not { Length: > 0 })
        {
            return (null, "A schedule needs at least its 'minute' and its 'hour', in UTC; 'dayOfMonth', 'month' and 'dayOfWeek' say on which days.");
        }

        string days = Field("dayOfMonth", 3) is { Length: > 0 } d ? d : "*", month = Field("month", 4) is { Length: > 0 } m ? m : "*",
            week = Field("dayOfWeek", 5) is { Length: > 0 } w ? w : "?";

        // Quartz asks that one of the two say nothing; a portal client sends * for both when it means every day.
        if (week is "*" or "?")
        {
            (days, week) = (days == "?" ? "*" : days, "?");
        }
        else if (days == "*")
        {
            days = "?";
        }

        string cron = $"0 {minute} {hour} {days} {month} {week}";

        if (!QuartzCron.TryParse(cron, out QuartzCron when, out string? why))
        {
            return (null, why);
        }

        DateTimeOffset? last = when.NextAfter(DateTimeOffset.UtcNow);

        if (last is null)
        {
            return (null, "There is no time to come at which this schedule runs.");
        }

        for (int i = 0; i < 200 && when.NextAfter(last.Value) is { } next; i++, last = next)
        {
            if (next - last < BetweenRuns)
            {
                return (null, $"A task runs at most every {BetweenRuns.TotalMinutes:0} minutes.");
            }
        }

        return (cron, null);
    }

    private static async Task<IResult> DeleteTaskAsync(HttpContext context, string username, string taskId, CancellationToken cancellation)
    {
        if (VectorTileExportEndpoints.CrossSiteByCookie(context) is not null)
        {
            return PortalError(403, "Send a token to change your tasks from another site.");
        }

        if ((await TaskOfAsync(context, username, taskId, cancellation).ConfigureAwait(false)).Task is not { } task)
        {
            return Unknown("Task");
        }

        await context.RequestServices.GetRequiredService<INotebookStore>().DeleteTaskAsync(task.Id, cancellation).ConfigureAwait(false);
        await AdminEndpoints.AuditAsync(context, context.RequestServices.GetRequiredService<IAuditLog>(), "notebook.unschedule", task.Item,
            AdminEndpoints.Detail(new { task = task.Id, title = task.Title }), succeeded: true, cancellation).ConfigureAwait(false);
        return Results.Ok(new { success = true, taskId = task.Id.ToString("N") });
    }

    /// <summary>Runs a task now, beside its schedule: this server's own, for seeing that it works.</summary>
    private static async Task<IResult> RunTaskNowAsync(HttpContext context, string username, string taskId, CancellationToken cancellation)
    {
        if (VectorTileExportEndpoints.CrossSiteByCookie(context) is not null)
        {
            return PortalError(403, "Send a token to change your tasks from another site.");
        }

        (PortalTask? task, bool own) = await TaskOfAsync(context, username, taskId, cancellation).ConfigureAwait(false);

        if (task is null)
        {
            return Unknown("Task");
        }

        if (!own)
        {
            return PortalError(403, "A task runs with what its member may do, so only they run it.");
        }

        if (await NotebookEndpoints.MayNotAsync(context, cancellation).ConfigureAwait(false) is { } not)
        {
            return PortalError(403, not);
        }

        if ((await context.RequestServices.GetRequiredService<INotebookStore>().RunsAsync(null, task.Id, 1, cancellation).ConfigureAwait(false)).Any(r => r.State != "ended"))
        {
            return PortalError(409, "The task is running already.");
        }

        NotebookSession run = await NotebookRunner.StartTaskAsync(context.RequestServices, task, cancellation).ConfigureAwait(false);
        return Results.Ok(new { success = true, runId = run.Id.ToString("N") });
    }
}
