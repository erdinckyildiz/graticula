using System;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Graticula.Platform.Admin;
using Npgsql;
using Xunit;

namespace Graticula.Platform.Postgres.Tests;

/// <summary>
/// The probe lists a geodatabase's classes as a publish takes them — ADR-217 condition 2, ADR-389: a branch-versioned, an
/// archived, a versioned and an <c>ST_GEOMETRY</c> class are offered read only and say what is read of them, one that cannot
/// be read is skipped with the publish's own sentence, and a class the geodatabase only registered is a plain table.
/// </summary>
/// <remarks>
/// <b>The geodatabase is <see cref="GeodatabaseImitation"/>'s.</b> The registry rows are this test's own ids and are removed
/// afterwards; the registry table is left, as a geodatabase would leave it.
/// </remarks>
[Trait("Category", "Integration")]
public sealed class GeodatabaseClassesAreSkippedByTheProbeTests : PostgresFixture
{
    private static readonly int Registration = 700_000 + Random.Shared.Next(99_999);

    [Fact]
    public async Task Its_classes_are_offered_read_only_and_one_that_cannot_be_read_is_skipped()
    {
        string schema;

        await using (NpgsqlConnection connection = await DataSource.OpenConnectionAsync(CancellationToken.None))
        {
            await using (NpgsqlCommand current = new("select current_schema()", connection))
            {
                schema = (string)(await current.ExecuteScalarAsync(CancellationToken.None))!;
            }

            await GeodatabaseImitation.StageAsync(DataSource);
            await GeodatabaseImitation.ExecuteAsync(
                DataSource,
                "create table zzg_branch (gdb_archive_oid serial primary key, objectid integer, gdb_branch_id integer, gdb_from_date timestamp, gdb_is_delete integer, geom geometry(Point, 4326))",
                "create table zzg_archive (gdb_archive_oid serial primary key, objectid integer, gdb_from_date timestamp, gdb_to_date timestamp, geom geometry(Point, 4326))",
                "create table zzg_versioned (objectid serial primary key, geom geometry(Point, 4326))",
                "create view zzg_versioned_evw as select * from zzg_versioned",
                "create table zzg_blind (objectid serial primary key, geom geometry(Point, 4326))",
                "create table zzg_registered (objectid serial primary key, geom geometry(Point, 4326))",
                "create table zzg_st (objectid serial primary key, geom sde.st_geometry)",
                $"insert into zzg_st (geom) values ({GeodatabaseImitation.StPoint(30, 40, Registration)})",
                $"insert into public.sde_spatial_references values ({Registration}, 'EPSG', 4326)",
                $"create table a{Registration} (objectid integer)",
                $"create table a{Registration + 2} (objectid integer)",
                $"insert into sde.sde_table_registry (registration_id, owner, table_name) values ({Registration}, '{schema}', 'zzg_versioned'), "
                    + $"({Registration + 1}, '{schema}', 'zzg_registered'), ({Registration + 2}, '{schema}', 'zzg_blind')");
        }

        try
        {
            ProbeResult probed = await new PostgresDataSourceProbe().ProbeAsync(
                Environment.GetEnvironmentVariable("GRATICULA_TEST_PG")!, CancellationToken.None);

            Assert.True(probed.Outcome == ProbeOutcome.Usable, $"The probe answered {probed.Outcome}: {probed.Message}");

            foreach ((string table, string says) in new[]
            {
                ("zzg_branch", "Branch versioned"), ("zzg_archive", "Archived"), ("zzg_versioned", "Versioned"), ("zzg_st", "ST_GEOMETRY"),
            })
            {
                SourceTable offered = Assert.Single(probed.Tables, t => t.SchemaName == schema && t.TableName == table);
                Assert.Contains(says, offered.Geodatabase, StringComparison.Ordinal);
                Assert.Equal("objectid", offered.CandidateObjectIdColumn);
                Assert.Equal(4326, offered.Srid);
                Assert.False(offered.Writable);
                Assert.DoesNotContain(probed.Skipped ?? [], s => s.Name == $"{schema}.{table}");
            }

            // The geodatabase's own tables are nobody's data: its system tables and the delta tables it numbers.
            Assert.DoesNotContain(probed.Tables, t => t.TableName is "sde_table_registry" or "gdb_items" or "gdb_itemtypes" or "sde_spatial_references");
            Assert.DoesNotContain(probed.Tables, t => t.SchemaName == schema && t.TableName == $"a{Registration}");

            // The view is how its class is read, not another table to publish beside it.
            Assert.DoesNotContain(probed.Tables, t => t.SchemaName == schema && t.TableName == "zzg_versioned_evw");

            Assert.DoesNotContain(probed.Tables, t => t.SchemaName == schema && t.TableName == "zzg_blind");
            Assert.Contains("zzg_blind_evw", Assert.Single(probed.Skipped ?? [], s => s.Name == $"{schema}.zzg_blind").Reason, StringComparison.Ordinal);

            // Registered and not versioned — no delta table — is a table ArcGIS itself lets SQL edit, and is offered.
            Assert.Null(Assert.Single(probed.Tables, t => t.SchemaName == schema && t.TableName == "zzg_registered").Geodatabase);
        }
        finally
        {
            await using NpgsqlConnection connection = await DataSource.OpenConnectionAsync(CancellationToken.None);
            await using NpgsqlCommand forget = new(
                $"delete from sde.sde_table_registry where registration_id between {Registration} and {Registration + 2}; "
                + $"delete from public.sde_spatial_references where srid = {Registration}", connection);
            await forget.ExecuteNonQueryAsync(CancellationToken.None);
        }
    }
}
