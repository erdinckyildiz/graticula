using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.Json;
using Graticula.Api.ArcGis;
using Graticula.Formats;
using Graticula.Geometries;

namespace Graticula.Host.Streams;

/// <summary>An observation as it was read, before it is projected and numbered.</summary>
/// <param name="Geometry">Its shape.</param>
/// <param name="Srid">The reference the shape is in.</param>
/// <param name="Attributes">Its values, by the stream's own field names, each of the field's type.</param>
internal sealed record StreamIncoming(Geometry Geometry, int Srid, IReadOnlyDictionary<string, object?> Attributes);

/// <summary>An observation accepted onto a stream: numbered, in the stream's reference.</summary>
/// <param name="ObjectId">The object id the ingest node gave it.</param>
/// <param name="Geometry">Its shape, in the stream's reference.</param>
/// <param name="Attributes">Its values, by field name; a date is epoch milliseconds, a GUID its text.</param>
internal sealed record StreamFeature(long ObjectId, Geometry Geometry, IReadOnlyDictionary<string, object?> Attributes);

/// <summary>
/// Reads and checks what is POSTed to a stream's ingest door against its definition — ADR-324 §5.4.
/// </summary>
/// <remarks>
/// <para>
/// <b>All or nothing.</b> Every feature is read and checked before any is accepted, and each bad one is reported by its
/// index, so a feed's author sees every fault at once and nothing half-sent reaches a subscriber.
/// </para>
/// <para>
/// <b>Esri JSON or GeoJSON, told apart by their own shapes</b>: a <c>type</c> of <c>Feature</c> or
/// <c>FeatureCollection</c> is GeoJSON, in WGS 84 as RFC 7946 has it; anything else is Esri JSON — one feature, an array,
/// or a feature set's <c>features</c> — in the stream's reference unless a geometry says otherwise.
/// </para>
/// </remarks>
internal static class StreamObservations
{
    /// <summary>The most features one POST may carry.</summary>
    public const int MaximumFeatures = 1000;

    /// <summary>The largest feature, as sent: one must fit in one site announcement (ADR-324 §5.6).</summary>
    public const int MaximumFeatureBytes = 7000;

    /// <summary>The largest body a POST may have.</summary>
    public const int MaximumBodyBytes = 1 << 20;

    /// <summary>Reads a POSTed body into observations, or every reason it cannot be.</summary>
    /// <param name="root">The body.</param>
    /// <param name="definition">The stream's definition.</param>
    /// <param name="features">What was read, when nothing was refused.</param>
    /// <returns>The refusals, empty when every feature was accepted.</returns>
    public static IReadOnlyList<string> Read(JsonElement root, StreamDefinition definition, out IReadOnlyList<StreamIncoming> features)
    {
        ArgumentNullException.ThrowIfNull(definition);
        List<string> errors = [];
        List<StreamIncoming> read = [];
        features = read;

        bool geoJson = root.ValueKind == JsonValueKind.Object
            && root.TryGetProperty("type", out JsonElement type) && type.ValueKind == JsonValueKind.String
            && type.GetString() is "Feature" or "FeatureCollection";

        List<JsonElement> items = [];
        if (geoJson)
        {
            if (root.GetProperty("type").GetString() == "Feature")
            {
                items.Add(root);
            }
            else if (root.TryGetProperty("features", out JsonElement list) && list.ValueKind == JsonValueKind.Array)
            {
                items.AddRange(list.EnumerateArray());
            }
            else
            {
                errors.Add("A GeoJSON FeatureCollection needs a 'features' array.");
                return errors;
            }
        }
        else if (root.ValueKind == JsonValueKind.Array)
        {
            items.AddRange(root.EnumerateArray());
        }
        else if (root.ValueKind == JsonValueKind.Object && root.TryGetProperty("features", out JsonElement set))
        {
            if (set.ValueKind != JsonValueKind.Array)
            {
                errors.Add("'features' must be an array of features.");
                return errors;
            }

            items.AddRange(set.EnumerateArray());
        }
        else if (root.ValueKind == JsonValueKind.Object)
        {
            items.Add(root);
        }
        else
        {
            errors.Add("The body must be a feature, an array of features, a feature set, or GeoJSON.");
            return errors;
        }

        if (items.Count == 0)
        {
            errors.Add("The body has no features.");
            return errors;
        }

        if (items.Count > MaximumFeatures)
        {
            errors.Add($"A POST may carry at most {MaximumFeatures} features; this one has {items.Count}. Send them in several.");
            return errors;
        }

        for (int i = 0; i < items.Count; i++)
        {
            JsonElement item = items[i];
            if (item.ValueKind != JsonValueKind.Object)
            {
                errors.Add($"Feature {i}: not a JSON object.");
                continue;
            }

            Geometry? geometry;
            int srid;
            string? error;
            JsonElement attributes;

            if (geoJson)
            {
                if (!item.TryGetProperty("geometry", out JsonElement shape) || shape.ValueKind != JsonValueKind.Object)
                {
                    errors.Add($"Feature {i}: a stream's observation needs a geometry.");
                    continue;
                }

                if (!GeoJsonGeometry.TryRead(shape, i, out geometry, out error) || geometry is null)
                {
                    errors.Add($"Feature {i}: {error}");
                    continue;
                }

                srid = 4326;
                attributes = item.TryGetProperty("properties", out JsonElement properties) ? properties : default;
            }
            else
            {
                if (!item.TryGetProperty("geometry", out JsonElement shape) || shape.ValueKind != JsonValueKind.Object)
                {
                    errors.Add($"Feature {i}: a stream's observation needs a geometry.");
                    continue;
                }

                if (!ArcGisGeometryReader.TryReadForEdit(shape, definition.Wkid, out geometry, out int? declared, out error) || geometry is null)
                {
                    errors.Add($"Feature {i}: {error}");
                    continue;
                }

                srid = declared ?? definition.Wkid;
                attributes = item.TryGetProperty("attributes", out JsonElement values) ? values : default;
            }

            if (geometry.IsEmpty)
            {
                errors.Add($"Feature {i}: the geometry is empty.");
                continue;
            }

            if (!definition.Accepts(geometry.Kind))
            {
                errors.Add($"Feature {i}: the geometry is a {geometry.Kind} and the stream's is {definition.GeometryType}.");
                continue;
            }

            if (Attributes(attributes, definition, out Dictionary<string, object?> values2) is { } refused)
            {
                errors.Add($"Feature {i}: {refused}");
                continue;
            }

            read.Add(new StreamIncoming(geometry, srid, values2));
        }

        return errors;
    }

