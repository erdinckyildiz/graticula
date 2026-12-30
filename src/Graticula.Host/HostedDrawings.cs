using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text.Json;
using System.Text.Json.Nodes;
using Graticula.Cartography;
using Graticula.Formats;
using Graticula.Geometries;
using Graticula.Providers.PostGis;

namespace Graticula.Host;

/// <summary>
/// How an analysis result is drawn the moment it is opened — ADR-376 §5.10: by the field the task exists to compute, the
/// way ArcGIS's own result layers are, rather than in one flat colour until somebody restyles it.
/// </summary>
internal static class HostedDrawings
{
    /// <summary>Yellow through orange to red, light to dark (as <c>AnalysisRunner</c>'s summaries).</summary>
    private static readonly int[][] Ramp = [[254, 217, 118], [254, 178, 76], [253, 141, 60], [240, 59, 32], [189, 0, 38]];

    private static readonly int[][] Clusters =
        [[55, 126, 184], [228, 26, 28], [77, 175, 74], [152, 78, 163], [255, 127, 0], [166, 86, 40], [247, 129, 191], [102, 194, 165]];

    /// <summary>The canonical drawing for a task's result, or null for the generated one.</summary>
    internal static string? Of(string task, ImportedDataset dataset)
    {
        if (dataset.GeometryType is not { } kind)
        {
            return null;
        }

        JsonObject? renderer =
            Has(dataset, "Gi_Bin") is { } hot ? Unique(hot, kind,
            [
                (3, "Hot spot, 99% confidence", [214, 47, 39]), (2, "Hot spot, 95% confidence", [237, 117, 81]), (1, "Hot spot, 90% confidence", [250, 185, 132]),
                (0, "Not significant", [200, 200, 196]),
                (-1, "Cold spot, 90% confidence", [192, 204, 190]), (-2, "Cold spot, 95% confidence", [132, 158, 186]), (-3, "Cold spot, 99% confidence", [69, 117, 181]),
            ])
            : Has(dataset, "COType") is { } outlier ? Unique(outlier, kind,
            [
                ("HH", "High among high", [245, 151, 144]), ("HL", "High among low", [214, 47, 39]), ("LH", "Low among high", [69, 117, 181]),
                ("LL", "Low among low", [146, 180, 214]), ("NS", "Not significant", [200, 200, 196]),
            ])
            : Has(dataset, "COLOR_ID") is { } cluster ? Unique(cluster, kind,
                [(-1, "Noise", [170, 170, 166]), .. Clusters.Select((c, i) => ((object)(i + 1), "Cluster", c))])
            : task == "CreateDriveTimeAreas" && Has(dataset, "ToBreak") is { } ring ? Steps(ring, kind, dataset, reverse: true)
            : task is "InterpolatePoints" or "CalculateDensity" && Has(dataset, "Classes") is { } level ? Steps(level, kind, dataset, reverse: false)
            : Has(dataset, "INDEX_VALUE") is { } index ? Breaks(index, kind, dataset)
            : Has(dataset, "Point_Count") is { } points ? Breaks(points, kind, dataset)
            : Has(dataset, "Polyline_Count") is { } lines ? Breaks(lines, kind, dataset)
            : Has(dataset, "Polygon_Count") is { } polygons ? Breaks(polygons, kind, dataset)
            : null;

        if (renderer is null)
        {
            return null;
        }

        try
        {
            return SymbologyConversion.Read(new JsonObject { ["renderer"] = renderer }.ToJsonString(), kind).Canonical;
        }
        catch (SymbologyException)
        {
            // A drawing this server cannot read back is not worth a failed analysis.
            return null;
        }
    }

    private static string? Has(ImportedDataset dataset, string field) => dataset.Columns.Any(c => c.Name == field) ? field : null;

