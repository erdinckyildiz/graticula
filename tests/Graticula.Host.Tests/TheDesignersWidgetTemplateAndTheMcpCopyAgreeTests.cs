using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using Graticula.Host.Mcp;
using Xunit;

namespace Graticula.Host.Tests;

/// <summary>
/// The dashboard designer's <c>template</c> and the MCP tools' <c>WidgetTemplate</c> write the same keys for each kind.
/// </summary>
/// <remarks>
/// <b>[ADR-358](../../docs/adr/ADR-358-the-assistant-builds-a-whole-dashboard.md) condition 2.</b> A new widget is written in
/// two places: by <c>dashboard-designer.js</c> when a person adds one in Studio, and by <c>McpCatalog.WidgetTemplate</c>
/// when the assistant or an MCP client adds one. Both copies carry fixes measured against ArcGIS Dashboards (a gauge
/// without its arc and a pie without its renderer are fatal there), so a key added to one and not the other is a widget
/// that opens in one product and breaks in the other. This test reads the designer's source rather than running it: it
/// takes each <c>case "…": return { ...base, … }</c> of <c>template</c>, lists the object's top-level keys, and compares
/// them with the keys <c>WidgetTemplate</c> writes for the same type.
/// </remarks>
public sealed class TheDesignersWidgetTemplateAndTheMcpCopyAgreeTests
{
    private static readonly Lazy<(HashSet<string> Base, Dictionary<string, HashSet<string>> Kinds)> Designer = new(ReadDesigner);

    public static TheoryData<string> Kinds()
    {
        TheoryData<string> data = [];

        foreach (string kind in Designer.Value.Kinds.Keys.Order(StringComparer.Ordinal))
        {
            data.Add(kind);
        }

        return data;
    }

    [Fact]
    public void The_designer_and_the_tools_offer_the_same_kinds()
    {
        // Every kind the tools name, as its widget type (a chart is bar or pie), against every case the designer writes.
        string[] named = McpCatalog.WidgetKinds.Replace(" or ", ", ", StringComparison.Ordinal).Split(", ");
        HashSet<string> tools = [.. named.Where(k => k != "chart").Select(k => McpCatalog.WidgetType(k, null)),
            McpCatalog.WidgetType("chart", "bar"), McpCatalog.WidgetType("chart", "pie")];
        HashSet<string> designer = [.. Designer.Value.Kinds.Keys];

        Assert.True(tools.SetEquals(designer),
            $"Only the designer writes [{string.Join(", ", designer.Except(tools))}]; only the tools add [{string.Join(", ", tools.Except(designer))}].");
    }

    [Theory]
    [MemberData(nameof(Kinds))]
    public void A_kind_has_the_same_keys_in_both_copies(string kind)
    {
        HashSet<string> designer = [.. Designer.Value.Base, .. Designer.Value.Kinds[kind]];
        HashSet<string> tools = [.. McpCatalog.WidgetTemplate(kind, new JsonObject(), null).Select(p => p.Key)];

        string[] onlyDesigner = [.. designer.Except(tools).Order(StringComparer.Ordinal)];
        string[] onlyTools = [.. tools.Except(designer).Order(StringComparer.Ordinal)];

        Assert.True(onlyDesigner.Length == 0 && onlyTools.Length == 0,
            $"{kind}: only the designer writes [{string.Join(", ", onlyDesigner)}]; only WidgetTemplate writes [{string.Join(", ", onlyTools)}].");
    }

    [Fact]
    public void The_reader_sees_keys_past_nested_objects_and_strings()
    {
        // The reader itself, on a shape like the designer's: nested braces, a string holding a brace and a comma, a
        // shorthand key, and a comment whose apostrophe is not a string.
        string shape = """{ ...base, a: { b: 1, c: "x}, d: 2" }, k, e: `{f: 3}`, g: [{ h: 4 }], i: FN("j"), // a gauge's {""" + "\n }";
        (List<string> keys, List<string> spreads) = TopLevelKeys(shape, 0);

        Assert.Equal(["a", "k", "e", "g", "i"], keys);
        Assert.Equal(["base"], spreads);
    }

