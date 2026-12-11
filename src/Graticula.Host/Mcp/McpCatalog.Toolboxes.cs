using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using System.Text.Json.Nodes;
using System.Threading;
using System.Threading.Tasks;

namespace Graticula.Host.Mcp;

/// <summary>
/// ADR-344 §5.2: each task of a toolbox tagged <c>mcp</c> that the caller can run is a tool of its own, named
/// <c>&lt;toolbox&gt;__&lt;task&gt;</c>, in the edit tier.
/// </summary>
/// <remarks>
/// The list is read from <c>/content/toolboxes</c> as the caller, every time it is asked for, so it holds what that
/// caller may run now and nothing is cached: taking the tag off, or the sharing away, takes the tool away on the next
/// listing. A run is <see cref="RunGpTaskAsync"/> against <c>Tools/{toolbox}</c>, so it is the same REST call
/// <c>run_gp_task</c> makes and is refused, fenced and filed in the same way.
/// </remarks>
internal static partial class McpCatalog
{
    /// <summary>The tag that offers a toolbox's tasks to AI clients.</summary>
    public const string ToolboxTag = "mcp";

    /// <summary>Most toolbox tools in one listing — ADR-344 §5.8 (e), Esri's own cap on coded tools.</summary>
    public const int MostToolboxTools = 50;

    /// <summary>
    /// The toolbox tools this caller is offered: none for an anonymous caller, who cannot run one, and otherwise up to
    /// <see cref="MostToolboxTools"/> from the most recently published toolbox down.
    /// </summary>
    /// <param name="caller">The caller.</param>
    /// <param name="rest">REST as the caller.</param>
    /// <param name="cancellationToken">Cancellation.</param>
    /// <returns>The tools; none when the list cannot be read.</returns>
    public static async Task<IReadOnlyList<McpTool>> ToolboxToolsAsync(McpCaller caller, IRestDispatcher rest, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(caller);
        ArgumentNullException.ThrowIfNull(rest);

        if (caller.Anonymous)
        {
            return [];
        }

        RestAnswer answer = await rest.SendAsync(new RestRequest("GET", "/content/toolboxes", F()), cancellationToken).ConfigureAwait(false);

        if (answer.Refused || answer.Json?["toolboxes"] is not JsonArray toolboxes)
        {
            return [];
        }

        HashSet<string> taken = new(Tools.Select(t => t.Name), StringComparer.Ordinal);
        List<McpTool> found = [];

        IEnumerable<JsonObject> tagged = toolboxes.OfType<JsonObject>()
            .Where(b => (b["tags"] as JsonArray ?? []).Any(t => string.Equals(t?.ToString(), ToolboxTag, StringComparison.OrdinalIgnoreCase)))
            .OrderByDescending(b => b["created"]?.ToString(), StringComparer.Ordinal);

        foreach (JsonObject box in tagged)
        {
            string? toolbox = box["name"]?.ToString();

            if (toolbox is null)
            {
                continue;
            }

            foreach (JsonObject task in (box["tools"] as JsonArray ?? []).OfType<JsonObject>())
            {
                if (found.Count == MostToolboxTools)
                {
                    return found;
                }

                string? taskName = task["name"]?.ToString();
                string name = ToolNameOf(toolbox, taskName ?? "");

                if (taskName is null || !taken.Add(name))
                {
                    continue;
                }

                found.Add(ToolboxTool(name, toolbox, box["title"]?.ToString() ?? toolbox, box["owner"]?.ToString(), taskName, task));
            }
        }

        return found;
    }

    /// <summary><c>&lt;toolbox&gt;__&lt;task&gt;</c>, lower-cased, with anything outside <c>[a-z0-9_]</c> made <c>_</c>.</summary>
    /// <param name="toolbox">The toolbox's name.</param>
    /// <param name="task">The task's name.</param>
    /// <returns>The tool's name.</returns>
    internal static string ToolNameOf(string toolbox, string task)
    {
        StringBuilder name = new(toolbox.Length + task.Length + 2);

        foreach (char c in $"{toolbox}__{task}".ToLowerInvariant())
        {
            name.Append(c is (>= 'a' and <= 'z') or (>= '0' and <= '9') or '_' ? c : '_');
        }

        return name.ToString();
    }

    private static McpTool ToolboxTool(string name, string toolbox, string title, string? owner, string task, JsonObject described)
    {
        string label = described["label"]?.ToString() is { Length: > 0 } l ? l : task;
        string about = described["description"]?.ToString() is { Length: > 0 } d ? d.Trim() + " " : "";

        return new McpTool(
            name,
            $"{label} ({title})",
            $"{about}A task of the toolbox '{title}'{(owner is null ? "" : $", published by {owner}")}. It runs as you, fenced, and "
            + "its own code may write. A synchronous task answers with its results; an asynchronous one with a job id to follow "
            + $"with gp_job_status (service Tools/{toolbox}, task {task}).",
            McpTiers.Edit,
            new McpAnnotations(false, false, false),
            SchemaOf(described),
            _ => true,
            (c, t) => RunGpTaskAsync(
                c with
                {
                    Arguments = new JsonObject
                    {
                        ["service"] = $"{ToolboxEndpoints.Folder}/{toolbox}",
                        ["task"] = task,
                        ["parameters"] = c.Arguments.DeepClone(),
                    },
                },
                t));
    }

    /// <summary>The task's input parameters as JSON Schema: GP's numbers and flags typed, the rest text or JSON.</summary>
    private static JsonObject SchemaOf(JsonObject task)
    {
        JsonObject properties = [];
        JsonArray required = [];

        foreach (JsonObject parameter in (task["parameters"] as JsonArray ?? []).OfType<JsonObject>())
        {
            if (parameter["name"]?.ToString() is not { Length: > 0 } name
                || string.Equals(parameter["direction"]?.ToString(), "Output", StringComparison.Ordinal))
            {
                continue;
            }

            string dataType = parameter["dataType"]?.ToString() ?? "GPString";
            string description = parameter["displayName"]?.ToString() is { Length: > 0 } shown ? $"{shown} ({dataType})." : $"{dataType}.";
            JsonObject property = dataType switch
            {
                "GPLong" => new JsonObject { ["type"] = "integer" },
                "GPDouble" => new JsonObject { ["type"] = "number" },
                "GPBoolean" => new JsonObject { ["type"] = "boolean" },
                "GPString" or "GPDate" or "GPLinearUnit" => new JsonObject { ["type"] = "string" },
                _ => new JsonObject(),
            };

            if (property.Count == 0)
            {
                description += " A layer or record set is sent as REST takes it: a URL as {\"url\": ...}, or features as JSON.";
            }

            property["description"] = description;

            if (parameter["choiceList"] is JsonArray { Count: > 0 } choices)
            {
                property["enum"] = choices.DeepClone();
            }

            if (parameter["defaultValue"] is JsonNode given)
            {
                property["default"] = given.DeepClone();
            }

            properties[name] = property;

            if (parameter["required"]?.GetValue<bool>() == true)
            {
                required.Add(name);
            }
        }

        JsonObject schema = new() { ["type"] = "object", ["properties"] = properties };

        if (required.Count > 0)
        {
            schema["required"] = required;
        }

        return schema;
    }
}
