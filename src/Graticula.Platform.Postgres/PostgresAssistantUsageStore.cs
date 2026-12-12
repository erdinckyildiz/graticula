using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using Graticula.Platform.Admin;
using Npgsql;

namespace Graticula.Platform.Postgres;

/// <summary>The assistant's token use in the platform store's <c>assistant_usage</c> — migration 156, ADR-348 §6.</summary>
/// <remarks>
/// <b>Added to, never read and written back</b>: <c>insert … on conflict do update set n = assistant_usage.n + excluded.n</c>
/// is one atomic statement, so two members' calls landing in the same second lose nothing. Reads name the organisation
/// the work is in rather than leaning on the floor alone, because a deployment of one organisation does not set one.
/// </remarks>
public sealed class PostgresAssistantUsageStore : IAssistantUsageStore
{
    private const string Mine = "tenant_id = coalesce(graticula_tenant(), '10000000-0000-0000-0000-000000000001'::uuid)";

    private readonly NpgsqlDataSource _root;

    /// <summary>The tenant's connections where the deployment holds several (ADR-204), otherwise the store's own.</summary>
    private TenantSource _dataSource => TenantDataSources.Route(_root);

    /// <summary>Uses the platform store.</summary>
    /// <param name="dataSource">Its data source.</param>
    public PostgresAssistantUsageStore(NpgsqlDataSource dataSource)
    {
        ArgumentNullException.ThrowIfNull(dataSource);
        _root = dataSource;
    }

    /// <inheritdoc/>
    public async Task AddAsync(AssistantTokenUse use, DateTimeOffset at, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(use);

        await using NpgsqlCommand command = _dataSource.CreateCommand(
            """
            insert into assistant_usage (member, month, place, provider, model, input_tokens, output_tokens, calls)
            values (@member, @month, @place, @provider, @model, @input, @output, 1)
            on conflict (tenant_id, month, member, place, provider, model) do update
               set input_tokens  = assistant_usage.input_tokens  + excluded.input_tokens,
                   output_tokens = assistant_usage.output_tokens + excluded.output_tokens,
                   calls         = assistant_usage.calls + 1
            """);
        command.Parameters.AddWithValue("member", use.Member);
        command.Parameters.AddWithValue("month", InMemoryAssistantUsageStore.MonthOf(at));
        command.Parameters.AddWithValue("place", use.Place);
        command.Parameters.AddWithValue("provider", use.Provider);
        command.Parameters.AddWithValue("model", use.Model);
        command.Parameters.AddWithValue("input", Math.Max(0, use.InputTokens));
        command.Parameters.AddWithValue("output", Math.Max(0, use.OutputTokens));

        await command.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
    }

    /// <inheritdoc/>
    public async Task<(long Organisation, long Member)> TokensAsync(string member, DateOnly month, CancellationToken cancellationToken)
    {
        await using NpgsqlCommand command = _dataSource.CreateCommand(
            $"""
            select coalesce(sum(input_tokens + output_tokens), 0)::bigint,
                   coalesce(sum(input_tokens + output_tokens) filter (where member = @member), 0)::bigint
              from assistant_usage
             where {Mine} and month = @month
            """);
        command.Parameters.AddWithValue("member", member);
        command.Parameters.AddWithValue("month", month);

        await using NpgsqlDataReader reader = await command.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);

        return await reader.ReadAsync(cancellationToken).ConfigureAwait(false) ? (reader.GetInt64(0), reader.GetInt64(1)) : (0, 0);
    }

    /// <inheritdoc/>
    public async Task<AssistantUsageReport> ReportAsync(DateOnly month, CancellationToken cancellationToken)
    {
        List<AssistantUsageLine> members = await LinesAsync("member", null, IAssistantUsageStore.MostMembers, month, cancellationToken).ConfigureAwait(false);
        List<AssistantUsageLine> places = await LinesAsync("place", null, 100, month, cancellationToken).ConfigureAwait(false);
        List<AssistantUsageLine> models = await LinesAsync("model", "provider", 100, month, cancellationToken).ConfigureAwait(false);
        List<AssistantUsageLine> total = await LinesAsync("'organization'", null, 1, month, cancellationToken, group: false).ConfigureAwait(false);

        return new AssistantUsageReport(month, total.Count > 0 ? total[0] : new AssistantUsageLine("organization", null, 0, 0, 0), members, places, models);
    }

    /// <summary>Lines grouped by a column. The names are constants of this class, never a caller's text.</summary>
    private async Task<List<AssistantUsageLine>> LinesAsync(
        string name, string? provider, int most, DateOnly month, CancellationToken cancellationToken, bool group = true)
    {
        string by = group ? $"group by {name}{(provider is null ? string.Empty : ", " + provider)}" : string.Empty;

        await using NpgsqlCommand command = _dataSource.CreateCommand(
            $"""
            select {name}, {provider ?? "null::text"}, coalesce(sum(input_tokens), 0)::bigint, coalesce(sum(output_tokens), 0)::bigint, coalesce(sum(calls), 0)::bigint
              from assistant_usage
             where {Mine} and month = @month
             {by}
             order by sum(input_tokens + output_tokens) desc, 1
             limit {most}
            """);
        command.Parameters.AddWithValue("month", month);

        await using NpgsqlDataReader reader = await command.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);
        List<AssistantUsageLine> lines = [];

        while (await reader.ReadAsync(cancellationToken).ConfigureAwait(false))
        {
            lines.Add(new AssistantUsageLine(
                reader.GetString(0), reader.IsDBNull(1) ? null : reader.GetString(1), reader.GetInt64(2), reader.GetInt64(3), reader.GetInt64(4)));
        }

        return lines;
    }
}
