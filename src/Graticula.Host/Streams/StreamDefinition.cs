using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text.Json;
using System.Text.Json.Nodes;
using Graticula.Features;
using Graticula.Geometries;

namespace Graticula.Host.Streams;

/// <summary>One field of a stream's schema — ADR-324 §5.1.</summary>
/// <param name="Name">Its name, as a feature's attributes spell it.</param>
/// <param name="Type">ArcGIS's name for its type: <c>esriFieldTypeString</c> and the rest of <see cref="StreamDefinition.FieldTypes"/>.</param>
/// <param name="Alias">What a person reads, or the name.</param>
/// <param name="Nullable">Whether an observation may leave it out or send null.</param>
internal sealed record StreamField(string Name, string Type, string Alias, bool Nullable);

/// <summary>Where a stream keeps the latest observation of each track — ADR-324 §5.7.</summary>
/// <param name="Service">The hosted service's name, folder-qualified as the catalogue names it (<c>hosted/vehicles</c>).</param>
/// <param name="Layer">The layer's id in that service.</param>
internal sealed record StreamLatest(string Service, int Layer);

/// <summary>
/// What a stream service is: its fields, its geometry, its spatial reference and its track — ADR-324 §5.1. The content of
/// its <c>streamservice</c> document.
/// </summary>
/// <param name="Fields">The schema, without the object id field the server adds.</param>
/// <param name="GeometryType">ArcGIS's name: <c>esriGeometryPoint</c>, <c>esriGeometryMultipoint</c>, <c>esriGeometryPolyline</c> or <c>esriGeometryPolygon</c>.</param>
/// <param name="Wkid">The spatial reference observations are kept and sent in.</param>
/// <param name="TrackIdField">The field that names a track — required, a string or integer field.</param>
/// <param name="StartTimeField">The field that holds an observation's time, or null.</param>
/// <param name="Latest">The hosted layer that keeps the latest observation per track, or null.</param>
internal sealed record StreamDefinition(
    IReadOnlyList<StreamField> Fields,
    string GeometryType,
    int Wkid,
    string TrackIdField,
    string? StartTimeField = null,
    StreamLatest? Latest = null)
{
    /// <summary>The object id field every stream's features carry, assigned on ingest.</summary>
    public const string ObjectIdField = "objectid";

    /// <summary>The most fields a stream may have.</summary>
    public const int MaximumFields = 100;

    /// <summary>The field types a stream's schema may use.</summary>
    public static readonly IReadOnlyList<string> FieldTypes =
    [
        "esriFieldTypeString", "esriFieldTypeInteger", "esriFieldTypeSmallInteger", "esriFieldTypeDouble",
        "esriFieldTypeSingle", "esriFieldTypeDate", "esriFieldTypeGUID",
    ];

    /// <summary>The geometry types a stream may have.</summary>
    public static readonly IReadOnlyList<string> GeometryTypes =
        ["esriGeometryPoint", "esriGeometryMultipoint", "esriGeometryPolyline", "esriGeometryPolygon"];

    private static readonly JsonSerializerOptions Options = new(JsonSerializerDefaults.Web);

    /// <summary>The field by its name, compared without regard to case as ArcGIS compares field names.</summary>
    /// <param name="name">The name.</param>
    /// <returns>The field, or null.</returns>
    public StreamField? Field(string name) =>
        Fields.FirstOrDefault(f => string.Equals(f.Name, name, StringComparison.OrdinalIgnoreCase));

    /// <summary>Whether a geometry read from an observation is of this stream's type.</summary>
    /// <param name="kind">The geometry's kind.</param>
    /// <returns>True when it is.</returns>
    public bool Accepts(GeometryKind kind) => GeometryType switch
    {
        "esriGeometryPoint" => kind == GeometryKind.Point,
        "esriGeometryMultipoint" => kind == GeometryKind.MultiPoint,
        "esriGeometryPolyline" => kind is GeometryKind.LineString or GeometryKind.MultiLineString,
        "esriGeometryPolygon" => kind is GeometryKind.Polygon or GeometryKind.MultiPolygon,
        _ => false,
    };

    /// <summary>What each field holds, for the where parser (dates bound as dates, numbers as numbers).</summary>
    public IReadOnlyDictionary<string, FieldType> ParserTypes()
    {
        Dictionary<string, FieldType> types = new(StringComparer.OrdinalIgnoreCase)
        {
            [ObjectIdField] = FieldType.BigInteger,
        };

        foreach (StreamField field in Fields)
        {
            types[field.Name] = field.Type switch
            {
                "esriFieldTypeInteger" => FieldType.Integer,
                "esriFieldTypeSmallInteger" => FieldType.SmallInteger,
                "esriFieldTypeDouble" => FieldType.Double,
                "esriFieldTypeSingle" => FieldType.Single,
                "esriFieldTypeDate" => FieldType.Date,
                "esriFieldTypeGUID" => FieldType.Guid,
                _ => FieldType.Text,
            };
        }

        return types;
    }

    /// <summary>The definition as its document keeps it.</summary>
    public byte[] ToUtf8() => JsonSerializer.SerializeToUtf8Bytes(this, Options);

    /// <summary>Reads a definition a document keeps; null when it is not one.</summary>
    /// <param name="content">The document's content.</param>
    /// <returns>The definition, or null.</returns>
    public static StreamDefinition? FromUtf8(ReadOnlySpan<byte> content)
    {
        try
        {
            StreamDefinition? read = JsonSerializer.Deserialize<StreamDefinition>(content, Options);
            return read is not null && Validate(read) is null ? read : null;
        }
        catch (JsonException)
        {
            return null;
        }
    }

    /// <summary>
    /// Why a definition cannot be a stream, in a sentence for whoever made it, or null when it can.
    /// </summary>
    /// <param name="definition">The definition.</param>
    /// <returns>The refusal, or null.</returns>
    public static string? Validate(StreamDefinition definition)
    {
        ArgumentNullException.ThrowIfNull(definition);

        if (definition.Fields is null || definition.Fields.Count == 0)
        {
            return "A stream needs at least one field: the one that names a track.";
        }

        if (definition.Fields.Count > MaximumFields)
        {
            return $"A stream may have at most {MaximumFields} fields; this one has {definition.Fields.Count}.";
        }

        HashSet<string> seen = new(StringComparer.OrdinalIgnoreCase);
        foreach (StreamField field in definition.Fields)
        {
            if (field is null || string.IsNullOrWhiteSpace(field.Name))
            {
                return "Every field needs a name.";
            }

            if (!IsName(field.Name))
            {
                return $"'{field.Name}' is not a field name: use letters, digits and underscores, starting with a letter, "
                    + "at most 64 characters.";
            }

            if (string.Equals(field.Name, ObjectIdField, StringComparison.OrdinalIgnoreCase))
            {
                return $"'{ObjectIdField}' is the object id the server assigns to every observation; name the field otherwise.";
            }

            if (!seen.Add(field.Name))
            {
                return $"The field '{field.Name}' is named twice.";
            }

            if (!FieldTypes.Contains(field.Type, StringComparer.Ordinal))
            {
                return $"The field '{field.Name}' has the type '{field.Type}'; a stream's fields are one of "
                    + string.Join(", ", FieldTypes) + ".";
            }
        }

        if (!GeometryTypes.Contains(definition.GeometryType, StringComparer.Ordinal))
        {
            return $"'{definition.GeometryType}' is not a geometry type a stream has; use one of "
                + string.Join(", ", GeometryTypes) + ".";
        }

        if (definition.Wkid <= 0)
        {
            return "A stream needs the WKID of its spatial reference.";
        }

        if (definition.Field(definition.TrackIdField ?? string.Empty) is not { } track)
        {
            return $"The track id field '{definition.TrackIdField}' is not one of the stream's fields.";
        }

        if (track.Type is not ("esriFieldTypeString" or "esriFieldTypeInteger" or "esriFieldTypeSmallInteger" or "esriFieldTypeGUID"))
        {
            return $"The track id field '{track.Name}' is a {track.Type}; a track is named by text, an integer or a GUID.";
        }

        if (definition.StartTimeField is { Length: > 0 } start
            && definition.Field(start) is not { Type: "esriFieldTypeDate" })
        {
            return $"The start time field '{start}' must be one of the stream's date fields.";
        }

        if (definition.Latest is { } latest && (string.IsNullOrWhiteSpace(latest.Service) || latest.Layer < 0))
        {
            return "The latest-per-track layer needs a service and a layer id.";
        }

        return null;
    }

    private static bool IsName(string name) =>
        name.Length is > 0 and <= 64
        && char.IsAsciiLetter(name[0])
        && name.All(c => char.IsAsciiLetterOrDigit(c) || c == '_');

    /// <summary>The fields as ArcGIS lists them: the object id first, then the schema.</summary>
    public JsonArray FieldsJson()
    {
        JsonArray fields =
        [
            new JsonObject
            {
                ["name"] = ObjectIdField, ["type"] = "esriFieldTypeOID", ["alias"] = "OBJECTID", ["nullable"] = false,
                ["editable"] = false,
            },
        ];

        foreach (StreamField field in Fields)
        {
            JsonObject entry = new()
            {
                ["name"] = field.Name,
                ["type"] = field.Type,
                ["alias"] = string.IsNullOrWhiteSpace(field.Alias) ? field.Name : field.Alias,
                ["nullable"] = field.Nullable && !string.Equals(field.Name, TrackIdField, StringComparison.OrdinalIgnoreCase),
                ["editable"] = true,
            };

            if (field.Type == "esriFieldTypeString")
            {
                entry["length"] = 256;
            }

            fields.Add(entry);
        }

        return fields;
    }

    /// <summary>A small symbol by geometry type, as a published stream's <c>drawingInfo</c> carries one.</summary>
    public JsonObject DrawingInfoJson()
    {
        JsonObject symbol = GeometryType switch
        {
            "esriGeometryPolyline" => new JsonObject
            {
                ["type"] = "esriSLS", ["style"] = "esriSLSSolid", ["color"] = new JsonArray(0, 92, 175, 255), ["width"] = 2,
            },
            "esriGeometryPolygon" => new JsonObject
            {
                ["type"] = "esriSFS", ["style"] = "esriSFSSolid", ["color"] = new JsonArray(0, 92, 175, 90),
                ["outline"] = new JsonObject
                {
                    ["type"] = "esriSLS", ["style"] = "esriSLSSolid", ["color"] = new JsonArray(0, 92, 175, 255), ["width"] = 1,
                },
            },
            _ => new JsonObject
            {
                ["type"] = "esriSMS", ["style"] = "esriSMSCircle", ["color"] = new JsonArray(0, 92, 175, 255), ["size"] = 8,
                ["angle"] = 0, ["xoffset"] = 0, ["yoffset"] = 0,
                ["outline"] = new JsonObject { ["color"] = new JsonArray(255, 255, 255, 255), ["width"] = 1 },
            },
        };

        return new JsonObject
        {
            ["renderer"] = new JsonObject { ["type"] = "simple", ["description"] = string.Empty, ["symbol"] = symbol },
        };
    }

    /// <summary>A number as text in the invariant culture, for messages.</summary>
    internal static string Text(double value) => value.ToString(CultureInfo.InvariantCulture);
}
