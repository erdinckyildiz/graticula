using System;
using System.Collections.Generic;
using System.Linq;
using System.Net.Http;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.Json.Serialization;
using System.Threading;
using System.Threading.Tasks;
using Graticula.Host.Mcp;
using Graticula.Platform.Admin;
using Graticula.Platform.Identity;
using Graticula.Platform.Secrets;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;

namespace Graticula.Host.Assistant;

/// <summary>Makes the two adapters, sharing one HTTP client for each provider.</summary>
internal sealed class AssistantModels : IAssistantModels
{
    private static readonly HttpClient Http = new() { Timeout = System.Threading.Timeout.InfiniteTimeSpan };

    /// <inheritdoc/>
    public IAssistantModel Create(string provider, string key) => provider switch
    {
        AssistantSettings.Anthropic => new AnthropicAssistantModel(key, Http),
        AssistantSettings.OpenAi => new OpenAiAssistantModel(key, Http),
        _ => throw new ArgumentException($"'{provider}' is not a provider this server speaks.", nameof(provider)),
    };
}

/// <summary>The body of <c>PUT /admin/settings/assistant</c>.</summary>
/// <param name="Provider"><c>off</c>, <c>anthropic</c> or <c>openai</c>.</param>
/// <param name="Model">The model, or null for the provider's default.</param>
/// <param name="Key">A new key, or null to keep the one set (when the provider is unchanged).</param>
/// <param name="Admin">Whether the assistant is offered the administration tier; null leaves it as it is.</param>
internal sealed record AssistantSettingRequest(string? Provider, string? Model, string? Key, bool? Admin);

/// <summary>The body of <c>POST /admin/settings/assistant/models</c>.</summary>
/// <param name="Provider">The provider to ask.</param>
/// <param name="Key">The key to ask with, or null for the one set.</param>
internal sealed record AssistantModelsRequest(string? Provider, string? Key);

/// <summary>The body of <c>POST /content/assistant/turn</c>.</summary>
/// <param name="Conversation">The conversation so far, as the last turn returned it.</param>
/// <param name="Message">The user's new message, or null when this turn answers waiting changes.</param>
/// <param name="Decisions">The user's answers to the waiting changes, by call id: true to make it.</param>
/// <param name="Partial">The answers the last turn returned for the waiting message's other calls.</param>
/// <param name="Confirm">Whether changes wait for approval; true when left out (ADR-346 §5.9 (a)).</param>
internal sealed record AssistantTurnRequest(
    List<AssistantEntry>? Conversation,
    string? Message,
    Dictionary<string, bool>? Decisions,
    List<AssistantToolResult>? Partial,
    bool? Confirm);

/// <summary>
/// Studio's assistant (ADR-346): the administrator's setting, and a turn of a conversation run on the server with the
/// organization's key and the user's own tools.
/// </summary>
internal static class AssistantEndpoints
{
    /// <summary>The most entries a conversation carries into a turn.</summary>
    public const int MostEntries = 400;

    /// <summary>The most a turn's body may be, in bytes.</summary>
    public const long MostRequestBytes = 4 * 1024 * 1024;

    private static readonly JsonSerializerOptions Wire = new(JsonSerializerDefaults.Web)
    {
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
        Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
    };

    /// <summary>Maps the endpoints.</summary>
    /// <param name="app">The application.</param>
    public static void Map(WebApplication app)
    {
        ArgumentNullException.ThrowIfNull(app);

        app.MapGet("/content/assistant", AvailableAsync);
        app.MapPost("/content/assistant/turn", TurnAsync).DisableAntiforgery();
        app.MapGet("/admin/settings/assistant", SettingAsync);
        app.MapPut("/admin/settings/assistant", SetSettingAsync);
        app.MapPost("/admin/settings/assistant/models", ModelsAsync).DisableAntiforgery();
    }

