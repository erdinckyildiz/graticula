using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text.Json;
using System.Text.Json.Serialization;
using Graticula.Catalog;

namespace Graticula.Platform.Admin;

/// <summary>What a geodatabase's table registry says of one table — ADR-389.</summary>
/// <param name="Id">Its registration id.</param>
/// <param name="RowId">The object id column the geodatabase keeps, or null when the registry does not say.</param>
/// <param name="Versioned">Whether its delta tables are there, which is what traditionally versioned means.</param>
/// <param name="View">Its versioned view, when there is one this account may read.</param>
public sealed record GeodatabaseRegistration(long Id, string? RowId, bool Versioned, string? View);

/// <summary>One column of a table that may be a geodatabase's: its name as stored, and its type.</summary>
/// <param name="Name">The name.</param>
/// <param name="Type">The type's own name, in any case.</param>
public readonly record struct GeodatabaseColumn(string Name, string Type);

/// <summary>What a table is to an enterprise geodatabase, for a publish and for the listing alike — ADR-389.</summary>
/// <param name="Reading">How it is read, or null when a plain read of it is right.</param>
/// <param name="Refusal">Why it cannot be read, or null when it can.</param>
/// <param name="Column">The object id column the geodatabase keeps, or null when nothing says.</param>
public sealed record GeodatabaseClass(GeodatabaseReading? Reading, string? Refusal = null, string? Column = null)
{
    /// <summary>A table no geodatabase does anything to, or one that could not be asked about.</summary>
    public static GeodatabaseClass Plain { get; } = new((GeodatabaseReading?)null);
}

/// <summary>
/// What an enterprise geodatabase does to a table that a plain read or write of it would get wrong — ADR-217, the
/// ArcGIS veteran's second review, N6 — and how such a table is read instead, ADR-389.
/// </summary>
/// <remarks>
/// <para>
/// <b>Read from the table's own columns and the geodatabase's table registry, both publicly documented</b> (Esri's
/// *"Geodatabase system tables"* and *"Branch versioning"* pages): a branch-versioned class carries
/// <c>GDB_BRANCH_ID</c>; a class archived without versioning carries <c>GDB_FROM_DATE</c> and <c>GDB_TO_DATE</c>; a class
/// registered as traditionally versioned has delta tables named <c>A</c> and <c>D</c> followed by its registration id, and
/// a versioned view. Nothing here reads a geodatabase's internals beyond those names — ADR-013 §3, and §5 of the
/// project's rules.
/// </para>
/// <para>
/// <b>Refused by ADR-217, read since ADR-389.</b> A branch-versioned or archived class holds every past state of every
/// row in the one table, and a traditionally versioned one keeps its edits in the delta tables, so a plain read answers
/// wrongly. <see cref="GeodatabaseReading"/> says which rows are the class's rows now; the layer is read only. A class
/// that is only registered, neither versioned nor archived, is a table ArcGIS itself lets SQL edit, and is served as one.
/// </para>
/// </remarks>
public static class GeodatabaseClasses
{
    private static readonly JsonSerializerOptions Written = new(JsonSerializerDefaults.Web)
    {
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingDefault,
        Converters = { new JsonStringEnumConverter(JsonNamingPolicy.CamelCase) },
    };

    /// <summary>The columns that mark a branch-versioned or archived class, as ArcGIS names them.</summary>
    public static IReadOnlyList<string> MarkerColumns { get; } =
        ["GDB_BRANCH_ID", "GDB_FROM_DATE", "GDB_TO_DATE", "GDB_ARCHIVE_OID", "GDB_IS_DELETE"];

    /// <summary>The name of Esri's own shape type, in every database that has one.</summary>
    public const string StGeometry = "ST_GEOMETRY";

    /// <summary>
    /// Whether a table is the geodatabase's own bookkeeping rather than anybody's data: its system tables, whose <c>SDE_</c>
    /// and <c>GDB_</c> names ArcGIS keeps for itself, and the tables of adds, deletes and object ids it numbers by registration.
    /// </summary>
    /// <param name="table">The table's name.</param>
    /// <param name="registrations">The registration numbers of the classes this account can see, empty when there is no geodatabase.</param>
    public static bool IsBookkeeping(string table, IReadOnlySet<long> registrations)
    {
        ArgumentNullException.ThrowIfNull(table);
        ArgumentNullException.ThrowIfNull(registrations);

        return registrations.Count > 0
            && (table.StartsWith("SDE_", StringComparison.OrdinalIgnoreCase)
                || table.StartsWith("GDB_", StringComparison.OrdinalIgnoreCase)
                || (table.Length > 1 && table[0] is 'A' or 'a' or 'D' or 'd' or 'I' or 'i' && char.IsAsciiDigit(table[1])
                    && long.TryParse(table.AsSpan(1), NumberStyles.None, CultureInfo.InvariantCulture, out long number)
                    && registrations.Contains(number)));
    }

