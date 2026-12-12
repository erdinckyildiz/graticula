using System;
using System.Collections.Generic;
using System.Linq;
using System.Net.Http;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Threading;
using System.Threading.Tasks;
using Anthropic;
using Anthropic.Exceptions;
using Anthropic.Models.Messages;

namespace Graticula.Host.Assistant;

/// <summary>Claude, through the official Anthropic SDK (ADR-346 §5.2).</summary>
/// <remarks>
/// <para>
/// <b>The key is the organization's and nothing else.</b> The SDK looks for credentials of its own — an
/// <c>ANTHROPIC_API_KEY</c> in the environment, a signed-in profile — when none is given, and a server that found one
/// would bill an account nobody chose. The SDK reads none of them once <c>ApiKey</c> is given (its documentation: "the one
/// you pass is used and no credential is read from the environment"), and the key is always given.
/// </para>
/// <para>
/// An assistant entry this adapter wrote is sent back as the blocks it came in (<c>new ContentBlockParam(json)</c>), so a
/// thinking block keeps its signature, which the API checks.
/// </para>
/// </remarks>
[System.Diagnostics.CodeAnalysis.SuppressMessage("Reliability", "CA1001",
    Justification = "The client is not disposed: its HttpClient is shared and belongs to AssistantModels, and the SDK does not say whether disposing the client disposes the HttpClient it was given.")]
internal sealed class AnthropicAssistantModel : IAssistantModel
{
    /// <summary>The model an administrator is offered first.</summary>
    public const string DefaultModel = "claude-opus-5-5";

    private readonly AnthropicClient _client;

    /// <summary>Creates the adapter.</summary>
    /// <param name="key">The organization's API key.</param>
    /// <param name="http">The HTTP client to send through; tests pass one with a stand-in handler.</param>
    public AnthropicAssistantModel(string key, HttpClient http)
    {
        ArgumentException.ThrowIfNullOrEmpty(key);
        ArgumentNullException.ThrowIfNull(http);

        _client = new AnthropicClient
        {
            ApiKey = key,
            HttpClient = http,
            MaxRetries = 2,
            Timeout = TimeSpan.FromMinutes(5),
        };
    }

    /// <inheritdoc/>
    public string Provider => AssistantSettings.Anthropic;

    /// <inheritdoc/>
    public async Task<AssistantStep> NextAsync(AssistantRequest request, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(request);

        MessageCreateParams parameters = new()
        {
            Model = request.Model,
            MaxTokens = request.MaxTokens,
            System = request.System,
            Messages = [.. Messages(request.Conversation)],
            Tools = [.. request.Tools.Select(t => (ToolUnion)Tool(t))],
        };

        Message answer;

        try
        {
            answer = await _client.Messages.Create(parameters, cancellationToken).ConfigureAwait(false);
        }
        catch (AnthropicApiException failed)
        {
            throw new AssistantProviderException($"Anthropic: {failed.Message}", (int?)failed.StatusCode, failed);
        }
        catch (Exception failed) when (failed is not OperationCanceledException and not AssistantProviderException)
        {
            throw new AssistantProviderException($"Anthropic could not be reached: {failed.Message}", null, failed);
        }

        StringBuilder text = new();
        List<AssistantToolCall> calls = [];
        JsonArray raw = [];

        foreach (ContentBlock block in answer.Content)
        {
            raw.Add(JsonNode.Parse(block.Json.GetRawText()));

            if (block.TryPickText(out TextBlock? written))
            {
                text.Append(written.Text);
            }
            else if (block.TryPickToolUse(out ToolUseBlock? use))
            {
                calls.Add(new AssistantToolCall(use.ID, use.Name, JsonSerializer.SerializeToNode(use.Input) as JsonObject ?? []));
            }
        }

        string? reason = answer.StopReason?.Raw();
        AssistantStop stop = reason switch
        {
            "tool_use" => AssistantStop.ToolCalls,
            "max_tokens" => AssistantStop.Length,
            "refusal" => AssistantStop.Refused,
            _ => calls.Count > 0 ? AssistantStop.ToolCalls : AssistantStop.Answered,
        };

        // The tokens it billed; the SDK's counts are not nullable, but a stand-in server may leave them out.
        long input = Math.Max(0, answer.Usage?.InputTokens ?? 0);
        long output = Math.Max(0, answer.Usage?.OutputTokens ?? 0);

        return new AssistantStep(text.Length == 0 ? null : text.ToString(), calls, stop, raw, input, output);
    }