    /// <summary>The instructions every conversation starts with.</summary>
    /// <param name="who">The signed-in user's name.</param>
    /// <returns>The instructions.</returns>
    internal static string Opening(string? who) =>
        "You are the assistant inside Graticula Studio, a GIS portal and server. You act only through the tools you are " +
        $"given, with the permissions of the signed-in user{(who is null ? string.Empty : $" ({who})")}: you cannot do " +
        "anything they cannot. Items you make are private to the user until they share them. Before you make a change, say " +
        "in one sentence what you will do. When a tool answers that the user declined a change, do not try it again unless " +
        "they ask. Answer in the language the user writes in, and keep answers short. Give an item's link when you make one.\n\n" +
        McpServer.Instructions;

    private static async Task AvailableAsync(HttpContext context, IServerSettingStore store, CancellationToken cancellation)
    {
        RequestPrincipal? principal = context.Features.Get<RequestPrincipal>();
        AssistantSettings setting = AssistantSettings.Parse((await store.ReadAsync(AssistantSettings.Name, cancellation).ConfigureAwait(false))?.Value);
        bool available = setting.On && principal is { Principal.IsAnonymous: false };

        await Results.Json(new
        {
            available,
            provider = available ? setting.Provider : null,
            model = available ? setting.ModelOrDefault : null,
        }).ExecuteAsync(context).ConfigureAwait(false);
    }

    private static async Task SettingAsync(HttpContext context, IServerSettingStore store, CancellationToken cancellation)
    {
        if (!await Authorize.RequireAsync(context, Privilege.AdminManageServer).ConfigureAwait(false))
        {
            return;
        }

        StoredSetting? stored = await store.ReadAsync(AssistantSettings.Name, cancellation).ConfigureAwait(false);

        await Results.Json(View(AssistantSettings.Parse(stored?.Value), stored?.ChangedAt)).ExecuteAsync(context).ConfigureAwait(false);
    }

    private static object View(AssistantSettings setting, DateTimeOffset? changedAt) => new
    {
        provider = setting.Provider,
        model = setting.Model,
        modelInUse = setting.ModelOrDefault,
        keySet = setting.SealedKey is not null,
        keyEnds = setting.KeyEnds,
        admin = setting.Admin,
        on = setting.On,
        changedAt,
        defaultModels = new Dictionary<string, string?>
        {
            [AssistantSettings.Anthropic] = AnthropicAssistantModel.DefaultModel,
            [AssistantSettings.OpenAi] = null,
        },
    };

    private static async Task SetSettingAsync(
        HttpContext context, AssistantSettingRequest request, IServerSettingStore store, SecretProtector protector, IAuditLog audit,
        CancellationToken cancellation)
    {
        ArgumentNullException.ThrowIfNull(request);

        if (!await Authorize.RequireAsync(context, Privilege.AdminManageServer).ConfigureAwait(false))
        {
            return;
        }

        string provider = request.Provider ?? AssistantSettings.Off;

        if (!AssistantSettings.Known(provider))
        {
            await Results.Json(new { error = new { details = Array.Empty<string>(), message = $"'{provider}' is not a provider: use off, anthropic or openai." } }, statusCode: 400)
                .ExecuteAsync(context).ConfigureAwait(false);
            return;
        }

        string? model = string.IsNullOrWhiteSpace(request.Model) ? null : request.Model.Trim();

        if (model is { Length: > 128 } || model?.Any(char.IsWhiteSpace) == true)
        {
            await Results.Json(new { error = new { details = Array.Empty<string>(), message = "A model is an identifier of at most 128 characters, without spaces." } }, statusCode: 400)
                .ExecuteAsync(context).ConfigureAwait(false);
            return;
        }

        StoredSetting? existing = await store.ReadAsync(AssistantSettings.Name, cancellation).ConfigureAwait(false);
        AssistantSettings before = AssistantSettings.Parse(existing?.Value);

        // A key belongs to one provider: changing provider without a new key drops the old one rather than sending it to
        // the other provider, where it would only be refused.
        AssistantSettings next = provider == before.Provider
            ? before with { Model = model, Admin = request.Admin ?? before.Admin }
            : AssistantSettings.None with { Provider = provider, Model = model, Admin = request.Admin ?? before.Admin };

        if (!string.IsNullOrWhiteSpace(request.Key))
        {
            next = next.WithKey(protector, request.Key.Trim());
        }

        if (provider == AssistantSettings.Off)
        {
            next = AssistantSettings.None with { Admin = next.Admin };
        }

        RequestPrincipal? current = context.Features.Get<RequestPrincipal>();
        await store.WriteAsync(AssistantSettings.Name, next.Format(), current?.Principal.Id, cancellation).ConfigureAwait(false);

        await AdminEndpoints.AuditAsync(context, audit, "server.settings", AssistantSettings.Name,
            AdminEndpoints.Detail(new
            {
                from = new { provider = before.Provider, model = before.Model, keySet = before.SealedKey is not null, admin = before.Admin },
                to = new { provider = next.Provider, model = next.Model, keySet = next.SealedKey is not null, admin = next.Admin },
                keyChanged = !string.IsNullOrWhiteSpace(request.Key),
            }), succeeded: true, cancellation)
            .ConfigureAwait(false);

        await Results.Json(View(next, DateTimeOffset.UtcNow)).ExecuteAsync(context).ConfigureAwait(false);
    }

