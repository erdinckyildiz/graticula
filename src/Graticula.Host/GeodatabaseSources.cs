using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using Graticula.Catalog;
using Graticula.Features;
using Graticula.Platform.Admin;
using Graticula.Platform.Catalog;
using Graticula.Platform.Postgres;
using Graticula.Providers.PostGis;
using Npgsql;

namespace Graticula.Host;

/// <summary>
/// What a registered database's enterprise geodatabase says of a table, asked of whichever engine the database is —
/// ADR-217, ADR-389.
/// </summary>
internal static class GeodatabaseSources
{
    /// <summary>Why nothing is written to a class of a geodatabase.</summary>
    internal const string ReadOnly =
        "it is read from an enterprise geodatabase whose table keeps more than the rows a reader sees, or a shape type only "
        + "ArcGIS writes, so it is served read only (ADR-389). Edit it with ArcGIS, or import it to have a copy that can be edited here";

    /// <summary>What a table is to the geodatabase it may be in: how it is read, or why it is not.</summary>
    /// <param name="connection">Its source's connection.</param>
    /// <param name="schema">Its schema.</param>
    /// <param name="table">Its name.</param>
    /// <param name="geometryColumn">Its shape column, or null for a table.</param>
    /// <param name="cancellation">Cancellation.</param>
    /// <returns>The class; null when the database could not be asked, which is not the same as a plain table.</returns>
    public static async Task<GeodatabaseClass?> OfAsync(
        string connection, string schema, string table, string? geometryColumn, CancellationToken cancellation)
    {
        // Asked of the databases a geodatabase lives in — PostgreSQL, SQL Server and Oracle — and of no file.
        if (GeoParquetLocator.KindOf(connection)
            is not (DataSourceKinds.PostGis or DataSourceKinds.SqlServer or DataSourceKinds.Oracle))
        {
            return GeodatabaseClass.Plain;
        }

        if (SqlEngines.For(connection) is { } sql)
        {
            return await sql.GeodatabaseAsync(connection, schema, table, geometryColumn, cancellation).ConfigureAwait(false);
        }

        try
        {
            await using NpgsqlConnection open = new(StoreHosts.ForConnection(connection));
            await open.OpenAsync(cancellation).ConfigureAwait(false);
            return await PostgresGeodatabase.DescribeAsync(open, schema, table, geometryColumn, cancellation).ConfigureAwait(false);
        }
        catch (Exception e) when (StoreOutage.Is(e) || e is ArgumentException or InvalidOperationException)
        {
            return null;
        }
    }

    /// <summary>
    /// A publication with how its table is read, or why it cannot be published.
    /// </summary>
    /// <param name="catalog">The catalogue, for the source's connection.</param>
    /// <param name="publication">What is about to be published.</param>
    /// <param name="cancellation">Cancellation.</param>
    /// <returns>The publication, unchanged for a plain table; or a sentence.</returns>
    public static async Task<(LayerPublication Publication, string? Refusal)> ForPublishAsync(
        IAdminCatalog catalog, LayerPublication publication, CancellationToken cancellation)
    {
        if (await catalog.ConnectionStringOfAsync(publication.DataSourceId, cancellation).ConfigureAwait(false)
            is not { Length: > 0 } connection)
        {
            return (publication, null);
        }

        GeodatabaseClass found = await OfAsync(
                connection, publication.SchemaName, publication.TableName, publication.GeometryColumn, cancellation)
            .ConfigureAwait(false) ?? GeodatabaseClass.Plain;

        if (found.Refusal is { } refusal)
        {
            return (publication, refusal);
        }

        if (found.Reading is null)
        {
            return (publication, null);
        }

        // <b>GDB_ARCHIVE_OID is unique, which is why somebody would name it, and it changes with every edit.</b>
        if (new[] { publication.IdentityColumn, publication.ObjectIdColumn }
                .FirstOrDefault(c => c is not null && GeodatabaseReading.Keeps(c)) is { } bookkeeping)
        {
            return (publication,
                $"'{bookkeeping}' is a column the geodatabase numbers its own history with, and a feature's number in it changes "
                + $"with every edit. Name the class's object id{(found.Column is { } id ? $", '{id}'" : string.Empty)} instead.");
        }

        return (publication with { Geodatabase = found.Reading }, null);
    }

