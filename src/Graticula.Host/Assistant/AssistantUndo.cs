using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Threading;
using System.Threading.Tasks;
using Graticula.Host.Mcp;
using Graticula.Platform.Admin;
using Graticula.Platform.Identity;
using Microsoft.AspNetCore.Http;

namespace Graticula.Host.Assistant;

/// <summary>The body of <c>POST /content/assistant/undo</c>: one step of a conversation, as the panel holds it.</summary>
/// <param name="Name">The tool the step called.</param>
/// <param name="Result">The tool's answer, as the conversation keeps it.</param>
internal sealed record AssistantUndoRequest(string? Name, string? Result);

/// <summary>
/// Undoing a step the assistant took (ADR-348 §7): a change is put back by sending its <c>before</c> to the same tool
/// (ADR-347 §5.2), and an item it made — a form, a map, a dashboard, an analysis's layer — is moved to the recycle bin.
/// </summary>
/// <remarks>
/// <para>
/// <b>Run as the member, with their own rights, like the step was.</b> The step's answer comes from the browser, so it is
/// not trusted to say anything the member could not do themselves: what it names is undone by the same tools, through
/// the same REST routes, which refuse what is not theirs. The worst a forged answer can do is what the member can already
/// do in Studio.
/// </para>
/// <para>
/// <b>Not every step can be undone.</b> A feature edit's answer does not carry the feature as it was, a share is undone
/// from the item's page, and a deleted item is restored from the recycle bin; the panel offers Undo only where this
/// says it can (<see cref="Undoable"/>), and the refusal names where else to go.
/// </para>
/// </remarks>
internal static class AssistantUndo
{
    private static readonly JsonSerializerOptions Wire = new(JsonSerializerDefaults.Web);

    /// <summary>The tools whose change is put back by sending their <c>before</c> to them again.</summary>
    internal static readonly IReadOnlySet<string> Restored =
        new HashSet<string>(["update_item", "update_web_map", "update_form", "update_dashboard"], StringComparer.Ordinal);

    /// <summary>The tools whose made item is moved to the recycle bin.</summary>
    internal static readonly IReadOnlySet<string> Made =
        new HashSet<string>(["create_form", "create_web_map", "create_dashboard", "run_gp_task", "gp_job_status"], StringComparer.Ordinal);

    /// <summary>Whether a step of this tool can be undone.</summary>
    /// <param name="tool">The tool's name.</param>
    /// <returns>Whether it can.</returns>
    public static bool Undoable(string tool) => Restored.Contains(tool) || Made.Contains(tool);

    /// <summary>The calls that undo a step, or why it cannot be undone.</summary>
    /// <param name="tool">The tool the step called.</param>
    /// <param name="result">The tool's answer.</param>
    /// <returns>The calls, in order, or the reason.</returns>
    internal static (IReadOnlyList<(string Tool, JsonObject Arguments)> Calls, string? Why) Plan(string tool, string? result)
    {
        if (!Undoable(tool))
        {
            return ([], tool switch
            {
                "apply_edits" or "add_attachment" or "delete_attachments" => "A feature edit is undone in the layer's table or map: its answer does not hold the feature as it was.",
                "share_item" => "Sharing is changed back on the item's page, under Share.",
                "delete_item" => "A deleted item is brought back from the recycle bin in Content.",
                _ => "This step changed nothing that can be undone.",
            });
        }

        JsonNode? answer;

        try
        {
            // The conversation keeps an answer as the model was given it: after the label that says it is data (ADR-341 §5.6).
            string bare = result?.StartsWith(McpServer.DataLabel, StringComparison.Ordinal) == true ? result[McpServer.DataLabel.Length..] : result ?? string.Empty;
            answer = string.IsNullOrWhiteSpace(bare) ? null : JsonNode.Parse(bare);
        }
        catch (JsonException)
        {
            answer = null;
        }

        if (Restored.Contains(tool))
        {
            if (answer?["before"] is not JsonObject before || before["id"] is null)
            {
                // ADR-347 condition 2: a before cut at the answer's ceiling is not half sent back.
                return ([], "The step's answer does not hold the whole item as it was, so it cannot be put back from here. "
                    + "Ask the assistant to change it back, or change it on the item's page.");
            }

            return ([(tool, (JsonObject)before.DeepClone())], null);
        }

        string[] made = [.. Ids(answer).Distinct(StringComparer.Ordinal)];

        return made.Length == 0
            ? ([], tool is "run_gp_task" or "gp_job_status"
                ? "The analysis has not made a layer yet, or its answer does not name it."
                : "The step's answer does not name the item it made.")
            : ([.. made.Select(id => ("delete_item", new JsonObject { ["id"] = id }))], null);
    }

