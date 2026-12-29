using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Graticula.Platform.Admin;
using Npgsql;

namespace Graticula.Platform.Postgres;

/// <summary>
/// What an enterprise geodatabase in PostgreSQL says of its tables, from its documented system tables — ADR-217, ADR-389.
/// </summary>
public static class PostgresGeodatabase
{
    /// <summary>A class of the geodatabase, found while listing a database.</summary>
    /// <param name="Schema">Its schema.</param>
    /// <param name="Table">Its table.</param>
    /// <param name="Columns">Its columns.</param>
    /// <param name="Registration">What the registry says, or null.</param>
    public sealed record Found(string Schema, string Table, List<GeodatabaseColumn> Columns, GeodatabaseRegistration? Registration)
    {
        /// <summary>The first <c>ST_GEOMETRY</c> column, or null.</summary>
        public string? StGeometryColumn =>
            Columns.Where(c => string.Equals(c.Type, GeodatabaseClasses.StGeometry, StringComparison.OrdinalIgnoreCase))
                .Select(c => c.Name).FirstOrDefault();
    }

    /// <summary>What one table is to the geodatabase it may be in.</summary>
    /// <param name="connection">An open connection to its database.</param>
    /// <param name="schema">Its schema.</param>
    /// <param name="table">Its name.</param>
    /// <param name="geometryColumn">Its shape column, or null for a table.</param>
    /// <param name="cancellationToken">Cancellation.</param>
    /// <returns>How it is read, or why it is not.</returns>
    public static async Task<GeodatabaseClass> DescribeAsync(
        NpgsqlConnection connection, string schema, string table, string? geometryColumn, CancellationToken cancellationToken)
    {
        IReadOnlyDictionary<string, Found> found = await ListAsync(connection, (schema, table), cancellationToken).ConfigureAwait(false);

        return found.TryGetValue(Key(schema, table), out Found? one)
            ? GeodatabaseClasses.Describe($"{schema}.{table}", geometryColumn, one.Columns, one.Registration)
            : GeodatabaseClass.Plain;
    }

    /// <summary>The key a listing is looked up by.</summary>
    /// <param name="schema">The schema.</param>
    /// <param name="table">The table.</param>
    /// <returns>The key.</returns>
    public static string Key(string schema, string table) => $"{schema.ToLowerInvariant()}.{table.ToLowerInvariant()}";

    /// <summary>
    /// Every table a geodatabase marks or registers, or that holds an <c>ST_GEOMETRY</c>, in two reads for the whole database.
    /// </summary>
    /// <param name="connection">An open connection.</param>
    /// <param name="only">One table to ask about, or null for all of them.</param>
    /// <param name="cancellationToken">Cancellation.</param>
    /// <returns>The tables, by <see cref="Key"/>.</returns>
    public static async Task<IReadOnlyDictionary<string, Found>> ListAsync(
        NpgsqlConnection connection, (string Schema, string Table)? only, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(connection);

        Dictionary<string, GeodatabaseRegistration> registered = new(StringComparer.Ordinal);

        // The versioned view by the name the registry gives it, and by the name it has when it gives none.
        await using (NpgsqlCommand registry = new(
            """
            select r.owner, r.table_name, r.registration_id,
                   to_jsonb(r) ->> 'rowid_column',
                   to_regclass(quote_ident(r.owner) || '.a' || r.registration_id) is not null,
                   case when v.name is not null
                          and has_table_privilege(to_regclass(quote_ident(r.owner) || '.' || quote_ident(v.name)), 'SELECT')
                        then v.name end
              from sde.sde_table_registry r
              left join lateral (
                select n.name
                  from (values (1, lower(to_jsonb(r) ->> 'imv_view_name')), (2, lower(r.table_name) || '_evw')) as n(at, name)
                 where n.name <> '' and to_regclass(quote_ident(r.owner) || '.' || quote_ident(n.name)) is not null
                 order by n.at limit 1) v on true
             where @schema::text is null or (lower(r.owner) = lower(@schema) and lower(r.table_name) = lower(@table))
            """, connection))
        {
            Bind(registry, only);

            try
            {
                await using NpgsqlDataReader reader = await registry.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);

                while (await reader.ReadAsync(cancellationToken).ConfigureAwait(false))
                {
                    registered[Key(reader.GetString(0), reader.GetString(1))] = new GeodatabaseRegistration(
                        Convert.ToInt64(reader.GetValue(2), CultureInfo.InvariantCulture),
                        reader.IsDBNull(3) ? null : reader.GetString(3),
                        reader.GetBoolean(4),
                        reader.IsDBNull(5) ? null : reader.GetString(5));
                }
            }
            catch (PostgresException missing) when (missing.SqlState is "42P01" or "3F000" or "42501")
            {
                // No geodatabase registry here, or not readable: the columns still say what they say.
            }
        }

