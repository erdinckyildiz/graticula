using System;
using System.Collections.Generic;
using System.Collections.Immutable;
using System.Globalization;
using System.Linq;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Threading;
using System.Threading.Tasks;
using Graticula.Platform.Catalog;
using Npgsql;
using NpgsqlTypes;

namespace Graticula.Platform.Postgres;

/// <summary>The jobs of workflows, in the platform store — ADR-387 §5.2, migration 172.</summary>
/// <remarks>
/// <b>Whom a job waits on is worked out when it is written</b>, into <c>waits_on</c>, so that <em>my work</em> across every workflow
/// is one indexed question and not a read of every job.
/// </remarks>
public sealed class PostgresWorkflowStore : IWorkflowStore
{
    private const string Columns =
        "j.id, replace(j.item_id::text, '-', ''), j.template_id, j.template, j.author_id, j.number, j.title, j.status, j.priority, j.creator, j.assigned::text, "
        + "j.due, j.fields::text, j.answers::text, j.location, j.at::text, j.parent_id, j.origin, j.version, j.created_at, j.changed_at, j.closed_at";

    private static readonly JsonSerializerOptions Json = new() { DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull };

    private readonly NpgsqlDataSource _root;

    private TenantSource _dataSource => TenantDataSources.Route(_root);

    /// <summary>Over the platform store.</summary>
    /// <param name="dataSource">The store.</param>
    public PostgresWorkflowStore(NpgsqlDataSource dataSource)
    {
        ArgumentNullException.ThrowIfNull(dataSource);
        _root = dataSource;
    }

    /// <inheritdoc/>
    public Task SavedAsync(string item, Guid member, string hash, CancellationToken cancellationToken) =>
        DoAsync(
            """
            insert into workflow_author (item_id, principal_id, hash) values (@item::uuid, @member, @hash)
            on conflict (item_id) do update set principal_id = excluded.principal_id, hash = excluded.hash
            """, c =>
            {
                c.Parameters.AddWithValue("item", item);
                c.Parameters.AddWithValue("member", member);
                c.Parameters.AddWithValue("hash", hash);
            }, cancellationToken);

    /// <inheritdoc/>
    public async Task<Guid?> AuthorAsync(string item, string hash, CancellationToken cancellationToken)
    {
        await using NpgsqlCommand command = _dataSource.CreateCommand("select principal_id from workflow_author where item_id = @item::uuid and hash = @hash");
        command.Parameters.AddWithValue("item", item);
        command.Parameters.AddWithValue("hash", hash);
        return await command.ExecuteScalarAsync(cancellationToken).ConfigureAwait(false) as Guid?;
    }

    /// <inheritdoc/>
    public async Task<string?> NameAsync(Guid member, CancellationToken cancellationToken)
    {
        await using NpgsqlCommand command = _dataSource.CreateCommand("select name from principal where id = @id");
        command.Parameters.AddWithValue("id", member);
        return await command.ExecuteScalarAsync(cancellationToken).ConfigureAwait(false) as string;
    }