    /// <summary>The layer a publication would make, as the engines read one.</summary>
    /// <param name="publication">The publication.</param>
    /// <returns>Its definition.</returns>
    public static LayerDefinition Definition(LayerPublication publication) =>
        new(publication.Name, publication.SchemaName, publication.TableName, publication.GeometryColumn, publication.Srid,
            publication.IdentityColumn, publication.ObjectIdColumn, isHosted: false) { Geodatabase = publication.Geodatabase };

    /// <summary>
    /// Gives a newly published layer the labels, domains and subtypes its geodatabase keeps of it — ADR-389 §5.5.
    /// </summary>
    /// <param name="layer">The layer as published.</param>
    /// <param name="contexts">For the columns it was given.</param>
    /// <param name="catalog">Where the overrides are kept.</param>
    /// <param name="store">The shared domains.</param>
    /// <param name="owner">Who published it.</param>
    /// <param name="cancellation">Cancellation.</param>
    /// <returns>What was carried and what was not, or null when the geodatabase keeps nothing of the table.</returns>
    /// <remarks>
    /// <b>After the publish and never its undoing.</b> The layer serves with its column names if this fails, as every
    /// registered layer did before it. The rules are the ones the Fields page and the geodatabase import judge by
    /// (<see cref="DomainRules"/>), so a geodatabase cannot put a domain on a layer that a person could not.
    /// </remarks>
    public static async Task<object?> CarryAsync(
        PublishedLayer layer,
        ServiceContexts contexts,
        IAdminCatalog catalog,
        IFieldDomainStore store,
        Guid? owner,
        CancellationToken cancellation)
    {
        try
        {
            if (await DefinitionsAsync(layer.ConnectionString, layer.Definition.SchemaName, layer.Definition.TableName, cancellation)
                    .ConfigureAwait(false) is not { } definitions
                || Named(definitions, layer.Definition.SchemaName, layer.Definition.TableName) is not { } table)
            {
                return null;
            }

            (_, LayerDescription described) = await contexts.TableAsync(layer, cancellation).ConfigureAwait(false);
            List<string> notCarried = [];
            Dictionary<string, FieldOverride> overrides = OverridesOf(definitions, table, layer, described, notCarried);

            List<FieldOverride> stored = await SharedDomainImport.ShareAsync(
                overrides.Values.Where(o => o.SaysSomething), store, owner, notCarried, cancellation).ConfigureAwait(false);

            if (stored.Count > 0)
            {
                await catalog.SetFieldOverridesAsync(layer.Id, stored, cancellation).ConfigureAwait(false);
                contexts.Forget(layer);
            }

            return new
            {
                labels = stored.Count(o => o.Alias is not null),
                domains = stored.Where(o => o.Domain is not null).Select(o => o.Column).ToArray(),
                subtypes = stored.Where(o => o.Subtypes is not null).Select(o => o.Column).FirstOrDefault(),
                notCarried,
            };
        }
        catch (Exception e) when (e is not OperationCanceledException)
        {
            return new
            {
                labels = 0,
                domains = Array.Empty<string>(),
                subtypes = (string?)null,
                notCarried = new[] { "The geodatabase's labels, domains and subtypes could not be read, so the layer has its column names." },
            };
        }
    }