    /// <inheritdoc/>
    public async Task<IReadOnlyList<string>> ModelsAsync(CancellationToken cancellationToken)
    {
        try
        {
            var page = await _client.Models.List(cancellationToken: cancellationToken).ConfigureAwait(false);

            return [.. page.Items.Select(m => m.ID)];
        }
        catch (AnthropicApiException failed)
        {
            throw new AssistantProviderException($"Anthropic: {failed.Message}", (int?)failed.StatusCode, failed);
        }
        catch (Exception failed) when (failed is not OperationCanceledException and not AssistantProviderException)
        {
            throw new AssistantProviderException($"Anthropic could not be reached: {failed.Message}", null, failed);
        }
    }

    private static IEnumerable<MessageParam> Messages(IReadOnlyList<AssistantEntry> conversation)
    {
        foreach (AssistantEntry entry in conversation)
        {
            switch (entry.Role)
            {
                case AssistantEntry.User:
                    yield return new UserMessageParam { Content = entry.Text ?? string.Empty };
                    break;

                case AssistantEntry.Model:
                    yield return new AssistantMessageParam { Content = Blocks(entry) };
                    break;

                case AssistantEntry.Tool:
                    yield return new UserMessageParam
                    {
                        Content = (entry.Results ?? []).Select(r => (ContentBlockParam)new ToolResultBlockParam
                        {
                            ToolUseID = r.Id,
                            Content = r.Text,
                            IsError = r.IsError,
                        }).ToList(),
                    };
                    break;
            }
        }
    }

    private static List<ContentBlockParam> Blocks(AssistantEntry entry)
    {
        if (entry.Provider == AssistantSettings.Anthropic && entry.Raw is JsonArray raw && raw.Count > 0)
        {
            return [.. raw.Select(b => new ContentBlockParam(JsonSerializer.Deserialize<JsonElement>(b!.ToJsonString())))];
        }

        // Another provider's entry, or one with nothing raw: what it said and what it asked for, in Anthropic's terms.
        List<ContentBlockParam> blocks = [];

        if (!string.IsNullOrEmpty(entry.Text))
        {
            blocks.Add(new TextBlockParam { Text = entry.Text });
        }

        foreach (AssistantToolCall call in entry.Calls ?? [])
        {
            blocks.Add(new ToolUseBlockParam
            {
                ID = call.Id,
                Name = call.Name,
                Input = JsonSerializer.Deserialize<Dictionary<string, JsonElement>>(call.Input.ToJsonString()) ?? [],
            });
        }

        if (blocks.Count == 0)
        {
            blocks.Add(new TextBlockParam { Text = "…" });
        }

        return blocks;
    }

    private static Tool Tool(AssistantToolSpec spec)
    {
        Dictionary<string, JsonElement> properties = spec.InputSchema["properties"] is JsonObject named
            ? named.ToDictionary(p => p.Key, p => JsonSerializer.Deserialize<JsonElement>(p.Value?.ToJsonString() ?? "{}"))
            : [];

        List<string> required = spec.InputSchema["required"] is JsonArray listed
            ? [.. listed.Select(r => r?.GetValue<string>()).OfType<string>()]
            : [];

        return new Tool
        {
            Name = spec.Name,
            Description = spec.Description,
            InputSchema = new() { Properties = properties, Required = required },
        };
    }
}