    /// <inheritdoc/>
    public async Task<WorkflowJob> CreateAsync(
        WorkflowJob job, Func<WorkflowJobState, (WorkflowJobState Job, IReadOnlyList<WorkflowHappening> Happened)> start, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(job);
        ArgumentNullException.ThrowIfNull(start);

        await using NpgsqlConnection connection = await _dataSource.OpenConnectionAsync(cancellationToken).ConfigureAwait(false);
        await using NpgsqlTransaction transaction = await connection.BeginTransactionAsync(cancellationToken).ConfigureAwait(false);
        int number;

        // One at a time for a workflow, so that numbers follow one another and no two jobs have the same.
        await using (NpgsqlCommand next = new(
            """
            with held as (select pg_advisory_xact_lock(hashtextextended('workflow:' || @item, 0)))
            select coalesce(max(number), 0) + 1 from held left join workflow_job on item_id = @item::uuid
            """, connection, transaction))
        {
            next.Parameters.AddWithValue("item", job.Item);
            number = (int)(await next.ExecuteScalarAsync(cancellationToken).ConfigureAwait(false))!;
        }

        (WorkflowJobState state, IReadOnlyList<WorkflowHappening> happened) = start(job.State with { Number = number });
        WorkflowJob made = job with { State = state, Version = 1, Closed = IsClosed(state) ? job.Created : null };

        await using (NpgsqlCommand insert = new(
            """
            insert into workflow_job (id, item_id, template_id, template, author_id, number, title, status, priority, creator, assigned, due, fields, answers,
                                      location, at, waits_on, working, parent_id, origin, version, created_at, changed_at, closed_at)
            values (@id, @item::uuid, @template_id, @template, @author, @number, @title, @status, @priority, @creator, @assigned, @due, @fields, @answers,
                    @location, @at, @waits, @working, @parent, @origin, 1, @created, @created, @closed)
            """, connection, transaction))
        {
            insert.Parameters.AddWithValue("id", made.Id);
            insert.Parameters.AddWithValue("item", made.Item);
            insert.Parameters.AddWithValue("template_id", made.TemplateId);
            insert.Parameters.AddWithValue("template", made.Template);
            insert.Parameters.Add(new NpgsqlParameter("author", NpgsqlDbType.Uuid) { Value = (object?)made.Author ?? DBNull.Value });
            insert.Parameters.AddWithValue("number", number);
            insert.Parameters.AddWithValue("creator", state.Creator);
            insert.Parameters.Add(new NpgsqlParameter("parent", NpgsqlDbType.Uuid) { Value = (object?)made.Parent ?? DBNull.Value });
            insert.Parameters.AddWithValue("origin", made.Origin);
            insert.Parameters.AddWithValue("created", made.Created.ToUniversalTime());
            insert.Parameters.Add(new NpgsqlParameter("closed", NpgsqlDbType.TimestampTz) { Value = (object?)made.Closed?.ToUniversalTime() ?? DBNull.Value });
            Bind(insert, made, state);
            await insert.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
        }

        await HappenedAsync(connection, transaction, made.Id, happened, cancellationToken).ConfigureAwait(false);
        await transaction.CommitAsync(cancellationToken).ConfigureAwait(false);
        return made;
    }

    private static bool IsClosed(WorkflowJobState state) => state.Status is "done" or "cancelled";

    /// <summary>What a move changes, and whom the job then waits on.</summary>
    private static void Bind(NpgsqlCommand command, WorkflowJob job, WorkflowJobState state)
    {
        WorkflowTemplate template = WorkflowDefinition.Snapshot(job.Template);
        command.Parameters.AddWithValue("title", state.Title);
        command.Parameters.AddWithValue("status", state.Status);
        command.Parameters.AddWithValue("priority", state.Priority);
        command.Parameters.AddWithValue("assigned", NpgsqlDbType.Jsonb, JsonSerializer.Serialize(state.Assigned, Json));
        command.Parameters.Add(new NpgsqlParameter("due", NpgsqlDbType.Date) { Value = (object?)state.Due ?? DBNull.Value });
        command.Parameters.AddWithValue("fields", NpgsqlDbType.Jsonb, JsonSerializer.Serialize(state.Fields));
        command.Parameters.AddWithValue("answers", NpgsqlDbType.Jsonb, JsonSerializer.Serialize(state.Answers));
        command.Parameters.Add(new NpgsqlParameter("location", NpgsqlDbType.Text) { Value = (object?)state.Location ?? DBNull.Value });
        command.Parameters.AddWithValue("at", NpgsqlDbType.Jsonb, JsonSerializer.Serialize(state.At, Json));
        command.Parameters.AddWithValue("waits", WaitsOn(template, state));
        command.Parameters.AddWithValue("working", state.Status == "open" && state.At.Any(a => a.State == "working"));
    }

    /// <summary>Whom a job waits on: <c>m:member</c>, <c>g:group</c>, or <c>*</c> for anybody.</summary>
    /// <param name="template">Its template.</param>
    /// <param name="state">The job.</param>
    /// <returns>Whom.</returns>
    public static string[] WaitsOn(WorkflowTemplate template, WorkflowJobState state)
    {
        ArgumentNullException.ThrowIfNull(template);
        ArgumentNullException.ThrowIfNull(state);

        string Key(WorkflowAssignee who) => who.To switch
        {
            "member" => "m:" + who.Name!.ToLowerInvariant(),
            "group" => "g:" + who.Name,
            "creator" => "m:" + state.Creator.ToLowerInvariant(),
            "owner" when state.Assigned.To != "owner" => Key(state.Assigned),
            _ => "*",
        };

        return state.Status != "open" ? [] :
            [.. state.At.Where(a => a.State == "active").Select(a => a.Taken is { } taken ? "m:" + taken.ToLowerInvariant() : Key(template.Step(a.Step)!.Assign)).Distinct()];
    }

