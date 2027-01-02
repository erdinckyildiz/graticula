using System;
using System.Collections.Generic;
using System.Collections.Immutable;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Threading;
using System.Threading.Tasks;
using Graticula.Platform.Admin;
using Graticula.Platform.Catalog;
using Graticula.Platform.Identity;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.DependencyInjection;

namespace Graticula.Host.Workflows;

/// <summary>
/// The jobs of workflows — ADR-387 §5.5: created from a template, moved from step to step, commented on, held and cancelled. The
/// workflow itself is an item, read and written by the portal's doors.
/// </summary>
/// <remarks>
/// <b>A job is read by every signed-in member who may open its workflow</b>, and by nobody signed out: it names people and says what
/// they did, which the item's being public does not make public.
/// </remarks>
internal static class WorkflowEndpoints
{
    private const string Root = "/content/workflows";
    private const string Jobs = Root + "/{id}/jobs";
    private const string Job = Jobs + "/{job:guid}";
    private const int MostFiles = 100;
    private const long LargestFile = 25L * 1024 * 1024;
    private const int LongestComment = 10000;

    public static void Map(WebApplication app)
    {
        app.MapGet(Root + "/work", WorkAsync);
        app.MapGet(Root + "/{id}", AboutAsync);
        app.MapGet(Root + "/{id}/people", PeopleAsync);
        app.MapPost(Root + "/{id}/reach", ReachAsync);
        app.MapGet(Jobs, ListAsync);
        app.MapPost(Jobs, CreateAsync);
        app.MapGet(Job, OneAsync);
        app.MapPost(Job, ChangeAsync);
        app.MapDelete(Job, DeleteAsync);
        app.MapPost(Job + "/steps/{step}/{move}", StepAsync);
        app.MapPost(Job + "/{act:regex(^(hold|resume|cancel|reopen)$)}", ActAsync);
        app.MapPost(Job + "/comments", CommentAsync);
        app.MapPost(Job + "/files", AddFileAsync).DisableAntiforgery();
        app.MapGet(Job + "/files/{file:guid}", FileAsync);
        app.MapDelete(Job + "/files/{file:guid}", DeleteFileAsync);
    }

    private static IResult Refuse(int status, string message) =>
        Results.Json(new { error = new { code = status, message, details = Array.Empty<string>() } }, statusCode: status);

    private static async Task<T?> ReadAsync<T>(HttpContext context, CancellationToken cancellation)
        where T : class
    {
        try
        {
            return context.Request.ContentLength is 0 ? null : await context.Request.ReadFromJsonAsync<T>(cancellation).ConfigureAwait(false);
        }
        catch (Exception unread) when (unread is JsonException or InvalidOperationException)
        {
            return null;
        }
    }

    /// <summary>The caller in a workflow they may open, or why not.</summary>
    private static async Task<(WorkflowCaller? Caller, byte[] Content, IResult? Refused)> CallerAsync(HttpContext context, string id, CancellationToken cancellation)
    {
        RequestPrincipal current = context.Features.Get<RequestPrincipal>()!;

        if (current.Principal.IsAnonymous)
        {
            return (null, [], Refuse(401, "Sign in to see the jobs of a workflow."));
        }

        IDocumentStore documents = context.RequestServices.GetRequiredService<IDocumentStore>();

        if (!WebMaps.IsId(id) || await documents.FindAsync(id, cancellation).ConfigureAwait(false) is not { } item || !Documents.IsWorkflow(item.Kind)
            || !LayerAccess.Evaluate(item.Sharing, item.Owner, current.Principal, current.Authorization, item.SharedWith).IsAllowed())
        {
            return (null, [], Refuse(404, "There is no workflow here that you may open."));
        }

        byte[] content = await documents.ContentAsync(id, cancellation).ConfigureAwait(false) ?? [];

        return WorkflowDefinition.Read(Encoding.UTF8.GetString(content)) is var (workflow, why) && workflow is not null
            ? (Rights(current, item, workflow, WorkflowDesk.Hash(content)), content, null)
            : (null, [], Refuse(409, $"The workflow cannot be read: {why}"));
    }

    private static WorkflowCaller Rights(RequestPrincipal current, Document item, WorkflowDefinition workflow, string hash)
    {
        IReadOnlyCollection<Guid> groups = current.Authorization.Groups;
        bool edits = LayerAccess.MayManage(item.Owner, current.Principal, current.Authorization)
            || LayerAccess.GroupConfersEditing(item.Sharing, current.Authorization, item.SharedWith);
        bool manages = edits || workflow.Managers.Any(groups.Contains);
        return new WorkflowCaller(item, workflow, hash, current.Principal.Name, manages, manages || workflow.Creators.Count == 0 || workflow.Creators.Any(groups.Contains), edits, groups);
    }

    /// <summary>A job of the workflow and the caller in it, or why not.</summary>
    private static async Task<(WorkflowCaller? Caller, WorkflowJob? Job, IResult? Refused)> JobAsync(HttpContext context, string id, Guid job, CancellationToken cancellation)
    {
        (WorkflowCaller? caller, _, IResult? refused) = await CallerAsync(context, id, cancellation).ConfigureAwait(false);

        return caller is null ? (null, null, refused)
            : await Store(context).FindAsync(job, cancellation).ConfigureAwait(false) is { } found && found.Item == id ? (caller, found, null)
            : (null, null, Refuse(404, "There is no such job in this workflow. It may have been removed."));
    }

