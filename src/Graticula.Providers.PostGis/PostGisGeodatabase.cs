using System;
using System.Globalization;
using Graticula.Catalog;

namespace Graticula.Providers.PostGis;

/// <summary>A class of an enterprise geodatabase in PostgreSQL, as a relation a statement reads — ADR-389.</summary>
/// <remarks>
/// <b>Esri's documented SQL functions and column names only.</b> <c>sde.st_asbinary</c> hands an <c>ST_GEOMETRY</c> over as
/// the OGC's binary, which PostGIS reads; <c>sde.st_envintersects</c> tests a box against the type's own spatial index.
/// </remarks>
public static class PostGisGeodatabase
{
    /// <summary>What a layer's rows are read from: its table, or the class's rows now.</summary>
    /// <param name="layer">The layer.</param>
    /// <returns>The relation, without an alias.</returns>
    public static string Relation(LayerDefinition layer)
    {
        ArgumentNullException.ThrowIfNull(layer);

        return layer.Geodatabase is null ? layer.QuotedTable : layer.ReadFrom("'9999-01-01'", column => Shape(column, layer.Srid));
    }

    /// <summary>The same relation where a statement needs it named.</summary>
    /// <param name="layer">The layer.</param>
    /// <param name="alias">The name.</param>
    /// <returns>The relation and its name.</returns>
    internal static string Named(LayerDefinition layer, string alias) => $"{Relation(layer)} {alias}";

    /// <summary>An <c>ST_GEOMETRY</c> value as a PostGIS geometry in the layer's reference.</summary>
    /// <param name="value">The column, or an expression of the type.</param>
    /// <param name="srid">The layer's reference.</param>
    /// <returns>The expression.</returns>
    public static string Shape(string value, int srid) =>
        $"public.st_setsrid(public.st_geomfromwkb(sde.st_asbinary({value})), {srid.ToString(CultureInfo.InvariantCulture)})";

    /// <summary>
    /// A box test on the stored <c>ST_GEOMETRY</c> column, which its own index can answer, or null for any other layer.
    /// </summary>
    /// <param name="layer">The layer.</param>
    /// <param name="box">A PostGIS geometry in the layer's reference whose envelope is the box.</param>
    /// <param name="alias">The relation's alias with its dot, or nothing.</param>
    /// <returns>The clause.</returns>
    internal static string? Near(LayerDefinition layer, string box, string alias = "") =>
        layer.Geodatabase is { StGeometry: true } && layer.GeometryColumn is { } column
            ? $"sde.st_envintersects({alias}{LayerDefinition.Quote(column)}, st_xmin({box}), st_ymin({box}), st_xmax({box}), st_ymax({box}))"
            : null;
}
