using System;
using System.Collections.Generic;
using System.Globalization;
using System.Threading;
using System.Threading.Tasks;
using Npgsql;

namespace Graticula.Platform.Postgres.Tests;

/// <summary>
/// An enterprise geodatabase imitated by the names its public documentation gives: the table registry, the delta table and
/// versioned view of a traditionally versioned class, the <c>GDB_</c> columns of a branch-versioned and of an archived one,
/// an <c>ST_GEOMETRY</c> type with its documented SQL functions, and the items table with its XML definitions — ADR-389.
/// </summary>
/// <remarks>
/// <b>The shape type is a composite of this test's own over a PostGIS geometry</b>, so what is tested is the statements this
/// server writes and what it makes of the answers, not Esri's library; ADR-389 condition 1 is the real one.
/// </remarks>
internal static class GeodatabaseImitation
{
    public static async Task ExecuteAsync(NpgsqlDataSource source, params string[] statements)
    {
        foreach (string statement in statements)
        {
            await using NpgsqlCommand command = source.CreateCommand(statement);
            await command.ExecuteNonQueryAsync(CancellationToken.None);
        }
    }

    /// <summary>Makes the <c>sde</c> schema and what is in it, where it is not there.</summary>
    public static Task StageAsync(NpgsqlDataSource source) => ExecuteAsync(
        source,
        "create schema if not exists sde",
        "create table if not exists sde.sde_table_registry (registration_id integer, owner text, table_name text)",
        "alter table sde.sde_table_registry add column if not exists rowid_column text, add column if not exists imv_view_name text",
        "create table if not exists sde.gdb_itemtypes (uuid text, name text)",
        "create table if not exists sde.gdb_items (uuid text, type text, name text, definition xml)",
        "create table if not exists public.sde_spatial_references (srid integer, auth_name text, auth_srid integer)",
        """
        do $$ begin
          if to_regtype('sde.st_geometry') is null then
            create type sde.st_geometry as (g public.geometry, srid integer);
          end if;
        end $$
        """,
        "create or replace function sde.st_asbinary(s sde.st_geometry) returns bytea language sql immutable as $$ select public.st_asbinary((s).g) $$",
        "create or replace function sde.st_srid(s sde.st_geometry) returns integer language sql immutable as $$ select (s).srid $$",
        """
        create or replace function sde.st_envintersects(s sde.st_geometry, x0 double precision, y0 double precision, x1 double precision, y1 double precision)
        returns boolean language sql immutable as $$ select public.st_intersects(public.st_envelope((s).g), public.st_makeenvelope(x0, y0, x1, y1, public.st_srid((s).g))) $$
        """);

    /// <summary>An <c>ST_GEOMETRY</c> point as a value in a statement.</summary>
    public static string StPoint(double x, double y, int srid) => string.Create(
        CultureInfo.InvariantCulture, $"row(public.st_setsrid(public.st_makepoint({x}, {y}), 4326), {srid})::sde.st_geometry");

    /// <summary>A coded domain's definition as the items table keeps it.</summary>
    public static string CodedDomain(string name, params (string Code, string Label)[] values)
    {
        List<string> coded = [];

        foreach ((string code, string label) in values)
        {
            coded.Add($"<CodedValue xsi:type=\"typens:CodedValue\"><Name>{label}</Name><Code xsi:type=\"xs:string\">{code}</Code></CodedValue>");
        }

        return "<GPCodedValueDomain2 xmlns:xsi=\"http://www.w3.org/2001/XMLSchema-instance\" xmlns:xs=\"http://www.w3.org/2001/XMLSchema\" "
            + $"xmlns:typens=\"http://www.esri.com/schemas/ArcGIS/10.8\"><DomainName>{name}</DomainName><FieldType>esriFieldTypeString</FieldType>"
            + $"<CodedValues>{string.Concat(coded)}</CodedValues></GPCodedValueDomain2>";
    }

    /// <summary>A feature class's definition as the items table keeps it: one labelled field with a domain, and two subtypes.</summary>
    public static string FeatureClass(string qualified, string domain) =>
        "<DEFeatureClassInfo xmlns:xsi=\"http://www.w3.org/2001/XMLSchema-instance\" xmlns:xs=\"http://www.w3.org/2001/XMLSchema\">"
        + $"<Name>{qualified}</Name><GPFieldInfoExs>"
        + "<GPFieldInfoEx><Name>OBJECTID</Name><AliasName>OBJECTID</AliasName></GPFieldInfoEx>"
        + $"<GPFieldInfoEx><Name>MATERIAL</Name><AliasName>Pipe material</AliasName><DomainName>{domain}</DomainName></GPFieldInfoEx>"
        + "<GPFieldInfoEx><Name>KIND</Name><AliasName>Kind of pipe</AliasName></GPFieldInfoEx></GPFieldInfoExs>"
        + "<SubtypeFieldName>KIND</SubtypeFieldName><DefaultSubtypeCode>1</DefaultSubtypeCode><Subtypes>"
        + "<Subtype><SubtypeName>Main</SubtypeName><SubtypeCode>1</SubtypeCode></Subtype>"
        + "<Subtype><SubtypeName>Service</SubtypeName><SubtypeCode>2</SubtypeCode></Subtype></Subtypes></DEFeatureClassInfo>";
}