    private static async Task ModelsAsync(
        HttpContext context, AssistantModelsRequest request, IServerSettingStore store, SecretProtector protector, IAssistantModels models,
        CancellationToken cancellation)
    {
        ArgumentNullException.ThrowIfNull(request);

        if (!await Authorize.RequireAsync(context, Privilege.AdminManageServer).ConfigureAwait(false))
        {
            return;
        }

        AssistantSettings setting = AssistantSettings.Parse((await store.ReadAsync(AssistantSettings.Name, cancellation).ConfigureAwait(false))?.Value);
        string provider = request.Provider ?? setting.Provider;

        if (provider is not (AssistantSettings.Anthropic or AssistantSettings.OpenAi))
        {
            await Results.Json(new { error = new { details = Array.Empty<string>(), message = "Choose Anthropic or OpenAI first." } }, statusCode: 400).ExecuteAsync(context).ConfigureAwait(false);
            return;
        }

        string? key = !string.IsNullOrWhiteSpace(request.Key) ? request.Key.Trim()
            : provider == setting.Provider ? Unsealed(setting, protector) : null;

        if (key is null)
        {
            await Results.Json(new { error = new { details = Array.Empty<string>(), message = "Enter the provider's API key first." } }, statusCode: 400).ExecuteAsync(context).ConfigureAwait(false);
            return;
        }

        try
        {
            IReadOnlyList<string> listed = await models.Create(provider, key).ModelsAsync(cancellation).ConfigureAwait(false);
            await Results.Json(new { provider, models = listed }).ExecuteAsync(context).ConfigureAwait(false);
        }
        catch (AssistantProviderException failed)
        {
            await Results.Json(new { error = new { details = Array.Empty<string>(), message = failed.Message, providerStatus = failed.Status } }, statusCode: 502)
                .ExecuteAsync(context).ConfigureAwait(false);
        }
    }

    private static string? Unsealed(AssistantSettings setting, SecretProtector protector)
    {
        try
        {
            return setting.Key(protector);
        }
        catch (SecretProtectionException)
        {
            return null;
        }
    }

