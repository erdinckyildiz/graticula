using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;

namespace Graticula.Platform.Catalog;

/// <summary>Who a job or a step is given to — ADR-387 §5.3.</summary>
/// <param name="To"><c>anyone</c>, <c>owner</c> (whoever owns the job), <c>creator</c>, <c>member</c> or <c>group</c>.</param>
/// <param name="Name">The member's name or the group's id, for the last two.</param>
/// <param name="Title">What the group is called, for people.</param>
public sealed record WorkflowAssignee(string To, string? Name = null, string? Title = null)
{
    /// <summary>Everybody who may open the workflow.</summary>
    public static WorkflowAssignee Anyone { get; } = new("anyone");
}

/// <summary>Something a job is asked for.</summary>
/// <param name="Name">Its name in conditions and in <c>{{field.name}}</c>.</param>
/// <param name="Label">What people read.</param>
/// <param name="Type"><c>text</c>, <c>long</c>, <c>number</c>, <c>date</c>, <c>choice</c> or <c>yesno</c>.</param>
/// <param name="Required">Whether a job cannot be created without it.</param>
/// <param name="Options">The choices.</param>
public sealed record WorkflowField(string Name, string Label, string Type, bool Required, IReadOnlyList<string> Options);

/// <summary>When a path is taken: a property of the job compared with a value.</summary>
/// <param name="Property"><c>field.name</c>, <c>job.priority</c>, <c>job.title</c>, <c>job.owner</c> or <c>answer.stepId</c>.</param>
/// <param name="Is"><c>=</c>, <c>≠</c> as <c>!=</c>, <c>&lt;</c>, <c>&lt;=</c>, <c>&gt;</c>, <c>&gt;=</c>, <c>contains</c>, <c>empty</c> or <c>filled</c>.</param>
/// <param name="Value">What it is compared with.</param>
public sealed record WorkflowCondition(string Property, string Is, string Value);

/// <summary>What follows a step.</summary>
/// <param name="From">The step.</param>
/// <param name="To">The step after it, or empty where the way ends the job.</param>
/// <param name="Label">The answer it stands for, after a question.</param>
/// <param name="When">When it is taken, after a decision; null for otherwise.</param>
public sealed record WorkflowPath(string From, string To, string? Label, WorkflowCondition? When);

/// <summary>One step.</summary>
/// <param name="Id">Its id within the template.</param>
/// <param name="Name">What it is called.</param>
/// <param name="Kind">One of <see cref="WorkflowDefinition.Kinds"/>.</param>
/// <param name="Assign">Who does it.</param>
/// <param name="Instructions">What is to be done, or null.</param>
/// <param name="Join">Whether it waits until every other way to it has ended.</param>
/// <param name="Needs">The fields that must be filled before it is done.</param>
/// <param name="NeedsFile">Whether a file must have been added before it is done.</param>
/// <param name="Settings">What its kind needs, as written.</param>
public sealed record WorkflowStep(
    string Id, string Name, string Kind, WorkflowAssignee Assign, string? Instructions, bool Join, IReadOnlyList<string> Needs, bool NeedsFile, JsonObject Settings)
{
    /// <summary>Whether the server does it and no person.</summary>
    public bool Automatic => WorkflowDefinition.AutomaticKinds.Contains(Kind);
}

/// <summary>A kind of job: what it asks for and its steps.</summary>
/// <param name="Id">Its id within the workflow.</param>
/// <param name="Name">What it is called.</param>
/// <param name="Description">What it is for, or null.</param>
/// <param name="Priority">The priority a job starts with.</param>
/// <param name="DueDays">In how many days a job is due, or null.</param>
/// <param name="Assign">Whose job it is when it is created.</param>
/// <param name="AsksLocation">Whether whoever creates a job is asked where it is.</param>
/// <param name="Fields">What a job is asked for.</param>
/// <param name="Start">The first step.</param>
/// <param name="Steps">The steps.</param>
/// <param name="Paths">What follows what.</param>
public sealed record WorkflowTemplate(
    string Id, string Name, string? Description, string Priority, int? DueDays, WorkflowAssignee Assign, bool AsksLocation,
    IReadOnlyList<WorkflowField> Fields, string Start, IReadOnlyList<WorkflowStep> Steps, IReadOnlyList<WorkflowPath> Paths)
{
    /// <summary>The step of an id, or null.</summary>
    /// <param name="id">The id.</param>
    /// <returns>The step.</returns>
    public WorkflowStep? Step(string id) => Steps.FirstOrDefault(s => s.Id == id);

    /// <summary>What follows a step, in the order written.</summary>
    /// <param name="id">The step.</param>
    /// <returns>The paths.</returns>
    public IEnumerable<WorkflowPath> After(string id) => Paths.Where(p => p.From == id);

    /// <summary>Whether one step can be come to from another.</summary>
    /// <param name="from">Where from.</param>
    /// <param name="to">Where to.</param>
    /// <returns>Whether it can.</returns>
    public bool Reaches(string from, string to)
    {
        HashSet<string> seen = [];
        Queue<string> next = new([from]);

        while (next.TryDequeue(out string? at))
        {
            foreach (WorkflowPath path in After(at))
            {
                if (path.To == to)
                {
                    return true;
                }

                if (seen.Add(path.To))
                {
                    next.Enqueue(path.To);
                }
            }
        }

        return false;
    }
}