    private static IWorkflowStore Store(HttpContext context) => context.RequestServices.GetRequiredService<IWorkflowStore>();

    private static void Wake(HttpContext context, WorkflowJob job)
    {
        if (job.State.At.Any(a => a.State == "working"))
        {
            context.RequestServices.GetRequiredService<WorkflowRunner>().Wake();
        }
    }

    // ------------------------------------------------------------------ what is said

    private static object Say(WorkflowAssignee who) => new { to = who.To, name = who.Name, title = who.Title };

    /// <summary>A job as a list has it.</summary>
    private static object Line(WorkflowJob job, WorkflowCaller caller, string? workflow = null)
    {
        WorkflowTemplate template = WorkflowDefinition.Snapshot(job.Template);
        return new
        {
            id = job.Id,
            item = job.Item,
            workflow,
            number = job.State.Number,
            title = job.State.Title,
            template = template.Name,
            templateId = job.TemplateId,
            status = job.State.Status,
            priority = job.State.Priority,
            creator = job.State.Creator,
            assigned = Say(job.State.Assigned),
            due = job.State.Due,
            overdue = Overdue(job),
            at = job.State.At.Select(a => new
            {
                step = a.Step, name = template.Step(a.Step)?.Name, state = a.State, taken = a.Taken, assign = template.Step(a.Step) is { } s ? Say(s.Assign) : null,
                mine = a.State == "active" && Mine(caller, template, job.State, a),
                child = a.State == "working" && a.Handle is not null && template.Step(a.Step)?.Kind == "job" ? true : (bool?)null,
            }),
            location = job.State.Location is { } place ? JsonNode.Parse(place) : null,
            created = job.Created.ToUnixTimeMilliseconds(),
            changed = job.Changed.ToUnixTimeMilliseconds(),
            closed = job.Closed?.ToUnixTimeMilliseconds(),
        };
    }

    /// <summary>Whether a step waits on the caller themselves and not only on somebody they manage.</summary>
    private static bool Mine(WorkflowCaller caller, WorkflowTemplate template, WorkflowJobState job, WorkflowAt at) => (caller with { Manages = false }).Does(template, job, at);

    private static bool Overdue(WorkflowJob job) => job.State.Status is "open" or "held" && job.State.Due < DateOnly.FromDateTime(DateTime.UtcNow);

    /// <summary>A job whole: its steps with what the caller may do at each, its fields, files and history.</summary>
    private static async Task<object> WholeAsync(HttpContext context, WorkflowJob job, WorkflowCaller caller, CancellationToken cancellation)
    {
        IWorkflowStore store = Store(context);
        WorkflowTemplate template = WorkflowDefinition.Snapshot(job.Template);
        IReadOnlyList<WorkflowEvent> events = await store.EventsAsync(job.Id, cancellation).ConfigureAwait(false);
        IReadOnlyList<WorkflowFile> files = await store.FilesAsync(job.Id, cancellation).ConfigureAwait(false);
        WorkflowJob? parent = job.Parent is { } from ? await store.FindAsync(from, cancellation).ConfigureAwait(false) : null;
        IReadOnlyList<WorkflowJob> children = await store.ChildrenAsync(job.Id, cancellation).ConfigureAwait(false);
        HashSet<string> beyond = [];

        // Whoever may give the step to somebody else is told that the one who has it cannot come to it.
        foreach (WorkflowAt a in caller.Manages && job.State.Status == "open" ? job.State.At.Where(a => a.State == "active") : [])
        {
            WorkflowAssignee who = a.Taken is { } taken ? new("member", taken) : template.Step(a.Step)!.Assign is { To: "owner" } ? job.State.Assigned : template.Step(a.Step)!.Assign;

            if (await UnreachedAsync(context, caller.Item, who, cancellation).ConfigureAwait(false) is not null)
            {
                beyond.Add(a.Step);
            }
        }

        HashSet<string> passed = [.. events.Where(e => e.Kind is "finished" or "answered" or "skipped" or "decided" or "set" && e.Step is not null).Select(e => e.Step!)];

        static object Short(WorkflowJob j) => new { id = j.Id, number = j.State.Number, title = j.State.Title, status = j.State.Status };

        return new
        {
            id = job.Id,
            version = job.Version,
            number = job.State.Number,
            title = job.State.Title,
            template = new
            {
                id = template.Id,
                name = template.Name,
                description = template.Description,
                start = template.Start,
                fields = template.Fields.Select(f => new { name = f.Name, label = f.Label, type = f.Type, required = f.Required, options = f.Options }),
                steps = template.Steps.Select(s => new
                {
                    id = s.Id, name = s.Name, kind = s.Kind, assign = Say(s.Assign), join = s.Join, automatic = s.Automatic, passed = passed.Contains(s.Name),
                }),
                paths = template.Paths.Select(p => new { from = p.From, to = p.To, label = p.Label, when = p.When is { } w ? new { property = w.Property, @is = w.Is, value = w.Value } : null }),
            },
            status = job.State.Status,
            priority = job.State.Priority,
            creator = job.State.Creator,
            assigned = Say(job.State.Assigned),
            due = job.State.Due,
            overdue = Overdue(job),
            fields = job.State.Fields,
            answers = job.State.Answers,
            location = job.State.Location is { } place ? JsonNode.Parse(place) : null,
            created = job.Created.ToUnixTimeMilliseconds(),
            changed = job.Changed.ToUnixTimeMilliseconds(),
            closed = job.Closed?.ToUnixTimeMilliseconds(),
            parent = parent is null ? null : Short(parent),
            children = children.Select(Short),
            // With whose rights the server does what it does outside the job itself.
            runsAs = job.Author is { } author && template.Steps.Any(s => WorkflowDefinition.OutwardKinds.Contains(s.Kind)) ? await store.NameAsync(author, cancellation).ConfigureAwait(false) : null,
            at = job.State.At.Select(a =>
            {
                WorkflowStep step = template.Step(a.Step)!;
                return new
                {
                    step = a.Step,
                    name = step.Name,
                    kind = step.Kind,
                    state = a.State,
                    since = a.Since.ToUnixTimeMilliseconds(),
                    taken = a.Taken,
                    child = a.State == "working" && step.Kind == "job" && a.Handle is { } made && children.FirstOrDefault(c => c.Id.ToString("N") == made) is { } child ? Short(child) : null,
                    unreached = beyond.Contains(a.Step) ? true : (bool?)null,
                    why = a.Why,
                    assign = Say(step.Assign),
                    instructions = step.Instructions is { } words ? WorkflowEngine.Fill(words, job.State, template: template) : null,
                    needs = step.Needs,
                    needsFile = step.NeedsFile,
                    answers = step.Kind == "question" ? template.After(step.Id).Select(p => p.Label).Distinct() : null,
                    url = step.Kind == "open" ? WorkflowEngine.Fill(WorkflowDefinition.Text(step.Settings, "url")!, job.State, address: true) : null,
                    does = job.State.Status == "open" && a.State == "active" && caller.Does(template, job.State, a),
                    mine = a.State == "active" && Mine(caller, template, job.State, a),
                    takes = job.State.Status == "open" && a.State == "active" && a.Taken is null && step.Assign.To is "anyone" or "group" && Mine(caller, template, job.State, a),
                };
            }),
            files = files.Select(f => new { id = f.Id, name = f.Name, size = f.Size, by = f.By, at = f.At.ToUnixTimeMilliseconds(), removes = caller.Manages || string.Equals(f.By, caller.Me, StringComparison.OrdinalIgnoreCase) }),
            events = events.Select(e => new { id = e.Id, kind = e.Kind, by = e.By, step = e.Step, text = e.Text, at = e.At.ToUnixTimeMilliseconds() }),
            may = new { change = job.State.Status is "open" or "held" && caller.Changes(template, job.State), steer = caller.Steers(job.State), manage = caller.Manages },
        };
    }

