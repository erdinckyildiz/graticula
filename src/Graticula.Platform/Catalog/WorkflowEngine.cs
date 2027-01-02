using System;
using System.Collections.Generic;
using System.Collections.Immutable;
using System.Globalization;
using System.Linq;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;

namespace Graticula.Platform.Catalog;

/// <summary>A step a job is at — ADR-387 §5.2.</summary>
/// <param name="Step">The step's id in the job's template.</param>
/// <param name="State">
/// <c>active</c>, a person's to do; <c>waiting</c>, for the other ways to it to end; <c>working</c>, the server's to do; or
/// <c>failed</c>, which the server could not do.
/// </param>
/// <param name="Since">When it came to be so.</param>
/// <param name="By">Whose move led here.</param>
/// <param name="Taken">The member who took it, or null.</param>
/// <param name="Handle">What the server goes on with: a geoprocessing job's address, a notebook run's id, or null.</param>
/// <param name="Why">Why it failed, or null.</param>
public sealed record WorkflowAt(
    string Step, string State, DateTimeOffset Since, string By, string? Taken = null, string? Handle = null, string? Why = null);

/// <summary>A job as its moves see it.</summary>
/// <param name="Number">Its number within the workflow.</param>
/// <param name="Title">Its title.</param>
/// <param name="Status"><c>open</c>, <c>held</c>, <c>done</c> or <c>cancelled</c>.</param>
/// <param name="Priority">Its priority.</param>
/// <param name="Creator">Who created it.</param>
/// <param name="Assigned">Whose it is.</param>
/// <param name="Due">When it is due, or null.</param>
/// <param name="Fields">What was filled in, by the field's name.</param>
/// <param name="Answers">What was answered, by the step's id.</param>
/// <param name="Location">Where it is, a GeoJSON geometry in longitude and latitude, or null.</param>
/// <param name="At">The steps it is at.</param>
public sealed record WorkflowJobState(
    int Number, string Title, string Status, string Priority, string Creator, WorkflowAssignee Assigned, DateOnly? Due,
    ImmutableDictionary<string, string> Fields, ImmutableDictionary<string, string> Answers, string? Location, ImmutableList<WorkflowAt> At);

/// <summary>Something that happened to a job.</summary>
/// <param name="Kind">
/// <c>created</c>, <c>started</c>, <c>finished</c>, <c>answered</c>, <c>failed</c>, <c>retried</c>, <c>skipped</c>, <c>moved</c>, <c>set</c>,
/// <c>done</c>, or one a person does to the job itself.
/// </param>
/// <param name="By">Who, or empty for the server.</param>
/// <param name="Step">The step's name, or null.</param>
/// <param name="Text">What else is to be said, or null.</param>
public sealed record WorkflowHappening(string Kind, string By, string? Step = null, string? Text = null);

/// <summary>One thing changed of a job, as its history keeps it: apart, so that a page says it in its reader's language.</summary>
/// <param name="What"><c>title</c>, <c>priority</c>, <c>due</c>, <c>owner</c>, <c>location</c> or <c>field</c>.</param>
/// <param name="Value">What it became, or null for nothing.</param>
/// <param name="Label">A field's label.</param>
public sealed record WorkflowChange(string What, string? Value, string? Label = null)
{
    /// <summary>Changes as a history's text.</summary>
    /// <param name="changes">The changes.</param>
    /// <returns>A JSON array.</returns>
    public static string Write(IEnumerable<WorkflowChange> changes)
    {
        ArgumentNullException.ThrowIfNull(changes);
        return new JsonArray([.. changes.Select(c => new JsonObject
        {
            ["what"] = c.What, ["value"] = c.Value is { Length: > 200 } ? c.Value[..200] + "…" : c.Value, ["label"] = c.Label,
        })]).ToJsonString();
    }
}

/// <summary>
/// How a job moves through its steps — ADR-387 §5.2. No store, no clock and no request: a state and a move give the next state and
/// what happened, which is what makes every way through a workflow testable by itself.
/// </summary>
public static partial class WorkflowEngine
{
    /// <summary>Most steps taken by the server alone in one move, against a template that reads as finite and is not.</summary>
    private const int MostAlone = 500;

