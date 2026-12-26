using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;

namespace Graticula.Host.Assistant;

/// <summary>A tool the assistant may call, and whether calling it changes anything.</summary>
/// <param name="Spec">The tool as the model is told of it.</param>
/// <param name="Changes">True for the edit and administration tiers: what <i>ask before each change</i> stops for.</param>
internal sealed record AssistantTool(AssistantToolSpec Spec, bool Changes);

/// <summary>How a turn ended.</summary>
internal static class AssistantStatus
{
    /// <summary>The model answered.</summary>
    public const string Answered = "answered";

    /// <summary>Changes wait for the user's approval.</summary>
    public const string Waiting = "waiting";

    /// <summary>The turn used every model call it may.</summary>
    public const string Limit = "limit";

    /// <summary>The model ran out of room in an answer.</summary>
    public const string Length = "length";

    /// <summary>The model, or its provider, declined.</summary>
    public const string Refused = "refused";

    /// <summary>
    /// The model ended its answer with no words and no tool call. Seen from a small local model behind Ollama given the whole
    /// tool list (ADR-348 condition 2): the panel showed nothing at all, as if the message had not been sent.
    /// </summary>
    public const string Empty = "empty";
}

/// <summary>What a turn leaves.</summary>
/// <param name="Conversation">The conversation, with the turn added.</param>
/// <param name="Pending">The changes waiting for approval, in the order the model asked for them.</param>
/// <param name="Partial">The answers of the same message's calls that did not wait, which come back with the decisions.</param>
/// <param name="Status">An <see cref="AssistantStatus"/>.</param>
internal sealed record AssistantOutcome(
    IReadOnlyList<AssistantEntry> Conversation,
    IReadOnlyList<AssistantToolCall> Pending,
    IReadOnlyList<AssistantToolResult> Partial,
    string Status);

/// <summary>The request a turn could not start from, in words for the user.</summary>
/// <param name="message">What was wrong.</param>
internal sealed class AssistantTurnException(string message) : Exception(message);

/// <summary>
/// One turn of Studio's assistant (ADR-346 §5.5): ask the model, run what it asks for, and stop when it answers, when a
/// change waits for the user, or after <see cref="MostModelCalls"/> calls.
/// </summary>
internal static class AssistantLoop
{
    /// <summary>The most model calls in one turn (ADR-346 §5.9 (d), INFERRED).</summary>
    public const int MostModelCalls = 16;

    /// <summary>The most a model writes in one answer (ADR-346 §5.9 (d), INFERRED).</summary>
    public const int MostTokens = 8192;

    /// <summary>What a declined change tells the model.</summary>
    public const string Declined = "The user declined this change. It was not made.";