/// <summary>
/// What a workflow item holds — ADR-387 §5.1: its templates, and which groups create and manage jobs. Read from the item's JSON,
/// strictly: what is written is what runs, so nothing that would fail in a job's middle is accepted when it can be seen here.
/// </summary>
/// <param name="Templates">The templates.</param>
/// <param name="Managers">The groups whose members manage every job.</param>
/// <param name="Creators">The groups whose members create jobs; empty for everybody who may open the workflow.</param>
public sealed partial record WorkflowDefinition(IReadOnlyList<WorkflowTemplate> Templates, IReadOnlyList<Guid> Managers, IReadOnlyList<Guid> Creators)
{
    /// <summary>The kinds of step there are.</summary>
    public static IReadOnlyList<string> Kinds { get; } =
        ["manual", "question", "open", "location", "decide", "set", "webhook", "tool", "notebook", "job"];

    /// <summary>The kinds the server does by itself.</summary>
    public static IReadOnlyList<string> AutomaticKinds { get; } = ["decide", "set", "webhook", "tool", "notebook", "job"];

    /// <summary>The kinds that wait for something outside the store, and so are done by the runner and not in a request.</summary>
    public static IReadOnlyList<string> OutwardKinds { get; } = ["webhook", "tool", "notebook", "job"];

    /// <summary>The priorities, lowest first.</summary>
    public static IReadOnlyList<string> Priorities { get; } = ["low", "medium", "high", "critical"];

    /// <summary>What a condition compares with.</summary>
    public static IReadOnlyList<string> Comparisons { get; } = ["=", "!=", "<", "<=", ">", ">=", "contains", "empty", "filled"];

    /// <summary>What a job may be asked for.</summary>
    public static IReadOnlyList<string> FieldTypes { get; } = ["text", "long", "number", "date", "choice", "yesno"];

    private const int MostTemplates = 100;
    private const int MostSteps = 200;
    private const int MostFields = 100;

    /// <summary>The template of an id, or null.</summary>
    /// <param name="id">The id.</param>
    /// <returns>The template.</returns>
    public WorkflowTemplate? Template(string id) => Templates.FirstOrDefault(t => t.Id == id);

    /// <summary>Reads a workflow, or says why it is not one.</summary>
    /// <param name="text">The item's JSON.</param>
    /// <returns>The workflow, or why not.</returns>
    public static (WorkflowDefinition? Workflow, string? Why) Read(string text)
    {
        try
        {
            if (JsonNode.Parse(text) is not JsonObject root)
            {
                return (null, "a workflow is a JSON object.");
            }

            // An item added without its templates yet is an empty workflow.
            List<WorkflowTemplate> templates = [];

            foreach (JsonNode? node in root["templates"] as JsonArray ?? [])
            {
                templates.Add(Template(node as JsonObject ?? throw new WorkflowException("a template is a JSON object.")));
            }

            if (templates.Count > MostTemplates)
            {
                throw new WorkflowException($"a workflow has at most {MostTemplates} templates.");
            }

            if (Twice(templates.Select(t => t.Id)) is { } twice)
            {
                throw new WorkflowException($"two templates have the id “{twice}”.");
            }

            WorkflowDefinition workflow = new(templates, Groups(root["managers"]), Groups(root["creators"]));

            foreach (WorkflowTemplate template in templates)
            {
                foreach (WorkflowStep step in template.Steps.Where(s => s.Kind == "job"))
                {
                    if (workflow.Template(Text(step.Settings, "template") ?? string.Empty) is null)
                    {
                        throw new WorkflowException($"step “{step.Name}” of “{template.Name}” creates a job of a template there is not.");
                    }
                }
            }

            return (workflow, null);
        }
        catch (JsonException)
        {
            return (null, "its text is not JSON.");
        }
        catch (WorkflowException wrong)
        {
            return (null, wrong.Message);
        }
        catch (InvalidOperationException)
        {
            return (null, "one of its values is not of the kind it should be.");
        }
        catch (ArgumentException)
        {
            return (null, "one of its objects names something twice.");
        }
    }