    /// <summary>Puts a new job at its first step.</summary>
    /// <param name="template">Its template.</param>
    /// <param name="job">The job, at no step.</param>
    /// <param name="by">Who created it.</param>
    /// <param name="now">When.</param>
    /// <returns>The job, and what happened.</returns>
    public static (WorkflowJobState Job, IReadOnlyList<WorkflowHappening> Happened) Start(
        WorkflowTemplate template, WorkflowJobState job, string by, DateTimeOffset now)
    {
        ArgumentNullException.ThrowIfNull(template);
        ArgumentNullException.ThrowIfNull(job);
        List<WorkflowHappening> happened = [new("created", by)];
        return (Settle(template, Arrive(template, job, template.Start, by, now, happened), by, now, happened), happened);
    }

    /// <summary>Ends a step a job is at, and goes on to what follows.</summary>
    /// <param name="template">The job's template.</param>
    /// <param name="job">The job.</param>
    /// <param name="step">The step's id.</param>
    /// <param name="answer">The answer to a question, or null.</param>
    /// <param name="by">Who ends it, or empty for the server.</param>
    /// <param name="hasFile">Whether a file was added to the job.</param>
    /// <param name="skip">Whether it is passed over by a manager and need not be complete.</param>
    /// <param name="now">When.</param>
    /// <returns>The job, and what happened.</returns>
    public static (WorkflowJobState Job, IReadOnlyList<WorkflowHappening> Happened) Finish(
        WorkflowTemplate template, WorkflowJobState job, string step, string? answer, string by, bool hasFile, bool skip, DateTimeOffset now)
    {
        ArgumentNullException.ThrowIfNull(template);
        ArgumentNullException.ThrowIfNull(job);
        (WorkflowStep what, WorkflowAt at) = Current(template, job, step);
        List<WorkflowHappening> happened = [];
        List<WorkflowPath> after = [.. template.After(step)];
        bool person = !what.Automatic;

        if (at.State == "waiting")
        {
            throw new WorkflowException($"“{what.Name}” waits for the other steps before it.");
        }

        if (what.Kind == "question")
        {
            after = [.. after.Where(p => p.Label == answer)];

            if (after.Count == 0)
            {
                throw new WorkflowException($"Choose one of the answers of “{what.Name}”.");
            }

            job = job with { Answers = job.Answers.SetItem(step, answer!) };
        }

        if (person && !skip)
        {
            string[] empty = [.. what.Needs.Where(n => !job.Fields.ContainsKey(n)).Select(n => template.Fields.First(f => f.Name == n).Label)];

            if (empty.Length > 0)
            {
                throw new WorkflowException($"Fill in first: {string.Join(", ", empty)}.");
            }

            if (what.NeedsFile && !hasFile)
            {
                throw new WorkflowException($"“{what.Name}” needs a file: add one first.");
            }

            if (what.Kind == "location" && job.Location is null)
            {
                throw new WorkflowException("Say where the job is first.");
            }
        }

        if (what.Kind == "decide")
        {
            after = Decided(job, after) is { } way ? [way] : throw new WorkflowException($"No path from “{what.Name}” fits this job.");
        }

        happened.Add(skip ? new("skipped", by, what.Name) : answer is not null && what.Kind == "question" ? new("answered", by, what.Name, answer) : new("finished", by, what.Name));
        job = job with { At = job.At.RemoveAll(a => a.Step == step) };

        foreach (WorkflowPath path in after)
        {
            job = Arrive(template, job, path.To, by.Length > 0 ? by : at.By, now, happened);
        }

        return (Settle(template, job, by.Length > 0 ? by : at.By, now, happened), happened);
    }

    /// <summary>Says that the server could not do a step.</summary>
    /// <param name="template">The job's template.</param>
    /// <param name="job">The job.</param>
    /// <param name="step">The step's id.</param>
    /// <param name="why">Why.</param>
    /// <param name="now">When.</param>
    /// <returns>The job, and what happened.</returns>
    public static (WorkflowJobState Job, IReadOnlyList<WorkflowHappening> Happened) Fail(
        WorkflowTemplate template, WorkflowJobState job, string step, string why, DateTimeOffset now)
    {
        ArgumentNullException.ThrowIfNull(template);
        ArgumentNullException.ThrowIfNull(job);
        (WorkflowStep what, WorkflowAt at) = Current(template, job, step);
        return (job with { At = job.At.Replace(at, at with { State = "failed", Why = why, Since = now, Handle = null }) }, [new("failed", string.Empty, what.Name, why)]);
    }