    private static async Task HappenedAsync(
        NpgsqlConnection connection, NpgsqlTransaction transaction, Guid job, IReadOnlyList<WorkflowHappening> happened, CancellationToken cancellationToken)
    {
        if (happened.Count == 0)
        {
            return;
        }

        await using NpgsqlCommand insert = new(
            """
            insert into workflow_event (job_id, kind, by_name, step, said)
            select @job, kind, by_name, step, said from unnest(@kinds, @names, @steps, @texts) with ordinality as e(kind, by_name, step, said, n) order by n
            """, connection, transaction);
        insert.Parameters.AddWithValue("job", job);
        insert.Parameters.AddWithValue("kinds", happened.Select(h => h.Kind).ToArray());
        insert.Parameters.AddWithValue("names", happened.Select(h => h.By).ToArray());
        insert.Parameters.Add(new NpgsqlParameter("steps", NpgsqlDbType.Array | NpgsqlDbType.Text) { Value = happened.Select(h => h.Step).ToArray() });
        insert.Parameters.Add(new NpgsqlParameter("texts", NpgsqlDbType.Array | NpgsqlDbType.Text) { Value = happened.Select(h => h.Text).ToArray() });
        await insert.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
    }

    /// <inheritdoc/>
    public async Task<WorkflowJob?> FindAsync(Guid id, CancellationToken cancellationToken) =>
        (await ReadAsync($"select {Columns} from workflow_job j where j.id = @id", c => c.Parameters.AddWithValue("id", id), cancellationToken).ConfigureAwait(false))
            .FirstOrDefault();

    private async Task<List<WorkflowJob>> ReadAsync(string sql, Action<NpgsqlCommand> bind, CancellationToken cancellationToken)
    {
        await using NpgsqlCommand command = _dataSource.CreateCommand(sql);
        bind(command);
        await using NpgsqlDataReader reader = await command.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);
        List<WorkflowJob> jobs = [];

        while (await reader.ReadAsync(cancellationToken).ConfigureAwait(false))
        {
            jobs.Add(Read(reader));
        }

