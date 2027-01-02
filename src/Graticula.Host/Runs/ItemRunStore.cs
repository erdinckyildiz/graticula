using System;
using System.Collections.Generic;
using System.Text.Json.Nodes;
using System.Threading;
using System.Threading.Tasks;
using Graticula.Platform.Postgres;
using Npgsql;
using NpgsqlTypes;

namespace Graticula.Host.Runs;

/// <summary>One time an item that runs was run: a data quality check, a report.</summary>
/// <param name="Id">The run.</param>
/// <param name="Item">The item.</param>
/// <param name="State"><c>queued</c>, <c>running</c>, <c>done</c> or <c>failed</c>.</param>
/// <param name="By">Who asked for it, or null for its schedule.</param>
/// <param name="Created">When it was asked for.</param>
/// <param name="Started">When it began.</param>
/// <param name="Ended">When it ended.</param>
/// <param name="Why">Why it failed.</param>
/// <param name="Results">What each of its parts came to, as it goes.</param>
internal sealed record ItemRun(
    Guid Id, string Item, string State, string? By, DateTimeOffset Created, DateTimeOffset? Started, DateTimeOffset? Ended, string? Why, JsonArray Results);

/// <summary>
/// The runs of one kind of item, and with whose rights and when each item is run — ADR-403 §5.5, and ADR-404 §5.4, which took it out of the
/// checks for reports to have the same.
/// </summary>
/// <param name="root">The store.</param>
/// <param name="saved">The table of who saved each item and when it runs next.</param>
/// <param name="runs">The table of its runs.</param>
internal abstract class ItemRunStore(NpgsqlDataSource root, string saved, string runs)
{
    /// <summary>How many runs of an item are kept.</summary>
    public const int MostRuns = 100;

    protected NpgsqlCommand Command(string sql, params (string Name, object? Value)[] values)
    {
        NpgsqlCommand command = TenantDataSources.Route(root).CreateCommand(sql);

        foreach ((string name, object? value) in values)
        {
            // Nothing has no type of its own, and the two that may be nothing are a moment and a text.
            command.Parameters.Add(value is null
                ? new NpgsqlParameter(name, name == "next" ? NpgsqlDbType.TimestampTz : NpgsqlDbType.Text) { Value = DBNull.Value } : new NpgsqlParameter(name, value));
        }

        return command;
    }

    protected async Task<int> DoAsync(string sql, CancellationToken cancellation, params (string Name, object? Value)[] values)
    {
        await using NpgsqlCommand command = Command(sql, values);
        return await command.ExecuteNonQueryAsync(cancellation).ConfigureAwait(false);
    }

    /// <summary>Remembers who saved an item, and when it runs next.</summary>
    public Task SavedAsync(string item, Guid member, string hash, DateTimeOffset? next, CancellationToken cancellation) =>
        DoAsync(
            $"""
            insert into {saved} (item_id, principal_id, hash, next_at) values (@item, @member, @hash, @next)
            on conflict (item_id) do update set principal_id = excluded.principal_id, hash = excluded.hash, next_at = excluded.next_at
            """,
            cancellation, ("item", Guid.Parse(item)), ("member", member), ("hash", hash), ("next", next));

    /// <summary>Who saved an item as it is now, and when it runs next.</summary>
    public async Task<(string Name, DateTimeOffset? Next)?> AuthorAsync(string item, string hash, CancellationToken cancellation)
    {
        await using NpgsqlCommand command = Command(
            $"select p.name, c.next_at from {saved} c join principal p on p.id = c.principal_id where c.item_id = @item and c.hash = @hash",
            ("item", Guid.Parse(item)), ("hash", hash));
        await using NpgsqlDataReader r = await command.ExecuteReaderAsync(cancellation).ConfigureAwait(false);
        return await r.ReadAsync(cancellation).ConfigureAwait(false) ? (r.GetString(0), r.IsDBNull(1) ? null : r.GetFieldValue<DateTimeOffset>(1)) : null;
    }

    /// <summary>Asks for a run, and answers the one that waits or runs already where there is one.</summary>
    public async Task<Guid> AskAsync(string item, string? by, CancellationToken cancellation)
    {
        await using NpgsqlCommand command = Command(
            $"""
            with asked as (
                insert into {runs} (id, item_id, state, asked_by) values (@id, @item, 'queued', @by)
                on conflict (item_id) where state in ('queued', 'running') do nothing
                returning id)
            select id from asked union all select id from {runs} where item_id = @item and state in ('queued', 'running') limit 1
            """,
            ("id", Guid.NewGuid()), ("item", Guid.Parse(item)), ("by", by));
        return (Guid)(await command.ExecuteScalarAsync(cancellation).ConfigureAwait(false))!;
    }

    protected const string Columns = "id, item_id, state, asked_by, created_at, started_at, ended_at, why, results";

