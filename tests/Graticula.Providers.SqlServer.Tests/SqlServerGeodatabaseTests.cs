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
using Xunit;

namespace Graticula.Providers.SqlServer.Tests;

/// <summary>
/// A branch-versioned, an archived and a traditionally versioned class of a geodatabase answer the rows ArcGIS shows of them
/// now — ADR-389 — and a table it only registered is a plain one. The geodatabase is imitated by the names its public
/// documentation gives: the <c>sde.SDE_table_registry</c> row, the <c>a&lt;id&gt;</c> delta table, the versioned view, and
/// the GDB_ columns.
/// </summary>
[Trait("Needs", "SqlServer")]
public sealed class SqlServerGeodatabaseTests
{
    private static readonly CancellationToken None = CancellationToken.None;

    private static string At(double x, double y) =>
        string.Create(CultureInfo.InvariantCulture, $"geometry::STGeomFromText('POINT({x} {y})', 4326)");

    private static async Task DropAsync() => await SqlServerFixture.ExecuteAsync(
        "drop view if exists dbo.zzg_versioned_evw", "drop table if exists dbo.zzg_branch", "drop table if exists dbo.zzg_archive",
        "drop table if exists dbo.zzg_versioned", "drop table if exists dbo.zzg_registered", "drop table if exists dbo.a7",
        "drop table if exists sde.SDE_table_registry", "drop table if exists sde.GDB_ITEMS", "drop table if exists sde.GDB_ITEMTYPES");

    private static async Task StageAsync()
    {
        await SqlServerFixture.ExecuteAsync("if schema_id('sde') is null exec('create schema sde')");
        await DropAsync();
        await SqlServerFixture.ExecuteAsync(
            "create table sde.SDE_table_registry (registration_id int, table_name sysname, owner sysname, rowid_column nvarchar(128), imv_view_name nvarchar(128))",
            "insert into sde.SDE_table_registry values (7, 'zzg_versioned', 'dbo', 'objectid', 'zzg_versioned_evw'), (8, 'zzg_registered', 'dbo', 'objectid', null)",
            "create table dbo.a7 (objectid int, name nvarchar(40), shape geometry, SDE_STATE_ID bigint)",
            "create table dbo.zzg_branch (GDB_ARCHIVE_OID int identity primary key, objectid int, name nvarchar(40), GDB_BRANCH_ID int, GDB_FROM_DATE datetime2, GDB_IS_DELETE smallint, shape geometry)",
            "create table dbo.zzg_archive (GDB_ARCHIVE_OID int identity primary key, objectid int, name nvarchar(40), GDB_FROM_DATE datetime2, GDB_TO_DATE datetime2, shape geometry)",
            "create table dbo.zzg_versioned (objectid int primary key, name nvarchar(40), shape geometry)",
            "create table dbo.zzg_registered (objectid int primary key, shape geometry)",
            $"""
            insert into dbo.zzg_branch (objectid, name, GDB_BRANCH_ID, GDB_FROM_DATE, GDB_IS_DELETE, shape) values
              (1, 'one', 0, '20260101', 0, {At(30, 40)}), (1, 'one, moved', 0, '20260201', 0, {At(31, 40)}),
              (2, 'gone', 0, '20260101', 0, {At(32, 40)}), (2, 'gone', 0, '20260201', 1, {At(32, 40)}),
              (3, 'only in a version', 7, '20260101', 0, {At(33, 40)}), (4, 'four', 0, '20260101', 0, {At(34, 41)}),
              (4, 'four, in a version', 7, '20260301', 0, {At(35, 42)})
            """,
            $"""
            insert into dbo.zzg_archive (objectid, name, GDB_FROM_DATE, GDB_TO_DATE, shape) values
              (1, 'one', '20260101', '20260201', {At(30, 40)}), (1, 'one, moved', '20260201', '99991231 23:59:59', {At(31, 40)}),
              (2, 'gone', '20260101', '20260201', {At(32, 40)})
            """,
            $"insert into dbo.zzg_versioned values (1, 'one', {At(30, 40)})",
            $"insert into dbo.a7 values (2, 'two', {At(31, 41)}, 1)",
            "create view dbo.zzg_versioned_evw as select objectid, name, shape, cast(0 as bigint) as SDE_STATE_ID from dbo.zzg_versioned union all select * from dbo.a7",
            $"insert into dbo.zzg_registered values (1, {At(1, 1)})",
            "create spatial index zzg_branch_sx on dbo.zzg_branch (shape) with (bounding_box = (-180, -90, 180, 90))",
            "create table sde.GDB_ITEMTYPES (UUID nvarchar(38), Name nvarchar(226))",
            "create table sde.GDB_ITEMS (UUID nvarchar(38), Type nvarchar(38), Name nvarchar(226), Definition xml)",
            "insert into sde.GDB_ITEMTYPES values ('d', 'Range Domain'), ('c', 'Feature Class')",
            "insert into sde.GDB_ITEMS values ('1', 'c', 'graticula_test.DBO.zzg_branch', '<DEFeatureClassInfo><Name>graticula_test.DBO.zzg_branch</Name><GPFieldInfoExs><GPFieldInfoEx><Name>name</Name><AliasName>Its name</AliasName></GPFieldInfoEx></GPFieldInfoExs></DEFeatureClassInfo>')");
    }

