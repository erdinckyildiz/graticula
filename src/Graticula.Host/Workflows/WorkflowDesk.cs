using System;
using System.Collections.Generic;
using System.Collections.Immutable;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Threading;
using System.Threading.Tasks;
using Graticula.Platform.Catalog;
using Graticula.Platform.Identity;
using Microsoft.Extensions.DependencyInjection;

namespace Graticula.Host.Workflows;

/// <summary>What a caller may do in a workflow — ADR-387 §5.3.</summary>
/// <param name="Item">The workflow's item.</param>
/// <param name="Workflow">What it holds.</param>
/// <param name="Hash">The hash of its content.</param>
/// <param name="Me">Who is asking.</param>
/// <param name="Manages">Whether they manage every job.</param>
/// <param name="Creates">Whether they create jobs.</param>
/// <param name="Edits">Whether they change the workflow itself.</param>
/// <param name="Groups">The groups they are in.</param>
internal sealed record WorkflowCaller(
    Document Item, WorkflowDefinition Workflow, string Hash, string Me, bool Manages, bool Creates, bool Edits, IReadOnlyCollection<Guid> Groups)
{
    /// <summary>The keys by which a job waits on the caller: by name, by group, or on anybody.</summary>
    public string[] Keys => Manages ? [.. KeysOf(Me, Groups), "!"] : KeysOf(Me, Groups);

    public static string[] KeysOf(string me, IEnumerable<Guid> groups) => ["m:" + me.ToLowerInvariant(), "*", .. groups.Select(g => "g:" + g.ToString("N"))];

    private bool Is(string? name) => string.Equals(name, Me, StringComparison.OrdinalIgnoreCase);

    /// <summary>Whether somebody is one something was given to.</summary>
    public bool Holds(WorkflowAssignee who, WorkflowJobState job) => who.To switch
    {
        "anyone" => true,
        "member" => Is(who.Name),
        "group" => Guid.TryParse(who.Name, out Guid id) && Groups.Contains(id),
        "creator" => Is(job.Creator),
        "owner" => job.Assigned.To == "owner" || Holds(job.Assigned, job),
        _ => false,
    };

    /// <summary>Whether the caller may do a step the job is at.</summary>
    public bool Does(WorkflowTemplate template, WorkflowJobState job, WorkflowAt at) =>
        Manages || (at.Taken is { } taken ? Is(taken) : template.Step(at.Step) is { Automatic: false } step && Holds(step.Assign, job));

    /// <summary>Whether the caller may change what the job says: its fields, its place, its files.</summary>
    public bool Changes(WorkflowTemplate template, WorkflowJobState job) =>
        Manages || Is(job.Creator) || (job.Assigned.To is not "anyone" && Holds(job.Assigned, job)) || job.At.Any(a => a.State == "active" && Does(template, job, a));

    /// <summary>Whether the caller may hold, resume or cancel the job.</summary>
    public bool Steers(WorkflowJobState job) => Manages || Is(job.Creator) || (job.Assigned.To is not "anyone" && Holds(job.Assigned, job));
}

/// <summary>What the endpoints and the runner both do with jobs — ADR-387.</summary>
internal static class WorkflowDesk
{
    /// <summary>How many jobs one after another may have created each other.</summary>
    private const int Deepest = 10;

    /// <summary>The hash a workflow's content is known by.</summary>
    public static string Hash(byte[] content) => Convert.ToHexStringLower(SHA256.HashData(content));

    /// <summary>Why a workflow's text is not a workflow, or null: for one, and for every other kind.</summary>
    public static string? Refusal(DocumentKind kind, string text) => Documents.IsWorkflow(kind) ? WorkflowDefinition.Read(text).Why : null;

    /// <summary>Remembers who saved a workflow, with whose rights the server then does its steps (§5.4). Nobody, when a synchronisation wrote it.</summary>
    public static async Task SavedAsync(Microsoft.AspNetCore.Http.HttpContext context, Document item, byte[] content, CancellationToken cancellation)
    {
        if (Documents.IsWorkflow(item.Kind) && !context.Items.ContainsKey(Authentication.SynchronisingKey)
            && context.Features.Get<RequestPrincipal>()?.Principal is { IsAnonymous: false } me)
        {
            await context.RequestServices.GetRequiredService<IWorkflowStore>().SavedAsync(item.Id, me.Id, Hash(content), cancellation).ConfigureAwait(false);
        }
    }

    /// <summary>Changes a job, and again over what somebody else changed meanwhile.</summary>
    /// <exception cref="WorkflowException">The move cannot be made.</exception>
    public static async Task<WorkflowJob> MoveAsync(
        IWorkflowStore store, WorkflowJob job, Func<WorkflowJob, WorkflowTemplate, (WorkflowJobState Job, IReadOnlyList<WorkflowHappening> Happened)> move,
        CancellationToken cancellation)
    {
        WorkflowTemplate template = WorkflowDefinition.Snapshot(job.Template);

        for (int again = 0; again < 8; again++)
        {
            (WorkflowJobState state, IReadOnlyList<WorkflowHappening> happened) = move(job, template);

            if (await store.SaveAsync(job, state, happened, cancellation).ConfigureAwait(false))
            {
                return await store.FindAsync(job.Id, cancellation).ConfigureAwait(false) ?? job;
            }

            job = await store.FindAsync(job.Id, cancellation).ConfigureAwait(false) ?? throw new WorkflowException("The job was removed.");
        }

        throw new WorkflowException("The job is being changed by others at the same moment. Try again.");
    }