    /// <summary>Has the server do a step again that failed.</summary>
    /// <param name="template">The job's template.</param>
    /// <param name="job">The job.</param>
    /// <param name="step">The step's id.</param>
    /// <param name="by">Who asks.</param>
    /// <param name="now">When.</param>
    /// <returns>The job, and what happened.</returns>
    public static (WorkflowJobState Job, IReadOnlyList<WorkflowHappening> Happened) Retry(
        WorkflowTemplate template, WorkflowJobState job, string step, string by, DateTimeOffset now)
    {
        ArgumentNullException.ThrowIfNull(template);
        ArgumentNullException.ThrowIfNull(job);
        (WorkflowStep what, WorkflowAt at) = Current(template, job, step);

        if (at.State != "failed")
        {
            throw new WorkflowException($"“{what.Name}” has not failed.");
        }

        List<WorkflowHappening> happened = [new("retried", by, what.Name)];
        job = job with { At = job.At.Replace(at, new WorkflowAt(step, "working", now, by)) };
        return (Settle(template, job, by, now, happened), happened);
    }

    /// <summary>Puts a job at one step and at no other: what a manager does when it went the wrong way.</summary>
    /// <param name="template">The job's template.</param>
    /// <param name="job">The job.</param>
    /// <param name="step">The step's id.</param>
    /// <param name="by">Who.</param>
    /// <param name="now">When.</param>
    /// <returns>The job, and what happened.</returns>
    public static (WorkflowJobState Job, IReadOnlyList<WorkflowHappening> Happened) Move(
        WorkflowTemplate template, WorkflowJobState job, string step, string by, DateTimeOffset now)
    {
        ArgumentNullException.ThrowIfNull(template);
        ArgumentNullException.ThrowIfNull(job);
        WorkflowStep what = template.Step(step) ?? throw new WorkflowException("There is no such step.");
        List<WorkflowHappening> happened = [new("moved", by, what.Name)];
        job = job with { Status = "open", At = [] };
        return (Settle(template, Arrive(template, job, step, by, now, happened, say: false), by, now, happened), happened);
    }

    private static (WorkflowStep Step, WorkflowAt At) Current(WorkflowTemplate template, WorkflowJobState job, string step) =>
        job.Status == "open" && job.At.FirstOrDefault(a => a.Step == step) is { } at && template.Step(step) is { } what
            ? (what, at)
            : throw new WorkflowException(job.Status switch
            {
                "held" => "The job is on hold: resume it first.",
                "done" => "The job is done.",
                "cancelled" => "The job was cancelled.",
                _ => "The job is no longer at that step: somebody may have finished it.",
            });

    private static WorkflowJobState Arrive(
        WorkflowTemplate template, WorkflowJobState job, string step, string by, DateTimeOffset now, List<WorkflowHappening> happened, bool say = true)
    {
        // A way that names no step ends there; two ways to a step that does not wait for both are one arrival, for it is being done already.
        if (step.Length == 0 || job.At.Any(a => a.Step == step))
        {
            return job;
        }

        WorkflowStep what = template.Step(step)!;
        string state = what.Join ? "waiting" : what.Automatic ? "working" : "active";

        if (state == "active" && say)
        {
            happened.Add(new("started", by, what.Name));
        }

        return job with { At = job.At.Add(new WorkflowAt(step, state, now, by)) };
    }

