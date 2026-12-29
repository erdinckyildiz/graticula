using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace Graticula.Platform.Catalog.Knowledge;

/// <summary>A property of an entity or a relationship.</summary>
/// <param name="Name">Its name in a question. It does not change once there are values under it.</param>
/// <param name="Label">What people read.</param>
/// <param name="Type">One of <see cref="KnowledgeModel.PropertyTypes"/>.</param>
/// <param name="Required">Whether each must have it.</param>
/// <param name="Options">The choices, for a choice.</param>
public sealed record KnowledgeProperty(string Name, string Label, string Type, bool Required, IReadOnlyList<string> Options);

/// <summary>A type of entity.</summary>
/// <param name="Name">Its name in a question.</param>
/// <param name="Label">What people read.</param>
/// <param name="Title">The property an entity is called by, or null.</param>
/// <param name="Key">The property no two of them have the same of, or null.</param>
/// <param name="Properties">Its properties.</param>
public sealed record KnowledgeEntityType(string Name, string Label, string? Title, string? Key, IReadOnlyList<KnowledgeProperty> Properties);

/// <summary>A type of relationship.</summary>
/// <param name="Name">Its name in a question.</param>
/// <param name="Label">What people read.</param>
/// <param name="From">The types it may begin at; none is any.</param>
/// <param name="To">The types it may end at; none is any.</param>
/// <param name="Properties">Its properties.</param>
public sealed record KnowledgeRelationType(string Name, string Label, IReadOnlyList<string> From, IReadOnlyList<string> To, IReadOnlyList<KnowledgeProperty> Properties);

/// <summary>What a <c>Knowledge Graph</c> item says its entities and relationships are — ADR-388 §5.1.</summary>
/// <param name="Entities">The types of entity.</param>
/// <param name="Relations">The types of relationship.</param>
public sealed record KnowledgeModel(IReadOnlyList<KnowledgeEntityType> Entities, IReadOnlyList<KnowledgeRelationType> Relations)
{
    /// <summary>The types a property may have.</summary>
    public static readonly IReadOnlyList<string> PropertyTypes = ["text", "long", "integer", "number", "date", "datetime", "yesno", "choice", "link", "place"];

    private const int MostTypes = 200;
    private const int MostProperties = 200;
    private const int LongestName = 100;
    private const int LongestText = 1000;
    private const int LongestLong = 100000;
    private const int LongestPlace = 200000;

    /// <summary>A type of entity by its name.</summary>
    /// <param name="name">The name.</param>
    /// <returns>It, or null.</returns>
    public KnowledgeEntityType? Entity(string? name) => Entities.FirstOrDefault(t => t.Name == name);

    /// <summary>A type of relationship by its name.</summary>
    /// <param name="name">The name.</param>
    /// <returns>It, or null.</returns>
    public KnowledgeRelationType? Relation(string? name) => Relations.FirstOrDefault(t => t.Name == name);

    /// <summary>
    /// What a question names that the graph has not: it is answered with nothing, which reads as though there were none.
    /// </summary>
    /// <param name="query">The question.</param>
    /// <returns>A sentence for each.</returns>
    public IReadOnlyList<string> Unknown(CypherQuery query)
    {
        ArgumentNullException.ThrowIfNull(query);
        HashSet<string> types = [.. Entities.Select(e => e.Name), .. Relations.Select(r => r.Name)];
        HashSet<string> properties = [.. Entities.SelectMany(e => e.Properties).Concat(Relations.SelectMany(r => r.Properties)).Select(p => p.Name)];
        return [.. query.Types.Where(t => !types.Contains(t)).Select(t => $"The graph has no type “{t}”."),
            .. query.Properties.Where(p => !properties.Contains(p)).Select(p => $"Nothing in the graph has a property “{p}”.")];
    }