        return jobs;
    }

    /// <inheritdoc/>
    public async Task<bool> SaveAsync(WorkflowJob job, WorkflowJobState state, IReadOnlyList<WorkflowHappening> happened, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(job);
        ArgumentNullException.ThrowIfNull(state);
        ArgumentNullException.ThrowIfNull(happened);

        await using NpgsqlConnection connection = await _dataSource.OpenConnectionAsync(cancellationToken).ConfigureAwait(false);
        await using NpgsqlTransaction transaction = await connection.BeginTransactionAsync(cancellationToken).ConfigureAwait(false);

        await using (NpgsqlCommand update = new(
            """
            update workflow_job set title = @title, status = @status, priority = @priority, assigned = @assigned, due = @due, fields = @fields, answers = @answers,
                   location = @location, at = @at, waits_on = @waits, working = @working, version = version + 1, changed_at = now(),
                   closed_at = case when @status in ('done', 'cancelled') then coalesce(closed_at, now()) end
             where id = @id and version = @version
            """, connection, transaction))
        {
            update.Parameters.AddWithValue("id", job.Id);
            update.Parameters.AddWithValue("version", job.Version);
            Bind(update, job, state);

            if (await update.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false) == 0)
            {
                return false;
            }
        }

        await HappenedAsync(connection, transaction, job.Id, happened, cancellationToken).ConfigureAwait(false);
        await transaction.CommitAsync(cancellationToken).ConfigureAwait(false);
        return true;
    }

    /// <inheritdoc/>
    public async Task<bool> DeleteAsync(Guid id, CancellationToken cancellationToken) =>
        await DoAsync("delete from workflow_job where id = @id", c => c.Parameters.AddWithValue("id", id), cancellationToken).ConfigureAwait(false) > 0;

    /// <inheritdoc/>
    public async Task<WorkflowJobPage> ListAsync(WorkflowJobQuery query, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(query);
        List<string> where = ["true"];

        if (query.Item is not null)
        {
            where.Add("j.item_id = @item::uuid");
        }

        if (query.Statuses.Count > 0)
        {
            where.Add("j.status = any(@statuses)");
        }

        if (query.Waits is not null)
        {
            where.Add("j.waits_on && @waits");
        }

        if (!string.IsNullOrWhiteSpace(query.Text))
        {
            where.Add("(strpos(lower(j.title), lower(@text)) > 0 or j.number::text = ltrim(@text, '#'))");
        }

        if (query.Template is not null)
        {
            where.Add("j.template_id = @template");
        }

        if (query.Priority is not null)
        {
            where.Add("j.priority = @priority");
        }

        if (query.Creator is not null)
        {
            where.Add("lower(j.creator) = lower(@creator)");
        }

        if (query.Overdue)
        {
            where.Add("j.due < @today and j.status in ('open', 'held')");
        }

        if (query.Number is not null)
        {
            where.Add("j.number = @number");
        }

        string filter = string.Join(" and ", where);
        string order = query.Sort switch
        {
            "due" => "j.due asc nulls last, j.created_at desc",
            "priority" => "array_position(array['critical', 'high', 'medium', 'low'], j.priority), j.due asc nulls last, j.created_at desc",
            "changed" => "j.changed_at desc",
            _ => "j.created_at desc",
        };

        void Bound(NpgsqlCommand c)
        {
            c.Parameters.Add(new NpgsqlParameter("item", NpgsqlDbType.Text) { Value = (object?)query.Item ?? DBNull.Value });
            c.Parameters.AddWithValue("statuses", query.Statuses.ToArray());
            c.Parameters.AddWithValue("waits", (query.Waits ?? []).ToArray());
            c.Parameters.AddWithValue("text", query.Text?.Trim() ?? string.Empty);
            c.Parameters.AddWithValue("template", query.Template ?? string.Empty);
            c.Parameters.AddWithValue("priority", query.Priority ?? string.Empty);
            c.Parameters.AddWithValue("creator", query.Creator ?? string.Empty);
            c.Parameters.AddWithValue("today", query.Today);
            c.Parameters.AddWithValue("number", query.Number ?? 0);
        }

        List<WorkflowJob> jobs = await ReadAsync($"select {Columns} from workflow_job j where {filter} order by {order}, j.id limit @take offset @skip", c =>
        {
            Bound(c);
            c.Parameters.AddWithValue("take", query.Take);
            c.Parameters.AddWithValue("skip", query.Skip);
        }, cancellationToken).ConfigureAwait(false);

        if (query.Skip == 0 && jobs.Count < query.Take)
        {
            return new WorkflowJobPage(jobs, jobs.Count);
        }

        await using NpgsqlCommand count = _dataSource.CreateCommand($"select count(*)::int from workflow_job j where {filter}");
        Bound(count);
        return new WorkflowJobPage(jobs, (int)(await count.ExecuteScalarAsync(cancellationToken).ConfigureAwait(false))!);
    }

    /// <inheritdoc/>
    public async Task<IReadOnlyList<WorkflowJob>> ChildrenAsync(Guid parent, CancellationToken cancellationToken) =>
        await ReadAsync($"select {Columns} from workflow_job j where j.parent_id = @id order by j.number", c => c.Parameters.AddWithValue("id", parent), cancellationToken)
            .ConfigureAwait(false);

    /// <inheritdoc/>
    public async Task<IReadOnlyList<(WorkflowJob Job, Guid Tenant)>> WorkingAsync(CancellationToken cancellationToken)
    {
        await using NpgsqlCommand command = _dataSource.CreateCommand(
            $"select {Columns}, j.tenant_id from workflow_job j where j.working order by j.changed_at limit 200");
        await using NpgsqlDataReader reader = await command.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);
        List<(WorkflowJob, Guid)> jobs = [];

        while (await reader.ReadAsync(cancellationToken).ConfigureAwait(false))
        {
            jobs.Add((Read(reader), reader.GetGuid(22)));
        }

        return jobs;
    }

    /// <inheritdoc/>
    public async Task<IReadOnlyList<WorkflowEvent>> EventsAsync(Guid job, CancellationToken cancellationToken)
    {
        await using NpgsqlCommand command = _dataSource.CreateCommand(
            "select id, kind, by_name, step, said, created_at from workflow_event where job_id = @job order by id limit 5000");
        command.Parameters.AddWithValue("job", job);
        await using NpgsqlDataReader reader = await command.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);
        List<WorkflowEvent> events = [];

        while (await reader.ReadAsync(cancellationToken).ConfigureAwait(false))
        {
            events.Add(new WorkflowEvent(reader.GetInt64(0), reader.GetString(1), reader.GetString(2), Text(reader, 3), Text(reader, 4), When(reader, 5)));
        }

        return events;
    }

    /// <inheritdoc/>
    public Task SayAsync(Guid job, WorkflowHappening happened, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(happened);
        return DoAsync("insert into workflow_event (job_id, kind, by_name, step, said) values (@job, @kind, @by, @step, @said)", c =>
        {
            c.Parameters.AddWithValue("job", job);
            c.Parameters.AddWithValue("kind", happened.Kind);
            c.Parameters.AddWithValue("by", happened.By);
            c.Parameters.Add(new NpgsqlParameter("step", NpgsqlDbType.Text) { Value = (object?)happened.Step ?? DBNull.Value });
            c.Parameters.Add(new NpgsqlParameter("said", NpgsqlDbType.Text) { Value = (object?)happened.Text ?? DBNull.Value });
        }, cancellationToken);
    }

    /// <inheritdoc/>
    public async Task<IReadOnlyList<WorkflowFile>> FilesAsync(Guid job, CancellationToken cancellationToken)
    {
        await using NpgsqlCommand command = _dataSource.CreateCommand(
            "select id, name, size, by_name, created_at from workflow_file where job_id = @job order by created_at, name");
        command.Parameters.AddWithValue("job", job);
        await using NpgsqlDataReader reader = await command.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);
        List<WorkflowFile> files = [];

        while (await reader.ReadAsync(cancellationToken).ConfigureAwait(false))
        {
            files.Add(new WorkflowFile(reader.GetGuid(0), reader.GetString(1), reader.GetInt64(2), reader.GetString(3), When(reader, 4)));
        }

        return files;
    }

    /// <inheritdoc/>
    public Task AddFileAsync(Guid job, WorkflowFile file, byte[] content, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(file);
        ArgumentNullException.ThrowIfNull(content);
        return DoAsync("insert into workflow_file (id, job_id, name, size, by_name, content) values (@id, @job, @name, @size, @by, @content)", c =>
        {
            c.Parameters.AddWithValue("id", file.Id);
            c.Parameters.AddWithValue("job", job);
            c.Parameters.AddWithValue("name", file.Name);
            c.Parameters.AddWithValue("size", (long)content.Length);
            c.Parameters.AddWithValue("by", file.By);
            c.Parameters.AddWithValue("content", content);
        }, cancellationToken);
    }

    /// <inheritdoc/>
    public async Task<byte[]?> FileAsync(Guid job, Guid file, CancellationToken cancellationToken)
    {
        await using NpgsqlCommand command = _dataSource.CreateCommand("select content from workflow_file where id = @id and job_id = @job");
        command.Parameters.AddWithValue("id", file);
        command.Parameters.AddWithValue("job", job);
        return await command.ExecuteScalarAsync(cancellationToken).ConfigureAwait(false) as byte[];
    }

    /// <inheritdoc/>
    public async Task<bool> DeleteFileAsync(Guid job, Guid file, CancellationToken cancellationToken) =>
        await DoAsync("delete from workflow_file where id = @id and job_id = @job", c =>
        {
            c.Parameters.AddWithValue("id", file);
            c.Parameters.AddWithValue("job", job);
        }, cancellationToken).ConfigureAwait(false) > 0;

    private async Task<int> DoAsync(string sql, Action<NpgsqlCommand> bind, CancellationToken cancellationToken)
    {
        await using NpgsqlCommand command = _dataSource.CreateCommand(sql);
        bind(command);
        return await command.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
    }

    private static WorkflowJob Read(NpgsqlDataReader r) => new(
        r.GetGuid(0), r.GetString(1), r.GetString(2), r.GetString(3), r.IsDBNull(4) ? null : r.GetGuid(4),
        new WorkflowJobState(
            r.GetInt32(5), r.GetString(6), r.GetString(7), r.GetString(8), r.GetString(9), JsonSerializer.Deserialize<WorkflowAssignee>(r.GetString(10))!,
            r.IsDBNull(11) ? null : r.GetFieldValue<DateOnly>(11), Words(r.GetString(12)), Words(r.GetString(13)), Text(r, 14),
            [.. JsonSerializer.Deserialize<WorkflowAt[]>(r.GetString(15))!]),
        r.IsDBNull(16) ? null : r.GetGuid(16), r.GetString(17), r.GetInt64(18), When(r, 19), When(r, 20), r.IsDBNull(21) ? null : When(r, 21));

    private static ImmutableDictionary<string, string> Words(string json) => JsonSerializer.Deserialize<Dictionary<string, string>>(json)!.ToImmutableDictionary();

    private static string? Text(NpgsqlDataReader r, int at) => r.IsDBNull(at) ? null : r.GetString(at);

    private static DateTimeOffset When(NpgsqlDataReader r, int at) => new(r.GetDateTime(at), TimeSpan.Zero);
}
