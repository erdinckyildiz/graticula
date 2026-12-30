using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using System.Xml.Linq;
using Graticula.Platform.Identity;

namespace Graticula.Host;

/// <summary>
/// A site's feeds — ADR-386 §5.6: DCAT-US 1.1, DCAT-AP 2 and RSS 2.0 over the items of its catalog, with what the site's
/// owner wrote in the document's <c>feeds</c> in place of what is read here.
/// </summary>
internal static partial class SiteFeeds
{
    /// <summary>A layer of a dataset: what a feed offers its rows by.</summary>
    /// <param name="Name">Its name.</param>
    /// <param name="Url">Its address.</param>
    internal sealed record Layer(string Name, string Url);

    /// <summary>One item of the catalog.</summary>
    /// <param name="Item">The item, as a portal search writes it.</param>
    /// <param name="Landing">Its page on the site.</param>
    /// <param name="Layers">Its layers that answer a query, or none.</param>
    /// <param name="Download">Where its file is, or null.</param>
    internal sealed record Entry(JsonObject Item, string Landing, IReadOnlyList<Layer> Layers, string? Download);

    /// <summary>The site.</summary>
    /// <param name="Title">Its title.</param>
    /// <param name="Address">Its address.</param>
    /// <param name="Summary">Its summary.</param>
    /// <param name="Publisher">The organisation's name.</param>
    internal sealed record Site(string Title, string Address, string Summary, string Publisher);

    /// <summary>The word for what everybody may read, which an item's access and DCAT's accessLevel both use.</summary>
    private static readonly string Open = SharingScope.Public.ToString().ToLowerInvariant();

    [GeneratedRegex(@"\{\{\s*(?<path>[^}|]*?)\s*(?:\|\|\s*(?<other>[^}]*?)\s*)?\}\}")]
    private static partial Regex Placeholder();

    [GeneratedRegex("<[^>]*>")]
    private static partial Regex Tag();

    /// <summary>What an owner may not write over: which dataset it is, and what this server knows of its files.</summary>
    private static readonly HashSet<string> Fixed = new(StringComparer.Ordinal) { "@type", "@id", "identifier", "distribution", "landingPage", "dcat:distribution", "dcat:landingPage", "dct:identifier" };

    private static string Text(JsonObject item, string key) => item[key] is JsonValue value ? value.TryGetValue(out string? text) ? text : value.ToString() : string.Empty;