    // ------------------------------------------------------------------ reading

    private static async Task<IResult> AboutAsync(HttpContext context, string id, CancellationToken cancellation)
    {
        (WorkflowCaller? caller, byte[] content, IResult? refused) = await CallerAsync(context, id, cancellation).ConfigureAwait(false);

        if (caller is null)
        {
            return refused!;
        }

        IWorkflowStore store = Store(context);
        Guid? author = await store.AuthorAsync(id, caller.Hash, cancellation).ConfigureAwait(false);
        int mine = (await store.ListAsync(Query(context, id, caller.Keys) with { Statuses = ["open"], Take = 1 }, cancellation).ConfigureAwait(false)).Total;

        return Results.Json(new
        {
            item = new { id = caller.Item.Id, title = caller.Item.Title, owner = caller.Item.OwnerName },
            me = new { name = caller.Me, manages = caller.Manages, creates = caller.Creates, edits = caller.Edits, waiting = mine },
            jobs = (await store.ListAsync(new WorkflowJobQuery(id, [], null, null, null, null, null, false, "new", 0, 1, DateOnly.FromDateTime(DateTime.UtcNow), null), cancellation).ConfigureAwait(false)).Total,
            runsAs = author is { } known ? await store.NameAsync(known, cancellation).ConfigureAwait(false) : null,
            workflow = JsonNode.Parse(content),
        });
    }