    /// <summary>Reads one template, as a job keeps the one it was created from.</summary>
    /// <param name="json">The template's JSON.</param>
    /// <returns>The template.</returns>
    public static WorkflowTemplate Snapshot(string json) => Template((JsonObject)JsonNode.Parse(json)!);

    private static WorkflowTemplate Template(JsonObject from)
    {
        string name = Need(from, "name", "a template", 200);
        string id = Id(from, $"template “{name}”");
        string priority = Text(from, "priority") ?? "medium";

        if (!Priorities.Contains(priority))
        {
            throw new WorkflowException($"“{name}” has a priority there is not: {priority}.");
        }

        int? due = Number(from, "dueDays");

        if (due is < 0 or > 3650)
        {
            throw new WorkflowException($"“{name}” is due in 0 to 3650 days.");
        }

        List<WorkflowField> fields = [.. (from["fields"] as JsonArray ?? []).Select(f => Field(f as JsonObject ?? [], name))];

        if (fields.Count > MostFields || Twice(fields.Select(f => f.Name)) is not null)
        {
            throw new WorkflowException($"“{name}” has at most {MostFields} fields, each with a name of its own.");
        }

        List<WorkflowStep> steps = [.. (from["steps"] as JsonArray ?? []).Select(s => Step(s as JsonObject ?? [], name, fields))];

        if (steps.Count is 0 or > MostSteps)
        {
            throw new WorkflowException($"“{name}” has {(steps.Count == 0 ? "no steps" : "too many steps")}: a template has 1 to {MostSteps}.");
        }

        if (Twice(steps.Select(s => s.Id)) is { } twice)
        {
            throw new WorkflowException($"two steps of “{name}” have the id “{twice}”.");
        }

        string start = Text(from, "start") ?? steps[0].Id;
        List<WorkflowPath> paths = [];

        foreach (JsonNode? node in from["paths"] as JsonArray ?? [])
        {
            JsonObject path = node as JsonObject ?? [];
            WorkflowCondition? when = path["when"] is JsonObject condition ? Condition(condition, name, fields, steps) : null;
            paths.Add(new WorkflowPath(Text(path, "from") ?? string.Empty, Text(path, "to") ?? string.Empty, Text(path, "label"), when));
        }

        if (steps.All(s => s.Id != start) || paths.Any(p => steps.All(s => s.Id != p.From) || (p.To.Length > 0 && steps.All(s => s.Id != p.To))))
        {
            throw new WorkflowException($"“{name}” has a path to a step there is not.");
        }

        WorkflowTemplate template = new(id, name, Text(from, "description"), priority, due, Assignee(from["assign"], name), Flag(from, "asksLocation"),
            fields, start, steps, paths);

        foreach (WorkflowStep step in steps)
        {
            Check(template, step);
        }

        return template;
    }

    /// <summary>What can be seen now to stop a job later.</summary>
    private static void Check(WorkflowTemplate template, WorkflowStep step)
    {
        List<WorkflowPath> after = [.. template.After(step.Id)];
        string where = $"step “{step.Name}” of “{template.Name}”";

        if (step.Id != template.Start && !template.Reaches(template.Start, step.Id))
        {
            throw new WorkflowException($"{where} is never come to: no path leads to it.");
        }

        if (step.Kind == "question")
        {
            if (after.Any(p => string.IsNullOrWhiteSpace(p.Label)) || after.Count == 0)
            {
                throw new WorkflowException($"{where} asks a question, so each path from it needs the answer it stands for, and there is at least one.");
            }
        }
        else if (step.Kind == "decide")
        {
            if (after.Count == 0 || after.Count(p => p.When is null) > 1)
            {
                throw new WorkflowException($"{where} decides which way to go: each path from it but one needs a condition, and there is at least one path.");
            }
        }

        if (step.Kind is "webhook" or "open" && Text(step.Settings, "url") is not { Length: > 0 })
        {
            throw new WorkflowException($"{where} has no address.");
        }

        if (Text(step.Settings, "url") is { } url && UrlRefusal(url, step.Kind == "open") is { } refused)
        {
            throw new WorkflowException($"{where}: {refused}");
        }

        if (step.Kind == "tool" && (Text(step.Settings, "service") is not { Length: > 0 } || Text(step.Settings, "task") is not { Length: > 0 }))
        {
            throw new WorkflowException($"{where} names no geoprocessing task.");
        }

        if (step.Kind == "tool" && !Service().IsMatch(Text(step.Settings, "service")!))
        {
            throw new WorkflowException($"{where} names a service that cannot be one: {Text(step.Settings, "service")}.");
        }

        if (step.Kind == "notebook" && !ItemId().IsMatch(Text(step.Settings, "item") ?? string.Empty))
        {
            throw new WorkflowException($"{where} names no notebook.");
        }

        // Steps the server does, one after another with no person among them, must not come round to themselves.
        if (step.Automatic && Rounds(template, step.Id))
        {
            throw new WorkflowException($"{where} comes back to itself through steps the server does alone, which would never end. Put a person's step on the way.");
        }
    }