    private static IEnumerable<double> Values(ImportedDataset dataset, string field) => dataset.Features
        .Select(f => f.Values.TryGetValue(field, out JsonElement v) && v.ValueKind == JsonValueKind.Number ? v.GetDouble() : double.NaN)
        .Where(double.IsFinite);

    private static JsonObject Unique(string field, GeometryKind kind, IEnumerable<(object Value, string Label, int[] Colour)> values) => new()
    {
        ["type"] = "uniqueValue",
        ["field1"] = PostGisImporter.ColumnNameFor(field),
        ["uniqueValueInfos"] = new JsonArray([.. values.Select(v => (JsonNode)new JsonObject
        {
            ["value"] = Convert.ToString(v.Value, CultureInfo.InvariantCulture), ["label"] = v.Label, ["symbol"] = Symbol(kind, v.Colour),
        })]),
    };

    /// <summary>One colour for each value there is, along the ramp.</summary>
    private static JsonObject? Steps(string field, GeometryKind kind, ImportedDataset dataset, bool reverse)
    {
        double[] steps = [.. Values(dataset, field).Distinct().Order()];
        return steps.Length is 0 or > 32 ? null : Unique(field, kind, steps.Select((v, i) =>
            ((object)v, v.ToString("0.##", CultureInfo.InvariantCulture), At(steps.Length == 1 ? 0.5 : (reverse ? steps.Length - 1 - i : i) / (double)(steps.Length - 1)))));
    }

    /// <summary>Five equal classes from the smallest value to the largest.</summary>
    private static JsonObject? Breaks(string field, GeometryKind kind, ImportedDataset dataset)
    {
        double[] values = [.. Values(dataset, field)];

        if (values.Length == 0 || values.Max() <= values.Min())
        {
            return null;
        }

        double low = values.Min(), step = (values.Max() - low) / 5;
        string Said(double v) => v.ToString(step >= 1 ? "0.#" : "0.###", CultureInfo.InvariantCulture);
        return new JsonObject
        {
            ["type"] = "classBreaks",
            ["field"] = PostGisImporter.ColumnNameFor(field),
            ["minValue"] = low,
            ["classBreakInfos"] = new JsonArray([.. Enumerable.Range(0, 5).Select(i => (JsonNode)new JsonObject
            {
                ["classMinValue"] = low + (step * i),
                ["classMaxValue"] = i == 4 ? values.Max() : low + (step * (i + 1)),
                ["label"] = $"{Said(low + (step * i))} – {Said(low + (step * (i + 1)))}",
                ["symbol"] = Symbol(kind, Ramp[i]),
            })]),
        };
    }

    private static int[] At(double along)
    {
        double place = Math.Clamp(along, 0, 1) * (Ramp.Length - 1);
        int from = Math.Min((int)place, Ramp.Length - 2);
        return [.. Ramp[from].Select((c, i) => (int)Math.Round(c + ((Ramp[from + 1][i] - c) * (place - from))))];
    }

    private static JsonObject Symbol(GeometryKind kind, int[] colour)
    {
        JsonArray Colour(int alpha) => [colour[0], colour[1], colour[2], alpha];
        JsonObject edge = new() { ["type"] = "esriSLS", ["style"] = "esriSLSSolid", ["color"] = new JsonArray(70, 70, 70, 200), ["width"] = 0.6 };
        return kind switch
        {
            GeometryKind.Point or GeometryKind.MultiPoint => new JsonObject
            {
                ["type"] = "esriSMS", ["style"] = "esriSMSCircle", ["color"] = Colour(235), ["size"] = 7, ["outline"] = edge,
            },
            GeometryKind.LineString or GeometryKind.MultiLineString => new JsonObject
            {
                ["type"] = "esriSLS", ["style"] = "esriSLSSolid", ["color"] = Colour(255), ["width"] = 2.5,
            },
            _ => new JsonObject { ["type"] = "esriSFS", ["style"] = "esriSFSSolid", ["color"] = Colour(205), ["outline"] = edge },
        };
    }
}
