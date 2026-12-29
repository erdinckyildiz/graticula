using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Graticula.Catalog;
using Graticula.Features;
using Graticula.Geometries;
using Graticula.Platform.Admin;
using Oracle.ManagedDataAccess.Client;
using Xunit;

namespace Graticula.Providers.Oracle.Tests;

/// <summary>
/// A branch-versioned, an archived, a traditionally versioned and an <c>ST_GEOMETRY</c> class of a geodatabase answer the
/// rows ArcGIS shows of them now — ADR-389. The geodatabase is the imitation <c>tools/oracle-geodatabase-seed.py</c> makes in
/// an <c>SDE</c> schema, which this suite's own user cannot make for itself.
/// </summary>
[Trait("Needs", "Oracle")]
public sealed class OracleGeodatabaseTests
{
    private static readonly CancellationToken None = CancellationToken.None;

    private static string Owner => OracleFixture.Source.User.ToUpperInvariant();

    private static async Task ExecuteAsync(string sql)
    {
        await using OracleConnection connection = await OracleConnections.OpenAsync(
            OracleConnections.For(OracleFixture.Locator, pooling: true), None);
        await using OracleCommand command = new(sql, connection);
        await command.ExecuteNonQueryAsync(None);
    }

    private static string St(double x, double y, int own) => string.Create(
        CultureInfo.InvariantCulture, $"sde.st_geometry(sdo_geometry(2001, 4326, sdo_point_type({x}, {y}, null), null, null), {own})");

    private static string Sdo(double x, double y) => string.Create(
        CultureInfo.InvariantCulture, $"sdo_geometry(2001, 4326, sdo_point_type({x}, {y}, null), null, null)");

    private static async Task DropAsync()
    {
        await ExecuteAsync("drop view if exists ZZG_VERSIONED_EVW");

        foreach (string table in (string[])["ZZG_BRANCH", "ZZG_ARCHIVE", "ZZG_PLAIN", "ZZG_ST", "ZZG_VERSIONED", "A389389"])
        {
            await ExecuteAsync($"drop table if exists {table} purge");
            await ExecuteAsync($"delete from user_sdo_geom_metadata where table_name = '{table}'");
        }

        await ExecuteAsync("delete from sde.table_registry where registration_id = 389389");
        await ExecuteAsync("delete from sde.st_spatial_references where srid = 389389");
    }

    /// <summary>Asks every question a layer is asked, and holds each to the same rows.</summary>
    private static async Task AnswersAsync(
        string table, GeodatabaseRows rows, bool st, params (long Id, string Name, double X, double Y)[] expected)
    {
        GeodatabaseClass? found = await OracleGeodatabase.DescribeAsync(OracleFixture.Locator, Owner, table, "SHAPE", None);

        Assert.NotNull(found?.Reading);
        Assert.Equal((rows, st), (found!.Reading!.Rows, found.Reading.StGeometry));

        OracleFeatureSource source = new(
            OracleFixture.Locator,
            new LayerDefinition(table, Owner, table, "SHAPE", 4326, "OBJECTID", "OBJECTID", isHosted: false) { Geodatabase = found.Reading },
            new OracleFeatureSourceTests.StillProjector());
        LayerDescription described = await source.DescribeAsync(None);

        Assert.Equal(["NAME", "OBJECTID"], described.Fields.Select(f => f.Name).Order(StringComparer.Ordinal));
        Assert.False(described.Writable, "A class of a geodatabase is read only.");
        Assert.NotNull(described.Extent);

        List<Feature> read = [];

        await foreach (Feature feature in source.ReadAsync(new FeatureQuery(100, fields: ["NAME"]), None))
        {
            read.Add(feature);
        }

        Assert.Equal(expected.Select(r => (r.Id, r.Name)), read.Select(f => (long.Parse(f.Id, CultureInfo.InvariantCulture), (string)f[0]!)));
        Assert.Equal(expected.Select(r => (r.X, r.Y)), read.Select(f => (f.Geometry!.Envelope.MinX, f.Geometry!.Envelope.MinY)));
        Assert.Equal(expected.Length, await source.CountAsync(new FeatureQuery(1), None));

        (long first, _, double x, double y) = expected[0];
        FeatureQuery box = new(100, boundingBox: new Envelope(x - 0.01, y - 0.01, x + 0.01, y + 0.01));

        Assert.Equal([first], await source.ObjectIdsAsync(box, None));
        (Envelope? extent, long count) = await source.ExtentAsync(box, None);
        Assert.Equal(1, count);
        Assert.Equal(x, extent!.Value.MinX, 6);
    }

