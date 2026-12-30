using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Net.Http;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Threading;
using System.Threading.Tasks;
using Graticula.Host.Mcp;
using Graticula.Platform.Catalog;
using Graticula.Platform.Identity;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;

namespace Graticula.Host.Workflows;

/// <summary>
/// Does what a job asks of the server — ADR-387 §5.4: posts to an address, runs a geoprocessing task or a notebook, creates another
/// job. On one node of a site; what it is in the middle of is in the store, so another goes on with it.
/// </summary>
/// <remarks>
/// <b>With the rights of whoever saved the workflow, never of whoever moved the job.</b> A member who finishes a step does not know
/// what follows it, and must not lend their rights to whoever wrote that. When who saved it is not known — it came by a
/// collaboration, a package or a restore — nothing is done, and the step says what to do about it.
/// </remarks>
internal sealed partial class WorkflowRunner(IWorkflowStore store, HostSettings settings, ILogger<WorkflowRunner> log, IServiceProvider services, SiteSingletons? site = null)
    : BackgroundService
{
    private const int MostAnswer = 4 * 1024 * 1024;
    private static readonly TimeSpan Idle = TimeSpan.FromSeconds(5);
    private static readonly TimeSpan Busy = TimeSpan.FromSeconds(1);

    /// <summary>How long a step may wait for a place to run in, such as for the member's other notebooks to end.</summary>
    private static readonly TimeSpan LongestWait = TimeSpan.FromHours(6);

    private readonly SemaphoreSlim _wake = new(0, 1);

    [LoggerMessage(EventId = 2530, Level = LogLevel.Warning, Message = "What workflows ask of the server could not be looked for: {Reason}")]
    private partial void LookFailed(string reason);

    [LoggerMessage(EventId = 2531, Level = LogLevel.Warning, Message = "Step {Step} of workflow job {Job} failed unexpectedly.")]
    private partial void StepFailed(string step, Guid job, Exception failure);

    /// <summary>Says there is something to do.</summary>
    public void Wake()
    {
        try
        {
            if (_wake.CurrentCount == 0)
            {
                _wake.Release();
            }
        }
        catch (SemaphoreFullException)
        {
            // Somebody else woke it at the same moment.
        }
    }

    /// <inheritdoc/>
    public override void Dispose()
    {
        _wake.Dispose();
        base.Dispose();
    }

    /// <inheritdoc/>
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        while (!stoppingToken.IsCancellationRequested)
        {
            bool any = false;

            try
            {
                if (site is null || await site.LeadsAsync(SiteSingletons.Workflows, stoppingToken).ConfigureAwait(false))
                {
                    any = await PassAsync(stoppingToken).ConfigureAwait(false);
                }
            }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
            {
                return;
            }
#pragma warning disable CA1031 // The store may be away for a while; the next look asks again.
            catch (Exception failed)
#pragma warning restore CA1031
            {
                LookFailed(failed.Message);
            }

            try
            {
                await _wake.WaitAsync(any ? Busy : Idle, stoppingToken).ConfigureAwait(false);
            }
            catch (OperationCanceledException)
            {
                return;
            }
        }
    }

    /// <summary>Goes once over every job with something for the server to do; whether there was any.</summary>
    private async Task<bool> PassAsync(CancellationToken cancellation)
    {
        IReadOnlyList<(WorkflowJob Job, Guid Tenant)> working = await store.WorkingAsync(cancellation).ConfigureAwait(false);

        await Parallel.ForEachAsync(working, new ParallelOptions { MaxDegreeOfParallelism = 8, CancellationToken = cancellation }, async (one, stop) =>
        {
            using (Graticula.Platform.Tenancy.TenantScope.EnterJob(one.Tenant))
            {
                WorkflowTemplate template = WorkflowDefinition.Snapshot(one.Job.Template);

                foreach (WorkflowAt at in one.Job.State.At.Where(a => a.State == "working"))
                {
                    await StepAsync(one.Job.Id, template.Step(at.Step)!, at, stop).ConfigureAwait(false);
                }
            }
        }).ConfigureAwait(false);

        return working.Count > 0;
    }

    private async Task StepAsync(Guid id, WorkflowStep step, WorkflowAt at, CancellationToken cancellation)
    {
        // Read again: a step before it in this pass may have changed the job.
        if (await store.FindAsync(id, cancellation).ConfigureAwait(false) is not { State.Status: "open" } job || !job.State.At.Contains(at))
        {
            return;
        }

        try
        {
            await using AsyncServiceScope scope = services.CreateAsyncScope();
            await (step.Kind switch
            {
                "webhook" => PostAsync(job, step, cancellation),
                "tool" => ToolAsync(scope.ServiceProvider, job, step, at, cancellation),
                "notebook" => NotebookAsync(scope.ServiceProvider, job, step, at, cancellation),
                _ => JobAsync(job, step, at, cancellation),
            }).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (cancellation.IsCancellationRequested)
        {
            throw;
        }
        catch (WorkflowException wrong)
        {
            await FailAsync(job, step, wrong.Message, cancellation).ConfigureAwait(false);
        }
#pragma warning disable CA1031 // The step is said to have failed, and may be done again.
        catch (Exception failed)
#pragma warning restore CA1031
        {
            StepFailed(step.Id, id, failed);
            await FailAsync(job, step, "The server failed at this step. Its log says more.", cancellation).ConfigureAwait(false);
        }
    }

    private async Task FailAsync(WorkflowJob job, WorkflowStep step, string why, CancellationToken cancellation)
    {
        try
        {
            await WorkflowDesk.MoveAsync(store, job, (j, t) => WorkflowEngine.Fail(t, j.State, step.Id, why.Length > 2000 ? why[..2000] : why, DateTimeOffset.UtcNow), cancellation)
                .ConfigureAwait(false);
        }
        catch (WorkflowException)
        {
            // The job was cancelled, held or moved meanwhile, and nothing waits for this step any more.
        }
    }

    /// <summary>Ends a step, with what it answered written into the job's fields.</summary>
    private Task<WorkflowJob> DoneAsync(WorkflowJob job, WorkflowStep step, IReadOnlyDictionary<string, string?> into, CancellationToken cancellation) =>
        WorkflowDesk.MoveAsync(store, job, (j, t) =>
        {
            WorkflowJobState state = j.State;
            List<WorkflowChange> said = [];

            foreach ((string name, string? value) in into)
            {
                if (t.Fields.FirstOrDefault(f => f.Name == name) is { } field)
                {
                    string? kept = WorkflowEngine.Normal(field, value);
                    state = state with { Fields = kept is null ? state.Fields.Remove(name) : state.Fields.SetItem(name, kept) };
                    said.Add(new("field", kept, field.Label));
                }
            }

            (WorkflowJobState next, IReadOnlyList<WorkflowHappening> happened) = WorkflowEngine.Finish(t, state, step.Id, null, string.Empty, true, false, DateTimeOffset.UtcNow);
            return (next, said.Count == 0 ? happened : [new WorkflowHappening("set", string.Empty, step.Name, WorkflowChange.Write(said)), .. happened]);
        }, cancellation);

    private Task<WorkflowJob> HandleAsync(WorkflowJob job, WorkflowStep step, string handle, CancellationToken cancellation) =>
        WorkflowDesk.MoveAsync(store, job, (j, _) => j.State.At.FirstOrDefault(a => a.Step == step.Id && a.State == "working") is { } at
            ? (j.State with { At = j.State.At.Replace(at, at with { Handle = handle }) }, [])
            : (j.State, []), cancellation);

    /// <summary>Which field takes which part of an answer: <c>into</c>, by field name.</summary>
    private static Dictionary<string, string> Into(WorkflowStep step) =>
        (step.Settings["into"] as JsonObject ?? []).Where(p => p.Value is JsonValue v && v.TryGetValue(out string? s) && s.Length > 0)
            .ToDictionary(p => p.Key, p => p.Value!.GetValue<string>(), StringComparer.Ordinal);

    /// <summary>A value of an answer as a field keeps it, reached by names and places parted by dots.</summary>
    internal static string? Part(JsonNode? from, string path)
    {
        foreach (string part in path.Split('.', StringSplitOptions.RemoveEmptyEntries))
        {
            from = from switch
            {
                JsonObject o => o[part],
                JsonArray a when int.TryParse(part, NumberStyles.None, CultureInfo.InvariantCulture, out int n) && n < a.Count => a[n],
                _ => null,
            };
        }

        return from switch
        {
            null => null,
            JsonValue v when v.TryGetValue(out string? text) => text,
            JsonValue v when v.TryGetValue(out bool yes) => yes ? "yes" : "no",
            _ => from.ToJsonString(),
        };
    }

    // ------------------------------------------------------------------ an address

    private async Task PostAsync(WorkflowJob job, WorkflowStep step, CancellationToken cancellation)
    {
        // Whoever saved it must still be here: a workflow does not go on writing to the world for somebody who has left.
        _ = await AuthorAsync(job, cancellation).ConfigureAwait(false);
        string address = WorkflowEngine.Fill(WorkflowDefinition.Text(step.Settings, "url")!, job.State, address: true);

        if (!WebhookTargets.TryCheck(address, settings.WebhooksAllowPrivate, out Uri? url, out string? refused))
        {
            throw new WorkflowException(refused!);
        }

        using HttpClient http = new(WebhookTargets.Handler(settings.WebhooksAllowPrivate), disposeHandler: true) { Timeout = WebhookTargets.RequestTimeout };
        string why = string.Empty;

        for (int again = 0; again < 3; again++)
        {
            if (again > 0)
            {
                await Task.Delay(TimeSpan.FromSeconds(again * 3), cancellation).ConfigureAwait(false);
            }

            using HttpRequestMessage request = new(HttpMethod.Post, url)
            {
                Content = new StringContent(Said(job, step), Encoding.UTF8, "application/json"),
            };
            request.Headers.TryAddWithoutValidation("User-Agent", "Graticula-Workflow");
            request.Headers.TryAddWithoutValidation("X-Graticula-Delivery", $"{job.Id:N}-{step.Id}");

            try
            {
                using HttpResponseMessage answer = await http.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, cancellation).ConfigureAwait(false);

                if (answer.IsSuccessStatusCode)
                {
                    Dictionary<string, string> into = Into(step);
                    JsonNode? body = into.Count == 0 ? null : await BodyAsync(answer, cancellation).ConfigureAwait(false);
                    await DoneAsync(job, step, into.ToDictionary(p => p.Key, p => Part(body, p.Value), StringComparer.Ordinal), cancellation).ConfigureAwait(false);
                    return;
                }

                why = $"{url!.Host} answered {(int)answer.StatusCode}.";

                if ((int)answer.StatusCode is >= 400 and < 500 and not (408 or 429))
                {
                    break; // It understood and refuses: asking again would hear the same.
                }
            }
            catch (Exception failed) when (failed is HttpRequestException or System.IO.IOException || (failed is TaskCanceledException && !cancellation.IsCancellationRequested))
            {
                why = $"{url!.Host} could not be reached: {WebhookTargets.Said(failed)}";
            }
        }

        throw new WorkflowException(why);
    }

    private static async Task<JsonNode?> BodyAsync(HttpResponseMessage answer, CancellationToken cancellation)
    {
        await using System.IO.Stream stream = await answer.Content.ReadAsStreamAsync(cancellation).ConfigureAwait(false);
        byte[] bytes = new byte[1024 * 1024];
        int read = await stream.ReadAtLeastAsync(bytes, bytes.Length, throwOnEndOfStream: false, cancellation).ConfigureAwait(false);

        try
        {
            return JsonNode.Parse(bytes.AsSpan(0, read));
        }
        catch (JsonException)
        {
            throw new WorkflowException("The address answered something that is not JSON, or more than 1 MB of it, so nothing of it could be kept in the job's fields.");
        }
    }

    /// <summary>What an address is posted: the step's own text with the job written into it, or the job.</summary>
    private static string Said(WorkflowJob job, WorkflowStep step)
    {
        if (step.Settings["body"] is JsonObject own)
        {
            JsonNode filled = own.DeepClone();
            FillAll(filled, job.State);
            return filled.ToJsonString();
        }

        return new JsonObject
        {
            ["workflow"] = job.Item,
            ["step"] = step.Name,
            ["job"] = new JsonObject
            {
                ["id"] = job.Id.ToString("N"),
                ["number"] = job.State.Number,
                ["title"] = job.State.Title,
                ["priority"] = job.State.Priority,
                ["creator"] = job.State.Creator,
                ["due"] = job.State.Due?.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture),
                ["fields"] = new JsonObject(job.State.Fields.Select(f => KeyValuePair.Create(f.Key, (JsonNode?)f.Value))),
                ["location"] = job.State.Location is { } place ? JsonNode.Parse(place) : null,
                ["url"] = $"{job.Origin}/studio/workflow.html?id={job.Item}#job={job.State.Number}",
            },
        }.ToJsonString();
    }

    private static void FillAll(JsonNode node, WorkflowJobState job)
    {
        if (node is JsonObject o)
        {
            foreach ((string key, JsonNode? value) in o.ToArray())
            {
                if (value is JsonValue v && v.TryGetValue(out string? text))
                {
                    o[key] = WorkflowEngine.Fill(text, job);
                }
                else if (value is not null)
                {
                    FillAll(value, job);
                }
            }
        }
        else if (node is JsonArray a)
        {
            for (int i = 0; i < a.Count; i++)
            {
                if (a[i] is JsonValue v && v.TryGetValue(out string? text))
                {
                    a[i] = WorkflowEngine.Fill(text, job);
                }
                else if (a[i] is { } inner)
                {
                    FillAll(inner, job);
                }
            }
        }
    }

    // ------------------------------------------------------------------ this server's own work

    private async Task<string> AuthorAsync(WorkflowJob job, CancellationToken cancellation) =>
        job.Author is { } author && await store.NameAsync(author, cancellation).ConfigureAwait(false) is { } name ? name
            : throw new WorkflowException("It is not known with whose rights to do this. Open the workflow's design and save it, then create the job again.");

    /// <summary>This server's own doors, as whoever saved the workflow.</summary>
    private async Task<InProcessRest> DoorAsync(IServiceProvider scope, WorkflowJob job, CancellationToken cancellation)
    {
        string name = await AuthorAsync(job, cancellation).ConfigureAwait(false);
        (Principal Principal, PasswordHash? Credential)? found = await scope.GetRequiredService<IIdentityStore>().FindForLoginAsync(name, cancellation).ConfigureAwait(false);

        if (found is not { } known || known.Principal.IsDisabled)
        {
            throw new WorkflowException($"'{name}' saved this workflow and may no longer sign in, so nothing is done for them. Somebody else has to save it.");
        }

        RequestPrincipal principal = await scope.GetRequiredService<Authentication>().ForAsync(known.Principal, cancellation).ConfigureAwait(false);
        return new InProcessRest(PackagingCaller.Background(scope, principal, job.Origin).Carrier,
            scope.GetRequiredService<McpPipeline>().Pipeline ?? throw new InvalidOperationException("The server is starting."),
            TimeSpan.FromMinutes(10), MostAnswer, principal, "Graticula-Workflow", synchronising: false);
    }

    private static string? Refused(RestAnswer answer)
    {
        JsonNode? error = answer.Json?["error"];
        return !answer.Refused ? null : Part(error, "message") ?? Part(answer.Json, "message") ?? (error is JsonValue ? Part(answer.Json, "error") : null) ?? $"The server answered {answer.Status}.";
    }

    // What a tool or a notebook says of itself stands after one of these, so that the page tells its words from this server's.
    private const string ToolSaid = "The tool refused what it was given: ";
    private const string ToolEnded = "The tool ended with an error: ";
    private const string NotebookSaid = "The notebook could not be started: ";
    private const string NotebookEnded = "The notebook ended with an error: ";

    private async Task ToolAsync(IServiceProvider scope, WorkflowJob job, WorkflowStep step, WorkflowAt at, CancellationToken cancellation)
    {
        InProcessRest door = await DoorAsync(scope, job, cancellation).ConfigureAwait(false);
        string service = $"/rest/services/{WorkflowDefinition.Text(step.Settings, "service")}/GPServer";
        string task = $"{service}/{Uri.EscapeDataString(WorkflowDefinition.Text(step.Settings, "task")!)}";
        Dictionary<string, string> json = new(StringComparer.Ordinal) { ["f"] = "json" };

        if (at.Handle is null)
        {
            Dictionary<string, string> form = new(json, StringComparer.Ordinal);

            foreach ((string name, JsonNode? value) in step.Settings["parameters"] as JsonObject ?? [])
            {
                if (value is JsonValue v && v.TryGetValue(out string? text) && text.Length > 0 && name != "f")
                {
                    form[name] = WorkflowEngine.Fill(text, job.State);
                }
            }

            RestAnswer about = await door.SendAsync(new RestRequest("GET", service, Query: json), cancellation).ConfigureAwait(false);

            if (Refused(about) is { } not)
            {
                throw new WorkflowException(ToolSaid + not);
            }

            if (Part(about.Json, "executionType") == "esriExecutionTypeSynchronous")
            {
                RestAnswer ran = await door.SendAsync(new RestRequest("POST", task + "/execute", Form: form), cancellation).ConfigureAwait(false);

                if (Refused(ran) is { } failed)
                {
                    throw new WorkflowException(ToolSaid + failed);
                }

                JsonArray results = ran.Json?["results"] as JsonArray ?? [];
                await DoneAsync(job, step, Into(step).ToDictionary(p => p.Key,
                    p => Part(results.FirstOrDefault(r => (string?)r?["paramName"] == p.Value.Split('.')[0]), Rest(p.Value)), StringComparer.Ordinal), cancellation).ConfigureAwait(false);
                return;
            }

            RestAnswer sent = await door.SendAsync(new RestRequest("POST", task + "/submitJob", Form: form), cancellation).ConfigureAwait(false);

            if (Refused(sent) is { } refused)
            {
                throw new WorkflowException(ToolSaid + refused);
            }

            string made = Part(sent.Json, "jobId") ?? throw new WorkflowException("The task did not say which job it started.");
            await HandleAsync(job, step, made, cancellation).ConfigureAwait(false);
            return;
        }

        string running = $"{task}/jobs/{Uri.EscapeDataString(at.Handle)}";
        RestAnswer state = await door.SendAsync(new RestRequest("GET", running, Query: json), cancellation).ConfigureAwait(false);

        if (Refused(state) is { } gone)
        {
            throw new WorkflowException(gone);
        }

        switch (Part(state.Json, "jobStatus"))
        {
            case "esriJobSucceeded":
                Dictionary<string, string?> into = new(StringComparer.Ordinal);

                foreach ((string field, string path) in Into(step))
                {
                    RestAnswer result = await door.SendAsync(
                        new RestRequest("GET", $"{running}/results/{Uri.EscapeDataString(path.Split('.')[0])}", Query: json), cancellation).ConfigureAwait(false);
                    into[field] = Refused(result) is { } missing ? throw new WorkflowException(missing) : Part(result.Json, Rest(path));
                }

                await DoneAsync(job, step, into, cancellation).ConfigureAwait(false);
                break;
            case "esriJobFailed" or "esriJobTimedOut" or "esriJobCancelled" or "esriJobDeleted" or "esriJobCancelling" or "esriJobDeleting":
                JsonArray messages = state.Json?["messages"] as JsonArray ?? [];
                string? last = messages.Where(m => (string?)m?["type"] == "esriJobMessageTypeError").Select(m => Part(m, "description")).LastOrDefault();
                throw new WorkflowException(string.IsNullOrWhiteSpace(last) ? "The task did not end well." : ToolEnded + last);
        }
    }

    /// <summary>What is read of a parameter's result: its value, or what is named after the parameter's name.</summary>
    private static string Rest(string path) => path.IndexOf('.', StringComparison.Ordinal) is > 0 and var dot ? "value." + path[(dot + 1)..] : "value";

    private async Task NotebookAsync(IServiceProvider scope, WorkflowJob job, WorkflowStep step, WorkflowAt at, CancellationToken cancellation)
    {
        InProcessRest door = await DoorAsync(scope, job, cancellation).ConfigureAwait(false);
        string runs = $"/content/notebooks/{WorkflowDefinition.Text(step.Settings, "item")}/runs";

        if (at.Handle is null)
        {
            JsonObject parameters = (step.Settings["parameters"] as JsonObject)?.DeepClone().AsObject() ?? [];
            FillAll(parameters, job.State);
            RestAnswer sent = await door.SendAsync(new RestRequest("POST", runs, Json: new JsonObject { ["parameters"] = parameters }.ToJsonString()), cancellation).ConfigureAwait(false);

            if (sent.Status == 409 && Refused(sent)?.Contains("as many as one member may", StringComparison.Ordinal) == true && DateTimeOffset.UtcNow - at.Since < LongestWait)
            {
                return; // Their other notebooks run; the next pass asks again.
            }

            if (Refused(sent) is { } refused)
            {
                throw new WorkflowException(NotebookSaid + refused);
            }

            await HandleAsync(job, step, Part(sent.Json, "run.id")!, cancellation).ConfigureAwait(false);
            return;
        }

        RestAnswer state = await door.SendAsync(new RestRequest("GET", $"{runs}/{at.Handle}"), cancellation).ConfigureAwait(false);

        if (Refused(state) is { } gone)
        {
            throw new WorkflowException(gone);
        }

        if (Part(state.Json, "run.state") != "ended")
        {
            return;
        }

        if (Part(state.Json, "run.failed") == "yes" || Part(state.Json, "run.why") is { Length: > 0 })
        {
            throw new WorkflowException(Part(state.Json, "run.why") is { Length: > 0 } why ? NotebookEnded + why : "A cell of the notebook failed. Its runs say which.");
        }

        await DoneAsync(job, step, new Dictionary<string, string?>(), cancellation).ConfigureAwait(false);
    }

    // ------------------------------------------------------------------ another job

    private async Task JobAsync(WorkflowJob job, WorkflowStep step, WorkflowAt at, CancellationToken cancellation)
    {
        bool waits = step.Settings["wait"] is JsonValue w && w.TryGetValue(out bool wait) && wait;

        if (at.Handle is null)
        {
            // An id of its own for each time the job comes to the step, so that a server that stopped in between creates no second one.
            byte[] name = SHA256.HashData(Encoding.UTF8.GetBytes($"{job.Id:N}/{step.Id}/{at.Since.UtcTicks}"));
            Guid id = new(name.AsSpan(0, 16));

            if (await store.FindAsync(id, cancellation).ConfigureAwait(false) is not { } made)
            {
                IDocumentStore documents = services.GetRequiredService<IDocumentStore>();
                byte[] content = await documents.ContentAsync(job.Item, cancellation).ConfigureAwait(false) ?? throw new WorkflowException("The workflow is gone.");
                WorkflowDefinition workflow = WorkflowDefinition.Read(Encoding.UTF8.GetString(content)) is var (read, why) && read is not null
                    ? read : throw new WorkflowException($"The workflow cannot be read: {why}");
                Dictionary<string, string?> fields = (step.Settings["fields"] as JsonObject ?? [])
                    .Where(p => p.Value is JsonValue v && v.TryGetValue(out string? _))
                    .ToDictionary(p => p.Key, p => (string?)WorkflowEngine.Fill(p.Value!.GetValue<string>(), job.State), StringComparer.Ordinal);
                bool place = step.Settings["location"] is not JsonValue l || !l.TryGetValue(out bool same) || same;

                made = await WorkflowDesk.CreateAsync(store, job.Item, workflow, WorkflowDesk.Hash(content), WorkflowDefinition.Text(step.Settings, "template")!,
                    new WorkflowDesk.Asked(WorkflowDefinition.Text(step.Settings, "title") is { } title ? WorkflowEngine.Fill(title, job.State) : null, null, null, fields,
                        place ? job.State.Location : null, null), at.By, job.Origin, job, id, content, cancellation).ConfigureAwait(false);
            }

            job = await HandleAsync(job, step, id.ToString("N"), cancellation).ConfigureAwait(false);
            await store.SayAsync(job.Id, new WorkflowHappening("child", string.Empty, step.Name, $"#{made.State.Number} {made.State.Title}"), cancellation).ConfigureAwait(false);

            if (!waits)
            {
                await DoneAsync(job, step, new Dictionary<string, string?>(), cancellation).ConfigureAwait(false);
            }

            return;
        }

        WorkflowJob? child = await store.FindAsync(Guid.Parse(at.Handle), cancellation).ConfigureAwait(false);

        if (!waits || child?.State.Status == "done")
        {
            await DoneAsync(job, step, new Dictionary<string, string?>(), cancellation).ConfigureAwait(false);
        }
        else if (child is null || child.State.Status == "cancelled")
        {
            throw new WorkflowException(child is null ? "The job it waited for was removed." : $"Job #{child.State.Number}, which it waited for, was cancelled.");
        }
    }
}
