using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Graticula.Platform.Admin;
using System.Net.Sockets;
using System.Security.Authentication;
using Npgsql;

namespace Graticula.Platform.Postgres;

/// <summary>
/// Probes a candidate PostGIS data source.
/// </summary>
/// <remarks>
/// <para>
/// ADR-017 §3.3. Creates nothing, and distinguishes the three failure classes
/// the ADR names, because one generic failure covering all of them is what makes
/// registration hostile: they are fixed by different people, in different
/// systems, with different tools.
/// </para>
/// <para>
/// <b>Every step is a question we would otherwise ask at the first client
/// request</b>, when the person who could fix it has moved on.
/// </para>
/// </remarks>
public sealed class PostgresDataSourceProbe : IDataSourceProbe
{
    /// <summary>
    /// How long the probe may take.
    /// </summary>
    /// <remarks>
    /// Short and separate from the serving timeout. An administrator typing a
    /// wrong hostname should be told within seconds, and the alternative is a
    /// form that appears to hang.
    /// </remarks>
    private static readonly TimeSpan Timeout = TimeSpan.FromSeconds(10);

    /// <summary>
    /// What a PostgreSQL database without PostGIS is told — by this probe, and by a publish from it, which asks again
    /// (D-311) because the API took a layer from a source this probe had refused.
    /// </summary>
    public const string PostgisMissing =
        "PostGIS is not installed in this database. Run 'create extension postgis;' as a superuser, or point at a "
        + "database that already has it.";

    /// <inheritdoc/>
    public async Task<ProbeResult> ProbeAsync(
        string connectionString, CancellationToken cancellationToken)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(connectionString);

        NpgsqlConnectionStringBuilder builder;

        try
        {
            builder = new NpgsqlConnectionStringBuilder(connectionString)
            {
                Timeout = (int)Timeout.TotalSeconds,
                CommandTimeout = (int)Timeout.TotalSeconds,
            };
        }
        catch (ArgumentException e)
        {
            return Failed(
                ProbeOutcome.CannotConnect,
                $"The connection string could not be parsed: {e.Message}");
        }

        await using NpgsqlDataSource source = StoreHosts.Build(new NpgsqlDataSourceBuilder(builder.ConnectionString));

        NpgsqlConnection connection;

        try
        {
            connection = await source.OpenConnectionAsync(cancellationToken).ConfigureAwait(false);
        }
        catch (Exception e) when (e is NpgsqlException or SocketException or TimeoutException)
        {
            // Everything that stops us reaching a session: DNS, refused, TLS,
            // wrong password, no such database. The administrator's next move is
            // network or credentials, and nothing about the data is known.
            //
            // <b>`SocketException` is not an `NpgsqlException`, and that was D-102.</b> A host that
            // does not resolve throws `SocketException (11001): No such host is known` **bare** — not
            // wrapped — so for as long as this caught only `NpgsqlException` the single most likely
            // mistake on the registration form escaped the probe entirely, reached the global handler,
            // and came back as *the reason is in the server log; it is not repeated here*. The debt row
            // blamed `ErrorResponse`'s catch-all and a missing classification there; the cause was
            // three layers earlier, which is why that row said a row is a lead rather than a finding.
            // `TimeoutException` is beside it for the host that resolves and never answers.
            //
            // <b>A refused TLS handshake gets a second look — ADR-014 condition 4.</b> Npgsql
            // says *Exception while performing SSL handshake* and the platform underneath it
            // says the callback rejected the certificate; neither says **when it expired**,
            // and the operator's next move is a replacement on the database rather than
            // anything on this network. The certificate is fetched again and refused again,
            // purely to read its dates -- see `SourceCertificate`. Null means the second look
            // failed too, and then the generic sentence stands, because a wrong diagnosis is
            // worse than a vague one.
            if (e is NpgsqlException { InnerException: AuthenticationException })
            {
                string? why = await SourceCertificate.WhyRefusedAsync(
                    builder.Host ?? "localhost",
                    builder.Port,
                    DateTimeOffset.UtcNow,
                    Timeout,
                    cancellationToken).ConfigureAwait(false);

                if (why is not null)
                {
                    return Failed(ProbeOutcome.CannotConnect, why);
                }
            }

            return Failed(ProbeOutcome.CannotConnect, Describe(e));
        }

