using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using Graticula.Catalog;
using Graticula.Features;
using Graticula.Geometries;
using Graticula.Providers.PostGis;
using Npgsql;
using Xunit;

namespace Graticula.Platform.Postgres.Tests;

/// <summary>
/// A distance against a layer stored in Web Mercator is measured in metres on the ellipsoid — D-653, owner decision
/// 2026-12-23.
/// </summary>
/// <remarks>
/// Until then it was Web Mercator's own metres, which are metres only at the equator: around Ankara a search of 3.5 km
/// reached 2.7 km on the ground, and a place 3 km north of the centre was not found. Found by Near Me (ADR-361 §5.35
/// step 33).
/// </remarks>
[Trait("Category", "Integration")]
public sealed class DistanceOnAWebMercatorLayerTests : PostgresFixture
{
    private const double R = 6_378_137.0;

    private static Point Mercator(double lon, double lat) =>
        new(lon * Math.PI / 180 * R, R * Math.Log(Math.Tan((Math.PI / 4) + (lat * Math.PI / 360))));

    [Theory]
    [InlineData(3857)]
    public async Task Three_and_a_half_kilometres_from_a_point_is_that_far_on_the_ground(int srid)
    {
        string table = "near_mercator_" + srid;

        // Ankara, a place about 3.0 km north of it and one about 4.0 km north, on the ellipsoid. In Web Mercator's
        // metres at this latitude they are 3.9 and 5.2 km away.
        await using (NpgsqlCommand create = DataSource.CreateCommand(
            $"""
             create table "{SchemaName}"."{table}" (
               objectid integer generated always as identity primary key,
               label text,
               geom geometry(Point, {srid}));
             insert into "{SchemaName}"."{table}" (label, geom) values
               ('three', st_transform(st_setsrid(st_makepoint(32.85, 39.957), 4326), {srid})),
               ('four',  st_transform(st_setsrid(st_makepoint(32.85, 39.966), 4326), {srid}));
             """))
        {
            await create.ExecuteNonQueryAsync();
        }

        LayerDefinition layer = new(table, SchemaName, table, "geom", srid, "objectid", "objectid", isHosted: false);
        PostGisFeatureSource source = new(DataSource, layer);

        async Task<List<string>> FoundAsync(Geometry filter, double metres)
        {
            FeatureQuery query = new(
                10,
                fields: ["objectid", "label"],
                spatial: new SpatialFilter(filter, Distance: metres),
                filterSrid: srid);

            List<string> found = [];

            await foreach (Feature feature in source.ReadAsync(query, CancellationToken.None))
            {
                found.Add((string)feature[1]!);
            }

            found.Sort(StringComparer.Ordinal);
            return found;
        }

        Assert.Equal(["three"], await FoundAsync(Mercator(32.85, 39.93), 3_500));
        Assert.Equal(["four", "three"], await FoundAsync(Mercator(32.85, 39.93), 4_500));
        Assert.Empty(await FoundAsync(Mercator(32.85, 39.93), 2_500));

        // A filter that is an area: a box whose northern edge is the centre's latitude, 4° wide. Its edges are read as
        // geodesics, which bow north of the parallel the box is drawn on in Mercator, by about 1.9 km here — so the box
        // the index is asked with has to hold that bow, or a place within the distance of the edge is not found.
        Point sw = Mercator(30.85, 39.0), ne = Mercator(34.85, 39.93);
        Polygon box = new(new LinearRing(XySequence.Wrap([sw.X, sw.Y, ne.X, sw.Y, ne.X, ne.Y, sw.X, ne.Y, sw.X, sw.Y])));

        // "three" is 3.0 km north of the drawn edge and 1.1 km north of the geodesic one; "four" 2.1 km from it.
        Assert.Equal(["three"], await FoundAsync(box, 1_500));
    }
}