    /// <summary>Checks an observation's attributes against the definition, giving each value its field's type.</summary>
    /// <param name="attributes">The <c>attributes</c> (or GeoJSON <c>properties</c>) object; default for none.</param>
    /// <param name="definition">The stream's definition.</param>
    /// <param name="values">The values, by the field's own name.</param>
    /// <returns>Why not, or null.</returns>
    public static string? Attributes(JsonElement attributes, StreamDefinition definition, out Dictionary<string, object?> values)
    {
        values = new Dictionary<string, object?>(StringComparer.Ordinal);

        if (attributes.ValueKind is not (JsonValueKind.Object or JsonValueKind.Undefined or JsonValueKind.Null))
        {
            return "'attributes' must be an object.";
        }

        if (attributes.ValueKind == JsonValueKind.Object)
        {
            foreach (JsonProperty property in attributes.EnumerateObject())
            {
                if (string.Equals(property.Name, StreamDefinition.ObjectIdField, StringComparison.OrdinalIgnoreCase))
                {
                    // The server numbers every observation; one a client sent is not kept.
                    continue;
                }

                if (definition.Field(property.Name) is not { } field)
                {
                    return $"the field \"{property.Name}\" does not exist in this Stream Service's schema.";
                }

                if (!TryValue(property.Value, field, out object? value, out string? why))
                {
                    return why;
                }

                values[field.Name] = value;
            }
        }

        foreach (StreamField field in definition.Fields)
        {
            bool track = string.Equals(field.Name, definition.TrackIdField, StringComparison.OrdinalIgnoreCase);
            bool present = values.TryGetValue(field.Name, out object? given) && given is not null;
            if (!present && (track || !field.Nullable))
            {
                return track
                    ? $"the track id field '{field.Name}' is missing; every observation names its track."
                    : $"the field '{field.Name}' may not be null.";
            }

            values.TryAdd(field.Name, null);
        }

        return null;
    }

    /// <summary>A JSON value as a field's type: text, a whole number, a number, epoch milliseconds or a GUID's text.</summary>
    internal static bool TryValue(JsonElement json, StreamField field, out object? value, out string? error)
    {
        value = null;
        error = null;

        if (json.ValueKind == JsonValueKind.Null)
        {
            return true;
        }

        switch (field.Type)
        {
            case "esriFieldTypeString":
                if (json.ValueKind == JsonValueKind.String)
                {
                    string text = json.GetString()!;
                    if (text.Length > 256)
                    {
                        error = $"the field '{field.Name}' holds at most 256 characters.";
                        return false;
                    }

                    value = text;
                    return true;
                }

                if (json.ValueKind == JsonValueKind.Number)
                {
                    // A number sent to a text field is its text — a feed that names its tracks 17 means "17".
                    value = json.GetRawText();
                    return true;
                }

                break;

            case "esriFieldTypeInteger" or "esriFieldTypeSmallInteger":
                if (json.ValueKind == JsonValueKind.Number && json.TryGetInt64(out long whole))
                {
                    (long low, long high) = field.Type == "esriFieldTypeSmallInteger"
                        ? (short.MinValue, short.MaxValue)
                        : (int.MinValue, int.MaxValue);
                    if (whole < low || whole > high)
                    {
                        error = $"the field '{field.Name}' holds whole numbers from {low} to {high}; {whole} is outside.";
                        return false;
                    }

                    value = whole;
                    return true;
                }

                break;

            case "esriFieldTypeDouble" or "esriFieldTypeSingle":
                if (json.ValueKind == JsonValueKind.Number && json.TryGetDouble(out double number) && double.IsFinite(number))
                {
                    value = number;
                    return true;
                }

                break;

            case "esriFieldTypeDate":
                if (json.ValueKind == JsonValueKind.Number && json.TryGetInt64(out long milliseconds))
                {
                    value = milliseconds;
                    return true;
                }

                if (json.ValueKind == JsonValueKind.String
                    && DateTimeOffset.TryParse(json.GetString(), CultureInfo.InvariantCulture,
                        DateTimeStyles.AssumeUniversal | DateTimeStyles.AdjustToUniversal, out DateTimeOffset when))
                {
                    value = when.ToUnixTimeMilliseconds();
                    return true;
                }

                break;

            case "esriFieldTypeGUID":
                if (json.ValueKind == JsonValueKind.String && Guid.TryParse(json.GetString()!.Trim('{', '}'), out Guid guid))
                {
                    value = "{" + guid.ToString("D").ToUpperInvariant() + "}";
                    return true;
                }

                break;
        }

        error = $"the field '{field.Name}' is a {field.Type} and was sent {Describe(json)}.";
        return false;
    }

