using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;

using Graticula.Features;
using Graticula.Geometries;

namespace Graticula.Cartography;

/// <summary>
/// The labels a layer keeps beside its renderer — ADR-379.
/// </summary>
/// <remarks>
/// <para>
/// <b>A member of the stored symbology document, not a column of its own.</b> CIM keeps a layer's label classes on
/// the feature layer, beside its renderer; this server stores the renderer alone, so the labels ride on it under
/// ArcGIS's REST name, <c>labelingInfo</c>. Everything that copies a layer's drawing then copies its labels.
/// </para>
/// <para>
/// <b>One field's value per class, and no filter.</b> No drawing face here runs an expression, and a class with a
/// <c>where</c> drawn without it would label features it was told to leave out. Each class that asks for more is
/// left out and named.
/// </para>
/// </remarks>
public static partial class LayerLabels
{
    /// <summary>What the labels are called in a stored document and in a <c>drawingInfo</c>.</summary>
    public const string Member = "labelingInfo";

    /// <summary>Points to pixels, at 96 to the inch.</summary>
    private const double PointsToPixels = 1 / 0.75;

    /// <summary>Whether a document says anything about labels, <c>null</c> and an empty list included.</summary>
    /// <param name="document">A renderer document or a <c>drawingInfo</c>.</param>
    /// <returns>True when it does; when it does not, a layer's stored labels stay.</returns>
    public static bool SaidIn(JsonObject document)
    {
        ArgumentNullException.ThrowIfNull(document);

        return document.ContainsKey(Member);
    }

    /// <summary>Reads label classes into the form that is stored.</summary>
    /// <param name="given">A <c>labelingInfo</c>, or null.</param>
    /// <param name="geometry">What the layer is made of, which decides a placement nobody gave.</param>
    /// <param name="fields">The layer's columns, or null when they are not known.</param>
    /// <param name="losses">Collects what is not kept.</param>
    /// <returns>The classes, or null when there are none to keep.</returns>
    public static JsonArray? Read(
        JsonNode? given, GeometryKind geometry, IReadOnlyList<FieldDescription>? fields, ICollection<string> losses)
    {
        ArgumentNullException.ThrowIfNull(losses);

        if (given is null)
        {
            return null;
        }

        if (given is not JsonArray classes)
        {
            throw new SymbologyException("`labelingInfo` must be a list of label classes.");
        }

        JsonArray kept = [];

        foreach (JsonNode? node in classes)
        {
            if (node is not JsonObject one)
            {
                throw new SymbologyException("Every entry in `labelingInfo` must be an object.");
            }

            string text = Text((one["labelExpressionInfo"] as JsonObject)?["expression"])
                ?? Text(one["labelExpression"]) ?? string.Empty;

            if (FieldOf(text) is not { } field)
            {
                losses.Add($"A label with the expression `{Short(text)}` was not stored: a label here is one field's value.");
                continue;
            }

            if (Text(one["where"]) is { Length: > 0 } where)
            {
                losses.Add($"The labels for `{Short(where)}` were not stored: a label class here covers the whole layer.");
                continue;
            }

            if (fields is not null)
            {
                string? found = fields
                    .Select(f => f.Name)
                    .OrderByDescending(n => string.Equals(n, field, StringComparison.Ordinal))
                    .FirstOrDefault(n => string.Equals(n, field, StringComparison.OrdinalIgnoreCase));

                if (found is null)
                {
                    losses.Add($"The labels from `{Short(field)}` were not stored: the layer has no such field.");
                    continue;
                }

                field = found;
            }

            kept.Add(Class(one, field, geometry, losses));
        }

        return kept.Count == 0 ? null : kept;
    }

    /// <summary>Takes a document's labels out of it, so what is left is the renderer.</summary>
    /// <param name="document">The stored document, changed in place.</param>
    /// <returns>Its label classes, or null.</returns>
    public static JsonArray? Take(JsonObject document)
    {
        ArgumentNullException.ThrowIfNull(document);

        JsonNode? found = document[Member];
        document.Remove(Member);

        return found as JsonArray;
    }