    /// <summary>The ids of the items an answer says were made: <c>id</c> at its top, and every <c>itemId</c> in it.</summary>
    internal static IEnumerable<string> Ids(JsonNode? answer)
    {
        if (answer is JsonObject top && top["id"] is JsonValue id && id.TryGetValue(out string? own) && IsItemId(own))
        {
            yield return own;
        }

        Stack<JsonNode?> left = new([answer]);

        while (left.Count > 0)
        {
            switch (left.Pop())
            {
                case JsonObject o:
                    foreach ((string key, JsonNode? value) in o)
                    {
                        if (key == "itemId" && value is JsonValue v && v.TryGetValue(out string? named) && IsItemId(named))
                        {
                            yield return named;
                        }
                        else
                        {
                            left.Push(value);
                        }
                    }

                    break;

                case JsonArray a:
                    foreach (JsonNode? value in a)
                    {
                        left.Push(value);
                    }

                    break;

                case JsonValue text when text.TryGetValue(out string? s) && s.StartsWith('{'):
                    // An analysis's output is a JSON string inside its answer ({"url": …, "itemId": …}).
                    try
                    {
                        left.Push(JsonNode.Parse(s));
                    }
                    catch (JsonException)
                    {
                        // Not JSON after all.
                    }

                    break;
            }
        }
    }

    private static bool IsItemId(string? value) =>
        value is { Length: >= 16 and <= 64 } && value.All(c => char.IsAsciiHexDigit(c) || c == '-');

    /// <summary><c>POST /content/assistant/undo</c>.</summary>
    /// <param name="context">The request.</param>
    /// <param name="pipeline">The server in process.</param>
    /// <param name="audit">The audit log.</param>
    /// <returns>A task.</returns>
    public static async Task UndoAsync(HttpContext context, McpPipeline pipeline, IAuditLog audit)
    {
        ArgumentNullException.ThrowIfNull(context);
        ArgumentNullException.ThrowIfNull(pipeline);
        CancellationToken cancellation = context.RequestAborted;
        RequestPrincipal? principal = context.Features.Get<RequestPrincipal>();

        if (principal is null or { Principal.IsAnonymous: true })
        {
            await FailAsync(context, 401, "Sign in to undo.").ConfigureAwait(false);
            return;
        }

        if (Authentication.CrossOrigin(context.Request))
        {
            await FailAsync(context, 403, "A request from another origin is not answered.").ConfigureAwait(false);
            return;
        }

        AssistantUndoRequest? request;

        try
        {
            request = await JsonSerializer.DeserializeAsync<AssistantUndoRequest>(context.Request.Body, Wire, cancellation).ConfigureAwait(false);
        }
        catch (JsonException)
        {
            request = null;
        }

        if (request?.Name is not { Length: > 0 } tool)
        {
            await FailAsync(context, 400, "Name the step to undo.").ConfigureAwait(false);
            return;
        }

        (IReadOnlyList<(string Tool, JsonObject Arguments)> calls, string? why) = Plan(tool, request.Result);

        if (why is not null)
        {
            await FailAsync(context, 422, why).ConfigureAwait(false);
            return;
        }

        if (pipeline.Pipeline is not { } composed)
        {
            await FailAsync(context, 503, "The server is still starting.").ConfigureAwait(false);
            return;
        }

        // The tiers the undoing tools are in, whatever the conversation was offered: moving one's own item to the recycle
        // bin is the member's right in Studio, and the route refuses an item that is not theirs.
        McpScope scope = AssistantEndpoints.Scope(context, principal, composed, audit, McpTiers.Read | McpTiers.Edit | McpTiers.Admin, "assistant-undo");
        int next = 0;
        List<string> failed = [];

        foreach ((string name, JsonObject arguments) in calls)
        {
            JsonObject message = new()
            {
                ["jsonrpc"] = "2.0",
                ["id"] = ++next,
                ["method"] = "tools/call",
                ["params"] = new JsonObject { ["name"] = name, ["arguments"] = arguments },
            };

            AssistantToolResult result = AssistantEndpoints.Result(name, await McpEndpoints.Server.HandleAsync(message, scope, cancellation).ConfigureAwait(false));

            if (result.IsError)
            {
                failed.Add(result.Text);
            }
        }

        if (failed.Count > 0)
        {
            await FailAsync(context, 409, $"It could not be undone: {failed[0]}").ConfigureAwait(false);
            return;
        }

        await Results.Json(new
        {
            undone = true,
            said = Restored.Contains(tool) ? "Put back as it was." : calls.Count == 1 ? "Moved to the recycle bin." : $"{calls.Count} items moved to the recycle bin.",
        }).ExecuteAsync(context).ConfigureAwait(false);
    }

    private static Task FailAsync(HttpContext context, int status, string message) =>
        Results.Json(new { error = new { details = Array.Empty<string>(), message } }, statusCode: status).ExecuteAsync(context);
}