    /// <summary>Reads an item's content.</summary>
    /// <param name="text">The content. Empty is a graph with no types yet.</param>
    /// <returns>The model, or why it is not one.</returns>
    public static (KnowledgeModel? Model, string? Why) Read(string text)
    {
        if (string.IsNullOrWhiteSpace(text))
        {
            return (new KnowledgeModel([], []), null);
        }

        try
        {
            if (JsonNode.Parse(text) is not JsonObject root)
            {
                return (null, "It is not a JSON object.");
            }

            List<KnowledgeEntityType> entities = [.. List(root, "entityTypes").Select(Entity)];
            List<KnowledgeRelationType> relations = [.. List(root, "relationshipTypes").Select(Relation)];

            if (entities.Count > MostTypes || relations.Count > MostTypes)
            {
                return (null, $"A graph has at most {MostTypes} types of entity and {MostTypes} of relationship.");
            }

            if (entities.Select(e => e.Name).Concat(relations.Select(r => r.Name)).GroupBy(n => n, StringComparer.OrdinalIgnoreCase).FirstOrDefault(g => g.Count() > 1) is { } twice)
            {
                return (null, $"Two types are called “{twice.Key}”.");
            }

            foreach (KnowledgeRelationType relation in relations)
            {
                if (relation.From.Concat(relation.To).FirstOrDefault(n => entities.All(e => e.Name != n)) is { } unknown)
                {
                    return (null, $"“{relation.Label}” is between entities of “{unknown}”, and there is no such type.");
                }
            }

            return (new KnowledgeModel(entities, relations), null);
        }
        catch (Exception wrong) when (wrong is JsonException or InvalidOperationException or FormatException)
        {
            return (null, wrong is FormatException ? wrong.Message : "It is not JSON.");
        }
    }

    private static IEnumerable<JsonObject> List(JsonObject of, string name) => of[name] switch
    {
        null => [],
        JsonArray list => list.Select(x => x as JsonObject ?? throw new FormatException($"{name} has something that is not an object.")),
        _ => throw new FormatException($"{name} is a list."),
    };

    private static string? Text(JsonObject of, string name) => of[name] is JsonValue v && v.TryGetValue(out string? s) && s.Trim().Length > 0 ? s.Trim() : null;

    private static string Called(JsonObject of, string what)
    {
        string name = Text(of, "name") ?? throw new FormatException($"{what} has no name.");
        return name.Length <= LongestName && name.All(c => char.IsLetterOrDigit(c) || c is '_' or ' ' or '-') && char.IsLetter(name[0]) ? name
            : throw new FormatException($"“{name}”: a name begins with a letter, has letters, digits, spaces, hyphens and underscores, and at most {LongestName} characters.");
    }

    private static List<string> Names(JsonObject of, string name) => of[name] is JsonArray list ? [.. list.Select(x => x?.GetValue<string>() ?? string.Empty).Where(x => x.Length > 0).Distinct()] : [];

    private static List<KnowledgeProperty> Properties(JsonObject of, string label)
    {
        List<KnowledgeProperty> all = [];

        foreach (JsonObject p in List(of, "properties"))
        {
            string name = Called(p, $"A property of “{label}”"), type = Text(p, "type") ?? "text";

            if (!PropertyTypes.Contains(type))
            {
                throw new FormatException($"“{name}” is of the type “{type}”. A property is one of {string.Join(", ", PropertyTypes)}.");
            }

            if (all.Any(x => x.Name.Equals(name, StringComparison.OrdinalIgnoreCase)))
            {
                throw new FormatException($"Two properties of “{label}” are called “{name}”.");
            }

            all.Add(new KnowledgeProperty(name, Text(p, "label") ?? name, type, p["required"] is JsonValue r && r.TryGetValue(out bool yes) && yes, Names(p, "options")));
        }

        return all.Count <= MostProperties ? all : throw new FormatException($"“{label}” has more than {MostProperties} properties.");
    }

