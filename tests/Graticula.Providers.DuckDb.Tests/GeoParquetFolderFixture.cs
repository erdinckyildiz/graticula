using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Graticula.Geometries;
using Graticula.Testing;

namespace Graticula.Providers.DuckDb.Tests;

/// <summary>A temporary folder of GeoParquet files, deleted afterwards.</summary>
internal sealed class TemporaryFolder : IDisposable
{
    public TemporaryFolder()
    {
        Path = System.IO.Path.Combine(System.IO.Path.GetTempPath(), "graticula-geoparquet-" + Guid.NewGuid().ToString("n")[..12]);
        Directory.CreateDirectory(Path);
    }

    public string Path { get; }

    public string File(string name) => System.IO.Path.Combine(Path, name);

    public void Dispose()
    {
        try
        {
            Directory.Delete(Path, recursive: true);
        }
        catch (IOException)
        {
            // A native handle still closing on Windows; the temporary directory is the OS's to clear.
        }
    }
}

/// <summary>
/// A projector that moves x by a fixed amount per reference, so a test can see which reference a
/// geometry was moved into and that it was moved at all.
/// </summary>
internal sealed class ShiftingProjector : IProjector
{
    public List<(int From, int To, int Count)> Calls { get; } = [];

    public static double Offset(int srid) => srid == 3857 ? 0 : 1_000_000;

    public Task<(IReadOnlyList<Geometry> Projected, ProjectionProvenance Provenance)> ProjectAsync(
        IReadOnlyList<Geometry> geometries, int fromSrid, int toSrid, CancellationToken cancellationToken)
    {
        lock (Calls)
        {
            Calls.Add((fromSrid, toSrid, geometries.Count));
        }

        double dx = Offset(toSrid) - Offset(fromSrid);
        List<Geometry> moved = [];

        foreach (Geometry geometry in geometries)
        {
            moved.Add(Shift(geometry, dx));
        }

        return Task.FromResult<(IReadOnlyList<Geometry>, ProjectionProvenance)>((moved, new ProjectionProvenance("test", null)));
    }

    /// <summary>Every definition asked for — an azimuthal equidistant one for a distance in degrees (ADR-066 #3).</summary>
    public List<string> Definitions { get; } = [];

    /// <summary>
    /// Null for any definition but an azimuthal equidistant one, which it answers as metres east and north of its
    /// centre on a sphere — exact enough for the small grids the tests use — and plain degrees, which it answers
    /// only from Web Mercator. Geometry in 3857 is read as spherical Web Mercator and moved into degrees first
    /// (D-653, ADR-364); geometry in any other reference is read as degrees already.
    /// </summary>
    public Task<IReadOnlyList<Geometry>?> ProjectToDefinitionAsync(
        IReadOnlyList<Geometry> geometries, int fromSrid, string definition, CancellationToken cancellationToken)
    {
        lock (Definitions)
        {
            Definitions.Add(definition);
        }

        if (fromSrid == 3857)
        {
            geometries = [.. geometries.Select(g => Map(g, MercatorToDegrees))];
        }

        if (definition.StartsWith("+proj=longlat", StringComparison.Ordinal))
        {
            return Task.FromResult<IReadOnlyList<Geometry>?>(fromSrid == 3857 ? geometries : null);
        }

        if (!definition.StartsWith("+proj=aeqd", StringComparison.Ordinal))
        {
            return Task.FromResult<IReadOnlyList<Geometry>?>(null);
        }

        double Read(string key) => double.Parse(
            definition.Split(' ').First(part => part.StartsWith(key, StringComparison.Ordinal))[key.Length..],
            System.Globalization.CultureInfo.InvariantCulture);

        double lat0 = Read("+lat_0="), lon0 = Read("+lon_0=");
        const double Metres = 6_371_008.8 * Math.PI / 180;
        double k = Math.Cos(lat0 * Math.PI / 180);

        List<Geometry> moved = [];

        foreach (Geometry geometry in geometries)
        {
            moved.Add(Map(geometry, (x, y) => ((x - lon0) * Metres * k, (y - lat0) * Metres)));
        }

        return Task.FromResult<IReadOnlyList<Geometry>?>(moved);
    }

    /// <summary>Spherical Web Mercator to degrees, on the radius 3857 is defined on.</summary>
    public static (double X, double Y) MercatorToDegrees(double x, double y) =>
        (x / 6_378_137 * 180 / Math.PI, ((2 * Math.Atan(Math.Exp(y / 6_378_137))) - (Math.PI / 2)) * 180 / Math.PI);

    /// <summary>Degrees to spherical Web Mercator.</summary>
    public static (double X, double Y) DegreesToMercator(double lon, double lat) =>
        (lon * Math.PI / 180 * 6_378_137, Math.Log(Math.Tan((Math.PI / 4) + (lat * Math.PI / 360))) * 6_378_137);

    /// <summary>Every simplification asked for: the references, the batch size and the tolerance.</summary>
    public List<(int From, int To, int Count, double Tolerance)> Generalized { get; } = [];