    [Fact]
    public async Task Each_kind_of_class_answers_its_rows_now()
    {
        await DropAsync();

        try
        {
            await ExecuteAsync("create table ZZG_BRANCH (gdb_archive_oid number(10) primary key, objectid number(10), name varchar2(40), gdb_branch_id number(10), gdb_from_date timestamp, gdb_is_delete number(5), shape sdo_geometry)");
            await ExecuteAsync("create table ZZG_ARCHIVE (gdb_archive_oid number(10) primary key, objectid number(10), name varchar2(40), gdb_from_date timestamp, gdb_to_date timestamp, shape sdo_geometry)");
            await ExecuteAsync("create table ZZG_VERSIONED (objectid number(10) primary key, name varchar2(40), shape sdo_geometry)");
            await ExecuteAsync("create table A389389 (objectid number(10))");
            await ExecuteAsync("create table ZZG_ST (objectid number(10) primary key, name varchar2(40), shape sde.st_geometry)");
            await ExecuteAsync("create table ZZG_PLAIN (objectid number(10) primary key, shape mdsys.st_geometry)");

            int row = 0;

            foreach ((int id, string name, int branch, string from, int deleted, double x, double y) in new[]
            {
                (1, "one", 0, "2026-01-01", 0, 30d, 40d), (1, "one, moved", 0, "2026-02-01", 0, 31, 40),
                (2, "gone", 0, "2026-01-01", 0, 32, 40), (2, "gone", 0, "2026-02-01", 1, 32, 40),
                (3, "only in a version", 7, "2026-01-01", 0, 33, 40), (4, "four", 0, "2026-01-01", 0, 34, 41),
                (4, "four, in a version", 7, "2026-03-01", 0, 35, 42),
            })
            {
                await ExecuteAsync($"insert into ZZG_BRANCH values ({++row}, {id}, '{name}', {branch}, timestamp '{from} 00:00:00', {deleted}, {Sdo(x, y)})");
            }

            await ExecuteAsync($"insert into ZZG_ARCHIVE values (1, 1, 'one', timestamp '2026-01-01 00:00:00', timestamp '2026-02-01 00:00:00', {Sdo(30, 40)})");
            await ExecuteAsync($"insert into ZZG_ARCHIVE values (2, 1, 'one, moved', timestamp '2026-02-01 00:00:00', timestamp '9999-12-31 23:59:59', {Sdo(31, 40)})");
            await ExecuteAsync($"insert into ZZG_VERSIONED values (1, 'one', {Sdo(30, 40)})");
            await ExecuteAsync("create view ZZG_VERSIONED_EVW as select t.*, 0 as sde_state_id from ZZG_VERSIONED t");
            await ExecuteAsync($"insert into sde.table_registry values (389389, '{Owner}', 'ZZG_VERSIONED', 'OBJECTID', 'ZZG_VERSIONED_EVW')");
            await ExecuteAsync("insert into sde.st_spatial_references values (389389, 'EPSG', 4326)");
            await ExecuteAsync($"insert into ZZG_ST values (1, 'one', {St(30, 40, 389389)})");
            await ExecuteAsync($"insert into ZZG_ST values (2, 'two', {St(31, 41, 389389)})");

            foreach (string table in (string[])["ZZG_BRANCH", "ZZG_ARCHIVE", "ZZG_VERSIONED"])
            {
                await ExecuteAsync(
                    $"insert into user_sdo_geom_metadata values ('{table}', 'SHAPE', sdo_dim_array(sdo_dim_element('X', -180, 180, 0.05), "
                    + "sdo_dim_element('Y', -90, 90, 0.05)), 4326)");
                await ExecuteAsync($"create index {table}_SX on {table} (shape) indextype is mdsys.spatial_index_v2");
            }

            await AnswersAsync("ZZG_BRANCH", GeodatabaseRows.Branch, false, (1, "one, moved", 31, 40), (4, "four", 34, 41));
            await AnswersAsync("ZZG_ARCHIVE", GeodatabaseRows.Archive, false, (1, "one, moved", 31, 40));
            await AnswersAsync("ZZG_VERSIONED", GeodatabaseRows.Versioned, false, (1, "one", 30, 40));
            await AnswersAsync("ZZG_ST", GeodatabaseRows.All, true, (1, "one", 30, 40), (2, "two", 31, 41));

            Assert.Equal(4326, (await OracleTableChecks.ReferenceAsync(OracleFixture.Locator, Owner, "ZZG_ST", "SHAPE", 4326, None))?.Stored);
            Assert.NotNull((await OracleTableChecks.ReferenceAsync(OracleFixture.Locator, Owner, "ZZG_ST", "SHAPE", 5254, None))?.Complaint);

            // Oracle Spatial's own type of the same name is not Esri's.
            Assert.Null((await OracleGeodatabase.DescribeAsync(OracleFixture.Locator, Owner, "ZZG_PLAIN", "SHAPE", None))!.Reading);

            ProbeResult probed = await new OracleDataSourceProbe().ProbeAsync(OracleFixture.Locator, None);

            foreach (string table in (string[])["ZZG_BRANCH", "ZZG_ARCHIVE", "ZZG_VERSIONED", "ZZG_ST"])
            {
                SourceTable offered = Assert.Single(probed.Tables, t => t.SchemaName == Owner && t.TableName == table);
                Assert.NotNull(offered.Geodatabase);
                Assert.Equal((4326, "OBJECTID", false), (offered.Srid, offered.CandidateObjectIdColumn, offered.Writable));
            }

            Assert.DoesNotContain(probed.Tables, t => t.SchemaName == Owner && t.TableName == "ZZG_VERSIONED_EVW");

            // Without its view a versioned class's edits cannot be reached.
            await ExecuteAsync("drop view ZZG_VERSIONED_EVW");
            Assert.Contains("evw", (await OracleGeodatabase.DescribeAsync(OracleFixture.Locator, Owner, "ZZG_VERSIONED", "SHAPE", None))!.Refusal,
                StringComparison.OrdinalIgnoreCase);
        }
        finally
        {
            await DropAsync();
        }
    }
}