    private static async Task TurnAsync(
        HttpContext context, IServerSettingStore store, SecretProtector protector, IAssistantModels models, McpPipeline pipeline,
        IAuditLog audit)
    {
        CancellationToken cancellation = context.RequestAborted;
        RequestPrincipal? principal = context.Features.Get<RequestPrincipal>();

        if (principal is null or { Principal.IsAnonymous: true })
        {
            await FailAsync(context, 401, "Sign in to use the assistant.").ConfigureAwait(false);
            return;
        }

        if (Authentication.CrossOrigin(context.Request))
        {
            await FailAsync(context, 403, "A request from another origin is not answered.").ConfigureAwait(false);
            return;
        }

        AssistantSettings setting = AssistantSettings.Parse((await store.ReadAsync(AssistantSettings.Name, cancellation).ConfigureAwait(false))?.Value);

        if (!setting.On || setting.ModelOrDefault is not { } modelName)
        {
            await FailAsync(context, 404, setting.On
                ? "The assistant has no model chosen. An administrator chooses one in Organization › Settings."
                : "The assistant is not turned on in this organization. An administrator turns it on in Organization › Settings.")
                .ConfigureAwait(false);
            return;
        }

        if (context.Request.ContentLength > MostRequestBytes)
        {
            await FailAsync(context, 413, $"A conversation may be at most {MostRequestBytes / (1024 * 1024)} MB. Start a new one.").ConfigureAwait(false);
            return;
        }

        AssistantTurnRequest? request;

        try
        {
            request = await JsonSerializer.DeserializeAsync<AssistantTurnRequest>(context.Request.Body, Wire, cancellation).ConfigureAwait(false);
        }
        catch (JsonException)
        {
            request = null;
        }

        if (request is null)
        {
            await FailAsync(context, 400, "The body is not a turn.").ConfigureAwait(false);
            return;
        }

        List<AssistantEntry> conversation = request.Conversation ?? [];

        if (conversation.Count > MostEntries)
        {
            await FailAsync(context, 413, "The conversation is too long. Start a new one.").ConfigureAwait(false);
            return;
        }

        if (!string.IsNullOrWhiteSpace(request.Message))
        {
            if (conversation.Count > 0 && conversation[^1] is { Role: AssistantEntry.Model, Calls.Count: > 0 })
            {
                await FailAsync(context, 409, "A change is waiting for your answer. Approve or decline it before writing again.").ConfigureAwait(false);
                return;
            }

            conversation.Add(new AssistantEntry(AssistantEntry.User, request.Message.Trim()));
        }
        else if (conversation.Count == 0)
        {
            await FailAsync(context, 400, "Write a message.").ConfigureAwait(false);
            return;
        }

        if (pipeline.Pipeline is not { } composed)
        {
            await FailAsync(context, 503, "The server is still starting.").ConfigureAwait(false);
            return;
        }

        string? key = Unsealed(setting, protector);

        if (key is null)
        {
            await FailAsync(context, 500,
                "The assistant's key could not be read on this server: it was sealed with a secret key this server does not hold. An administrator enters it again.")
                .ConfigureAwait(false);
            return;
        }

        McpTiers offered = McpTiers.Read | McpTiers.Edit | (setting.Admin ? McpTiers.Admin : McpTiers.None);
        McpScope scope = new(
            McpCaller.Of(principal),
            offered,
            new InProcessRest(context, composed),
            (record, token) => AdminEndpoints.AuditAsync(
                context, audit, "mcp.call", record.Resource ?? record.Tool,
                AdminEndpoints.Detail(new
                {
                    transport = "assistant",
                    tool = record.Tool,
                    tier = record.Tier.ToString().ToLowerInvariant(),
                    status = record.Status,
                }),
                record.Succeeded, token),
            null,
            McpAuth.Origin(context.Request));

        IReadOnlyList<McpTool> listed = await McpEndpoints.Server.ListedAsync(scope, cancellation).ConfigureAwait(false);
        AssistantTool[] tools =
        [
            .. listed.Select(t => new AssistantTool(new AssistantToolSpec(t.Name, t.Description, t.InputSchema), t.Tier != McpTiers.Read)),
        ];

        int next = 0;

        async Task<AssistantToolResult> RunAsync(AssistantToolCall call, CancellationToken token)
        {
            JsonObject message = new()
            {
                ["jsonrpc"] = "2.0",
                ["id"] = ++next,
                ["method"] = "tools/call",
                ["params"] = new JsonObject { ["name"] = call.Name, ["arguments"] = call.Input.DeepClone() },
            };

            JsonObject? answer = await McpEndpoints.Server.HandleAsync(message, scope, token).ConfigureAwait(false);

            return Result(call.Id, answer);
        }

        try
        {
            AssistantOutcome outcome = await AssistantLoop.RunAsync(
                models.Create(setting.Provider, key),
                modelName,
                Opening(principal.Principal.Name),
                conversation,
                tools,
                request.Confirm ?? true,
                request.Decisions,
                request.Partial,
                RunAsync,
                cancellation).ConfigureAwait(false);

            Dictionary<string, McpTool> byName = listed.ToDictionary(t => t.Name, StringComparer.Ordinal);

            await WriteAsync(context, 200, new
            {
                status = outcome.Status,
                conversation = outcome.Conversation,
                pending = outcome.Pending.Select(c => new
                {
                    id = c.Id,
                    name = c.Name,
                    title = byName.TryGetValue(c.Name, out McpTool? tool) ? tool.Title : c.Name,
                    input = c.Input,
                }),
                partial = outcome.Partial,
                provider = setting.Provider,
                model = modelName,
            }).ConfigureAwait(false);
        }
        catch (AssistantTurnException wrong)
        {
            await FailAsync(context, 409, wrong.Message).ConfigureAwait(false);
        }
        catch (AssistantProviderException failed)
        {
            // A member is told what they can do about it; the provider's own words, with its request id, are for whoever
            // can fix the key (ux review 2026-12-12).
            bool mayFix = principal.Authorization.Allows(Privilege.AdminManageServer);
            await WriteAsync(context, 502, new
            {
                error = new
                {
                    details = mayFix ? new[] { failed.Message } : Array.Empty<string>(),
                    message = ForMembers(failed, mayFix),
                    providerStatus = failed.Status,
                },
            }).ConfigureAwait(false);
        }
    }