    /// <summary>Moves like <see cref="ProjectAsync"/> and removes nothing, so a test sees it was asked.</summary>
    public async Task<IReadOnlyList<Geometry>> GeneralizeAsync(
        IReadOnlyList<Geometry> geometries, int fromSrid, int toSrid, double tolerance, CancellationToken cancellationToken)
    {
        lock (Generalized)
        {
            Generalized.Add((fromSrid, toSrid, geometries.Count, tolerance));
        }

        double dx = Offset(toSrid) - Offset(fromSrid);
        List<Geometry> moved = [];

        foreach (Geometry geometry in geometries)
        {
            moved.Add(Shift(geometry, dx));
        }

        return await Task.FromResult(moved);
    }

    public Task<bool> KnowsAsync(int srid, CancellationToken cancellationToken) => Task.FromResult(true);

    public Task<Envelope?> DomainOfAsync(int srid, CancellationToken cancellationToken) => Task.FromResult<Envelope?>(null);

    public Task<IReadOnlyList<KnownReference>> ReferencesAsync(CancellationToken cancellationToken) =>
        Task.FromResult<IReadOnlyList<KnownReference>>([]);

    public Task<ProjectionProvenance> DescribeAsync(int fromSrid, int toSrid, CancellationToken cancellationToken) =>
        Task.FromResult(new ProjectionProvenance("test", null));

    private static Geometry Map(Geometry geometry, Func<double, double, (double X, double Y)> to)
    {
        XySequence Move(XySequence s)
        {
            double[] values = s.ToInterleavedArray();

            for (int i = 0; i < values.Length; i += 2)
            {
                (values[i], values[i + 1]) = to(values[i], values[i + 1]);
            }

            return XySequence.Wrap(values);
        }

        Polygon Area(Polygon p) => new(new LinearRing(Move(p.Shell.Coordinates)), [.. System.Linq.Enumerable.Select(p.Holes, h => new LinearRing(Move(h.Coordinates)))]);

        return geometry switch
        {
            Point p => to(p.X, p.Y) is var (x, y) ? new Point(x, y) : p,
            Polygon p => Area(p),
            LineString l => new LineString(Move(l.Coordinates)),
            MultiPolygon m => new MultiPolygon([.. System.Linq.Enumerable.Select(m.Parts, Area)]),
            _ => throw new NotSupportedException(geometry.GetType().Name),
        };
    }

    private static Geometry Shift(Geometry geometry, double dx)
    {
        XySequence Move(XySequence s)
        {
            double[] values = s.ToInterleavedArray();

            for (int i = 0; i < values.Length; i += 2)
            {
                values[i] += dx;
            }

            return XySequence.Wrap(values);
        }

        Polygon Area(Polygon p) => new(new LinearRing(Move(p.Shell.Coordinates)), [.. System.Linq.Enumerable.Select(p.Holes, h => new LinearRing(Move(h.Coordinates)))]);

        return geometry switch
        {
            Point p => new Point(p.X + dx, p.Y),
            Polygon p => Area(p),
            LineString l => new LineString(Move(l.Coordinates)),
            MultiPolygon m => new MultiPolygon([.. System.Linq.Enumerable.Select(m.Parts, Area)]),
            _ => throw new NotSupportedException(geometry.GetType().Name),
        };
    }
}

/// <summary>Shapes for fixtures.</summary>
internal static class Shapes
{
    public static Polygon Square(double minX, double minY, double maxX, double maxY) =>
        new(new LinearRing(XySequence.Wrap([minX, minY, maxX, minY, maxX, maxY, minX, maxY, minX, minY])));

    public static Polygon Holed(double minX, double minY, double maxX, double maxY, double inset) =>
        new(
            new LinearRing(XySequence.Wrap([minX, minY, maxX, minY, maxX, maxY, minX, maxY, minX, minY])),
            [new LinearRing(XySequence.Wrap([
                minX + inset, minY + inset, maxX - inset, minY + inset, maxX - inset, maxY - inset,
                minX + inset, maxY - inset, minX + inset, minY + inset]))]);

    public static IEnumerable<(object?[] Values, Geometry? Shape)> Grid(int side)
    {
        // `side` × `side` unit squares a unit apart, ids from 1, and three attributes that make
        // filters and groups interesting: a name, a kind that repeats, and a date.
        long id = 1;

        for (int row = 0; row < side; row++)
        {
            for (int column = 0; column < side; column++)
            {
                double x = column * 2, y = row * 2;

                yield return (
                    [id, $"p{id}", (id % 3) switch { 0 => "field", 1 => "forest", _ => "water" }, (double)id * 1.5,
                        new DateOnly(2026, 1, 1).AddDays((int)id), (int)(id % 7)],
                    Square(x, y, x + 1, y + 1));

                id++;
            }
        }
    }

    public static readonly GeoParquetFixture.Column[] GridColumns =
    [
        new("objectid", "BIGINT"),
        new("name", "VARCHAR"),
        new("kind", "VARCHAR"),
        new("area", "DOUBLE"),
        new("day", "DATE"),
        new("score", "INTEGER"),
    ];
}
