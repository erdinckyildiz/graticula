using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Graticula.Catalog;
using Npgsql;
using NpgsqlTypes;

namespace Graticula.Providers.PostGis;

/// <summary>
/// The data half of branch versioning — ADR-369: a version is the default table as it was at a moment, with the version's
/// own changes over it.
/// </summary>
/// <remarks>
/// <para>
/// <b>Read through a view, so nothing that reads or writes a layer has to know.</b> For each version and table there is a
/// PostgreSQL view with the table's columns: the rows the default had at the version's moment, less those the version
/// changed, and the version's own. A query, a statistic, an export and an edit name it where they would name the table.
/// </para>
/// <para>
/// <b>Unchanged rows come from the table itself.</b> The moment is applied by leaving out rows whose open history entry is
/// younger than it, and only what changed since is rebuilt from the history (ADR-078). So a box query uses the table's own
/// spatial index and costs what it costs on the default, plus what moved.
/// </para>
/// <para>
/// <b>The changes are kept beside the table</b>, in <c>{table}__branch</c>, one row for each feature a version touched, as
/// the history keeps its rows: attributes in one document, the shape in a column. While an edit session is open the rows an
/// edit replaces are kept too, so the session can be undone to a moment or thrown away.
/// </para>
/// </remarks>
public sealed class PostGisBranchVersions
{
    /// <summary>What a table's changes are kept in, after its name.</summary>
    public const string Suffix = "__branch";

    /// <summary>The table's trigger function, after its name.</summary>
    public const string FunctionSuffix = "__branch_fn";

    private readonly NpgsqlDataSource _dataSource;

    /// <summary>Creates one over a pool.</summary>
    /// <param name="dataSource">The datastore.</param>
    public PostGisBranchVersions(NpgsqlDataSource dataSource)
    {
        ArgumentNullException.ThrowIfNull(dataSource);
        _dataSource = dataSource;
    }

