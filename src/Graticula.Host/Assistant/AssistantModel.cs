using System;
using System.Collections.Generic;
using System.Text.Json.Nodes;
using System.Threading;
using System.Threading.Tasks;

namespace Graticula.Host.Assistant;

/// <summary>
/// A language model Studio's assistant talks to (ADR-346 §5.2): the port between the conversation and a provider's SDK.
/// </summary>
/// <remarks>
/// Every type here is Graticula's own. A provider's SDK types stay inside its adapter, and <c>AssistantPortTests</c> fails
/// the build if one is named anywhere else, so a third provider is an adapter rather than a change to the loop.
/// </remarks>
internal interface IAssistantModel
{
    /// <summary>The provider's name as the setting stores it: <c>anthropic</c> or <c>openai</c>.</summary>
    string Provider { get; }

    /// <summary>Asks the model for its next message.</summary>
    /// <param name="request">The conversation, the tools and the limits.</param>
    /// <param name="cancellationToken">Cancellation.</param>
    /// <returns>What the model said and which tools it asked for.</returns>
    /// <exception cref="AssistantProviderException">The provider refused or failed.</exception>
    Task<AssistantStep> NextAsync(AssistantRequest request, CancellationToken cancellationToken);

    /// <summary>The models the key may use, for the administrator's list.</summary>
    /// <param name="cancellationToken">Cancellation.</param>
    /// <returns>Model identifiers.</returns>
    /// <exception cref="AssistantProviderException">The provider refused or failed.</exception>
    Task<IReadOnlyList<string>> ModelsAsync(CancellationToken cancellationToken);
}

/// <summary>Makes the model for a provider and a key; tests put a stand-in in its place.</summary>
internal interface IAssistantModels
{
    /// <summary>The model client for a provider.</summary>
    /// <param name="provider"><c>anthropic</c>, <c>openai</c> or <c>compatible</c>.</param>
    /// <param name="key">The organization's API key; null only for a compatible server that takes none.</param>
    /// <param name="endpoint">A compatible server's address; null for the others.</param>
    /// <returns>The client.</returns>
    IAssistantModel Create(string provider, string? key, Uri? endpoint = null);
}

/// <summary>One entry of a conversation, as the browser keeps it between turns (ADR-346 §5.5).</summary>
/// <param name="Role"><c>user</c>, <c>assistant</c> or <c>tool</c>.</param>
/// <param name="Text">What the person or the model wrote.</param>
/// <param name="Calls">The tools an assistant entry asked for.</param>
/// <param name="Results">What those tools answered, in a tool entry.</param>
/// <param name="Provider">The provider that wrote an assistant entry, which is the only one that reads <paramref name="Raw"/>.</param>
/// <param name="Raw">
/// The provider's own form of the entry, carried unread so that what it must see again — a signed thinking block — comes
/// back unchanged. Another provider ignores it.
/// </param>
internal sealed record AssistantEntry(
    string Role,
    string? Text = null,
    IReadOnlyList<AssistantToolCall>? Calls = null,
    IReadOnlyList<AssistantToolResult>? Results = null,
    string? Provider = null,
    JsonNode? Raw = null)
{
    /// <summary>The role of what a person writes.</summary>
    public const string User = "user";

    /// <summary>The role of what the model writes.</summary>
    public const string Model = "assistant";

    /// <summary>The role of the tools' answers.</summary>
    public const string Tool = "tool";
}

/// <summary>A tool the model asked for.</summary>
/// <param name="Id">The provider's id for the call, which its result names.</param>
/// <param name="Name">The tool.</param>
/// <param name="Input">Its arguments.</param>
internal sealed record AssistantToolCall(string Id, string Name, JsonObject Input);

/// <summary>What a tool answered.</summary>
/// <param name="Id">The call it answers.</param>
/// <param name="Text">The answer, as text.</param>
/// <param name="IsError">Whether the tool failed or was refused.</param>
internal sealed record AssistantToolResult(string Id, string Text, bool IsError);

/// <summary>A tool as the model is told of it.</summary>
/// <param name="Name">Its name.</param>
/// <param name="Description">What it does.</param>
/// <param name="InputSchema">Its arguments, as JSON Schema.</param>
internal sealed record AssistantToolSpec(string Name, string Description, JsonObject InputSchema);

/// <summary>One call to the model.</summary>
/// <param name="Model">The model's identifier.</param>
/// <param name="System">The instructions that come before the conversation.</param>
/// <param name="Conversation">The conversation so far.</param>
/// <param name="Tools">The tools it may ask for.</param>
/// <param name="MaxTokens">The most it may write.</param>
internal sealed record AssistantRequest(
    string Model,
    string System,
    IReadOnlyList<AssistantEntry> Conversation,
    IReadOnlyList<AssistantToolSpec> Tools,
    int MaxTokens);

/// <summary>Why the model stopped.</summary>
internal enum AssistantStop
{
    /// <summary>It answered.</summary>
    Answered,

    /// <summary>It asked for tools.</summary>
    ToolCalls,

    /// <summary>It ran out of room.</summary>
    Length,

    /// <summary>It declined, or the provider's filter did.</summary>
    Refused,
}

/// <summary>The model's next message.</summary>
/// <param name="Text">What it wrote, or null.</param>
/// <param name="Calls">The tools it asked for.</param>
/// <param name="Stop">Why it stopped.</param>
/// <param name="Raw">The provider's own form of the message (<see cref="AssistantEntry.Raw"/>).</param>
/// <param name="InputTokens">The tokens the call read, as the provider counted them; 0 when it did not say (a compatible server may not).</param>
/// <param name="OutputTokens">The tokens the call wrote, as the provider counted them; 0 when it did not say.</param>
internal sealed record AssistantStep(
    string? Text,
    IReadOnlyList<AssistantToolCall> Calls,
    AssistantStop Stop,
    JsonNode? Raw,
    long InputTokens = 0,
    long OutputTokens = 0);

/// <summary>A provider refused or failed: a wrong key, no credit, a rate limit, a model that does not exist.</summary>
/// <param name="message">The provider's words, which the user is shown.</param>
/// <param name="status">The provider's HTTP status, when there was one.</param>
/// <param name="inner">The SDK's exception.</param>
internal sealed class AssistantProviderException(string message, int? status, Exception? inner = null) : Exception(message, inner)
{
    /// <summary>The provider's HTTP status, when there was one.</summary>
    public int? Status { get; } = status;
}