    /// <summary>Runs a turn.</summary>
    /// <param name="model">The provider.</param>
    /// <param name="modelName">The model.</param>
    /// <param name="system">The instructions.</param>
    /// <param name="conversation">The conversation so far, with the user's new message already added if there is one.</param>
    /// <param name="tools">The tools the user may call.</param>
    /// <param name="confirm">Whether changes wait for approval.</param>
    /// <param name="decisions">The user's answers to the changes that were waiting, by call id: true to make it.</param>
    /// <param name="partial">The answers already given to the waiting message's other calls.</param>
    /// <param name="run">Runs one tool as the user.</param>
    /// <param name="cancellationToken">Cancellation.</param>
    /// <returns>The outcome.</returns>
    /// <exception cref="AssistantTurnException">A change waits and the request did not answer it.</exception>
    /// <exception cref="AssistantProviderException">The provider refused or failed.</exception>
    public static async Task<AssistantOutcome> RunAsync(
        IAssistantModel model,
        string modelName,
        string system,
        IReadOnlyList<AssistantEntry> conversation,
        IReadOnlyList<AssistantTool> tools,
        bool confirm,
        IReadOnlyDictionary<string, bool>? decisions,
        IReadOnlyList<AssistantToolResult>? partial,
        Func<AssistantToolCall, CancellationToken, Task<AssistantToolResult>> run,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(model);
        ArgumentNullException.ThrowIfNull(conversation);
        ArgumentNullException.ThrowIfNull(tools);
        ArgumentNullException.ThrowIfNull(run);

        List<AssistantEntry> kept = [.. conversation];
        Dictionary<string, AssistantTool> byName = tools.ToDictionary(t => t.Spec.Name, StringComparer.Ordinal);

        // A message whose calls have no answers yet is the one that waited: answer it from the decisions first.
        if (kept.Count > 0 && kept[^1] is { Role: AssistantEntry.Model, Calls: { Count: > 0 } waited })
        {
            Dictionary<string, AssistantToolResult> given = (partial ?? []).ToDictionary(r => r.Id, StringComparer.Ordinal);
            List<AssistantToolResult> results = [];

            foreach (AssistantToolCall call in waited)
            {
                if (given.TryGetValue(call.Id, out AssistantToolResult? answered))
                {
                    results.Add(answered with { Text = Cut(answered.Text) });
                }
                else if (decisions is not null && decisions.TryGetValue(call.Id, out bool make))
                {
                    results.Add(make
                        ? await RunOneAsync(call, byName, run, cancellationToken).ConfigureAwait(false)
                        : new AssistantToolResult(call.Id, Declined, IsError: true));
                }
                else if (!Changes(call, byName))
                {
                    results.Add(await RunOneAsync(call, byName, run, cancellationToken).ConfigureAwait(false));
                }
                else
                {
                    throw new AssistantTurnException(
                        $"The change '{call.Name}' is waiting for your answer. Approve or decline it before going on.");
                }
            }

            kept.Add(new AssistantEntry(AssistantEntry.Tool, Results: results));
        }

        AssistantTool[] offered = [.. tools];
        AssistantToolSpec[] specs = [.. offered.Select(t => t.Spec)];

        for (int asked = 0; asked < MostModelCalls; asked++)
        {
            AssistantStep step = await model.NextAsync(
                new AssistantRequest(modelName, system, [.. kept], specs, MostTokens), cancellationToken).ConfigureAwait(false);

            if (step.Stop == AssistantStop.Length && step.Calls.Count > 0)
            {
                // A call cut off at the limit may carry half its arguments, so none of it runs, and the entry keeps only its
                // text: a call left without an answer would be refused by the provider on the next turn.
                kept.Add(new AssistantEntry(AssistantEntry.Model, step.Text ?? "…"));

                return new AssistantOutcome(kept, [], [], AssistantStatus.Length);
            }

            kept.Add(new AssistantEntry(AssistantEntry.Model, step.Text, step.Calls.Count == 0 ? null : step.Calls, Provider: model.Provider, Raw: step.Raw));

            if (step.Calls.Count == 0)
            {
                return new AssistantOutcome(kept, [], [], step.Stop switch
                {
                    AssistantStop.Length => AssistantStatus.Length,
                    AssistantStop.Refused => AssistantStatus.Refused,
                    _ when string.IsNullOrWhiteSpace(step.Text) => AssistantStatus.Empty,
                    _ => AssistantStatus.Answered,
                });
            }

            List<AssistantToolResult> results = [];
            List<AssistantToolCall> pending = [];

            foreach (AssistantToolCall call in step.Calls)
            {
                if (confirm && Changes(call, byName))
                {
                    pending.Add(call);
                    continue;
                }

                results.Add(await RunOneAsync(call, byName, run, cancellationToken).ConfigureAwait(false));
            }

            if (pending.Count > 0)
            {
                return new AssistantOutcome(kept, pending, results, AssistantStatus.Waiting);
            }

            kept.Add(new AssistantEntry(AssistantEntry.Tool, Results: results));
        }

        return new AssistantOutcome(kept, [], [], AssistantStatus.Limit);
    }

    private static bool Changes(AssistantToolCall call, Dictionary<string, AssistantTool> byName) =>
        byName.TryGetValue(call.Name, out AssistantTool? tool) && tool.Changes;

    private static async Task<AssistantToolResult> RunOneAsync(
        AssistantToolCall call,
        Dictionary<string, AssistantTool> byName,
        Func<AssistantToolCall, CancellationToken, Task<AssistantToolResult>> run,
        CancellationToken cancellationToken)
    {
        if (!byName.ContainsKey(call.Name))
        {
            return new AssistantToolResult(call.Id, $"There is no tool '{call.Name}' here.", IsError: true);
        }

        AssistantToolResult result = await run(call, cancellationToken).ConfigureAwait(false);

        return result with { Id = call.Id, Text = Cut(result.Text) };
    }

    private static string Cut(string text) =>
        text.Length <= Mcp.McpServer.TextCeiling ? text : string.Concat(text.AsSpan(0, Mcp.McpServer.TextCeiling), "\n[cut]");
}