    private static KnowledgeEntityType Entity(JsonObject of)
    {
        string name = Called(of, "A type of entity"), label = Text(of, "label") ?? name;
        List<KnowledgeProperty> properties = Properties(of, label);
        string? title = Text(of, "title"), key = Text(of, "key");

        foreach (string? one in new[] { title, key })
        {
            if (one is not null && properties.All(p => p.Name != one))
            {
                throw new FormatException($"“{label}” has no property “{one}”.");
            }
        }

        return key is not null && properties.First(p => p.Name == key).Type is "place" or "long" or "yesno"
            ? throw new FormatException($"“{key}” of “{label}” cannot tell its entities apart: choose a property with a short value.")
            : new KnowledgeEntityType(name, label, title, key, properties);
    }

    private static KnowledgeRelationType Relation(JsonObject of)
    {
        string name = Called(of, "A type of relationship"), label = Text(of, "label") ?? name;
        return new KnowledgeRelationType(name, label, Names(of, "from"), Names(of, "to"), Properties(of, label));
    }

    // ------------------------------------------------------------------ values

    /// <summary>The values somebody gave, as they are kept: each of its property's type, and a place with its box.</summary>
    /// <param name="properties">The type's properties.</param>
    /// <param name="given">What was given; a null takes a value away.</param>
    /// <param name="was">What there was, for a change.</param>
    /// <returns>All the values then.</returns>
    /// <exception cref="CypherException">A value is not of its type, is missing, or is of no property.</exception>
    public static JsonObject Values(IReadOnlyList<KnowledgeProperty> properties, JsonObject? given, JsonObject? was = null)
    {
        ArgumentNullException.ThrowIfNull(properties);
        JsonObject all = was?.DeepClone() as JsonObject ?? [];

        foreach ((string name, JsonNode? value) in given ?? [])
        {
            KnowledgeProperty property = properties.FirstOrDefault(p => p.Name == name) ?? throw new CypherException($"There is no property “{name}”.");
            all.Remove(name);

            if (value is not null && Value(property, value) is { } kept)
            {
                all[name] = kept;
            }
        }

        return properties.FirstOrDefault(p => p.Required && all[p.Name] is null) is { } missing ? throw new CypherException($"“{missing.Label}” has to be filled in.") : all;
    }

    private static JsonNode? Value(KnowledgeProperty property, JsonNode value)
    {
        string text = value is JsonValue v && v.TryGetValue(out string? s) ? s.Trim() : value is JsonValue ? value.ToJsonString() : string.Empty;

        if (property.Type != "place" && value is not JsonValue)
        {
            throw Wrong(property, "is one value");
        }

        if (property.Type != "place" && text.Length == 0)
        {
            return null;
        }

        switch (property.Type)
        {
            case "integer":
                return decimal.TryParse(text, NumberStyles.Float, CultureInfo.InvariantCulture, out decimal whole) && whole == decimal.Truncate(whole) && Math.Abs(whole) <= 9007199254740991m
                    ? JsonValue.Create(decimal.Truncate(whole)) : throw Wrong(property, "is a whole number");
            case "number":
                return decimal.TryParse(text, NumberStyles.Float, CultureInfo.InvariantCulture, out decimal number) ? JsonValue.Create(number) : throw Wrong(property, "is a number");
            case "yesno":
                return text.ToUpperInvariant() switch { "TRUE" or "YES" or "1" => JsonValue.Create(true), "FALSE" or "NO" or "0" => JsonValue.Create(false), _ => throw Wrong(property, "is yes or no") };
            case "date":
                return DateOnly.TryParseExact(text.Length > 10 ? text[..10] : text, "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out DateOnly day)
                    ? JsonValue.Create(day.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture)) : throw Wrong(property, "is a day, such as 2026-12-29");
            case "datetime":
                return DateTimeOffset.TryParse(text, CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal, out DateTimeOffset at) && text.Length >= 10
                    ? JsonValue.Create(at.ToUniversalTime().ToString("yyyy-MM-dd'T'HH:mm:ss'Z'", CultureInfo.InvariantCulture)) : throw Wrong(property, "is a day and a time, such as 2026-12-29T14:30:00Z");
            case "choice":
                return property.Options.Count == 0 || property.Options.Contains(text) ? JsonValue.Create(text) : throw Wrong(property, $"is one of {string.Join(", ", property.Options.Take(20))}");
            case "link":
                return Uri.TryCreate(text, UriKind.Absolute, out Uri? link) && link.Scheme is "http" or "https" && text.Length <= 2000 ? JsonValue.Create(text) : throw Wrong(property, "is an address that begins with http or https");
            case "place":
                return Place(property, value);
            default:
                return text.Length <= (property.Type == "long" ? LongestLong : LongestText) ? JsonValue.Create(text) : throw Wrong(property, $"has at most {(property.Type == "long" ? LongestLong : LongestText).ToString("N0", CultureInfo.InvariantCulture)} characters");
        }
    }