    private static string Describe(JsonElement json) => json.ValueKind switch
    {
        JsonValueKind.String => "text",
        JsonValueKind.Number => "the number " + json.GetRawText(),
        JsonValueKind.True or JsonValueKind.False => "true or false",
        JsonValueKind.Array => "an array",
        JsonValueKind.Object => "an object",
        _ => json.ValueKind.ToString(),
    };

    /// <summary>A feature as a subscriber receives it: Esri feature JSON, in <paramref name="wkid"/>, with the fields asked for.</summary>
    /// <param name="feature">The feature; its geometry already in <paramref name="wkid"/>.</param>
    /// <param name="wkid">The reference to name.</param>
    /// <param name="outFields">The fields to send, or null for every field.</param>
    /// <returns>UTF-8 JSON.</returns>
    public static byte[] ToEsriJson(StreamFeature feature, int wkid, IReadOnlySet<string>? outFields = null)
    {
        ArgumentNullException.ThrowIfNull(feature);
        using MemoryStream buffer = new();
        using (Utf8JsonWriter writer = new(buffer, new JsonWriterOptions { Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping }))
        {
            writer.WriteStartObject();
            writer.WritePropertyName("geometry");
            ArcGisGeometryWriter.Write(writer, feature.Geometry, wkid);
            writer.WriteStartObject("attributes");
            if (outFields is null || outFields.Contains(StreamDefinition.ObjectIdField))
            {
                writer.WriteNumber(StreamDefinition.ObjectIdField, feature.ObjectId);
            }

            foreach ((string name, object? value) in feature.Attributes)
            {
                if (outFields is not null && !outFields.Contains(name))
                {
                    continue;
                }

                switch (value)
                {
                    case null: writer.WriteNull(name); break;
                    case string text: writer.WriteString(name, text); break;
                    case long whole: writer.WriteNumber(name, whole); break;
                    case int small: writer.WriteNumber(name, small); break;
                    case double number: writer.WriteNumber(name, number); break;
                    default: writer.WriteString(name, Convert.ToString(value, CultureInfo.InvariantCulture)); break;
                }
            }

            writer.WriteEndObject();
            writer.WriteEndObject();
        }

        return buffer.ToArray();
    }

    /// <summary>Reads back a feature this server wrote with <see cref="ToEsriJson"/> — another node's, relayed.</summary>
    /// <param name="json">The feature.</param>
    /// <param name="definition">The stream's definition.</param>
    /// <returns>The feature, or null when it does not read as one.</returns>
    public static StreamFeature? FromEsriJson(JsonElement json, StreamDefinition definition)
    {
        ArgumentNullException.ThrowIfNull(definition);
        if (json.ValueKind != JsonValueKind.Object
            || !json.TryGetProperty("geometry", out JsonElement shape)
            || !json.TryGetProperty("attributes", out JsonElement attributes)
            || attributes.ValueKind != JsonValueKind.Object
            || !attributes.TryGetProperty(StreamDefinition.ObjectIdField, out JsonElement oid)
            || !oid.TryGetInt64(out long objectId)
            || !ArcGisGeometryReader.TryReadForEdit(shape, definition.Wkid, out Geometry? geometry, out _, out _)
            || geometry is null
            || Attributes(attributes, definition, out Dictionary<string, object?> values) is not null)
        {
            return null;
        }

        return new StreamFeature(objectId, geometry, values);
    }

    /// <summary>The text of a JSON array of already-written features.</summary>
    internal static string ArrayOf(IEnumerable<byte[]> features)
    {
        StringBuilder text = new("[");
        bool first = true;
        foreach (byte[] feature in features)
        {
            if (!first)
            {
                text.Append(',');
            }

            text.Append(Encoding.UTF8.GetString(feature));
            first = false;
        }

        return text.Append(']').ToString();
    }
}