    /// <summary>What a new job is asked with.</summary>
    /// <param name="Title">Its title, or null for the template's name and its number.</param>
    /// <param name="Priority">Its priority, or null for the template's.</param>
    /// <param name="Due">When it is due, or null for the template's.</param>
    /// <param name="Fields">What was filled in.</param>
    /// <param name="Location">Where it is.</param>
    /// <param name="Assigned">Whose it is, or null for the template's.</param>
    public sealed record Asked(string? Title, string? Priority, DateOnly? Due, IReadOnlyDictionary<string, string?> Fields, string? Location, WorkflowAssignee? Assigned);

    /// <summary>Creates a job of a template and puts it at its first step.</summary>
    /// <exception cref="WorkflowException">It cannot be created so.</exception>
    public static async Task<WorkflowJob> CreateAsync(
        IWorkflowStore store, string item, WorkflowDefinition workflow, string hash, string templateId, Asked asked, string by, string origin, WorkflowJob? parent,
        Guid? id, byte[] content, CancellationToken cancellation)
    {
        WorkflowTemplate template = workflow.Template(templateId) ?? throw new WorkflowException("There is no such template in this workflow.");

        if (parent is not null && await DepthAsync(store, parent, cancellation).ConfigureAwait(false) >= Deepest)
        {
            throw new WorkflowException($"Jobs that create jobs may go {Deepest} deep and no deeper.");
        }

        ImmutableDictionary<string, string>.Builder fields = ImmutableDictionary.CreateBuilder<string, string>();

        foreach (WorkflowField field in template.Fields)
        {
            if (WorkflowEngine.Normal(field, asked.Fields.GetValueOrDefault(field.Name)) is { } value)
            {
                fields[field.Name] = value;
            }
            else if (field.Required)
            {
                throw new WorkflowException($"{field.Label} is needed to create the job.");
            }
        }

        DateTimeOffset now = DateTimeOffset.UtcNow;
        string? title = string.IsNullOrWhiteSpace(asked.Title) ? null : asked.Title.Trim();
        WorkflowJobState state = new(0, title is { Length: > 300 } ? title[..300] : title ?? string.Empty, "open", asked.Priority ?? template.Priority, by,
            asked.Assigned ?? template.Assign, asked.Due ?? (template.DueDays is { } days ? DateOnly.FromDateTime(now.UtcDateTime).AddDays(days) : null),
            fields.ToImmutable(), ImmutableDictionary<string, string>.Empty, asked.Location, []);
        // The template as it is written, not as it was read: what a later version understands in it is not lost.
        string snapshot = JsonNode.Parse(content)!["templates"]!.AsArray().First(t => (string?)t!["id"] == templateId)!.ToJsonString();
        WorkflowJob job = new(id ?? Guid.NewGuid(), item, templateId, snapshot, await store.AuthorAsync(item, hash, cancellation).ConfigureAwait(false), state,
            parent?.Id, origin, 1, now, now, null);

        return await store.CreateAsync(job, numbered => WorkflowEngine.Start(
            template, numbered.Title.Length > 0 ? numbered : numbered with { Title = $"{template.Name} {numbered.Number}" }, by, now), cancellation).ConfigureAwait(false);
    }

    private static async Task<int> DepthAsync(IWorkflowStore store, WorkflowJob job, CancellationToken cancellation)
    {
        int depth = 1;

        for (WorkflowJob? above = job; depth <= Deepest && above?.Parent is { } next; depth++)
        {
            above = await store.FindAsync(next, cancellation).ConfigureAwait(false);
        }

        return depth;
    }

    /// <summary>A GeoJSON geometry as it is kept, or why it is not one: a point, a line or a polygon in longitude and latitude.</summary>
    public static (string? Kept, string? Why) Location(JsonNode? sent)
    {
        if (sent is null)
        {
            return (null, null);
        }

        const string Wrong = "A job's place is a GeoJSON Point, LineString or Polygon in longitude and latitude.";

        try
        {
            string type = sent["type"]!.GetValue<string>();
            JsonArray coordinates = sent["coordinates"]!.AsArray();

            static JsonArray Pair(JsonNode? node)
            {
                JsonArray pair = node!.AsArray();
                double x = pair[0]!.GetValue<double>(), y = pair[1]!.GetValue<double>();
                return double.IsFinite(x) && double.IsFinite(y) && Math.Abs(x) <= 180 && Math.Abs(y) <= 90 ? [Math.Round(x, 7), Math.Round(y, 7)] : throw new FormatException();
            }

            static JsonArray Line(JsonNode? node, int least)
            {
                JsonArray line = node!.AsArray();
                return line.Count >= least && line.Count <= 5000 ? [.. line.Select(Pair)] : throw new FormatException();
            }

            JsonArray kept = type switch
            {
                "Point" => Pair(coordinates),
                "LineString" => Line(coordinates, 2),
                "Polygon" when coordinates.Count is > 0 and <= 100 => [.. coordinates.Select(r => Line(r, 4))],
                _ => throw new FormatException(),
            };

            return (new JsonObject { ["type"] = type, ["coordinates"] = kept }.ToJsonString(), null);
        }
        catch (Exception wrong) when (wrong is InvalidOperationException or FormatException or NullReferenceException or ArgumentOutOfRangeException)
        {
            return (null, Wrong);
        }
    }
}