    /// <summary>The same, handing back what was there even when it is not a list, for a reader that refuses it.</summary>
    /// <param name="document">The document, changed in place.</param>
    /// <param name="found">Its labels, as given.</param>
    /// <returns><paramref name="found"/>.</returns>
    internal static JsonNode? Take(JsonObject document, JsonNode? found)
    {
        document.Remove(Member);

        return found;
    }

    /// <summary>The label classes of a stored document, or null when it has none or is not one.</summary>
    /// <param name="stored">The document as stored.</param>
    /// <returns>The classes.</returns>
    public static JsonArray? Of(string? stored)
    {
        // The text is asked first: most layers have no labels, and a document can be two million characters.
        if (stored is null || !stored.Contains("\"" + Member + "\"", StringComparison.Ordinal))
        {
            return null;
        }

        try
        {
            return JsonNode.Parse(stored) is JsonObject body && Cim.IsRenderer(body) ? Take(body) : null;
        }
        catch (JsonException)
        {
            return null;
        }
    }

    /// <summary>The fields the labels read.</summary>
    /// <param name="labels">The stored classes, or null.</param>
    /// <returns>Their names.</returns>
    public static IReadOnlyList<string> Fields(JsonArray? labels) =>
        labels is null ? [] : [.. Each(labels).Select(one => one.Field).Distinct(StringComparer.Ordinal)];

    /// <summary>The labels as MapLibre style layers.</summary>
    /// <param name="labels">The stored classes, or null.</param>
    /// <param name="layerName">The source layer, which begins each id.</param>
    /// <param name="forServer">
    /// True for this server's own drawing, which evaluates <c>["get", …]</c>; false for the published style, which
    /// writes the older <c>{field}</c> that every client of it reads.
    /// </param>
    /// <returns>One <c>symbol</c> layer per class.</returns>
    public static IReadOnlyList<JsonObject> StyleLayers(JsonArray? labels, string layerName, bool forServer)
    {
        if (labels is null)
        {
            return [];
        }

        List<JsonObject> layers = [];

        foreach ((JsonObject one, string field) in Each(labels))
        {
            JsonObject symbol = one["symbol"] as JsonObject ?? [];
            string placed = Text(one["labelPlacement"]) ?? string.Empty;

            JsonObject layout = new()
            {
                ["text-field"] = forServer || field.Contains('}', StringComparison.Ordinal) ? new JsonArray("get", field) : JsonValue.Create("{" + field + "}"),
                ["text-size"] = Math.Round((Number((symbol["font"] as JsonObject)?["size"]) ?? 10) * PointsToPixels, 3),
            };

            if (placed.Contains("Point", StringComparison.Ordinal))
            {
                LabelSide side = SideOf(placed);
                layout["text-anchor"] = Anchor(side);

                // This server knows how large each marker is and keeps clear of it; a style says a distance.
                if (!forServer)
                {
                    layout["text-offset"] = new JsonArray(0.6 * side.Across, 0.6 * side.Down);
                }
            }
            else if (placed.Contains("Line", StringComparison.Ordinal))
            {
                layout["symbol-placement"] = "line";
            }

            if (forServer && Text((symbol["font"] as JsonObject)?["weight"]) is "bold")
            {
                // Not in the published style: its text-font names a face this server has glyphs for.
                layout["text-font"] = new JsonArray("Bold");
            }

            JsonObject paint = new() { ["text-color"] = Css(symbol["color"], "#1f2933") };

            if (Number(symbol["haloSize"]) is { } halo and > 0)
            {
                paint["text-halo-color"] = Css(symbol["haloColor"], "#ffffff");
                paint["text-halo-width"] = Math.Round(halo * PointsToPixels, 3);
            }
            else
            {
                // Said, because this server's own drawing takes a halo nobody mentions as one pixel of white.
                paint["text-halo-color"] = "rgba(0,0,0,0)";
                paint["text-halo-width"] = 0.0;
            }

            JsonObject layer = new()
            {
                ["id"] = $"{layerName}-labels-{layers.Count}",
                ["type"] = "symbol",
                ["source"] = layerName,
                ["source-layer"] = layerName,
                ["layout"] = layout,
                ["paint"] = paint,
            };

            VisibleScaleRange range = new(Number(one["minScale"]) ?? 0, Number(one["maxScale"]) ?? 0);

            if (range.StyleMinZoom is { } from)
            {
                layer["minzoom"] = Math.Round(Math.Clamp(from, 0, 24), 6);
            }

            if (range.StyleMaxZoom is { } to)
            {
                layer["maxzoom"] = Math.Round(Math.Clamp(to, 0, 24), 6);
            }

            layers.Add(layer);
        }

        return layers;
    }

