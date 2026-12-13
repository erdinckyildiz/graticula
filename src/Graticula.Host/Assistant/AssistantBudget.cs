using System;
using System.Collections.Generic;
using System.Globalization;
using System.Threading;
using System.Threading.Tasks;
using Graticula.Platform.Admin;
using Microsoft.Extensions.Logging;

namespace Graticula.Host.Assistant;

/// <summary>Which limit a <see cref="AssistantBudgetState"/> is.</summary>
internal static class AssistantBudgetScope
{
    /// <summary>The organisation's monthly budget.</summary>
    public const string Organisation = "organization";

    /// <summary>The default each member has.</summary>
    public const string Member = "member";
}

/// <summary>The tighter of the two monthly limits, with what is used against it.</summary>
/// <param name="Scope">An <see cref="AssistantBudgetScope"/>.</param>
/// <param name="Used">The tokens used this month against that limit.</param>
/// <param name="Limit">The limit, in tokens.</param>
/// <param name="Resets">The instant it resets: the first day of next month, UTC.</param>
internal sealed record AssistantBudgetState(string Scope, long Used, long Limit, DateTimeOffset Resets)
{
    /// <summary>Whether the limit is reached.</summary>
    public bool Exhausted => Used >= Limit;

    /// <summary>What a refusal says: which limit, how much, and when it resets, in plain words.</summary>
    public string Refusal =>
        (Scope == AssistantBudgetScope.Organisation
            ? $"Your organization has used its monthly assistant budget ({Used:N0} of {Limit:N0} tokens)."
            : $"You have used your monthly assistant allowance ({Used:N0} of {Limit:N0} tokens).")
        + $" It resets on {Resets.ToString("d MMMM yyyy", CultureInfo.InvariantCulture)} (UTC)."
        + (Scope == AssistantBudgetScope.Organisation
            ? " An administrator can raise it in Organization › Settings › AI assistants › Assistant."
            : " An administrator can raise it in Organization › Settings › AI assistants › Assistant, or you can wait for the reset.");
}

/// <summary>
/// The monthly token budget (ADR-348 §6): what is used against the organisation's limit and the member's, which is the
/// tighter, and when it resets. Tokens are input and output together, in the calendar month, UTC.
/// </summary>
internal static class AssistantBudget
{
    /// <summary>The tighter limit, or null when neither is set.</summary>
    /// <param name="setting">The organisation's setting.</param>
    /// <param name="organisationUsed">What the organisation has used this month.</param>
    /// <param name="memberUsed">What the member has used this month.</param>
    /// <param name="now">The instant.</param>
    /// <returns>The state, or null.</returns>
    /// <remarks>The tighter is the one with the least left; at a tie, the organisation's, which an administrator can raise.</remarks>
    public static AssistantBudgetState? Tighter(AssistantSettings setting, long organisationUsed, long memberUsed, DateTimeOffset now)
    {
        ArgumentNullException.ThrowIfNull(setting);

        DateTimeOffset resets = ResetsAfter(now);
        AssistantBudgetState? organisation = setting.MonthlyTokens is { } o
            ? new AssistantBudgetState(AssistantBudgetScope.Organisation, organisationUsed, o, resets)
            : null;
        AssistantBudgetState? member = setting.MemberMonthlyTokens is { } m
            ? new AssistantBudgetState(AssistantBudgetScope.Member, memberUsed, m, resets)
            : null;

        return organisation is null ? member
            : member is null ? organisation
            : member.Limit - member.Used < organisation.Limit - organisation.Used ? member : organisation;
    }

    /// <summary>The first day of the month after the instant's, UTC.</summary>
    /// <param name="now">The instant.</param>
    /// <returns>Midnight UTC.</returns>
    public static DateTimeOffset ResetsAfter(DateTimeOffset now)
    {
        DateOnly next = InMemoryAssistantUsageStore.MonthOf(now).AddMonths(1);

        return new DateTimeOffset(next.Year, next.Month, 1, 0, 0, 0, TimeSpan.Zero);
    }

    /// <summary>Reads this month's use and returns the tighter limit; null, without reading, when none is set.</summary>
    /// <param name="setting">The organisation's setting.</param>
    /// <param name="usage">The store.</param>
    /// <param name="member">The member's user name.</param>
    /// <param name="now">The instant.</param>
    /// <param name="cancellationToken">Cancellation.</param>
    /// <returns>The state, or null when neither limit is set.</returns>
    public static async Task<AssistantBudgetState?> StateAsync(
        AssistantSettings setting, IAssistantUsageStore usage, string member, DateTimeOffset now, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(setting);
        ArgumentNullException.ThrowIfNull(usage);

        if (setting.MonthlyTokens is null && setting.MemberMonthlyTokens is null)
        {
            return null;
        }

        (long organisation, long mine) = await usage.TokensAsync(member, InMemoryAssistantUsageStore.MonthOf(now), cancellationToken).ConfigureAwait(false);

        return Tighter(setting, organisation, mine, now);
    }
}

/// <summary>
/// A model that counts what it uses: after every call, whatever the loop or the helper does next, the tokens the provider
/// reported are added to the member's month. A refused call used none and adds nothing.
/// </summary>
/// <remarks>
/// A count that cannot be written is logged and the answer is still returned: the call has been paid for, and failing the
/// member's turn would only lose the answer as well as the count.
/// </remarks>
internal sealed partial class MeteredAssistantModel(
    IAssistantModel inner, IAssistantUsageStore usage, string member, string place, string model, ILogger? log = null) : IAssistantModel
{
    /// <inheritdoc/>
    public string Provider => inner.Provider;

    /// <inheritdoc/>
    public async Task<AssistantStep> NextAsync(AssistantRequest request, CancellationToken cancellationToken)
    {
        AssistantStep step = await inner.NextAsync(request, cancellationToken).ConfigureAwait(false);

        try
        {
            // Not the request's token: the call is already made, and a cancelled request must still be counted.
            await usage.AddAsync(
                new AssistantTokenUse(member, place, inner.Provider, model, step.InputTokens, step.OutputTokens),
                DateTimeOffset.UtcNow, CancellationToken.None).ConfigureAwait(false);
        }
        catch (Exception failed) when (failed is not OperationCanceledException)
        {
            if (log is not null)
            {
                CountFailed(log, failed, member, place);
            }
        }

        return step;
    }

    /// <inheritdoc/>
    public Task<IReadOnlyList<string>> ModelsAsync(CancellationToken cancellationToken) => inner.ModelsAsync(cancellationToken);

    [LoggerMessage(Level = LogLevel.Warning, Message = "The assistant's tokens for {Member} in {Place} could not be counted.")]
    private static partial void CountFailed(ILogger log, Exception exception, string member, string place);
}
