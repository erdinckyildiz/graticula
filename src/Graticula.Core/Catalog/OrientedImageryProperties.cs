using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace Graticula.Catalog;

/// <summary>
/// What a layer of camera points says about its images — ArcGIS's <c>orientedImageryProperties</c>, ADR-374.
/// </summary>
/// <remarks>
/// <b>The document is the web map specification's object</b>, checked against what the specification says of each property
/// and kept as it was written. A value a feature carries in a field of the same name is stronger than the one here.
/// </remarks>
public static class OrientedImageryProperties
{
    /// <summary>The kinds of imagery a layer may hold.</summary>
    public static readonly IReadOnlyList<string> Types =
    [
        "Horizontal", "Oblique", "Nadir", "360", "Inspection",
        "AerialFrameVideo", "Aerial360Video", "TerrestrialFrameVideo", "Terrestrial360Video",
    ];

    private static readonly string[] TimeUnits = ["Minutes", "Hours", "Days", "Weeks", "Months", "Years"];

    private static readonly string[] Texts =
    [
        "imagePathPrefix", "imagePathSuffix", "videoPathPrefix", "videoPathSuffix", "depthImagePathPrefix",
        "depthImagePathSuffix", "demPathPrefix", "demPathSuffix", "orientationAccuracy",
    ];

    /// <summary>The properties that name a field of the layer.</summary>
    private static readonly string[] Fields =
        ["imageGeometryField", "imageReferenceField", "referenceIDField", "sequenceOrderField"];

    private static readonly Dictionary<string, (double Least, double Most)> Numbers = new(StringComparer.Ordinal)
    {
        ["cameraHeading"] = (-999, 360),
        ["cameraHeight"] = (0, 1_000_000),
        ["cameraPitch"] = (0, 180),
        ["cameraRoll"] = (-90, 90),
        ["coveragePercent"] = (-50, 50),
        ["farDistance"] = (0, 1_000_000),
        ["horizontalFieldOfView"] = (0, 360),
        ["imageRotation"] = (-360, 360),
        ["maximumDistance"] = (0, 1_000_000),
        ["nearDistance"] = (0, 1_000_000),
        ["verticalFieldOfView"] = (0, 180),
        ["verticalSearchRange"] = (0, 1_000_000),
    };

    /// <summary>The object with only what the specification names and what has a value, or the reason it is refused.</summary>
    /// <param name="sent">What was sent.</param>
    /// <param name="hasField">Whether the layer has a field of this name.</param>
    /// <param name="refusal">Why it is refused, a sentence.</param>
    /// <returns>The object to keep, or null.</returns>
    public static JsonObject? Read(JsonNode? sent, Func<string, bool> hasField, out string? refusal)
    {
        ArgumentNullException.ThrowIfNull(hasField);
        refusal = null;

        if (sent is not JsonObject given)
        {
            refusal = "The properties of an oriented imagery layer are a JSON object.";
            return null;
        }

        JsonObject kept = [];

        foreach ((string name, JsonNode? value) in given)
        {
            // ArcGIS's documents say every property, an empty text where there is none; a prefix of our own making is not the layer's.
            JsonNode? said = name.EndsWith("PathPrefix", StringComparison.Ordinal) && Text(value) is { } text ? WithoutOurs(text) : value;

            if (said is null || (Text(said) is { Length: 0 }))
            {
                continue;
            }

            if ((refusal = Refusal(name, said, hasField)) is not null)
            {
                return null;
            }

            kept[name] = said.DeepClone();
        }

        if (Number(kept["nearDistance"]) is { } near && Number(kept["farDistance"]) is { } far && near >= far)
        {
            refusal = "The near distance must be less than the far distance.";
            return null;
        }

        return kept;
    }

    /// <summary>A path's prefix without the address and the ticket a layer's document puts before it (ADR-374 §5.9).</summary>
    private static string WithoutOurs(string prefix) =>
        System.Text.RegularExpressions.Regex.Replace(prefix, @"^https?://[^?#]+/FeatureServer/\d+/(images|videos|depths)/[A-Za-z0-9_-]{27,}/", string.Empty);

    /// <summary>Gives every property the specification names and a layer leaves out the value it has where nobody says otherwise.</summary>
    /// <param name="properties">The layer's own properties; filled in place.</param>
    /// <returns>The names that were filled.</returns>
    public static IReadOnlyList<string> Complete(JsonObject properties)
    {
        ArgumentNullException.ThrowIfNull(properties);
        string type = (string?)properties["orientedImageryType"] ?? string.Empty;
        bool round = type.Contains("360", StringComparison.Ordinal), high = type is "Oblique" or "Nadir" or "AerialFrameVideo", close = type == "Inspection";
        double far = Number(properties["farDistance"]) ?? (high ? 500 : close ? 5 : 50);

        List<string> filled = [];

        foreach ((string name, JsonNode value) in (IReadOnlyList<(string, JsonNode)>)
                 [
                     ("maximumDistance", Math.Max(100, 2 * far)), ("coveragePercent", 0), ("horizontalMeasurementUnit", "Meter"),
                     ("verticalMeasurementUnit", "Meter"), ("timeIntervalUnit", "Days"), ("orientedImageryType", string.Empty),
                     ("cameraHeading", -999), ("cameraPitch", type == "Nadir" ? 0 : high ? 45 : 90), ("cameraRoll", 0), ("cameraHeight", high ? 100 : 1.8),
                     ("horizontalFieldOfView", round ? 360 : 60), ("verticalFieldOfView", round ? 180 : 40),
                     ("nearDistance", high ? 5 : close ? 0.1 : 1), ("farDistance", far), ("imageRotation", 0),
                     .. Texts.Where(t => !t.StartsWith("video", StringComparison.Ordinal)).Select(t => (t, (JsonNode)string.Empty)),
                 ])
        {
            if (properties[name] is null)
            {
                properties[name] = value;
                filled.Add(name);
            }
        }

        // The near end stays before the far one a layer gave.
        if (filled.Contains("nearDistance") && Number(properties["nearDistance"]) >= far)
        {
            properties["nearDistance"] = far / 10;
        }

        return filled;
    }

