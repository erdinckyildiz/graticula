using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Graticula.Catalog;
using Graticula.Features;
using Graticula.Geometries;
using Graticula.Platform.Admin;
using Graticula.Platform.Postgres;
using Graticula.Providers.PostGis;
using Graticula.Tiles;
using Npgsql;
using Xunit;
using Mvt = Graticula.Platform.Postgres.Tests.PostGisTileSourceTests.Mvt;
using static Graticula.Platform.Postgres.Tests.GeodatabaseImitation;

namespace Graticula.Platform.Postgres.Tests;

/// <summary>
/// A branch-versioned, an archived, a traditionally versioned and an <c>ST_GEOMETRY</c> class of a geodatabase answer the
/// rows ArcGIS shows of them now, through every question a layer is asked — ADR-389.
/// </summary>
[Trait("Category", "Integration")]
public sealed class AGeodatabaseClassIsReadAsItStandsNowTests : PostgresFixture
{
    private static readonly CancellationToken None = CancellationToken.None;
    private const string Open = "'9999-12-31 23:59:59'";

    private static string Point(double x, double y) =>
        string.Create(System.Globalization.CultureInfo.InvariantCulture, $"st_setsrid(st_makepoint({x}, {y}), 4326)");

    private async Task<GeodatabaseClass> ClassAsync(string table)
    {
        await using NpgsqlConnection connection = await DataSource.OpenConnectionAsync(None);
        return await PostgresGeodatabase.DescribeAsync(connection, SchemaName, table, "shape", None);
    }

    private async Task<LayerDefinition> LayerAsync(string table, GeodatabaseRows rows, bool st = false)
    {
        GeodatabaseClass found = await ClassAsync(table);

        Assert.Null(found.Refusal);
        Assert.NotNull(found.Reading);
        Assert.Equal(rows, found.Reading!.Rows);
        Assert.Equal(st, found.Reading.StGeometry);

        // As the catalogue keeps it, so what is read below is what a published layer reads.
        return new LayerDefinition(table, SchemaName, table, "shape", 4326, "objectid", "objectid", isHosted: false)
        {
            Geodatabase = GeodatabaseClasses.Read(GeodatabaseClasses.Write(found.Reading)),
        };
    }

    /// <summary>Asks every question a layer is asked, and holds each to the same rows.</summary>
    private async Task AnswersAsync(LayerDefinition layer, params (long Id, string Name, double X, double Y)[] expected)
    {
        PostGisFeatureSource source = new(DataSource, layer);
        LayerDescription described = await source.DescribeAsync(None);

        Assert.Equal(["name", "objectid"], described.Fields.Select(f => f.Name).Order(StringComparer.Ordinal));
        Assert.False(described.Writable, "A class of a geodatabase is read only.");
        Assert.NotNull(described.Extent);
        Assert.Equal(expected.Min(r => r.X), described.Extent!.Value.MinX, 6);
        Assert.Equal(expected.Max(r => r.Y), described.Extent!.Value.MaxY, 6);

        List<Feature> read = [];

        await foreach (Feature feature in source.ReadAsync(new FeatureQuery(100, fields: ["name"]), None))
        {
            read.Add(feature);
        }

        Assert.Equal(expected.Select(r => (r.Id, r.Name)), read.Select(f => (long.Parse(f.Id, System.Globalization.CultureInfo.InvariantCulture), (string)f[0]!)));
        Assert.Equal(expected.Select(r => (r.X, r.Y)), read.Select(f => (f.Geometry!.Envelope.MinX, f.Geometry!.Envelope.MinY)));

        Assert.Equal(expected.Length, await source.CountAsync(new FeatureQuery(1), None));
        Assert.Equal(expected.Select(r => r.Id), await source.ObjectIdsAsync(new FeatureQuery(100), None));

        // A box around the first row alone: the stored type's own index test, and then the exact one.
        (long first, _, double x, double y) = expected[0];
        FeatureQuery box = new(100, boundingBox: new Envelope(x - 0.01, y - 0.01, x + 0.01, y + 0.01));

        Assert.Equal([first], await source.ObjectIdsAsync(box, None));
        (Envelope? extent, long count) = await source.ExtentAsync(box, None);
        Assert.Equal(1, count);
        Assert.Equal(x, extent!.Value.MinX, 6);

        // A tile that holds the whole world holds every row.
        byte[] tile = await new PostGisTileSource(DataSource, layer, ["objectid", "name"])
            .BuildAsync(new TileAddress(0, 0, 0), layer.Name, None);
        Assert.Equal(expected.Length, Assert.Single(Mvt.Decode(tile)).Features.Count);
    }