        await using (connection)
        {
            string serverVersion = connection.PostgreSqlVersion.ToString();

            string? postgis = await ScalarAsync<string>(
                connection,
                "select extversion from pg_extension where extname = 'postgis'",
                cancellationToken).ConfigureAwait(false);

            if (postgis is null)
            {
                // Connected and readable, but this is not a spatial database.
                // Reported as unusable geometry rather than as a connection
                // problem, because the credential is fine.
                return new ProbeResult(
                    ProbeOutcome.UnusableGeometry,
                    "Connected, but " + PostgisMissing,
                    serverVersion,
                    null,
                    []);
            }

            try
            {
                IReadOnlyList<SourceTable> listed =
                    await ListTablesAsync(connection, cancellationToken).ConfigureAwait(false);

                // ADR-389: a class a geodatabase versions or archives is offered as what a publish makes of it, and one it
                // cannot read is listed as skipped with the publish's own sentence (ADR-217 condition 2).
                (List<SourceTable> tables, List<SkippedTable> skipped) =
                    await GeodatabaseAsync(connection, listed, cancellationToken).ConfigureAwait(false);

                if (tables.Count == 0)
                {
                    return new ProbeResult(
                        ProbeOutcome.UnusableGeometry,
                        skipped.Count > 0
                            ? $"Connected, with PostGIS present, and nothing here can be published as it is: the "
                              + $"{skipped.Count} table(s) this credential can see are classes of a geodatabase that could "
                              + "not be read; each says why (ADR-389)."
                            : "Connected, with PostGIS present, but this credential can see no table "
                              + "with a geometry column carrying a declared SRID, and no table without one. "
                              + "Either there is nothing to publish, or select has not been granted on the "
                              + "tables you expect — only what you may read is listed.",
                        serverVersion,
                        postgis,
                        [],
                        skipped);
                }

                // <b>Reachable is not the same as safely reached -- D-190.</b> The probe's
                // whole purpose is to tell an operator what they have before they publish,
                // and it reported a source connected with `Ssl Mode=Require` -- which
                // encrypts and authenticates nothing -- exactly like a `VerifyFull` one.
                // ADR-014 3 already asked for verification on a remote source; nothing
                // enforced it and nothing said it.
                // Layers and tables said apart (ADR-213): a table is published as one, beside the layers.
                int plain = tables.Count(t => t.GeometryColumn is null);
                int spatial = tables.Count - plain;
                string connected =
                    $"Connected. PostGIS {postgis}, {spatial} publishable "
                    + $"table{(spatial == 1 ? string.Empty : "s")} with geometry"
                    + (plain > 0 ? $" and {plain} without, which publish as tables," : string.Empty)
                    + " visible to this credential.";

                if (TransportPosture.Caution(builder) is { } warning)
                {
                    connected += " " + warning;
                }

                return new ProbeResult(
                    ProbeOutcome.Usable,
                    connected,
                    serverVersion,
                    postgis,
                    tables,
                    skipped);
            }
            catch (PostgresException e) when (e.SqlState == "42501")
            {
                // insufficient_privilege. Told apart from the above because the
                // credential is correct and a different person fixes it.
                return new ProbeResult(
                    ProbeOutcome.InsufficientPrivilege,
                    "Connected and authenticated, but this role lacks the privileges needed to "
                    + $"inspect the catalogue: {e.MessageText}. A DBA grants this; no password "
                    + "change will help.",
                    serverVersion,
                    postgis,
                    []);
            }
        }
    }

    /// <summary>What was listed, with what an enterprise geodatabase does to it taken into account — ADR-389.</summary>
    private static async Task<(List<SourceTable> Tables, List<SkippedTable> Skipped)> GeodatabaseAsync(
        NpgsqlConnection connection, IReadOnlyList<SourceTable> listed, CancellationToken cancellationToken)
    {
        IReadOnlyDictionary<string, PostgresGeodatabase.Found> found =
            await PostgresGeodatabase.ListAsync(connection, null, cancellationToken).ConfigureAwait(false);
        HashSet<string> views = new(StringComparer.Ordinal);

        foreach (PostgresGeodatabase.Found one in found.Values)
        {
            if (one.Registration is { Versioned: true, View: { } view })
            {
                views.Add(PostgresGeodatabase.Key(one.Schema, view));
            }
        }

        HashSet<long> registered = [.. found.Values.Where(f => f.Registration is not null).Select(f => f.Registration!.Id)];
        List<SourceTable> tables = [];
        List<SkippedTable> skipped = [];

        foreach (SourceTable table in listed)
        {
            string key = PostgresGeodatabase.Key(table.SchemaName, table.TableName);

            // A versioned class is offered itself, read through its view; the view beside it would be the same layer twice.
            if (views.Contains(key) || GeodatabaseClasses.IsBookkeeping(table.TableName, registered))
            {
                continue;
            }

            if (!found.TryGetValue(key, out PostgresGeodatabase.Found? one))
            {
                tables.Add(table);
                continue;
            }

            string name = $"{table.SchemaName}.{table.TableName}";
            string? column = table.GeometryColumn ?? one.StGeometryColumn;
            GeodatabaseClass said = GeodatabaseClasses.Describe(name, column, one.Columns, one.Registration);

            if (said.Refusal is { } why)
            {
                skipped.Add(new SkippedTable(name, why));
                continue;
            }

            SourceTable offered = table;

            if (said.Reading is { StGeometry: true })
            {
                (int? srid, string? kind, string? unread) = await PostgresGeodatabase
                    .ShapeAsync(connection, table.SchemaName, table.TableName, column!, cancellationToken).ConfigureAwait(false);

                if (srid is not { } reference)
                {
                    skipped.Add(new SkippedTable(name, unread!));
                    continue;
                }

                offered = offered with { GeometryColumn = column, Srid = reference, GeometryType = kind };
            }

            if (said.Reading is { } reading)
            {
                offered = offered with { Geodatabase = GeodatabaseClasses.Says(reading), Writable = false };
            }

            // The object id the geodatabase keeps is the feature's identity: a history's own key names a state of it.
            if (said.Column is { } id)
            {
                offered = offered with
                {
                    CandidateObjectIdColumn = id,
                    IdentityCandidates = [id, .. offered.IdentityCandidates.Where(c => c != id && !Graticula.Catalog.GeodatabaseReading.Keeps(c))],
                };
            }

            tables.Add(offered);
        }

        return (tables, skipped);
    }

    /// <summary>
    /// Everything publishable that this credential can actually see.
    /// </summary>
    /// <remarks>
    /// <para>
    /// Driven from the catalogue's own tables, filtered by <c>has_table_privilege</c> —
    /// so "no rows" already means "nothing you may read", not "nothing exists".
    /// That is why an empty result is reported as a hint about grants rather
    /// than as an empty database.
    /// </para>
    /// <para>
    /// <b>The object-id candidate is the interesting column.</b> ADR-013 §2a
    /// needs a unique integer, and finding it here means a layer that cannot be
    /// served through the ArcGIS surface is known at registration rather than at
    /// the first query.
    /// </para>
    /// </remarks>
    private static async Task<IReadOnlyList<SourceTable>> ListTablesAsync(
        NpgsqlConnection connection, CancellationToken cancellationToken)
    {
        // <b>Read from the catalogue directly rather than through
        // <c>geometry_columns</c>, and the reason is a measured failure.</b> That view is a
        // PostGIS compatibility shim, and its definition scans **every constraint in the
        // database** looking for pre-2.0 declarations like `CHECK (srid(geom) = 4326)`,
        // pulling the number out with `split_part(..., ' = ', 2)::integer`. Any constraint
        // whose text merely resembles that pattern poisons the whole view: on 2026-08-17 a
        // third-party schema in the same database carried
        // `CHECK ((st_srid(geometry) = srid))` — comparing against a *column* named `srid` —
        // and every read of `geometry_columns` in that database failed with
        // `22P02: invalid input syntax for type integer: "srid"`. Registering a data source
        // and listing publishable tables both stopped working, in a database where nothing
        // of ours was wrong.
        //
        // <b>That is the ordinary case for us, not an exotic one.</b> A registered source is
        // somebody else's database: their constraints, their conventions, their other
        // products. Depending on a view that any of those can break is depending on their
        // discipline instead of on the catalogue.
        //
        // The typmod is where a modern PostGIS geometry keeps its SRID and type, which is
        // exactly what the view reads for anything declared since 2.0. What is lost is a
        // column declared as bare `geometry` whose SRID lives only in an old check
        // constraint — and those are precisely the databases where the view breaks anyway.
        // Such a column reports srid 0 and is filtered out below, which is the same answer
        // the view gave when its parse failed: nothing.
        const string Sql = """
            select
              n.nspname,
              c.relname,
              a.attname,
              -- A table has no geometry column (ADR-213): no reference and no type, 0 and null as for a bare column.
              coalesce(postgis_typmod_srid(a.atttypmod), 0) as srid,
              nullif(upper(postgis_typmod_type(a.atttypmod)), 'GEOMETRY') as geometry_type,
              (
                -- A unique integer column, preferring a single-column primary
                -- key. int8 is excluded: ADR-013 §2a wants an ArcGIS object id,
                -- and JavaScript loses integer precision above 2^53.
                select ai.attname
                from pg_index i
                join pg_attribute ai
                  on ai.attrelid = i.indrelid and ai.attnum = any (i.indkey)
                where i.indrelid = c.oid
                  and i.indisunique
                  and i.indnkeyatts = 1
                  and ai.atttypid in ('int2'::regtype, 'int4'::regtype)
                order by i.indisprimary desc, ai.attnum
                limit 1
              ) as object_id_column,
              (
                -- <b>The table's own key, whatever its type — D-50.</b> Reported even
                -- when it cannot be an object id, because an operator choosing an
                -- identity column wants to see the key the table was designed around
                -- before deciding against it. A composite key reports nothing: naming
                -- one of its columns would be worse than naming none.
                select ai.attname
                from pg_index i
                join pg_attribute ai
                  on ai.attrelid = i.indrelid and ai.attnum = any (i.indkey)
                where i.indrelid = c.oid and i.indisprimary and i.indnkeyatts = 1
                limit 1
              ) as primary_key_column,
              (
                -- <b>Every candidate, not the first — D-50.</b> The single suggestion
                -- above made the console able to offer one nomination and only when an
                -- ArcGIS-shaped id already existed; everything else was typed from
                -- memory, and a wrong-but-existing column silently becomes the feature
                -- identity. Same rule as the column above, without the `limit`.
                select coalesce(array_agg(x.attname order by x.pk desc, x.attnum), '{}')
                from (
                  select distinct ai.attname, ai.attnum, bool_or(i.indisprimary) as pk
                  from pg_index i
                  join pg_attribute ai
                    on ai.attrelid = i.indrelid and ai.attnum = any (i.indkey)
                  where i.indrelid = c.oid
                    and i.indisunique
                    and i.indnkeyatts = 1
                    and ai.atttypid in ('int2'::regtype, 'int4'::regtype)
                  group by ai.attname, ai.attnum
                ) x
              ) as identity_candidates,
              -- <b>Both halves, and it asked only one until 2026-09-10 —
              -- [D-231](../../docs/architecture-debt.md).</b> `has_table_privilege` answers
              -- about the **grant**: whether this credential would be allowed to write if the
              -- relation accepted writes. It says nothing about whether the relation does, so
              -- a materialized view and a join view both came back writable and the layer
              -- document advertised `Query,Create,Update,Delete` on relations PostgreSQL
              -- refuses every write to. Measured 2026-09-10 across four kinds: by grant alone,
              -- all four are writable; `pg_column_is_updatable` gets all four right — table
              -- yes, auto-updatable view yes, join view no, materialized view no.
              --
              -- <b>The geometry column is the one asked about, and the error runs the safe
              -- way.</b> A view whose geometry is a computed expression is not updatable in
              -- that column even if others are, so this can report *not writable* for a
              -- relation that accepts some writes. Understating a capability produces a
              -- refusal somebody can ask about; overstating one produces an edit that fails
              -- after the client believed it, which is what this row is.
              --
              -- <b>A table asks the relation instead</b> (ADR-213): there is no geometry column to ask, and
              -- `pg_relation_is_updatable`'s insert, update and delete bits (4, 8, 16) are the same answer.
              pg_catalog.has_table_privilege(c.oid, 'INSERT, UPDATE, DELETE')
                and coalesce(
                  pg_catalog.pg_column_is_updatable(c.oid, a.attnum, true),
                  (pg_catalog.pg_relation_is_updatable(c.oid, true) & 28) = 28) as writable
            from pg_class c
            join pg_namespace n on n.oid = c.relnamespace
            -- <b>Left, so a relation with no geometry column comes back once, as a table — ADR-213.</b> One with
            -- several still comes back once per column, as before.
            left join lateral (
              select a.attname, a.attnum, a.atttypmod
              from pg_attribute a
              join pg_type t on t.oid = a.atttypid and t.typname = 'geometry'
              where a.attrelid = c.oid and a.attnum > 0 and not a.attisdropped
            ) a on true
            where c.relkind in ('r', 'v', 'm', 'f', 'p')
              and not pg_is_other_temp_schema(c.relnamespace)
              and n.nspname not in ('pg_catalog', 'information_schema', 'topology')
              -- <b>The same filter the view applied, and it is the reason this is not a
              -- disclosure change.</b> A table this caller cannot select from is not
              -- reported, so the list still shows what the credential may read and nothing
              -- more.
              and pg_catalog.has_table_privilege(c.oid, 'SELECT')
              and (
                postgis_typmod_srid(a.atttypmod) > 0
                -- <b>A table: no geometry or geography column at all</b> (ADR-213) — a relation whose shape is in a
                -- geography column, or in a bare geometry column with no reference, is still not one.
                or (a.attname is null
                    and not exists (
                      select 1 from pg_attribute g join pg_type gt on gt.oid = g.atttypid
                      where g.attrelid = c.oid and g.attnum > 0 and not g.attisdropped
                        and gt.typname in ('geometry', 'geography'))
                    -- <b>Never this server's own tables.</b> A platform store kept in the same database as the
                    -- data — the ordinary small deployment — would otherwise offer its members and credentials
                    -- for publishing; its schema is the one holding `platform_schema`. Nor the tables this
                    -- server keeps beside a layer's: attachments, their chunks, and history.
                    and not exists (
                      select 1 from pg_class m
                      where m.relnamespace = c.relnamespace and m.relname = 'platform_schema' and m.relkind = 'r')
                    -- The recycle bin's schema (RecycleBin.Schema): deleted layers' rows, waiting to be restored.
                    and n.nspname <> 'graticula_recycle'
                    -- Nor an extension's own relations — PostGIS's spatial_ref_sys and its two catalogue views.
                    and not exists (
                      select 1 from pg_depend d
                      where d.classid = 'pg_class'::regclass and d.objid = c.oid and d.deptype = 'e')
                    and c.relname not like '%\_\_attach'
                    and c.relname not like '%\_\_attach\_chunk'
                    and c.relname not like '%\_\_history')
              )
            order by n.nspname, c.relname
            """;

        await using NpgsqlCommand command = new(Sql, connection);
        await using NpgsqlDataReader reader =
            await command.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);

        List<SourceTable> tables = [];

        while (await reader.ReadAsync(cancellationToken).ConfigureAwait(false))
        {
            tables.Add(new SourceTable(
                reader.GetString(0),
                reader.GetString(1),
                reader.IsDBNull(2) ? null : reader.GetString(2),
                reader.GetInt32(3),
                reader.IsDBNull(4) ? null : reader.GetString(4),
                reader.IsDBNull(5) ? null : reader.GetString(5),
                reader.IsDBNull(6) ? null : reader.GetString(6),
                reader.IsDBNull(7) ? [] : reader.GetFieldValue<string[]>(7),
                !reader.IsDBNull(8) && reader.GetBoolean(8)));
        }

        return tables;
    }

    /// <inheritdoc />
    /// <remarks>
    /// <para>
    /// <b>`postgres` when the caller has not chosen a database yet, because a session has to be
    /// somewhere.</b> PostgreSQL has no way to ask a server what it holds without first connecting
    /// to one of the things it holds, and `postgres` is the maintenance database every default
    /// installation creates. A server that has had it dropped answers `3D000`, and the message
    /// says which database was tried — otherwise *that database does not exist* names a database
    /// the operator never typed.
    /// </para>
    /// <para>
    /// <b>Templates are left out and the list is not filtered by anything else.</b>
    /// `datistemplate` marks `template0` and `template1`, which exist to be copied and are not
    /// somewhere to publish from; `datallowconn` marks a database no session may enter at all.
    /// Beyond those two, what comes back is what this credential can see, including databases it
    /// cannot read a table in — because *you may connect and there is nothing here for you* is a
    /// different answer from *no such database*, and hiding the first turns it into the second.
    /// </para>
    /// </remarks>
    public async Task<DatabaseListing> ListDatabasesAsync(
        string connectionString, CancellationToken cancellationToken)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(connectionString);

        NpgsqlConnectionStringBuilder builder;

        try
        {
            builder = new NpgsqlConnectionStringBuilder(connectionString)
            {
                Timeout = (int)Timeout.TotalSeconds,
                CommandTimeout = (int)Timeout.TotalSeconds,
            };
        }
        catch (ArgumentException e)
        {
            return new DatabaseListing(
                ProbeOutcome.CannotConnect,
                $"The connection string could not be parsed: {e.Message}",
                []);
        }

        string entered = builder.Database is { Length: > 0 } named ? named : "postgres";

        builder.Database = entered;

        await using NpgsqlDataSource source =
            StoreHosts.Build(new NpgsqlDataSourceBuilder(builder.ConnectionString));

        List<string> databases = [];

        try
        {
            await using NpgsqlConnection connection =
                await source.OpenConnectionAsync(cancellationToken).ConfigureAwait(false);

            await using NpgsqlCommand command = new(
                """
                select datname from pg_database
                 where datallowconn and not datistemplate
                 order by datname
                """,
                connection);

            await using NpgsqlDataReader reader =
                await command.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);

            while (await reader.ReadAsync(cancellationToken).ConfigureAwait(false))
            {
                databases.Add(reader.GetString(0));
            }
        }
        catch (Exception e) when (e is NpgsqlException or SocketException or TimeoutException)
        {
            // <b>The probe's sentences, because they are the same failures.</b> A wrong password
            // reaching this list has to read the way it reads on the test button beside it; two
            // vocabularies for one refusal is two things to learn about one server.
            return new DatabaseListing(
                ProbeOutcome.CannotConnect,
                e is PostgresException { SqlState: "3D000" }
                    ? $"There is no database called '{entered}' on this server, so there was "
                        + "nowhere to ask from. Name one you know exists and the rest of the list "
                        + "will come with it."
                    : Describe(e),
                []);
        }

        return new DatabaseListing(
            ProbeOutcome.Usable,
            $"{databases.Count} database{(databases.Count == 1 ? string.Empty : "s")} "
            + $"on {builder.Host}:{builder.Port}.",
            databases);
    }

    private static async Task<T?> ScalarAsync<T>(
        NpgsqlConnection connection, string sql, CancellationToken cancellationToken)
        where T : class
    {
        await using NpgsqlCommand command = new(sql, connection);
        return await command.ExecuteScalarAsync(cancellationToken).ConfigureAwait(false) as T;
    }

    private static ProbeResult Failed(ProbeOutcome outcome, string message) =>
        new(outcome, message, null, null, []);

    /// <summary>
    /// A connection failure in words an administrator can act on.
    /// </summary>
    /// <remarks>
    /// The SQL state is the reliable part; Npgsql's own message is appended
    /// rather than replaced, because the provider's actual error is what
    /// ADR-017 §3.3 step 2 promises and a wrapped one helps nobody.
    /// </remarks>
    private static string Describe(Exception exception) => exception switch
    {
        // <b>Named, because *no such host* is a typo and *connection refused* is a firewall.</b> The
        // generic sentence below is true for both and sends an administrator to look at the wrong
        // thing half the time.
        SocketException { SocketErrorCode: SocketError.HostNotFound } =>
            "No host by that name. Check the spelling and, if it is a container name, that this "
            + "server is on the same network as the database.",
        SocketException { SocketErrorCode: SocketError.ConnectionRefused } =>
            "The host is there and refused the connection on that port. Either the port is wrong or "
            + "the database is not listening on it from this address.",
        SocketException e =>
            $"Could not reach the host: {e.Message} ({e.SocketErrorCode}).",
        TimeoutException =>
            "The host accepted nothing within the probe's timeout. A firewall that drops packets "
            + "silently looks exactly like this, and so does a database that is starting up.",
        // <b>No password at all is a different mistake from a wrong one, and it is the one
        // this form makes.</b> The edit dialog leaves the password empty on purpose — the
        // stored one is sealed and never read back — so *saving without retyping it* is the
        // single most likely thing to go wrong here. Npgsql answers that with a sentence about
        // SASL/SCRAM-SHA-256, which is true and tells an administrator nothing about what they
        // did. Found by a design review on 2026-09-06, doing exactly that.
        NpgsqlException e when e.Message.Contains("password", StringComparison.OrdinalIgnoreCase)
            && e.Message.Contains("SASL", StringComparison.OrdinalIgnoreCase) =>
            "This server asked for a password and none was sent. The stored one is sealed and "
            + "is never read back, so correcting a connection means typing it again — which is "
            + "also what makes saving require knowing it.",

        PostgresException { SqlState: "28P01" } =>
            "The password was rejected by the server. The host is reachable; the credential is wrong.",
        PostgresException { SqlState: "28000" } =>
            "The server refused this role, usually because pg_hba.conf does not allow it from our "
            + "address. The password may well be correct.",
        PostgresException { SqlState: "3D000" } =>
            "That database does not exist on this server.",
        PostgresException e =>
            $"The server refused the connection ({e.SqlState}): {e.MessageText}",
        _ =>
            $"Could not reach the server: {exception.Message}",
    };
}
