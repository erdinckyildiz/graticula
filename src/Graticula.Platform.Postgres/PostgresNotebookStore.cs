using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Graticula.Platform.Catalog;
using Graticula.Platform.Jobs;
using Npgsql;
using NpgsqlTypes;

namespace Graticula.Platform.Postgres;

/// <summary>Notebooks being run, in the platform store — ADR-385 §5.2, migration 171.</summary>
/// <remarks>
/// <b>The cells are a queue in the store and not in a server</b>: a session's process is on the server that claimed its job, and
/// a request about it may come to any other.
/// </remarks>
public sealed class PostgresNotebookStore : INotebookStore
{
    private const string Columns =
        "s.id, replace(s.item_id::text, '-', ''), s.principal_id, p.name, s.whole, s.state, s.why, s.origin, s.parameters::text, s.keep, s.task_id, "
        + "s.stop_asked, s.failed, s.created_at, s.ended_at";

    private const string From = "from notebook_session s join principal p on p.id = s.principal_id";

    private const string TaskColumns =
        "t.id, t.principal_id, p.name, t.title, t.type, replace(t.item_id::text, '-', ''), t.cron, t.parameters::text, t.most, t.times, t.active, t.origin, "
        + "t.created_at, t.changed_at, t.last_run_at";

    private const string FromTask = "from portal_task t join principal p on p.id = t.principal_id";

    private readonly NpgsqlDataSource _root;

    private TenantSource _dataSource => TenantDataSources.Route(_root);

    /// <summary>Over the platform store.</summary>
    /// <param name="dataSource">The store.</param>
    public PostgresNotebookStore(NpgsqlDataSource dataSource)
    {
        ArgumentNullException.ThrowIfNull(dataSource);
        _root = dataSource;
    }

    /// <inheritdoc/>
    public async Task OpenAsync(NotebookSession session, IReadOnlyList<(string Cell, string Code)> cells, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(session);
        ArgumentNullException.ThrowIfNull(cells);

        await using NpgsqlConnection connection = await _dataSource.OpenConnectionAsync(cancellationToken).ConfigureAwait(false);
        await using NpgsqlTransaction transaction = await connection.BeginTransactionAsync(cancellationToken).ConfigureAwait(false);

        await using (NpgsqlCommand open = new(
            """
            insert into notebook_session (id, item_id, principal_id, whole, origin, parameters, keep, task_id)
            values (@id, @item::uuid, @owner, @whole, @origin, @parameters, @keep, @task)
            """, connection, transaction))
        {
            open.Parameters.AddWithValue("id", session.Id);
            open.Parameters.AddWithValue("item", session.Item);
            open.Parameters.AddWithValue("owner", session.Owner);
            open.Parameters.AddWithValue("whole", session.Whole);
            open.Parameters.AddWithValue("origin", session.Origin);
            open.Parameters.Add(new NpgsqlParameter("parameters", NpgsqlDbType.Jsonb) { Value = (object?)session.Parameters ?? DBNull.Value });
            open.Parameters.AddWithValue("keep", session.Keep);
            open.Parameters.Add(new NpgsqlParameter("task", NpgsqlDbType.Uuid) { Value = (object?)session.Task ?? DBNull.Value });
            await open.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
        }

        await InsertAsync(connection, transaction, session.Id, cells, cancellationToken).ConfigureAwait(false);

        // The session's id is its job's: the runner reads the one by the other.
        await using (NpgsqlCommand job = new(
            """
            insert into job (id, kind, status, owner_principal_id, subject, detail, protocol)
            values (@id, @kind, 'queued', @owner, @item, null, 1)
            """, connection, transaction))
        {
            job.Parameters.AddWithValue("id", session.Id);
            job.Parameters.AddWithValue("kind", PostgresJobStore.Wire(JobKind.Notebook));
            job.Parameters.AddWithValue("owner", session.Owner);
            job.Parameters.AddWithValue("item", session.Item);
            await job.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
        }

        await transaction.CommitAsync(cancellationToken).ConfigureAwait(false);
    }

    private static async Task InsertAsync(
        NpgsqlConnection connection, NpgsqlTransaction transaction, Guid session, IReadOnlyList<(string Cell, string Code)> cells,
        CancellationToken cancellationToken)
    {
        if (cells.Count == 0)
        {
            return;
        }

        await using NpgsqlCommand insert = new(
            """
            insert into notebook_cell (session_id, sequence, cell, code)
            select @id, coalesce((select max(sequence) from notebook_cell where session_id = @id), 0) + n, cell, code
              from unnest(@cells, @codes) with ordinality as sent(cell, code, n)
            """, connection, transaction);
        insert.Parameters.AddWithValue("id", session);
        insert.Parameters.AddWithValue("cells", cells.Select(c => c.Cell).ToArray());
        insert.Parameters.AddWithValue("codes", cells.Select(c => c.Code).ToArray());
        await insert.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
    }

