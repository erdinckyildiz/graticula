using System;
using System.Globalization;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;
using Npgsql;

namespace Graticula.Host;

/// <summary>What one unit of a coordinate system is.</summary>
/// <param name="Name"><c>degrees</c>, <c>metres</c>, <c>feet</c>, <c>usFeet</c>, or the definition's own word for another.</param>
/// <param name="Metres">How many metres it is; for degrees, a degree of latitude.</param>
internal sealed record SpatialUnit(string Name, double Metres)
{
    /// <summary>A millimetre in it, as a distance people can read: ArcGIS's tolerance for new data.</summary>
    public double Millimetre => Name switch
    {
        "metres" => 0.001,
        "feet" or "usFeet" => 0.00328,
        "degrees" => 0.00000001,
        _ => double.Parse((0.001 / Metres).ToString("G3", CultureInfo.InvariantCulture), CultureInfo.InvariantCulture),
    };
}

/// <summary>
/// Reads the unit of a coordinate system from the datastore's own definition of it — ADR-370 §5.10. A tolerance or a stated
/// length means nothing without it: a thousandth is a millimetre in one system and a hundred metres in another.
/// </summary>
internal static partial class SpatialUnits
{
    /// <summary>The unit of a coordinate system; metres where the datastore does not know it.</summary>
    /// <param name="db">The datastore.</param>
    /// <param name="srid">The system.</param>
    /// <param name="cancellation">Cancellation.</param>
    /// <returns>It.</returns>
    public static async Task<SpatialUnit> OfAsync(NpgsqlDataSource db, int srid, CancellationToken cancellation)
    {
        return Read(await DefinitionOfAsync(db, srid, cancellation).ConfigureAwait(false));
    }

    /// <summary>The definition of a coordinate system, or null when the database has none.</summary>
    /// <param name="db">The database.</param>
    /// <param name="srid">Its number.</param>
    /// <param name="cancellation">Cancellation.</param>
    /// <returns>Its WKT.</returns>
    public static async Task<string?> DefinitionOfAsync(NpgsqlDataSource db, int srid, CancellationToken cancellation)
    {
        await using NpgsqlCommand command = db.CreateCommand("select srtext from spatial_ref_sys where srid = @srid");
        command.Parameters.AddWithValue("srid", srid);
        return await command.ExecuteScalarAsync(cancellation).ConfigureAwait(false) as string;
    }

    /// <summary>The unit a definition gives its horizontal coordinates.</summary>
    /// <param name="wkt">The definition, or null.</param>
    /// <returns>It.</returns>
    public static SpatialUnit Read(string? wkt)
    {
        SpatialUnit metres = new("metres", 1);

        if (string.IsNullOrEmpty(wkt))
        {
            return metres;
        }

        // The geographic system inside a projected one names its own unit first; a vertical system's comes after both.
        bool projected = wkt.Contains("PROJCS[", StringComparison.Ordinal);
        MatchCollection units = Unit().Matches(wkt);

        if (!projected)
        {
            return wkt.Contains("GEOGCS[", StringComparison.Ordinal) ? new SpatialUnit("degrees", 111_319.49079327358) : metres;
        }

        if (units.Count < 2 || !double.TryParse(units[1].Groups[2].ValueSpan, NumberStyles.Float, CultureInfo.InvariantCulture, out double size) || size <= 0)
        {
            return metres;
        }

        return Math.Abs(size - 1) < 1e-12 ? metres
            : Math.Abs(size - 0.3048) < 1e-9 ? new SpatialUnit("feet", 0.3048)
            : Math.Abs(size - (1200.0 / 3937)) < 1e-9 ? new SpatialUnit("usFeet", 1200.0 / 3937)
            : new SpatialUnit(units[1].Groups[1].Value, size);
    }

    [GeneratedRegex("""(?<![A-Z])UNIT\["([^"]*)",\s*([0-9.eE+-]+)""")]
    private static partial Regex Unit();
}
