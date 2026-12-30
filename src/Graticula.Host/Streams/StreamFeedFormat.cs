using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using System.Xml;
using System.Xml.Linq;
using Graticula.Api.ArcGis;
using Graticula.Formats;
using Graticula.Geometries;

namespace Graticula.Host.Streams;

/// <summary>One entry of what an address answered: its shape, when it has one of its own, and its values.</summary>
/// <param name="Geometry">The shape, or null when it is in two of the values.</param>
/// <param name="Srid">The shape's reference.</param>
/// <param name="Values">The values, a nested one's name with dots; text, a whole number, a number, true or false, or null.</param>
internal sealed record StreamFeedRow(Geometry? Geometry, int Srid, IReadOnlyDictionary<string, object?> Values);

/// <summary>What was read into a stream's observations.</summary>
/// <param name="Observations">The observations.</param>
/// <param name="Skipped">How many entries are not one.</param>
/// <param name="Reason">Why the first of those is not, or null.</param>
internal sealed record StreamFeedRead(IReadOnlyList<StreamIncoming> Observations, int Skipped, string? Reason);

/// <summary>
/// What an address answers, read into rows and the rows into a stream's observations — ADR-381 §5.2.
/// </summary>
/// <remarks>
/// <para>
/// <b>Lenient where the ingest door is strict.</b> Who POSTs to a stream is told of every fault and can mend it; nobody at a
/// public address is listening, so a value that does not fit its field becomes null, and an entry without a track or a place is
/// left out and counted. The count and the first reason are on the stream's page.
/// </para>
/// <para>
/// <b>The formats are the ones published</b>: JSON as it comes, GeoJSON (RFC 7946), Esri features, comma-separated values
/// (RFC 4180, and the semicolon, tab and bar that are used in its place), and RSS or Atom with GeoRSS or W3C geo positions.
/// </para>
/// </remarks>
internal static partial class StreamFeedFormat
{
    /// <summary>The most entries read from one answer.</summary>
    public const int MostRows = 20_000;

    /// <summary>How deep a nested value is looked for.</summary>
    private const int Deepest = 5;

    /// <summary>The most values an entry may have; the rest are left out.</summary>
    private const int MostValues = 300;

    private static readonly char[] Separators = [',', ';', '\t', '|'];
    private static readonly string[] ShapeNames = ["point", "pos", "line", "polygon"];
    private static readonly string[] XNames = ["longitude", "lon", "lng", "long", "x"];
    private static readonly string[] YNames = ["latitude", "lat", "y"];

    private static readonly string[] TrackNames =
        ["track_id", "trackid", "vehicle_id", "vehicleid", "device_id", "deviceid", "mmsi", "icao24", "imei", "unit_id", "station_id", "id", "guid", "code", "callsign", "title", "name"];

    [GeneratedRegex("time|date|stamp|updated|modified|created|_at$|At$|seen", RegexOptions.IgnoreCase)]
    private static partial Regex TimeName();

    [GeneratedRegex(@"^\s*\d{4}-\d{2}-\d{2}([T ]\d{2}:\d{2}.*)?$|^\s*(Mon|Tue|Wed|Thu|Fri|Sat|Sun),\s+\d{1,2}\s+\w{3}\s+\d{4}\s+\d{2}:\d{2}")]
    private static partial Regex Dated();

    // ------------------------------------------------------------------------------------------------------- rows

