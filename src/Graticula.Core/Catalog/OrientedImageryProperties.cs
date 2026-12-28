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
            if (value is null)
            {
                continue;
            }

            if ((refusal = Refusal(name, value, hasField)) is not null)
            {
                return null;
            }

            kept[name] = value.DeepClone();
        }

        if (Number(kept["nearDistance"]) is { } near && Number(kept["farDistance"]) is { } far && near >= far)
        {
            refusal = "The near distance must be less than the far distance.";
            return null;
        }

        return kept;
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
