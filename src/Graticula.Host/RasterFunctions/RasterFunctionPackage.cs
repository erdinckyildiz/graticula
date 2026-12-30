using System;
using System.Collections.Generic;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using System.Xml;
using System.Xml.Linq;

namespace Graticula.Host.RasterFunctions;

/// <summary>
/// The zip a raster function is registered with — ADR-395 §5.2: its Python file and, as ArcGIS Server's
/// <c>register</c> takes it, the function template that names it.
/// </summary>
/// <param name="Module">The Python file with the function's class, without <c>.py</c>.</param>
/// <param name="Template">The template's file name, or empty.</param>
/// <param name="Name">The name the template gives the function, or null.</param>
/// <param name="Description">The template's description.</param>
/// <param name="Values">The arguments' values a JSON template carries, by name.</param>
/// <param name="TemplateValuesUnread">Whether the template is XML, of which only the name and the description are read.</param>
/// <param name="Files">Every file.</param>
internal sealed partial record RasterFunctionPackage(
    string Module, string Template, string? Name, string Description, IReadOnlyDictionary<string, JsonNode> Values, bool TemplateValuesUnread,
    IReadOnlyList<(string Name, byte[] Bytes)> Files)
{
    /// <summary>The largest zip.</summary>
    internal const int LargestZip = 2 * 1024 * 1024;

    private const int LargestWhole = 8 * 1024 * 1024;
    private const int MostFiles = 20;

    private static readonly string[] TemplateEndings = [".rft.xml", ".rft.json", ".xml", ".json"];

    /// <summary>Reads a zip.</summary>
    /// <param name="zip">Its bytes.</param>
    /// <param name="package">What it holds.</param>
    /// <param name="why">Why it is not a raster function's.</param>
    /// <returns>Whether it was read.</returns>
    public static bool TryRead(byte[] zip, out RasterFunctionPackage? package, out string? why)
    {
        ArgumentNullException.ThrowIfNull(zip);
        package = null;

        if (Unzip(zip, out why) is not { } files)
        {
            return false;
        }

        List<string> modules = [.. files.Where(f => f.Name.EndsWith(".py", StringComparison.OrdinalIgnoreCase)).Select(f => f.Name[..^3])];

        if (modules.Count == 0)
        {
            why = "The zip has no Python file (.py).";
            return false;
        }

        // The template names its module by having its name: Slope.py and Slope.rft.xml.
        List<(string Module, string File)> templates = [];

        foreach (string module in modules)
        {
            foreach (string ending in TemplateEndings)
            {
                if (files.FirstOrDefault(f => f.Name.Equals(module + ending, StringComparison.OrdinalIgnoreCase)).Name is { } template)
                {
                    templates.Add((module, template));
                    break;
                }
            }
        }

        if (templates.Count > 1 || (templates.Count == 0 && modules.Count > 1))
        {
            why = $"The zip has {modules.Count} Python files and {(templates.Count == 0 ? "no" : "more than one")} function template: the function is "
                + "the Python file whose name one template has, as Slope.py and Slope.rft.xml.";
            return false;
        }

        string chosen = templates.Count == 1 ? templates[0].Module : modules[0];

        if (!ModuleName().IsMatch(chosen))
        {
            why = $"'{chosen}.py' cannot be a Python module: its name is letters, digits and _, and does not start with a digit.";
            return false;
        }

        string file = templates.Count == 1 ? templates[0].File : string.Empty;
        string? name = null;
        string description = string.Empty;
        Dictionary<string, JsonNode> values = new(StringComparer.OrdinalIgnoreCase);
        bool xml = file.EndsWith(".xml", StringComparison.OrdinalIgnoreCase);

        if (file.Length > 0)
        {
            byte[] bytes = files.First(f => f.Name == file).Bytes;

            if (!(xml ? ReadXml(bytes, out name, out description) : ReadJson(bytes, values, out name, out description)))
            {
                why = $"'{file}' is not a raster function template: it does not read as {(xml ? "XML" : "JSON")}.";
                return false;
            }
        }

        package = new RasterFunctionPackage(chosen, file, string.IsNullOrWhiteSpace(name) ? null : name.Trim(), description.Trim(), values, xml, files);
        return true;
    }

    /// <summary>A zip's files, or null. No folders, few files and not much in them, whatever its directory says of itself.</summary>
    internal static IReadOnlyList<(string Name, byte[] Bytes)>? Unzip(byte[] zip, out string? why)
    {
        why = null;

        try
        {
            using ZipArchive archive = new(new MemoryStream(zip, writable: false), ZipArchiveMode.Read);
            List<(string, byte[])> files = [];
            HashSet<string> seen = new(StringComparer.OrdinalIgnoreCase) { "run.json" };
            int left = LargestWhole;

            foreach (ZipArchiveEntry entry in archive.Entries)
            {
                // What a Mac adds of its own.
                if (entry.FullName.StartsWith("__MACOSX/", StringComparison.Ordinal) || entry.FullName == ".DS_Store")
                {
                    continue;
                }

                if (!FileName().IsMatch(entry.FullName) || !seen.Add(entry.FullName))
                {
                    why = $"The zip holds '{entry.FullName}'. Its files lie beside each other, not in a folder, each with a name of its own of "
                        + "letters, digits, '_', '-' and '.'; and none is run.json.";
                    return null;
                }

                if (files.Count == MostFiles)
                {
                    why = $"The zip holds more than {MostFiles} files.";
                    return null;
                }

                using Stream read = entry.Open();
                using MemoryStream held = new();
                byte[] part = new byte[16384];

                for (int count; (count = read.Read(part)) > 0;)
                {
                    if ((left -= count) < 0)
                    {
                        why = $"The zip's files are more than {LargestWhole / 1024 / 1024} MB together.";
                        return null;
                    }

                    held.Write(part, 0, count);
                }

                files.Add((entry.FullName, held.ToArray()));
            }

            return files;
        }
        catch (InvalidDataException)
        {
            why = "The file is not a zip.";
            return null;
        }
    }

    private static bool ReadXml(byte[] bytes, out string? name, out string description)
    {
        name = null;
        description = string.Empty;

        try
        {
            XmlReaderSettings settings = new() { DtdProcessing = DtdProcessing.Prohibit, XmlResolver = null, MaxCharactersInDocument = LargestWhole };
            using XmlReader reader = XmlReader.Create(new MemoryStream(bytes, writable: false), settings);
            XElement root = XElement.Load(reader);
            name = root.Elements().FirstOrDefault(e => e.Name.LocalName == "Name")?.Value;
            description = root.Elements().FirstOrDefault(e => e.Name.LocalName == "Description")?.Value ?? string.Empty;
            return true;
        }
        catch (XmlException)
        {
            return false;
        }
    }

    private static bool ReadJson(byte[] bytes, Dictionary<string, JsonNode> values, out string? name, out string description)
    {
        name = null;
        description = string.Empty;

        try
        {
            using MemoryStream read = new(bytes, writable: false);

            if (JsonNode.Parse(read) is not JsonObject template)
            {
                return false;
            }

            name = Text(template["name"]);
            description = Text(template["description"]) ?? string.Empty;

            foreach ((string key, JsonNode? argument) in template["arguments"] as JsonObject ?? [])
            {
                // An argument is a variable of the template, or the value itself. What names a file of the author's own machine is not one.
                JsonNode? value = argument is JsonObject variable ? variable["value"] : argument;

                if (value is JsonValue && !key.Equals("type", StringComparison.OrdinalIgnoreCase))
                {
                    values[key] = value;
                }
            }

            return true;
        }
        catch (Exception e) when (e is JsonException or ArgumentException)
        {
            return false;
        }
    }

    private static string? Text(JsonNode? node) => node is JsonValue value && value.TryGetValue(out string? text) ? text : null;

    [GeneratedRegex(@"^[A-Za-z0-9_][A-Za-z0-9_.\-]{0,99}\z")]
    private static partial Regex FileName();

    [GeneratedRegex(@"^[A-Za-z_][A-Za-z0-9_]{0,95}\z")]
    private static partial Regex ModuleName();
}
