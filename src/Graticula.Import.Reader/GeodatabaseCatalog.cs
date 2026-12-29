using System;
using System.Collections.Generic;
using Graticula.Platform.Admin;
using OSGeo.OGR;
using Dataset = OSGeo.GDAL.Dataset;
using Gdal = OSGeo.GDAL.Gdal;
using GdalConst = OSGeo.GDAL.GdalConst;

namespace Graticula.Import.Reader;

/// <summary>
/// A File Geodatabase's own catalogue: its domains and each table's subtypes — ADR-065.
/// </summary>
/// <remarks>
/// <para>
/// <b>Read from the XML the geodatabase keeps, because the binding cannot hand over a coded value.</b>
/// GDAL reads a geodatabase's field domains, and its C# binding exposes a range's bounds — but not the
/// list of codes of a coded-value domain, which is the kind that matters (measured 2026-09-12 against
/// GDAL 3.13's C# binding: <c>GetMinAsDouble</c> is bound, <c>GetEnumeration</c> is not). Subtypes are
/// not in GDAL's API at all. Both are in the <c>GDB_Items</c> system table, which the OpenFileGDB driver
/// lists when asked with <c>LIST_ALL_TABLES=YES</c>: each item's <c>Definition</c> is an XML document in
/// the geodatabase XML schema Esri publishes — <c>GPCodedValueDomain2</c> and <c>GPRangeDomain2</c> for
/// domains, and for a feature class the <c>SubtypeFieldName</c>, <c>DefaultSubtypeCode</c> and array of
/// <c>Subtype</c> elements with their <c>SubtypeFieldInfo</c> that the published *XML schema of the
/// geodatabase* describes.
/// </para>
/// <para>
/// <b>Nothing here is required for an import to work.</b> An archive whose catalogue cannot be read is
/// imported exactly as before — labels, rows and geometry — and its domains and subtypes are reported as
/// not carried. A layer is never lost for the sake of its drop-downs.
/// </para>
/// </remarks>
internal static class GeodatabaseCatalog
{
    /// <summary>
    /// Reads the catalogue of a geodatabase, or answers empty for anything that is not one.
    /// </summary>
    /// <param name="path">The dataset path GDAL opens, already through <c>/vsizip/</c>.</param>
    /// <param name="driver">The short name of the driver that opened the archive for its features.</param>
    /// <returns>The catalogue.</returns>
    public static GeodatabaseDefinitions Read(string path, string driver)
    {
        // A shapefile has no catalogue, and asking its driver for system tables is asking nothing.
        if (!string.Equals(driver, "OpenFileGDB", StringComparison.Ordinal))
        {
            return new GeodatabaseDefinitions();
        }

        try
        {
            using Dataset? source = Gdal.OpenEx(
                path, (uint)GdalConst.OF_VECTOR, ["OpenFileGDB"], ["LIST_ALL_TABLES=YES"], null);

            using Layer? items = source?.GetLayerByName("GDB_Items");

            if (items is null)
            {
                return new GeodatabaseDefinitions { Unread = "the archive has no GDB_Items table to read domains and subtypes from." };
            }

            GeodatabaseDefinitions found = new();

            // <b>ADR-312 §5.8: a table's contingent values sit in their own column of the same item</b>
            // — <c>ContingentValues</c>, a binary column GDAL hands over as hexadecimal text. An
            // archive written before contingent values existed has no such column, and nothing is read.
            int contingentAt = items.GetLayerDefn().GetFieldIndex("ContingentValues");

            items.ResetReading();

            for (Feature? item = items.GetNextFeature(); item is not null; item = items.GetNextFeature())
            {
                using (item)
                {
                    int at = item.GetFieldIndex("Definition");

                    if (at < 0 || !item.IsFieldSetAndNotNull(at))
                    {
                        continue;
                    }

                    found.Add(
                        item.GetFieldAsString(at),
                        contingentAt >= 0 && item.IsFieldSetAndNotNull(contingentAt) ? item.GetFieldAsString(contingentAt) : null);
                }
            }

            return found;
        }
        catch (Exception e) when (e is ApplicationException or InvalidOperationException or ArgumentException)
        {
            return new GeodatabaseDefinitions { Unread = $"the geodatabase's catalogue could not be read: {e.Message}" };
        }
    }
}
