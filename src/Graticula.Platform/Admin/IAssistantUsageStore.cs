using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;

namespace Graticula.Platform.Admin;

/// <summary>What one model call used, as the provider reported it (ADR-348 §6).</summary>
/// <param name="Member">The member's user name.</param>
/// <param name="Place">The place in Studio the call was made for.</param>
/// <param name="Provider"><c>anthropic</c>, <c>openai</c> or <c>compatible</c>.</param>
/// <param name="Model">The model's identifier.</param>
/// <param name="InputTokens">Tokens read; 0 when the provider did not say.</param>
/// <param name="OutputTokens">Tokens written; 0 when the provider did not say.</param>
public sealed record AssistantTokenUse(string Member, string Place, string Provider, string Model, long InputTokens, long OutputTokens);

/// <summary>One line of a month's usage: a member, a place or a model, with what it used.</summary>
/// <param name="Name">The member, the place, or the model.</param>
/// <param name="Provider">The provider, on a model's line; otherwise null.</param>
/// <param name="InputTokens">Tokens read.</param>
/// <param name="OutputTokens">Tokens written.</param>
/// <param name="Calls">Model calls made.</param>
public sealed record AssistantUsageLine(string Name, string? Provider, long InputTokens, long OutputTokens, long Calls)
{
    /// <summary>Input and output together: what a budget counts.</summary>
    public long Tokens => InputTokens + OutputTokens;
}

/// <summary>An organisation's month of assistant usage.</summary>
/// <param name="Month">The month's first day, UTC.</param>
/// <param name="Organisation">Everything the organisation used.</param>
/// <param name="ByMember">Each member, most first.</param>
/// <param name="ByPlace">Each place, most first.</param>
/// <param name="ByModel">Each model, most first.</param>
public sealed record AssistantUsageReport(
    DateOnly Month,
    AssistantUsageLine Organisation,
    IReadOnlyList<AssistantUsageLine> ByMember,
    IReadOnlyList<AssistantUsageLine> ByPlace,
    IReadOnlyList<AssistantUsageLine> ByModel);

/// <summary>
/// The tokens the assistant has used, kept per organisation, member, month, place, provider and model, so a monthly budget
/// can be enforced and read (ADR-348 §6). Scoped to the organisation of the work in progress, as the settings are.
/// </summary>
public interface IAssistantUsageStore
{
    /// <summary>The most members a report lists.</summary>
    const int MostMembers = 100;

    /// <summary>Adds one model call. Safe under concurrency: the counts are added to, never read and written back.</summary>
    /// <param name="use">What the call used.</param>
    /// <param name="at">When it was made; its month (UTC) is the one it counts in.</param>
    /// <param name="cancellationToken">Cancellation.</param>
    /// <returns>A task.</returns>
    Task AddAsync(AssistantTokenUse use, DateTimeOffset at, CancellationToken cancellationToken);

    /// <summary>The tokens, input and output together, the organisation and one member have used in a month.</summary>
    /// <param name="member">The member's user name.</param>
    /// <param name="month">The month's first day.</param>
    /// <param name="cancellationToken">Cancellation.</param>
    /// <returns>The organisation's total and the member's.</returns>
    Task<(long Organisation, long Member)> TokensAsync(string member, DateOnly month, CancellationToken cancellationToken);

    /// <summary>A month's usage in full.</summary>
    /// <param name="month">The month's first day.</param>
    /// <param name="cancellationToken">Cancellation.</param>
    /// <returns>The report.</returns>
    Task<AssistantUsageReport> ReportAsync(DateOnly month, CancellationToken cancellationToken);
}