    private static (HashSet<string>, Dictionary<string, HashSet<string>>) ReadDesigner()
    {
        string source = File.ReadAllText(Path.Combine(Root(), "src", "Graticula.Host", "wwwroot", "dashboard-designer.js"));
        int start = source.IndexOf("function template(type, raw) {", StringComparison.Ordinal);
        Assert.True(start >= 0, "dashboard-designer.js has no template(type, raw).");
        int end = source.IndexOf("default: return base;", start, StringComparison.Ordinal);
        Assert.True(end > start, "template(type, raw) has no `default: return base;`.");
        string body = source[start..end];

        int baseAt = body.IndexOf("const base = {", StringComparison.Ordinal);
        Assert.True(baseAt >= 0, "template(type, raw) has no `const base = {`.");
        HashSet<string> bases = [.. TopLevelKeys(body, baseAt + "const base = ".Length).Keys];

        Dictionary<string, HashSet<string>> kinds = new(StringComparer.Ordinal);

        foreach (Match m in Regex.Matches(body, """case "(\w+)": return \{"""))
        {
            (List<string> keys, List<string> spreads) = TopLevelKeys(body, m.Index + m.Length - 1);
            Assert.True(spreads.SequenceEqual(["base"]), $"{m.Groups[1].Value} spreads [{string.Join(", ", spreads)}], not base alone.");
            kinds[m.Groups[1].Value] = [.. keys];
        }

        return (bases, kinds);
    }

    /// <summary>The keys and spreads of the object literal whose <c>{</c> is at <paramref name="open"/>.</summary>
    private static (List<string> Keys, List<string> Spreads) TopLevelKeys(string text, int open)
    {
        Assert.Equal('{', text[open]);
        List<string> keys = [];
        List<string> spreads = [];
        int depth = 0;
        bool expectKey = false;

        for (int i = open; i < text.Length; i++)
        {
            char ch = text[i];

            // A line comment, whose apostrophes ("a gauge's arc") are not strings.
            if (ch == '/' && i + 1 < text.Length && text[i + 1] == '/')
            {
                int newline = text.IndexOf('\n', i);
                i = newline < 0 ? text.Length : newline;
                continue;
            }

            if (ch is '"' or '\'' or '`')
            {
                i = EndOfString(text, i);
                expectKey = false;
                continue;
            }

            if (ch is '{' or '[' or '(')
            {
                depth++;
                expectKey = depth == 1;
                continue;
            }

            if (ch is '}' or ']' or ')')
            {
                depth--;

                if (depth == 0)
                {
                    return (keys, spreads);
                }

                continue;
            }

            if (depth != 1)
            {
                continue;
            }

            if (ch == ',')
            {
                expectKey = true;
                continue;
            }

            if (char.IsWhiteSpace(ch) || !expectKey)
            {
                continue;
            }

            bool spread = string.CompareOrdinal(text, i, "...", 0, 3) == 0;
            int from = spread ? i + 3 : i;
            int to = from;

            while (to < text.Length && (char.IsLetterOrDigit(text[to]) || text[to] is '_' or '$'))
            {
                to++;
            }

            string name = text[from..to];

            if (spread)
            {
                spreads.Add(name);
            }
            else
            {
                int after = to;

                while (after < text.Length && char.IsWhiteSpace(text[after]))
                {
                    after++;
                }

                // `key: value`, or the shorthand `key,` that names a variable of the same name.
                Assert.True(name.Length > 0 && text[after] is ':' or ',' or '}', $"Expected a key at …{Excerpt(text, i)}…");
                keys.Add(name);
            }

            expectKey = false;
            i = to - 1;
        }

        throw new InvalidOperationException("The object literal never closed.");
    }

    private static int EndOfString(string text, int open)
    {
        char quote = text[open];

        for (int i = open + 1; i < text.Length; i++)
        {
            if (text[i] == '\\')
            {
                i++;
            }
            else if (text[i] == quote)
            {
                return i;
            }
        }

        throw new InvalidOperationException("A string never closed.");
    }

    private static string Excerpt(string text, int at)
    {
        StringBuilder excerpt = new(text.Substring(at, Math.Min(40, text.Length - at)));
        return excerpt.Replace('\n', ' ').ToString();
    }

    private static string Root()
    {
        DirectoryInfo? directory = new(AppContext.BaseDirectory);

        while (directory is not null && !File.Exists(Path.Combine(directory.FullName, "CLAUDE.md")))
        {
            directory = directory.Parent;
        }

        return directory?.FullName ?? throw new InvalidOperationException("The repository root was not found.");
    }
}
