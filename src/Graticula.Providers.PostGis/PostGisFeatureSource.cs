using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Runtime.CompilerServices;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using Graticula.Catalog;
using Graticula.Features;
using System.Diagnostics;
using Graticula.Diagnostics;
using Graticula.Geometries;
using Npgsql;
using NpgsqlTypes;

namespace Graticula.Providers.PostGis;

/// <summary>
/// Reads features from a PostGIS table.
/// </summary>
/// <remarks>
/// <para>
/// <b>The bounding box is pushed down, and that is the whole point.</b>
/// ADR-003 §6a puts provider pushdown above our own primitives and above the
/// adopted engine, because <c>benchmarks/mvt-generation</c> finding 11 measured a
/// z16 tile reading <b>201,580 vertices to emit 2,080</b> — four administrative
/// polygons overlap every tile in the city, so a tile's cost floor is set by the
/// largest geometry near it rather than by its content. The governing rule is
/// that <em>the cheapest geometry operation is the one that never crosses the
/// wire</em>.
/// </para>
/// <para>
/// <b>Rows stream.</b> Nothing is materialised, because A-037 measured
/// allocation as the binding constraint and a list of features is a second copy
/// of everything for no benefit.
/// </para>
/// <para>
/// <b>Clipping is not done here.</b> A feature query returns whole geometries —
/// the caller asked for features intersecting a box, and a national outline that
/// intersects it genuinely does. Q-56's three tiers govern the oversized case,
/// and clipping belongs to the tile path where the output is a picture.
/// </para>
/// </remarks>
public sealed class PostGisFeatureSource
    : IFeatureSource, IFeatureVersions, IGeometryStatistics, IFeatureSummaries, IDatabaseCacheValidator
{
    private readonly NpgsqlDataSource _dataSource;

    /// <summary>What this service allows one statement, or null for the pool's own bound.</summary>
    private readonly TimeSpan? _statementTimeout;

    /// <summary>
    /// A command on this layer's pool, bounded by what its service allows.
    /// </summary>
    /// <param name="sql">The statement.</param>
    /// <remarks>
    /// <para>
    /// <b>Every command in this class comes through here, and that is the point.</b> A
    /// per-service statement bound applied at six of seven call sites is a bound an operator
    /// believes in and does not have.
    /// </para>
    /// <para>
    /// <b>Client-driven, on top of a server-side floor that cannot be opted out of.</b>
    /// ADR-007 §4.8's fixed 30-second <c>statement_timeout</c> is set in the connection options
    /// and stays: it is what protects the pool when this process is the thing that has stopped
    /// responding. What this adds is the lowering a service asks for, and Npgsql implements it by
    /// sending the backend a cancellation — real termination, not a client giving up on a query
    /// that keeps running.
    /// </para>
    /// <para>
    /// <b>Not a second pool per timeout, which was the other option and was measured against.</b>
    /// A server-side per-service value would mean a pool keyed by (connection string, timeout),
    /// so fifty services with fifty different bounds on one database would hold fifty pools —
    /// and §60 says a deployment of a thousand services must not be made to pay for a feature
    /// like this. A `SET` on a borrowed connection was measured as safe (Npgsql discards
    /// connection state on return to the pool, checked against this database rather than assumed)
    /// but it has to lead the command text, and a leading `SET` shifts which result set the
    /// reader opens on — a trap in the one code path that streams.
    /// </para>
    /// <para>
    /// <b>Since ADR-300 every command here does lead with a <c>SET</c></b> — the reader's name,
    /// <see cref="ReaderSession"/> — and the trap above was measured rather than repeated: Npgsql's
    /// reader passes over a statement that returns no rows, so a streamed, sequential read opens on
    /// the caller's <c>select</c> (<c>ReaderSessionTests</c>, 2026-11-16, against PostgreSQL 16 and
    /// Npgsql 9). The bound stays a command timeout for the reason above, not for this one.
    /// </para>
    /// </remarks>
    private NpgsqlCommand Command(string sql)
    {
        NpgsqlCommand command = _dataSource.CreateReaderCommand(sql);

        if (_statementTimeout is { } allowed && allowed > TimeSpan.Zero)
        {
            // Ceiling, and at least one second: Npgsql reads 0 as *no timeout*, so truncating
            // a half-second bound would turn the narrowest configuration into none at all. The
            // admin API refuses a sub-second value for exactly this reason — rounding one up is
            // giving a service more time than it asked for — so this floor only ever meets a
            // fractional second from a row written by hand.
            command.CommandTimeout = Math.Max(1, (int)Math.Ceiling(allowed.TotalSeconds));
        }

        return command;
    }
    private readonly LayerDefinition _layer;

    /// <summary>Creates a feature source over one layer.</summary>
    public PostGisFeatureSource(
        NpgsqlDataSource dataSource,
        LayerDefinition layer,
        TimeSpan? statementTimeout = null)
    {
        ArgumentNullException.ThrowIfNull(dataSource);
        ArgumentNullException.ThrowIfNull(layer);

        _dataSource = dataSource;
        _statementTimeout = statementTimeout;
        _layer = layer;
    }

    /// <inheritdoc/>
    public FeatureSchema SchemaFor(FeatureQuery query)
    {
        ArgumentNullException.ThrowIfNull(query);
        return query.Fields.Count == 0 ? FeatureSchema.Empty : new FeatureSchema(query.Fields);
    }

    /// <inheritdoc/>
    public async IAsyncEnumerable<Feature> ReadAsync(
        FeatureQuery query,
        [EnumeratorCancellation] CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(query);

        FeatureSchema schema = SchemaFor(query);

        await using NpgsqlCommand command = Command(BuildSql(query, schema));
        Bind(command, query);

        // SequentialAccess: read each column once, in order, without buffering
        // the whole row. Geometry is the last column and the large one, so this
        // is the difference between holding one row and holding one geometry.
        // <b>D-30's instrumentation, and it costs a null check when it is
        // off.</b> No stopwatch is started and no timestamp is read unless a
        // trace is running — see QueryTrace, and the four wrong harnesses
        // that made "the measurement must not change the thing" a rule here.
        QueryTrace? trace = QueryTrace.Current;

        long mark = trace is null ? 0 : Stopwatch.GetTimestamp();

        await using NpgsqlDataReader reader = await command
            .ExecuteReaderAsync(System.Data.CommandBehavior.SequentialAccess, cancellationToken)
            .ConfigureAwait(false);

        trace?.AddSql(Stopwatch.GetTimestamp() - mark);

        while (true)
        {
            if (trace is not null)
            {
                mark = Stopwatch.GetTimestamp();
            }

            bool more = await reader.ReadAsync(cancellationToken).ConfigureAwait(false);

            if (trace is not null)
            {
                trace.AddSql(Stopwatch.GetTimestamp() - mark);
                mark = Stopwatch.GetTimestamp();
            }

            if (!more)
            {
                break;
            }

            // Checked here rather than left to the driver. Rows already in the
            // receive buffer complete synchronously, so ReadAsync never reaches
            // an await and never observes the token — a client that disconnects
            // mid-stream would keep us working through whatever had arrived.
            // ADR-007 §4.9 says a disconnect cancels the query, and that has to
            // be true of the enumerator rather than only of the network wait.
            cancellationToken.ThrowIfCancellationRequested();

            // IsDBNull, not a null check on the value: the driver returns
            // DBNull.Value here, whose ToString() is the empty string — so a
            // null identity would have reached Feature's constructor and failed
            // there with "value cannot be an empty string", which tells an
            // operator nothing about which column is at fault. Caught by test.
            if (await reader.IsDBNullAsync(0, cancellationToken).ConfigureAwait(false))
            {
                throw new InvalidOperationException(
                    $"Layer '{_layer.Name}' has a row whose declared identity column "
                    + $"'{_layer.IdentityColumn}' is null. Identity is declared rather than "
                    + "inferred (Q-57), so a null there means the registration named the wrong "
                    + "column — guessing an identity would hide that.");
            }

            string id = reader.GetValue(0).ToString()!;

            object?[] values = new object?[schema.Count];
            for (int i = 0; i < schema.Count; i++)
            {
                int ordinal = i + 1;
                values[i] = await reader.IsDBNullAsync(ordinal, cancellationToken).ConfigureAwait(false)
                    ? null
                    : reader.GetValue(ordinal);
            }

            int geometryOrdinal = schema.Count + 1;
            Geometry? geometry = null;

            if (!await reader.IsDBNullAsync(geometryOrdinal, cancellationToken).ConfigureAwait(false))
            {
                // A row with no shape is allowed; dropping it would quietly
                // change the answer to a count.
                byte[] wkb = (byte[])reader.GetValue(geometryOrdinal);
                geometry = WkbReader.Read(wkb, query.KeepOrdinates, out _);
            }

            // <b>Everything since the row arrived is decode.</b> IsDBNull and
            // GetValue on a sequential reader complete synchronously once the
            // row is in the buffer, so this measures column materialisation and
            // WkbReader rather than any further wait. Vertices, not features:
            // a hundred parcels and a hundred national outlines are the same
            // row count and three orders of magnitude apart in work.
            trace?.AddDecode(
                Stopwatch.GetTimestamp() - mark,
                geometry is null ? 0 : GeometryMeasures.CoordinateCount(geometry));

            Geometry? centroid = null;

            if (query.ReturnCentroid && !await reader.IsDBNullAsync(geometryOrdinal + 1, cancellationToken).ConfigureAwait(false))
            {
                centroid = WkbReader.Read((byte[])reader.GetValue(geometryOrdinal + 1), GeometryOrdinates.None, out _);
            }

            yield return new Feature(id, geometry, schema, values) { Centroid = centroid };
        }
    }

    /// <inheritdoc/>
    /// <remarks>
    /// <para>
    /// <b>`xmin`, because PostgreSQL maintains it and we do not — D-186.</b> Every row carries
    /// the transaction id that last wrote it, whoever wrote it: this server, QGIS, a script, a
    /// DBA at a psql prompt. [ADR-005](../../docs/adr/ADR-005-api-architecture.md) §3.8 rules
    /// out a scheme built on our own record of events for exactly that reason, and `xmin`
    /// needs no DDL, so it works on a registered source where we have no rights to add a
    /// column.
    /// </para>
    /// <para>
    /// <b>`xmin` wraps, and it does not matter here.</b> It is 32 bits and PostgreSQL reuses
    /// it after two billion transactions. What this version is compared against is a value the
    /// client read moments earlier in the same session; a wrap between the read and the write
    /// would need two billion transactions in that window. What a wrap cannot do is make two
    /// *different* row states compare equal within one edit, which is the only property being
    /// relied on.
    /// </para>
    /// <para>
    /// <b>A layer with no integer identity has no version.</b> Editing already requires one --
    /// `ApplyAsync` refuses a layer it cannot address -- so null here is the same absence
    /// said earlier.
    /// </para>
    /// </remarks>
    public async Task<string?> VersionOfAsync(long identity, CancellationToken cancellationToken)
    {
        // A geodatabase class is not edited here (ADR-389), and its rows are a subquery's, which have no version.
        if (_layer.IntegerIdentityColumn is not { } column || _layer.Geodatabase is not null)
        {
            return null;
        }

        await using NpgsqlConnection connection =
            await _dataSource.OpenReaderConnectionAsync(cancellationToken).ConfigureAwait(false);

        await using NpgsqlCommand command = connection.CreateCommand();

        command.CommandText =
            $"select xmin::text from {_layer.QuotedTable} "
            + $"where {LayerDefinition.Quote(column)} = @id";

        command.Parameters.AddWithValue("id", identity);

        return await command.ExecuteScalarAsync(cancellationToken).ConfigureAwait(false)
            as string;
    }

    /// <inheritdoc/>
    /// <remarks>
    /// <para>
    /// <b>One round trip for all three figures, because two would cost more than the thing they
    /// bound.</b> Measured 2026-09-09 on PostgreSQL 16.4: <b>0.72 ms</b> for one layer (range
    /// 0.58–1.03) and <b>7.16 ms</b> for fifty layers asked about in a single statement — 0.14 ms
    /// each. Against the composition preview this bounds, that is <b>1.8%</b> at either size.
    /// </para>
    /// <para>
    /// <b><c>pg_stats</c> rather than a sample of the table, and the alternative was measured
    /// rather than dismissed.</b> <c>tablesample system (1)</c> is cheaper and is wrong twice
    /// over: it samples <em>blocks</em>, so it returned NULL in 38 of 40 runs on a 250-row table
    /// and 13 of 40 on a 4,000-row one, and on a layer whose large geometries sit together in the
    /// heap its median read <b>6.0 vertices against a true 55.95</b>. A statistic that is
    /// confidently wrong about the case it exists for is worse than no statistic.
    /// </para>
    /// <para>
    /// <b><c>max</c> over an uncorrelated sub-select rather than a join</b>, so the result is one
    /// row whatever <c>pg_stats</c> holds. A partitioned table carries inherited statistics
    /// alongside its own and a join would return both, which is a second row this caller has no
    /// rule for.
    /// </para>
    /// <para>
    /// <b><c>pg_stats</c> is privilege-filtered by PostgreSQL itself</b> — it shows a column's
    /// statistics only to somebody who may read the column — so this cannot report what the
    /// credential is not allowed to see, and needs no filter of its own to say so.
    /// </para>
    /// <para>
    /// <b>A relation with no storage answers zero rather than raising.</b> Checked against this
    /// database rather than assumed: <c>pg_total_relation_size</c> on a view returns 0, so a view
    /// arrives here with no width and no size and the caller reads that as *no statistic*, which
    /// is the truth about a view.
    /// </para>
    /// </remarks>
    public async Task<GeometryWidth?> GeometryWidthAsync(CancellationToken cancellationToken)
    {
        // A table has no geometry to be wide (ADR-213), and no statistic is the truth about it.
        if (_layer.GeometryColumn is not { } geometryColumn)
        {
            return null;
        }

        const string Sql = """
            select
              c.reltuples,
              (select max(s.avg_width)
                 from pg_catalog.pg_stats s
                where s.schemaname = n.nspname
                  and s.tablename = c.relname
                  and s.attname = @geometry),
              pg_catalog.pg_total_relation_size(c.oid)
            from pg_class c
            join pg_namespace n on n.oid = c.relnamespace
            where n.nspname = @schema
              and c.relname = @table
              and c.relkind in ('r', 'v', 'm', 'f', 'p')
            """;

        await using NpgsqlCommand command = Command(Sql);
        command.Parameters.AddWithValue("schema", _layer.SchemaName);
        command.Parameters.AddWithValue("table", _layer.TableName);
        command.Parameters.AddWithValue("geometry", geometryColumn);

        await using NpgsqlDataReader reader =
            await command.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);

        if (!await reader.ReadAsync(cancellationToken).ConfigureAwait(false))
        {
            return null;
        }

        return new GeometryWidth(
            reader.GetFloat(0),
            reader.IsDBNull(1) ? null : reader.GetInt32(1),
            reader.IsDBNull(2) ? 0 : reader.GetInt64(2));
    }

    /// <inheritdoc/>
    /// <remarks>
    /// <para>
    /// <b>D-266, 2026-11-01: a table's version from PostgreSQL's cumulative statistics, with no scan of the table.</b>
    /// The table's inserted, updated and deleted row counters (<c>pg_stat_user_tables</c>), its file node, and the two
    /// times the statistics were last reset — the database's and the background writer's. Measured on PostgreSQL 16.10,
    /// a cluster of its own: every insert, update and delete moves it, and so does an insert that was rolled back or an
    /// update of no rows (a needless miss, never a stale hit); <c>TRUNCATE</c> moves the file node; resetting the table's
    /// counters or the database's moves the database's reset time; a crash, which throws the statistics away and starts
    /// the counters again from zero, moves the background writer's; <c>ANALYZE</c>, <c>VACUUM</c> and a clean restart
    /// move nothing, so a browser's copy survives them.
    /// </para>
    /// <para>
    /// <b>It is late by up to ten seconds, and that is its whole price.</b> A backend sends its counts when it goes
    /// idle, at most once a second; a write within a second of its last send waits for the idle timeout — measured
    /// 10.0 s, five of five — and a writer that keeps running statements sends within about a second (0.95–0.97 s). A
    /// revalidation in that window is told 304 and keeps its copy one lifetime more. So a read-only layer's answer can
    /// be stale by its lifetime plus ten seconds, where without a validator it was its lifetime; a layer somebody can edit
    /// is <c>no-store</c> and never asks (V-56).
    /// </para>
    /// <para>
    /// <b>No version where the statistics cannot be trusted to move</b>: a standby, which does not count the writes it
    /// replays; <c>track_counts</c> off; and anything that is not one plain table — a view, a materialised view, a foreign
    /// table, a partitioned or inherited one, whose rows another relation's counters would carry. And null rather than an
    /// error when the read fails, because a validator that cannot be had only costs the caller a full answer.
    /// </para>
    /// </remarks>
    public async Task<string?> CacheValidatorAsync(CancellationToken cancellationToken)
    {
        // A versioned class's edits move its delta tables' counters, not the table's (ADR-389).
        if (_layer.Geodatabase is { Rows: GeodatabaseRows.Versioned })
        {
            return null;
        }

        const string Sql = """
            select case when pg_catalog.pg_is_in_recovery()
                          or pg_catalog.current_setting('track_counts') <> 'on' then null
                        else concat_ws(':', pg_catalog.pg_relation_filenode(c.oid), s.n_tup_ins, s.n_tup_upd, s.n_tup_del,
                                       coalesce(d.stats_reset::text, '-'), coalesce(b.stats_reset::text, '-'))
                   end
              from pg_catalog.pg_class c
              join pg_catalog.pg_namespace n on n.oid = c.relnamespace
              join pg_catalog.pg_stat_user_tables s on s.relid = c.oid
              join pg_catalog.pg_stat_database d on d.datname = pg_catalog.current_database()
              cross join pg_catalog.pg_stat_bgwriter b
             where n.nspname = @schema
               and c.relname = @table
               and c.relkind = 'r'
               and not c.relhassubclass
            """;

        try
        {
            await using NpgsqlCommand command = Command(Sql);
            command.Parameters.AddWithValue("schema", _layer.SchemaName);
            command.Parameters.AddWithValue("table", _layer.TableName);

            return await command.ExecuteScalarAsync(cancellationToken).ConfigureAwait(false) as string;
        }
        catch (PostgresException)
        {
            return null;
        }
    }

    private string BuildSql(FeatureQuery query, FeatureSchema schema)
    {
        // Every identifier below was validated by LayerDefinition's constructor
        // and is quoted here as well. Identifiers cannot be bound as parameters,
        // so this is the one place interpolation is unavoidable — the two checks
        // together are what make it provably safe rather than carefully written.
        StringBuilder sql = new();

        sql.Append("select ");

        if (query.Distinct)
        {
            // <b>distinct on the requested fields, with the identity excluded
            // from the comparison.</b> Selecting the identity too would make
            // every row distinct by construction and the parameter a no-op that
            // looked like it worked. ArcGIS requires returnGeometry=false with
            // this for the same reason, and the parser enforces it.
            sql.Append("distinct on (")
               .Append(string.Join(", ", schema.Names.Select(LayerDefinition.Quote)))
               .Append(") ");
        }

        sql.Append(LayerDefinition.Quote(_layer.IdentityColumn));

        foreach (string field in schema.Names)
        {
            sql.Append(", ").Append(LayerDefinition.Quote(field));
        }

        // ST_AsBinary explicitly rather than relying on the driver's type
        // handling: WkbReader is verified against exactly this output, and a
        // silent switch to EWKB or to a driver-materialised geometry would move
        // the read path out from under its tests.
        //
        // Omitted entirely when the client did not ask for a shape. For a layer
        // of large polygons that is the difference between an attribute table
        // and a download, and it is the single cheapest thing a client can do
        // to make a grid view fast.
        //
        // <b>A table answers every row without one</b>, whatever was asked — ADR-213, and ArcGIS's own
        // answer to returnGeometry=true on a table, measured against Esri's sample server.
        if (query.IncludeGeometry && !_layer.IsTable)
        {
            sql.Append(", st_asbinary(").Append(OutputGeometry(query)).Append(')');
        }
        else
        {
            sql.Append(", null::bytea");
        }

        // returnCentroid: a point inside the shape, after the geometry so the sequential reader meets it last.
        if (query.ReturnCentroid)
        {
            sql.Append(_layer.IsTable
                ? ", null::bytea"
                : $", st_asbinary(st_pointonsurface({OutputGeometry(query)}))");
        }

        sql.Append(" from ").Append(From(query));

        AppendWhere(sql, query);

        AppendOrderAndPaging(sql, query, schema);

        return sql.ToString();
    }

    /// <summary>
    /// The geometry as it should leave the database: reprojected, generalised
    /// and rounded, in that order.
    /// </summary>
    /// <remarks>
    /// <para>
    /// <b>The order is not arbitrary.</b> <c>maxAllowableOffset</c> is specified
    /// in the <em>output</em> reference — ArcGIS says so — so transforming after
    /// simplifying would apply a tolerance measured in degrees to metres, or the
    /// reverse, and be wrong by a factor of a hundred thousand. Rounding last,
    /// because rounding first would give the simplifier a shape the caller never
    /// had.
    /// </para>
    /// <para>
    /// <b>Every step is skipped when it was not asked for</b>, so an ordinary
    /// query still compiles to a bare <c>st_asbinary(geom)</c> and nothing about
    /// the fast path changed.
    /// </para>
    /// </remarks>
    private string OutputGeometry(FeatureQuery query)
    {
        string expression = LayerDefinition.Quote(Geometry);

        if (query.OutSrid is { } srid && srid != _layer.Srid)
        {
            expression = $"st_transform({expression}, {srid.ToString(CultureInfo.InvariantCulture)})";
        }
        else if (query.OutWkt is { Length: > 0 })
        {
            // <b>A parameter, and the one place in this expression that has to be.</b> Every
            // other value here is a number this server produced; a written reference is text a
            // caller supplied, and interpolating it would put their string in the statement.
            //
            // <b>`ST_Transform(geom, text)` needs no row in `spatial_ref_sys`</b> — PostGIS
            // 3.4, measured 2026-09-06 against the code path beside it: the same coordinates to
            // the last digit as `ST_Transform(geom, 5254)`. The geometry it returns carries SRID
            // 0, which is why a document describing it says `wkt` rather than `wkid`.
            expression = $"st_transform({expression}, @outwkt)";
        }

        if (query.MaxAllowableOffset is > 0)
        {
            // Preserve-topology, not the plain simplifier: ST_Simplify can turn
            // a polygon into something self-intersecting, and a client asked for
            // a smaller shape rather than an invalid one.
            expression = $"st_simplifypreservetopology({expression}, @tolerance)";
        }

        if (query.Precision is >= 0)
        {
            expression = $"st_reduceprecision({expression}, @grid)";
        }

        return expression;
    }

    /// <summary>The reference the caller's filter geometry is in.</summary>
    /// <summary>The geometry column, which a table does not have.</summary>
    /// <remarks>
    /// <b>Thrown rather than answered with nothing</b>: every caller is about to put the column into SQL, and a face that
    /// let a spatial filter or an extent through to a table has already said something to its client that is not true
    /// (ADR-213). The ArcGIS face drops a table's spatial filter before it gets here, as ArcGIS does.
    /// </remarks>
    private string Geometry => _layer.ShapeColumn ?? throw new InvalidOperationException(
        $"'{_layer.Name}' is a table and has no geometry to filter, measure or draw (ADR-213).");

    private int FilterSrid(FeatureQuery query) => query.FilterSrid ?? _layer.Srid;

    /// <summary>An SRID as a SQL literal — an int, so it cannot be anything else.</summary>
    private static string Literal(int srid) => srid.ToString(CultureInfo.InvariantCulture);

    /// <summary>
    /// Wraps a filter geometry expression in a transform when the caller's
    /// reference differs from the layer's, and leaves it untouched when it does not.
    /// </summary>
    /// <remarks>
    /// <b>Untouched is the common case and worth keeping exactly as it was.</b>
    /// Wrapping every filter in <c>st_transform</c> unconditionally would put a
    /// projection call in the hot path of every bounding-box query to answer a
    /// question most of them are not asking, and PostGIS's planner does not always
    /// fold it away.
    /// </remarks>
    private string ToLayerReference(string expression, FeatureQuery query) =>
        FilterSrid(query) == _layer.Srid
            ? expression
            : $"st_transform({expression}, {Literal(_layer.Srid)})";

    /// <summary>Every filter this query carries, joined with <c>and</c>.</summary>
    private void AppendWhere(StringBuilder sql, FeatureQuery query) => AppendWhere(sql, query, top: true);

    /// <param name="sql">The statement so far.</param>
    /// <param name="query">The query.</param>
    /// <param name="top">
    /// Whether <see cref="FeatureQuery.Top"/> applies: false for the ranking it is computed from, which sees every
    /// feature the other filters keep. A clause here rather than in the read alone, so a count, an id list and an
    /// extent of a top-features query all count the same features the read returns.
    /// </param>
    private void AppendWhere(StringBuilder sql, FeatureQuery query, bool top)
    {
        List<string> clauses = [];

        // queryTopFeatures: the identities ranked within their group by the order asked, kept to the count. Every
        // name was checked against the layer's fields when the filter was read, and is quoted here by us.
        if (top && query.Top is { } filter)
        {
            string id = LayerDefinition.Quote(_layer.IdentityColumn);
            string order = filter.OrderBy.Count == 0
                ? id
                : string.Join(", ", filter.OrderBy.Select(k => k.Over(LayerDefinition.Quote(k.Field)) + (k.Descending ? " desc" : " asc")));
            StringBuilder ranked = new StringBuilder("select ").Append(id)
                .Append(", row_number() over (partition by ")
                .Append(string.Join(", ", filter.GroupBy.Select(LayerDefinition.Quote)))
                .Append(" order by ").Append(order).Append(", ").Append(id).Append(") as graticula_rank from ")
                .Append(From(query));
            AppendWhere(ranked, query, top: false);
            clauses.Add($"{id} in (select {id} from ({ranked}) graticula_ranked where graticula_rank <= @top_count)");
        }

        // <b>A table has no geometry, so a spatial filter on it tests nothing and is not applied — ADR-213.</b>
        // ArcGIS's own answer, measured on Esri's sample server: ServiceRequest/FeatureServer/1 counts 8 rows with an
        // envelope and 8 without. Ignored here rather than at each face, because this is where a table is known to be
        // one and the faces build their queries without asking.
        bool spatial = !_layer.IsTable;

        if (spatial && query.BoundingBox is { } wide && Graticula.Features.WideFilters.IsWide(wide, FilterSrid(query), _layer.Srid))
        {
            // <b>The other way round for a box the layer's projection cannot hold</b>: see WideFilters. It reads every row,
            // and nearly every row is in such a box.
            clauses.Add($"st_transform({LayerDefinition.Quote(Geometry)}, {Literal(FilterSrid(query))}) "
                + $"&& st_makeenvelope(@minx, @miny, @maxx, @maxy, {Literal(FilterSrid(query))})");
        }
        else if (spatial && query.BoundingBox is not null)
        {
            // && is the index-backed bounding-box overlap operator. This is the
            // pushdown: the index answers it, and rows that fail never leave the
            // database.
            //
            // <b>The envelope is built in the caller's reference and transformed
            // into the layer's, never the other way round.</b> Transforming the
            // column would be correct and would discard the spatial index on every
            // row, which turns a bounding-box query into a full scan — the one
            // shape of this that must not be written.
            clauses.Add(
                $"{LayerDefinition.Quote(Geometry)} && {ToLayerReference(
                    $"st_makeenvelope(@minx, @miny, @maxx, @maxy, {Literal(FilterSrid(query))})",
                    query)}");
        }

        if (spatial && query.Spatial is { } relation)
        {
            clauses.Add(SpatialClause(relation, query));
        }

        if (spatial && query.HistoricMoment is null && StoredBox(query) is { } stored)
        {
            clauses.Add(stored);
        }

        if (query.Identities.Count > 0)
        {
            // = any(@ids) rather than an interpolated IN list: the ids are
            // values, so they bind, and one parameter carries any number of them
            // without rebuilding the statement for each distinct count.
            clauses.Add($"{LayerDefinition.Quote(_layer.IntegerIdentityColumn ?? _layer.IdentityColumn)} = any(@ids)");
        }

        if (query.Where is { Sql.Length: > 0 } where)
        {
            // <b>Interpolated, and that is safe here for one reason only.</b>
            // WhereClause rebuilt this string from a parsed expression tree:
            // the identifiers are our column names re-quoted by us, the
            // operators come from a fixed table, and every literal the caller
            // wrote is a bound parameter. None of the caller's text is in it.
            clauses.Add($"({where.Sql})");
        }

        if (clauses.Count > 0)
        {
            sql.Append(" where ").Append(string.Join(" and ", clauses));
        }
    }

    /// <summary>
    /// One of ArcGIS's nine relations, as PostGIS says it.
    /// </summary>
    /// <remarks>
    /// <para>
    /// <b>Every predicate gets the index operator in front of it.</b> PostGIS's
    /// <c>ST_Contains</c> and friends are index-accelerated only because they
    /// include a <c>&amp;&amp;</c> test internally — except <c>ST_Relate</c>,
    /// which does not, so an explicit one is prepended. Without it a DE-9IM
    /// query is a sequential scan over the whole table computing the most
    /// expensive predicate in the library.
    /// </para>
    /// <para>
    /// <b>A buffered filter buffers the <em>filter</em>, not the features.</b>
    /// <c>ST_DWithin</c> is the index-friendly way to say it and is what a
    /// distance query means; buffering every feature would be correct and
    /// unusable.
    /// </para>
    /// </remarks>
    private string SpatialClause(SpatialFilter spatial, FeatureQuery query)
    {
        string column = LayerDefinition.Quote(Geometry);

        // <b>The SRID is attached here, in SQL, and it has to be.</b> Plain WKB
        // carries no spatial reference, so a bound filter arrives as SRID 0 and
        // PostGIS refuses the comparison: "Operation on mixed SRID geometries".
        // The && operator does not check, which is the dangerous part — the
        // index-only relations answered happily while every real predicate
        // errored, so a partial implementation looked like a working one.
        //
        // The reference stamped on is the caller's, and ToLayerReference brings it
        // the rest of the way when the two differ.
        string filter = FilterReference(query);

        if (spatial.Distance <= 0 && Graticula.Features.WideFilters.IsWide(spatial.Geometry.Envelope, FilterSrid(query), _layer.Srid))
        {
            // The features are moved to a filter the layer's projection cannot hold: see WideFilters.
            column = $"st_transform({column}, {Literal(FilterSrid(query))})";
            filter = $"st_setsrid(st_geomfromwkb(@filter), {Literal(FilterSrid(query))})";
        }

        if (spatial.Distance > 0)
        {
            if (Graticula.Geometries.AxisOrder.IsGeographic(_layer.Srid))
            {
                // <b>On the ellipsoid, for a layer stored in degrees — 2026-09-15.</b> The distance
                // is metres and the layer's units are degrees, so the comparison is made in
                // `geography`, where PostGIS measures in metres. The cast defeats the geometry
                // index, so a box test goes in front of it: the filter widened by the distance in
                // degrees of latitude, and by that divided by the cosine of the furthest latitude
                // the widened box reaches, which is never narrower than the circle it has to hold.
                // Near a pole the cosine goes to nothing, the box to the whole band, and the query
                // to a scan — correct, and slower, where hardly anybody asks.
                return $"{column} && {GeographicWidening(filter)} "
                    + $"and st_dwithin({column}::geography, {filter}::geography, @distance)";
            }

            if (Graticula.Features.EngineRelations.IsWebMercator(_layer.Srid))
            {
                // <b>On the ellipsoid, for a layer in Web Mercator — D-653, ADR-364, owner decision 2026-12-23.</b> Web
                // Mercator's metres are metres only at the equator (a 3.5 km search around Ankara reached 2.7 km), so
                // the comparison is made in `geography`, as for a layer in degrees. The box in front of it keeps the
                // index: the filter widened by the distance stretched by the furthest latitude the box reaches, which
                // Mercator stretches every direction by alike. Edges are geodesics, as the engine path reads them.
                return $"{column} && {MercatorWidening(filter)} "
                    + $"and st_dwithin(st_transform({column}, 4326)::geography, st_transform({filter}, 4326)::geography, @distance)";
            }

            return $"st_dwithin({column}, {filter}, @distance)";
        }

        return spatial.Relation switch
        {
            // The bare index operator: bounding boxes only, which is what both
            // of these mean in a provider whose index is a box index.
            SpatialRelation.EnvelopeIntersects or SpatialRelation.IndexIntersects =>
                $"{column} && {filter}",

            SpatialRelation.Contains => $"{column} && {filter} and st_contains({column}, {filter})",
            SpatialRelation.Within => $"{column} && {filter} and st_within({column}, {filter})",
            SpatialRelation.Crosses => $"{column} && {filter} and st_crosses({column}, {filter})",
            SpatialRelation.Overlaps => $"{column} && {filter} and st_overlaps({column}, {filter})",
            SpatialRelation.Touches => $"{column} && {filter} and st_touches({column}, {filter})",

            // ST_Relate has no built-in index test, so it gets one here or it
            // scans the table.
            SpatialRelation.Relate =>
                $"{column} && {filter} and st_relate({column}, {filter}, @pattern)",

            _ => $"st_intersects({column}, {filter})",
        };
    }

    /// <summary>The bound filter geometry, in the layer's reference.</summary>
    private string FilterReference(FeatureQuery query) =>
        ToLayerReference($"st_setsrid(st_geomfromwkb(@filter), {Literal(FilterSrid(query))})", query);

    /// <summary>
    /// A filter in degrees widened by <c>@distance</c> metres, never narrower than the circle.
    /// </summary>
    private static string GeographicWidening(string filter)
    {
        const string DegreesOfLatitude = "(@distance / 111000.0)";

        return $"st_expand({filter}, {DegreesOfLatitude} / greatest(cos(radians(least(89.9, "
            + $"greatest(abs(st_ymin({filter})), abs(st_ymax({filter}))) + {DegreesOfLatitude}))), 0.001))";
    }

    /// <summary>
    /// A filter in Web Mercator widened by <c>@distance</c> metres on the ellipsoid, never narrower than the circle (D-653).
    /// </summary>
    /// <remarks>
    /// The filter is first cut along its geodesic edges every 10 km and moved back into Mercator, so the box holds an
    /// edge's bow toward the pole — the edges `geography` measures to. The distance is then stretched by Mercator's scale
    /// at the furthest latitude the box reaches, one over its cosine, which stretches every direction alike. Near a pole
    /// the cosine goes to nothing and the box to the whole square.
    /// </remarks>
    private static string MercatorWidening(string filter)
    {
        string bowed = $"st_transform(st_segmentize(st_transform({filter}, 4326)::geography, 10000)::geometry, 3857)";
        string furthest = $"least(89.9, degrees(atan(sinh(greatest(abs(st_ymin({bowed})), abs(st_ymax({bowed}))) / 6378137.0))) "
            + "+ @distance / 110574.0)";

        return $"st_expand({bowed}, @distance / greatest(cos(radians({furthest})), 0.001))";
    }

    /// <summary>The order, then the window.</summary>
    private void AppendOrderAndPaging(StringBuilder sql, FeatureQuery query, FeatureSchema schema)
    {
        // <b>distinct on demands that the order start with its own expressions</b>,
        // or PostgreSQL refuses the statement outright. The client's order, if
        // any, follows.
        if (query.Distinct)
        {
            sql.Append(" order by ")
               .Append(string.Join(", ", schema.Names.Select(LayerDefinition.Quote)));

            foreach (Graticula.Features.SortKey key in query.OrderBy)
            {
                sql.Append(", ").Append(key.Over(LayerDefinition.Quote(key.Field)))
                   .Append(key.Descending ? " desc" : " asc");
            }

            sql.Append(" limit @limit");

            if (query.Offset > 0)
            {
                sql.Append(" offset @offset");
            }

            return;
        }

        // <b>The client's order if it gave one, identity if it is paging, and
        // nothing otherwise.</b> Ordering costs a sort or an index scan that an
        // unordered read avoids, so it is not imposed on a plain first page —
        // but an offset without an order is meaningless, because the provider
        // may return rows in any order and page two can then repeat page one.
        if (query.OrderBy.Count > 0)
        {
            sql.Append(" order by ");

            for (int i = 0; i < query.OrderBy.Count; i++)
            {
                if (i > 0)
                {
                    sql.Append(", ");
                }

                // The field was checked against the layer's real columns before
                // it reached here, and is quoted as well — the same two-step
                // that makes the select list safe (ADR-008 §4.6).
                sql.Append(query.OrderBy[i].Over(LayerDefinition.Quote(query.OrderBy[i].Field)))
                   .Append(query.OrderBy[i].Descending ? " desc" : " asc");
            }

            /*
              <b>And the identity column last, unless the caller already named it —
              [D-21](../../docs/architecture-debt.md).</b> An order on a column that is not
              unique is not a total order: rows that tie may come back in any order, and
              *any order* is allowed to differ between two statements. So page two can
              repeat page one and skip what should have been on it, with every page
              individually correct.

              <b>Measured on `hosted/ci_many`, 600 rows over two `kind` values.</b> Six
              pages of ten ordered by `kind` returned **32 distinct rows of 60, with 28
              repeated** — the first page `[19, 25, 16, 1, 22, 7, 4, 13, 10, 28]` and the
              second `[43, 13, 7, 49, 16, 4, 25, 19, 10, 58]`, six of ten repeated. Ordering
              by `objectid` gave 60 of 60, and so did no ordering at all, which is the
              `else` branch below doing its job since 2026-08-18.

              <b>This is the same defect that branch fixed, one level in.</b> That one was
              *no order at all*; this one is *not enough order*, and it is the harder one to
              notice because the caller asked for an ordering and got one.

              <b>Skipped when the caller already ordered by identity</b>, because `order by
              objectid, objectid` is not wrong but is a sort key the planner has to read
              before discarding, and a client that orders by the key is the common case
              (it is what the ArcGIS SDK does).
            */
            bool tied = true;

            foreach (Graticula.Features.SortKey key in query.OrderBy)
            {
                if (string.Equals(key.Field, _layer.IdentityColumn, StringComparison.Ordinal))
                {
                    tied = false;
                    break;
                }
            }

            if (tied)
            {
                sql.Append(", ").Append(LayerDefinition.Quote(_layer.IdentityColumn));
            }
        }
        else
        {
            // <b>Every limited result is a page, including the first one — and this said
            // `else if (query.Offset > 0)` until 2026-08-18.</b> D-21 recorded that the
            // query "orders by identity when an offset is given", which was true and was
            // the defect: `resultOffset=0` is not "given", so the first page came back in
            // heap order and every later page came back in identity order. The two
            // orderings do not line up, so a client walking pages **deterministically**
            // skipped rows and repeated others.
            //
            // <b>Measured on the owner's server, 2026-08-18.</b> `hosted/tr_il` answered
            // objectids `[1, 33]` for offset 0 and `[2, 3]` for offset 1 — four times out
            // of four, so not a race. Three of ten layers did it; the seven that did not
            // were small enough that heap order happened to be identity order, which is
            // why this survived a conformance test that checks exactly this property.
            //
            // <b>The cost is a sort on every unordered query, and it is the right trade.</b>
            // A `limit` with no `order by` does not have a wrong order — it has no order,
            // and no order means the server returned an arbitrary subset and called it a
            // page. For a hosted layer the identity column is the primary key, so this is
            // an index scan rather than a sort. Where it is not indexed the planner does a
            // top-N sort, which is what an offset query has always paid here.
            sql.Append(" order by ").Append(LayerDefinition.Quote(_layer.IdentityColumn));
        }

        sql.Append(" limit @limit");

        if (query.Offset > 0)
        {
            sql.Append(" offset @offset");
        }
    }

    /// <summary>Binds every parameter the built SQL might mention.</summary>
    /// <remarks>
    /// <b>Bound from the query rather than from the SQL text.</b> Npgsql refuses
    /// a parameter the statement does not use, so each of these is added under
    /// exactly the condition that put its placeholder in the statement — the two
    /// lists are the same list, read twice, and keeping them in step is what
    /// this method is for.
    /// </remarks>
    /// <summary>
    /// The relation a query reads: the table, or the table as it was at the query's historic moment.
    /// </summary>
    /// <remarks>
    /// <b>One place, used by every read that takes a query</b> — features, counts, ids, extents and
    /// statistics — so a moment cannot be honoured by the page and ignored by the count beside it.
    /// ADR-078.
    /// </remarks>
    private string From(FeatureQuery query) =>
        query.HistoricMoment is null
            ? _layer.Geodatabase is null ? _layer.QuotedTable : PostGisGeodatabase.Named(_layer, "graticula_class")
            : PostGisFeatureHistory.AtMoment(_layer, MomentParameter, HistoricBox(query));

    /// <summary>
    /// The query's spatial filter as a box test on a stored <c>ST_GEOMETRY</c> column, so that its index is used and only the
    /// rows left are turned into geometries — ADR-389. Null for every other layer, and for a box the layer's projection
    /// cannot hold.
    /// </summary>
    private string? StoredBox(FeatureQuery query)
    {
        if (_layer.Geodatabase is not { StGeometry: true })
        {
            return null;
        }

        List<string> boxes = [];

        if (query.BoundingBox is { } box && !Graticula.Features.WideFilters.IsWide(box, FilterSrid(query), _layer.Srid))
        {
            boxes.Add(ToLayerReference($"st_makeenvelope(@minx, @miny, @maxx, @maxy, {Literal(FilterSrid(query))})", query));
        }

        if (query.Spatial is { } spatial
            && !Graticula.Features.WideFilters.IsWide(spatial.Geometry.Envelope, FilterSrid(query), _layer.Srid))
        {
            string filter = FilterReference(query);

            boxes.Add(
                spatial.Distance <= 0 ? filter
                : Graticula.Geometries.AxisOrder.IsGeographic(_layer.Srid) ? GeographicWidening(filter)
                : Graticula.Features.EngineRelations.IsWebMercator(_layer.Srid) ? MercatorWidening(filter)
                : $"st_expand({filter}, @distance)");
        }

        return boxes.Count == 0
            ? null
            : string.Join(" and ", boxes.Select(b => PostGisGeodatabase.Near(_layer, b)));
    }

    /// <summary>
    /// The query's spatial filter as a box test on the history's own geometry column, or null.
    /// </summary>
    /// <remarks>
    /// <para>
    /// <b>Measured before it was written — ADR-078 condition 6.</b> The relation a historic read
    /// returns rebuilds every column from the version's JSON, the geometry included, so a filter on
    /// it is a filter on a value computed per row: no index can answer it, and every version valid
    /// at the moment is rebuilt before one is tested. A million points on the arm64 datastore: a
    /// 20 km square answered in 26 ms today and 1.7 s at a moment, and counting the whole layer at
    /// the moment took the same 1.7 s — the rebuild was the cost, not the test.
    /// </para>
    /// <para>
    /// <b>So the box goes in front of the rebuild, on <c>h.geom</c>, where the GiST index is.</b>
    /// Every spatial clause this provider writes implies an overlap of boxes — each relation
    /// already puts <c>&amp;&amp;</c> in front of itself, and a distance implies the filter widened by
    /// it — so a version this test drops is one the full clause would have dropped. The full
    /// clause still runs on what is left, against the rebuilt geometry, unchanged.
    /// </para>
    /// </remarks>
    private string? HistoricBox(FeatureQuery query)
    {
        const string Column = "h.geom";
        List<string> boxes = [];

        // A table's history keeps no shape, and its query ignores a spatial filter (ADR-213).
        if (_layer.IsTable)
        {
            return null;
        }

        if (query.BoundingBox is not null)
        {
            boxes.Add($"{Column} && {ToLayerReference(
                $"st_makeenvelope(@minx, @miny, @maxx, @maxy, {Literal(FilterSrid(query))})", query)}");
        }

        if (query.Spatial is { } spatial)
        {
            string filter = FilterReference(query);

            boxes.Add(spatial.Distance > 0
                ? $"{Column} && {(Graticula.Geometries.AxisOrder.IsGeographic(_layer.Srid)
                    ? GeographicWidening(filter)
                    : $"st_expand({filter}, @distance)")}"
                : $"{Column} && {filter}");
        }

        return boxes.Count == 0 ? null : string.Join(" and ", boxes);
    }

    /// <summary>The name <see cref="From"/> binds the historic moment under.</summary>
    private const string MomentParameter = "historic_moment";

    private static void BindFilters(NpgsqlCommand command, FeatureQuery query)
    {
        if (query.Top is { } top)
        {
            command.Parameters.AddWithValue("top_count", (long)top.Count);
        }
        if (query.HistoricMoment is { } moment)
        {
            command.Parameters.Add(new NpgsqlParameter(MomentParameter, NpgsqlTypes.NpgsqlDbType.TimestampTz)
            {
                Value = moment.ToUniversalTime(),
            });
        }

        if (query.BoundingBox is { } box)
        {
            command.Parameters.AddWithValue("minx", box.MinX);
            command.Parameters.AddWithValue("miny", box.MinY);
            command.Parameters.AddWithValue("maxx", box.MaxX);
            command.Parameters.AddWithValue("maxy", box.MaxY);
        }

        if (query.Spatial is { } spatial)
        {
            // Plain WKB, which carries no spatial reference — SpatialClause
            // wraps it in st_setsrid for that reason.
            command.Parameters.AddWithValue(
                "filter", NpgsqlDbType.Bytea, WkbWriter.ToArray(spatial.Geometry));

            if (spatial.Distance > 0)
            {
                command.Parameters.AddWithValue("distance", spatial.Distance);
            }

            if (spatial.Relation == SpatialRelation.Relate)
            {
                command.Parameters.AddWithValue("pattern", spatial.RelatePattern!);
            }
        }

        if (query.Identities.Count > 0)
        {
            command.Parameters.AddWithValue("ids", query.Identities.ToArray<long>());
        }

        if (query.MaxAllowableOffset is { } tolerance and > 0)
        {
            command.Parameters.AddWithValue("tolerance", tolerance);
        }

        // <b>Bound whenever the query carries one, not only when the geometry expression used
        // it.</b> A written reference can reach the statement through the output geometry and
        // through the filter's own transform, and a parameter declared in one place and read in
        // two is the cheaper mistake to avoid than to find.
        if (query.OutWkt is { Length: > 0 } written)
        {
            command.Parameters.AddWithValue("outwkt", written);
        }

        if (query.Precision is { } places and >= 0)
        {
            // ST_ReducePrecision takes a grid size, not a digit count.
            command.Parameters.AddWithValue("grid", Math.Pow(10, -places));
        }

        if (query.Where is { Sql.Length: > 0 } where)
        {
            for (int i = 0; i < where.Parameters.Count; i++)
            {
                command.Parameters.AddWithValue($"w{i}", where.Parameters[i] ?? DBNull.Value);
            }
        }
    }

    private static void Bind(NpgsqlCommand command, FeatureQuery query)
    {
        command.Parameters.AddWithValue("limit", query.Limit);

        if (query.Offset > 0)
        {
            command.Parameters.AddWithValue("offset", query.Offset);
        }

        BindFilters(command, query);
    }

    /// <inheritdoc/>
    public async Task<long> CountAsync(FeatureQuery query, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(query);

        // The same filter as a read, and deliberately not the same limit: a
        // client asking how many features match wants the total, not the size of
        // the page it would get.
        // <b>Through the same AppendWhere as a read.</b> It used to build its
        // own bounding-box clause, which was identical and therefore fine — and
        // stopped being fine the moment a query could also carry object ids, a
        // relate pattern or a distance. A count that ignores half the filter is
        // worse than no count: it is a number the client believes.
        // <b>A distinct query's count is the number of combinations, not of rows</b> — and this
        // ignored `query.Distinct` entirely until 2026-08-19, so `returnDistinctValues=true` with
        // `returnCountOnly=true` answered the layer's whole row count. Measured by the independent
        // Correctness gate: 46,041 where the answer was 2. A number a client believes is worse than no
        // number, which is the reasoning this method's own comment already gives for the filter.
        StringBuilder sql = new();

        if (query.Distinct && query.Fields.Count > 0)
        {
            sql.Append("select count(*) from (select distinct ");

            for (int i = 0; i < query.Fields.Count; i++)
            {
                if (i > 0)
                {
                    sql.Append(", ");
                }

                // Whitelisted upstream against the layer's own columns, and quoted here for the same
                // reason every identifier in this file is.
                sql.Append(LayerDefinition.Quote(query.Fields[i]));
            }

            sql.Append(" from ").Append(From(query));

            AppendWhere(sql, query);

            sql.Append(") distinct_rows");
        }
        else
        {
            sql.Append("select count(*) from ").Append(From(query));

            AppendWhere(sql, query);
        }

        await using NpgsqlCommand command = Command(sql.ToString());
        BindFilters(command, query);

        return (long)(await command.ExecuteScalarAsync(cancellationToken).ConfigureAwait(false))!;
    }

    /// <summary>Counts up to a ceiling, so the cost follows the page rather than the table.</summary>
    /// <param name="query">The query, whose filters apply.</param>
    /// <param name="ceiling">The most it needs to count.</param>
    /// <param name="cancellationToken">Cancellation.</param>
    /// <returns>The number matched, or the ceiling when at least that many match.</returns>
    /// <remarks>
    /// <para>
    /// <b>[D-118](../../docs/architecture-debt.md).</b> `select count(*) from (select 1 from t
    /// where … limit n) s` — the inner limit is what stops the scan, and selecting the constant
    /// rather than a column keeps the geometry out of it.
    /// </para>
    /// <para>
    /// <b>No <c>order by</c>, deliberately.</b> The question is *how many*, and a sort would make
    /// this cost what the page costs a second time. Which rows are counted does not matter when
    /// only their number is read.
    /// </para>
    /// <para>
    /// <b>Distinct falls through to the whole count.</b> A distinct count is the number of
    /// combinations, and stopping early would count combinations of a prefix — a number a client
    /// believes, which this file's own note already gives as worse than no number.
    /// </para>
    /// </remarks>
    public async Task<long> CountUpToAsync(
        FeatureQuery query, long ceiling, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(query);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(ceiling);

        if (query.Distinct && query.Fields.Count > 0)
        {
            return await CountAsync(query, cancellationToken).ConfigureAwait(false);
        }

        StringBuilder sql = new("select count(*) from (select 1 from ");

        sql.Append(From(query));

        AppendWhere(sql, query);

        sql.Append(" limit ").Append(ceiling.ToString(CultureInfo.InvariantCulture)).Append(") s");

        await using NpgsqlCommand command = Command(sql.ToString());
        BindFilters(command, query);

        return (long)(await command.ExecuteScalarAsync(cancellationToken).ConfigureAwait(false))!;
    }

    /// <summary>The extent of everything this query matches, and how many.</summary>
    /// <param name="query">The query, whose filters apply.</param>
    /// <param name="cancellationToken">Cancellation.</param>
    /// <returns>The extent, or null when nothing matched, and the count.</returns>
    /// <remarks>
    /// <b>One statement, because the two numbers must describe the same set.</b>
    /// Asking separately leaves a window in which an edit lands between them,
    /// and the client is told the extent of one answer and the size of another.
    /// </remarks>
    public async Task<(Envelope? Extent, long Count)> ExtentAsync(
        FeatureQuery query, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(query);

        StringBuilder sql = new("select st_xmin(e), st_ymin(e), st_xmax(e), st_ymax(e), n from ("
            + "select st_extent(");

        sql.Append(OutputGeometry(query)).Append(") as e, count(*) as n from ")
           .Append(From(query));

        AppendWhere(sql, query);

        sql.Append(") s");

        await using NpgsqlCommand command = Command(sql.ToString());
        BindFilters(command, query);

        await using NpgsqlDataReader reader =
            await command.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);

        if (!await reader.ReadAsync(cancellationToken).ConfigureAwait(false))
        {
            return (null, 0);
        }

        long count = reader.GetInt64(4);

        // st_extent over an empty set is null, and so is the extent of a set
        // whose every geometry is null. Both are "no extent", which is a
        // different answer from a zero-sized box at the origin.
        if (await reader.IsDBNullAsync(0, cancellationToken).ConfigureAwait(false))
        {
            return (null, count);
        }

        return (
            new Envelope(
                reader.GetDouble(0), reader.GetDouble(1), reader.GetDouble(2), reader.GetDouble(3)),
            count);
    }

    /// <summary>The object ids of everything this query matches.</summary>
    /// <param name="query">The query, whose filters and order apply.</param>
    /// <param name="cancellationToken">Cancellation.</param>
    /// <returns>The ids, in the query's order.</returns>
    /// <remarks>
    /// <b>Not capped by the query's limit, and that is ArcGIS's behaviour.</b>
    /// <c>returnIdsOnly</c> exists so a client can learn the whole answer set
    /// cheaply and then fetch it in pages; truncating it to a page would defeat
    /// the only reason to ask. An id is eight bytes, so a million of them is
    /// eight megabytes — bounded by the table, not by a user-supplied number.
    /// </remarks>
    public async Task<IReadOnlyList<long>> ObjectIdsAsync(
        FeatureQuery query, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(query);

        string column = LayerDefinition.Quote(_layer.IntegerIdentityColumn ?? _layer.IdentityColumn);

        StringBuilder sql = new("select ");
        sql.Append(column).Append(" from ").Append(From(query));

        AppendWhere(sql, query);

        sql.Append(" order by ").Append(column);

        await using NpgsqlCommand command = Command(sql.ToString());
        BindFilters(command, query);

        List<long> ids = [];

        await using NpgsqlDataReader reader =
            await command.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);

        while (await reader.ReadAsync(cancellationToken).ConfigureAwait(false))
        {
            ids.Add(reader.GetInt64(0));
        }

        return ids;
    }

    /// <summary>
    /// Computes the requested aggregates, grouped as asked.
    /// </summary>
    /// <param name="query">The query, carrying statistics, grouping and having.</param>
    /// <param name="cancellationToken">Cancellation.</param>
    /// <returns>One row per group, each a name-to-value map.</returns>
    /// <remarks>
    /// <para>
    /// <b>Every identifier here came from the caller, and none of it is
    /// interpolated unchecked.</b> Field names were matched against the layer's
    /// real columns before the query was built, and output names against the
    /// same identifier rule — ADR-008 §4.6's two-step. The statistic itself is
    /// an enum, so there is no path by which a caller's text becomes a SQL
    /// function name.
    /// </para>
    /// <para>
    /// <b>There was an exception, it was wrong, and it is gone — 2026-08-16.</b>
    /// The having clause used to be appended here unparsed, justified in this
    /// comment by the claim that it got *"the same treatment as <c>where</c>,
    /// which this server also passes through"*. **That claim was false.**
    /// <c>where</c> is not passed through: <see cref="WhereClause"/> parses it and
    /// re-emits our own SQL with every literal bound, which ADR-008 §4a states in
    /// as many words — *"nothing the caller wrote reaches SQL as text"*. So the
    /// two were never the same door; one was a parser and the other was a hole,
    /// and the sentence asserting they were equal is what kept anybody from
    /// looking. `havingClause` is now refused at the HTTP boundary and
    /// <see cref="FeatureQuery"/> throws if one is constructed anyway. D-41.
    /// </para>
    /// </remarks>
    public async Task<IReadOnlyList<IReadOnlyDictionary<string, object?>>> StatisticsAsync(
        FeatureQuery query, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(query);

        List<string> select = [];

        foreach (string group in query.GroupBy)
        {
            select.Add(LayerDefinition.Quote(group));
        }

        // D-301: a grouped expression, our SQL from StatisticExpression, answered under its ExprN name.
        foreach (GroupExpression grouped in query.GroupExpressions)
        {
            select.Add($"({grouped.Expression.Sql}) as {LayerDefinition.Quote(grouped.Name)}");
        }

        IEnumerable<string> groupedBy = query.GroupBy.Select(LayerDefinition.Quote)
            .Concat(query.GroupExpressions.Select(g => $"({g.Expression.Sql})"));
        bool grouping = query.GroupBy.Count > 0 || query.GroupExpressions.Count > 0;

        foreach (StatisticRequest statistic in query.Statistics)
        {
            select.Add(
                $"{Aggregate(statistic)} as "
                + LayerDefinition.Quote(statistic.OutName));
        }

        StringBuilder sql = new("select ");
        sql.Append(string.Join(", ", select)).Append(" from ").Append(From(query));

        AppendWhere(sql, query);

        if (grouping)
        {
            sql.Append(" group by ").Append(string.Join(", ", groupedBy));
        }

        // Q-109: the having clause, parsed and bound like where (HavingClause); its literals are @h0, @h1, ….
        if (query.Having is { Sql.Length: > 0 } having)
        {
            sql.Append(" having ").Append(having.Sql);
        }

        if (grouping)
        {
            // <b>By the caller's order when they gave one, and by the group otherwise.</b>
            // *Which values are the most common* is a grouped query ordered by its own count,
            // and it is what a unique-value classification needs before it can decide which
            // classes to draw and which to leave to the default symbol — ArcGIS's own
            // `orderByFields` over an `outStatistics` query is the same request. The group's own
            // order stays the default, because a grouped answer with no order at all is one
            // whose rows move between identical requests.
            //
            // <b>Every name is checked against the query's own vocabulary before it reaches
            // SQL.</b> A sort key naming neither a grouped column nor a statistic this query
            // computes is dropped rather than quoted and passed through: `order by` is one of
            // the two places in this file where a caller's string would otherwise become an
            // identifier.
            List<string> ordering = [];

            foreach (Graticula.Features.SortKey key in query.OrderBy)
            {
                string? named = null;

                foreach (string group in query.GroupBy)
                {
                    if (group.Equals(key.Field, StringComparison.OrdinalIgnoreCase))
                    {
                        named = LayerDefinition.Quote(group);
                        break;
                    }
                }

                foreach (StatisticRequest statistic in query.Statistics)
                {
                    if (statistic.OutName.Equals(key.Field, StringComparison.OrdinalIgnoreCase))
                    {
                        named = LayerDefinition.Quote(statistic.OutName);
                        break;
                    }
                }

                if (named is not null)
                {
                    ordering.Add(key.Descending ? $"{named} desc" : named);
                }
            }

            if (ordering.Count == 0)
            {
                ordering.AddRange(groupedBy);
            }

            sql.Append(" order by ").Append(string.Join(", ", ordering));

            // A grouped statistic can produce as many rows as there are distinct
            // values, which is unbounded. The query's own limit applies.
            sql.Append(" limit @limit");
        }

        await using NpgsqlCommand command = Command(sql.ToString());
        command.Parameters.AddWithValue("limit", query.Limit);
        BindFilters(command, query);

        if (query.Having is { Sql.Length: > 0 } bound)
        {
            for (int i = 0; i < bound.Parameters.Count; i++)
            {
                command.Parameters.AddWithValue(HavingClause.Placeholder(i)[1..], bound.Parameters[i] ?? DBNull.Value);
            }
        }

        foreach (KeyValuePair<string, object?> value in query.GroupExpressions.SelectMany(g => g.Expression.Parameters))
        {
            command.Parameters.AddWithValue(value.Key, value.Value ?? DBNull.Value);
        }

        foreach (StatisticRequest statistic in query.Statistics)
        {
            foreach (KeyValuePair<string, object?> value in statistic.Expression?.Parameters ?? [])
            {
                command.Parameters.AddWithValue(value.Key, value.Value ?? DBNull.Value);
            }
        }

        List<IReadOnlyDictionary<string, object?>> rows = [];

        await using NpgsqlDataReader reader =
            await command.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);

        while (await reader.ReadAsync(cancellationToken).ConfigureAwait(false))
        {
            Dictionary<string, object?> row = [];

            for (int i = 0; i < reader.FieldCount; i++)
            {
                row[reader.GetName(i)] =
                    await reader.IsDBNullAsync(i, cancellationToken).ConfigureAwait(false)
                        ? null
                        : reader.GetValue(i);
            }

            rows.Add(row);
        }

        return rows;
    }

    /// <summary>The whole aggregate call, including its arguments.</summary>
    /// <remarks>
    /// <b>Percentiles are ordered-set aggregates and do not fit `f(column)`.</b> PostgreSQL
    /// spells them <c>percentile_cont(0.9) WITHIN GROUP (ORDER BY "col" DESC)</c> -- the
    /// fraction is the function's argument and the column is the ordering, which is the other
    /// way round from every other aggregate here. <b>The fraction reaches SQL as a formatted
    /// double and that is safe because it is a double</b>: it has been parsed, checked finite
    /// and clamped to 0..1 before this, so there is no string from the caller in it. The
    /// direction is a bool. The column still goes through <c>Quote</c>.
    /// </remarks>
    /// <param name="statistic">What was asked for.</param>
    /// <returns>The SQL fragment.</returns>
    private static string Aggregate(StatisticRequest statistic)
    {
        // An expression's SQL is this server's own, written by StatisticExpression with its literals as placeholders.
        string column = statistic.Expression is { } expression
            ? $"({expression.Sql})"
            : LayerDefinition.Quote(statistic.Field);

        if (statistic.Kind is not (StatisticKind.PercentileContinuous
            or StatisticKind.PercentileDiscrete))
        {
            return $"{Function(statistic.Kind)}({column})";
        }

        string fraction = Math.Clamp(statistic.Fraction, 0, 1)
            .ToString("0.################", CultureInfo.InvariantCulture);

        return $"{Function(statistic.Kind)}({fraction}) within group (order by {column} "
            + $"{(statistic.Descending ? "desc" : "asc")})";
    }

    /// <summary>The SQL aggregate for a statistic kind.</summary>
    /// <remarks>
    /// <b>A switch over an enum, so no caller text reaches here.</b> Mapping
    /// from the wire string straight to a function name would be one typo away
    /// from letting a client name any function PostgreSQL has.
    /// </remarks>
    private static string Function(StatisticKind kind) => kind switch
    {
        StatisticKind.Count => "count",
        StatisticKind.Sum => "sum",
        StatisticKind.Min => "min",
        StatisticKind.Max => "max",
        StatisticKind.Avg => "avg",
        StatisticKind.StdDev => "stddev_samp",
        StatisticKind.Var => "var_samp",
        StatisticKind.PercentileContinuous => "percentile_cont",
        StatisticKind.PercentileDiscrete => "percentile_disc",
        _ => throw new ArgumentOutOfRangeException(nameof(kind), kind, null),
    };

    /// <inheritdoc/>
    public async Task<LayerDescription> DescribeAsync(CancellationToken cancellationToken)
    {
        (IReadOnlyList<FieldDescription> fields, bool? writable, GeometryOrdinates ordinates, bool? indexed) =
            await ReadShapeAsync(cancellationToken).ConfigureAwait(false);

        HistoryKept? kept = await HistoryKeptAsync(cancellationToken).ConfigureAwait(false);

        return new LayerDescription(
            fields,
            _layer.IsTable ? null : await ReadExtentAsync(cancellationToken).ConfigureAwait(false),
            writable)
        {
            StoredOrdinates = ordinates,
            Archived = kept is not null,
            ArchivedSince = kept?.Since,
            HistoryKeepDays = kept?.KeepDays,
            SpatiallyIndexed = indexed,
        };
    }

    /// <summary>
    /// Whether the table keeps its history — ADR-078 — asked of the database, not remembered.
    /// </summary>
    /// <remarks>
    /// <b>Any table may, since ADR-207</b> — a registered one too, when an administrator switched history on for it. One
    /// query per describe, which the describe's cache absorbs.
    /// </remarks>
    /// <returns>How its history is kept, or null when the layer keeps none.</returns>
    private async Task<HistoryKept?> HistoryKeptAsync(CancellationToken cancellationToken)
    {
        if (_layer.IntegerIdentityColumn is null)
        {
            return null;
        }

        await using NpgsqlConnection connection =
            await _dataSource.OpenReaderConnectionAsync(cancellationToken).ConfigureAwait(false);

        return await PostGisFeatureHistory.IsOnAsync(connection, _layer, cancellationToken).ConfigureAwait(false)
            ? await PostGisFeatureHistory.KeptAsync(connection, _layer, cancellationToken).ConfigureAwait(false)
            : null;
    }

    /// <summary>
    /// The attribute columns, geometry excluded, and whether the relation takes writes.
    /// </summary>
    /// <remarks>
    /// <para>
    /// <b>Privilege-filtered, so it shows what this credential may actually see rather than what
    /// exists.</b> That is the honest answer for a capability report, and it is the property that
    /// had to survive the change below.
    /// </para>
    /// <para>
    /// <b>Read from <c>pg_attribute</c> since 2026-09-09, and it was
    /// <c>information_schema.columns</c> before — which does not list a materialized view at
    /// all.</b> They are not in the SQL standard, so PostgreSQL leaves them out of
    /// <c>information_schema</c>; <c>PostgresDataSourceProbe</c> reads <c>pg_class</c>, which
    /// does list them, so a materialized view published successfully and then served
    /// <b>zero fields</b> — its <c>query</c> returned only the object id and <c>applyEdits</c>
    /// answered <i>'owner' is not a column of this layer</i> about a column that is one. Two
    /// catalogues disagreeing, with nothing to notice it: [D-231](../../docs/architecture-debt.md).
    /// </para>
    /// <para>
    /// <b>The filter is reproduced rather than dropped, and that was measured before it was
    /// written.</b> <c>has_column_privilege</c> is what <c>information_schema</c> applies
    /// internally; against a role granted <c>select</c> on three of five columns, the two queries
    /// return the same three, with the same <c>udt_name</c>, nullability and length for every one
    /// — including a <c>varchar(12)</c>. So this is not a disclosure change, which is the thing a
    /// repair here could most easily have been.
    /// </para>
    /// <para>
    /// <b><c>_pg_char_max_length</c> is <c>information_schema</c>'s own helper</b>, called rather
    /// than reimplemented: the arithmetic differs by type — <c>varchar</c>, <c>bpchar</c>,
    /// <c>bit</c> — and a second copy of it here would be a second place to be subtly wrong about
    /// a column width.
    /// </para>
    /// <para>
    /// <b>A domain is resolved to its base type, and the first version of this query was not.</b>
    /// <c>information_schema</c> reports <c>varchar</c> for a column of
    /// <c>create domain postcode as varchar(10)</c>; <c>pg_type.typname</c> reports
    /// <c>postcode</c>, which <c>MapType</c> has never heard of, so the column arrived as
    /// <c>Unknown</c>. Measured while re-reading this change rather than after somebody's
    /// postcode column came back as the wrong type. The length moves with it, because a domain
    /// carries its own <c>typtypmod</c> and the column's <c>atttypmod</c> is −1.
    /// </para>
    /// <para>
    /// <b>The geometry column is excluded because it is the shape, not a
    /// field.</b> An ArcGIS client that finds <c>way</c> in the field list will
    /// offer to label features with WKB.
    /// </para>
    /// <para>
    /// <b>Whether the relation takes writes comes back with the fields, in the same round
    /// trip — [D-231](../../docs/architecture-debt.md), 2026-09-10.</b> The layer document
    /// advertised <c>Query,Create,Update,Delete</c> from the caller's privileges alone and
    /// asked the database nothing, so a materialized view and a join view — relations
    /// PostgreSQL refuses every write to — told an ArcGIS client it could edit them, and
    /// every edit then failed. Advertising an operation the store will refuse is
    /// [ADR-008](../../docs/adr/ADR-008-query-engine.md) §2's never-over-claim rule broken
    /// outright. The narrowing needed a per-layer catalogue read; this is that read, folded
    /// into the query that was already being sent rather than added beside it.
    /// </para>
    /// <para>
    /// <b>The same pair of questions <c>PostgresDataSourceProbe</c> asks, deliberately.</b>
    /// That one answers <em>may this be published</em> at registration time and this one
    /// answers <em>may this be edited</em> on every describe. Two surfaces disagreeing about
    /// one relation is [D-46](../../docs/architecture-debt.md)'s shape, and
    /// <c>TheDescribedShapeSaysWhetherTheDatabaseWillTakeAWriteTests</c> pins them to the
    /// same answer over four relation kinds. They cannot share the text: the probe is in the
    /// platform assembly and this is in the provider, and the only assembly both reach is
    /// Tier 1, where [CLAUDE.md](../../CLAUDE.md) §4 says no PostgreSQL concept may appear.
    /// </para>
    /// <para>
    /// <b><c>has_table_privilege</c> alone was the bug, and it is kept as half of the
    /// answer.</b> It reports the <em>grant</em> — whether this credential would be allowed
    /// to write if the relation took writes — and answered yes for all four kinds measured
    /// on 2026-09-10. <c>pg_column_is_updatable(oid, attnum, true)</c> is the other half and
    /// gets all four right: table yes, auto-updatable view yes, join view no, materialized
    /// view no. The <c>true</c> is <em>count an INSTEAD OF trigger</em>, which is the case a
    /// flag stored at publish time could never have followed — a view becomes writable the
    /// day somebody adds one.
    /// </para>
    /// <para>
    /// <b>Its bar is <c>UPDATE</c> and <c>DELETE</c>, measured 2026-09-10 rather than read out
    /// of the documentation.</b> A view carrying an <c>INSTEAD OF UPDATE</c> trigger alone still
    /// answers false, because PostgreSQL requires both before it calls a column updatable — the
    /// right bar for a string that offers both, and it cost a test failure that looked like a
    /// defect in this query. <b>What it does not check is <c>INSERT</c></b>, so a view given
    /// update and delete triggers and no insert trigger would still be advertised <c>Create</c>.
    /// That is the one over-claim left here, it is narrow, and it lands on the arm
    /// <c>ErrorResponse</c> added for exactly this family — a 500 quoting PostgreSQL's own
    /// sentence and saying retrying will not help. Left rather than closed because the second
    /// question would have to be asked identically in <c>PostgresDataSourceProbe</c> too, and
    /// two surfaces answering one question differently is the failure this whole row is.
    /// </para>
    /// <para>
    /// <b>The geometry column is the one asked about, and the error runs the safe way.</b> A
    /// view whose geometry is a computed expression reports not-writable even where its other
    /// columns accept writes. Understating a capability produces a refusal somebody can ask
    /// about; overstating one produces an edit that fails after the client believed us, which
    /// is the whole of D-231.
    /// </para>
    /// <para>
    /// <b>The relation drives the query now and the attributes hang off it, which is why the
    /// join became a <c>left join</c>.</b> The old shape returned one row per visible column,
    /// so a relation whose columns this credential may not select returned nothing at all —
    /// and a per-relation fact carried on a per-column row would have come back as
    /// <em>unknown</em> exactly there, which is where over-claiming is least affordable. An
    /// existing relation now always answers, with or without columns; a relation that is not
    /// there still answers nothing, and the extent probe is what raises <c>42P01</c> for it
    /// ([D-244](../../docs/architecture-debt.md)).
    /// </para>
    /// </remarks>
    /// <param name="cancellationToken">The caller's.</param>
    /// <returns>
    /// The fields, and whether the relation takes writes — null when there is no such
    /// relation to ask about.
    /// </returns>
    private async Task<(IReadOnlyList<FieldDescription> Fields, bool? Writable, GeometryOrdinates Ordinates, bool? SpatiallyIndexed)> ReadShapeAsync(
        CancellationToken cancellationToken)
    {
        const string Sql = """
            with relation as (
              select
                c.oid,
                -- <b>Both halves, and asking only the first is what D-231 is.</b>
                -- `has_table_privilege` answers about the grant; `pg_column_is_updatable`
                -- answers about the relation, and the second is the one a materialized view
                -- and a join view fail. `true` counts an INSTEAD OF trigger, so a view that
                -- was made writable after it was published reports writable.
                pg_catalog.has_table_privilege(c.oid, 'INSERT, UPDATE, DELETE')
                  and coalesce(
                    (
                      select pg_catalog.pg_column_is_updatable(c.oid, g.attnum, true)
                      from pg_attribute g
                      where g.attrelid = c.oid
                        -- A table has no geometry, and its identity column answers for the relation (ADR-213).
                        and g.attname = coalesce(@geometry, @identity)
                        and g.attnum > 0
                        and not g.attisdropped
                    ),
                    -- No such geometry column: the layer is misregistered and every write
                    -- to it will fail, so the honest answer is no rather than unknown.
                    false) as writable,
                -- <b>What the geometry column declares, for ADR-074's half of the answer.</b>
                -- `postgis_typmod_type` is where a modern PostGIS geometry keeps its type, and
                -- it answers `PointZ`, `MultiLineStringZM` and so on; a bare `geometry` column
                -- answers `Geometry`, which declares nothing and is read as two-dimensional.
                -- Read from the catalogue rather than from `geometry_columns` for the reason
                -- `PostgresDataSourceProbe` gives at length: that view can be poisoned by
                -- somebody else's check constraint, and a registered source is somebody
                -- else's database.
                (
                  select postgis_typmod_type(g.atttypmod)
                  from pg_attribute g
                  where g.attrelid = c.oid
                    and g.attname = @geometry
                    and g.attnum > 0
                    and not g.attisdropped
                ) as declared_geometry,
                -- <b>Whether the geometry column has a spatial index — ADR-095 §5.2.</b> A registered
                -- table may have none, and every cold tile then reads the whole table; the tile path
                -- says so once. Only a table, a partitioned table or a materialized view is asked: a
                -- view's and a foreign table's rows are indexed, or not, somewhere this cannot see,
                -- and null says *not known* rather than *no*. An index on an expression over the
                -- column is not counted, which errs toward a warning nobody needed.
                case when c.relkind in ('r', 'p', 'm') then exists (
                  select 1
                  from pg_index i
                  join pg_class ic on ic.oid = i.indexrelid
                  join pg_am am on am.oid = ic.relam
                  join pg_attribute g on g.attrelid = i.indrelid and g.attnum = any (i.indkey)
                  where i.indrelid = c.oid
                    and g.attname = @geometry
                    and am.amname in ('gist', 'spgist', 'brin')
                ) end as spatially_indexed
              from pg_class c
              join pg_namespace n on n.oid = c.relnamespace
              where n.nspname = @schema
                and c.relname = @table
                and c.relkind in ('r', 'v', 'm', 'f', 'p')
            )
            select
              a.attname,
              -- A domain reports its base type, which is what `information_schema` does and
              -- what `MapType` knows how to read. Without this a `varchar(10)` domain arrives
              -- as its own name and falls through to `Unknown` — measured.
              coalesce(bt.typname, t.typname),
              case when a.attnotnull then 'NO' else 'YES' end,
              information_schema._pg_char_max_length(
                coalesce(nullif(t.typbasetype, 0), a.atttypid),
                case when t.typtype = 'd' then t.typtypmod else a.atttypmod end),
              r.writable,
              r.declared_geometry,
              r.spatially_indexed
            from relation r
            -- <b>Left, so the relation answers even with no column this credential may read.</b>
            -- The privilege filter moves into the join condition with it and keeps doing what
            -- it did: a column that fails it is absent from the list rather than described.
            left join pg_attribute a
              on a.attrelid = r.oid
              and a.attnum > 0
              and not a.attisdropped
              and a.attname is distinct from @geometry
              and pg_catalog.has_column_privilege(r.oid, a.attnum, 'SELECT')
            left join pg_type t on t.oid = a.atttypid
            left join pg_type bt on bt.oid = nullif(t.typbasetype, 0)
            order by a.attnum
            """;

        await using NpgsqlCommand command = Command(Sql);
        command.Parameters.AddWithValue("schema", _layer.SchemaName);
        command.Parameters.AddWithValue("table", _layer.TableName);
        command.Parameters.Add(new NpgsqlParameter("geometry", NpgsqlTypes.NpgsqlDbType.Text)
        {
            Value = (object?)_layer.GeometryColumn ?? DBNull.Value,
        });
        command.Parameters.AddWithValue("identity", _layer.IdentityColumn);

        List<FieldDescription> fields = [];
        bool? writable = null;
        GeometryOrdinates ordinates = GeometryOrdinates.None;
        bool? indexed = null;

        await using NpgsqlDataReader reader =
            await command.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);

        while (await reader.ReadAsync(cancellationToken).ConfigureAwait(false))
        {
            // The relation's own answer rides on every row, including the placeholder one.
            // No row at all means no such relation, and that stays null rather than false:
            // a layer we cannot find is not a layer we know to be read-only.
            writable = reader.IsDBNull(4) ? null : reader.GetBoolean(4);

            // Rides on every row for the same reason `writable` does, including the
            // placeholder row of a relation whose columns this credential cannot read.
            ordinates = reader.IsDBNull(5)
                ? GeometryOrdinates.None
                : Ordinates.OfTypeName(reader.GetString(5));

            // The same again: a fact about the relation, carried on every row.
            indexed = reader.IsDBNull(6) ? null : reader.GetBoolean(6);

            if (reader.IsDBNull(0))
            {
                // The left join's placeholder for a relation with no readable column.
                continue;
            }

            string type = reader.GetString(1);

            // A second geometry or geography column is not an attribute either.
            // Rare, and the failure is the same one the doc comment describes.
            //
            // <b>Nor is an `xid`</b>: it is the row version a view layer carries as `xmin`, because a PostgreSQL view
            // has no system columns and the writer's optimistic concurrency reads one (ADR-113).
            if (type is "geometry" or "geography" or "xid" or "st_geometry")
            {
                continue;
            }

            // ADR-389: the columns a geodatabase keeps its versions and its archive in are not the class's fields.
            if (_layer.Geodatabase is not null && GeodatabaseReading.Keeps(reader.GetString(0)))
            {
                continue;
            }

            fields.Add(new FieldDescription(
                reader.GetString(0),
                MapType(type),
                string.Equals(reader.GetString(2), "YES", StringComparison.Ordinal),
                reader.IsDBNull(3) ? null : reader.GetInt32(3)));
        }

        // ADR-389: a geodatabase class is read only here, whatever the grant says.
        return (fields, _layer.Geodatabase is null ? writable : false, ordinates, indexed);
    }

    /// <summary>
    /// Where the features are, from statistics where possible.
    /// </summary>
    /// <remarks>
    /// <para>
    /// <b><c>ST_EstimatedExtent</c> first, and it is the right default.</b> It
    /// reads the planner's statistics and returns instantly; <c>ST_Extent</c>
    /// reads every geometry, which on this project's 6.5-million-row corpus is
    /// not something to do while somebody waits for a layer to appear.
    /// </para>
    /// <para>
    /// It returns null when the table has never been analysed, and for a view it
    /// does not apply at all — so there is a fallback, and the fallback is
    /// bounded rather than exact: it reads the extent of a sample. An extent
    /// that is slightly small costs a pan. An extent that costs a table scan
    /// costs the layer.
    /// </para>
    /// </remarks>
    private async Task<Envelope?> ReadExtentAsync(CancellationToken cancellationToken)
    {
        // An ST_GEOMETRY column has no statistics PostGIS reads, and a versioned class's edits are in other tables (ADR-389).
        Envelope? estimated = _layer.Geodatabase is { StGeometry: true } or { Rows: GeodatabaseRows.Versioned }
            ? null
            : await TryExtentAsync(
                $"select st_estimatedextent({Literal(_layer.SchemaName)}, {Literal(_layer.TableName)}, "
                + $"{Literal(Geometry)})::text",
                cancellationToken).ConfigureAwait(false);

        if (estimated is not null)
        {
            return estimated;
        }

        return await TryExtentAsync(
            $"select st_extent(g)::text from (select {LayerDefinition.Quote(Geometry)} "
            + $"as g from {PostGisGeodatabase.Named(_layer, "graticula_class")} limit 10000) s",
            cancellationToken).ConfigureAwait(false);
    }

    private async Task<Envelope?> TryExtentAsync(string sql, CancellationToken cancellationToken)
    {
        try
        {
            await using NpgsqlCommand command = Command(sql);

            object? value =
                await command.ExecuteScalarAsync(cancellationToken).ConfigureAwait(false);

            // <b>Cast to text in SQL, not read as a type.</b> Npgsql has no
            // mapping for PostGIS's box2d, so reading it directly yields
            // something this code silently failed to recognise — the extent came
            // back null while the same query in psql returned a box. Adding a
            // type mapping to read four numbers would be more machinery than the
            // numbers are worth; ::text makes the contract explicit.
            return value is string text ? ParseBox(text) : null;
        }
        catch (PostgresException failure) when (failure.SqlState != "42P01")
        {
            // A view, a missing statistic, or no privilege on the statistics.
            // Unknown is a legitimate answer here — LayerDescription says so —
            // and it must not take down a metadata request.
            //
            // <b>Except `42P01`, which is not *unknown* but *gone* —
            // [D-244](../../docs/architecture-debt.md), 2026-09-10.</b> A catalogue row
            // whose table has been dropped was invisible on every surface an operator
            // checks: `/healthz/ready` answered 200, `/admin/health` counted the ghost as
            // `ok`, `/rest/services` listed the service, and the layer document answered
            // **200 with `fields: []` and no extent** — because the field reader's
            // `pg_class` join returns zero rows rather than an error, and this catch turned
            // the one query that *does* raise into a null. Only a client running a query
            // ever found out.
            //
            // <b>The information was reaching us and being discarded, which is why the
            // repair is a `when` rather than a probe.</b> Both extent queries raise `42P01`
            // for a missing relation — measured 2026-09-10, including
            // `st_estimatedextent`, whose failure had to be checked rather than assumed —
            // and `ErrorResponse` already has an arm for it that says the registration and
            // the database have diverged and that retrying will not help. So the layer
            // document now fails with the sentence the query path was already giving,
            // instead of describing a table that is not there.
            return null;
        }
    }

    private static Envelope? ParseBox(string box)
    {
        int open = box.IndexOf('(', StringComparison.Ordinal);
        int close = box.IndexOf(')', StringComparison.Ordinal);

        if (open < 0 || close < open)
        {
            return null;
        }

        string[] corners = box[(open + 1)..close].Split(',');

        if (corners.Length != 2)
        {
            return null;
        }

        string[] low = corners[0].Split(' ');
        string[] high = corners[1].Split(' ');

        if (low.Length != 2 || high.Length != 2
            || !double.TryParse(low[0], NumberStyles.Float, CultureInfo.InvariantCulture, out double minX)
            || !double.TryParse(low[1], NumberStyles.Float, CultureInfo.InvariantCulture, out double minY)
            || !double.TryParse(high[0], NumberStyles.Float, CultureInfo.InvariantCulture, out double maxX)
            || !double.TryParse(high[1], NumberStyles.Float, CultureInfo.InvariantCulture, out double maxY))
        {
            return null;
        }

        return new Envelope(minX, minY, maxX, maxY);
    }

    /// <summary>A single-quoted SQL literal.</summary>
    /// <remarks>
    /// <c>st_estimatedextent</c> takes its schema, table and column as text
    /// arguments rather than identifiers, and the values come from
    /// <see cref="LayerDefinition"/>, which has already validated them against
    /// an identifier pattern. The doubling is belt and braces.
    /// </remarks>
    private static string Literal(string value) =>
        "'" + value.Replace("'", "''", StringComparison.Ordinal) + "'";

    /// <summary>
    /// PostgreSQL's type names, mapped into ours.
    /// </summary>
    /// <remarks>
    /// The one place a provider type name is allowed to appear. Anything
    /// unrecognised becomes <see cref="FieldType.Unknown"/>, which surfaces are
    /// expected to render as text — an unfamiliar type is a reason to be
    /// cautious, never a reason to fail a metadata request.
    /// </remarks>
    private static FieldType MapType(string udtName) => udtName switch
    {
        "int2" => FieldType.SmallInteger,
        "int4" => FieldType.Integer,
        "int8" => FieldType.BigInteger,
        "float4" => FieldType.Single,
        "float8" or "numeric" => FieldType.Double,
        "bool" => FieldType.Boolean,
        "uuid" => FieldType.Guid,
        "bytea" => FieldType.Binary,
        "date" or "timestamp" or "timestamptz" or "time" or "timetz" => FieldType.Date,
        "text" or "varchar" or "bpchar" or "name" or "citext" => FieldType.Text,
        _ => FieldType.Unknown,
    };
}
