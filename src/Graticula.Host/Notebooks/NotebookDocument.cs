using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;

namespace Graticula.Host.Notebooks;

/// <summary>A notebook file — nbformat 4, the published format of <c>.ipynb</c> — as far as this server reads it (ADR-385 §5.1).</summary>
internal static partial class NotebookDocument
{
    /// <summary>The id of the cell a run's values are given in, which is no cell of the notebook's.</summary>
    public const string Given = "given-parameters";

    /// <summary>Reads one, or says why it is not one.</summary>
    public static (JsonObject? Notebook, string? Why) Read(string text)
    {
        JsonObject? found;

        try
        {
            found = JsonNode.Parse(text, documentOptions: new JsonDocumentOptions { AllowTrailingCommas = true }) as JsonObject;
        }
        catch (JsonException)
        {
            return (null, "This file is not JSON, which a notebook (.ipynb) is.");
        }

        if (found is null || found["cells"] is not JsonArray)
        {
            return (null, found?["worksheets"] is not null
                ? "This notebook is of a format before 4. Open and save it in Jupyter, which brings it up to date."
                : "This file is not a notebook: it has no cells.");
        }

        return (found, null);
    }

    /// <summary>A text of the format, which keeps one as a string or as its lines.</summary>
    public static string TextOf(JsonNode? node) => node switch
    {
        JsonArray lines => string.Concat(lines.Select(l => l?.GetValue<string>())),
        JsonValue value when value.TryGetValue(out string? text) => text,
        _ => string.Empty,
    };

    /// <summary>The id of a cell: its own, or its place for a file from before cells had one (nbformat 4.5).</summary>
    public static string IdOf(JsonObject cell, int index) => cell["id"] is JsonValue id && id.TryGetValue(out string? own) ? own : $"cell-{index}";

    /// <summary>The cells to run, in order, with the values a run is given after the cell tagged <c>parameters</c>, or first.</summary>
    public static List<(string Cell, string Code)> Cells(JsonObject notebook, JsonObject? given)
    {
        List<(string, string)> cells = [];
        int after = 0, index = 0;

        foreach (JsonObject? cell in notebook["cells"]!.AsArray().Select(c => c as JsonObject))
        {
            int at = index++;

            if (cell is null || !Is(cell, "code") || TextOf(cell["source"]) is not { } code || string.IsNullOrWhiteSpace(code))
            {
                continue;
            }

            cells.Add((IdOf(cell, at), code));

            if (cell["metadata"]?["tags"] is JsonArray tags && tags.Any(t => t is JsonValue v && v.TryGetValue(out string? tag) && tag == "parameters"))
            {
                after = cells.Count;
            }
        }

        if (given is { Count: > 0 })
        {
            StringBuilder code = new("import json as _json\n");

            foreach ((string name, JsonNode? value) in given)
            {
                // A JSON text inside a JSON string is a Python string too.
                code.Append(name).Append(" = _json.loads(").Append(JsonSerializer.Serialize(value?.ToJsonString() ?? "null")).Append(")\n");
            }

            cells.Insert(after, (Given, code.Append("del _json").ToString()));
        }

        return cells;
    }

    /// <summary>Why values cannot be given to a run, or null.</summary>
    public static string? ParametersRefusal(JsonObject given) =>
        given.Count > 100 ? "A run is given at most 100 values."
        : given.Select(p => p.Key).FirstOrDefault(name => !Name().IsMatch(name) || Words.Contains(name)) is { } bad
            ? $"'{bad}' cannot name a value: letters, digits and _, not starting with a digit, and no word of Python's." : null;

    /// <summary>The notebook with the outputs of a run in place of the ones it had.</summary>
    public static JsonObject With(JsonObject notebook, IReadOnlyDictionary<string, (int? Count, JsonArray Outputs)> ran)
    {
        JsonObject made = (JsonObject)notebook.DeepClone();
        int index = 0;

        foreach (JsonObject? cell in made["cells"]!.AsArray().Select(c => c as JsonObject))
        {
            int at = index++;

            if (cell is null || !Is(cell, "code"))
            {
                continue;
            }

            (int? count, JsonArray outputs) = ran.TryGetValue(IdOf(cell, at), out (int? Count, JsonArray Outputs) one) ? one : (null, []);
            cell["execution_count"] = count;
            cell["outputs"] = Joined(outputs);
        }

        return made;
    }

    /// <summary>Outputs as a file keeps them: what was printed in pieces is one text.</summary>
    public static JsonArray Joined(JsonArray outputs)
    {
        JsonArray joined = [];

        foreach (JsonObject output in outputs.OfType<JsonObject>())
        {
            if (Said(output) && joined.Count > 0 && joined[^1] is JsonObject last && Said(last)
                && last["name"]?.GetValue<string>() == output["name"]?.GetValue<string>())
            {
                last["text"] = TextOf(last["text"]) + TextOf(output["text"]);
            }
            else
            {
                joined.Add(output.DeepClone());
            }
        }

        return joined;
    }

    private static bool Said(JsonObject output) => output["output_type"]?.GetValue<string>() == "stream";

    private static bool Is(JsonObject cell, string type) => cell["cell_type"] is JsonValue v && v.TryGetValue(out string? said) && said == type;

    private static readonly HashSet<string> Words = new(StringComparer.Ordinal)
    {
        "False", "None", "True", "and", "as", "assert", "async", "await", "break", "class", "continue", "def", "del", "elif", "else", "except",
        "finally", "for", "from", "global", "if", "import", "in", "is", "lambda", "nonlocal", "not", "or", "pass", "raise", "return", "try", "while",
        "with", "yield", "_json",
    };

    [GeneratedRegex("^[A-Za-z_][A-Za-z0-9_]{0,63}\\z")]
    private static partial Regex Name();
}