    /// <summary>The side a placement of ArcGIS's names: <c>…AboveRight</c>, <c>…CenterLeft</c>, <c>…BelowCenter</c>.</summary>
    private static LabelSide SideOf(string placement) => new(
        placement.EndsWith("Left", StringComparison.Ordinal) ? -1 : placement.EndsWith("Right", StringComparison.Ordinal) ? 1 : 0,
        placement.Contains("Above", StringComparison.Ordinal) ? -1 : placement.Contains("Below", StringComparison.Ordinal) ? 1 : 0);

    /// <summary>The same as a style says it: the part of the text that is nearest the point.</summary>
    private static string Anchor(LabelSide side) => (side.Across, side.Down) switch
    {
        (0, 0) => "center",
        (0, var down) => down < 0 ? "bottom" : "top",
        (var across, 0) => across < 0 ? "right" : "left",
        var (across, down) => (down < 0 ? "bottom-" : "top-") + (across < 0 ? "right" : "left"),
    };

    /// <summary>The side a style's <c>text-anchor</c> puts a text on, or null when it gives none.</summary>
    /// <param name="anchor">The <c>text-anchor</c>.</param>
    /// <returns>The side.</returns>
    internal static LabelSide? SideOf(JsonNode? anchor) => Text(anchor) is not { } said
        ? null
        : new LabelSide(
            said.EndsWith("right", StringComparison.Ordinal) ? -1 : said.EndsWith("left", StringComparison.Ordinal) ? 1 : 0,
            said.StartsWith("bottom", StringComparison.Ordinal) ? -1 : said.StartsWith("top", StringComparison.Ordinal) ? 1 : 0);

    private static IEnumerable<(JsonObject Class, string Field)> Each(JsonArray labels)
    {
        foreach (JsonNode? node in labels)
        {
            if (node is JsonObject one
                && FieldOf(Text((one["labelExpressionInfo"] as JsonObject)?["expression"]) ?? string.Empty) is { } field)
            {
                yield return (one, field);
            }
        }
    }

