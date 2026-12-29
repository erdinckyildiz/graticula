using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
using OSGeo.OGR;
using OSGeo.OSR;

namespace Graticula.Import.Reader;

/// <summary>
/// Writes tables and feature classes into a new File Geodatabase, field by field — ADR-378. The export of a layer goes through GeoJSON,
/// which has no measures, no lengths and no types; what a linear referencing system hands out is made of all three.
/// </summary>
internal static class TableWriter
{
    /// <summary>Writes a geodatabase.</summary>
    /// <param name="input">
    /// A file of JSON lines: <c>{"table":{name,srid,geometry,fields:[{name,type,alias,length}]}}</c>, and after each of them its rows,
    /// <c>{"g":"base64 WKB","v":[values]}</c>. A date is milliseconds since 1970.
    /// </param>
    /// <param name="output">The <c>.gdb</c> folder, which is not there yet.</param>
    /// <returns>The answer.</returns>
    public static object Write(string input, string output)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(output)!);
        Driver driver = Ogr.GetDriverByName("OpenFileGDB") ?? throw new InvalidOperationException("This GDAL has no OpenFileGDB driver.");
        using DataSource target = driver.CreateDataSource(output, null) ?? throw new InvalidOperationException($"GDAL could not make '{output}'.");
        Layer? layer = null;
        List<string> types = [];
        long rows = 0;

        foreach (string line in File.ReadLines(input))
        {
            using JsonDocument read = JsonDocument.Parse(line);

            if (read.RootElement.TryGetProperty("table", out JsonElement table))
            {
                layer?.Dispose();
                layer = Make(target, table);
                types = [.. table.GetProperty("fields").EnumerateArray().Select(f => f.GetProperty("type").GetString()!)];
                continue;
            }

            using FeatureDefn definition = layer!.GetLayerDefn();
            using Feature feature = new(definition);

            if (read.RootElement.TryGetProperty("g", out JsonElement shape) && shape.ValueKind == JsonValueKind.String)
            {
                using Geometry made = Geometry.CreateFromWkb(shape.GetBytesFromBase64());
                feature.SetGeometry(made);
            }

            int i = 0;

            foreach (JsonElement value in read.RootElement.GetProperty("v").EnumerateArray())
            {
                Put(feature, i, types[i], value);
                i++;
            }

            if (layer.CreateFeature(feature) != 0)
            {
                throw new InvalidOperationException($"GDAL refused a row of '{layer.GetName()}'.");
            }

            rows++;
        }

        layer?.Dispose();
        target.FlushCache();
        return new { ok = true, rows };
    }

    private static Layer Make(DataSource target, JsonElement table)
    {
        string name = table.GetProperty("name").GetString()!;
        wkbGeometryType kind = table.TryGetProperty("geometry", out JsonElement geometry) && geometry.ValueKind == JsonValueKind.String
            ? geometry.GetString() switch
            {
                "point" => wkbGeometryType.wkbPoint,
                "line" => wkbGeometryType.wkbMultiLineString,
                "measured line" => wkbGeometryType.wkbMultiLineStringM,
                "area" => wkbGeometryType.wkbMultiPolygon,
                _ => throw new ArgumentException($"'{geometry.GetString()}' is no kind of geometry this writes."),
            }
            : wkbGeometryType.wkbNone;
        SpatialReference? reference = null;

        if (kind != wkbGeometryType.wkbNone)
        {
            int srid = table.GetProperty("srid").GetInt32();
            reference = new SpatialReference(string.Empty);

            // Esri's own numbers are not EPSG's, and PROJ keeps them apart.
            if (reference.SetFromUserInput($"EPSG:{srid}") != 0 && reference.SetFromUserInput($"ESRI:{srid}") != 0)
            {
                throw new ArgumentException($"PROJ does not know the coordinate system {srid}.");
            }

            reference.SetAxisMappingStrategy(AxisMappingStrategy.OAMS_TRADITIONAL_GIS_ORDER);
        }

        Layer layer = target.CreateLayer(name, reference, kind, null) ?? throw new InvalidOperationException($"GDAL could not make '{name}'.");
        reference?.Dispose();

        foreach (JsonElement field in table.GetProperty("fields").EnumerateArray())
        {
            using FieldDefn made = new(field.GetProperty("name").GetString()!, field.GetProperty("type").GetString() switch
            {
                "integer" => FieldType.OFTInteger,
                "big" => FieldType.OFTInteger64,
                "double" => FieldType.OFTReal,
                "date" => FieldType.OFTDateTime,
                _ => FieldType.OFTString,
            });

            if (field.TryGetProperty("length", out JsonElement length) && length.ValueKind == JsonValueKind.Number)
            {
                made.SetWidth(length.GetInt32());
            }

            if (field.TryGetProperty("alias", out JsonElement alias) && alias.ValueKind == JsonValueKind.String)
            {
                made.SetAlternativeName(alias.GetString()!);
            }

            if (layer.CreateField(made, 1) != 0)
            {
                throw new InvalidOperationException($"GDAL could not give '{name}' the field '{made.GetName()}'.");
            }
        }

        return layer;
    }

    private static void Put(Feature feature, int at, string type, JsonElement value)
    {
        if (value.ValueKind is JsonValueKind.Null or JsonValueKind.Undefined)
        {
            feature.SetFieldNull(at);
            return;
        }

        switch (type)
        {
            case "integer":
                feature.SetField(at, value.GetInt32());
                break;
            case "big":
                feature.SetFieldInteger64(at, value.GetInt64());
                break;
            case "double":
                feature.SetField(at, value.GetDouble());
                break;
            case "date":
                DateTime when = DateTimeOffset.FromUnixTimeMilliseconds(value.GetInt64()).UtcDateTime;

                // 100 is GDAL's flag for UTC.
                feature.SetField(at, when.Year, when.Month, when.Day, when.Hour, when.Minute, when.Second + (when.Millisecond / 1000f), 100);
                break;
            default:
                feature.SetField(at, value.ValueKind == JsonValueKind.String ? value.GetString() : value.GetRawText());
                break;
        }
    }
}