    /// <summary>Asks every question a layer is asked, and holds each to the same rows.</summary>
    private static async Task AnswersAsync(string table, GeodatabaseRows rows, params (long Id, string Name, double X, double Y)[] expected)
    {
        GeodatabaseClass? found = await SqlServerGeodatabase.DescribeAsync(SqlServerFixture.Locator, "dbo", table, "shape", None);

        Assert.Equal(rows, found?.Reading?.Rows);

        SqlServerFeatureSource source = new(
            SqlServerFixture.Locator,
            new LayerDefinition(table, "dbo", table, "shape", 4326, "objectid", "objectid", isHosted: false) { Geodatabase = found!.Reading },
            new SqlServerFeatureSourceTests.StillProjector());
        LayerDescription described = await source.DescribeAsync(None);

        Assert.Equal(["name", "objectid"], described.Fields.Select(f => f.Name).Order(StringComparer.Ordinal));
        Assert.False(described.Writable, "A class of a geodatabase is read only.");
        Assert.NotNull(described.Extent);

        List<Feature> read = [];

        await foreach (Feature feature in source.ReadAsync(new FeatureQuery(100, fields: ["name"]), None))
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
        await StageAsync();

        try
        {
            await AnswersAsync("zzg_branch", GeodatabaseRows.Branch, (1, "one, moved", 31, 40), (4, "four", 34, 41));
            await AnswersAsync("zzg_archive", GeodatabaseRows.Archive, (1, "one, moved", 31, 40));
            await AnswersAsync("zzg_versioned", GeodatabaseRows.Versioned, (1, "one", 30, 40), (2, "two", 31, 41));

            GeodatabaseClass? registered = await SqlServerGeodatabase.DescribeAsync(SqlServerFixture.Locator, "dbo", "zzg_registered", "shape", None);
            Assert.Equal((null, null, "objectid"), (registered!.Reading, registered.Refusal, registered.Column));

            GeodatabaseDefinitions? kept = await SqlServerGeodatabase.DefinitionsAsync(SqlServerFixture.Locator, "dbo", "zzg_branch", None);
            Assert.Equal("Its name", Assert.Single(kept!.Fields(Assert.Single(kept.Tables))).Alias);

            ProbeResult probed = await new SqlServerDataSourceProbe().ProbeAsync(SqlServerFixture.Locator, None);

            foreach (string table in (string[])["zzg_branch", "zzg_archive", "zzg_versioned"])
            {
                SourceTable offered = Assert.Single(probed.Tables, t => t.TableName == table);
                Assert.NotNull(offered.Geodatabase);
                Assert.Equal((4326, "objectid", false), (offered.Srid, offered.CandidateObjectIdColumn, offered.Writable));
            }

            Assert.Null(Assert.Single(probed.Tables, t => t.TableName == "zzg_registered").Geodatabase);
            Assert.DoesNotContain(probed.Tables, t => t.TableName == "zzg_versioned_evw");

            // Without its view a versioned class's edits cannot be reached, and the listing says so with the publish's sentence.
            await SqlServerFixture.ExecuteAsync("drop view dbo.zzg_versioned_evw");
            string? refusal = (await SqlServerGeodatabase.DescribeAsync(SqlServerFixture.Locator, "dbo", "zzg_versioned", "shape", None))!.Refusal;
            Assert.Contains("zzg_versioned_evw", refusal, StringComparison.Ordinal);

            probed = await new SqlServerDataSourceProbe().ProbeAsync(SqlServerFixture.Locator, None);
            Assert.Equal(refusal, Assert.Single(probed.Skipped ?? [], s => s.Name == "dbo.zzg_versioned").Reason);
        }
        finally
        {
            await DropAsync();
        }
    }
}