    /// <summary>Lets go the steps that waited long enough, does what the server does without leaving the store, and ends what is over.</summary>
    private static WorkflowJobState Settle(WorkflowTemplate template, WorkflowJobState job, string by, DateTimeOffset now, List<WorkflowHappening> happened)
    {
        for (int alone = 0; alone < MostAlone; alone++)
        {
            if (Released(template, job) is { } let)
            {
                WorkflowStep what = template.Step(let.Step)!;
                job = job with { At = job.At.Replace(let, let with { State = what.Automatic ? "working" : "active", Since = now }) };

                if (!what.Automatic)
                {
                    happened.Add(new("started", let.By, what.Name));
                }

                continue;
            }

            if (job.At.FirstOrDefault(a => a.State == "working" && !WorkflowDefinition.OutwardKinds.Contains(template.Step(a.Step)!.Kind)) is not { } mine)
            {
                break;
            }

            WorkflowStep step = template.Step(mine.Step)!;
            List<WorkflowPath> after = [.. template.After(step.Id)];

            if (step.Kind == "decide")
            {
                if (Decided(job, after) is not { } way)
                {
                    string why = "No path from this step fits the job.";
                    job = job with { At = job.At.Replace(mine, mine with { State = "failed", Why = why }) };
                    happened.Add(new("failed", string.Empty, step.Name, why));
                    continue;
                }

                after = [way];
                happened.Add(new("decided", string.Empty, step.Name, template.Step(way.To)?.Name));
            }
            else
            {
                try
                {
                    job = Set(template, job, step, now, happened);
                }
                catch (WorkflowException wrong)
                {
                    job = job with { At = job.At.Replace(mine, mine with { State = "failed", Why = wrong.Message }) };
                    happened.Add(new("failed", string.Empty, step.Name, wrong.Message));
                    continue;
                }
            }

            job = job with { At = job.At.RemoveAll(a => a.Step == step.Id) };

            foreach (WorkflowPath path in after)
            {
                job = Arrive(template, job, path.To, mine.By, now, happened);
            }
        }

        if (job.At.Count == 0 && job.Status == "open")
        {
            job = job with { Status = "done" };
            happened.Add(new("done", by));
        }

        return job;
    }

    /// <summary>A step that waited and that nothing the job is at can still come to; or, when all wait for one another, the first.</summary>
    private static WorkflowAt? Released(WorkflowTemplate template, WorkflowJobState job)
    {
        List<WorkflowAt> waiting = [.. job.At.Where(a => a.State == "waiting")];

        return waiting.FirstOrDefault(w => !job.At.Any(a => a.Step != w.Step && template.Reaches(a.Step, w.Step)))
            ?? (waiting.Count > 0 && waiting.Count == job.At.Count ? waiting[0] : null);
    }

    private static WorkflowPath? Decided(WorkflowJobState job, List<WorkflowPath> after) =>
        after.FirstOrDefault(p => p.When is { } when && Holds(job, when)) ?? after.FirstOrDefault(p => p.When is null);

    /// <summary>Whether a condition holds of a job.</summary>
    /// <param name="job">The job.</param>
    /// <param name="when">The condition.</param>
    /// <returns>Whether it does.</returns>
    public static bool Holds(WorkflowJobState job, WorkflowCondition when)
    {
        ArgumentNullException.ThrowIfNull(job);
        ArgumentNullException.ThrowIfNull(when);
        string value = Property(job, when.Property);

        if (when.Is is "empty" or "filled")
        {
            return (value.Length == 0) == (when.Is == "empty");
        }

        if (when.Is == "contains")
        {
            return value.Contains(when.Value, StringComparison.OrdinalIgnoreCase);
        }

        int order;

        if (when.Property == "job.priority")
        {
            order = Rank(value).CompareTo(Rank(when.Value));
        }
        else if (Decimal(value, out decimal a) && Decimal(when.Value, out decimal b))
        {
            order = a.CompareTo(b);
        }
        else if (when.Is is not ("=" or "!=") && (value.Length == 0 || when.Value.Length == 0))
        {
            return false; // Nothing is neither more nor less than something.
        }
        else
        {
            order = string.Compare(value, when.Value, StringComparison.OrdinalIgnoreCase);
        }

        return when.Is switch
        {
            "=" => order == 0,
            "!=" => order != 0,
            "<" => order < 0,
            "<=" => order <= 0,
            ">" => order > 0,
            _ => order >= 0,
        };
    }

    private static bool Decimal(string text, out decimal value) => decimal.TryParse(text, NumberStyles.Float, CultureInfo.InvariantCulture, out value);

    private static int Rank(string priority) => WorkflowDefinition.Priorities.ToList().IndexOf(priority);