    /// <inheritdoc/>
    public Task<NotebookSession?> FindAsync(Guid id, CancellationToken cancellationToken) =>
        OneAsync("where s.id = @id", c => c.Parameters.AddWithValue("id", id), cancellationToken);

    /// <inheritdoc/>
    public Task<NotebookSession?> OpenOfAsync(string item, Guid owner, CancellationToken cancellationToken) =>
        OneAsync("where s.item_id = @item::uuid and s.principal_id = @owner and not s.whole and s.state <> 'ended' order by s.created_at desc limit 1", c =>
        {
            c.Parameters.AddWithValue("item", item);
            c.Parameters.AddWithValue("owner", owner);
        }, cancellationToken);

    private async Task<NotebookSession?> OneAsync(string where, Action<NpgsqlCommand> bind, CancellationToken cancellationToken)
    {
        await using NpgsqlCommand command = _dataSource.CreateCommand($"select {Columns} {From} {where}");
        bind(command);
        await using NpgsqlDataReader reader = await command.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);
        return await reader.ReadAsync(cancellationToken).ConfigureAwait(false) ? Read(reader) : null;
    }

    /// <inheritdoc/>
    public async Task<int> OpenCountAsync(Guid owner, CancellationToken cancellationToken)
    {
        await using NpgsqlCommand command = _dataSource.CreateCommand(
            "select count(*)::int from notebook_session where principal_id = @owner and state <> 'ended'");
        command.Parameters.AddWithValue("owner", owner);
        return (int)(await command.ExecuteScalarAsync(cancellationToken).ConfigureAwait(false))!;
    }

    /// <inheritdoc/>
    public async Task<IReadOnlyList<NotebookSession>> OpenAllAsync(Guid owner, CancellationToken cancellationToken)
    {
        await using NpgsqlCommand command = _dataSource.CreateCommand(
            $"select {Columns} {From} where s.principal_id = @owner and s.state <> 'ended' order by s.created_at");
        command.Parameters.AddWithValue("owner", owner);
        await using NpgsqlDataReader reader = await command.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);
        List<NotebookSession> open = [];

        while (await reader.ReadAsync(cancellationToken).ConfigureAwait(false))
        {
            open.Add(Read(reader));
        }

        return open;
    }

    /// <inheritdoc/>
    public async Task<bool> WaitsAsync(Guid id, CancellationToken cancellationToken)
    {
        // The session's id is its job's.
        await using NpgsqlCommand command = _dataSource.CreateCommand("select exists (select 1 from job where id = @id and status = 'queued')");
        command.Parameters.AddWithValue("id", id);
        return (bool)(await command.ExecuteScalarAsync(cancellationToken).ConfigureAwait(false))!;
    }

    /// <inheritdoc/>
    public async Task<IReadOnlyList<NotebookSession>> RunsAsync(string? item, Guid? task, int most, CancellationToken cancellationToken)
    {
        await using NpgsqlCommand command = _dataSource.CreateCommand(
            $"select {Columns} {From} where s.whole and (@item::uuid is null or s.item_id = @item::uuid) and (@task::uuid is null or s.task_id = @task) "
            + "order by s.created_at desc limit @most");
        command.Parameters.Add(new NpgsqlParameter("item", NpgsqlDbType.Text) { Value = (object?)item ?? DBNull.Value });
        command.Parameters.Add(new NpgsqlParameter("task", NpgsqlDbType.Uuid) { Value = (object?)task ?? DBNull.Value });
        command.Parameters.AddWithValue("most", most);
        await using NpgsqlDataReader reader = await command.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);
        List<NotebookSession> found = [];

        while (await reader.ReadAsync(cancellationToken).ConfigureAwait(false))
        {
            found.Add(Read(reader));
        }

        return found;
    }

    /// <inheritdoc/>
    public Task StateAsync(Guid id, string state, string? why, bool failed, CancellationToken cancellationToken) =>
        DoAsync(
            """
            update notebook_session set state = @state, why = @why, failed = @failed, ended_at = case when @state = 'ended' then now() end
             where id = @id and state <> 'ended'
            """, c =>
            {
                c.Parameters.AddWithValue("id", id);
                c.Parameters.AddWithValue("state", state);
                c.Parameters.Add(new NpgsqlParameter("why", NpgsqlDbType.Text) { Value = (object?)why ?? DBNull.Value });
                c.Parameters.AddWithValue("failed", failed);
            }, cancellationToken);

    /// <inheritdoc/>
    public Task StopAsync(Guid id, bool asked, CancellationToken cancellationToken) =>
        DoAsync("update notebook_session set stop_asked = @asked where id = @id", c =>
        {
            c.Parameters.AddWithValue("id", id);
            c.Parameters.AddWithValue("asked", asked);
        }, cancellationToken);

    /// <inheritdoc/>
    public async Task<bool> QueueAsync(Guid id, IReadOnlyList<(string Cell, string Code)> cells, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(cells);

        await using NpgsqlConnection connection = await _dataSource.OpenConnectionAsync(cancellationToken).ConfigureAwait(false);
        await using NpgsqlTransaction transaction = await connection.BeginTransactionAsync(cancellationToken).ConfigureAwait(false);

        // The session's row is held, so two askings at once number their cells one after the other, and none is queued behind an end.
        await using (NpgsqlCommand hold = new("select 1 from notebook_session where id = @id and state <> 'ended' for update", connection, transaction))
        {
            hold.Parameters.AddWithValue("id", id);

            if (await hold.ExecuteScalarAsync(cancellationToken).ConfigureAwait(false) is null)
            {
                return false;
            }
        }

        await InsertAsync(connection, transaction, id, cells, cancellationToken).ConfigureAwait(false);
        await transaction.CommitAsync(cancellationToken).ConfigureAwait(false);
        return true;
    }

    /// <inheritdoc/>
    public async Task<NotebookCell?> NextAsync(Guid id, int count, CancellationToken cancellationToken)
    {
        await using NpgsqlCommand command = _dataSource.CreateCommand(
            """
            update notebook_cell set state = 'running', count = @count, version = nextval('notebook_cell_version')
             where session_id = @id
               and sequence = (select min(sequence) from notebook_cell where session_id = @id and state = 'queued')
            returning sequence, cell, code, state, count, outputs::text, seconds, version
            """);
        command.Parameters.AddWithValue("id", id);
        command.Parameters.AddWithValue("count", count);
        await using NpgsqlDataReader reader = await command.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);
        return await reader.ReadAsync(cancellationToken).ConfigureAwait(false) ? ReadCell(reader) : null;
    }

    /// <inheritdoc/>
    public Task AddAsync(Guid id, int sequence, string outputs, string? state, double? seconds, CancellationToken cancellationToken) =>
        DoAsync(
            """
            update notebook_cell set outputs = outputs || @outputs, state = coalesce(@state, state), seconds = coalesce(@seconds, seconds),
                                     version = nextval('notebook_cell_version')
             where session_id = @id and sequence = @sequence
            """, c =>
            {
                c.Parameters.AddWithValue("id", id);
                c.Parameters.AddWithValue("sequence", sequence);
                c.Parameters.AddWithValue("outputs", NpgsqlDbType.Jsonb, outputs);
                c.Parameters.Add(new NpgsqlParameter("state", NpgsqlDbType.Text) { Value = (object?)state ?? DBNull.Value });
                c.Parameters.Add(new NpgsqlParameter("seconds", NpgsqlDbType.Double) { Value = (object?)seconds ?? DBNull.Value });
            }, cancellationToken);

    /// <inheritdoc/>
    public Task SkipAsync(Guid id, CancellationToken cancellationToken) =>
        DoAsync("update notebook_cell set state = 'skipped', version = nextval('notebook_cell_version') where session_id = @id and state = 'queued'",
            c => c.Parameters.AddWithValue("id", id), cancellationToken);

    /// <inheritdoc/>
    public async Task<IReadOnlyList<NotebookCell>> CellsAsync(Guid id, long after, CancellationToken cancellationToken)
    {
        await using NpgsqlCommand command = _dataSource.CreateCommand(
            "select sequence, cell, code, state, count, outputs::text, seconds, version from notebook_cell where session_id = @id and version > @after order by sequence");
        command.Parameters.AddWithValue("id", id);
        command.Parameters.AddWithValue("after", after);
        await using NpgsqlDataReader reader = await command.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);
        List<NotebookCell> cells = [];

        while (await reader.ReadAsync(cancellationToken).ConfigureAwait(false))
        {
            cells.Add(ReadCell(reader));
        }

        return cells;
    }

    /// <inheritdoc/>
    public Task<int> SweepAsync(DateTimeOffset open, DateTimeOffset whole, CancellationToken cancellationToken) =>
        DoAsync("delete from notebook_session where state = 'ended' and ended_at < case when whole then @whole else @open end", c =>
        {
            c.Parameters.AddWithValue("open", open.ToUniversalTime());
            c.Parameters.AddWithValue("whole", whole.ToUniversalTime());
        }, cancellationToken);

    /// <inheritdoc/>
    public async Task<IReadOnlyList<(PortalTask Task, Guid Tenant)>> TasksAsync(Guid? owner, CancellationToken cancellationToken)
    {
        await using NpgsqlCommand command = _dataSource.CreateCommand(
            $"select {TaskColumns}, t.tenant_id {FromTask} where case when @owner::uuid is null then t.active else t.principal_id = @owner end order by t.created_at");
        command.Parameters.Add(new NpgsqlParameter("owner", NpgsqlDbType.Uuid) { Value = (object?)owner ?? DBNull.Value });
        await using NpgsqlDataReader reader = await command.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);
        List<(PortalTask, Guid)> tasks = [];

        while (await reader.ReadAsync(cancellationToken).ConfigureAwait(false))
        {
            tasks.Add((ReadTask(reader), reader.GetGuid(15)));
        }

        return tasks;
    }

    /// <inheritdoc/>
    public async Task<PortalTask?> TaskAsync(Guid id, CancellationToken cancellationToken)
    {
        await using NpgsqlCommand command = _dataSource.CreateCommand($"select {TaskColumns} {FromTask} where t.id = @id");
        command.Parameters.AddWithValue("id", id);
        await using NpgsqlDataReader reader = await command.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);
        return await reader.ReadAsync(cancellationToken).ConfigureAwait(false) ? ReadTask(reader) : null;
    }

    /// <inheritdoc/>
    public Task WriteTaskAsync(PortalTask task, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(task);

        return DoAsync(
            """
            insert into portal_task (id, principal_id, title, type, item_id, cron, parameters, most, active, origin)
            values (@id, @owner, @title, @type, @item::uuid, @cron, @parameters, @most, @active, @origin)
            on conflict (id) do update
               set title = excluded.title, cron = excluded.cron, parameters = excluded.parameters, most = excluded.most, active = excluded.active,
                   origin = excluded.origin, changed_at = now()
            """, c =>
            {
                c.Parameters.AddWithValue("id", task.Id);
                c.Parameters.AddWithValue("owner", task.Owner);
                c.Parameters.AddWithValue("title", task.Title);
                c.Parameters.AddWithValue("type", task.Type);
                c.Parameters.AddWithValue("item", task.Item);
                c.Parameters.AddWithValue("cron", task.Cron);
                c.Parameters.AddWithValue("parameters", NpgsqlDbType.Jsonb, task.Parameters);
                c.Parameters.Add(new NpgsqlParameter("most", NpgsqlDbType.Integer) { Value = (object?)task.Most ?? DBNull.Value });
                c.Parameters.AddWithValue("active", task.Active);
                c.Parameters.AddWithValue("origin", task.Origin);
            }, cancellationToken);
    }

    /// <inheritdoc/>
    public Task RanAsync(Guid id, DateTimeOffset at, CancellationToken cancellationToken) =>
        DoAsync("update portal_task set times = times + 1, last_run_at = @at, active = active and (most is null or times + 1 < most) where id = @id", c =>
        {
            c.Parameters.AddWithValue("id", id);
            c.Parameters.AddWithValue("at", at.ToUniversalTime());
        }, cancellationToken);

    /// <inheritdoc/>
    public async Task<bool> DeleteTaskAsync(Guid id, CancellationToken cancellationToken) =>
        await DoAsync("delete from portal_task where id = @id", c => c.Parameters.AddWithValue("id", id), cancellationToken).ConfigureAwait(false) > 0;

    private async Task<int> DoAsync(string sql, Action<NpgsqlCommand> bind, CancellationToken cancellationToken)
    {
        await using NpgsqlCommand command = _dataSource.CreateCommand(sql);
        bind(command);
        return await command.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
    }

    private static NotebookSession Read(NpgsqlDataReader r) => new(
        r.GetGuid(0), r.GetString(1), r.GetGuid(2), r.GetString(3), r.GetBoolean(4), r.GetString(5), Text(r, 6), r.GetString(7), Text(r, 8), r.GetBoolean(9),
        r.IsDBNull(10) ? null : r.GetGuid(10), r.GetBoolean(11), r.GetBoolean(12), When(r, 13), r.IsDBNull(14) ? null : When(r, 14));

    private static NotebookCell ReadCell(NpgsqlDataReader r) => new(
        r.GetInt32(0), r.GetString(1), r.GetString(2), r.GetString(3), r.IsDBNull(4) ? null : r.GetInt32(4), r.GetString(5),
        r.IsDBNull(6) ? null : r.GetDouble(6), r.GetInt64(7));

    private static PortalTask ReadTask(NpgsqlDataReader r) => new(
        r.GetGuid(0), r.GetGuid(1), r.GetString(2), r.GetString(3), r.GetString(4), r.GetString(5), r.GetString(6), r.GetString(7),
        r.IsDBNull(8) ? null : r.GetInt32(8), r.GetInt32(9), r.GetBoolean(10), r.GetString(11), When(r, 12), When(r, 13), r.IsDBNull(14) ? null : When(r, 14));

    private static string? Text(NpgsqlDataReader r, int at) => r.IsDBNull(at) ? null : r.GetString(at);

    private static DateTimeOffset When(NpgsqlDataReader r, int at) => new(r.GetDateTime(at), TimeSpan.Zero);
}
