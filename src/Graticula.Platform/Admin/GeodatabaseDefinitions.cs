using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Xml;
using System.Xml.Linq;

namespace Graticula.Platform.Admin;

/// <summary>One field as a geodatabase's own catalogue describes it.</summary>
/// <param name="Name">Its column.</param>
/// <param name="Alias">Its label, or null.</param>
/// <param name="Domain">Its domain's name, or null.</param>
public readonly record struct GeodatabaseField(string Name, string? Alias, string? Domain);

/// <summary>
/// The definitions a geodatabase keeps in its <c>GDB_Items</c> table, read from their XML: domains, and each table's fields,
/// subtypes and field groups — ADR-065, ADR-312, ADR-389.
/// </summary>
/// <remarks>
/// <b>One reader for a file and for a database.</b> A file geodatabase's items are listed by GDAL in the import reader's own
/// process, which compiles this file too, and an enterprise geodatabase's by its SQL database; the documents are the same,
/// in the geodatabase XML schema Esri publishes.
/// </remarks>
public sealed record GeodatabaseDefinitions
{
    private static readonly XNamespace Xsi = "http://www.w3.org/2001/XMLSchema-instance";

    private readonly Dictionary<string, XElement> _domains = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, XElement> _tables = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, string> _contingentValues = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>What went wrong reading the catalogue, when something did.</summary>
    public string? Unread { get; init; }

    /// <summary>Takes one item's definition in, or leaves out one that cannot be read or is of no use here.</summary>
    /// <param name="definition">The item's <c>Definition</c>, an XML document.</param>
    /// <param name="contingentValues">The item's contingent values as hexadecimal, or null.</param>
    public void Add(string definition, string? contingentValues = null)
    {
        XElement root;

        try
        {
            using System.IO.StringReader text = new(definition);
            using XmlReader reader = XmlReader.Create(text, new XmlReaderSettings { DtdProcessing = DtdProcessing.Prohibit });
            root = XDocument.Load(reader).Root!;
        }
        catch (XmlException)
        {
            // One unreadable item costs that item, not the catalogue.
            return;
        }

        switch (root.Name.LocalName)
        {
            case "GPCodedValueDomain2" or "GPRangeDomain2":
                if (Text(root, "DomainName") is { Length: > 0 } domain)
                {
                    _domains[domain] = root;
                }

                break;

            case "DEFeatureClassInfo" or "DETableInfo":
                if (Text(root, "Name") is { Length: > 0 } table)
                {
                    _tables[table] = root;

                    if (contingentValues is { Length: > 0 })
                    {
                        _contingentValues[table] = contingentValues;
                    }
                }

                break;

            default:
                break;
        }
    }

    /// <summary>The names of the tables these definitions describe.</summary>
    public IReadOnlyCollection<string> Tables => _tables.Keys;

    /// <summary>A table's fields with their labels and domains.</summary>
    /// <param name="table">The table's name, as its definition names it.</param>
    /// <returns>The fields, or none.</returns>
    public IReadOnlyList<GeodatabaseField> Fields(string table) =>
        _tables.TryGetValue(table, out XElement? root) && Child(root, "GPFieldInfoExs") is { } declared
            ? [.. declared.Elements().Where(e => e.Name.LocalName == "GPFieldInfoEx")
                .Where(e => Text(e, "Name") is { Length: > 0 })
                .Select(e => new GeodatabaseField(
                    Text(e, "Name")!,
                    Text(e, "AliasName") is { Length: > 0 } alias ? alias : null,
                    Text(e, "DomainName") is { Length: > 0 } domain ? domain : null))]
            : [];

    /// <summary>
    /// A domain as the ArcGIS REST API's domain object, or null when the catalogue has no such domain.
    /// </summary>
    /// <param name="name">The domain's name, as a field names it.</param>
    /// <returns>The object, ready to be written as JSON.</returns>
    public Dictionary<string, object?>? Domain(string? name)
    {
        if (string.IsNullOrWhiteSpace(name) || !_domains.TryGetValue(name, out XElement? root))
        {
            return null;
        }

        string domainName = Text(root, "DomainName") ?? name;

        if (root.Name.LocalName == "GPRangeDomain2")
        {
            return Value(Child(root, "MinValue")) is { } min
                && Value(Child(root, "MaxValue")) is { } max
                    ? new Dictionary<string, object?>
                    {
                        ["type"] = "range",
                        ["name"] = domainName,
                        ["range"] = new[] { min, max },
                    }
                    : null;
        }

        List<Dictionary<string, object?>> codes = [];

        foreach (XElement coded in Child(root, "CodedValues")?.Elements().Where(e => e.Name.LocalName == "CodedValue") ?? [])
        {
            if (Value(Child(coded, "Code")) is { } code)
            {
                codes.Add(new Dictionary<string, object?> { ["name"] = Text(coded, "Name") ?? string.Empty, ["code"] = code });
            }
        }

        return new Dictionary<string, object?>
        {
            ["type"] = "codedValue",
            ["name"] = domainName,
            ["codedValues"] = codes,
        };
    }