    [Fact]
    public async Task A_branch_versioned_class_answers_its_default_version()
    {
        await StageAsync(DataSource);
        await ExecuteAsync(
            DataSource,
            """
            create table zzg_branch (gdb_archive_oid serial primary key, objectid integer, name text, gdb_branch_id integer,
              gdb_from_date timestamp, gdb_is_delete integer, gdb_deleted_at timestamp, gdb_deleted_by text, shape geometry(Point, 4326))
            """,
            $"""
            insert into zzg_branch (objectid, name, gdb_branch_id, gdb_from_date, gdb_is_delete, shape) values
              (1, 'one', 0, '2026-01-01', 0, {Point(30, 40)}), (1, 'one, moved', 0, '2026-02-01', 0, {Point(31, 40)}),
              (2, 'gone', 0, '2026-01-01', 0, {Point(32, 40)}), (2, 'gone', 0, '2026-02-01', 1, {Point(32, 40)}),
              (3, 'only in a version', 7, '2026-01-01', 0, {Point(33, 40)}),
              (4, 'four', 0, '2026-01-01', 0, {Point(34, 41)}), (4, 'four, in a version', 7, '2026-03-01', 0, {Point(35, 42)}),
              (5, 'five, first', 0, '2026-01-01', 0, {Point(36, 40)}), (5, 'five', 0, '2026-01-01', 0, {Point(37, 40)})
            """);

        LayerDefinition layer = await LayerAsync("zzg_branch", GeodatabaseRows.Branch);

        Assert.Equal("gdb_archive_oid", layer.Geodatabase!.ArchiveOid);
        await AnswersAsync(layer, (1, "one, moved", 31, 40), (4, "four", 34, 41), (5, "five", 37, 40));
    }

    [Fact]
    public async Task An_archived_class_answers_its_open_rows()
    {
        await StageAsync(DataSource);
        await ExecuteAsync(
            DataSource,
            """
            create table zzg_archive (gdb_archive_oid serial primary key, objectid integer, name text, gdb_from_date timestamp,
              gdb_to_date timestamp, shape geometry(Point, 4326))
            """,
            $"""
            insert into zzg_archive (objectid, name, gdb_from_date, gdb_to_date, shape) values
              (1, 'one', '2026-01-01', '2026-02-01', {Point(30, 40)}), (1, 'one, moved', '2026-02-01', {Open}, {Point(31, 40)}),
              (2, 'gone', '2026-01-01', '2026-02-01', {Point(32, 40)}), (3, 'three', '2026-01-01', {Open}, {Point(33, 41)})
            """);

        await AnswersAsync(await LayerAsync("zzg_archive", GeodatabaseRows.Archive), (1, "one, moved", 31, 40), (3, "three", 33, 41));
    }

    [Fact]
    public async Task A_traditionally_versioned_class_answers_its_versioned_view()
    {
        int registration = 700_000 + Random.Shared.Next(99_999);
        await StageAsync(DataSource);
        await ExecuteAsync(
            DataSource,
            "create table zzg_versioned (objectid integer primary key, name text, shape geometry(Point, 4326))",
            $"create table a{registration} (objectid integer, name text, shape geometry(Point, 4326), sde_state_id bigint)",
            $"insert into zzg_versioned values (1, 'one', {Point(30, 40)})",
            $"insert into a{registration} values (2, 'two', {Point(31, 41)}, 1)",
            $"create view zzg_versioned_evw as select *, 0::bigint as sde_state_id from zzg_versioned union all select * from a{registration}",
            $"insert into sde.sde_table_registry (registration_id, owner, table_name, rowid_column, imv_view_name) values ({registration}, '{SchemaName}', 'zzg_versioned', 'objectid', 'zzg_versioned_evw')");

        try
        {
            LayerDefinition layer = await LayerAsync("zzg_versioned", GeodatabaseRows.Versioned);

            Assert.Equal("zzg_versioned_evw", layer.Geodatabase!.View);
            await AnswersAsync(layer, (1, "one", 30, 40), (2, "two", 31, 41));
            Assert.Null(await new PostGisFeatureSource(DataSource, layer).CacheValidatorAsync(None));

            // Without its view the edits cannot be reached, and it is refused with what to do.
            await ExecuteAsync(DataSource, "drop view zzg_versioned_evw");
            GeodatabaseClass refused = await ClassAsync("zzg_versioned");

            Assert.Null(refused.Reading);
            Assert.Contains("zzg_versioned_evw", refused.Refusal, StringComparison.Ordinal);
        }
        finally
        {
            await ExecuteAsync(DataSource, $"delete from sde.sde_table_registry where registration_id = {registration}");
        }
    }