    protected static ItemRun Read(NpgsqlDataReader r) => new(
        r.GetGuid(0), r.GetGuid(1).ToString("N"), r.GetString(2), r.IsDBNull(3) ? null : r.GetString(3), r.GetFieldValue<DateTimeOffset>(4),
        r.IsDBNull(5) ? null : r.GetFieldValue<DateTimeOffset>(5), r.IsDBNull(6) ? null : r.GetFieldValue<DateTimeOffset>(6),
        r.IsDBNull(7) ? null : r.GetString(7), JsonNode.Parse(r.GetString(8)) as JsonArray ?? []);

    /// <summary>The runs of an item, the newest first.</summary>
    public async Task<IReadOnlyList<ItemRun>> RunsAsync(string item, int most, CancellationToken cancellation)
    {
        await using NpgsqlCommand command = Command(
            $"select {Columns} from {runs} where item_id = @item order by created_at desc limit @most", ("item", Guid.Parse(item)), ("most", most));
        await using NpgsqlDataReader r = await command.ExecuteReaderAsync(cancellation).ConfigureAwait(false);
        List<ItemRun> read = [];

        while (await r.ReadAsync(cancellation).ConfigureAwait(false))
        {
            read.Add(Read(r));
        }

        return read;
    }

    /// <summary>The items whose time has come, in every organisation.</summary>
    public async Task<IReadOnlyList<(string Item, Guid Tenant)>> DueAsync(CancellationToken cancellation)
    {
        await using NpgsqlCommand command = root.CreateCommand($"select item_id, tenant_id from {saved} where next_at <= now() order by next_at limit 50");
        await using NpgsqlDataReader r = await command.ExecuteReaderAsync(cancellation).ConfigureAwait(false);
        List<(string, Guid)> due = [];

        while (await r.ReadAsync(cancellation).ConfigureAwait(false))
        {
            due.Add((r.GetGuid(0).ToString("N"), r.GetGuid(1)));
        }

        return due;
    }

    /// <summary>When an item runs next, or never.</summary>
    public Task NextAsync(string item, DateTimeOffset? next, CancellationToken cancellation) =>
        DoAsync($"update {saved} set next_at = @next where item_id = @item", cancellation, ("item", Guid.Parse(item)), ("next", next));

    /// <summary>
    /// The oldest run that waits, or one whose server stopped while it ran, now this server's to do. One that stopped a server three times is
    /// not begun a fourth.
    /// </summary>
    public async Task<(ItemRun Run, Guid Tenant)?> TakeAsync(CancellationToken cancellation)
    {
        await using NpgsqlCommand command = root.CreateCommand(
            $"""
            update {runs} set state = 'running', started_at = now(), beat_at = now(), attempts = attempts + 1, results = '[]'
             where id = (
                select id from {runs}
                 where (state = 'queued' or (state = 'running' and beat_at < now() - interval '2 minutes')) and attempts < 3
                 order by created_at limit 1 for update skip locked)
            returning {Columns}, tenant_id
            """);
        await using NpgsqlDataReader r = await command.ExecuteReaderAsync(cancellation).ConfigureAwait(false);
        return await r.ReadAsync(cancellation).ConfigureAwait(false) ? (Read(r), r.GetGuid(9)) : null;
    }

    /// <summary>Ends the runs that stopped a server too often, and forgets the oldest.</summary>
    public async Task SweepAsync(CancellationToken cancellation)
    {
        await using NpgsqlCommand command = root.CreateCommand(
            $"""
            update {runs} set state = 'failed', ended_at = now(), why = 'The server stopped while it ran, three times.'
             where state = 'running' and attempts >= 3 and beat_at < now() - interval '2 minutes';
            delete from {runs} where id in (
                select id from (select id, row_number() over (partition by item_id order by created_at desc) n from {runs}) r where n > {MostRuns})
            """);
        await command.ExecuteNonQueryAsync(cancellation).ConfigureAwait(false);
    }

    /// <summary>Says how far a run is; false when it is no longer there, its item having been deleted.</summary>
    public async Task<bool> BeatAsync(Guid id, JsonArray results, CancellationToken cancellation) =>
        await DoAsync($"update {runs} set beat_at = now(), results = @results::jsonb where id = @id and state = 'running'", cancellation,
            ("id", id), ("results", results.ToJsonString())).ConfigureAwait(false) > 0;

    /// <summary>Ends a run.</summary>
    public Task EndAsync(Guid id, string? why, JsonArray results, CancellationToken cancellation) =>
        DoAsync(
            $"update {runs} set state = @state, ended_at = now(), why = @why, results = @results::jsonb where id = @id", cancellation,
            ("id", id), ("state", why is null ? "done" : "failed"), ("why", why), ("results", results.ToJsonString()));
}
