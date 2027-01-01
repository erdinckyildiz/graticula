using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Threading;
using System.Threading.Tasks;
using Graticula.Host.Mcp;
using Graticula.Platform.Catalog;
using Graticula.Platform.Identity;
using Graticula.Platform.Jobs;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;

namespace Graticula.Host.Notebooks;

/// <summary>
/// Holds the processes of notebooks being run — ADR-385 §5.2 and §5.3: a session is a job this server claims; its cells are read
/// from the store, sent to its process one after another, and what the process answers is written back to the store.
/// </summary>
/// <remarks>
/// <b>Nothing about a session is in memory but the process.</b> Every node answers a request about it, and a node that stops
/// takes only the process with it: the session then ends saying so, because what its cells had named cannot be brought back.
/// </remarks>
internal sealed partial class NotebookRunner(
    IJobStore jobs, INotebookStore notebooks, JobSignal signal, NotebookSettings settings, ToolSettings tools, HostSettings host, TimeProvider clock,
    ILogger<NotebookRunner> log, IServiceProvider services, NotebookMachines machines, Remote.NotebookLinks links, MachineRole role = MachineRole.Everything, SiteSingletons? site = null) : BackgroundService
{
    private const int Speaks = 1;
    private static readonly TimeSpan Look = TimeSpan.FromMilliseconds(300);
    private static readonly TimeSpan LookIdle = TimeSpan.FromMilliseconds(1200);
    private static readonly TimeSpan Patience = TimeSpan.FromSeconds(5);

    /// <summary>A machine for notebooks is not woken by the one that was asked, so it looks more often.</summary>
    private static readonly TimeSpan PatienceApart = TimeSpan.FromSeconds(1);
    private static readonly string Who = "graticula/notebooks " + Environment.MachineName + "#" + Environment.ProcessId;

    private readonly LeaseSweep _leases = new();

    [LoggerMessage(EventId = 2540, Level = LogLevel.Warning, Message = "Notebook sessions could not be looked for: {Reason}")]
    private partial void LookFailed(string reason);

    [LoggerMessage(EventId = 2541, Level = LogLevel.Warning, Message = "Notebook session {Session} ended with a failure.")]
    private partial void SessionFailed(Guid session, Exception failure);

    [LoggerMessage(EventId = 2542, Level = LogLevel.Information, Message = "Notebook {Item} opened for {Member}: session {Session}, fence {Fence}.")]
    private partial void Opened(string item, string member, Guid session, string fence);

    /// <inheritdoc/>
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        using SemaphoreSlim places = new(settings.Sessions, settings.Sessions);
        List<Task> running = [];
        Task keeping = KeepAsync(stoppingToken);

        while (!stoppingToken.IsCancellationRequested)
        {
            JobRecord? job = null;
            Remote.NotebookLink? link = null;
            bool here = false;

            try
            {
                SiteNode? node = services.GetService<SiteNode>();

                // Said at once: until its row has it, the site's other machines answer that no machine runs notebooks.
                if (await machines.RefreshAsync(stoppingToken).ConfigureAwait(false) && node is not null)
                {
                    await node.SayAsync(stoppingToken).ConfigureAwait(false);
                }

                // A place is found before a job is taken: on a machine joined to this one, or here where this one runs notebooks itself.
                // A machine under maintenance holds the notebooks it has and takes no other.
                if (node is not { Draining: true })
                {
                    link = links.Hold();
                    here = link is null && await machines.HereAsync(stoppingToken).ConfigureAwait(false) && places.Wait(0, CancellationToken.None);

                    if (link is not null || here)
                    {
                        job = await jobs.ClaimAsync(JobKind.Notebook, Who, Speaks, stoppingToken).ConfigureAwait(false);
                    }
                }

                if (job is null)
                {
                    await _leases.SweepAsync(jobs, log, stoppingToken).ConfigureAwait(false);
                }
            }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
            {
                break;
            }
#pragma warning disable CA1031 // The store may be away for a while; the next look asks again.
            catch (Exception failed)
#pragma warning restore CA1031
            {
                LookFailed(failed.Message);
            }

            if (job is null)
            {
                link?.Release();

                if (here)
                {
                    places.Release();
                }

                await signal.WaitAsync(JobKind.Notebook, role == MachineRole.Notebooks || links.Any ? PatienceApart : Patience, stoppingToken).ConfigureAwait(false);
                continue;
            }

            running.RemoveAll(t => t.IsCompleted);
            running.Add(Task.Run(async () =>
            {
                try
                {
                    using (Graticula.Platform.Tenancy.TenantScope.EnterJob(job.Tenant))
                    {
                        await HoldAsync(job, link, stoppingToken).ConfigureAwait(false);
                    }
                }
                finally
                {
                    if (link is null)
                    {
                        places.Release();
                    }
                    else
                    {
                        link.Release();
                    }

                    // One that waited for this place.
                    signal.Wake(JobKind.Notebook);
                }
            }, CancellationToken.None));
        }

        await Task.WhenAll([.. running, keeping]).ConfigureAwait(false);
    }

    private async Task HoldAsync(JobRecord job, Remote.NotebookLink? link, CancellationToken stopping)
    {
        await using JobLeaseKeeper lease = JobLeaseKeeper.Hold(jobs, job.Id, Who, log, stopping);
        string directory = Path.Combine(host.StatePath, "notebook-sessions", job.Id.ToString("N"));
        string? why = null;
        bool failed = false;

        try
        {
            NotebookSession? session = await notebooks.FindAsync(job.Id, lease.Working).ConfigureAwait(false);

            if (session is null or { State: "ended" })
            {
                await jobs.FinishAsync(job.Id, JobStatus.Done, null, null, CancellationToken.None, Who).ConfigureAwait(false);
                return;
            }

            (why, failed) = session.State == "ready"
                ? ("The server it ran on stopped. Start it again to run its cells.", true)
                : await RunAsync(session, link, directory, lease.Working).ConfigureAwait(false);
        }
        catch (OperationCanceledException)
        {
            // The server is stopping, or the lease was lost: either way the process goes, and with it the session.
            why = "The server it ran on stopped. Start it again to run its cells.";
            failed = true;
        }
#pragma warning disable CA1031 // Whatever went wrong ends this session and no other.
        catch (Exception broken)
#pragma warning restore CA1031
        {
            SessionFailed(job.Id, broken);
            why = broken is InvalidOperationException ? broken.Message : "The notebook could not be run; the server's log has the reason.";
            failed = true;
        }
        finally
        {
            ToolboxEndpoints.TryDelete(directory);
        }

        try
        {
            await notebooks.SkipAsync(job.Id, CancellationToken.None).ConfigureAwait(false);
            await notebooks.StateAsync(job.Id, "ended", why, failed, CancellationToken.None).ConfigureAwait(false);
            await jobs.FinishAsync(job.Id, failed ? JobStatus.Failed : JobStatus.Done, null, failed ? why : null, CancellationToken.None, Who).ConfigureAwait(false);
        }
#pragma warning disable CA1031 // The store is away; the lease runs out and the next claim ends the session.
        catch (Exception unwritten)
#pragma warning restore CA1031
        {
            SessionFailed(job.Id, unwritten);
        }
    }

    /// <summary>One session, from its process's start to its end: why it ended when nobody closed it, and whether a run failed.</summary>
    private async Task<(string? Why, bool Failed)> RunAsync(
        NotebookSession session, Remote.NotebookLink? link, string directory, CancellationToken cancellation)
    {
        ToolSettings given = settings.For(tools, machines.Python);

        if (link is null && (tools.Refusal ?? machines.Offer?.Refusal) is { } cannot)
        {
            return (cannot, true);
        }

        await using AsyncServiceScope scope = services.CreateAsyncScope();

        if (await NotebookDoor.AsAsync(scope.ServiceProvider, session.OwnerName, session.Origin, cancellation).ConfigureAwait(false) is not { } first
            || !first.Principal.Authorization.Allows(Privilege.ContentPublishTools))
        {
            return ($"'{session.OwnerName}' may no longer run Python here.", true);
        }

        if (await scope.ServiceProvider.GetRequiredService<IDocumentStore>().FindAsync(session.Item, cancellation).ConfigureAwait(false) is not { } item
            || !LayerAccess.Evaluate(item.Sharing, item.Owner, first.Principal.Principal, first.Principal.Authorization, item.SharedWith).IsAllowed())
        {
            return ($"The notebook is gone, or '{session.OwnerName}' may no longer open it.", true);
        }

        // What a joined machine was told to allow is its own to say, as its memory is.
        (TimeSpan idle, TimeSpan longest) = link is null
            ? (settings.Idle, settings.Longest)
            : (TimeSpan.FromMinutes(link.Offer.IdleMinutes), TimeSpan.FromMinutes(link.Offer.RunMinutes));
        await using INotebookKernel kernel = link is null
            ? await NotebookKernel.StartAsync(directory, given, settings, cancellation).ConfigureAwait(false)
            : await link.StartAsync(session.Id, cancellation).ConfigureAwait(false);
        JsonObject? ready;

        using (CancellationTokenSource slow = CancellationTokenSource.CreateLinkedTokenSource(cancellation))
        {
            slow.CancelAfter(TimeSpan.FromMinutes(2));

            try
            {
                ready = await NextAsync(kernel, slow.Token).ConfigureAwait(false);
            }
            catch (OperationCanceledException) when (!cancellation.IsCancellationRequested)
            {
                return ("Python did not start within two minutes.", true);
            }
        }

        if (ready?["ev"]?.GetValue<string>() != "ready")
        {
            return (ready?["why"]?.GetValue<string>() ?? kernel.Lost ?? $"Python did not start: {(kernel.Errors.Length > 0 ? kernel.Errors : "it said nothing")}", true);
        }

        string fence = ready["fence"]?.ToJsonString() ?? "none";
        Opened(session.Item, session.OwnerName, session.Id, fence);
        await notebooks.StateAsync(session.Id, "ready", null, false, cancellation).ConfigureAwait(false);

        DateTimeOffset began = clock.GetUtcNow(), last = began;
        int count = 0;

        while (true)
        {
            if (await notebooks.NextAsync(session.Id, count + 1, cancellation).ConfigureAwait(false) is not { } cell)
            {
                if (session.Whole)
                {
                    break;
                }

                if (await notebooks.FindAsync(session.Id, cancellation).ConfigureAwait(false) is null or { State: "ended" })
                {
                    return (null, false);
                }

                if (kernel.Lost is { } lost)
                {
                    return ($"{lost} Start it again to go on.", true);
                }

                if (clock.GetUtcNow() - last > idle)
                {
                    return ($"Nothing was run for {idle.TotalMinutes:0} minutes. Start it again to go on.", false);
                }

                await Task.Delay(clock.GetUtcNow() - last > TimeSpan.FromSeconds(30) ? LookIdle : Look, clock, cancellation).ConfigureAwait(false);
                continue;
            }

            if (cell.Cell.Length == 0)
            {
                await CompleteAsync(kernel, session.Id, cell, cancellation).ConfigureAwait(false);
                continue;
            }

            // The cell of a run's given values is not one of the notebook's: it takes no number, or every one after it would be off.
            count += cell.Cell == NotebookDocument.Given ? 0 : 1;
            (string state, string? gone) = await CellAsync(kernel, session, cell, longest, began, cancellation).ConfigureAwait(false);
            last = clock.GetUtcNow();

            if (gone is not null)
            {
                return (gone, true);
            }

            if (state != "ok")
            {
                // What waits behind a cell that failed was written to follow it, so it is not run.
                await notebooks.SkipAsync(session.Id, cancellation).ConfigureAwait(false);
                await notebooks.StopAsync(session.Id, false, cancellation).ConfigureAwait(false);

                if (session.Whole)
                {
                    await SaveAsync(session, cancellation).ConfigureAwait(false);
                    return (state == "stopped" ? "It was stopped." : "A cell failed, and the ones after it were not run.", true);
                }
            }
        }

        return (await SaveAsync(session, cancellation).ConfigureAwait(false), false);
    }

    private static async Task<JsonObject?> NextAsync(INotebookKernel kernel, CancellationToken cancellation) =>
        await kernel.WaitAsync(cancellation).ConfigureAwait(false) && kernel.TryRead(out JsonObject? said) ? said : null;

    /// <summary>Runs one cell: how it ended, and why the process is gone when it is.</summary>
    private async Task<(string State, string? Gone)> CellAsync(
        INotebookKernel kernel, NotebookSession session, NotebookCell cell, TimeSpan longest, DateTimeOffset began, CancellationToken cancellation)
    {
        await kernel.SendAsync(new JsonObject { ["do"] = "run", ["run"] = cell.Sequence.ToString(System.Globalization.CultureInfo.InvariantCulture), ["code"] = cell.Code, ["count"] = cell.Count, ["name"] = cell.Cell == NotebookDocument.Given ? "of given values" : null }, cancellation)
            .ConfigureAwait(false);

        JsonArray held = [];
        long asked = 0;
        long looked = clock.GetTimestamp(), wrote = looked;
        NotebookDoor? door = null;
        Task<bool>? more = null;

        while (true)
        {
            more ??= kernel.WaitAsync(cancellation).AsTask();
            await Task.WhenAny(more, Task.Delay(Look, clock, cancellation)).ConfigureAwait(false);
            cancellation.ThrowIfCancellationRequested();

            if (more.IsCompleted)
            {
                if (!await more.ConfigureAwait(false))
                {
                    if (kernel.Lost is { } lost)
                    {
                        held.Add(Failure("The notebook's Python is out of reach", lost));
                        await notebooks.AddAsync(session.Id, cell.Sequence, held.ToJsonString(), "error", null, cancellation).ConfigureAwait(false);
                        return ("error", $"{lost} What the cells had named went with it. Start it again to go on.");
                    }

                    // The process ended in the middle of the cell: its memory or its time ran out, or it ended itself.
                    held.Add(Failure("The notebook's Python ended",
                        kernel.Errors.Contains("MemoryError", StringComparison.Ordinal)
                            ? $"The cell needed more memory than the {kernel.MemoryBytes / (1024 * 1024)} MB a notebook is given."
                            : $"Python ended while this cell ran. A notebook is given {kernel.MemoryBytes / (1024 * 1024)} MB of memory and {kernel.CpuSeconds / 60} minutes of processor time."));
                    await notebooks.AddAsync(session.Id, cell.Sequence, held.ToJsonString(), "error", null, cancellation).ConfigureAwait(false);
                    return ("error", "Python ended while a cell ran, and what the cells had named went with it. Start it again to go on.");
                }

                more = null;

                while (kernel.TryRead(out JsonObject? said))
                {
                    switch (said!["ev"]?.GetValue<string>())
                    {
                        case "out" when said["output"] is JsonObject output:
                            held.Add(output.DeepClone());
                            break;

                        case "ask":
                            door ??= (await NotebookDoor.AsAsync(services, session.OwnerName, session.Origin, cancellation).ConfigureAwait(false))?.Door;
                            JsonObject answer = door is null
                                ? new JsonObject { ["why"] = $"'{session.OwnerName}' is gone or disabled." }
                                : await AnswerAsync(door, kernel, said, cancellation).ConfigureAwait(false);
                            answer["do"] = "answer";
                            answer["ask"] = said["ask"]?.DeepClone();
                            await kernel.SendAsync(answer, cancellation).ConfigureAwait(false);
                            break;

                        case "done":
                            string state = said["status"]?.GetValue<string>() is "ok" or "error" or "stopped" ? said["status"]!.GetValue<string>() : "error";
                            await notebooks.AddAsync(session.Id, cell.Sequence, NotebookDocument.Joined(held).ToJsonString(), state,
                                said["seconds"]?.GetValue<double>(), cancellation).ConfigureAwait(false);
                            return (state, null);
                    }
                }
            }

            if (held.Count > 0 && clock.GetElapsedTime(wrote) > Look)
            {
                await notebooks.AddAsync(session.Id, cell.Sequence, NotebookDocument.Joined(held).ToJsonString(), null, null, cancellation).ConfigureAwait(false);
                held = [];
                wrote = clock.GetTimestamp();
            }

            if (clock.GetElapsedTime(looked) < Look)
            {
                continue;
            }

            looked = clock.GetTimestamp();
            NotebookSession? now = await notebooks.FindAsync(session.Id, cancellation).ConfigureAwait(false);

            if (now is null or { State: "ended" })
            {
                return ("stopped", string.Empty);
            }

            bool late = session.Whole && clock.GetUtcNow() - began > longest;

            if (!now.StopAsked && !late)
            {
                continue;
            }

            if (asked == 0)
            {
                asked = looked;
                await kernel.SendAsync(new JsonObject { ["do"] = "stop" }, cancellation).ConfigureAwait(false);
            }
            else if (clock.GetElapsedTime(asked) > TimeSpan.FromSeconds(10))
            {
                held.Add(Failure("Stopped", "The cell did not stop when it was asked to, so its Python was ended."));
                await notebooks.AddAsync(session.Id, cell.Sequence, held.ToJsonString(), "stopped", null, cancellation).ConfigureAwait(false);
                return ("stopped", "A cell did not stop when it was asked to, so its Python was ended. Start it again to go on.");
            }
        }
    }

    private static JsonObject Failure(string name, string said) => new()
    {
        ["output_type"] = "error", ["ename"] = name, ["evalue"] = said, ["traceback"] = new JsonArray(said),
    };

    private async Task CompleteAsync(INotebookKernel kernel, Guid session, NotebookCell cell, CancellationToken cancellation)
    {
        JsonObject ask = (JsonObject)JsonNode.Parse(cell.Code)!;
        ask["do"] = "complete";
        ask["run"] = "complete";
        await kernel.SendAsync(ask, cancellation).ConfigureAwait(false);
        using CancellationTokenSource slow = CancellationTokenSource.CreateLinkedTokenSource(cancellation);
        slow.CancelAfter(TimeSpan.FromSeconds(5));
        JsonObject? said = null;

        try
        {
            do
            {
                said = await NextAsync(kernel, slow.Token).ConfigureAwait(false);
            }
            while (said is not null && said["ev"]?.GetValue<string>() != "completed");
        }
        catch (OperationCanceledException) when (!cancellation.IsCancellationRequested)
        {
            // Nothing is offered; the next cell's answers are told apart by what they are.
        }

        await notebooks.AddAsync(session, cell.Sequence,
            new JsonArray(new JsonObject { ["from"] = said?["from"]?.DeepClone(), ["names"] = said?["names"]?.DeepClone() ?? new JsonArray() }).ToJsonString(),
            "ok", null, cancellation).ConfigureAwait(false);
    }

    /// <summary>What the process asked for, put in its directory; or why it is not given.</summary>
    private static async Task<JsonObject> AnswerAsync(NotebookDoor door, INotebookKernel kernel, JsonObject said, CancellationToken cancellation)
    {
        static JsonObject Not(string why) => new() { ["why"] = why };

        string path = said["path"]?.GetValue<string>() ?? string.Empty, method = said["method"]?.GetValue<string>() ?? "GET";

        if (NotebookDoor.Refusal(method, path) is { } refused)
        {
            return Not(refused);
        }

        Dictionary<string, string> values = (said["values"] as JsonObject ?? []).ToDictionary(v => v.Key, v => v.Value?.GetValue<string>() ?? string.Empty);
        RestFile? file = null;

        if (said["file"]?.GetValue<string>() is { } name)
        {
            (byte[]? bytes, long length) = await kernel.TakeAsync(name, ToolRunner.LayerBytesLimit, cancellation).ConfigureAwait(false);

            if (bytes is null)
            {
                return Not(length < 0 ? $"'{name}' is not a file in the notebook's own folder." : $"'{name}' is larger than the {ToolRunner.LayerBytesLimit / (1024 * 1024)} MB a notebook sends.");
            }

            file = new RestFile("file", name, "application/octet-stream", bytes);
        }

        RestAnswer answer = await door.SendAsync(method, path, values, file, cancellation).ConfigureAwait(false);

        if (answer.Truncated)
        {
            return Not($"{path} answered more than a notebook is given at once; ask for less of it.");
        }

        if (answer.Refused)
        {
            return Not(Collaboration.CollabJson.Text(Collaboration.CollabJson.Object(answer.Json, "error"), "message")
                ?? Collaboration.CollabJson.Text(answer.Json, "message") ?? Collaboration.CollabJson.Text(answer.Json, "error") ?? $"{path} answered {answer.Status}.");
        }

        // A name nobody could have made a link at beforehand.
        string came = $"answer-{Guid.NewGuid():N}";
        await kernel.PutAsync(came, answer.Body, cancellation).ConfigureAwait(false);
        return new JsonObject { ["file"] = came };
    }

    /// <summary>Writes a whole run's outputs into the notebook when the run was asked to; why they could not be, or null.</summary>
    private async Task<string?> SaveAsync(NotebookSession session, CancellationToken cancellation)
    {
        if (!session.Keep)
        {
            return null;
        }

        IDocumentStore documents = services.GetRequiredService<IDocumentStore>();
        Document? item = await documents.FindAsync(session.Item, cancellation).ConfigureAwait(false);
        byte[]? content = item is null ? null : await documents.ContentAsync(session.Item, cancellation).ConfigureAwait(false);

        if (content is null || NotebookDocument.Read(Encoding.UTF8.GetString(content)).Notebook is not { } notebook
            || await NotebookDoor.AsAsync(services, session.OwnerName, session.Origin, cancellation).ConfigureAwait(false) is not { } door)
        {
            return "The notebook was removed while it ran, so its outputs are kept with this run alone.";
        }

        Dictionary<string, (int?, JsonArray)> ran = Ran(await notebooks.CellsAsync(session.Id, 0, cancellation).ConfigureAwait(false));
        RestAnswer answer = await door.Door.SendAsync("POST",
            $"/sharing/rest/content/users/{Uri.EscapeDataString(item!.OwnerName ?? session.OwnerName)}/items/{session.Item}/update",
            new Dictionary<string, string> { ["f"] = "json", ["text"] = NotebookDocument.With(notebook, ran).ToJsonString() }, null, cancellation).ConfigureAwait(false);

        return answer.Refused ? "The outputs were not written into the notebook: whoever runs it may not change it." : null;
    }

    // ------------------------------------------------------------------ on a schedule

    /// <summary>Every minute, on one node of a site: opens the runs that are due, and removes what ended long ago.</summary>
    private async Task KeepAsync(CancellationToken stopping)
    {
        while (!stopping.IsCancellationRequested)
        {
            try
            {
                if (site is null || await site.LeadsAsync(SiteSingletons.Notebooks, stopping).ConfigureAwait(false))
                {
                    await RunDueAsync(stopping).ConfigureAwait(false);
                    DateTimeOffset now = clock.GetUtcNow();
                    await notebooks.SweepAsync(now.AddDays(-1), now.AddDays(-30), stopping).ConfigureAwait(false);
                }

                await Task.Delay(TimeSpan.FromMinutes(1), clock, stopping).ConfigureAwait(false);
            }
            catch (OperationCanceledException) when (stopping.IsCancellationRequested)
            {
                return;
            }
#pragma warning disable CA1031 // A failed pass is said and the next minute tried.
            catch (Exception failed)
#pragma warning restore CA1031
            {
                LookFailed(failed.Message);

                try
                {
                    await Task.Delay(TimeSpan.FromMinutes(1), clock, stopping).ConfigureAwait(false);
                }
                catch (OperationCanceledException)
                {
                    return;
                }
            }
        }
    }

    /// <summary>Whether a task's time has come since it last ran or was changed: once, however many times were missed.</summary>
    internal static bool IsDue(PortalTask task, DateTimeOffset now) =>
        task.Active && QuartzCron.TryParse(task.Cron, out QuartzCron cron, out _)
        && cron.NextAfter(task.LastRun is { } ran && ran > task.Changed ? ran : task.Changed) is { } next && next <= now;

    private async Task RunDueAsync(CancellationToken cancellation)
    {
        DateTimeOffset now = clock.GetUtcNow();

        foreach ((PortalTask task, Guid tenant) in await notebooks.TasksAsync(null, cancellation).ConfigureAwait(false))
        {
            if (!IsDue(task, now))
            {
                continue;
            }

            using (Graticula.Platform.Tenancy.TenantScope.EnterJob(tenant))
            {
                // One run of a task at a time: this one waits for the last to end, and what came due meanwhile is one run.
                if ((await notebooks.RunsAsync(null, task.Id, 1, cancellation).ConfigureAwait(false)).Any(r => r.State != "ended"))
                {
                    continue;
                }

                await notebooks.RanAsync(task.Id, now, cancellation).ConfigureAwait(false);
                await StartTaskAsync(services, task, cancellation).ConfigureAwait(false);
            }
        }
    }

    /// <summary>Opens a run of a task: with the notebook as it is now, or ended at once with why it was not run.</summary>
    internal static async Task<NotebookSession> StartTaskAsync(IServiceProvider services, PortalTask task, CancellationToken cancellation)
    {
        await using AsyncServiceScope scope = services.CreateAsyncScope();
        IDocumentStore documents = scope.ServiceProvider.GetRequiredService<IDocumentStore>();
        JsonObject? given = JsonNode.Parse(task.Parameters) as JsonObject;
        JsonObject? values = given?["notebookParameters"] as JsonObject;
        bool keep = given?["saveInstances"] is JsonValue v && v.TryGetValue(out bool kept) && kept;
        string? why = null;
        List<(string, string)> cells = [];
        Document? item = await documents.FindAsync(task.Item, cancellation).ConfigureAwait(false);

        if (await NotebookDoor.AsAsync(scope.ServiceProvider, task.OwnerName, task.Origin, cancellation).ConfigureAwait(false) is not { } door
            || item is null || !LayerAccess.Evaluate(item.Sharing, item.Owner, door.Principal.Principal, door.Principal.Authorization, item.SharedWith).IsAllowed())
        {
            why = $"The notebook is gone, or '{task.OwnerName}' may no longer open it.";
        }
        else if (NotebookDocument.Read(Encoding.UTF8.GetString(await documents.ContentAsync(task.Item, cancellation).ConfigureAwait(false) ?? [])) is var (notebook, bad)
            && notebook is null)
        {
            why = bad;
        }
        else if ((cells = NotebookDocument.Cells(notebook, values)).Count == 0)
        {
            why = "The notebook has no code to run.";
        }

        Principal owner = new(task.Owner, PrincipalKind.User, task.OwnerName, null, false);
        NotebookSession run = await NotebookEndpoints.StartAsync(
            scope.ServiceProvider, task.Item, owner, task.Origin, whole: true, cells, values?.ToJsonString(), keep, task.Id, cancellation).ConfigureAwait(false);

        if (why is not null)
        {
            await scope.ServiceProvider.GetRequiredService<INotebookStore>().StateAsync(run.Id, "ended", why, true, cancellation).ConfigureAwait(false);
        }

        return run;
    }

    /// <summary>What each cell answered, by its id.</summary>
    internal static Dictionary<string, (int? Count, JsonArray Outputs)> Ran(IReadOnlyList<NotebookCell> cells)
    {
        Dictionary<string, (int?, JsonArray)> ran = [];

        foreach (NotebookCell cell in cells.Where(c => c.State != "skipped"))
        {
            ran[cell.Cell] = (cell.Count, JsonNode.Parse(cell.Outputs) as JsonArray ?? []);
        }

        return ran;
    }
}