        Dictionary<string, Found> found = new(StringComparer.Ordinal);

        await using (NpgsqlCommand columns = new(
            """
            select n.nspname, c.relname, a.attname, t.typname
              from pg_class c
              join pg_namespace n on n.oid = c.relnamespace
              join pg_attribute a on a.attrelid = c.oid and a.attnum > 0 and not a.attisdropped
              join pg_type t on t.oid = a.atttypid
             where c.relkind in ('r', 'v', 'm', 'f', 'p')
               and n.nspname not in ('pg_catalog', 'information_schema', 'sde')
               and has_column_privilege(c.oid, a.attnum, 'SELECT')
               and (@schema::text is null or (n.nspname = @schema and c.relname = @table))
               and (lower(n.nspname) || '.' || lower(c.relname) = any(@registered)
                    or exists (
                      select 1 from pg_attribute m join pg_type mt on mt.oid = m.atttypid
                       where m.attrelid = c.oid and m.attnum > 0 and not m.attisdropped
                         and (upper(m.attname) = any(@markers) or mt.typname = 'st_geometry')))
             order by n.nspname, c.relname, a.attnum
            """, connection))
        {
            Bind(columns, only);
            columns.Parameters.AddWithValue("markers", GeodatabaseClasses.MarkerColumns.ToArray());
            columns.Parameters.AddWithValue("registered", registered.Keys.ToArray());

            await using NpgsqlDataReader reader = await columns.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);