    /// <summary>HTML as words, for a feed that has no use for tags.</summary>
    internal static string Plain(string html) => System.Net.WebUtility.HtmlDecode(Tag().Replace(html, " ")).Trim() is { } words ? string.Join(' ', words.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries)) : string.Empty;

    private static string Date(JsonObject item, string key, string format = "yyyy-MM-dd'T'HH:mm:ss.fff'Z'") =>
        item[key] is JsonValue value && value.TryGetValue(out long milliseconds) && milliseconds > 0
            ? DateTimeOffset.FromUnixTimeMilliseconds(milliseconds).UtcDateTime.ToString(format, CultureInfo.InvariantCulture)
            : string.Empty;

    /// <summary>One value a template names, or null for one that is not known here.</summary>
    private static JsonNode? Value(string path, Entry entry, Site site)
    {
        string[] parts = path.Split(':');
        string name = parts[0].Trim();
        name = name.StartsWith("default.", StringComparison.Ordinal) ? name[8..] : name.StartsWith("item.", StringComparison.Ordinal) ? name[5..] : name;
        string turn = parts.Length > 1 ? parts[1] : string.Empty;

        if (name is "created" or "modified")
        {
            string date = turn == "toUTC" ? Date(entry.Item, name, "r") : Date(entry.Item, name);
            return date.Length > 0 ? date : null;
        }

        string words = name switch
        {
            "name" or "title" => Text(entry.Item, "title"),
            "description" => Plain(Text(entry.Item, "description")) is { Length: > 0 } long_ ? long_ : Text(entry.Item, "snippet"),
            "snippet" or "searchDescription" => Text(entry.Item, "snippet"),
            "owner" => Text(entry.Item, "owner"),
            "source" or "source.source" or "orgName" => Text(entry.Item, "accessInformation") is { Length: > 0 } credit ? credit : site.Publisher,
            "id" or "itemId" => Text(entry.Item, "id"),
            "type" => Text(entry.Item, "type"),
            "licenseInfo" or "license" => Plain(Text(entry.Item, "licenseInfo")),
            "culture" => Text(entry.Item, "culture"),
            "url" => Text(entry.Item, "url"),
            "siteUrl" => site.Address,
            "landingPage" => entry.Landing,
            _ => string.Empty,
        };

        if (words.Length > 0)
        {
            return words;
        }

        return name switch
        {
            "tags" or "categories" when entry.Item[name] is JsonArray { Count: > 0 } many => many.DeepClone(),
            "extent" when Extent(entry.Item) is { } extent => extent,
            _ => null,
        };
    }

    /// <summary>What a template makes of an item: its placeholders filled, and a part whose placeholder says nothing left out.</summary>
    internal static JsonNode? Fill(JsonNode? template, Entry entry, Site site)
    {
        switch (template)
        {
            case JsonObject many:
                JsonObject made = [];
                foreach ((string key, JsonNode? value) in many)
                {
                    if (Fill(value, entry, site) is { } filled)
                    {
                        made[key] = filled;
                    }
                }

                return made.Count > 0 ? made : null;
            case JsonArray list:
                return new JsonArray([.. list.Select(value => Fill(value, entry, site)).OfType<JsonNode>()]);
            case JsonValue value when value.TryGetValue(out string? text):
                if (Placeholder().Match(text) is { Success: true } whole && whole.Length == text.Trim().Length)
                {
                    return Value(whole.Groups["path"].Value, entry, site) ?? (whole.Groups["other"] is { Success: true, Length: > 0 } other ? other.Value : null);
                }

                bool empty = false;
                string said = Placeholder().Replace(text, found =>
                {
                    string got = Value(found.Groups["path"].Value, entry, site) is { } node ? node is JsonArray words ? string.Join(", ", words) : node.ToString() : found.Groups["other"].Value;
                    empty |= got.Length == 0;
                    return got;
                });
                return empty || said.Length == 0 ? null : said;
            default:
                return template?.DeepClone();
        }
    }

    /// <summary>An item's box as <c>west,south,east,north</c>, or null.</summary>
    private static string? Extent(JsonObject item)
    {
        if (item["extent"] is not JsonArray { Count: 2 } corners || corners[0] is not JsonArray { Count: 2 } low || corners[1] is not JsonArray { Count: 2 } high)
        {
            return null;
        }

        string[] four = [.. new[] { low[0], low[1], high[0], high[1] }.Select(node => node is JsonValue value && value.TryGetValue(out double number) ? number.ToString("0.######", CultureInfo.InvariantCulture) : string.Empty)];
        return four.Any(part => part.Length == 0) ? null : string.Join(',', four);
    }

    private static void Over(JsonObject made, JsonNode? template, Entry entry, Site site)
    {
        if (template is not JsonObject own)
        {
            return;
        }

        foreach ((string key, JsonNode? value) in own)
        {
            if (!Fixed.Contains(key) && Fill(value, entry, site) is { } filled)
            {
                made[key] = filled;
            }
        }
    }

    private static JsonArray Words(JsonObject item, string key) => item[key] is JsonArray many ? (JsonArray)many.DeepClone() : [];

    private static IEnumerable<(string Title, string Media, string Format, string Url, bool File)> Ways(Entry entry)
    {
        yield return ("Web page", "text/html", "HTML", entry.Landing, false);

        if (entry.Layers.Count > 0 || Text(entry.Item, "url").Contains("/rest/services/", StringComparison.OrdinalIgnoreCase))
        {
            yield return ("ArcGIS GeoService", "application/json", "ArcGIS GeoServices REST API", Text(entry.Item, "url"), false);
        }

        foreach (Layer layer in entry.Layers)
        {
            string name = entry.Layers.Count > 1 ? $"GeoJSON: {layer.Name}" : "GeoJSON";
            yield return (name, "application/vnd.geo+json", "GeoJSON", $"{layer.Url}/query?where=1%3D1&outFields=*&f=geojson", true);
        }

        if (entry.Download is { } file)
        {
            yield return (Text(entry.Item, "type"), "application/octet-stream", Text(entry.Item, "type"), file, true);
        }
    }

    /// <summary>The catalog as Project Open Data's metadata schema 1.1 writes one (resources.data.gov).</summary>
    internal static JsonObject DcatUs(Site site, IEnumerable<Entry> entries, JsonNode? template)
    {
        JsonArray sets = [];

        foreach (Entry entry in entries)
        {
            JsonObject made = new()
            {
                ["@type"] = "dcat:Dataset",
                ["identifier"] = entry.Landing,
                ["landingPage"] = entry.Landing,
                ["title"] = Text(entry.Item, "title"),
                ["description"] = Plain(Text(entry.Item, "description")) is { Length: > 0 } words ? words : Text(entry.Item, "snippet") is { Length: > 0 } line ? line : Text(entry.Item, "title"),
                ["keyword"] = Words(entry.Item, "tags"),
                ["issued"] = Date(entry.Item, "created"),
                ["modified"] = Date(entry.Item, "modified"),
                ["publisher"] = new JsonObject { ["@type"] = "org:Organization", ["name"] = site.Publisher },
                ["contactPoint"] = new JsonObject { ["@type"] = "vcard:Contact", ["fn"] = Text(entry.Item, "owner") },
                // The schema's own two words: a harvester is anonymous and reads what is public; a member may read more.
                ["accessLevel"] = Text(entry.Item, "access") == Open ? Open : "non-public",
            };

            if (Extent(entry.Item) is { } spatial)
            {
                made["spatial"] = spatial;
            }

            Over(made, template, entry, site);
            made["distribution"] = new JsonArray([.. Ways(entry).Select(way => (JsonNode)new JsonObject
            {
                ["@type"] = "dcat:Distribution", ["title"] = way.Title, ["format"] = way.Format, ["mediaType"] = way.Media, [way.File ? "downloadURL" : "accessURL"] = way.Url,
            })]);
            sets.Add((JsonNode)made);
        }

        return new JsonObject
        {
            ["@context"] = "https://project-open-data.cio.gov/v1.1/schema/catalog.jsonld",
            ["@type"] = "dcat:Catalog",
            ["conformsTo"] = "https://project-open-data.cio.gov/v1.1/schema",
            ["describedBy"] = "https://project-open-data.cio.gov/v1.1/schema/catalog.json",
            ["dataset"] = sets,
        };
    }

    /// <summary>The catalog in the DCAT application profile for European data portals, 2.x, as JSON-LD.</summary>
    internal static JsonObject DcatAp(Site site, IEnumerable<Entry> entries, JsonNode? template)
    {
        static JsonObject Is(string address) => new() { ["@id"] = address };
        static JsonObject When(string date) => new() { ["@type"] = "xsd:dateTime", ["@value"] = date };
        JsonArray sets = [];

        foreach (Entry entry in entries)
        {
            JsonObject made = new()
            {
                ["@id"] = entry.Landing,
                ["@type"] = "dcat:Dataset",
                ["dct:identifier"] = Text(entry.Item, "id"),
                ["dct:title"] = Text(entry.Item, "title"),
                ["dct:description"] = Plain(Text(entry.Item, "description")) is { Length: > 0 } words ? words : Text(entry.Item, "snippet") is { Length: > 0 } line ? line : Text(entry.Item, "title"),
                ["dcat:keyword"] = Words(entry.Item, "tags"),
                ["dct:issued"] = When(Date(entry.Item, "created")),
                ["dct:modified"] = When(Date(entry.Item, "modified")),
                ["dct:publisher"] = new JsonObject { ["@type"] = "foaf:Agent", ["foaf:name"] = site.Publisher },
                ["dcat:contactPoint"] = new JsonObject { ["@type"] = "vcard:Contact", ["vcard:fn"] = Text(entry.Item, "owner") },
                ["dcat:landingPage"] = Is(entry.Landing),
            };
            Over(made, template, entry, site);
            made["dcat:distribution"] = new JsonArray([.. Ways(entry).Select(way =>
            {
                JsonObject one = new() { ["@type"] = "dcat:Distribution", ["dct:title"] = way.Title, ["dcat:accessURL"] = Is(way.Url) };
                if (way.File)
                {
                    one["dcat:downloadURL"] = Is(way.Url);
                }

                return (JsonNode)one;
            })]);
            sets.Add((JsonNode)made);
        }

        return new JsonObject
        {
            ["@context"] = new JsonObject
            {
                ["dcat"] = "http://www.w3.org/ns/dcat#", ["dct"] = "http://purl.org/dc/terms/", ["foaf"] = "http://xmlns.com/foaf/0.1/",
                ["vcard"] = "http://www.w3.org/2006/vcard/ns#", ["xsd"] = "http://www.w3.org/2001/XMLSchema#",
            },
            ["@id"] = site.Address,
            ["@type"] = "dcat:Catalog",
            ["dct:title"] = site.Title,
            ["dct:description"] = site.Summary.Length > 0 ? site.Summary : site.Title,
            ["dct:publisher"] = new JsonObject { ["@type"] = "foaf:Agent", ["foaf:name"] = site.Publisher },
            ["foaf:homepage"] = Is(site.Address),
            ["dcat:dataset"] = sets,
        };
    }

    /// <summary>The catalog's newest hundred, as RSS 2.0.</summary>
    internal static string Rss(Site site, IEnumerable<Entry> entries)
    {
        // XML 1.0 has no way to write most control characters, and a title may hold one.
        static string Clean(string text) => new([.. text.Where(c => c is '\t' or '\n' or '\r' || !char.IsControl(c))]);
        XElement channel = new("channel", new XElement("title", Clean(site.Title)), new XElement("link", site.Address), new XElement("description", Clean(site.Summary.Length > 0 ? site.Summary : site.Title)));

        foreach (Entry entry in entries.OrderByDescending(one => one.Item["created"] is JsonValue at && at.TryGetValue(out long when) ? when : 0).Take(100))
        {
            channel.Add(new XElement(
                "item",
                new XElement("title", Clean(Text(entry.Item, "title"))),
                new XElement("link", entry.Landing),
                new XElement("guid", new XAttribute("isPermaLink", "false"), Text(entry.Item, "id")),
                new XElement("description", Clean(Text(entry.Item, "snippet"))),
                new XElement("pubDate", Date(entry.Item, "created", "r")),
                Words(entry.Item, "tags").Select(tag => new XElement("category", Clean(tag?.ToString() ?? string.Empty)))));
        }

        return new XDeclaration("1.0", "utf-8", null) + "\n" + new XElement("rss", new XAttribute("version", "2.0"), channel).ToString(SaveOptions.None);
    }

    /// <summary>The site document's templates, or null for one that has none or that cannot be read.</summary>
    internal static JsonObject? Read(byte[] content)
    {
        try
        {
            return JsonNode.Parse(content) as JsonObject;
        }
        catch (JsonException)
        {
            return null;
        }
    }

    [GeneratedRegex("^[A-Za-z0-9_-]{1,64}$")]
    private static partial Regex Id();

    /// <summary>The groups whose items are the site's: of its newer catalog, else of its older one, as site-core.js reads them.</summary>
    internal static IReadOnlyList<string> Groups(JsonObject site)
    {
        static IEnumerable<string> Words(JsonNode? node) => node switch
        {
            JsonArray many => many.SelectMany(Words),
            JsonObject pick => Words(pick["any"]).Concat(Words(pick["all"])).Concat(Words(pick["id"])),
            JsonValue value when value.TryGetValue(out string? text) => [text],
            _ => [],
        };

        static JsonNode? In(JsonNode? node, string key) => node is JsonObject held ? held[key] : null;

        List<string> found = [];
        foreach (JsonNode? filter in In(In(In(site["catalogV2"], "scopes"), "item"), "filters") as JsonArray ?? [])
        {
            foreach (JsonNode? predicate in In(filter, "predicates") as JsonArray ?? [])
            {
                found.AddRange(Words(In(predicate, "group")));
            }
        }

        if (found.Count == 0)
        {
            found.AddRange(Words(In(site["catalog"], "groups")));
        }

        return [.. found.Where(id => Id().IsMatch(id)).Distinct(StringComparer.Ordinal).Take(100)];
    }
}
