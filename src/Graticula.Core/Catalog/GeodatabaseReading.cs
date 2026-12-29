using System;
using System.Collections.Generic;

namespace Graticula.Catalog;

/// <summary>Which rows of an enterprise geodatabase's table are the ones it has now — ADR-389.</summary>
public enum GeodatabaseRows
{
    /// <summary>Every row: the class is neither versioned nor archived.</summary>
    All,

    /// <summary>The newest row of each object in the default branch version, and none for a deleted one.</summary>
    Branch,

    /// <summary>The rows whose archive period is still open.</summary>
    Archive,

    /// <summary>The class's versioned view, which shows the default version of a traditionally versioned class.</summary>
    Versioned,
}

/// <summary>
/// How a class of an enterprise geodatabase is read, where reading its table plainly would be wrong — ADR-389.
/// </summary>
/// <param name="Rows">Which rows are the class's rows now.</param>
/// <param name="StGeometry">Whether the shape is Esri's <c>ST_GEOMETRY</c> type, which is read through its SQL functions.</param>
/// <param name="ObjectId">The object id column, for <see cref="GeodatabaseRows.Branch"/>.</param>
/// <param name="FromDate"><c>GDB_FROM_DATE</c> as this database spells it.</param>
/// <param name="ToDate"><c>GDB_TO_DATE</c>, likewise.</param>
/// <param name="BranchId"><c>GDB_BRANCH_ID</c>, likewise.</param>
/// <param name="IsDelete"><c>GDB_IS_DELETE</c>, likewise.</param>
/// <param name="ArchiveOid"><c>GDB_ARCHIVE_OID</c>, likewise, which tells apart two rows of one moment.</param>
/// <param name="View">The versioned view, in the table's schema.</param>
/// <remarks>
/// <b>Nothing is made in the geodatabase.</b> The relation is a subquery each statement carries, so an account that may
/// only select is enough, and a class whose versioning changes needs nothing undone. <b>A layer read this way is read
/// only</b>: an edit would have to write the geodatabase's own bookkeeping.
/// </remarks>
public sealed record GeodatabaseReading(
    GeodatabaseRows Rows,
    bool StGeometry = false,
    string? ObjectId = null,
    string? FromDate = null,
    string? ToDate = null,
    string? BranchId = null,
    string? IsDelete = null,
    string? ArchiveOid = null,
    string? View = null)
{
    /// <summary>What the relation calls the shape it computed from an <c>ST_GEOMETRY</c> column.</summary>
    public const string ComputedShape = "graticula_shape";

    /// <summary>The columns a geodatabase keeps for itself, which are not the class's fields.</summary>
    private static readonly HashSet<string> Kept = new(StringComparer.OrdinalIgnoreCase)
    {
        "GDB_BRANCH_ID", "GDB_FROM_DATE", "GDB_TO_DATE", "GDB_ARCHIVE_OID", "GDB_IS_DELETE", "GDB_DELETED_AT", "GDB_DELETED_BY",
        "GDB_GEOMATTR_DATA", "SDE_STATE_ID",
    };

    /// <summary>Whether a column is the geodatabase's own bookkeeping rather than a field.</summary>
    /// <param name="column">Its name, in any case.</param>
    /// <returns>Whether it is left out of the layer's fields.</returns>
    public static bool Keeps(string column) => Kept.Contains(column);

    /// <summary>The relation a layer's rows are read from, without an alias of its own.</summary>
    /// <param name="layer">The layer, whose names were checked when it was made.</param>
    /// <param name="openEnd">A moment every closed archive period ends before, as a literal of this database.</param>
    /// <param name="shape">The expression that makes a shape of an <c>ST_GEOMETRY</c> column, given the column.</param>
    /// <param name="also">Another system column to carry through, or null.</param>
    /// <returns>A table's name, or a subquery in brackets.</returns>
    public string Relation(LayerDefinition layer, string openEnd, Func<string, string>? shape = null, string? also = null)
    {
        ArgumentNullException.ThrowIfNull(layer);

        string table = Rows == GeodatabaseRows.Versioned
            ? $"{LayerDefinition.Quote(layer.SchemaName)}.{LayerDefinition.Quote(View!)}"
            : layer.QuotedTable;

        string? rows = Rows switch
        {
            GeodatabaseRows.Branch => Newest(table),
            GeodatabaseRows.Archive => $"g0.{LayerDefinition.Quote(ToDate!)} >= {openEnd}",
            _ => null,
        };

        string? computed = StGeometry && !layer.IsTable && shape is not null
            ? $", {shape("g0." + LayerDefinition.Quote(layer.GeometryColumn))} as {LayerDefinition.Quote(ComputedShape)}"
            : null;

        return rows is null && computed is null
            ? table
            : $"(select g0.*{(also is null ? null : $", g0.{also}")}{computed} from {table} g0{(rows is null ? null : $" where {rows}")})";
    }

    /// <summary>
    /// The newest row of each object, as a test on the row itself rather than a ranking of all of them.
    /// </summary>
    /// <remarks>
    /// <b>A test the planner can put after the layer's own filter.</b> Ranking with a window function first is the shape
    /// this is usually written in, and it reads every state of every feature before a map's box is looked at.
    /// </remarks>
    private string Newest(string table)
    {
        string id = LayerDefinition.Quote(ObjectId!), from = LayerDefinition.Quote(FromDate!), branch = LayerDefinition.Quote(BranchId!);
        string later = ArchiveOid is { } archive
            ? $"(g1.{from} > g0.{from} or (g1.{from} = g0.{from} and g1.{LayerDefinition.Quote(archive)} > g0.{LayerDefinition.Quote(archive)}))"
            : $"g1.{from} > g0.{from}";

        return $"g0.{branch} = 0 and coalesce(g0.{LayerDefinition.Quote(IsDelete!)}, 0) = 0 "
            + $"and not exists (select 1 from {table} g1 where g1.{id} = g0.{id} and g1.{branch} = 0 and {later})";
    }
}