    /// <summary>What a table is, and how it is read.</summary>
    /// <param name="table">The table, as the publisher named it.</param>
    /// <param name="geometryColumn">Its shape column, or null for a table.</param>
    /// <param name="columns">Its columns.</param>
    /// <param name="registration">What the geodatabase's registry says of it, or null.</param>
    /// <returns>How it is read, or why it is not.</returns>
    public static GeodatabaseClass Describe(
        string table, string? geometryColumn, IReadOnlyList<GeodatabaseColumn> columns, GeodatabaseRegistration? registration)
    {
        ArgumentNullException.ThrowIfNull(columns);

        string? Named(string? wanted) => wanted is null
            ? null
            : columns.Select(c => c.Name).FirstOrDefault(n => string.Equals(n, wanted, StringComparison.OrdinalIgnoreCase));

        bool stGeometry = geometryColumn is not null
            && columns.Any(c => string.Equals(c.Name, geometryColumn, StringComparison.OrdinalIgnoreCase)
                && string.Equals(c.Type, StGeometry, StringComparison.OrdinalIgnoreCase));

        string? id = Named(registration?.RowId) ?? Named("OBJECTID");

        if (Named("GDB_BRANCH_ID") is { } branch)
        {
            if (id is null || Named("GDB_FROM_DATE") is not { } from || Named("GDB_IS_DELETE") is not { } deleted)
            {
                return new GeodatabaseClass(null,
                    $"'{table}' is branch versioned in an enterprise geodatabase, and this account cannot see all of the columns "
                    + "its default version is told from: the object id, GDB_FROM_DATE and GDB_IS_DELETE. Grant select on the "
                    + "whole table (ADR-389).", id);
            }

            return new GeodatabaseClass(
                new GeodatabaseReading(
                    GeodatabaseRows.Branch, stGeometry, ObjectId: id, FromDate: from, BranchId: branch, IsDelete: deleted,
                    ArchiveOid: Named("GDB_ARCHIVE_OID")),
                Column: id);
        }

        if (Named("GDB_TO_DATE") is { } to && Named("GDB_FROM_DATE") is not null)
        {
            return new GeodatabaseClass(new GeodatabaseReading(GeodatabaseRows.Archive, stGeometry, ToDate: to), Column: id);
        }

        if (registration is { Versioned: true })
        {
            return registration.View is { } view
                ? new GeodatabaseClass(new GeodatabaseReading(GeodatabaseRows.Versioned, stGeometry, View: view), Column: id)
                : new GeodatabaseClass(null,
                    $"'{table}' is versioned in an enterprise geodatabase (registration {registration.Id}): its edits are kept in "
                    + $"delta tables beside it, and it is read through its versioned view, '{table}_evw', which is not there or which "
                    + "this account may not read. Make the view with ArcGIS Pro's Create Versioned View tool, or grant select on "
                    + "it (ADR-389).", id);
        }

        return stGeometry
            ? new GeodatabaseClass(new GeodatabaseReading(GeodatabaseRows.All, StGeometry: true), Column: id)
            : new GeodatabaseClass(null, null, registration is null ? null : id);
    }

    /// <summary>A few words for a list: what the class is, and which rows of it are read.</summary>
    /// <param name="reading">How it is read.</param>
    /// <returns>The words.</returns>
    public static string Says(GeodatabaseReading reading)
    {
        ArgumentNullException.ThrowIfNull(reading);

        return reading.Rows switch
        {
            GeodatabaseRows.Branch => "Branch versioned: the default version is read",
            GeodatabaseRows.Archive => "Archived: the current rows are read",
            GeodatabaseRows.Versioned => "Versioned: the default version is read",
            _ => "Esri ST_GEOMETRY",
        };
    }

    /// <summary>A reading as the catalogue keeps it.</summary>
    /// <param name="reading">The reading, or null.</param>
    /// <returns>JSON, or null.</returns>
    public static string? Write(GeodatabaseReading? reading) => reading is null ? null : JsonSerializer.Serialize(reading, Written);

    /// <summary>A reading as the catalogue kept it.</summary>
    /// <param name="json">What <see cref="Write"/> wrote, or null.</param>
    /// <returns>The reading, or null.</returns>
    public static GeodatabaseReading? Read(string? json) =>
        json is null ? null : JsonSerializer.Deserialize<GeodatabaseReading>(json, Written);
}