    [Fact]
    public async Task An_ST_GEOMETRY_class_is_read_through_the_geodatabases_own_functions()
    {
        await StageAsync(DataSource);
        int own = 700_000 + Random.Shared.Next(99_999);
        await ExecuteAsync(
            DataSource,
            $"insert into public.sde_spatial_references values ({own}, 'EPSG', 4326)",
            "create table zzg_st (objectid integer primary key, name text, shape sde.st_geometry)",
            $"insert into zzg_st values (1, 'one', {StPoint(30, 40, own)}), (2, 'two', {StPoint(31, 41, own)})",
            """
            create table zzg_st_branch (gdb_archive_oid serial primary key, objectid integer, name text, gdb_branch_id integer,
              gdb_from_date timestamp, gdb_is_delete integer, shape sde.st_geometry)
            """,
            $"""
            insert into zzg_st_branch (objectid, name, gdb_branch_id, gdb_from_date, gdb_is_delete, shape) values
              (1, 'one', 0, '2026-01-01', 0, {StPoint(30, 40, own)}), (1, 'one, moved', 0, '2026-02-01', 0, {StPoint(31, 40, own)}),
              (2, 'gone', 0, '2026-01-01', 0, {StPoint(32, 40, own)}), (2, 'gone', 0, '2026-02-01', 1, null)
            """);

        try
        {
            await AnswersAsync(await LayerAsync("zzg_st", GeodatabaseRows.All, st: true), (1, "one", 30, 40), (2, "two", 31, 41));
            await AnswersAsync(await LayerAsync("zzg_st_branch", GeodatabaseRows.Branch, st: true), (1, "one, moved", 31, 40));

            await using NpgsqlConnection connection = await DataSource.OpenConnectionAsync(None);
            Assert.Equal((4326, "POINT", null), await PostgresGeodatabase.ShapeAsync(connection, SchemaName, "zzg_st", "shape", None));

            LayerDefinition st = await LayerAsync("zzg_st", GeodatabaseRows.All, st: true);
            GeometryValidity measured = await GeometryValidity.MeasureAsync(
                DataSource, PostGisGeodatabase.Relation(st), LayerDefinition.Quote(st.ShapeColumn!), None);
            Assert.Equal((2, 0), (measured.Rows, measured.Invalid));
        }
        finally
        {
            await ExecuteAsync(DataSource, $"delete from public.sde_spatial_references where srid = {own}");
        }
    }

    [Fact]
    public async Task Its_labels_domains_and_subtypes_are_read_from_the_items_table()
    {
        await StageAsync(DataSource);
        string kind = Guid.NewGuid().ToString("N");
        string domain = $"Material_{kind[..6]}";
        await ExecuteAsync(
            DataSource,
            $"insert into sde.gdb_itemtypes values ('{kind}d', 'Coded Value Domain'), ('{kind}c', 'Feature Class')",
            $"insert into sde.gdb_items values ('{kind}1', '{kind}d', '{domain}', '{CodedDomain(domain, ("PE", "Polyethylene"), ("DI", "Ductile iron"))}')",
            $"insert into sde.gdb_items values ('{kind}2', '{kind}c', 'gis.{SchemaName}.pipes', '{FeatureClass($"gis.{SchemaName}.PIPES", domain)}')");

        try
        {
            await using NpgsqlConnection connection = await DataSource.OpenConnectionAsync(None);
            GeodatabaseDefinitions? found = await PostgresGeodatabase.DefinitionsAsync(connection, SchemaName, "pipes", None);

            Assert.NotNull(found);
            string table = Assert.Single(found!.Tables);
            Assert.Equal(
                [("OBJECTID", "OBJECTID", null), ("MATERIAL", "Pipe material", domain), ("KIND", "Kind of pipe", null)],
                found.Fields(table).Select(f => (f.Name, f.Alias, f.Domain)));
            Assert.NotNull(found.Domain(domain));
            Assert.Equal("KIND", found.Subtypes(table, new Dictionary<string, string?>())!["field"]);
        }
        finally
        {
            await ExecuteAsync(
                DataSource, $"delete from sde.gdb_items where uuid like '{kind}%'", $"delete from sde.gdb_itemtypes where uuid like '{kind}%'");
        }
    }
}
