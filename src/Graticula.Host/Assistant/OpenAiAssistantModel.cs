using System;
using System.ClientModel;
using System.ClientModel.Primitives;
using System.Collections.Generic;
using System.Linq;
using System.Net.Http;
using System.Text.Json.Nodes;
using System.Threading;
using System.Threading.Tasks;
using OpenAI;
using OpenAI.Chat;
using OpenAI.Models;

namespace Graticula.Host.Assistant;

/// <summary>OpenAI's models, through the official OpenAI SDK's Chat Completions (ADR-346 §5.2).</summary>
/// <remarks>
/// Graticula names no OpenAI model of its own: the administrator picks from what the key's <c>models</c> endpoint lists,
/// so a model OpenAI retires is not a default this server keeps offering.
/// </remarks>
internal sealed class OpenAiAssistantModel : IAssistantModel
{
    /// <summary>What a compatible server that takes no key is sent, since the SDK sends a key always.</summary>
    internal const string NoKey = "none";

    private readonly ApiKeyCredential _key;
    private readonly OpenAIClientOptions _options;
    private readonly string _name;

    /// <summary>Creates the adapter.</summary>
    /// <param name="key">The organization's API key; null or empty only for a compatible server that takes none.</param>
    /// <param name="http">The HTTP client to send through; tests pass one with a stand-in handler.</param>
    /// <param name="endpoint">
    /// A compatible server's address, up to and including its version (ADR-348); null for OpenAI's own.
    /// </param>
    public OpenAiAssistantModel(string? key, HttpClient http, Uri? endpoint = null)
    {
        ArgumentNullException.ThrowIfNull(http);

        if (endpoint is null)
        {
            ArgumentException.ThrowIfNullOrEmpty(key);
        }

        _key = new ApiKeyCredential(string.IsNullOrEmpty(key) ? NoKey : key);
        _options = new OpenAIClientOptions
        {
            Transport = new HttpClientPipelineTransport(http),
            NetworkTimeout = TimeSpan.FromMinutes(5),
        };

        if (endpoint is not null)
        {
            _options.Endpoint = endpoint;
        }

        Provider = endpoint is null ? AssistantSettings.OpenAi : AssistantSettings.Compatible;
        _name = endpoint is null ? "OpenAI" : $"The model server at {endpoint.Authority}";
    }

    /// <inheritdoc/>
    public string Provider { get; }

    /// <inheritdoc/>
    public async Task<AssistantStep> NextAsync(AssistantRequest request, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(request);

        ChatClient chat = new(request.Model, _key, _options);
        ChatCompletionOptions options = new() { MaxOutputTokenCount = request.MaxTokens };

        foreach (AssistantToolSpec tool in request.Tools)
        {
            options.Tools.Add(ChatTool.CreateFunctionTool(tool.Name, tool.Description, BinaryData.FromString(Schema(tool.InputSchema))));
        }

        List<ChatMessage> messages = [new SystemChatMessage(request.System), .. Messages(request.Conversation)];
        ChatCompletion answer;

        try
        {
            answer = (await chat.CompleteChatAsync(messages, options, cancellationToken).ConfigureAwait(false)).Value;
        }
        catch (ClientResultException failed)
        {
            throw new AssistantProviderException($"{_name}: {failed.Message}", failed.Status == 0 ? null : failed.Status, failed);
        }
        catch (Exception failed) when (failed is not OperationCanceledException and not AssistantProviderException)
        {
            throw new AssistantProviderException($"{_name} could not be reached: {failed.Message}", null, failed);
        }

        string text = string.Concat(answer.Content.Where(p => p.Kind == ChatMessageContentPartKind.Text).Select(p => p.Text));
        List<AssistantToolCall> calls =
        [
            .. answer.ToolCalls.Select(c => new AssistantToolCall(
                c.Id, c.FunctionName, Arguments(c.FunctionArguments.ToString()))),
        ];

        AssistantStop stop = answer.FinishReason switch
        {
            ChatFinishReason.ToolCalls => AssistantStop.ToolCalls,
            ChatFinishReason.Length => AssistantStop.Length,
            ChatFinishReason.ContentFilter => AssistantStop.Refused,
            _ => calls.Count > 0 ? AssistantStop.ToolCalls : AssistantStop.Answered,
        };

        if (!string.IsNullOrEmpty(answer.Refusal))
        {
            text = answer.Refusal;
            stop = AssistantStop.Refused;
        }

        // A compatible server (Ollama, a gateway) may send no usage at all: that is 0, not a failure.
        return new AssistantStep(
            text.Length == 0 ? null : text, calls, stop, null,
            Math.Max(0, answer.Usage?.InputTokenCount ?? 0),
            Math.Max(0, answer.Usage?.OutputTokenCount ?? 0));
    }

    /// <inheritdoc/>
    public async Task<IReadOnlyList<string>> ModelsAsync(CancellationToken cancellationToken)
    {
        try
        {
            OpenAIModelClient models = new(_key, _options);
            OpenAIModelCollection listed = (await models.GetModelsAsync(cancellationToken).ConfigureAwait(false)).Value;

            return [.. listed.Select(m => m.Id).Order(StringComparer.Ordinal)];
        }
        catch (ClientResultException failed)
        {
            throw new AssistantProviderException($"{_name}: {failed.Message}", failed.Status == 0 ? null : failed.Status, failed);
        }
        catch (Exception failed) when (failed is not OperationCanceledException and not AssistantProviderException)
        {
            throw new AssistantProviderException($"{_name} could not be reached: {failed.Message}", null, failed);
        }
    }

    private static IEnumerable<ChatMessage> Messages(IReadOnlyList<AssistantEntry> conversation)
    {
        foreach (AssistantEntry entry in conversation)
        {
            switch (entry.Role)
            {
                case AssistantEntry.User:
                    yield return new UserChatMessage(entry.Text ?? string.Empty);
                    break;

                case AssistantEntry.Model when entry.Calls is { Count: > 0 } asked:
                    AssistantChatMessage calling = new(asked.Select(c =>
                        ChatToolCall.CreateFunctionToolCall(c.Id, c.Name, BinaryData.FromString(c.Input.ToJsonString()))));

                    if (!string.IsNullOrEmpty(entry.Text))
                    {
                        calling.Content.Add(ChatMessageContentPart.CreateTextPart(entry.Text));
                    }

                    yield return calling;
                    break;

                case AssistantEntry.Model:
                    yield return new AssistantChatMessage(entry.Text ?? "…");
                    break;

                case AssistantEntry.Tool:
                    foreach (AssistantToolResult result in entry.Results ?? [])
                    {
                        yield return new ToolChatMessage(result.Id, result.Text);
                    }

                    break;
            }
        }
    }

    /// <summary>A tool's schema as Chat Completions takes it: an object always has its properties, even none.</summary>
    private static string Schema(JsonObject schema)
    {
        JsonObject sent = (JsonObject)schema.DeepClone();
        sent["type"] ??= "object";
        sent["properties"] ??= new JsonObject();

        return sent.ToJsonString();
    }

    private static JsonObject Arguments(string written)
    {
        try
        {
            return JsonNode.Parse(written) as JsonObject ?? [];
        }
        catch (System.Text.Json.JsonException)
        {
            return [];
        }
    }
}
