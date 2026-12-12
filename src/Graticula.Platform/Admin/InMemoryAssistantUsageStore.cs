using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Graticula.Platform.Tenancy;

namespace Graticula.Platform.Admin;

/// <summary>
/// <see cref="IAssistantUsageStore"/> in memory, for tests and for a host with no platform store. Organisations are kept
/// apart by <see cref="TenantScope"/> as the Postgres store keeps them by its floor.
/// </summary>
public sealed class InMemoryAssistantUsageStore : IAssistantUsageStore
{
    private readonly object _gate = new();
    private readonly Dictionary<(Guid Tenant, DateOnly Month, string Member, string Place, string Provider, string Model), long[]> _rows = [];

    /// <summary>The first day of the month, UTC, that an instant falls in.</summary>
    /// <param name="at">The instant.</param>
    /// <returns>The month.</returns>
    public static DateOnly MonthOf(DateTimeOffset at)
    {
        DateTimeOffset utc = at.ToUniversalTime();

        return new DateOnly(utc.Year, utc.Month, 1);
    }

    /// <inheritdoc/>
    public Task AddAsync(AssistantTokenUse use, DateTimeOffset at, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(use);

        lock (_gate)
        {
            var key = (TenantScope.Effective, MonthOf(at), use.Member, use.Place, use.Provider, use.Model);

            if (!_rows.TryGetValue(key, out long[]? row))
            {
                _rows[key] = row = new long[3];
            }

            row[0] += Math.Max(0, use.InputTokens);
            row[1] += Math.Max(0, use.OutputTokens);
            row[2]++;
        }

        return Task.CompletedTask;
    }

    /// <inheritdoc/>
    public Task<(long Organisation, long Member)> TokensAsync(string member, DateOnly month, CancellationToken cancellationToken)
    {
        lock (_gate)
        {
            var mine = Month(month).ToList();

            return Task.FromResult((
                mine.Sum(r => r.Value[0] + r.Value[1]),
                mine.Where(r => r.Key.Member == member).Sum(r => r.Value[0] + r.Value[1])));
        }
    }

    /// <inheritdoc/>
    public Task<AssistantUsageReport> ReportAsync(DateOnly month, CancellationToken cancellationToken)
    {
        lock (_gate)
        {
            var rows = Month(month).ToList();

            AssistantUsageLine Sum(string name, string? provider, IEnumerable<KeyValuePair<(Guid Tenant, DateOnly Month, string Member, string Place, string Provider, string Model), long[]>> of)
            {
                long[] total = new long[3];

                foreach (var row in of)
                {
                    total[0] += row.Value[0];
                    total[1] += row.Value[1];
                    total[2] += row.Value[2];
                }

                return new AssistantUsageLine(name, provider, total[0], total[1], total[2]);
            }

            static IEnumerable<AssistantUsageLine> Ordered(IEnumerable<AssistantUsageLine> lines) =>
                lines.OrderByDescending(l => l.Tokens).ThenBy(l => l.Name, StringComparer.Ordinal);

            return Task.FromResult(new AssistantUsageReport(
                month,
                Sum("organization", null, rows),
                [.. Ordered(rows.GroupBy(r => r.Key.Member).Select(g => Sum(g.Key, null, g))).Take(IAssistantUsageStore.MostMembers)],
                [.. Ordered(rows.GroupBy(r => r.Key.Place).Select(g => Sum(g.Key, null, g)))],
                [.. Ordered(rows.GroupBy(r => (r.Key.Provider, r.Key.Model)).Select(g => Sum(g.Key.Model, g.Key.Provider, g)))]));
        }
    }

    private IEnumerable<KeyValuePair<(Guid Tenant, DateOnly Month, string Member, string Place, string Provider, string Model), long[]>> Month(DateOnly month)
    {
        Guid tenant = TenantScope.Effective;

        return _rows.Where(r => r.Key.Tenant == tenant && r.Key.Month == month);
    }
}