    /// <summary>
    /// A table's subtypes, in the shape the server's admin surface takes, or null when it has none.
    /// </summary>
    /// <param name="table">The table's name, as GDAL names its layer.</param>
    /// <param name="ownDomains">Each field's own domain name, so a subtype repeating it is not a replacement.</param>
    /// <returns>
    /// <c>{field, defaultCode, types: [{code, name, defaultValues, domains}]}</c> with source field names;
    /// the importer maps them to the columns it made.
    /// </returns>
    public Dictionary<string, object?>? Subtypes(string table, IReadOnlyDictionary<string, string?> ownDomains)
    {
        if (!_tables.TryGetValue(table, out XElement? root)
            || Text(root, "SubtypeFieldName") is not { Length: > 0 } field
            || Child(root, "Subtypes") is not { } declared)
        {
            return null;
        }

        List<Dictionary<string, object?>> types = [];

        foreach (XElement subtype in declared.Elements().Where(e => e.Name.LocalName == "Subtype"))
        {
            if (!long.TryParse(Text(subtype, "SubtypeCode"), NumberStyles.Integer, CultureInfo.InvariantCulture, out long code))
            {
                continue;
            }

            Dictionary<string, object?> defaults = [];
            Dictionary<string, object?> domains = [];

            foreach (XElement info in Child(subtype, "FieldInfos")?.Elements().Where(e => e.Name.LocalName == "SubtypeFieldInfo") ?? [])
            {
                if (Text(info, "FieldName") is not { Length: > 0 } name)
                {
                    continue;
                }

                if (Value(Child(info, "DefaultValue")) is { } value)
                {
                    defaults[name] = value;
                }

                // <b>A subtype naming its field's own domain replaces nothing</b>, and one naming none
                // is not expressible on the wire this carries to — so only a different, readable domain
                // is a replacement.
                string? given = Text(info, "DomainName");
                ownDomains.TryGetValue(name, out string? own);

                if (!string.IsNullOrWhiteSpace(given)
                    && !string.Equals(given, own, StringComparison.OrdinalIgnoreCase)
                    && Domain(given) is { } replaced)
                {
                    domains[name] = replaced;
                }
            }

            types.Add(new Dictionary<string, object?>
            {
                ["code"] = code,
                ["name"] = Text(subtype, "SubtypeName") ?? code.ToString(CultureInfo.InvariantCulture),
                ["defaultValues"] = defaults,
                ["domains"] = domains,
            });
        }

        if (types.Count == 0)
        {
            return null;
        }

        return new Dictionary<string, object?>
        {
            ["field"] = field,
            ["defaultCode"] = long.TryParse(Text(root, "DefaultSubtypeCode"), NumberStyles.Integer, CultureInfo.InvariantCulture, out long first)
                ? first
                : types[0]["code"],
            ["types"] = types,
        };
    }

    /// <summary>
    /// A table's field groups and contingent values as the geodatabase keeps them — ADR-312 §5.8, D-473 —
    /// or null when it has none.
    /// </summary>
    /// <param name="table">The table's name, as GDAL names its layer.</param>
    /// <returns>
    /// <c>{fieldGroups: [{name, restrictive, fields}], definition}</c>: each group from the
    /// <c>FieldGroups</c> element of the table's definition, with the archive's own field names, and the
    /// values as the protobuf message the geodatabase stores, base64. The importer decodes and judges
    /// them; this reader does not interpret the message.
    /// </returns>
    public Dictionary<string, object?>? ContingentValues(string table)
    {
        if (!_tables.TryGetValue(table, out XElement? root) || Child(root, "FieldGroups") is not { } declared)
        {
            return null;
        }

        List<Dictionary<string, object?>> groups = [];

        foreach (XElement group in declared.Elements().Where(e => e.Name.LocalName == "FieldGroup"))
        {
            if (Text(group, "Name") is not { Length: > 0 } name)
            {
                continue;
            }

            groups.Add(new Dictionary<string, object?>
            {
                ["name"] = name,
                ["restrictive"] = string.Equals(Text(group, "IsEditingRestrictive"), "true", StringComparison.OrdinalIgnoreCase),
                ["fields"] = Child(group, "Fields")?.Elements().Where(e => e.Name.LocalName == "Name")
                    .Select(e => e.Value.Trim()).Where(n => n.Length > 0).ToList() ?? [],
            });
        }

        if (groups.Count == 0)
        {
            return null;
        }

        string? definition = null;

        if (_contingentValues.TryGetValue(table, out string? hex))
        {
            try
            {
                definition = Convert.ToBase64String(Convert.FromHexString(hex));
            }
            catch (FormatException)
            {
                // A column GDAL did not hand over as hexadecimal is a column this reader cannot read;
                // the groups still travel, and the importer reports the values as not carried.
            }
        }

        return new Dictionary<string, object?>
        {
            ["fieldGroups"] = groups,
            ["definition"] = definition,
        };
    }

    /// <summary>The first child with this local name, whatever namespace the document put it in.</summary>
    private static XElement? Child(XElement parent, string name) =>
        parent.Elements().FirstOrDefault(e => e.Name.LocalName == name);

    private static string? Text(XElement parent, string name) =>
        Child(parent, name)?.Value.Trim();

    /// <summary>
    /// A typed XML value — <c>xsi:type</c> says which — as a JSON number, a string, or a date in epoch
    /// milliseconds.
    /// </summary>
    private static object? Value(XElement? element)
    {
        if (element is null || element.Attribute(Xsi + "nil")?.Value == "true")
        {
            return null;
        }

        string type = element.Attribute(Xsi + "type")?.Value ?? string.Empty;
        string text = element.Value;

        // The prefix is whatever the document bound the XML Schema namespace to; the local part decides.
        string local = type.Contains(':', StringComparison.Ordinal) ? type[(type.IndexOf(':', StringComparison.Ordinal) + 1)..] : type;

        switch (local)
        {
            case "short" or "int" or "long" or "double" or "float" or "decimal" or "unsignedByte" or "byte":
                return decimal.TryParse(text, NumberStyles.Float, CultureInfo.InvariantCulture, out decimal number)
                    ? number
                    : null;

            case "dateTime":
                return DateTimeOffset.TryParse(
                        text, CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal | DateTimeStyles.AdjustToUniversal,
                        out DateTimeOffset at)
                    ? at.ToUnixTimeMilliseconds()
                    : null;

            default:
                return text;
        }
    }
}