    /// <summary>A provider's refusal in words a member can act on.</summary>
    /// <param name="failed">The refusal.</param>
    /// <param name="mayFix">Whether the reader is an administrator who can replace the key, and is told where.</param>
    /// <returns>The sentence.</returns>
    internal static string ForMembers(AssistantProviderException failed, bool mayFix = false)
    {
        ArgumentNullException.ThrowIfNull(failed);

        if (failed.Message.Contains("credit balance", StringComparison.OrdinalIgnoreCase))
        {
            return "The assistant can't work right now: your organization's provider account has no credit left. Tell an administrator.";
        }

        return failed.Status switch
        {
            401 or 403 when mayFix => "The provider refused your organization's API key. Check or replace it in Organization › Settings › Assistant in Studio.",
            401 or 403 => "The assistant can't work right now: your organization's API key was refused. Tell an administrator (Organization › Settings › Assistant in Studio).",
            404 => "The assistant's model was not found at the provider. An administrator chooses another in Organization › Settings › Assistant in Studio.",
            429 => "The provider is busy, or your organization has reached its limit. Try again in a minute.",
            >= 500 => "The provider is busy. Try again in a minute.",
            400 or 413 => "The provider could not take this conversation. Start a new one.",
            null => "The provider could not be reached. Try again.",
            _ => "The provider could not answer. Try again.",
        };
    }

    /// <summary>A tools/call answer as the model reads it.</summary>
    /// <param name="id">The call.</param>
    /// <param name="answer">The JSON-RPC answer.</param>
    /// <returns>The result.</returns>
    internal static AssistantToolResult Result(string id, JsonObject? answer)
    {
        if (answer?["error"] is JsonObject error)
        {
            return new AssistantToolResult(id, error["message"]?.GetValue<string>() ?? "The tool failed.", IsError: true);
        }

        JsonObject result = answer?["result"] as JsonObject ?? [];
        string text = string.Join("\n", (result["content"] as JsonArray ?? [])
            .OfType<JsonObject>()
            .Where(c => c["type"]?.GetValue<string>() == "text")
            .Select(c => c["text"]?.GetValue<string>() ?? string.Empty));

        if (text.Length == 0 && result["structuredContent"] is JsonNode structured)
        {
            text = structured.ToJsonString(McpServer.Wire);
        }

        return new AssistantToolResult(id, text, result["isError"]?.GetValue<bool>() ?? false);
    }

    private static Task FailAsync(HttpContext context, int status, string message) =>
        WriteAsync(context, status, new { error = new { details = Array.Empty<string>(), message } });

    private static async Task WriteAsync(HttpContext context, int status, object body)
    {
        context.Response.StatusCode = status;
        context.Response.ContentType = "application/json; charset=utf-8";
        await JsonSerializer.SerializeAsync(context.Response.Body, body, Wire, context.RequestAborted).ConfigureAwait(false);
    }
}
