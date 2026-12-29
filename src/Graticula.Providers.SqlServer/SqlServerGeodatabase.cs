using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Graticula.Catalog;
using Graticula.Platform.Admin;
using Microsoft.Data.SqlClient;

namespace Graticula.Providers.SqlServer;

/// <summary>
/// What an enterprise geodatabase in SQL Server says of its tables, from its documented system tables, and how a class of it is
/// read — ADR-217, ADR-389.
/// </summary>
public static class SqlServerGeodatabase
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

        return layer.ReadFrom("'99990101'");
    }

    /// <summary>What one table is to the geodatabase it may be in; a plain table as well when it could not be asked.</summary>
    /// <param name="locator">The data source's locator.</param>
    /// <param name="schema">The table's schema.</param>
    /// <param name="table">The table.</param>
    /// <param name="geometryColumn">Its shape column, or null for a table.</param>
    /// <param name="cancellationToken">Cancellation.</param>
    /// <returns>How it is read, or why it is not; null when the database could not be asked.</returns>
    public static async Task<GeodatabaseClass?> DescribeAsync(
        string locator, string schema, string table, string? geometryColumn, CancellationToken cancellationToken)
    {
        try
        {
            await using SqlConnection connection = await SqlServerConnections.OpenAsync(
                SqlServerConnections.For(locator, pooling: true), cancellationToken).ConfigureAwait(false);

            return (await ListAsync(connection, (schema, table), cancellationToken).ConfigureAwait(false))
                .TryGetValue(Key(schema, table), out Found? one)
                    ? GeodatabaseClasses.Describe($"{schema}.{table}", geometryColumn, one.Columns, one.Registration)
                    : GeodatabaseClass.Plain;
        }
        catch (SqlException)
        {
            // Could not be asked, which is not "a plain table": the daily look leaves such a layer as it was.
            return null;
        }
    }

    /// <summary>The definitions the geodatabase keeps of one table and of every domain, or null when there are none to read.</summary>
    /// <param name="locator">The data source's locator.</param>
    /// <param name="schema">The table's schema.</param>
    /// <param name="table">The table.</param>
    /// <param name="cancellationToken">Cancellation.</param>
    /// <returns>The definitions.</returns>
    public static async Task<GeodatabaseDefinitions?> DefinitionsAsync(
        string locator, string schema, string table, CancellationToken cancellationToken)
    {
        try
        {
            await using SqlConnection connection = await SqlServerConnections.OpenAsync(
                SqlServerConnections.For(locator, pooling: true), cancellationToken).ConfigureAwait(false);

            foreach (string place in (string[])["sde", "dbo"])
            {
                await using (SqlCommand there = new($"select object_id(N'{place}.GDB_ITEMS')", connection))
                {
                    if (await there.ExecuteScalarAsync(cancellationToken).ConfigureAwait(false) is null or DBNull)
                    {
                        continue;
                    }
                }

                await using SqlCommand command = new(
                    $"""
                    select cast(i.Definition as nvarchar(max))
                      from {place}.GDB_ITEMS i join {place}.GDB_ITEMTYPES t on t.UUID = i.Type
                     where i.Definition is not null
                       and (t.Name in (N'Coded Value Domain', N'Range Domain')
                            or lower(i.Name) = lower(@name) or lower(right(i.Name, len(@name) + 1)) = lower(N'.' + @name))
                    """, connection);
                command.Parameters.AddWithValue("@name", $"{schema}.{table}");

                await using SqlDataReader reader = await command.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);
                GeodatabaseDefinitions found = new();

                while (await reader.ReadAsync(cancellationToken).ConfigureAwait(false))
                {
                    found.Add(reader.GetString(0));
                }

                return found;
            }

            return null;
        }
        catch (SqlException)
        {
            return null;
        }
    }

    /// <summary>The key a listing is looked up by.</summary>
    internal static string Key(string schema, string table) => $"{schema}.{table}".ToLowerInvariant();

    /// <summary>Every table a geodatabase marks or registers, in two reads for the whole database.</summary>
    /// <param name="connection">An open connection.</param>
    /// <param name="only">One table to ask about, or null for all of them.</param>
    /// <param name="cancellation">Cancellation.</param>
    /// <returns>The tables, by <see cref="Key"/>.</returns>
    internal static async Task<IReadOnlyDictionary<string, Found>> ListAsync(
        SqlConnection connection, (string Schema, string Table)? only, CancellationToken cancellation)
    {
        Dictionary<string, GeodatabaseRegistration> registered = new(StringComparer.Ordinal);

        // <b>A geodatabase is owned by `sde` or by `dbo`</b>, whichever the person who made it chose; its registry is there.
        foreach (string place in (string[])["sde", "dbo"])
        {
            await using (SqlCommand there = new($"select object_id(N'{place}.SDE_table_registry')", connection))
            {
                if (await there.ExecuteScalarAsync(cancellation).ConfigureAwait(false) is null or DBNull)
                {
                    continue;
                }
            }

            await using SqlCommand registry = new(
                $"""
                select r.owner, r.table_name, r.registration_id, r.rowid_column,
                       case when object_id(quotename(r.owner) + N'.' + quotename(N'a' + cast(r.registration_id as nvarchar(20)))) is not null then 1 else 0 end,
                       case when object_id(quotename(r.owner) + N'.' + quotename(r.imv_view_name)) is not null then r.imv_view_name
                            when object_id(quotename(r.owner) + N'.' + quotename(r.table_name + N'_evw')) is not null then r.table_name + N'_evw' end
                  from {place}.SDE_table_registry r
                 where @s is null or (r.owner = @s and r.table_name = @t)
                """, connection);
            Bind(registry, only);
            await using SqlDataReader reader = await registry.ExecuteReaderAsync(cancellation).ConfigureAwait(false);

            while (await reader.ReadAsync(cancellation).ConfigureAwait(false))
            {
                registered[Key(reader.GetString(0), reader.GetString(1))] = new GeodatabaseRegistration(
                    Convert.ToInt64(reader.GetValue(2), CultureInfo.InvariantCulture),
                    reader.IsDBNull(3) ? null : reader.GetString(3),
                    reader.GetInt32(4) == 1,
                    reader.IsDBNull(5) ? null : reader.GetString(5));
            }
        }

        string markers = string.Join(", ", GeodatabaseClasses.MarkerColumns.Select(m => $"'{m}'"));
        Dictionary<string, Found> found = new(StringComparer.Ordinal);

        await using (SqlCommand command = new(
            $"""
            select c.TABLE_SCHEMA, c.TABLE_NAME, c.COLUMN_NAME, c.DATA_TYPE
              from INFORMATION_SCHEMA.COLUMNS c
             where (@s is null or (c.TABLE_SCHEMA = @s and c.TABLE_NAME = @t))
               and (lower(c.TABLE_SCHEMA + N'.' + c.TABLE_NAME) in (select value from openjson(@registered))
                    or exists (select 1 from INFORMATION_SCHEMA.COLUMNS m
                                where m.TABLE_SCHEMA = c.TABLE_SCHEMA and m.TABLE_NAME = c.TABLE_NAME
                                  and upper(m.COLUMN_NAME) in ({markers})))
             order by c.TABLE_SCHEMA, c.TABLE_NAME, c.ORDINAL_POSITION
            """, connection))
        {
            Bind(command, only);
            command.Parameters.AddWithValue("@registered", System.Text.Json.JsonSerializer.Serialize(registered.Keys));

            await using SqlDataReader reader = await command.ExecuteReaderAsync(cancellation).ConfigureAwait(false);

            while (await reader.ReadAsync(cancellation).ConfigureAwait(false))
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

    private static void Bind(SqlCommand command, (string Schema, string Table)? only)
    {
        command.Parameters.Add("@s", System.Data.SqlDbType.NVarChar, 128).Value = (object?)only?.Schema ?? DBNull.Value;
        command.Parameters.Add("@t", System.Data.SqlDbType.NVarChar, 128).Value = (object?)only?.Table ?? DBNull.Value;
    }
}