    /// <summary>One class, written whole so that every client finds each member it reads.</summary>
    private static JsonObject Class(JsonObject one, string field, GeometryKind geometry, ICollection<string> losses)
    {
        JsonObject symbol = one["symbol"] as JsonObject ?? [];
        JsonObject font = symbol["font"] as JsonObject ?? [];

        // What moves or turns a label, or writes behind it. None of the maps here draws them.
        string[] unread = [.. symbol
            .Where(p => p.Key is "angle" or "xoffset" or "yoffset" or "backgroundColor" or "borderLineColor" or "borderLineSize"
                && p.Value is not null && Number(p.Value) is not 0)
            .Select(p => $"`{p.Key}`")];

        if (unread.Length > 0)
        {
            losses.Add($"The labels from `{Short(field)}` keep no {string.Join(", ", unread)}.");
        }

        double from = Number(one["minScale"]) ?? 0;
        double to = Number(one["maxScale"]) ?? 0;

        if (VisibleScaleRange.Refusal(from, to) is { } refusal)
        {
            throw new SymbologyException($"The scales of the labels from `{Short(field)}` cannot be used. {refusal}");
        }

        double size = Number(font["size"]) ?? 10;

        if (size is <= 0 or > 500)
        {
            throw new SymbologyException($"A label's size must be more than 0 and at most 500 points; `{Short(field)}` has {size}.");
        }

        string placement = Text(one["labelPlacement"]) is { } given && PlacementName().IsMatch(given)
            ? given
            : geometry switch
            {
                GeometryKind.Point or GeometryKind.MultiPoint => "esriServerPointLabelPlacementAboveRight",
                GeometryKind.LineString or GeometryKind.MultiLineString => "esriServerLinePlacementAboveAlong",
                _ => "esriServerPolygonPlacementAlwaysHorizontal",
            };

        double halo = Math.Clamp(Number(symbol["haloSize"]) ?? 0, 0, 100);

        return new JsonObject
        {
            ["labelExpressionInfo"] = new JsonObject
            {
                ["expression"] = $"$feature[\"{field.Replace("\"", "\\\"", StringComparison.Ordinal)}\"]",
            },
            ["labelExpression"] = $"[{field}]",
            ["useCodedValues"] = one["useCodedValues"] is not JsonValue coded || !coded.TryGetValue(out bool use) || use,
            ["labelPlacement"] = placement,
            ["minScale"] = from,
            ["maxScale"] = to,
            ["symbol"] = new JsonObject
            {
                ["type"] = "esriTS",
                ["color"] = Colour(symbol["color"], [31, 41, 51, 255]),
                ["haloColor"] = Colour(symbol["haloColor"], [255, 255, 255, 255]),
                ["haloSize"] = halo,
                ["font"] = new JsonObject
                {
                    ["family"] = Text(font["family"]) is { Length: > 0 and <= 100 } family ? family : "Arial",
                    ["size"] = size,
                    ["style"] = Text(font["style"]) is "italic" ? "italic" : "normal",
                    ["weight"] = Text(font["weight"]) is "bold" ? "bold" : "normal",
                    ["decoration"] = "none",
                },
            },
        };
    }

    /// <summary>The field a label expression is the value of, or null when it is anything more.</summary>
    private static string? FieldOf(string expression)
    {
        Match match = OneField().Match(expression);

        if (!match.Success)
        {
            return null;
        }

        return match.Groups["quoted"].Success
            ? match.Groups["quoted"].Value.Replace("\\\"", "\"", StringComparison.Ordinal)
            : match.Groups["plain"].Success ? match.Groups["plain"].Value : match.Groups["old"].Value;
    }

    private static JsonArray Colour(JsonNode? node, byte[] otherwise)
    {
        double[] parts = node is JsonArray { Count: 3 or 4 } given
            ? [.. given.Select(p => Number(p) ?? -1)]
            : [];

        return parts.Length >= 3 && parts.All(p => p is >= 0 and <= 255)
            ? new JsonArray([.. parts.Concat([255.0]).Take(4).Select(p => (JsonNode)(int)Math.Round(p))])
            : new JsonArray([.. otherwise.Select(p => (JsonNode)(int)p)]);
    }

    private static string Css(JsonNode? colour, string otherwise)
    {
        if (colour is not JsonArray { Count: 4 } c)
        {
            return otherwise;
        }

        return FormattableString.Invariant(
            $"rgba({Number(c[0])},{Number(c[1])},{Number(c[2])},{Math.Round((Number(c[3]) ?? 255) / 255, 3)})");
    }

    private static string Short(string text) => text.Length > 80 ? text[..80] + "…" : text;

    private static string? Text(JsonNode? node) =>
        node is JsonValue value && value.TryGetValue(out string? text) ? text : null;

    private static double? Number(JsonNode? node) =>
        node is JsonValue && node.GetValueKind() == JsonValueKind.Number ? node.Deserialize<double>() : null;

    [GeneratedRegex(
        """^\s*(?:\$feature\[\s*(?:"(?<quoted>(?:[^"\\]|\\")+)"|'(?<quoted>[^'\\]+)')\s*\]|\$feature\.(?<plain>[A-Za-z_]\w*)|\[(?<old>[^\[\]]+)\])\s*;?\s*$""",
        RegexOptions.CultureInvariant)]
    private static partial Regex OneField();

    [GeneratedRegex("^esriServer[A-Za-z]{1,60}$", RegexOptions.CultureInvariant)]
    private static partial Regex PlacementName();
}