            while (await reader.ReadAsync(cancellationToken).ConfigureAwait(false))
            {
                string key = Key(reader.GetString(0), reader.GetString(1));

                if (!found.TryGetValue(key, out Found? entry))
                {
                    registered.TryGetValue(key, out GeodatabaseRegistration? says);
                    found[key] = entry = new Found(reader.GetString(0), reader.GetString(1), [], says);
                }

                entry.Columns.Add(new GeodatabaseColumn(reader.GetString(2), reader.GetString(3)));
            }
        }

        return found;
    }

    /// <summary>The reference and the kind of the shapes an <c>ST_GEOMETRY</c> column holds, from its first row.</summary>
    /// <param name="connection">An open connection.</param>
    /// <param name="schema">The table's schema.</param>
    /// <param name="table">The table.</param>
    /// <param name="column">The column.</param>
    /// <param name="cancellationToken">Cancellation.</param>
    /// <returns>
    /// The EPSG code, null when the geodatabase's own reference names none; the kind, null when there is no shape; and why
    /// neither could be read, or null.
    /// </returns>
    /// <remarks>
    /// <b>The type keeps the geodatabase's number for a reference, not an authority's</b>, so it is looked up in
    /// <c>sde_spatial_references</c>, which Esri documents in the <c>public</c> schema and which some releases keep in
    /// <c>sde</c>.
    /// </remarks>
    public static async Task<(int? Srid, string? Kind, string? Why)> ShapeAsync(
        NpgsqlConnection connection, string schema, string table, string column, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(connection);

        static string Quote(string name) => '"' + name.Replace("\"", "\"\"", StringComparison.Ordinal) + '"';

        string shape = Quote(column);
        long own;
        string? kind;

        try
        {
            await using NpgsqlCommand first = new(
                $"select sde.st_srid(s), upper(public.geometrytype(public.st_geomfromwkb(sde.st_asbinary(s)))) "
                + $"from (select {shape} as s from {Quote(schema)}.{Quote(table)} where {shape} is not null limit 1) f", connection);

            await using NpgsqlDataReader reader = await first.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);

            if (!await reader.ReadAsync(cancellationToken).ConfigureAwait(false) || reader.IsDBNull(0))
            {
                return (null, null, $"Its column {column} holds no shape yet, and a geodatabase's reference is read from one.");
            }

            own = Convert.ToInt64(reader.GetValue(0), CultureInfo.InvariantCulture);
            kind = reader.IsDBNull(1) ? null : reader.GetString(1);
        }
        catch (PostgresException refused)
        {
            return (null, null, $"Its column {column} is Esri's ST_GEOMETRY and could not be read through the geodatabase's SQL "
                + $"functions: {refused.MessageText}.");
        }

        foreach (string place in (string[])["public", "sde"])
        {
            try
            {
                await using NpgsqlCommand look = new(
                    $"select auth_srid from {place}.sde_spatial_references where srid = @srid and upper(coalesce(auth_name, 'EPSG')) in ('EPSG', 'ESRI')",
                    connection);
                look.Parameters.AddWithValue("srid", own);

                if (await look.ExecuteScalarAsync(cancellationToken).ConfigureAwait(false) is { } code and not DBNull
                    && Convert.ToInt32(code, CultureInfo.InvariantCulture) is > 0 and var srid)
                {
                    return (srid, kind, null);
                }
            }
            catch (PostgresException missing) when (missing.SqlState is "42P01" or "3F000" or "42501" or "42703")
            {
                // Kept in the other schema.
            }
        }

        return (null, kind, $"Its shapes are in the geodatabase's spatial reference {own.ToString(CultureInfo.InvariantCulture)}, "
            + "which names no EPSG code this server could look up.");
    }

    /// <summary>
    /// The definitions the geodatabase keeps of one table and of every domain — labels, domains and subtypes — or null when
    /// there are none to read.
    /// </summary>
    /// <param name="connection">An open connection.</param>
    /// <param name="schema">The table's schema.</param>
    /// <param name="table">The table.</param>
    /// <param name="cancellationToken">Cancellation.</param>
    /// <returns>The definitions.</returns>
    public static async Task<GeodatabaseDefinitions?> DefinitionsAsync(
        NpgsqlConnection connection, string schema, string table, CancellationToken cancellationToken)
    {
        try
        {
            await using NpgsqlCommand command = new(
                """
                select i.definition::text
                  from sde.gdb_items i join sde.gdb_itemtypes t on t.uuid = i.type
                 where i.definition is not null
                   and (t.name in ('Coded Value Domain', 'Range Domain')
                        or lower(i.name) = lower(@name) or lower(i.name) like '%.' || lower(replace(replace(@name, '\', '\\'), '_', '\_')))
                """, connection);
            command.Parameters.AddWithValue("name", $"{schema}.{table}");

            await using NpgsqlDataReader reader = await command.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);
            GeodatabaseDefinitions found = new();

            while (await reader.ReadAsync(cancellationToken).ConfigureAwait(false))
            {
                found.Add(reader.GetString(0));
            }

            return found;
        }
        catch (PostgresException missing) when (missing.SqlState is "42P01" or "3F000" or "42501" or "42703" or "42883")
        {
            return null;
        }
    }

    private static void Bind(NpgsqlCommand command, (string Schema, string Table)? only)
    {
        command.Parameters.Add(new NpgsqlParameter("schema", NpgsqlTypes.NpgsqlDbType.Text) { Value = (object?)only?.Schema ?? DBNull.Value });
        command.Parameters.Add(new NpgsqlParameter("table", NpgsqlTypes.NpgsqlDbType.Text) { Value = (object?)only?.Table ?? DBNull.Value });
    }
}
