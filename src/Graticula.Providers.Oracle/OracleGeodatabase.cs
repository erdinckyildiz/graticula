using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Graticula.Catalog;
using Graticula.Platform.Admin;
using Oracle.ManagedDataAccess.Client;

namespace Graticula.Providers.Oracle;

/// <summary>
/// What an enterprise geodatabase in Oracle says of its tables, from its documented system tables, and how a class of it is
/// read — ADR-217, ADR-389.
/// </summary>
/// <remarks>
/// <b><c>ST_GEOMETRY</c> is read through Esri's documented SQL functions</b> — <c>sde.st_asbinary</c>,
/// <c>sde.st_envintersects</c>, <c>sde.st_minx</c> and its three sisters — which need the geodatabase's own external library
/// set up in the database, as ArcGIS's own SQL access to it does.
/// </remarks>
public static class OracleGeodatabase
{
    /// <summary>A class of the geodatabase, found while listing a database.</summary>
    /// <param name="Schema">Its schema.</param>
    /// <param name="Table">Its table.</param>
    /// <param name="Columns">Its columns.</param>
    /// <param name="Registration">What the registry says, or null.</param>
    internal sealed record Found(string Schema, string Table, List<GeodatabaseColumn> Columns, GeodatabaseRegistration? Registration);

    /// <summary>What a layer's rows are read from: its table, or the class's rows now.</summary>
    /// <param name="layer">The layer.</param>
    /// <returns>The relation, without an alias.</returns>
    public static string Relation(LayerDefinition layer)
    {
        ArgumentNullException.ThrowIfNull(layer);

        // An ST_GEOMETRY stays the column it is: this engine's reader takes binary from a shape, never an SDO_GEOMETRY.
        return layer.ReadFrom("date '9999-01-01'");
    }

    /// <summary>What one table is to the geodatabase it may be in; a plain table as well when it could not be asked.</summary>
    /// <param name="locator">The data source's locator.</param>
    /// <param name="schema">The table's owner.</param>
    /// <param name="table">The table.</param>
    /// <param name="geometryColumn">Its shape column, or null for a table.</param>
    /// <param name="cancellationToken">Cancellation.</param>
    /// <returns>How it is read, or why it is not; null when the database could not be asked.</returns>
    public static async Task<GeodatabaseClass?> DescribeAsync(
        string locator, string schema, string table, string? geometryColumn, CancellationToken cancellationToken)
    {
        try
        {
            await using OracleConnection connection = await OracleConnections.OpenAsync(
                OracleConnections.For(locator, pooling: true), cancellationToken).ConfigureAwait(false);

            return (await ListAsync(connection, (schema, table), cancellationToken).ConfigureAwait(false))
                .TryGetValue(Key(schema, table), out Found? one)
                    ? GeodatabaseClasses.Describe($"{schema}.{table}", geometryColumn, one.Columns, one.Registration)
                    : GeodatabaseClass.Plain;
        }
        catch (OracleException)
        {
            // Could not be asked, which is not "a plain table": the daily look leaves such a layer as it was.
            return null;
        }
    }