    /// <summary>Reads an answer into rows.</summary>
    /// <param name="body">The answer.</param>
    /// <param name="feed">The feed, whose format and path say how.</param>
    /// <param name="wkid">The reference of an Esri geometry that names none.</param>
    /// <param name="rows">The rows.</param>
    /// <returns>Why it cannot be read, or null.</returns>
    public static string? Rows(ReadOnlyMemory<byte> body, StreamFeed feed, int wkid, out List<StreamFeedRow> rows)
    {
        rows = [];
        ReadOnlyMemory<byte> text = body.Span.StartsWith("\uFEFF"u8) ? body[3..] : body;

        while (text.Length > 0 && text.Span[0] is (byte)' ' or (byte)'\t' or (byte)'\r' or (byte)'\n')
        {
            text = text[1..];
        }

        if (text.Length == 0)
        {
            return "The answer is empty.";
        }

        string format = feed.Format is null or "auto"
            ? text.Span[0] switch { (byte)'{' or (byte)'[' => "json", (byte)'<' => "rss", _ => "csv" }
            : feed.Format;

        try
        {
            return format switch
            {
                "csv" => Csv(text, rows),
                "rss" => Rss(text, rows),
                _ => Json(text, feed, format, wkid, rows),
            };
        }
        catch (JsonException bad)
        {
            return "The answer is not JSON: " + bad.Message;
        }
        catch (XmlException bad)
        {
            return text.Span.StartsWith("<!doctype html"u8) || text.Span.StartsWith("<!DOCTYPE html"u8) || text.Span.StartsWith("<html"u8)
                ? "The answer is a web page and not data." : "The answer is not RSS or Atom: " + bad.Message;
        }
    }

    private static string? Json(ReadOnlyMemory<byte> text, StreamFeed feed, string format, int wkid, List<StreamFeedRow> rows)
    {
        // Several documents one after another — a line each, as a socket or a log sends them — are a list of them.
        List<JsonElement> documents = [];
        Utf8JsonReader reader = new(text.Span, new JsonReaderOptions { AllowMultipleValues = true, CommentHandling = JsonCommentHandling.Skip, AllowTrailingCommas = true });

        while (documents.Count < MostRows && reader.Read())
        {
            documents.Add(JsonElement.ParseValue(ref reader));
        }

        string? wrong = null;

        foreach (JsonElement document in documents)
        {
            wrong = One(document, feed, format, wkid, rows, alone: documents.Count > 1) ?? wrong;
        }

        return rows.Count > 0 ? null : wrong;
    }