    /// <summary>What a layer itself says, from an <c>orientedImageryInfo</c> that may be a document of ours sent back.</summary>
    /// <param name="info">The <c>orientedImageryInfo</c>.</param>
    /// <returns>Its properties, without the ones listed as <c>assumed</c> that still have the value they were filled with.</returns>
    public static JsonNode? Said(JsonNode? info)
    {
        if ((info as JsonObject)?["orientedImageryProperties"] is not JsonObject given || info["assumed"] is not JsonArray listed)
        {
            return (info as JsonObject)?["orientedImageryProperties"]?.DeepClone();
        }

        HashSet<string> assumed = [.. listed.Select(Text).OfType<string>()];
        JsonObject said = [];

        foreach ((string name, JsonNode? value) in given)
        {
            if (!assumed.Contains(name))
            {
                said[name] = value?.DeepClone();
            }
        }

        JsonObject filled = (JsonObject)JsonNode.Parse(said.ToJsonString())!;
        Complete(filled);

        foreach (string name in assumed)
        {
            // Somebody who changed a filled value and left the list as it was means the change.
            JsonNode? value = Text(given[name]) is { } text && name.EndsWith("PathPrefix", StringComparison.Ordinal) ? WithoutOurs(text) : given[name]?.DeepClone();

            if (value is not null && value.ToJsonString() != (filled[name] ?? string.Empty).ToJsonString())
            {
                said[name] = value;
            }
        }

        return said;
    }

    private static string? Refusal(string name, JsonNode value, Func<string, bool> hasField)
    {
        if (Numbers.TryGetValue(name, out (double Least, double Most) bounds))
        {
            return Number(value) is { } n && n >= bounds.Least && n <= bounds.Most
                ? null
                : FormattableString.Invariant($"'{name}' must be a number from {bounds.Least} to {bounds.Most}.");
        }

        if (Texts.Contains(name, StringComparer.Ordinal))
        {
            return Text(value) is { Length: <= 2048 } ? null : $"'{name}' must be text of at most 2048 characters.";
        }

        if (Fields.Contains(name, StringComparer.Ordinal))
        {
            return Text(value) is not { } field
                ? $"'{name}' must be the name of a field."
                : hasField(field) ? null : $"'{name}' names '{field}', which is not a field of this layer.";
        }

        switch (name)
        {
            case "orientedImageryType":
                return Text(value) is { } type && Types.Contains(type, StringComparer.Ordinal)
                    ? null
                    : $"'orientedImageryType' must be one of {string.Join(", ", Types)}.";

            case "timeIntervalUnit":
                return Text(value) is { } unit && TimeUnits.Contains(unit, StringComparer.Ordinal)
                    ? null
                    : $"'timeIntervalUnit' must be one of {string.Join(", ", TimeUnits)}.";

            case "horizontalMeasurementUnit" or "verticalMeasurementUnit":
                return Text(value) is { Length: <= 40 } ? null : $"'{name}' must be the name of a unit.";

            case "sequenceOrderFields":
                return value is JsonArray { Count: <= 8 } fields
                    ? fields.Select(f => f is JsonObject one && Text(one["field"]) is { } field && hasField(field)
                            && (one["order"] is null || Text(one["order"]) is "asc" or "desc")
                        ? null
                        : "Each of 'sequenceOrderFields' must be {\"field\": a field of this layer, \"order\": \"asc\" or \"desc\"}.")
                        .FirstOrDefault(why => why is not null)
                    : "'sequenceOrderFields' must be a list of at most eight fields.";

            case "elevationSource":
                return value is JsonObject source
                    && (Number(source["constantElevation"]) is not null
                        || (Text(source["url"]) is { Length: <= 2048 } url
                            && (url.StartsWith("https://", StringComparison.OrdinalIgnoreCase) || url.StartsWith('/'))))
                    ? null
                    : "'elevationSource' must have a 'constantElevation' or the https:// 'url' of an image service.";

            default:
                return $"'{name}' is not a property of an oriented imagery layer.";
        }
    }

    private static double? Number(JsonNode? node) =>
        node is JsonValue value && value.GetValueKind() == JsonValueKind.Number && value.TryGetValue(out double n)
        && double.IsFinite(n) ? n : null;

    private static string? Text(JsonNode? node) =>
        node is JsonValue value && value.TryGetValue(out string? text) ? text : null;
}