    /// <summary>The definitions the geodatabase keeps of one table and of every domain, or null when there are none to read.</summary>
    /// <param name="locator">The data source's locator.</param>
    /// <param name="schema">The table's owner.</param>
    /// <param name="table">The table.</param>
    /// <param name="cancellationToken">Cancellation.</param>
    /// <returns>The definitions.</returns>
    public static async Task<GeodatabaseDefinitions?> DefinitionsAsync(
        string locator, string schema, string table, CancellationToken cancellationToken)
    {
        try
        {
            await using OracleConnection connection = await OracleConnections.OpenAsync(
                OracleConnections.For(locator, pooling: true), cancellationToken).ConfigureAwait(false);

            // The documented view that hands the definitions over as text; the table keeps them in Esri's own XML type.
            await using OracleCommand command = new(
                """
                select i.definition
                  from sde.gdb_items_vw i join sde.gdb_itemtypes t on t.uuid = i.type
                 where i.definition is not null
                   and (t.name in ('Coded Value Domain', 'Range Domain') or upper(i.name) = upper(:name))
                """, connection) { BindByName = true };
            command.Parameters.Add("name", $"{schema}.{table}");
            command.InitialLOBFetchSize = -1;

            await using OracleDataReader reader = await command.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);
            GeodatabaseDefinitions found = new();

            while (await reader.ReadAsync(cancellationToken).ConfigureAwait(false))
            {
                found.Add(reader.GetString(0));
            }

            return found;
        }
        catch (OracleException)
        {
            return null;
        }
    }

    /// <summary>The key a listing is looked up by.</summary>
    internal static string Key(string schema, string table) => $"{schema}.{table}".ToUpperInvariant();

    /// <summary>
    /// Every table a geodatabase marks or registers, or that holds an <c>ST_GEOMETRY</c>, in two reads for the whole database.
    /// </summary>
    /// <param name="connection">An open connection.</param>
    /// <param name="only">One table to ask about, or null for all of them.</param>
    /// <param name="cancellation">Cancellation.</param>
    /// <returns>The tables, by <see cref="Key"/>.</returns>
    internal static async Task<IReadOnlyDictionary<string, Found>> ListAsync(
        OracleConnection connection, (string Schema, string Table)? only, CancellationToken cancellation)
    {
        Dictionary<string, GeodatabaseRegistration> registered = new(StringComparer.Ordinal);

        // The registry an Oracle geodatabase keeps as SDE.TABLE_REGISTRY, readable only where granted.
        try
        {
            await using OracleCommand registry = new(
                """
                select r.owner, r.table_name, r.registration_id, r.rowid_column,
                       (select count(*) from all_tables a where a.owner = r.owner and a.table_name = 'A' || r.registration_id),
                       (select min(v.view_name) keep (dense_rank first order by case when v.view_name = upper(r.imv_view_name) then 0 else 1 end)
                          from all_views v
                         where v.owner = r.owner and v.view_name in (upper(r.imv_view_name), r.table_name || '_EVW'))
                  from sde.table_registry r
                 where :s is null or (r.owner = :s and r.table_name = :t)
                """, connection) { BindByName = true };
            Bind(registry, only);
            await using OracleDataReader reader = await registry.ExecuteReaderAsync(cancellation).ConfigureAwait(false);

            while (await reader.ReadAsync(cancellation).ConfigureAwait(false))
            {
                registered[Key(reader.GetString(0), reader.GetString(1))] = new GeodatabaseRegistration(
                    Convert.ToInt64(reader.GetValue(2), CultureInfo.InvariantCulture),
                    reader.IsDBNull(3) ? null : reader.GetString(3),
                    Convert.ToInt64(reader.GetValue(4), CultureInfo.InvariantCulture) > 0,
                    reader.IsDBNull(5) ? null : reader.GetString(5));
            }
        }
        catch (OracleException missing) when (missing.Number is 942 or 1031 or 41900)
        {
            // No geodatabase here, or its registry is not readable by this user: the columns still say what they say.
        }

        // <b>Esri's type, by its owner</b>: Oracle Spatial has an ST_GEOMETRY of its own, in MDSYS, that none of SDE's functions read. The tables are found first and their columns joined on: asked
        // in one filter, a database's two hundred thousand dictionary columns took minutes; this takes a few seconds.
        string markers = string.Join(", ", GeodatabaseClasses.MarkerColumns.Select(m => $"'{m}'"));
        Dictionary<string, Found> found = new(StringComparer.Ordinal);

        await using (OracleCommand command = new(
            $"""
            with wanted as (
              select /*+ materialize */ m.owner, m.table_name from all_tab_columns m
               where (:s is null or (m.owner = :s and m.table_name = :t)) and m.column_name in ({markers})
              union
              select m.owner, m.table_name from all_tab_columns m
               where (:s is null or (m.owner = :s and m.table_name = :t)) and m.data_type = 'ST_GEOMETRY' and m.data_type_owner = 'SDE'
              union
              select j.o, j.n from json_table(:registered, '$[*]' columns (o varchar2(128) path '$[0]', n varchar2(128) path '$[1]')) j)
            select /*+ leading(w) use_nl(c) */ c.owner, c.table_name, c.column_name,
                   case when c.data_type <> 'ST_GEOMETRY' or c.data_type_owner = 'SDE' then c.data_type end
              from wanted w join all_tab_columns c on c.owner = w.owner and c.table_name = w.table_name
             where c.owner <> 'SDE'
             order by c.owner, c.table_name, c.column_id
            """, connection) { BindByName = true })
        {
            Bind(command, only);
            command.Parameters.Add("registered", OracleDbType.Clob, System.Text.Json.JsonSerializer.Serialize(registered.Keys.Select(k => k.Split('.', 2))), System.Data.ParameterDirection.Input);

            await using OracleDataReader reader = await command.ExecuteReaderAsync(cancellation).ConfigureAwait(false);

            while (await reader.ReadAsync(cancellation).ConfigureAwait(false))
            {
                string key = Key(reader.GetString(0), reader.GetString(1));

                if (!found.TryGetValue(key, out Found? entry))
                {
                    registered.TryGetValue(key, out GeodatabaseRegistration? says);
                    found[key] = entry = new Found(reader.GetString(0), reader.GetString(1), [], says);
                }

                entry.Columns.Add(new GeodatabaseColumn(reader.GetString(2), reader.IsDBNull(3) ? string.Empty : reader.GetString(3)));
            }
        }

        return found;
    }

    /// <summary>The reference and the kind of the shapes an <c>ST_GEOMETRY</c> column holds, from its first row.</summary>
    /// <returns>The EPSG code, the kind, and why neither could be read; see the PostgreSQL reader of the same question.</returns>
    internal static async Task<(int? Srid, string? Kind, string? Why)> ShapeAsync(
        OracleConnection connection, string schema, string table, string column, CancellationToken cancellation)
    {
        string shape = "t." + LayerDefinition.Quote(column);
        long own;
        string? kind;

        try
        {
            await using OracleCommand first = new(
                $"select sde.st_srid({shape}), upper(sde.st_geometrytype({shape})) "
                + $"from {LayerDefinition.Quote(schema)}.{LayerDefinition.Quote(table)} t where {shape} is not null and rownum = 1", connection);
            await using OracleDataReader reader = await first.ExecuteReaderAsync(cancellation).ConfigureAwait(false);

            if (!await reader.ReadAsync(cancellation).ConfigureAwait(false) || reader.IsDBNull(0))
            {
                return (null, null, $"Its column {column} holds no shape yet, and a geodatabase's reference is read from one.");
            }

            own = Convert.ToInt64(reader.GetValue(0), CultureInfo.InvariantCulture);
            kind = reader.IsDBNull(1) ? null : reader.GetString(1);
        }
        catch (OracleException refused)
        {
            return (null, null, $"Its column {column} is Esri's ST_GEOMETRY and could not be read through the geodatabase's SQL "
                + $"functions: {refused.Message}");
        }

        if (kind is not null && kind.StartsWith("ST_", StringComparison.Ordinal))
        {
            kind = kind[3..];
        }

        try
        {
            await using OracleCommand look = new(
                "select auth_srid from sde.st_spatial_references where srid = :srid and upper(nvl(auth_name, 'EPSG')) in ('EPSG', 'ESRI')",
                connection) { BindByName = true };
            look.Parameters.Add("srid", own);

            if (await look.ExecuteScalarAsync(cancellation).ConfigureAwait(false) is { } code and not DBNull
                && Convert.ToInt32(code, CultureInfo.InvariantCulture) is > 0 and var srid)
            {
                return (srid, kind, null);
            }
        }
        catch (OracleException)
        {
            // Not readable by this user, which the sentence below covers.
        }

        return (null, kind, $"Its shapes are in the geodatabase's spatial reference {own.ToString(CultureInfo.InvariantCulture)}, "
            + "which names no EPSG code this server could look up.");
    }

    private static void Bind(OracleCommand command, (string Schema, string Table)? only)
    {
        command.Parameters.Add("s", OracleDbType.Varchar2, (object?)only?.Schema ?? DBNull.Value, System.Data.ParameterDirection.Input);
        command.Parameters.Add("t", OracleDbType.Varchar2, (object?)only?.Table ?? DBNull.Value, System.Data.ParameterDirection.Input);
    }
}