    private static WorkflowJobQuery Query(HttpContext context, string? item, IReadOnlyList<string>? waits)
    {
        IQueryCollection asked = context.Request.Query;
        string? Said(string name) => asked[name].ToString() is { Length: > 0 } value ? value : null;

        return new WorkflowJobQuery(
            item, [.. (Said("status") ?? string.Empty).Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)], waits, Said("text"),
            Said("template"), Said("priority"), Said("creator"), Said("overdue") == "true", Said("sort") ?? "new",
            int.TryParse(Said("skip"), out int skip) ? Math.Clamp(skip, 0, 1_000_000) : 0, int.TryParse(Said("take"), out int take) ? Math.Clamp(take, 1, 500) : 50,
            DateOnly.FromDateTime(DateTime.UtcNow), int.TryParse(Said("number"), out int number) ? number : null);
    }

    private static async Task<IResult> ListAsync(HttpContext context, string id, CancellationToken cancellation)
    {
        (WorkflowCaller? caller, _, IResult? refused) = await CallerAsync(context, id, cancellation).ConfigureAwait(false);

        if (caller is null)
        {
            return refused!;
        }

        WorkflowJobQuery query = Query(context, id, context.Request.Query["waits"] == "me" ? caller.Keys : null);
        query = query with { Creator = query.Creator == "me" ? caller.Me : query.Creator };
        WorkflowJobPage page = await Store(context).ListAsync(query, cancellation).ConfigureAwait(false);
        return Results.Json(new { total = page.Total, jobs = page.Jobs.Select(j => Line(j, caller)) });
    }

    /// <summary>What waits on the caller, of every workflow they may open.</summary>
    /// <summary>The most jobs that are answered whole in one list.</summary>
    private const int MostWhole = 200;

    private static async Task<IResult> WorkAsync(HttpContext context, CancellationToken cancellation)
    {
        RequestPrincipal current = context.Features.Get<RequestPrincipal>()!;

        if (current.Principal.IsAnonymous)
        {
            return Refuse(401, "Sign in to see what waits on you.");
        }

        // Workflows are few and jobs are many: which of the jobs' workflows the caller may open is asked once for each. A failed
        // step waits on the managers of its workflow, which is known only then.
        string[] keys = WorkflowCaller.KeysOf(current.Principal.Name, current.Authorization.Groups);
        WorkflowJobPage page = await Store(context).ListAsync(
            Query(context, null, [.. keys, "!"]) with { Statuses = ["open"], Skip = 0, Take = 500 }, cancellation).ConfigureAwait(false);
        Dictionary<string, WorkflowCaller?> seen = new(StringComparer.Ordinal);
        List<object> jobs = [];
        // ADR-401: a phone keeps what it may need where there is no connection, so it asks for its steps' jobs whole and at once.
        bool full = context.Request.Query["full"] == "true";

        foreach (WorkflowJob job in page.Jobs)
        {
            if (!seen.TryGetValue(job.Item, out WorkflowCaller? caller))
            {
                caller = seen[job.Item] = (await CallerAsync(context, job.Item, cancellation).ConfigureAwait(false)).Caller;
            }

            if (full)
            {
                WorkflowTemplate template = WorkflowDefinition.Snapshot(job.Template);

                if (caller is not null && jobs.Count < MostWhole && job.State.At.Any(a => a.State == "active" && Mine(caller, template, job.State, a)))
                {
                    jobs.Add(new { item = job.Item, workflow = caller.Item.Title, job = await WholeAsync(context, job, caller, cancellation).ConfigureAwait(false) });
                }
            }
            else if (caller is not null && (caller.Manages || WorkflowEngine.WaitsOn(WorkflowDefinition.Snapshot(job.Template), job.State).Intersect(keys).Any()))
            {
                jobs.Add(Line(job, caller, caller.Item.Title));
            }
        }

        return Results.Json(new { total = jobs.Count, more = page.Total > page.Jobs.Count, jobs });
    }

    private static async Task<IResult> OneAsync(HttpContext context, string id, Guid job, CancellationToken cancellation)
    {
        (WorkflowCaller? caller, WorkflowJob? found, IResult? refused) = await JobAsync(context, id, job, cancellation).ConfigureAwait(false);
        return caller is null ? refused! : Results.Json(await WholeAsync(context, found!, caller, cancellation).ConfigureAwait(false));
    }

    /// <summary>Whom a job or a step may be given to: members by a part of their name, and the caller's own groups.</summary>
    private static async Task<IResult> PeopleAsync(HttpContext context, string id, CancellationToken cancellation)
    {
        (WorkflowCaller? caller, _, IResult? refused) = await CallerAsync(context, id, cancellation).ConfigureAwait(false);

        if (caller is null)
        {
            return refused!;
        }

        RequestPrincipal current = context.Features.Get<RequestPrincipal>()!;

        if (current.Authorization.IsOutsider)
        {
            return Refuse(403, "The members of this organisation are not listed to a member of another.");
        }

        string text = context.Request.Query["q"].ToString().Trim();
        MemberPage page = await context.RequestServices.GetRequiredService<IMemberDirectory>()
            .SearchMembersAsync(new MemberQuery(text, Disabled: false, Count: 20), cancellation).ConfigureAwait(false);
        IReadOnlyList<GroupSummary> groups = await context.RequestServices.GetRequiredService<IGroupDirectory>()
            .ListAsync(current.Principal.Id, current.Authorization.Allows(Privilege.AdminManageAllContent), cancellation).ConfigureAwait(false);

        return Results.Json(new
        {
            members = page.Members.Select(m => new { name = m.Member.Name, title = m.Member.DisplayName }),
            groups = groups.Select(g => new { id = g.Id.ToString("N"), title = g.Title ?? g.Name }),
        });
    }

    // ------------------------------------------------------------------ changing

    /// <summary>What is sent of a job: only what is to change.</summary>
    private sealed record Sent(
        string? Template, string? Title, string? Priority, string? Due, Dictionary<string, string?>? Fields, JsonElement? Location, WorkflowAssignee? Assigned);

    private sealed record SentText(string? Text, string? Answer, string? Member, string? Step);

    private static DateOnly? Day(string? sent) =>
        string.IsNullOrWhiteSpace(sent) ? null
        : DateOnly.TryParseExact(sent, "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out DateOnly day) ? day
        : throw new WorkflowException("A due day is a date, year-month-day.");

    private static async Task<WorkflowAssignee> AssigneeAsync(HttpContext context, Document item, WorkflowAssignee sent, CancellationToken cancellation)
    {
        WorkflowAssignee who = await KnownAsync(context, sent, cancellation).ConfigureAwait(false);
        return await UnreachedAsync(context, item, who, cancellation).ConfigureAwait(false) is { } why ? throw new WorkflowException(why) : who;
    }

    /// <summary>Why whoever something is given to could not come to it, since the workflow is not shared with them; or null.</summary>
    private static async Task<string?> UnreachedAsync(HttpContext context, Document item, WorkflowAssignee who, CancellationToken cancellation)
    {
        if (who is { To: "member", Name: { } name })
        {
            if (string.Equals(name, item.OwnerName, StringComparison.OrdinalIgnoreCase))
            {
                return null;
            }

            if ((await context.RequestServices.GetRequiredService<IIdentityStore>().FindForLoginAsync(name, cancellation).ConfigureAwait(false))?.Principal is not { IsDisabled: false } member)
            {
                return $"There is no member '{name}' who may sign in.";
            }

            RequestPrincipal them = await context.RequestServices.GetRequiredService<Authentication>().ForAsync(member, cancellation).ConfigureAwait(false);
            return LayerAccess.Evaluate(item.Sharing, item.Owner, them.Principal, them.Authorization, item.SharedWith).IsAllowed()
                ? null : $"{member.Name} cannot open this workflow. Share the item with them first.";
        }

        return who.To == "group" && Guid.TryParse(who.Name, out Guid group) && item.Sharing is SharingScope.Private or SharingScope.Group && item.SharedWith?.Contains(group) != true
            ? $"The members of {who.Title ?? who.Name} cannot open this workflow. Share the item with the group first." : null;
    }

    /// <summary>Which of the members and groups a design names cannot open the workflow: said when it is saved.</summary>
    private static async Task<IResult> ReachAsync(HttpContext context, string id, CancellationToken cancellation)
    {
        (WorkflowCaller? caller, _, IResult? refused) = await CallerAsync(context, id, cancellation).ConfigureAwait(false);

        if (caller is null)
        {
            return refused!;
        }

        if (!caller.Edits)
        {
            return Refuse(403, "That is for whoever edits the workflow.");
        }

        List<object> cannot = [];

        foreach (WorkflowAssignee who in caller.Workflow.Templates.SelectMany(t => t.Steps.Where(s => !s.Automatic).Select(s => s.Assign).Append(t.Assign))
            .Where(w => w.To is "member" or "group").DistinctBy(w => (w.To, w.Name)).Take(200))
        {
            if (await UnreachedAsync(context, caller.Item, who, cancellation).ConfigureAwait(false) is { } why)
            {
                cannot.Add(new { to = who.To, name = who.Name, title = who.Title, why });
            }
        }

        return Results.Json(new { cannot });
    }

    private static async Task<WorkflowAssignee> KnownAsync(HttpContext context, WorkflowAssignee sent, CancellationToken cancellation)
    {
        switch (sent.To)
        {
            case "anyone":
                return WorkflowAssignee.Anyone;
            case "member" when sent.Name is { Length: > 0 } name:
                return new WorkflowAssignee("member", await MemberAsync(context, name, cancellation).ConfigureAwait(false));
            case "group" when Guid.TryParse(sent.Name, out Guid id):
                RequestPrincipal current = context.Features.Get<RequestPrincipal>()!;
                GroupSummary? group = (await context.RequestServices.GetRequiredService<IGroupDirectory>()
                    .ListAsync(current.Principal.Id, current.Authorization.Allows(Privilege.AdminManageAllContent), cancellation).ConfigureAwait(false)).FirstOrDefault(g => g.Id == id);
                return group is null ? throw new WorkflowException("You are in no such group.") : new WorkflowAssignee("group", id.ToString("N"), group.Title ?? group.Name);
            default:
                throw new WorkflowException("A job is given to a member, a group or anybody.");
        }
    }

    /// <summary>A member's name as they sign in with it.</summary>
    private static async Task<string> MemberAsync(HttpContext context, string name, CancellationToken cancellation) =>
        (await context.RequestServices.GetRequiredService<IIdentityStore>().FindForLoginAsync(name, cancellation).ConfigureAwait(false))?.Principal is { IsDisabled: false } member
            ? member.Name : throw new WorkflowException($"There is no member '{name}' who may sign in.");

    /// <summary>A place as it was sent; <c>false</c> takes it away, since a null cannot be told from a place that was not sent.</summary>
    private static JsonNode? Node(JsonElement? sent) => sent is { ValueKind: not (JsonValueKind.Null or JsonValueKind.Undefined or JsonValueKind.False) } e ? JsonNode.Parse(e.GetRawText()) : null;

    private static async Task<IResult> CreateAsync(HttpContext context, string id, IAuditLog audit, CancellationToken cancellation)
    {
        (WorkflowCaller? caller, byte[] content, IResult? refused) = await CallerAsync(context, id, cancellation).ConfigureAwait(false);

        if (caller is null)
        {
            return refused!;
        }

        if (!caller.Creates)
        {
            return Refuse(403, "Only the groups the workflow names create jobs in it.");
        }

        if (await ReadAsync<Sent>(context, cancellation).ConfigureAwait(false) is not { Template: { } template } sent)
        {
            return Refuse(400, "Say which template the job is created from.");
        }

        try
        {
            (string? place, string? why) = WorkflowDesk.Location(Node(sent.Location));

            if (why is not null)
            {
                return Refuse(400, why);
            }

            if (sent.Priority is { } priority && !WorkflowDefinition.Priorities.Contains(priority))
            {
                return Refuse(400, "A job's priority is low, medium, high or critical.");
            }

            WorkflowJob made = await WorkflowDesk.CreateAsync(Store(context), id, caller.Workflow, caller.Hash, template,
                new WorkflowDesk.Asked(sent.Title, sent.Priority, Day(sent.Due), sent.Fields ?? [], place,
                    sent.Assigned is { } to ? await AssigneeAsync(context, caller.Item, to, cancellation).ConfigureAwait(false) : null),
                caller.Me, TileFaces.Origin(context), null, null, content, cancellation).ConfigureAwait(false);
            Wake(context, made);
            await AdminEndpoints.AuditAsync(context, audit, "workflow.job.create", id, AdminEndpoints.Detail(new { job = made.State.Number, title = made.State.Title }), succeeded: true, cancellation)
                .ConfigureAwait(false);
            return Results.Json(await WholeAsync(context, made, caller, cancellation).ConfigureAwait(false), statusCode: 201);
        }
        catch (WorkflowException wrong)
        {
            return Refuse(400, wrong.Message);
        }
    }

    /// <summary>Makes a move of a job the caller may make, and answers the job as it then is.</summary>
    private static async Task<IResult> MovedAsync(
        HttpContext context, WorkflowCaller caller, WorkflowJob job, Func<WorkflowJob, WorkflowTemplate, (WorkflowJobState, IReadOnlyList<WorkflowHappening>)> move,
        CancellationToken cancellation)
    {
        try
        {
            WorkflowJob moved = await WorkflowDesk.MoveAsync(Store(context), job, move, cancellation).ConfigureAwait(false);
            Wake(context, moved);
            return Results.Json(await WholeAsync(context, moved, caller, cancellation).ConfigureAwait(false));
        }
        catch (WorkflowException wrong)
        {
            return Refuse(409, wrong.Message);
        }
    }

    /// <summary>Thrown inside a move, which is tried again over a changed job, when the caller may not make it of the job as it is.</summary>
    private static WorkflowException May(string what) => new(what);

    private static async Task<IResult> ChangeAsync(HttpContext context, string id, Guid job, CancellationToken cancellation)
    {
        (WorkflowCaller? caller, WorkflowJob? found, IResult? refused) = await JobAsync(context, id, job, cancellation).ConfigureAwait(false);

        if (caller is null)
        {
            return refused!;
        }

        if (await ReadAsync<Sent>(context, cancellation).ConfigureAwait(false) is not { } sent)
        {
            return Refuse(400, "What was sent cannot be read.");
        }

        (string? place, string? why) = WorkflowDesk.Location(Node(sent.Location));

        if (why is not null)
        {
            return Refuse(400, why);
        }

        try
        {
            WorkflowAssignee? to = sent.Assigned is { } given ? await AssigneeAsync(context, caller.Item, given, cancellation).ConfigureAwait(false) : null;
            DateOnly? due = Day(sent.Due);

            if (sent.Priority is { } p && !WorkflowDefinition.Priorities.Contains(p))
            {
                return Refuse(400, "A job's priority is low, medium, high or critical.");
            }

            return await MovedAsync(context, caller, found!, (j, template) =>
            {
                WorkflowJobState state = j.State;

                if (state.Status is not ("open" or "held"))
                {
                    throw May("The job is over: reopen it to change it.");
                }

                if (!caller.Changes(template, state))
                {
                    throw May("Changing this job is for those who work on it and for the workflow's managers.");
                }

                List<WorkflowChange> said = [];

                if (sent.Title?.Trim() is { Length: > 0 and <= 300 } title && title != state.Title)
                {
                    state = state with { Title = title };
                    said.Add(new("title", title));
                }

                if (sent.Priority is { } priority && priority != state.Priority)
                {
                    state = state with { Priority = priority };
                    said.Add(new("priority", priority));
                }

                if (sent.Due is not null && due != state.Due)
                {
                    state = state with { Due = due };
                    said.Add(new("due", due?.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture)));
                }

                if (to is not null && to != state.Assigned)
                {
                    state = state with { Assigned = to };
                    said.Add(new("owner", to.Title ?? to.Name));
                }

                if (sent.Location is not null && place != state.Location)
                {
                    state = state with { Location = place };
                    said.Add(new("location", place is null ? null : "set"));
                }

                foreach ((string name, string? value) in sent.Fields ?? [])
                {
                    WorkflowField field = template.Fields.FirstOrDefault(f => f.Name == name) ?? throw May($"The job has no field '{name}'.");
                    string? kept = WorkflowEngine.Normal(field, value);

                    if (kept is null && field.Required)
                    {
                        throw May($"{field.Label} may not be left empty.");
                    }

                    if (kept != state.Fields.GetValueOrDefault(name))
                    {
                        state = state with { Fields = kept is null ? state.Fields.Remove(name) : state.Fields.SetItem(name, kept) };
                        said.Add(new("field", kept, field.Label));
                    }
                }

                return (state, said.Count == 0 ? [] : [new WorkflowHappening("changed", caller.Me, null, WorkflowChange.Write(said))]);
            }, cancellation).ConfigureAwait(false);
        }
        catch (WorkflowException wrong)
        {
            return Refuse(400, wrong.Message);
        }
    }

    private static async Task<IResult> StepAsync(HttpContext context, string id, Guid job, string step, string move, CancellationToken cancellation)
    {
        (WorkflowCaller? caller, WorkflowJob? found, IResult? refused) = await JobAsync(context, id, job, cancellation).ConfigureAwait(false);

        if (caller is null)
        {
            return refused!;
        }

        SentText? sent = await ReadAsync<SentText>(context, cancellation).ConfigureAwait(false);
        DateTimeOffset now = DateTimeOffset.UtcNow;
        string? member = null;

        if (move == "give")
        {
            try
            {
                member = (await AssigneeAsync(context, caller.Item, new WorkflowAssignee("member", sent?.Member is { Length: > 0 } named ? named : "?"), cancellation).ConfigureAwait(false)).Name;
            }
            catch (WorkflowException nobody)
            {
                return Refuse(400, nobody.Message);
            }
        }

        bool hasFile = move == "finish" && (await Store(context).FilesAsync(job, cancellation).ConfigureAwait(false)).Count > 0;

        return await MovedAsync(context, caller, found!, (j, template) =>
        {
            WorkflowJobState state = j.State;
            WorkflowAt? at = state.At.FirstOrDefault(a => a.Step == step);
            string name = template.Step(step)?.Name ?? step;

            WorkflowAt Active() => state.Status == "held" ? throw May("The job is on hold: resume it first.")
                : state.Status == "open" && at is { State: "active" } ? at : throw May("The job is no longer at that step: somebody may have finished it.");

            void Does()
            {
                if (at is not null && !caller.Does(template, state, at))
                {
                    throw May(at.Taken is { } other ? $"{other} has taken this step." : "This step is not yours to do.");
                }
            }

            void Manages()
            {
                if (!caller.Manages)
                {
                    throw May("That is for the workflow's managers.");
                }
            }

            (WorkflowJobState, IReadOnlyList<WorkflowHappening>) Take(string? who, string word) =>
                (state with { At = state.At.Replace(Active(), Active() with { Taken = who }) }, [new WorkflowHappening(word, caller.Me, name, word == "given" ? who : null)]);

            switch (move)
            {
                case "finish":
                    Active();
                    Does();
                    return WorkflowEngine.Finish(template, state, step, sent?.Answer, caller.Me, hasFile, skip: false, now);
                case "take":
                    Does();
                    return Active().Taken is { } already && !caller.Manages ? throw May($"{already} has taken this step.") : Take(caller.Me, "taken");
                case "release":
                    Does();
                    return Active().Taken is null ? (state, []) : Take(null, "released");
                case "give":
                    Manages();
                    return Take(member, "given");
                case "retry":
                    return caller.Manages || caller.Steers(state) ? WorkflowEngine.Retry(template, state, step, caller.Me, now) : throw May("Trying a step again is for whoever has the job and for the workflow's managers.");
                case "skip":
                    Manages();
                    return WorkflowEngine.Finish(template, state, step, sent?.Answer, caller.Me, hasFile, skip: true, now);
                case "move":
                    Manages();
                    return state.Status is "open" ? WorkflowEngine.Move(template, state, step, caller.Me, now) : throw May("Reopen the job first.");
                default:
                    throw May("A step is finished, taken, released, given, retried, skipped or moved to.");
            }
        }, cancellation).ConfigureAwait(false);
    }

    private static async Task<IResult> ActAsync(HttpContext context, string id, Guid job, string act, CancellationToken cancellation)
    {
        (WorkflowCaller? caller, WorkflowJob? found, IResult? refused) = await JobAsync(context, id, job, cancellation).ConfigureAwait(false);

        if (caller is null)
        {
            return refused!;
        }

        SentText? sent = await ReadAsync<SentText>(context, cancellation).ConfigureAwait(false);
        string? why = sent?.Text?.Trim() is { Length: > 0 } text ? text[..Math.Min(text.Length, 1000)] : null;

        return await MovedAsync(context, caller, found!, (j, template) =>
        {
            WorkflowJobState state = j.State;

            if (!caller.Steers(state))
            {
                throw May("That is for whoever created the job or has it, and for the workflow's managers.");
            }

            return (act, state.Status) switch
            {
                ("hold", "open") => (state with { Status = "held" }, [new WorkflowHappening("held", caller.Me, null, why)]),
                ("resume", "held") => (state with { Status = "open" }, [new WorkflowHappening("resumed", caller.Me)]),
                ("cancel", "open" or "held") => (state with { Status = "cancelled" }, [new WorkflowHappening("cancelled", caller.Me, null, why)]),
                // A cancelled job goes on where it stood; one that was done stands nowhere, and is put at the step that is asked for.
                ("reopen", "cancelled") when state.At.Count > 0 && sent?.Step is null => (state with { Status = "open" }, [new WorkflowHappening("reopened", caller.Me)]),
                ("reopen", "done" or "cancelled") => Reopened(template, state, sent?.Step ?? template.Start, caller.Me),
                _ => throw May(state.Status switch { "open" => "The job is open.", "held" => "The job is on hold.", "done" => "The job is done.", _ => "The job is cancelled." }),
            };
        }, cancellation).ConfigureAwait(false);
    }

    private static (WorkflowJobState, IReadOnlyList<WorkflowHappening>) Reopened(WorkflowTemplate template, WorkflowJobState state, string step, string by)
    {
        (WorkflowJobState job, IReadOnlyList<WorkflowHappening> happened) = WorkflowEngine.Move(template, state, step, by, DateTimeOffset.UtcNow);
        return (job, [new WorkflowHappening("reopened", by), .. happened]);
    }

    private static async Task<IResult> DeleteAsync(HttpContext context, string id, Guid job, IAuditLog audit, CancellationToken cancellation)
    {
        (WorkflowCaller? caller, WorkflowJob? found, IResult? refused) = await JobAsync(context, id, job, cancellation).ConfigureAwait(false);

        if (caller is null)
        {
            return refused!;
        }

        if (!caller.Manages)
        {
            return Refuse(403, "Removing a job is for the workflow's managers. It can be cancelled instead.");
        }

        await Store(context).DeleteAsync(job, cancellation).ConfigureAwait(false);
        await AdminEndpoints.AuditAsync(context, audit, "workflow.job.delete", id, AdminEndpoints.Detail(new { job = found!.State.Number, title = found.State.Title }), succeeded: true, cancellation)
            .ConfigureAwait(false);
        return Results.Json(new { success = true });
    }

    private static async Task<IResult> CommentAsync(HttpContext context, string id, Guid job, CancellationToken cancellation)
    {
        (WorkflowCaller? caller, WorkflowJob? found, IResult? refused) = await JobAsync(context, id, job, cancellation).ConfigureAwait(false);

        if (caller is null)
        {
            return refused!;
        }

        if ((await ReadAsync<SentText>(context, cancellation).ConfigureAwait(false))?.Text?.Trim() is not { Length: > 0 and <= LongestComment } text)
        {
            return Refuse(400, "A comment is 1 to 10,000 characters.");
        }

        await Store(context).SayAsync(job, new WorkflowHappening("comment", caller.Me, null, text), cancellation).ConfigureAwait(false);
        return Results.Json(await WholeAsync(context, found!, caller, cancellation).ConfigureAwait(false));
    }

    private static async Task<IResult> AddFileAsync(HttpContext context, string id, Guid job, CancellationToken cancellation)
    {
        (WorkflowCaller? caller, WorkflowJob? found, IResult? refused) = await JobAsync(context, id, job, cancellation).ConfigureAwait(false);

        if (caller is null)
        {
            return refused!;
        }

        if (!caller.Changes(WorkflowDefinition.Snapshot(found!.Template), found.State))
        {
            return Refuse(403, "Adding files is for those who work on the job and for the workflow's managers.");
        }

        if (!context.Request.HasFormContentType || (await context.Request.ReadFormAsync(cancellation).ConfigureAwait(false)).Files.GetFile("file") is not { Length: > 0 } sent)
        {
            return Refuse(400, "Choose a file that is not empty.");
        }

        if (sent.Length > LargestFile)
        {
            return Refuse(413, "A job's file is at most 25 MB.");
        }

        IWorkflowStore store = Store(context);

        if ((await store.FilesAsync(job, cancellation).ConfigureAwait(false)).Count >= MostFiles)
        {
            return Refuse(409, $"A job has at most {MostFiles} files.");
        }

        byte[] bytes = new byte[sent.Length];
        await using Stream stream = sent.OpenReadStream();
        await stream.ReadExactlyAsync(bytes, cancellation).ConfigureAwait(false);
        string name = new([.. Path.GetFileName(sent.FileName.Replace('\\', '/')).Where(c => !char.IsControl(c))]);
        name = name.Length == 0 ? "file" : name.Length > 200 ? name[^200..] : name;
        await store.AddFileAsync(job, new WorkflowFile(Guid.NewGuid(), name, bytes.Length, caller.Me, DateTimeOffset.UtcNow), bytes, cancellation).ConfigureAwait(false);
        await store.SayAsync(job, new WorkflowHappening("file", caller.Me, null, name), cancellation).ConfigureAwait(false);
        return Results.Json(await WholeAsync(context, found, caller, cancellation).ConfigureAwait(false));
    }

    private static async Task<IResult> FileAsync(HttpContext context, string id, Guid job, Guid file, CancellationToken cancellation)
    {
        (WorkflowCaller? caller, _, IResult? refused) = await JobAsync(context, id, job, cancellation).ConfigureAwait(false);

        if (caller is null)
        {
            return refused!;
        }

        IWorkflowStore store = Store(context);
        WorkflowFile? named = (await store.FilesAsync(job, cancellation).ConfigureAwait(false)).FirstOrDefault(f => f.Id == file);

        // Always a download, whatever it is: what somebody added must not be opened as a page of this server.
        return named is not null && await store.FileAsync(job, file, cancellation).ConfigureAwait(false) is { } content
            ? Results.File(content, "application/octet-stream", named.Name)
            : Refuse(404, "There is no such file.");
    }

    private static async Task<IResult> DeleteFileAsync(HttpContext context, string id, Guid job, Guid file, CancellationToken cancellation)
    {
        (WorkflowCaller? caller, WorkflowJob? found, IResult? refused) = await JobAsync(context, id, job, cancellation).ConfigureAwait(false);

        if (caller is null)
        {
            return refused!;
        }

        IWorkflowStore store = Store(context);

        if ((await store.FilesAsync(job, cancellation).ConfigureAwait(false)).FirstOrDefault(f => f.Id == file) is not { } named)
        {
            return Refuse(404, "There is no such file.");
        }

        if (!caller.Manages && !string.Equals(named.By, caller.Me, StringComparison.OrdinalIgnoreCase))
        {
            return Refuse(403, $"{named.By} added this file, and it is theirs to remove.");
        }

        await store.DeleteFileAsync(job, file, cancellation).ConfigureAwait(false);
        await store.SayAsync(job, new WorkflowHappening("unfile", caller.Me, null, named.Name), cancellation).ConfigureAwait(false);
        return Results.Json(await WholeAsync(context, found!, caller, cancellation).ConfigureAwait(false));
    }
}