    private static bool Rounds(WorkflowTemplate template, string id)
    {
        HashSet<string> seen = [];
        Queue<string> next = new([id]);

        while (next.TryDequeue(out string? at))
        {
            foreach (WorkflowPath path in template.After(at))
            {
                if (path.To == id)
                {
                    return true;
                }

                if (template.Step(path.To) is { Automatic: true } && seen.Add(path.To))
                {
                    next.Enqueue(path.To);
                }
            }
        }

        return false;
    }

    /// <summary>Why an address cannot be a step's, or null: https or http, and its host written out and not filled in from the job.</summary>
    private static string? UrlRefusal(string url, bool page)
    {
        if (page && url.StartsWith("/studio/", StringComparison.Ordinal))
        {
            return null;
        }

        Match host = Host().Match(url);
        return host.Success && !host.Groups[1].Value.Contains('{', StringComparison.Ordinal) && url.Length <= 4096 ? null
            : page ? "an address starts with https://, http:// or /studio/, and its server's name is written out." : "an address starts with https:// or http://, and its server's name is written out.";
    }

    private static WorkflowField Field(JsonObject from, string template)
    {
        string label = Need(from, "label", $"a field of “{template}”", 200);
        string name = Text(from, "name") ?? string.Empty;
        string type = Text(from, "type") ?? "text";
        string[] options = [.. (from["options"] as JsonArray ?? []).Select(o => o?.GetValue<string>().Trim() ?? string.Empty).Where(o => o.Length > 0).Distinct()];

        if (!Name().IsMatch(name))
        {
            throw new WorkflowException($"the field “{label}” of “{template}” needs a name of letters, digits and _ that starts with a letter.");
        }

        if (!FieldTypes.Contains(type) || (type == "choice" && options.Length == 0))
        {
            throw new WorkflowException(type == "choice" ? $"the field “{label}” of “{template}” has nothing to choose from." : $"the field “{label}” of “{template}” is of a type there is not: {type}.");
        }

        return new WorkflowField(name, label, type, Flag(from, "required"), options);
    }

    private static WorkflowStep Step(JsonObject from, string template, List<WorkflowField> fields)
    {
        string name = Need(from, "name", $"a step of “{template}”", 200);
        string kind = Text(from, "kind") ?? string.Empty;

        if (!Kinds.Contains(kind))
        {
            throw new WorkflowException($"step “{name}” of “{template}” is of a kind there is not: {kind}.");
        }

        string[] needs = [.. (from["needs"] as JsonArray ?? []).Select(n => n?.GetValue<string>() ?? string.Empty)];

        if (needs.FirstOrDefault(n => fields.All(f => f.Name != n)) is { } missing)
        {
            throw new WorkflowException($"step “{name}” of “{template}” needs a field there is not: {missing}.");
        }

        JsonObject settings = (from["settings"] as JsonObject)?.DeepClone().AsObject() ?? [];

        if (kind == "set")
        {
            foreach ((string property, JsonNode? value) in settings["values"] as JsonObject ?? [])
            {
                if (!Settable(property, fields))
                {
                    throw new WorkflowException($"step “{name}” of “{template}” sets something there is not: {property}.");
                }

                if (value is not JsonValue v || !v.TryGetValue(out string? _))
                {
                    throw new WorkflowException($"step “{name}” of “{template}” sets {property} to something that is not text.");
                }
            }
        }

        return new WorkflowStep(Id(from, $"step “{name}” of “{template}”"), name, kind, Assignee(from["assign"], template), Text(from, "instructions"),
            Flag(from, "join"), needs, Flag(from, "needsFile"), settings);
    }