    /// <summary>What a geodatabase's definitions say of a table's fields, as overrides keyed by the table's own columns.</summary>
    /// <param name="definitions">The definitions.</param>
    /// <param name="table">The table, as they name it.</param>
    /// <param name="layer">The layer.</param>
    /// <param name="described">Its columns.</param>
    /// <param name="notCarried">Where a sentence is added for each thing left out.</param>
    /// <returns>The overrides.</returns>
    internal static Dictionary<string, FieldOverride> OverridesOf(
        GeodatabaseDefinitions definitions, string table, PublishedLayer layer, LayerDescription described, List<string> notCarried)
    {
        Dictionary<string, FieldOverride> overrides = new(StringComparer.Ordinal);

        // The definition's own spelling of a column is not always the database's: PostgreSQL and Oracle fold case.
        string? Column(string name) =>
            described.Fields.Select(f => f.Name).FirstOrDefault(n => string.Equals(n, name, StringComparison.OrdinalIgnoreCase));

        FieldOverride For(string column) =>
            overrides.TryGetValue(column, out FieldOverride said) ? said : new FieldOverride(column, null, Hidden: false);

        IReadOnlyList<GeodatabaseField> fields = definitions.Fields(table);
        Dictionary<string, string?> own = new(StringComparer.OrdinalIgnoreCase);

        foreach (GeodatabaseField field in fields)
        {
            own[field.Name] = field.Domain;

            if (Column(field.Name) is not { } column)
            {
                continue;
            }

            if (field.Alias is { } alias && !string.Equals(alias, column, StringComparison.Ordinal))
            {
                overrides[column] = For(column) with { Alias = alias.Trim() };
            }

            if (field.Domain is null || definitions.Domain(field.Domain) is not { } given)
            {
                continue;
            }

            FieldDescription target = described.Find(column)!.Value;

            if (FieldDomainJson.ReadDomain(JsonSerializer.SerializeToElement(given), out string? unreadable) is not { } domain)
            {
                notCarried.Add($"the domain on '{column}' could not be read: {unreadable}");
            }
            else if (DomainRules.Refuse(domain, target.Type, target.MaxLength) is { } unfit)
            {
                notCarried.Add($"the domain '{domain.Name}' on '{column}': {unfit}");
            }
            else
            {
                overrides[column] = For(column) with { Domain = domain };
            }
        }

        if (definitions.Subtypes(table, own) is not { } declared
            || Column(declared["field"] as string ?? string.Empty) is not { } on)
        {
            return overrides;
        }

        if (FieldDomainJson.ReadSubtypes(on, JsonSerializer.SerializeToElement(declared), out string? wrong) is not { } read)
        {
            notCarried.Add($"the subtypes on '{on}' could not be read: {wrong}");
            return overrides;
        }

        LayerSubtypes subtypes = read with
        {
            Types = [.. read.Types.Select(t => t with
            {
                Defaults = Keyed(t.Defaults, Column),
                Domains = Keyed(t.Domains, Column),
            })],
        };

        string? refused = DomainRules.Refuse(
            subtypes,
            described,
            name => string.Equals(name, layer.Definition.IntegerIdentityColumn, StringComparison.Ordinal)
                ? "it is the layer's object id."
                : null,
            name => overrides.TryGetValue(name, out FieldOverride said) ? said.Domain : null);

        if (refused is not null)
        {
            notCarried.Add($"the subtypes on '{on}': {refused}");
        }
        else
        {
            if (For(on).Domain is { } clash)
            {
                notCarried.Add($"the domain '{clash.Name}' on '{on}': it is the subtype column, and its subtypes are its domain.");
            }

            overrides[on] = For(on) with { Domain = null, Subtypes = subtypes };
        }

        return overrides;
    }

    private static Dictionary<string, T> Keyed<T>(IEnumerable<KeyValuePair<string, T>> values, Func<string, string?> column)
    {
        Dictionary<string, T> kept = new(StringComparer.Ordinal);

        foreach ((string name, T value) in values)
        {
            if (column(name) is { } known)
            {
                kept[known] = value;
            }
        }

        return kept;
    }

    /// <summary>
    /// The name the definitions give a table: <c>owner.table</c>, or <c>database.owner.table</c>, in any case.
    /// </summary>
    private static string? Named(GeodatabaseDefinitions definitions, string schema, string table)
    {
        string wanted = $"{schema}.{table}";

        return definitions.Tables.FirstOrDefault(n => string.Equals(n, wanted, StringComparison.OrdinalIgnoreCase)
            || n.EndsWith("." + wanted, StringComparison.OrdinalIgnoreCase));
    }

    private static async Task<GeodatabaseDefinitions?> DefinitionsAsync(
        string connection, string schema, string table, CancellationToken cancellation)
    {
        if (SqlEngines.For(connection) is { } sql)
        {
            return await sql.GeodatabaseDefinitionsAsync(connection, schema, table, cancellation).ConfigureAwait(false);
        }

        if (GeoParquetLocator.KindOf(connection) is not DataSourceKinds.PostGis)
        {
            return null;
        }

        await using NpgsqlConnection open = new(StoreHosts.ForConnection(connection));
        await open.OpenAsync(cancellation).ConfigureAwait(false);
        return await PostgresGeodatabase.DefinitionsAsync(open, schema, table, cancellation).ConfigureAwait(false);
    }
}