    private static CypherException Wrong(KnowledgeProperty property, string what) => new($"“{property.Label}” {what}.");

    /// <summary>A GeoJSON geometry in longitude and latitude, with the box a question looks into (RFC 7946 §5).</summary>
    private static JsonObject Place(KnowledgeProperty property, JsonNode value)
    {
        CypherException Not() => Wrong(property, "is a GeoJSON point, line or area in longitude and latitude");

        if (value is JsonValue v && v.TryGetValue(out string? text))
        {
            try
            {
                value = JsonNode.Parse(text) ?? throw Not();
            }
            catch (JsonException)
            {
                throw Not();
            }
        }

        if (value is not JsonObject place || place["type"] is not JsonValue t || !t.TryGetValue(out string? type)
            || type is not ("Point" or "MultiPoint" or "LineString" or "MultiLineString" or "Polygon" or "MultiPolygon") || place["coordinates"] is not JsonArray coordinates)
        {
            throw Not();
        }

        double west = double.MaxValue, south = double.MaxValue, east = double.MinValue, north = double.MinValue;

        void Walk(JsonArray list, int deep)
        {
            if (deep > 0)
            {
                if (list.Count == 0)
                {
                    throw Not();
                }

                foreach (JsonNode? one in list)
                {
                    Walk(one as JsonArray ?? throw Not(), deep - 1);
                }

                return;
            }

            if (list.Count < 2 || list[0] is not JsonValue a || list[1] is not JsonValue b || !a.TryGetValue(out double x) || !b.TryGetValue(out double y) || Math.Abs(x) > 180 || Math.Abs(y) > 90)
            {
                throw Not();
            }

            (west, south, east, north) = (Math.Min(west, x), Math.Min(south, y), Math.Max(east, x), Math.Max(north, y));
        }

        try
        {
            Walk(coordinates, type switch { "Point" => 0, "MultiPoint" or "LineString" => 1, "MultiLineString" or "Polygon" => 2, _ => 3 });
        }
        catch (Exception unread) when (unread is InvalidOperationException or FormatException)
        {
            throw Not();
        }

        JsonObject kept = new() { ["type"] = type, ["coordinates"] = coordinates.DeepClone(), ["bbox"] = new JsonArray(west, south, east, north) };
        return Encoding.UTF8.GetByteCount(kept.ToJsonString()) <= LongestPlace ? kept : throw Wrong(property, "has too many points");
    }

    /// <summary>The value an entity is found again by, or null when its type has no key or it has no value.</summary>
    /// <param name="type">Its type.</param>
    /// <param name="values">Its values.</param>
    /// <returns>It.</returns>
    public static string? Key(KnowledgeEntityType type, JsonObject values)
    {
        ArgumentNullException.ThrowIfNull(type);
        ArgumentNullException.ThrowIfNull(values);
        return type.Key is { } key && values[key] is JsonValue v ? v.TryGetValue(out string? s) ? s : v.ToJsonString() : null;
    }

    /// <summary>The words an entity is searched by.</summary>
    /// <param name="values">Its values.</param>
    /// <returns>Them, one after another.</returns>
    public static string Words(JsonObject values)
    {
        ArgumentNullException.ThrowIfNull(values);
        string all = string.Join(' ', values.Select(p => p.Value).OfType<JsonValue>().Select(v => v.TryGetValue(out string? s) ? s : v.ToJsonString()));
        return all.Length > 200000 ? all[..200000] : all;
    }
}