    private static string? One(JsonElement root, StreamFeed feed, string format, int wkid, List<StreamFeedRow> rows, bool alone)
    {
        if (feed.Path is { Length: > 0 } path)
        {
            foreach (string step in path.Split('.', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
            {
                if (root.ValueKind == JsonValueKind.Object && root.TryGetProperty(step, out JsonElement next))
                {
                    root = next;
                }
                else if (root.ValueKind == JsonValueKind.Array && int.TryParse(step, NumberStyles.None, CultureInfo.InvariantCulture, out int at) && at < root.GetArrayLength())
                {
                    root = root[at];
                }
                else
                {
                    return $"The answer has nothing at '{path}'.";
                }
            }
        }

        int srid = wkid;
        List<JsonElement> entries;

        if (root.ValueKind == JsonValueKind.Object && root.TryGetProperty("error", out JsonElement error) && error.ValueKind == JsonValueKind.Object
            && error.TryGetProperty("message", out JsonElement message) && root.EnumerateObject().Count() == 1)
        {
            return "The address answered an error: " + Cut(message.ToString(), 200);
        }

        if (root.ValueKind == JsonValueKind.Object && root.TryGetProperty("features", out JsonElement features) && features.ValueKind == JsonValueKind.Array)
        {
            entries = [.. features.EnumerateArray()];
            srid = Reference(root) ?? wkid;
        }
        else if (format is "geojson" or "features" && root.ValueKind == JsonValueKind.Object && !root.TryGetProperty("geometry", out _))
        {
            return "The answer has no 'features'.";
        }
        else if (root.ValueKind == JsonValueKind.Array)
        {
            entries = [.. root.EnumerateArray()];
        }
        else if (root.ValueKind != JsonValueKind.Object)
        {
            return "The answer is not a list.";
        }
        else if (alone || root.TryGetProperty("geometry", out _))
        {
            entries = [root];
        }
        else
        {
            entries = List(root) is { } list ? [.. list.EnumerateArray()] : [root];
        }

        foreach (JsonElement entry in entries.Take(MostRows - rows.Count))
        {
            rows.Add(Row(entry, srid));
        }

        return null;
    }

    /// <summary>The first list of entries in an answer: the nearest to the top, one of objects before one of lists.</summary>
    private static JsonElement? List(JsonElement root)
    {
        List<JsonElement> level = [root];
        JsonElement? empty = null;

        for (int depth = 0; depth < Deepest && level.Count > 0; depth++)
        {
            List<JsonElement> below = [];
            JsonElement? lists = null;

            foreach (JsonElement holder in level)
            {
                foreach (JsonProperty property in holder.EnumerateObject())
                {
                    if (property.Value.ValueKind == JsonValueKind.Object)
                    {
                        below.Add(property.Value);
                    }
                    else if (property.Value.ValueKind == JsonValueKind.Array)
                    {
                        if (property.Value.GetArrayLength() == 0)
                        {
                            empty ??= property.Value;
                        }
                        else if (property.Value[0].ValueKind == JsonValueKind.Object)
                        {
                            return property.Value;
                        }
                        else if (property.Value[0].ValueKind == JsonValueKind.Array)
                        {
                            lists ??= property.Value;
                        }
                    }
                }
            }

            if (lists is { } found)
            {
                return found;
            }

            level = below;
        }

        return empty;
    }

    private static int? Reference(JsonElement holder) =>
        holder.ValueKind == JsonValueKind.Object && holder.TryGetProperty("spatialReference", out JsonElement reference) && reference.ValueKind == JsonValueKind.Object
            && (reference.TryGetProperty("latestWkid", out JsonElement wkid) || reference.TryGetProperty("wkid", out wkid)) && wkid.ValueKind == JsonValueKind.Number
            && wkid.TryGetInt32(out int number) && number > 0 ? number : null;

    private static StreamFeedRow Row(JsonElement entry, int srid)
    {
        Dictionary<string, object?> values = new(StringComparer.OrdinalIgnoreCase);
        Geometry? geometry = null;

        if (entry.ValueKind == JsonValueKind.Object)
        {
            bool shaped = entry.TryGetProperty("geometry", out JsonElement shape) && shape.ValueKind == JsonValueKind.Object;

            if (!shaped)
            {
                // A GeoJSON point under another name is how a document store keeps one.
                foreach (JsonProperty property in entry.EnumerateObject())
                {
                    if (property.Value.ValueKind == JsonValueKind.Object && property.Value.TryGetProperty("type", out JsonElement kind) && kind.ValueKind == JsonValueKind.String
                        && property.Value.TryGetProperty("coordinates", out JsonElement at) && at.ValueKind == JsonValueKind.Array)
                    {
                        (shaped, shape) = (true, property.Value);
                        break;
                    }
                }
            }

            if (shaped)
            {
                if (shape.TryGetProperty("type", out _))
                {
                    if (GeoJsonGeometry.TryRead(shape, 0, out Geometry? read, out _))
                    {
                        (geometry, srid) = (read, 4326);
                    }
                }
                else if (ArcGisGeometryReader.TryReadForEdit(shape, srid, out Geometry? read, out int? declared, out _))
                {
                    (geometry, srid) = (read, Reference(shape) ?? declared ?? srid);
                }
            }

            string? inside = entry.TryGetProperty("attributes", out JsonElement held) && held.ValueKind == JsonValueKind.Object && shaped ? "attributes"
                : entry.TryGetProperty("properties", out held) && held.ValueKind == JsonValueKind.Object && shaped ? "properties" : null;

            if (inside is not null)
            {
                Flatten(held, string.Empty, 0, values);

                // GeoJSON keeps a feature's id beside its properties.
                if (entry.TryGetProperty("id", out JsonElement id) && id.ValueKind is JsonValueKind.String or JsonValueKind.Number)
                {
                    values.TryAdd("id", Scalar(id));
                }
            }
            else
            {
                Flatten(entry, string.Empty, 0, values, shaped ? "geometry" : null);
            }
        }
        else if (entry.ValueKind == JsonValueKind.Array)
        {
            Flatten(entry, string.Empty, 0, values);
        }

        return new StreamFeedRow(geometry is { IsEmpty: false } ? geometry : null, srid, values);
    }

    private static void Flatten(JsonElement holder, string prefix, int depth, Dictionary<string, object?> values, string? without = null)
    {
        void Put(string name, JsonElement value)
        {
            string full = prefix.Length == 0 ? name : prefix + "." + name;

            if (value.ValueKind is JsonValueKind.Object or JsonValueKind.Array)
            {
                if (depth < Deepest)
                {
                    Flatten(value, full, depth + 1, values);
                }
            }
            else if (values.Count < MostValues)
            {
                values.TryAdd(full, Scalar(value));
            }
        }

        if (holder.ValueKind == JsonValueKind.Object)
        {
            foreach (JsonProperty property in holder.EnumerateObject())
            {
                if (property.Name != without)
                {
                    Put(property.Name, property.Value);
                }
            }
        }
        else
        {
            int at = 0;

            foreach (JsonElement value in holder.EnumerateArray().Take(50))
            {
                Put((at++).ToString(CultureInfo.InvariantCulture), value);
            }
        }
    }

    private static object? Scalar(JsonElement value) => value.ValueKind switch
    {
        JsonValueKind.String => value.GetString(),
        JsonValueKind.Number => value.TryGetInt64(out long whole) ? (object)whole : value.GetDouble(),
        JsonValueKind.True => true,
        JsonValueKind.False => false,
        _ => null,
    };

    private static string? Csv(ReadOnlyMemory<byte> text, List<StreamFeedRow> rows)
    {
        string all = Encoding.UTF8.GetString(text.Span);
        int end = all.IndexOfAny(['\r', '\n']);
        string first = end < 0 ? all : all[..end];
        char by = Separators.MaxBy(c => first.Count(f => f == c));
        List<string>? names = null;

        foreach (List<string> line in Lines(all, by))
        {
            if (line.Count == 1 && line[0].Length == 0)
            {
                continue;
            }

            if (names is null)
            {
                names = [.. line.Select((n, i) => string.IsNullOrWhiteSpace(n) ? "column" + (i + 1).ToString(CultureInfo.InvariantCulture) : n.Trim())];

                if (names.Count < 2)
                {
                    return "The answer's first line does not name columns.";
                }

                continue;
            }

            if (rows.Count == MostRows)
            {
                break;
            }

            Dictionary<string, object?> values = new(StringComparer.OrdinalIgnoreCase);

            for (int i = 0; i < names.Count && i < MostValues; i++)
            {
                values.TryAdd(names[i], i < line.Count ? Typed(line[i]) : null);
            }

            rows.Add(new StreamFeedRow(null, 0, values));
        }

        return names is null ? "The answer has no lines." : null;
    }

    /// <summary>A written value as what it looks like: a number written with a leading zero stays text, because it is a code.</summary>
    private static object? Typed(string text)
    {
        string t = text.Trim();

        if (t.Length == 0)
        {
            return null;
        }

        bool coded = t.Length > 1 && t[0] == '0' && t[1] is not '.' || t[0] == '+';
        return !coded && long.TryParse(t, NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture, out long whole) ? whole
            : !coded && double.TryParse(t, NumberStyles.Float, CultureInfo.InvariantCulture, out double number) && double.IsFinite(number) ? number
            : t;
    }

    private static IEnumerable<List<string>> Lines(string all, char by)
    {
        List<string> line = [];
        StringBuilder cell = new();
        bool quoted = false;

        for (int i = 0; i < all.Length; i++)
        {
            char c = all[i];

            if (quoted)
            {
                if (c != '"')
                {
                    cell.Append(c);
                }
                else if (i + 1 < all.Length && all[i + 1] == '"')
                {
                    cell.Append('"');
                    i++;
                }
                else
                {
                    quoted = false;
                }
            }
            else if (c == '"' && cell.Length == 0)
            {
                quoted = true;
            }
            else if (c == by)
            {
                line.Add(cell.ToString());
                cell.Clear();
            }
            else if (c is '\r' or '\n')
            {
                if (c == '\r' && i + 1 < all.Length && all[i + 1] == '\n')
                {
                    i++;
                }

                line.Add(cell.ToString());
                cell.Clear();
                yield return line;
                line = [];
            }
            else
            {
                cell.Append(c);
            }
        }

        if (cell.Length > 0 || line.Count > 0)
        {
            line.Add(cell.ToString());
            yield return line;
        }
    }

    private static string? Rss(ReadOnlyMemory<byte> text, List<StreamFeedRow> rows)
    {
        using MemoryStream stream = new(text.ToArray());
        using XmlReader reader = XmlReader.Create(stream, new XmlReaderSettings { DtdProcessing = DtdProcessing.Prohibit, XmlResolver = null, MaxCharactersFromEntities = 0 });
        XDocument document = XDocument.Load(reader);
        List<XElement> items = [.. document.Descendants().Where(e => e.Name.LocalName is "item" or "entry").Take(MostRows)];

        if (items.Count == 0 && document.Root?.Name.LocalName is not ("rss" or "feed" or "RDF"))
        {
            return $"The answer is XML and not RSS or Atom; its root is '{document.Root?.Name.LocalName}'.";
        }

        foreach (XElement item in items)
        {
            Dictionary<string, object?> values = new(StringComparer.OrdinalIgnoreCase);

            foreach (XElement child in item.Elements())
            {
                string name = child.Name.LocalName;

                if (child.HasElements)
                {
                    foreach (XElement inner in child.Elements().Where(e => !e.HasElements))
                    {
                        values.TryAdd(name + "." + inner.Name.LocalName, Typed(inner.Value));
                    }
                }
                else
                {
                    values.TryAdd(name, name == "link" && child.Attribute("href") is { } href ? href.Value : Typed(child.Value));
                }
            }

            Geometry? shape = Shape(item);

            if (shape is not null)
            {
                foreach (string name in new List<string>(values.Keys).Where(n => ShapeNames.Contains(n[(n.LastIndexOf('.') + 1)..])))
                {
                    values.Remove(name);
                }
            }

            rows.Add(new StreamFeedRow(shape, 4326, values));
        }

        return null;
    }

    /// <summary>An entry's GeoRSS shape: latitude first, as GeoRSS writes it.</summary>
    private static Geometry? Shape(XElement item)
    {
        foreach (XElement e in item.Descendants())
        {
            string name = e.Name.LocalName;

            if (!ShapeNames.Contains(name) || e.HasElements)
            {
                continue;
            }

            string[] parts = e.Value.Split([' ', ',', '\t', '\r', '\n'], StringSplitOptions.RemoveEmptyEntries);
            double[] numbers = new double[parts.Length];

            if (parts.Length < 2 || parts.Length % 2 != 0
                || parts.Where((p, i) => !double.TryParse(p, NumberStyles.Float, CultureInfo.InvariantCulture, out numbers[i]) || !double.IsFinite(numbers[i])).Any())
            {
                continue;
            }

            // Written as GeoJSON and read by its reader, so the shape is closed and checked as every other is.
            string pairs = string.Join(",", Enumerable.Range(0, numbers.Length / 2)
                .Select(i => string.Create(CultureInfo.InvariantCulture, $"[{numbers[(2 * i) + 1]:R},{numbers[2 * i]:R}]")));
            string json = name switch
            {
                "line" => $$"""{"type":"LineString","coordinates":[{{pairs}}]}""",
                "polygon" => $$"""{"type":"Polygon","coordinates":[[{{pairs}}]]}""",
                _ => $$"""{"type":"Point","coordinates":{{pairs}}}""",
            };
            using JsonDocument read = JsonDocument.Parse(json);

            if (GeoJsonGeometry.TryRead(read.RootElement, 0, out Geometry? geometry, out _))
            {
                return geometry;
            }
        }

        return null;
    }

    // ----------------------------------------------------------------------------------------------- observations

    /// <summary>The names of the two values that hold a place, by what they are called; null when no two do.</summary>
    public static (string X, string Y)? Placed(IEnumerable<StreamFeedRow> rows)
    {
        HashSet<string> names = new(rows.Take(50).SelectMany(r => r.Values.Where(v => Number(v.Value) is not null).Select(v => v.Key)), StringComparer.OrdinalIgnoreCase);

        foreach (string x in XNames)
        {
            foreach (string name in names.Where(n => string.Equals(Last(n), x, StringComparison.OrdinalIgnoreCase)).OrderBy(n => n.Length))
            {
                string prefix = name[..^Last(name).Length];

                foreach (string y in YNames)
                {
                    if (names.Contains(prefix + y))
                    {
                        return (name, prefix + y);
                    }
                }
            }
        }

        return null;

        static string Last(string name) => name[(name.LastIndexOf('.') + 1)..];
    }

    /// <summary>The rows as a stream's observations.</summary>
    /// <param name="rows">The rows.</param>
    /// <param name="feed">The feed, whose map says which value is which field's.</param>
    /// <param name="definition">The stream.</param>
    /// <returns>The observations, and what was left out.</returns>
    public static StreamFeedRead Observations(IReadOnlyList<StreamFeedRow> rows, StreamFeed feed, StreamDefinition definition)
    {
        (string X, string Y)? place = feed is { XField: { } x, YField: { } y } ? (x, y) : Placed(rows);
        List<StreamIncoming> observations = [];
        int skipped = 0;
        string? reason = null;

        void Skip(string why)
        {
            skipped++;
            reason ??= why;
        }

        foreach (StreamFeedRow row in rows)
        {
            Geometry? geometry = feed.XField is null ? row.Geometry : null;
            int srid = row.Srid;

            if (geometry is null && place is { } at && Number(row.Values.GetValueOrDefault(at.X)) is { } lon && Number(row.Values.GetValueOrDefault(at.Y)) is { } lat)
            {
                srid = feed.Wkid ?? 4326;

                if (srid == 4326 && (Math.Abs(lon) > 360 || Math.Abs(lat) > 90))
                {
                    Skip("An entry's position is not a longitude and a latitude; name the reference of its x and y.");
                    continue;
                }

                geometry = new Point(lon, lat);
            }

            if (geometry is null)
            {
                Skip(place is null ? "An entry has no position: name the values that hold its longitude and latitude." : "An entry has no position.");
                continue;
            }

            if (!definition.Accepts(geometry.Kind))
            {
                Skip($"An entry's shape is a {geometry.Kind} and the stream's is {definition.GeometryType}.");
                continue;
            }

            Dictionary<string, object?> values = new(StringComparer.Ordinal);
            string? missing = null;

            foreach (StreamField field in definition.Fields)
            {
                string from = feed.Map is { } map && map.TryGetValue(field.Name, out string? named) ? named : field.Name;
                object? value = AsField(row.Values.GetValueOrDefault(from), field);
                values[field.Name] = value;

                if (value is null && (!field.Nullable || string.Equals(field.Name, definition.TrackIdField, StringComparison.OrdinalIgnoreCase)))
                {
                    missing ??= from;
                }
            }

            if (missing is not null)
            {
                Skip($"An entry has no '{missing}', which the stream needs.");
                continue;
            }

            observations.Add(new StreamIncoming(geometry, srid, values));
        }

        return new StreamFeedRead(observations, skipped, reason);
    }

    private static double? Number(object? value) => value switch
    {
        long whole => whole,
        double number => number,
        string text when double.TryParse(text, NumberStyles.Float, CultureInfo.InvariantCulture, out double number) && double.IsFinite(number) => number,
        _ => null,
    };

    /// <summary>A value as a field's type, or null when it is not one.</summary>
    internal static object? AsField(object? value, StreamField field)
    {
        if (value is null or "")
        {
            return null;
        }

        switch (field.Type)
        {
            case "esriFieldTypeInteger" or "esriFieldTypeSmallInteger":
                (double low, double high) = field.Type == "esriFieldTypeSmallInteger" ? (short.MinValue, short.MaxValue) : (int.MinValue, (double)int.MaxValue);
                return value is bool flag ? flag ? 1L : 0L : Number(value) is { } whole && whole >= low && whole <= high ? (long)Math.Round(whole) : null;
            case "esriFieldTypeDouble" or "esriFieldTypeSingle":
                return value is bool set ? set ? 1.0 : 0.0 : Number(value);
            case "esriFieldTypeDate":
                return Moment(value);
            case "esriFieldTypeGUID":
                return value is string id && Guid.TryParse(id.Trim('{', '}'), out Guid guid) ? "{" + guid.ToString("D").ToUpperInvariant() + "}" : null;
            default:
                return Cut(value switch
                {
                    bool said => said ? "true" : "false",
                    double number => number.ToString("R", CultureInfo.InvariantCulture),
                    long number => number.ToString(CultureInfo.InvariantCulture),
                    _ => ((string)value).Trim(),
                }, 256);
        }
    }

    /// <summary>A time as epoch milliseconds: seconds and milliseconds are told apart by their size.</summary>
    internal static long? Moment(object? value)
    {
        if (Number(value) is { } number)
        {
            // 1e11 seconds is the year 5138, and 1e11 milliseconds March 1973.
            double milliseconds = Math.Abs(number) < 1e11 ? number * 1000 : number;
            return Math.Abs(milliseconds) < 253_402_300_800_000 ? (long)milliseconds : null;
        }

        return value is string text && DateTimeOffset.TryParse(text, CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal | DateTimeStyles.AdjustToUniversal, out DateTimeOffset at)
            ? at.ToUnixTimeMilliseconds() : null;
    }

    private static string Cut(string text, int most) => text.Length <= most ? text : text[..most];

    // ------------------------------------------------------------------------------------------------------ schema

    /// <summary>A field a stream could have, and where its value is.</summary>
    /// <param name="Name">The field's name.</param>
    /// <param name="Type">Its type.</param>
    /// <param name="From">The value's name in the answer.</param>
    /// <param name="Sample">A value it had, as text.</param>
    internal sealed record Offered(string Name, string Type, string From, string? Sample);

    /// <summary>What a stream of these rows would be.</summary>
    internal sealed record Guess(
        IReadOnlyList<Offered> Fields, string? GeometryType, int Wkid, string? TrackIdField, string? StartTimeField, string? XField, string? YField);

    /// <summary>Guesses a stream from rows: a field for every value, the one that names a track and the one that holds the time.</summary>
    /// <param name="rows">The rows.</param>
    /// <returns>The guess.</returns>
    public static Guess Schema(IReadOnlyList<StreamFeedRow> rows)
    {
        List<StreamFeedRow> some = [.. rows.Take(200)];
        Dictionary<string, List<object>> seen = new(StringComparer.OrdinalIgnoreCase);
        List<string> order = [];

        foreach ((string name, object? value) in some.SelectMany(r => r.Values))
        {
            if (!seen.TryGetValue(name, out List<object>? values))
            {
                seen[name] = values = [];
                order.Add(name);
            }

            if (value is not null)
            {
                values.Add(value);
            }
        }

        (string X, string Y)? place = some.Exists(r => r.Geometry is not null) ? null : Placed(some);
        HashSet<string> used = new(StringComparer.OrdinalIgnoreCase) { StreamDefinition.ObjectIdField };
        List<Offered> fields = [];

        foreach (string from in order)
        {
            // The position is the observation's shape and need not be two fields more.
            if (fields.Count == StreamDefinition.MaximumFields || (place is { } p && (Same(from, p.X) || Same(from, p.Y))))
            {
                continue;
            }

            string name = Named(from);

            for (int n = 2; !used.Add(name); n++)
            {
                string end = "_" + n.ToString(CultureInfo.InvariantCulture);
                name = Cut(Named(from), 64 - end.Length) + end;
            }

            object? sample = seen[from].FirstOrDefault();
            fields.Add(new Offered(name, TypeOf(from, seen[from]), from, sample is null ? null : Cut(AsField(sample, new StreamField(name, "esriFieldTypeString", name, true)) as string ?? "", 80)));
        }

        List<Offered> names = [.. fields.Where(f => f.Type is "esriFieldTypeString" or "esriFieldTypeInteger")];
        string? track = TrackNames.Select(t => names.Find(f => Same(f.From[(f.From.LastIndexOf('.') + 1)..], t) && seen[f.From].Count == some.Count)).FirstOrDefault(f => f is not null)?.Name
            ?? names.Find(f => seen[f.From].Count == some.Count && seen[f.From].Distinct().Count() == some.Count)?.Name ?? names.FirstOrDefault()?.Name;
        Geometry? shape = some.Find(r => r.Geometry is not null)?.Geometry;

        return new Guess(
            fields,
            shape?.Kind switch
            {
                GeometryKind.Point => "esriGeometryPoint",
                GeometryKind.MultiPoint => "esriGeometryMultipoint",
                GeometryKind.LineString or GeometryKind.MultiLineString => "esriGeometryPolyline",
                GeometryKind.Polygon or GeometryKind.MultiPolygon => "esriGeometryPolygon",
                _ => place is null ? null : "esriGeometryPoint",
            },
            shape is null ? 4326 : some.Find(r => r.Geometry is not null)!.Srid, track, fields.Find(f => f.Type == "esriFieldTypeDate")?.Name, place?.X, place?.Y);

        static bool Same(string a, string b) => string.Equals(a, b, StringComparison.OrdinalIgnoreCase);
    }

    private static string Named(string from)
    {
        StringBuilder name = new();

        foreach (char c in Graticula.Host.Forms.FormLayerPlan.Latin(from))
        {
            if (char.IsAsciiLetterOrDigit(c))
            {
                name.Append(c);
            }
            else if (name.Length > 0 && name[^1] != '_')
            {
                name.Append('_');
            }
        }

        string plain = name.ToString().TrimEnd('_');
        return Cut(plain.Length == 0 ? "field" : char.IsAsciiLetter(plain[0]) ? plain : "f_" + plain, 64);
    }

    private static string TypeOf(string name, List<object> values)
    {
        if (values.Count == 0)
        {
            return "esriFieldTypeString";
        }

        if (values.TrueForAll(v => v is long or double))
        {
            // From 2000 to 2100, in seconds or milliseconds, under a name that says it is a time.
            // Under any other name, only one of the last month: a count or a code is seldom that.
            long now = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds(), month = 30L * 86_400_000;

            if (TimeName().IsMatch(name)
                ? values.TrueForAll(v => Moment(v) is >= 946_684_800_000 and < 4_102_444_800_000)
                : values.TrueForAll(v => v is long && Moment(v) is { } at && at > now - month && at < now + 86_400_000))
            {
                return "esriFieldTypeDate";
            }

            return values.TrueForAll(v => v is long whole && whole is >= int.MinValue and <= int.MaxValue) ? "esriFieldTypeInteger"
                : values.TrueForAll(v => v is long) ? "esriFieldTypeString" : "esriFieldTypeDouble";
        }

        return values.TrueForAll(v => v is string text && Dated().IsMatch(text) && Moment(text) is not null) ? "esriFieldTypeDate" : "esriFieldTypeString";
    }
}