    /// <summary>The view a version of a table is read through.</summary>
    /// <param name="table">The default version's table.</param>
    /// <param name="version">The version.</param>
    /// <param name="saved">Whether it is the version as it was when the edit session that is open in it began.</param>
    /// <returns>Its name.</returns>
    public static string ViewName(string table, Guid version, bool saved = false)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(table);
        string stem = table.Length > 40 ? table[..40] : table;
        return $"{stem}__{(saved ? 's' : 'v')}{version.ToString("N")[..16]}";
    }

    /// <summary>A layer's definition in a version: the same columns, read from the version's view.</summary>
    /// <param name="table">The default version's.</param>
    /// <param name="version">The version.</param>
    /// <param name="saved">Whether it is the version as it was when the edit session that is open in it began.</param>
    /// <returns>The version's.</returns>
    public static LayerDefinition In(LayerDefinition table, Guid version, bool saved = false)
    {
        ArgumentNullException.ThrowIfNull(table);
        return new LayerDefinition(
            table.Name, table.SchemaName, ViewName(table.TableName, version, saved), table.GeometryColumn, table.Srid,
            table.IdentityColumn, table.IntegerIdentityColumn, table.IsHosted);
    }

    private static string Beside(LayerDefinition t, string suffix) =>
        $"{LayerDefinition.Quote(t.SchemaName)}.{LayerDefinition.Quote(t.TableName + suffix)}";

    private static string Companion(LayerDefinition t) => Beside(t, Suffix);

    private static string Function(LayerDefinition t) => Beside(t, FunctionSuffix);

    private static string History(LayerDefinition t) => Beside(t, PostGisFeatureHistory.Suffix);

    private static string View(LayerDefinition t, Guid version, bool saved = false) =>
        $"{LayerDefinition.Quote(t.SchemaName)}.{LayerDefinition.Quote(ViewName(t.TableName, version, saved))}";

    private static string Id(LayerDefinition t) => LayerDefinition.Quote(t.IntegerIdentityColumn!);

    private static string Literal(string value) => value.Replace("'", "''", StringComparison.Ordinal);

    private static string Stamp(DateTimeOffset at) =>
        at.UtcDateTime.ToString("yyyy-MM-dd HH:mm:ss.ffffff", CultureInfo.InvariantCulture) + "+00";

    private static string Moment(DateTimeOffset at) => $"timestamptz '{Stamp(at)}'";

    /// <summary>A kept row as a row of the table: its document, with the shape put back.</summary>
    private static string Rebuilt(LayerDefinition t, string row) =>
        $"jsonb_populate_record(null::{t.QuotedTable}, "
        + (t.GeometryColumn is { } g
            ? $"{row}.attributes || jsonb_build_object('{Literal(g)}', {row}.geom::text))"
            : $"{row}.attributes)");

    /// <summary>Makes a table's companion and its trigger function, and has its history stamp after every version's moment.</summary>
    /// <remarks>Idempotent. The table keeps its history already; the caller turned it on.</remarks>
    private static async Task PrepareAsync(
        NpgsqlConnection connection, NpgsqlTransaction transaction, LayerDefinition t, CancellationToken cancellation)
    {
        string name = t.TableName + Suffix;

        foreach (string statement in (string[])
                 [
                     $"""
                      create table if not exists {Companion(t)} (
                          seq bigint generated always as identity primary key,
                          version uuid not null,
                          objectid bigint,
                          kind text not null check (kind in ('head', 'insert', 'update', 'delete', 'gone')),
                          live boolean not null default true,
                          at timestamptz not null default clock_timestamp(),
                          moment timestamptz,
                          previous timestamptz,
                          session_at timestamptz,
                          attributes jsonb,
                          geom geometry,
                          conflict text,
                          by_attribute boolean not null default false,
                          inspected boolean not null default false,
                          note text not null default ''
                      )
                      """,
                     $"create unique index if not exists {LayerDefinition.Quote(name + "_live")} on {Companion(t)} (version, objectid) where live and kind <> 'head'",
                     $"create unique index if not exists {LayerDefinition.Quote(name + "_head")} on {Companion(t)} (version) where kind = 'head'",
                     $"create index if not exists {LayerDefinition.Quote(name + "_geom")} on {Companion(t)} using gist (geom)",

                     // The rows a version's view takes from the history: closed after its moment.
                     $"create index if not exists {LayerDefinition.Quote(t.TableName + PostGisFeatureHistory.Suffix + "_to")} on {History(t)} (gdb_to_date) where gdb_to_date is not null",
                     FunctionSql(t),
                     PostGisFeatureHistory.FunctionSqlFor(t, Companion(t)),
                 ])
        {
            await RunAsync(connection, transaction, statement, cancellation).ConfigureAwait(false);
        }
    }

    /// <summary>What an insert, update or delete on a version's view does.</summary>
    /// <remarks>
    /// <b>The head row is locked for share</b>, which a reconcile and a post take for themselves: an edit that waited for one
    /// finds the moment its view was made for is not the version's any more, and is refused rather than written over the merge.
    /// <b>A column the table requires is required here</b>, because the document it is kept in would take the lack of one
    /// quietly and the refusal would come from the post, long after.
    /// </remarks>
    private static string FunctionSql(LayerDefinition t)
    {
        string id = Id(t);
        string shape = t.GeometryColumn is { } g ? $"new.{LayerDefinition.Quote(g)}" : "null::geometry";
        string oldShape = t.GeometryColumn is { } o ? $"old.{LayerDefinition.Quote(o)}" : "null::geometry";
        string without = t.GeometryColumn is { } column ? $" - '{Literal(column)}'" : string.Empty;
        string live = $"select * into prev from {Companion(t)} b where b.version = v and b.objectid = old.{id} and b.live and b.kind <> 'head' for update;";

        return $$"""
            create or replace function {{Function(t)}}() returns trigger
            language plpgsql as $graticula$
            declare
                v uuid := tg_argv[0]::uuid;
                head {{Companion(t)}}%rowtype;
                prev {{Companion(t)}}%rowtype;
                rec jsonb;
                missing text;
                v_kind text;
                taken boolean;
            begin
                select * into head from {{Companion(t)}} b where b.version = v and b.kind = 'head' for share;

                if not found or head.moment is distinct from tg_argv[1]::timestamptz then
                    raise exception 'The version was reconciled or posted while this edit was being made; read the feature again and repeat the edit.'
                        using errcode = 'serialization_failure';
                end if;

                if tg_op = 'DELETE' then
                    {{live}}
                    if prev.seq is not null and head.session_at is null then
                        if prev.kind = 'insert' then
                            delete from {{Companion(t)}} b where b.seq = prev.seq;
                        else
                            update {{Companion(t)}} b set kind = 'delete', at = clock_timestamp() where b.seq = prev.seq;
                        end if;
                        return old;
                    end if;
                    if prev.seq is not null then
                        update {{Companion(t)}} b set live = false where b.seq = prev.seq;
                    end if;
                    insert into {{Companion(t)}} (version, objectid, kind, attributes, geom, conflict, by_attribute, inspected, note)
                    values (v, old.{{id}}, case when prev.kind = 'insert' then 'gone' else 'delete' end,
                            to_jsonb(old) - 'xmin'{{without}}, {{oldShape}},
                            prev.conflict, coalesce(prev.by_attribute, false), coalesce(prev.inspected, false), coalesce(prev.note, ''));
                    return old;
                end if;

                rec := to_jsonb(new) - 'xmin'{{without}};

                select a.attname into missing from pg_attribute a
                    where a.attrelid = '{{Literal(t.QuotedTable)}}'::regclass and a.attnum > 0 and not a.attisdropped
                      and a.attnotnull and a.attgenerated = '' and to_jsonb(new) -> a.attname::text = 'null'::jsonb
                    order by a.attnum limit 1;
                if missing is not null then
                    raise exception 'null value in column "%" violates not-null constraint', missing
                        using errcode = 'not_null_violation', column = missing;
                end if;

                if tg_op = 'INSERT' then
                    execute format('select exists (select 1 from %I.%I where %I = $1)', tg_table_schema, tg_table_name, '{{Literal(t.IntegerIdentityColumn!)}}')
                        into taken using new.{{id}};
                    if taken then
                        raise exception 'Object id % is already in this version.', new.{{id}} using errcode = 'unique_violation';
                    end if;
                    if jsonb_typeof(rec -> 'globalid') = 'string' then
                        execute format('select exists (select 1 from %I.%I where globalid = $1::uuid)', tg_table_schema, tg_table_name)
                            into taken using rec ->> 'globalid';
                        if taken then
                            raise exception 'GlobalID % is already in this version.', rec ->> 'globalid' using errcode = 'unique_violation';
                        end if;
                    end if;
                    insert into {{Companion(t)}} (version, objectid, kind, attributes, geom)
                    values (v, new.{{id}}, 'insert', rec, {{shape}});
                    return new;
                end if;

                if new.{{id}} is distinct from old.{{id}} then
                    raise exception 'The object id of a feature does not change.' using errcode = 'integrity_constraint_violation';
                end if;

                {{live}}
                v_kind := case when prev.kind = 'insert' then 'insert' else 'update' end;

                if prev.seq is not null and head.session_at is null then
                    update {{Companion(t)}} b set kind = v_kind, at = clock_timestamp(), attributes = rec, geom = {{shape}} where b.seq = prev.seq;
                    return new;
                end if;
                if prev.seq is not null then
                    update {{Companion(t)}} b set live = false where b.seq = prev.seq;
                end if;
                insert into {{Companion(t)}} (version, objectid, kind, attributes, geom, conflict, by_attribute, inspected, note)
                values (v, new.{{id}}, v_kind, rec, {{shape}},
                        prev.conflict, coalesce(prev.by_attribute, false), coalesce(prev.inspected, false), coalesce(prev.note, ''));
                return new;
            end
            $graticula$
            """;
    }

    private sealed record Column(string Name, string Type, string? Default, bool Identity, bool Generated);

    private static async Task<List<Column>> ColumnsAsync(
        NpgsqlConnection connection, NpgsqlTransaction? transaction, LayerDefinition t, CancellationToken cancellation)
    {
        await using NpgsqlCommand command = new(
            """
            select a.attname, format_type(a.atttypid, a.atttypmod), pg_get_expr(d.adbin, d.adrelid),
                   a.attidentity <> '', a.attgenerated <> '',
                   case when a.attidentity <> '' then pg_get_serial_sequence(@table, a.attname) end
            from pg_attribute a left join pg_attrdef d on d.adrelid = a.attrelid and d.adnum = a.attnum
            where a.attrelid = to_regclass(@table) and a.attnum > 0 and not a.attisdropped
            order by a.attnum
            """, connection, transaction);
        command.Parameters.AddWithValue("table", t.QuotedTable);
        List<Column> columns = [];
        await using NpgsqlDataReader reader = await command.ExecuteReaderAsync(cancellation).ConfigureAwait(false);

        while (await reader.ReadAsync(cancellation).ConfigureAwait(false))
        {
            bool generated = reader.GetBoolean(4);
            columns.Add(new Column(
                reader.GetString(0), reader.GetString(1),
                !reader.IsDBNull(5) ? $"nextval('{Literal(reader.GetString(5))}'::regclass)"
                    : generated || reader.IsDBNull(2) ? null : reader.GetString(2),
                reader.GetBoolean(3), generated));
        }

        return columns;
    }

    /// <summary>What a view was made from, kept as its comment, so one made for other columns or another moment is seen.</summary>
    private static string Signature(IReadOnlyList<Column> columns, DateTimeOffset moment) =>
        "graticula:" + Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(System.Text.Encoding.UTF8.GetBytes(
            string.Join('|', columns.Select(c => $"{c.Name}:{c.Type}:{c.Default}")) + "|" + Stamp(moment))))[..32];

    private static async Task MakeViewAsync(
        NpgsqlConnection connection, NpgsqlTransaction transaction, LayerDefinition t, Guid version, DateTimeOffset moment,
        IReadOnlyList<Column> columns, CancellationToken cancellation, bool saved = false)
    {
        string view = View(t, version, saved);

        // A session keeps what its edits replace, so each feature has one row that stood when it began.
        string standing = saved
            ? $"b.at <= (select h.session_at from {Companion(t)} h where h.version = '{version:D}'::uuid and h.kind = 'head')" : "b.live";
        string at = Moment(moment);
        string v = $"'{version:D}'::uuid";
        string List(string row) => string.Join(", ", columns.Select(c => $"{row}.{LayerDefinition.Quote(c.Name)}"));

        // The id and the shape are read from the kept row's own columns: a search by either then passes over the rows it
        // does not want without building them, which made an edit of many features slower with every one already edited.
        string Kept(string row) => string.Join(", ", columns.Select(c =>
            c.Name == t.IntegerIdentityColumn ? $"{row}.objectid::{c.Type}"
            : c.Name == t.GeometryColumn ? $"{row}.geom::{c.Type}"
            : $"p.{LayerDefinition.Quote(c.Name)}"));
        string Untouched(string id) =>
            $"not exists (select 1 from {Companion(t)} b where b.version = {v} and {standing} and b.kind <> 'head' and b.objectid = {id})";

        if (columns.First(c => c.Name == t.IntegerIdentityColumn).Type is var type and not "bigint")
        {
            await RunAsync(connection, transaction,
                $"create index if not exists {LayerDefinition.Quote(t.TableName + Suffix + "_id")} on {Companion(t)} (version, (objectid::{type})) "
                + "where live and kind <> 'head'", cancellation).ConfigureAwait(false);
        }

        await RunAsync(connection, transaction, $"drop view if exists {view}", cancellation).ConfigureAwait(false);
        await RunAsync(connection, transaction,
            $"""
             create view {view} as
             select {List("t")}, t.xmin as xmin from {t.QuotedTable} t
             where not exists (select 1 from {History(t)} h where h.objectid = t.{Id(t)} and h.gdb_to_date is null and h.gdb_from_date > {at})
               and {Untouched("t." + Id(t))}
             union all
             select {Kept("h")}, h.xmin from {History(t)} h, lateral {Rebuilt(t, "h")} p
             where h.gdb_from_date <= {at} and h.gdb_to_date > {at} and {Untouched("h.objectid")}
             union all
             select {Kept("b")}, b.xmin from {Companion(t)} b, lateral {Rebuilt(t, "b")} p
             where b.version = {v} and {standing} and b.kind in ('insert', 'update')
             """, cancellation).ConfigureAwait(false);

        if (saved)
        {
            await RunAsync(connection, transaction, $"comment on view {view} is '{Signature(columns, moment)}'", cancellation).ConfigureAwait(false);
            return;
        }

        foreach (Column column in columns.Where(c => c.Default is not null))
        {
            await RunAsync(connection, transaction,
                $"alter view {view} alter column {LayerDefinition.Quote(column.Name)} set default {column.Default}", cancellation)
                .ConfigureAwait(false);
        }

        await RunAsync(connection, transaction,
            $"create trigger graticula_branch instead of insert or update or delete on {view} for each row "
            + $"execute function {Function(t)}('{version:D}', '{Stamp(moment)}')", cancellation).ConfigureAwait(false);
        await RunAsync(connection, transaction, $"comment on view {view} is '{Signature(columns, moment)}'", cancellation).ConfigureAwait(false);
    }

    /// <summary>
    /// Makes sure a version can be read in a table: its companion, its head and a view for the columns the table has now.
    /// </summary>
    /// <param name="layer">The default version's table.</param>
    /// <param name="version">The version.</param>
    /// <param name="moment">The version's moment, for a table that has joined the service since it was made.</param>
    /// <param name="cancellation">Cancellation.</param>
    /// <param name="saved">Whether to make the view of what was saved before the open session, as well.</param>
    /// <returns>When it can be read.</returns>
    /// <remarks>Three small questions when all is well. It is what brings the views back after a field was added or the service restored.</remarks>
    public async Task EnsureAsync(LayerDefinition layer, Guid version, DateTimeOffset moment, CancellationToken cancellation, bool saved = false)
    {
        ArgumentNullException.ThrowIfNull(layer);
        await using NpgsqlConnection connection = await _dataSource.OpenConnectionAsync(cancellation).ConfigureAwait(false);

        if (await StandsAsync(connection, null, layer, version, false, cancellation).ConfigureAwait(false)
            && (!saved || await StandsAsync(connection, null, layer, version, true, cancellation).ConfigureAwait(false)))
        {
            return;
        }

        if (!await PostGisFeatureHistory.IsOnAsync(connection, layer, cancellation).ConfigureAwait(false))
        {
            await new PostGisFeatureHistory(_dataSource, layer).EnableAsync(cancellation).ConfigureAwait(false);
        }

        await using NpgsqlTransaction transaction = await connection.BeginTransactionAsync(cancellation).ConfigureAwait(false);

        // One request makes it; the others wait and find it made.
        await RunAsync(connection, transaction, $"select pg_advisory_xact_lock(hashtextextended('{Literal(layer.QuotedTable)}', 369))", cancellation)
            .ConfigureAwait(false);

        if (!await StandsAsync(connection, transaction, layer, version, false, cancellation).ConfigureAwait(false))
        {
            await PrepareAsync(connection, transaction, layer, cancellation).ConfigureAwait(false);
            await HeadAsync(connection, transaction, layer, version, moment, cancellation).ConfigureAwait(false);
            BranchMoments stands = (await MomentsAsync(connection, transaction, layer, version, cancellation).ConfigureAwait(false))!;
            await MakeViewAsync(connection, transaction, layer, version, stands.Common,
                await ColumnsAsync(connection, transaction, layer, cancellation).ConfigureAwait(false), cancellation).ConfigureAwait(false);
        }

        if (saved && !await StandsAsync(connection, transaction, layer, version, true, cancellation).ConfigureAwait(false))
        {
            BranchMoments stands = (await MomentsAsync(connection, transaction, layer, version, cancellation).ConfigureAwait(false))!;
            await MakeViewAsync(connection, transaction, layer, version, stands.Common,
                await ColumnsAsync(connection, transaction, layer, cancellation).ConfigureAwait(false), cancellation, saved: true).ConfigureAwait(false);
        }

        await transaction.CommitAsync(cancellation).ConfigureAwait(false);
    }

    /// <summary>When the edit session that is open in a version began, in a table it has been read in.</summary>
    /// <param name="layer">The default version's table.</param>
    /// <param name="version">The version.</param>
    /// <param name="cancellation">Cancellation.</param>
    /// <returns>The moment, or null when no session is open.</returns>
    public async Task<DateTimeOffset?> SessionBeganAsync(LayerDefinition layer, Guid version, CancellationToken cancellation)
    {
        ArgumentNullException.ThrowIfNull(layer);
        await using NpgsqlCommand command = _dataSource.CreateCommand(
            $"select session_at from {Companion(layer)} where version = @v and kind = 'head'");
        command.Parameters.AddWithValue("v", version);
        return await command.ExecuteScalarAsync(cancellation).ConfigureAwait(false) is DateTime began
            ? new DateTimeOffset(DateTime.SpecifyKind(began, DateTimeKind.Utc)) : null;
    }

    private static async Task HeadAsync(
        NpgsqlConnection connection, NpgsqlTransaction transaction, LayerDefinition t, Guid version, DateTimeOffset moment, CancellationToken cancellation)
    {
        await using NpgsqlCommand head = new(
            $"insert into {Companion(t)} (version, kind, moment) values (@v, 'head', @m) on conflict do nothing", connection, transaction);
        head.Parameters.AddWithValue("v", version);
        head.Parameters.AddWithValue("m", moment.ToUniversalTime());
        await head.ExecuteNonQueryAsync(cancellation).ConfigureAwait(false);
    }

    private static async Task<bool> StandsAsync(
        NpgsqlConnection connection, NpgsqlTransaction? transaction, LayerDefinition t, Guid version, bool saved, CancellationToken cancellation)
    {
        string? comment;

        await using (NpgsqlCommand made = new("select obj_description(to_regclass(@view), 'pg_class')", connection, transaction))
        {
            made.Parameters.AddWithValue("view", View(t, version, saved));
            comment = await made.ExecuteScalarAsync(cancellation).ConfigureAwait(false) as string;
        }

        // A view depends on the companion, so where there is one there is the other.
        return comment is not null
            && await MomentsAsync(connection, transaction, t, version, cancellation).ConfigureAwait(false) is { } moments
            && comment == Signature(await ColumnsAsync(connection, transaction, t, cancellation).ConfigureAwait(false), moments.Common);
    }

    private static async Task<BranchMoments?> MomentsAsync(
        NpgsqlConnection connection, NpgsqlTransaction? transaction, LayerDefinition t, Guid version, CancellationToken cancellation)
    {
        await using NpgsqlCommand command = new(
            $"select moment, previous from {Companion(t)} where version = @v and kind = 'head'", connection, transaction);
        command.Parameters.AddWithValue("v", version);
        await using NpgsqlDataReader reader = await command.ExecuteReaderAsync(cancellation).ConfigureAwait(false);
        return await reader.ReadAsync(cancellation).ConfigureAwait(false)
            ? new BranchMoments(
                reader.GetFieldValue<DateTimeOffset>(0), reader.IsDBNull(1) ? null : reader.GetFieldValue<DateTimeOffset>(1))
            : null;
    }

    /// <summary>The moments a version stands on in a table it has been read in.</summary>
    /// <param name="layer">The default version's table.</param>
    /// <param name="version">The version.</param>
    /// <param name="cancellation">Cancellation.</param>
    /// <returns>Its moments, or null when it has none there.</returns>
    public async Task<BranchMoments?> MomentsAsync(LayerDefinition layer, Guid version, CancellationToken cancellation)
    {
        ArgumentNullException.ThrowIfNull(layer);
        await using NpgsqlConnection connection = await _dataSource.OpenConnectionAsync(cancellation).ConfigureAwait(false);
        return await MomentsAsync(connection, null, layer, version, cancellation).ConfigureAwait(false);
    }

    /// <summary>Starts a version of every table, all from one moment.</summary>
    /// <param name="layers">The service's tables.</param>
    /// <param name="version">The version.</param>
    /// <param name="from">A past moment to start from, or null for now.</param>
    /// <param name="cancellation">Cancellation.</param>
    /// <returns>The moment it stands on.</returns>
    public async Task<DateTimeOffset> CreateAsync(
        IReadOnlyList<BranchLayer> layers, Guid version, DateTimeOffset? from, CancellationToken cancellation)
    {
        ArgumentNullException.ThrowIfNull(layers);
        await using NpgsqlConnection connection = await _dataSource.OpenConnectionAsync(cancellation).ConfigureAwait(false);
        await using NpgsqlTransaction transaction = await connection.BeginTransactionAsync(cancellation).ConfigureAwait(false);
        await LockTablesAsync(connection, transaction, layers, cancellation).ConfigureAwait(false);
        DateTimeOffset moment = from?.ToUniversalTime() ?? await MomentNowAsync(connection, transaction, cancellation).ConfigureAwait(false);

        foreach (BranchLayer layer in layers)
        {
            await PrepareAsync(connection, transaction, layer.Table, cancellation).ConfigureAwait(false);
            await HeadAsync(connection, transaction, layer.Table, version, moment, cancellation).ConfigureAwait(false);
            await MakeViewAsync(connection, transaction, layer.Table, version, moment,
                await ColumnsAsync(connection, transaction, layer.Table, cancellation).ConfigureAwait(false), cancellation).ConfigureAwait(false);
        }

        await transaction.CommitAsync(cancellation).ConfigureAwait(false);
        return moment;
    }

    /// <summary>
    /// Now, as the next whole millisecond: what a version's moment is, so the number a client is told and sends back names it.
    /// </summary>
    /// <remarks>The history stamps every later change after the newest version's moment, so the fraction ahead of the clock costs nothing.</remarks>
    private static async Task<DateTimeOffset> MomentNowAsync(
        NpgsqlConnection connection, NpgsqlTransaction transaction, CancellationToken cancellation)
    {
        await using NpgsqlCommand command = new(
            "select date_trunc('milliseconds', clock_timestamp()) + interval '1 millisecond'", connection, transaction);
        object? now = await command.ExecuteScalarAsync(cancellation).ConfigureAwait(false);
        return new DateTimeOffset(DateTime.SpecifyKind((DateTime)now!, DateTimeKind.Utc));
    }

    /// <summary>Holds writers off every table for the length of a transaction, so a moment has nothing half-written before it.</summary>
    private static async Task LockTablesAsync(
        NpgsqlConnection connection, NpgsqlTransaction transaction, IReadOnlyList<BranchLayer> layers, CancellationToken cancellation)
    {
        await RunAsync(connection, transaction, "set local lock_timeout = '10s'", cancellation).ConfigureAwait(false);
        await RunAsync(connection, transaction, "set local statement_timeout = 0", cancellation).ConfigureAwait(false);

        try
        {
            // In one order, so two operations over the same tables never wait for each other in a ring.
            foreach (BranchLayer layer in layers.OrderBy(l => l.Table.QuotedTable, StringComparer.Ordinal))
            {
                await RunAsync(connection, transaction, $"lock table {layer.Table.QuotedTable} in share row exclusive mode", cancellation)
                    .ConfigureAwait(false);
            }
        }
        catch (PostgresException e) when (e.SqlState == "55P03")
        {
            throw new BranchVersionException(
                "Somebody is writing to the default version and has not finished, so this could not be done within ten seconds. Try again.", e);
        }
    }

    private static async Task<BranchMoments> LockHeadAsync(
        NpgsqlConnection connection, NpgsqlTransaction transaction, LayerDefinition t, Guid version, CancellationToken cancellation)
    {
        await RunAsync(connection, transaction,
            $"select 1 from {Companion(t)} where version = '{version:D}' and kind = 'head' for update", cancellation).ConfigureAwait(false);
        return await MomentsAsync(connection, transaction, t, version, cancellation).ConfigureAwait(false)
            ?? throw new BranchVersionException($"The version has nothing kept for '{t.Name}'.");
    }

    /// <summary>
    /// Brings the default version's changes into a version: marks what both changed, merges what they did not, and moves the
    /// version to now.
    /// </summary>
    /// <param name="layers">The service's tables.</param>
    /// <param name="version">The version.</param>
    /// <param name="byAttribute">Whether two changes to one feature conflict only when they touch the same attribute.</param>
    /// <param name="abortIfConflicts">Whether to leave the version as it was when there is a conflict.</param>
    /// <param name="stamps">Columns this server stamps, whose difference is not an edit, by layer index.</param>
    /// <param name="post">What to post in the same transaction when there is no conflict, or null.</param>
    /// <param name="cancellation">Cancellation.</param>
    /// <returns>What was found, the version's moment, and whether <paramref name="post"/> was done.</returns>
    public async Task<(IReadOnlyList<BranchReconciled> Found, DateTimeOffset Moment, bool Posted)> ReconcileAsync(
        IReadOnlyList<BranchLayer> layers,
        Guid version,
        bool byAttribute,
        bool abortIfConflicts,
        IReadOnlyDictionary<int, IReadOnlyList<string>> stamps,
        BranchPost? post,
        CancellationToken cancellation)
    {
        ArgumentNullException.ThrowIfNull(layers);
        ArgumentNullException.ThrowIfNull(stamps);
        await using NpgsqlConnection connection = await _dataSource.OpenConnectionAsync(cancellation).ConfigureAwait(false);
        await using NpgsqlTransaction transaction = await connection.BeginTransactionAsync(cancellation).ConfigureAwait(false);
        await LockTablesAsync(connection, transaction, layers, cancellation).ConfigureAwait(false);
        DateTimeOffset stood = (await MomentsAsync(connection, transaction, layers[0].Table, version, cancellation).ConfigureAwait(false))?.Common
            ?? DateTimeOffset.UtcNow;

        (List<BranchReconciled> found, DateTimeOffset moment) = await ReconcileWithinAsync(
            connection, transaction, layers, version, byAttribute, stamps, keepConflicts: false, cancellation).ConfigureAwait(false);
        bool conflicted = found.Any(f => f.Conflicts.Count > 0);

        if (conflicted && abortIfConflicts)
        {
            await transaction.RollbackAsync(cancellation).ConfigureAwait(false);
            return (found, stood, false);
        }

        if (post is not null && !conflicted)
        {
            moment = await PostWithinAsync(connection, transaction, layers, version, post, stamps, cancellation).ConfigureAwait(false);
        }

        await transaction.CommitAsync(cancellation).ConfigureAwait(false);
        return (found, moment, post is not null && !conflicted);
    }

    private sealed record Both(
        long Seq, long ObjectId, string Kind, string Mine, string? MyShape, string? Was, string? WasShape, string? Theirs, string? TheirShape);

    private static async Task<(List<BranchReconciled> Found, DateTimeOffset Moment)> ReconcileWithinAsync(
        NpgsqlConnection connection, NpgsqlTransaction transaction, IReadOnlyList<BranchLayer> layers, Guid version, bool byAttribute,
        IReadOnlyDictionary<int, IReadOnlyList<string>> stamps, bool keepConflicts, CancellationToken cancellation)
    {
        DateTimeOffset moment = await MomentNowAsync(connection, transaction, cancellation).ConfigureAwait(false);
        List<BranchReconciled> found = [];

        foreach (BranchLayer layer in layers)
        {
            LayerDefinition t = layer.Table;
            BranchMoments stood = await LockHeadAsync(connection, transaction, t, version, cancellation).ConfigureAwait(false);

            // A reconcile commits the session's edits (what ArcGIS documents), so what they could have been undone to goes.
            await ForgetReplacedAsync(connection, transaction, t, version, cancellation).ConfigureAwait(false);

            // A conflict nobody looked at stands until somebody does (ADR-369 §5.4): the default does not change it again, so a
            // second reconcile would find nothing and say so, and a post would then write over the other side unseen.
            if (!keepConflicts)
            {
                await RunAsync(connection, transaction,
                    $"update {Companion(t)} set conflict = null, by_attribute = false, inspected = false, note = '' "
                    + $"where version = '{version:D}' and conflict is not null and inspected", cancellation).ConfigureAwait(false);
            }

            bool standing = (await ConflictsAsync(connection, transaction, t, version, cancellation).ConfigureAwait(false)).Count > 0;
            List<Both> both = [];

            await using (NpgsqlCommand changed = new(
                $"""
                 select b.seq, b.objectid, b.kind, b.attributes::text, b.geom::text, a.attributes::text, a.geom::text, c.attributes::text, c.geom::text
                 from {Companion(t)} b
                 left join {History(t)} a on a.objectid = b.objectid and a.gdb_from_date <= @m and (a.gdb_to_date is null or a.gdb_to_date > @m)
                 left join {History(t)} c on c.objectid = b.objectid and c.gdb_to_date is null
                 where b.version = @v and b.live and b.kind in ('update', 'delete') and a.history_id is distinct from c.history_id
                 order by b.objectid
                 """, connection, transaction))
            {
                changed.Parameters.AddWithValue("v", version);
                changed.Parameters.AddWithValue("m", stood.Common);
                await using NpgsqlDataReader reader = await changed.ExecuteReaderAsync(cancellation).ConfigureAwait(false);

                while (await reader.ReadAsync(cancellation).ConfigureAwait(false))
                {
                    string? Text(int at) => reader.IsDBNull(at) ? null : reader.GetString(at);
                    both.Add(new Both(
                        reader.GetInt64(0), reader.GetInt64(1), reader.GetString(2), reader.GetString(3), Text(4), Text(5), Text(6), Text(7), Text(8)));
                }
            }

            foreach (Both row in both)
            {
                BranchMerge merged = BranchMerge.Of(
                    row.Kind == "delete" ? null : new BranchRow(row.Mine, row.MyShape),
                    row.Was is null ? null : new BranchRow(row.Was, row.WasShape),
                    row.Theirs is null ? null : new BranchRow(row.Theirs, row.TheirShape),
                    byAttribute,
                    stamps.TryGetValue(layer.Index, out IReadOnlyList<string>? own) ? own : []);

                if (merged.Nothing)
                {
                    await RunAsync(connection, transaction, $"delete from {Companion(t)} where seq = {row.Seq}", cancellation).ConfigureAwait(false);
                    continue;
                }

                await using NpgsqlCommand keep = new(
                    $"update {Companion(t)} set conflict = coalesce(@c, conflict), by_attribute = @b"
                    + (merged.Row is null ? string.Empty : ", attributes = @a::jsonb, geom = @g::geometry") + " where seq = @s",
                    connection, transaction);
                keep.Parameters.Add(new NpgsqlParameter("c", NpgsqlDbType.Text) { Value = (object?)merged.Conflict ?? DBNull.Value });
                keep.Parameters.AddWithValue("b", merged.ByAttribute);
                keep.Parameters.AddWithValue("s", row.Seq);

                if (merged.Row is { } together)
                {
                    keep.Parameters.AddWithValue("a", together.Attributes);
                    keep.Parameters.Add(new NpgsqlParameter("g", NpgsqlDbType.Text) { Value = (object?)together.Shape ?? DBNull.Value });
                }

                await keep.ExecuteNonQueryAsync(cancellation).ConfigureAwait(false);
            }

            await using (NpgsqlCommand head = new(
                $"update {Companion(t)} set moment = @m, previous = @p, session_at = case when session_at is null then null else @m end "
                + "where version = @v and kind = 'head'", connection, transaction))
            {
                head.Parameters.AddWithValue("v", version);
                head.Parameters.AddWithValue("m", moment);
                head.Parameters.Add(new NpgsqlParameter("p", NpgsqlDbType.TimestampTz)
                {
                    Value = (object?)(keepConflicts ? stood.Previous : standing ? stood.Previous ?? stood.Common : stood.Common) ?? DBNull.Value,
                });
                await head.ExecuteNonQueryAsync(cancellation).ConfigureAwait(false);
            }

            await MakeViewAsync(connection, transaction, t, version, moment,
                await ColumnsAsync(connection, transaction, t, cancellation).ConfigureAwait(false), cancellation).ConfigureAwait(false);
            found.Add(new BranchReconciled(
                layer.Index, await ConflictsAsync(connection, transaction, t, version, cancellation).ConfigureAwait(false)));
        }

        return (found, moment);
    }

    /// <summary>Writes a version's changes to the default version and takes them out of the version.</summary>
    /// <param name="layers">The service's tables.</param>
    /// <param name="version">The version.</param>
    /// <param name="post">Who posts, and which rows.</param>
    /// <param name="stamps">Columns this server stamps, by layer index.</param>
    /// <param name="cancellation">Cancellation.</param>
    /// <returns>The version's moment now.</returns>
    public async Task<DateTimeOffset> PostAsync(
        IReadOnlyList<BranchLayer> layers, Guid version, BranchPost post, IReadOnlyDictionary<int, IReadOnlyList<string>> stamps,
        CancellationToken cancellation)
    {
        ArgumentNullException.ThrowIfNull(layers);
        ArgumentNullException.ThrowIfNull(post);
        ArgumentNullException.ThrowIfNull(stamps);
        await using NpgsqlConnection connection = await _dataSource.OpenConnectionAsync(cancellation).ConfigureAwait(false);
        await using NpgsqlTransaction transaction = await connection.BeginTransactionAsync(cancellation).ConfigureAwait(false);
        await LockTablesAsync(connection, transaction, layers, cancellation).ConfigureAwait(false);
        DateTimeOffset moment = await PostWithinAsync(connection, transaction, layers, version, post, stamps, cancellation).ConfigureAwait(false);
        await transaction.CommitAsync(cancellation).ConfigureAwait(false);
        return moment;
    }

    private static async Task<DateTimeOffset> PostWithinAsync(
        NpgsqlConnection connection, NpgsqlTransaction transaction, IReadOnlyList<BranchLayer> layers, Guid version, BranchPost post,
        IReadOnlyDictionary<int, IReadOnlyList<string>> stamps, CancellationToken cancellation)
    {
        await using (NpgsqlCommand who = new(
            $"select set_config('{PostGisFeatureHistory.EditorSetting}', @editor, true)", connection, transaction))
        {
            who.Parameters.AddWithValue("editor", post.Editor);
            await who.ExecuteNonQueryAsync(cancellation).ConfigureAwait(false);
        }

        foreach (BranchLayer layer in layers)
        {
            LayerDefinition t = layer.Table;
            BranchMoments stands = await LockHeadAsync(connection, transaction, t, version, cancellation).ConfigureAwait(false);
            long[]? only = null;

            if (post.Rows is { } rows)
            {
                if (!rows.TryGetValue(layer.Index, out IReadOnlyList<long>? named))
                {
                    continue;
                }

                only = [.. named];
            }

            async Task<object?> DoAsync(string sql)
            {
                await using NpgsqlCommand command = new(sql, connection, transaction);
                command.Parameters.AddWithValue("v", version);
                command.Parameters.AddWithValue("m", stands.Common);
                command.Parameters.Add(new NpgsqlParameter("only", NpgsqlDbType.Array | NpgsqlDbType.Bigint) { Value = (object?)only ?? DBNull.Value });
                return await command.ExecuteScalarAsync(cancellation).ConfigureAwait(false);
            }

            const string Chosen = "b.version = @v and b.live and (@only::bigint[] is null or b.objectid = any(@only))";

            if (await DoAsync(
                    $"select count(*) from {Companion(t)} b where {Chosen} and b.kind in ('update', 'delete') and exists (select 1 "
                    + $"from {History(t)} h where h.objectid = b.objectid and (h.gdb_from_date > @m or h.gdb_to_date > @m))")
                .ConfigureAwait(false) is long count and > 0)
            {
                throw new BranchVersionException(
                    $"The default version changed {count} of the features this version changed since the last reconcile "
                    + $"('{t.Name}'). Reconcile the version again, then post.");
            }

            List<Column> columns = [.. (await ColumnsAsync(connection, transaction, t, cancellation).ConfigureAwait(false)).Where(c => !c.Generated)];
            string names = string.Join(", ", columns.Select(c => LayerDefinition.Quote(c.Name)));
            string values = string.Join(", ", columns.Select(c => "p." + LayerDefinition.Quote(c.Name)));
            string sets = string.Join(", ", columns
                .Where(c => c.Name != t.IntegerIdentityColumn && !c.Identity)
                .Select(c => $"{LayerDefinition.Quote(c.Name)} = p.{LayerDefinition.Quote(c.Name)}"));

            await DoAsync($"delete from {t.QuotedTable} t using {Companion(t)} b where t.{Id(t)} = b.objectid and b.kind = 'delete' and {Chosen}")
                .ConfigureAwait(false);
            await DoAsync($"update {t.QuotedTable} t set {sets} from {Companion(t)} b, lateral {Rebuilt(t, "b")} p "
                + $"where t.{Id(t)} = b.objectid and b.kind = 'update' and {Chosen}").ConfigureAwait(false);

            // An update of a feature the default deleted is written back as the feature it was, under its own object id.
            await DoAsync($"insert into {t.QuotedTable} ({names}) overriding system value select {values} from {Companion(t)} b, "
                + $"lateral {Rebuilt(t, "b")} p where b.kind in ('insert', 'update') and {Chosen} "
                + $"and not exists (select 1 from {t.QuotedTable} t where t.{Id(t)} = b.objectid)").ConfigureAwait(false);
            await DoAsync($"delete from {Companion(t)} b where b.kind <> 'head' and {Chosen}").ConfigureAwait(false);
            await PostGisAttachmentStore.PostAsync(connection, transaction, t, version, only, cancellation).ConfigureAwait(false);
        }

        // What was not posted stays the version's, over the default as it is now.
        (_, DateTimeOffset moment) = await ReconcileWithinAsync(
            connection, transaction, layers, version, byAttribute: true, stamps, keepConflicts: true, cancellation).ConfigureAwait(false);
        return moment;
    }

    /// <summary>What a version changed.</summary>
    /// <param name="layers">The tables asked about.</param>
    /// <param name="version">The version.</param>
    /// <param name="until">Only changes made by this moment, or null for all.</param>
    /// <param name="cancellation">Cancellation.</param>
    /// <returns>Its changes, a layer at a time.</returns>
    public async Task<IReadOnlyList<BranchDifferences>> DifferencesAsync(
        IReadOnlyList<BranchLayer> layers, Guid version, DateTimeOffset? until, CancellationToken cancellation)
    {
        ArgumentNullException.ThrowIfNull(layers);
        List<BranchDifferences> all = [];
        await using NpgsqlConnection connection = await _dataSource.OpenConnectionAsync(cancellation).ConfigureAwait(false);

        foreach (BranchLayer layer in layers)
        {
            await using NpgsqlCommand command = new(
                $"select b.objectid, b.kind from {Companion(layer.Table)} b where b.version = @v and b.live and b.kind in ('insert', 'update', 'delete') "
                + "and (@u::timestamptz is null or b.at <= @u) order by b.objectid", connection);
            command.Parameters.AddWithValue("v", version);
            command.Parameters.Add(new NpgsqlParameter("u", NpgsqlDbType.TimestampTz) { Value = (object?)until?.ToUniversalTime() ?? DBNull.Value });
            List<long> inserts = [], updates = [], deletes = [];

            await using (NpgsqlDataReader reader = await command.ExecuteReaderAsync(cancellation).ConfigureAwait(false))
            {
                while (await reader.ReadAsync(cancellation).ConfigureAwait(false))
                {
                    (reader.GetString(1) switch { "insert" => inserts, "update" => updates, _ => deletes }).Add(reader.GetInt64(0));
                }
            }

            // A feature whose attachments alone changed is a changed feature: a post writes to it (INFERRED, ADR-369 §5.9 k).
            HashSet<long> said = [.. inserts, .. updates, .. deletes];
            updates = [.. updates.Concat((await PostGisAttachmentStore.ChangedInAsync(connection, layer.Table, version, until, cancellation)
                .ConfigureAwait(false)).Where(id => !said.Contains(id))).Order()];

            all.Add(new BranchDifferences(layer.Index, inserts, updates, deletes));
        }

        return all;
    }

    /// <summary>What the default version changed between two moments, net: a feature added and deleted between them is in no list.</summary>
    /// <param name="layers">The tables asked about.</param>
    /// <param name="from">The earlier moment.</param>
    /// <param name="to">The later one, or null for now.</param>
    /// <param name="cancellation">Cancellation.</param>
    /// <returns>Its changes, a layer at a time.</returns>
    public async Task<IReadOnlyList<BranchDifferences>> DefaultDifferencesAsync(
        IReadOnlyList<BranchLayer> layers, DateTimeOffset from, DateTimeOffset? to, CancellationToken cancellation)
    {
        ArgumentNullException.ThrowIfNull(layers);
        List<BranchDifferences> all = [];
        await using NpgsqlConnection connection = await _dataSource.OpenConnectionAsync(cancellation).ConfigureAwait(false);

        foreach (BranchLayer layer in layers)
        {
            string At(string p) => $"h.gdb_from_date <= {p} and (h.gdb_to_date is null or h.gdb_to_date > {p})";
            string history = History(layer.Table);
            await using NpgsqlCommand command = new(
                $"""
                 select i.objectid, a.history_id, c.history_id
                 from (select h.objectid from {history} h where h.gdb_from_date > @f
                       union select h.objectid from {history} h where h.gdb_to_date > @f) i
                 left join lateral (select h.history_id from {history} h where h.objectid = i.objectid and {At("@f")} limit 1) a on true
                 left join lateral (select h.history_id from {history} h where h.objectid = i.objectid and {(to is null ? "h.gdb_to_date is null" : At("@t"))} limit 1) c on true
                 where a.history_id is distinct from c.history_id
                 order by i.objectid
                 """, connection);
            command.Parameters.AddWithValue("f", from.ToUniversalTime());

            if (to is { } until)
            {
                command.Parameters.AddWithValue("t", until.ToUniversalTime());
            }

            List<long> inserts = [], updates = [], deletes = [];
            await using NpgsqlDataReader reader = await command.ExecuteReaderAsync(cancellation).ConfigureAwait(false);

            while (await reader.ReadAsync(cancellation).ConfigureAwait(false))
            {
                (reader.IsDBNull(1) ? inserts : reader.IsDBNull(2) ? deletes : updates).Add(reader.GetInt64(0));
            }

            all.Add(new BranchDifferences(layer.Index, inserts, updates, deletes));
        }

        return all;
    }

    /// <summary>The conflicts the last reconcile found.</summary>
    /// <param name="layers">The service's tables.</param>
    /// <param name="version">The version.</param>
    /// <param name="cancellation">Cancellation.</param>
    /// <returns>Them, a layer at a time.</returns>
    public async Task<IReadOnlyList<BranchReconciled>> ConflictsAsync(
        IReadOnlyList<BranchLayer> layers, Guid version, CancellationToken cancellation)
    {
        ArgumentNullException.ThrowIfNull(layers);
        List<BranchReconciled> all = [];
        await using NpgsqlConnection connection = await _dataSource.OpenConnectionAsync(cancellation).ConfigureAwait(false);

        foreach (BranchLayer layer in layers)
        {
            all.Add(new BranchReconciled(
                layer.Index, await ConflictsAsync(connection, null, layer.Table, version, cancellation).ConfigureAwait(false)));
        }

        return all;
    }

    private static async Task<List<BranchConflict>> ConflictsAsync(
        NpgsqlConnection connection, NpgsqlTransaction? transaction, LayerDefinition t, Guid version, CancellationToken cancellation)
    {
        await using NpgsqlCommand command = new(
            $"select objectid, conflict, by_attribute, inspected, note from {Companion(t)} "
            + "where version = @v and live and conflict is not null order by objectid", connection, transaction);
        command.Parameters.AddWithValue("v", version);
        List<BranchConflict> conflicts = [];
        await using NpgsqlDataReader reader = await command.ExecuteReaderAsync(cancellation).ConfigureAwait(false);

        while (await reader.ReadAsync(cancellation).ConfigureAwait(false))
        {
            conflicts.Add(new BranchConflict(
                reader.GetInt64(0), reader.GetString(1), reader.GetBoolean(2), reader.GetBoolean(3), reader.GetString(4)));
        }

        return conflicts;
    }

    /// <summary>Marks conflicts looked at, or not, with a note.</summary>
    /// <param name="layer">The table.</param>
    /// <param name="version">The version.</param>
    /// <param name="notes">A feature's note by its object id, null leaving the note as it is; or null for every conflict of the table.</param>
    /// <param name="inspected">Looked at, or not.</param>
    /// <param name="cancellation">Cancellation.</param>
    /// <returns>How many were marked.</returns>
    public async Task<int> InspectAsync(
        LayerDefinition layer, Guid version, IReadOnlyDictionary<long, string?>? notes, bool inspected, CancellationToken cancellation)
    {
        ArgumentNullException.ThrowIfNull(layer);
        await using NpgsqlCommand command = _dataSource.CreateCommand(
            notes is null
                ? $"update {Companion(layer)} set inspected = @i where version = @v and live and conflict is not null"
                : $"update {Companion(layer)} b set inspected = @i, note = coalesce(n.note, b.note) "
                    + "from unnest(@ids, @notes) as n(id, note) where b.version = @v and b.live and b.conflict is not null and b.objectid = n.id");
        command.Parameters.AddWithValue("v", version);
        command.Parameters.AddWithValue("i", inspected);

        if (notes is not null)
        {
            command.Parameters.AddWithValue("ids", notes.Keys.ToArray());
            command.Parameters.Add(new NpgsqlParameter("notes", NpgsqlDbType.Array | NpgsqlDbType.Text) { Value = notes.Values.ToArray() });
        }

        return await command.ExecuteNonQueryAsync(cancellation).ConfigureAwait(false);
    }

    /// <summary>Gives a version back features it had deleted and the default had changed.</summary>
    /// <param name="layers">The service's tables.</param>
    /// <param name="version">The version.</param>
    /// <param name="rows">The features, by layer index.</param>
    /// <param name="cancellation">Cancellation.</param>
    /// <returns>How many came back.</returns>
    public async Task<int> RestoreAsync(
        IReadOnlyList<BranchLayer> layers, Guid version, IReadOnlyDictionary<int, IReadOnlyList<long>> rows, CancellationToken cancellation)
    {
        ArgumentNullException.ThrowIfNull(layers);
        ArgumentNullException.ThrowIfNull(rows);
        await using NpgsqlConnection connection = await _dataSource.OpenConnectionAsync(cancellation).ConfigureAwait(false);
        await using NpgsqlTransaction transaction = await connection.BeginTransactionAsync(cancellation).ConfigureAwait(false);
        int restored = 0;

        foreach (BranchLayer layer in layers)
        {
            if (!rows.TryGetValue(layer.Index, out IReadOnlyList<long>? ids))
            {
                continue;
            }

            LayerDefinition t = layer.Table;
            BranchMoments stands = await LockHeadAsync(connection, transaction, t, version, cancellation).ConfigureAwait(false);
            const string Named = "b.version = @v and b.live and b.kind = 'delete' and b.conflict = 'deleteUpdate' and b.objectid = any(@ids)";

            // Two statements: the one that replaces a row cannot see, in the unique index, that the row it replaces has gone.
            await using NpgsqlCommand find = new(
                $"with gone as (update {Companion(t)} b set live = false where {Named} returning b.seq) select coalesce(array_agg(seq), '{{}}') from gone",
                connection, transaction);
            find.Parameters.AddWithValue("v", version);
            find.Parameters.AddWithValue("ids", ids.ToArray());
            long[] gone = (long[])(await find.ExecuteScalarAsync(cancellation).ConfigureAwait(false))!;

            await using NpgsqlCommand back = new(
                $"""
                 insert into {Companion(t)} (version, objectid, kind, attributes, geom, conflict, by_attribute, inspected, note)
                 select g.version, g.objectid, 'update', h.attributes, h.geom, g.conflict, g.by_attribute, g.inspected, g.note
                 from {Companion(t)} g join {History(t)} h on h.objectid = g.objectid
                   and h.gdb_from_date <= @m and (h.gdb_to_date is null or h.gdb_to_date > @m)
                 where g.seq = any(@gone)
                 """, connection, transaction);
            back.Parameters.AddWithValue("gone", gone);
            back.Parameters.AddWithValue("m", stands.Common);
            restored += await back.ExecuteNonQueryAsync(cancellation).ConfigureAwait(false);
        }

        await transaction.CommitAsync(cancellation).ConfigureAwait(false);
        return restored;
    }

    private static async Task ForgetReplacedAsync(
        NpgsqlConnection connection, NpgsqlTransaction transaction, LayerDefinition t, Guid version, CancellationToken cancellation)
    {
        await RunAsync(connection, transaction,
            $"delete from {Companion(t)} where version = '{version:D}' and (not live or kind = 'gone')", cancellation).ConfigureAwait(false);
        await PostGisAttachmentStore.ForgetReplacedAsync(connection, transaction, t, version, cancellation).ConfigureAwait(false);
    }

    /// <summary>Opens an edit session: from here, what an edit replaces is kept, so it can be undone.</summary>
    /// <param name="layers">The service's tables.</param>
    /// <param name="version">The version.</param>
    /// <param name="cancellation">Cancellation.</param>
    /// <returns>The moment it opened.</returns>
    public Task<DateTimeOffset> OpenSessionAsync(IReadOnlyList<BranchLayer> layers, Guid version, CancellationToken cancellation) =>
        SessionAsync(layers, version, async (connection, transaction, t, now) =>
        {
            await ForgetReplacedAsync(connection, transaction, t, version, cancellation).ConfigureAwait(false);
            await RunAsync(connection, transaction,
                $"update {Companion(t)} set session_at = {Moment(now)} where version = '{version:D}' and kind = 'head'", cancellation).ConfigureAwait(false);
        }, cancellation);

    /// <summary>Closes an edit session, keeping what it did or throwing it away.</summary>
    /// <param name="layers">The service's tables.</param>
    /// <param name="version">The version.</param>
    /// <param name="save">Whether to keep it.</param>
    /// <param name="cancellation">Cancellation.</param>
    /// <returns>The moment it closed.</returns>
    public Task<DateTimeOffset> CloseSessionAsync(IReadOnlyList<BranchLayer> layers, Guid version, bool save, CancellationToken cancellation) =>
        SessionAsync(layers, version, async (connection, transaction, t, _) =>
        {
            if (!save)
            {
                await UndoAsync(connection, transaction, t, version, null, cancellation).ConfigureAwait(false);
            }

            await ForgetReplacedAsync(connection, transaction, t, version, cancellation).ConfigureAwait(false);
            await RunAsync(connection, transaction,
                $"update {Companion(t)} set session_at = null where version = '{version:D}' and kind = 'head'", cancellation).ConfigureAwait(false);
        }, cancellation);

    /// <summary>Undoes what the open session did after a moment.</summary>
    /// <param name="layers">The service's tables.</param>
    /// <param name="version">The version.</param>
    /// <param name="after">The moment.</param>
    /// <param name="cancellation">Cancellation.</param>
    /// <returns>When it was done.</returns>
    public Task<DateTimeOffset> UndoAfterAsync(
        IReadOnlyList<BranchLayer> layers, Guid version, DateTimeOffset after, CancellationToken cancellation) =>
        SessionAsync(layers, version, (connection, transaction, t, _) =>
            UndoAsync(connection, transaction, t, version, after, cancellation), cancellation);

    /// <summary>Takes out every change after a moment, and gives each feature its last change before it.</summary>
    /// <remarks>Never past the session's start, and nothing with no session open: only a session's edits keep what they replace.</remarks>
    private static async Task UndoAsync(
        NpgsqlConnection connection, NpgsqlTransaction transaction, LayerDefinition t, Guid version, DateTimeOffset? after, CancellationToken cancellation)
    {
        await RunAsync(connection, transaction,
            $"delete from {Companion(t)} b using {Companion(t)} h where h.version = '{version:D}' and h.kind = 'head' and h.session_at is not null "
            + $"and b.version = h.version and b.kind <> 'head' and b.at > {(after is { } at ? $"greatest({Moment(at)}, h.session_at)" : "h.session_at")}",
            cancellation).ConfigureAwait(false);
        await RunAsync(connection, transaction,
            $"update {Companion(t)} b set live = true where b.version = '{version:D}' and b.kind <> 'head' and not b.live "
            + $"and not exists (select 1 from {Companion(t)} n where n.version = b.version and n.objectid = b.objectid and n.kind <> 'head' and n.seq > b.seq)",
            cancellation).ConfigureAwait(false);
        await PostGisAttachmentStore.UndoAsync(connection, transaction, t, version, after, cancellation).ConfigureAwait(false);
    }

    private async Task<DateTimeOffset> SessionAsync(
        IReadOnlyList<BranchLayer> layers, Guid version, Func<NpgsqlConnection, NpgsqlTransaction, LayerDefinition, DateTimeOffset, Task> each,
        CancellationToken cancellation)
    {
        ArgumentNullException.ThrowIfNull(layers);
        await using NpgsqlConnection connection = await _dataSource.OpenConnectionAsync(cancellation).ConfigureAwait(false);
        await using NpgsqlTransaction transaction = await connection.BeginTransactionAsync(cancellation).ConfigureAwait(false);

        foreach (BranchLayer layer in layers)
        {
            await LockHeadAsync(connection, transaction, layer.Table, version, cancellation).ConfigureAwait(false);
        }

        await using NpgsqlCommand clock = new("select clock_timestamp()", connection, transaction);
        DateTimeOffset now = new(DateTime.SpecifyKind((DateTime)(await clock.ExecuteScalarAsync(cancellation).ConfigureAwait(false))!, DateTimeKind.Utc));

        foreach (BranchLayer layer in layers)
        {
            await each(connection, transaction, layer.Table, now).ConfigureAwait(false);
        }

        await transaction.CommitAsync(cancellation).ConfigureAwait(false);
        return now;
    }

    /// <summary>Removes a version from every table: its view and its changes.</summary>
    /// <param name="layers">The service's tables.</param>
    /// <param name="version">The version.</param>
    /// <param name="cancellation">Cancellation.</param>
    /// <returns>When it is done.</returns>
    public async Task DeleteAsync(IReadOnlyList<BranchLayer> layers, Guid version, CancellationToken cancellation)
    {
        ArgumentNullException.ThrowIfNull(layers);
        await using NpgsqlConnection connection = await _dataSource.OpenConnectionAsync(cancellation).ConfigureAwait(false);
        await using NpgsqlTransaction transaction = await connection.BeginTransactionAsync(cancellation).ConfigureAwait(false);

        foreach (BranchLayer layer in layers)
        {
            await RunAsync(connection, transaction,
                $"drop view if exists {View(layer.Table, version)}, {View(layer.Table, version, saved: true)}", cancellation).ConfigureAwait(false);
            await using NpgsqlCommand kept = new("select to_regclass(@c) is not null", connection, transaction);
            kept.Parameters.AddWithValue("c", Companion(layer.Table));

            if (await kept.ExecuteScalarAsync(cancellation).ConfigureAwait(false) is true)
            {
                await RunAsync(connection, transaction,
                    $"delete from {Companion(layer.Table)} where version = '{version:D}'", cancellation).ConfigureAwait(false);
            }

            await PostGisAttachmentStore.DeleteVersionAsync(connection, transaction, layer.Table, version, cancellation).ConfigureAwait(false);
        }

        await transaction.CommitAsync(cancellation).ConfigureAwait(false);
    }

    /// <summary>Takes versioning off a table that no version is on: its companion and its function.</summary>
    /// <param name="layer">The table.</param>
    /// <param name="cancellation">Cancellation.</param>
    /// <returns>When it is done.</returns>
    public async Task RemoveAsync(LayerDefinition layer, CancellationToken cancellation)
    {
        ArgumentNullException.ThrowIfNull(layer);
        await using NpgsqlConnection connection = await _dataSource.OpenConnectionAsync(cancellation).ConfigureAwait(false);
        await using NpgsqlTransaction transaction = await connection.BeginTransactionAsync(cancellation).ConfigureAwait(false);
        await DropViewsAsync(connection, transaction, layer.SchemaName, layer.TableName, cancellation).ConfigureAwait(false);

        // The history's function goes back to one that asks the companion nothing, before there is none to ask.
        if (await PostGisFeatureHistory.IsOnAsync(connection, layer, cancellation).ConfigureAwait(false))
        {
            await RunAsync(connection, transaction, PostGisFeatureHistory.FunctionSqlFor(layer, null), cancellation).ConfigureAwait(false);
        }

        await RunAsync(connection, transaction, PostGisAttachmentStore.DropBranchesSql(layer), cancellation).ConfigureAwait(false);
        await RunAsync(connection, transaction, $"drop table if exists {Companion(layer)}", cancellation).ConfigureAwait(false);
        await RunAsync(connection, transaction, $"drop function if exists {Function(layer)}()", cancellation).ConfigureAwait(false);
        await transaction.CommitAsync(cancellation).ConfigureAwait(false);
    }

    /// <summary>
    /// Drops the views a table's versions are read through, before the table is changed, moved or dropped. They are made
    /// again when a version is next read (<see cref="EnsureAsync"/>).
    /// </summary>
    /// <param name="connection">The connection.</param>
    /// <param name="transaction">The transaction the change is made in.</param>
    /// <param name="schema">The table's schema.</param>
    /// <param name="table">The table.</param>
    /// <param name="cancellation">Cancellation.</param>
    /// <returns>How many there were.</returns>
    public static async Task<int> DropViewsAsync(
        NpgsqlConnection connection, NpgsqlTransaction? transaction, string schema, string table, CancellationToken cancellation)
    {
        ArgumentNullException.ThrowIfNull(connection);
        List<string> views = [];

        await using (NpgsqlCommand find = new(
            """
            select distinct format('%I.%I', n.nspname, v.relname)
            from pg_depend d
            join pg_rewrite r on r.oid = d.objid and d.classid = 'pg_rewrite'::regclass
            join pg_class v on v.oid = r.ev_class and v.relkind = 'v'
            join pg_namespace n on n.oid = v.relnamespace
            where d.refclassid = 'pg_class'::regclass and d.refobjid = to_regclass(format('%I.%I', @s::text, @t::text))
            """, connection, transaction))
        {
            find.Parameters.AddWithValue("s", schema);
            find.Parameters.AddWithValue("t", table + Suffix);
            await using NpgsqlDataReader reader = await find.ExecuteReaderAsync(cancellation).ConfigureAwait(false);

            while (await reader.ReadAsync(cancellation).ConfigureAwait(false))
            {
                views.Add(reader.GetString(0));
            }
        }

        foreach (string view in views)
        {
            await RunAsync(connection, transaction, $"drop view if exists {view}", cancellation).ConfigureAwait(false);
        }

        return views.Count;
    }

    private static async Task RunAsync(
        NpgsqlConnection connection, NpgsqlTransaction? transaction, string sql, CancellationToken cancellation)
    {
        await using NpgsqlCommand command = new(sql, connection, transaction) { CommandTimeout = 0 };
        await command.ExecuteNonQueryAsync(cancellation).ConfigureAwait(false);
    }
}