    private static string Property(WorkflowJobState job, string name)
    {
        int dot = name.IndexOf('.', StringComparison.Ordinal);
        string rest = name[(dot + 1)..];

        return name[..Math.Max(dot, 0)] switch
        {
            "field" => job.Fields.GetValueOrDefault(rest, string.Empty),
            "answer" => job.Answers.GetValueOrDefault(rest, string.Empty),
            "location" => Place(job.Location, rest),
            "job" => rest switch
            {
                "number" => job.Number.ToString(CultureInfo.InvariantCulture),
                "title" => job.Title,
                "priority" => job.Priority,
                "status" => job.Status,
                "creator" => job.Creator,
                "owner" => job.Assigned.To == "member" ? job.Assigned.Name! : job.Assigned.Title ?? string.Empty,
                "due" => job.Due?.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture) ?? string.Empty,
                _ => string.Empty,
            },
            _ => string.Empty,
        };
    }

    private static string Place(string? geometry, string part)
    {
        if (geometry is null || JsonNode.Parse(geometry) is not JsonObject shape)
        {
            return string.Empty;
        }

        if (part == "geojson")
        {
            return shape.ToJsonString();
        }

        // A point's own place, and the middle of the box around anything larger.
        List<double> numbers = [];
        Numbers(shape["coordinates"], numbers);
        int at = part == "x" ? 0 : part == "y" ? 1 : -1;

        if (at < 0 || numbers.Count < 2)
        {
            return string.Empty;
        }

        double[] mine = [.. numbers.Where((_, i) => i % 2 == at)];
        return ((mine.Min() + mine.Max()) / 2).ToString("0.######", CultureInfo.InvariantCulture);
    }

    private static void Numbers(JsonNode? node, List<double> into)
    {
        if (node is not JsonArray array)
        {
            return;
        }

        if (array.Count > 0 && array[0] is JsonValue)
        {
            into.Add(array[0]!.GetValue<double>());
            into.Add(array[1]!.GetValue<double>());
            return;
        }

        foreach (JsonNode? inner in array)
        {
            Numbers(inner, into);
        }
    }

    /// <summary>Writes a job's properties where <c>{{…}}</c> names them; one there is not is written as nothing.</summary>
    /// <param name="text">The text.</param>
    /// <param name="job">The job.</param>
    /// <param name="address">Whether it is written into an address, so that a value is one part of it and never more of it.</param>
    /// <returns>The text filled in.</returns>
    /// <param name="template">For words that people read, the template whose labels stand for the fields that are still empty: a hole in a sentence says nothing.</param>
    public static string Fill(string text, WorkflowJobState job, bool address = false, WorkflowTemplate? template = null)
    {
        ArgumentNullException.ThrowIfNull(text);
        ArgumentNullException.ThrowIfNull(job);

        return Token().Replace(text, m =>
        {
            string name = m.Groups[1].Value, value = Property(job, name);

            if (value.Length == 0 && name.StartsWith("field.", StringComparison.Ordinal) && template?.Fields.FirstOrDefault(f => f.Name == name[6..]) is { } empty)
            {
                value = empty.Label;
            }

            return address ? Uri.EscapeDataString(value) : value;
        });
    }

    private static WorkflowJobState Set(WorkflowTemplate template, WorkflowJobState job, WorkflowStep step, DateTimeOffset now, List<WorkflowHappening> happened)
    {
        List<WorkflowChange> said = [];
        WorkflowJobState was = job; // Every value is worked out from the job as it came to the step, whatever order they are written in.

        foreach ((string property, JsonNode? node) in step.Settings["values"] as JsonObject ?? [])
        {
            string value = Fill(node!.GetValue<string>(), was).Trim();

            switch (property)
            {
                case "job.title" when value.Length > 0:
                    job = job with { Title = value.Length > 300 ? value[..300] : value };
                    break;
                case "job.priority":
                    job = WorkflowDefinition.Priorities.Contains(value) ? job with { Priority = value } : throw new WorkflowException($"“{value}” is not a priority.");
                    break;
                case "job.owner":
                    job = job with { Assigned = value.Length == 0 ? WorkflowAssignee.Anyone : new WorkflowAssignee("member", value) };
                    break;
                case "job.due":
                    job = job with
                    {
                        Due = value.Length == 0 ? null
                            : int.TryParse(value, NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture, out int days) && Math.Abs(days) <= 3650
                                ? DateOnly.FromDateTime(now.UtcDateTime).AddDays(days)
                            : DateOnly.TryParseExact(value, "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out DateOnly day) ? day
                            : throw new WorkflowException($"“{value}” is neither a date nor a number of days."),
                    };
                    break;
                default:
                    if (property.StartsWith("field.", StringComparison.Ordinal) && template.Fields.FirstOrDefault(f => f.Name == property[6..]) is { } field)
                    {
                        string? kept = Normal(field, value);
                        job = job with { Fields = kept is null ? job.Fields.Remove(field.Name) : job.Fields.SetItem(field.Name, kept) };
                    }

                    break;
            }

            said.Add(property.StartsWith("field.", StringComparison.Ordinal)
                ? new("field", job.Fields.GetValueOrDefault(property[6..]), template.Fields.FirstOrDefault(f => f.Name == property[6..])?.Label)
                : property == "job.due" ? new("due", job.Due?.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture)) : new(property[4..], value));
        }

        happened.Add(new("set", string.Empty, step.Name, WorkflowChange.Write(said)));
        return job;
    }

    /// <summary>A field's value as it is kept, or null for none; refused when it is not one of its type.</summary>
    /// <param name="field">The field.</param>
    /// <param name="value">The value sent.</param>
    /// <returns>The value kept.</returns>
    public static string? Normal(WorkflowField field, string? value)
    {
        ArgumentNullException.ThrowIfNull(field);
        value = value?.Trim();

        if (string.IsNullOrEmpty(value))
        {
            return null;
        }

        return field.Type switch
        {
            "number" => Decimal(value, out decimal n) ? n.ToString(CultureInfo.InvariantCulture) : throw new WorkflowException($"{field.Label} is a number."),
            "date" => DateOnly.TryParseExact(value, "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out _) ? value
                : throw new WorkflowException($"{field.Label} is a date, year-month-day."),
            "choice" => field.Options.Contains(value) ? value : throw new WorkflowException($"{field.Label} is one of its choices."),
            "yesno" => value is "yes" or "no" ? value : throw new WorkflowException($"{field.Label} is yes or no."),
            "long" => value.Length <= 10000 ? value : throw new WorkflowException($"{field.Label} is at most 10,000 characters."),
            _ => value.Length <= 1000 ? value : throw new WorkflowException($"{field.Label} is at most 1,000 characters."),
        };
    }

    [GeneratedRegex(@"\{\{\s*([a-z]+\.[A-Za-z0-9_]+)\s*\}\}")]
    private static partial Regex Token();

    /// <summary>
    /// Whom a job waits on: <c>m:member</c>, <c>g:group</c>, <c>*</c> for anybody, or <c>!</c> for the workflow's managers. A step
    /// that failed waits on those who may try it again: the managers, and whoever has the job or, when nobody does, created it.
    /// </summary>
    /// <param name="template">Its template.</param>
    /// <param name="state">The job.</param>
    /// <returns>Whom.</returns>
    public static string[] WaitsOn(WorkflowTemplate template, WorkflowJobState state)
    {
        ArgumentNullException.ThrowIfNull(template);
        ArgumentNullException.ThrowIfNull(state);

        string Key(WorkflowAssignee who) => who.To switch
        {
            "member" => "m:" + who.Name!.ToLowerInvariant(),
            "group" => "g:" + who.Name,
            "creator" => "m:" + state.Creator.ToLowerInvariant(),
            "owner" when state.Assigned.To != "owner" => Key(state.Assigned),
            _ => "*",
        };

        string[] Failed() => ["!", state.Assigned.To is "member" or "group" ? Key(state.Assigned) : "m:" + state.Creator.ToLowerInvariant()];

        return state.Status != "open" ? [] :
            [.. state.At.Where(a => a.State == "active").Select(a => a.Taken is { } taken ? "m:" + taken.ToLowerInvariant() : Key(template.Step(a.Step)!.Assign))
                .Concat(state.At.Any(a => a.State == "failed") ? Failed() : []).Distinct()];
    }
}