    private static bool Settable(string property, List<WorkflowField> fields) =>
        property is "job.priority" or "job.title" or "job.due" or "job.owner"
        || (property.StartsWith("field.", StringComparison.Ordinal) && fields.Any(f => f.Name == property[6..]));

    private static WorkflowCondition Condition(JsonObject from, string template, List<WorkflowField> fields, List<WorkflowStep> steps)
    {
        string property = Text(from, "property") ?? string.Empty;
        string @is = Text(from, "is") ?? "=";
        bool known = property is "job.priority" or "job.title" or "job.owner"
            || (property.StartsWith("field.", StringComparison.Ordinal) && fields.Any(f => f.Name == property[6..]))
            || (property.StartsWith("answer.", StringComparison.Ordinal) && steps.Any(s => s.Id == property[7..]));

        return known && Comparisons.Contains(@is) ? new WorkflowCondition(property, @is, Text(from, "value") ?? string.Empty)
            : throw new WorkflowException($"a condition of “{template}” asks about something there is not: {property} {@is}.");
    }

    private static WorkflowAssignee Assignee(JsonNode? node, string template)
    {
        if (node is not JsonObject from)
        {
            return WorkflowAssignee.Anyone;
        }

        string to = Text(from, "to") ?? "anyone";
        string? name = Text(from, "name");

        return to switch
        {
            "anyone" or "owner" or "creator" => new WorkflowAssignee(to),
            "member" when name is { Length: > 0 } => new WorkflowAssignee(to, name),
            "group" when Guid.TryParse(name, out Guid id) => new WorkflowAssignee(to, id.ToString("N", CultureInfo.InvariantCulture), Text(from, "title")),
            _ => throw new WorkflowException($"“{template}” gives something to nobody: choose the member or the group."),
        };
    }

    private static Guid[] Groups(JsonNode? node) =>
        [.. (node as JsonArray ?? []).Select(g => Guid.TryParse(g?.GetValue<string>(), out Guid id) ? id : throw new WorkflowException("a group is named by its id."))];

    private static string? Twice(IEnumerable<string> ids) => ids.GroupBy(i => i, StringComparer.Ordinal).FirstOrDefault(g => g.Count() > 1)?.Key;

    private static string Id(JsonObject from, string what) =>
        Text(from, "id") is { } id && Name().IsMatch(id) ? id : throw new WorkflowException($"{what} has no id of letters, digits and _.");

    private static string Need(JsonObject from, string property, string what, int longest) =>
        Text(from, property)?.Trim() is { Length: > 0 } text && text.Length <= longest ? text : throw new WorkflowException($"{what} has no {property} of at most {longest} characters.");

    private static bool Flag(JsonObject from, string property) => from[property] is JsonValue v && v.TryGetValue(out bool on) && on;

    private static int? Number(JsonObject from, string property) =>
        from[property] is not JsonValue v ? null : v.TryGetValue(out int n) ? n : v.TryGetValue(out double d) && d == Math.Floor(d) && Math.Abs(d) < 1e9 ? (int)d : throw new WorkflowException($"{property} is a whole number.");

    /// <summary>A text of an object, or null.</summary>
    /// <param name="from">The object.</param>
    /// <param name="property">The property.</param>
    /// <returns>The text.</returns>
    public static string? Text(JsonObject from, string property)
    {
        ArgumentNullException.ThrowIfNull(from);
        return from[property] is JsonValue v && v.TryGetValue(out string? text) ? text : null;
    }

    [GeneratedRegex(@"^[A-Za-z][A-Za-z0-9_]{0,62}\z")]
    private static partial Regex Name();

    [GeneratedRegex(@"^https?://([^/?#\s]+)", RegexOptions.IgnoreCase)]
    private static partial Regex Host();

    [GeneratedRegex(@"^(?!\.)[A-Za-z0-9_\-. ]+(/(?!\.)[A-Za-z0-9_\-. ]+)?\z")]
    private static partial Regex Service();

    [GeneratedRegex(@"^[0-9a-fA-F]{32}\z")]
    private static partial Regex ItemId();
}

/// <summary>Why a workflow, a job or a move of one is refused, in words for people.</summary>
public sealed class WorkflowException : Exception
{
    /// <summary>Nothing said.</summary>
    public WorkflowException()
    {
    }

    /// <summary>Says why.</summary>
    /// <param name="message">Why.</param>
    public WorkflowException(string message)
        : base(message)
    {
    }

    /// <summary>Says why, and from what.</summary>
    /// <param name="message">Why.</param>
    /// <param name="innerException">From what.</param>
    public WorkflowException(string message, Exception innerException)
        : base(message, innerException)
    {
    }
}
