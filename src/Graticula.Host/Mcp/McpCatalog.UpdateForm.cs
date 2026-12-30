using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json.Nodes;
using System.Threading;
using System.Threading.Tasks;
using Graticula.Host.Forms;

namespace Graticula.Host.Mcp;

/// <summary><c>update_form</c> — ADR-347: a form's questions changed by the call the form designer saves with.</summary>
internal static partial class McpCatalog
{
    private static async Task<McpToolResult> UpdateFormAsync(McpToolContext c, CancellationToken t)
    {
        JsonObject a = c.Arguments;
        string id = ItemId(a.Required("id"));
        string[] edits = ["addQuestions", "after", "removeQuestions", "changeQuestions"];

        if (a["model"] is null && !edits.Any(e => a[e] is not null))
        {
            throw new McpArgumentException("Say what to change: addQuestions, removeQuestions, changeQuestions, or model.");
        }

        if (a["model"] is not null && a["model"] is not JsonObject)
        {
            throw new McpArgumentException("'model' is the whole form as {format: \"xlsform/1\", sheets: [...]}.");
        }

        if (a["model"] is not null && edits.Any(e => a[e] is not null))
        {
            throw new McpArgumentException("'model' replaces the whole form; send it alone.");
        }

        if (a["addQuestions"] is not null && a["addQuestions"] is not JsonArray || a["changeQuestions"] is not null && a["changeQuestions"] is not JsonArray)
        {
            throw new McpArgumentException("'addQuestions' and 'changeQuestions' are lists of objects.");
        }

        // The form as the designer opens it, and saves it: the model is the document, and the save is the designer's own.
        RestAnswer read = await c.Rest.SendAsync(new RestRequest("GET", $"/admin/forms/{Uri.EscapeDataString(id)}", F()), t).ConfigureAwait(false);

        if (read.Refused || read.Json is not JsonObject form || form["model"] is not JsonObject held)
        {
            return McpToolResult.Refused(read, id);
        }

        JsonObject model = (JsonObject)held.DeepClone();
        List<string> changed = [];

        if (a["model"] is JsonObject whole)
        {
            model = (JsonObject)whole.DeepClone();
            changed.Add("replaced the whole form");
        }
        else
        {
            ApplyFormEdits(model, a["addQuestions"] as JsonArray, a.Optional("after"), a.Texts("removeQuestions") ?? [], a["changeQuestions"] as JsonArray, changed);
        }

        RestAnswer saved = await c.Rest.SendAsync(new RestRequest("PUT", $"/admin/forms/{Uri.EscapeDataString(id)}/model", Json: model.ToJsonString()), t).ConfigureAwait(false);

        if (saved.Refused)
        {
            return McpToolResult.Refused(saved, id);
        }

        bool published = form["publication"] is JsonObject;
        bool stale = saved.Json?["changedSincePublished"]?.GetValue<bool>() == true;
        JsonObject result = new()
        {
            ["id"] = id,
            ["title"] = form["title"]?.DeepClone(),
            ["changed"] = new JsonArray([.. changed.Select(x => (JsonNode)x)]),
            ["questions"] = QuestionSummary(model),
            ["published"] = published,
            ["changedSincePublished"] = stale,
            ["notices"] = saved.Json?["notices"]?.DeepClone(),
            ["before"] = new JsonObject { ["id"] = id, ["model"] = held.DeepClone() },
            ["page"] = c.Origin is null ? null : $"{c.Origin}/studio/#/item/{id}",
        };

        if (published)
        {
            result["republish"] = stale
                ? "This form is published, and this change is saved as its draft: the form people fill in is unchanged until it is published again from its page in Studio."
                : "This form is published; the saved form is the same as the published one.";
        }

        return McpToolResult.Ok(result, id, saved.Status);
    }

    /// <summary>The questions of a model, in order, without the group markers: what the model needs to name them.</summary>
    internal static JsonArray QuestionSummary(JsonObject model)
    {
        JsonArray summary = [];

        if (SheetOf(model, "survey") is not { } survey)
        {
            return summary;
        }

        JsonArray columns = survey["columns"] as JsonArray ?? [];
        int type = ColumnOf(columns, "type");
        int name = ColumnOf(columns, "name");
        int label = LabelColumn(columns);

        foreach (JsonArray row in (survey["rows"] as JsonArray ?? []).OfType<JsonArray>())
        {
            string kind = CellOf(row, type);
            string first = kind.Split(' ', StringSplitOptions.RemoveEmptyEntries).FirstOrDefault() ?? string.Empty;

            if (CellOf(row, name).Length == 0 || IsGroupMarker(first))
            {
                continue;
            }

            summary.Add(new JsonObject { ["name"] = CellOf(row, name), ["type"] = kind, ["label"] = CellOf(row, label) });
        }

        return summary;
    }

    /// <summary>Applies the arguments of <c>update_form</c> to a model, in place, and says what it did.</summary>
    internal static void ApplyFormEdits(
        JsonObject model, JsonArray? add, string? after, IReadOnlyList<string> remove, JsonArray? change, List<string> changed)
    {
        JsonObject survey = SheetOf(model, "survey") ?? throw new McpArgumentException("The form has no 'survey' sheet; send 'model' to write the whole form.");
        JsonArray columns = survey["columns"] as JsonArray ?? throw new McpArgumentException("The survey sheet has no columns.");
        JsonArray rows = survey["rows"] as JsonArray ?? throw new McpArgumentException("The survey sheet has no rows array.");
        int type = ColumnOf(columns, "type");
        int name = ColumnOf(columns, "name");

        if (type < 0 || name < 0)
        {
            throw new McpArgumentException("The survey sheet has no 'type' and 'name' columns.");
        }

        int RowOf(string question) => IndexOfRow(rows, name, question);

        foreach (string gone in remove)
        {
            int at = RowOf(gone);

            if (at < 0)
            {
                throw new McpArgumentException($"The form has no question '{gone}'. Its questions: {string.Join(", ", QuestionSummary(model).Select(q => q!["name"]))}.");
            }

            string kind = CellOf((JsonArray)rows[at]!, type);

            if (IsGroupMarker(kind.Split(' ', StringSplitOptions.RemoveEmptyEntries).FirstOrDefault() ?? string.Empty))
            {
                throw new McpArgumentException($"'{gone}' is a group, and removing it alone would leave its end behind; send 'model' to change groups.");
            }

            string? list = ListOf(kind);
            rows.RemoveAt(at);
            changed.Add($"removed '{gone}'");

            if (list is not null && !rows.OfType<JsonArray>().Any(r => ListOf(CellOf(r, type)) == list))
            {
                RemoveChoices(model, list);
            }
        }

        if (change is not null)
        {
            foreach (JsonNode? node in change)
            {
                if (node.ObjectOrNull() is not { } edit)
                {
                    throw new McpArgumentException("Each of 'changeQuestions' is an object {name, label?, required?, hint?, choices?}.");
                }

                string which = edit.Required("name");
                int at = RowOf(which);

                if (at < 0)
                {
                    throw new McpArgumentException($"The form has no question '{which}'.");
                }

                JsonArray row = (JsonArray)rows[at]!;

                if (edit["label"] is not null)
                {
                    SetCell(row, LabelColumn(columns, create: true), edit.Required("label"));
                    changed.Add($"changed the label of '{which}'");
                }

                if (edit.Flag("required") is { } required)
                {
                    SetCell(row, ColumnOf(columns, "required", create: true), required ? "yes" : string.Empty);
                    changed.Add($"made '{which}' {(required ? "required" : "optional")}");
                }

                if (edit["hint"] is not null)
                {
                    SetCell(row, ColumnOf(columns, "hint", create: true), edit.Optional("hint") ?? string.Empty);
                    changed.Add($"changed the hint of '{which}'");
                }

                if (edit["choices"] is JsonArray choices)
                {
                    string kind = CellOf(row, type);

                    if (ListOf(kind) is not { } list)
                    {
                        throw new McpArgumentException($"'{which}' is not a select_one or select_multiple question, so it has no choices.");
                    }

                    List<(string, string)> parsed = [.. Questions(new JsonArray(new JsonObject
                    {
                        ["type"] = "select_one",
                        ["name"] = which,
                        ["choices"] = choices.DeepClone(),
                    }))[0].Choices];
                    string[] others = [.. rows.OfType<JsonArray>().Where(r => !ReferenceEquals(r, row) && ListOf(CellOf(r, type)) == list).Select(r => CellOf(r, name))];

                    ReplaceChoices(model, list, parsed);
                    changed.Add($"replaced the choices of '{which}'" + (others.Length > 0 ? $" (the list is shared with {string.Join(", ", others)})" : string.Empty));
                }
            }
        }

        if (add is not null)
        {
            IReadOnlyList<FormQuestionSpec> specs = Questions(add);
            HashSet<string> taken = [.. rows.OfType<JsonArray>().Select(r => CellOf(r, name)).Where(n => n.Length > 0)];
            int place = rows.Count;

            if (after is { Length: > 0 })
            {
                int at = RowOf(after);
                place = at >= 0 ? at + 1 : throw new McpArgumentException($"The form has no question '{after}' to add after.");
            }

            foreach (FormQuestionSpec spec in specs)
            {
                if (!taken.Add(spec.Name))
                {
                    throw new McpArgumentException($"The form already has a question '{spec.Name}'; change it with changeQuestions.");
                }

                string kind = spec.Type;

                if (spec.Type is "select_one" or "select_multiple")
                {
                    string list = $"{spec.Name}_list";

                    for (int n = 2; ChoiceListExists(model, list); n++)
                    {
                        list = $"{spec.Name}_list{n}";
                    }

                    kind = $"{spec.Type} {list}";
                    ReplaceChoices(model, list, [.. spec.Choices]);
                }

                JsonArray row = [];
                SetCell(row, type, kind);
                SetCell(row, name, spec.Name);
                SetCell(row, LabelColumn(columns, create: true), spec.Label);

                if (spec.Required)
                {
                    SetCell(row, ColumnOf(columns, "required", create: true), "yes");
                }

                if (spec.Hint is { Length: > 0 } hint)
                {
                    SetCell(row, ColumnOf(columns, "hint", create: true), hint);
                }

                rows.Insert(place++, row);
                changed.Add($"added '{spec.Name}' ({spec.Type})");
            }
        }
    }

    // ---- the model's sheets

    private static bool IsGroupMarker(string type) =>
        type.StartsWith("begin", StringComparison.OrdinalIgnoreCase) || type.StartsWith("end", StringComparison.OrdinalIgnoreCase);

    private static JsonObject? SheetOf(JsonObject model, string sheet) =>
        (model["sheets"] as JsonArray)?.OfType<JsonObject>().FirstOrDefault(s => string.Equals(s["name"]?.ToString(), sheet, StringComparison.OrdinalIgnoreCase));

    private static int ColumnOf(JsonArray columns, string column, bool create = false)
    {
        for (int i = 0; i < columns.Count; i++)
        {
            if (string.Equals(columns[i]?.ToString()?.Trim(), column, StringComparison.OrdinalIgnoreCase))
            {
                return i;
            }
        }

        if (!create)
        {
            return -1;
        }

        columns.Add(column);

        return columns.Count - 1;
    }

    /// <summary>The label column: <c>label</c>, or the first <c>label::language</c> of a form that is written in languages.</summary>
    private static int LabelColumn(JsonArray columns, bool create = false)
    {
        int plain = ColumnOf(columns, "label");

        if (plain >= 0)
        {
            return plain;
        }

        for (int i = 0; i < columns.Count; i++)
        {
            if (columns[i]?.ToString()?.StartsWith("label::", StringComparison.OrdinalIgnoreCase) == true)
            {
                return i;
            }
        }

        return create ? ColumnOf(columns, "label", create: true) : -1;
    }

    private static string CellOf(JsonArray row, int column) =>
        column >= 0 && column < row.Count ? row[column]?.ToString() ?? string.Empty : string.Empty;

    private static void SetCell(JsonArray row, int column, string value)
    {
        while (row.Count <= column)
        {
            row.Add(string.Empty);
        }

        row[column] = value;
    }

    private static int IndexOfRow(JsonArray rows, int nameColumn, string name)
    {
        for (int i = 0; i < rows.Count; i++)
        {
            if (rows[i] is JsonArray row && string.Equals(CellOf(row, nameColumn), name, StringComparison.Ordinal))
            {
                return i;
            }
        }

        return -1;
    }

    /// <summary>The list a select question's type names: <c>select_one colours</c> is <c>colours</c>.</summary>
    private static string? ListOf(string type)
    {
        string[] words = type.Split(' ', StringSplitOptions.RemoveEmptyEntries);

        return words.Length >= 2 && words[0] is "select_one" or "select_multiple" ? words[1] : null;
    }

    private static bool ChoiceListExists(JsonObject model, string list)
    {
        if (SheetOf(model, "choices") is not { } choices || choices["columns"] is not JsonArray columns)
        {
            return false;
        }

        int listColumn = ColumnOf(columns, "list_name");

        return listColumn >= 0 && (choices["rows"] as JsonArray ?? []).OfType<JsonArray>().Any(r => CellOf(r, listColumn) == list);
    }

    private static JsonObject ChoicesSheet(JsonObject model)
    {
        if (SheetOf(model, "choices") is { } existing)
        {
            return existing;
        }

        JsonObject made = new()
        {
            ["name"] = "choices",
            ["columns"] = new JsonArray("list_name", "name", "label"),
            ["rows"] = new JsonArray(),
        };
        JsonArray sheets = (JsonArray)model["sheets"]!;
        int settings = sheets.OfType<JsonObject>().ToList().FindIndex(s => string.Equals(s["name"]?.ToString(), "settings", StringComparison.OrdinalIgnoreCase));
        sheets.Insert(settings >= 0 ? settings : sheets.Count, made);

        return made;
    }

    private static void RemoveChoices(JsonObject model, string list)
    {
        if (SheetOf(model, "choices") is not { } choices || choices["columns"] is not JsonArray columns || choices["rows"] is not JsonArray rows)
        {
            return;
        }

        int listColumn = ColumnOf(columns, "list_name");

        for (int i = rows.Count - 1; i >= 0; i--)
        {
            if (rows[i] is JsonArray row && CellOf(row, listColumn) == list)
            {
                rows.RemoveAt(i);
            }
        }
    }

    /// <summary>Puts a list's choices where its first row was, or at the end when it had none.</summary>
    private static void ReplaceChoices(JsonObject model, string list, IReadOnlyList<(string Name, string Label)> choices)
    {
        JsonObject sheet = ChoicesSheet(model);
        JsonArray columns = (JsonArray)sheet["columns"]!;
        JsonArray rows = (JsonArray)sheet["rows"]!;
        int listColumn = ColumnOf(columns, "list_name", create: true);
        int nameColumn = ColumnOf(columns, "name", create: true);
        int labelColumn = LabelColumn(columns, create: true);
        int first = -1;

        for (int i = rows.Count - 1; i >= 0; i--)
        {
            if (rows[i] is JsonArray row && CellOf(row, listColumn) == list)
            {
                first = i;
                rows.RemoveAt(i);
            }
        }

        int place = first >= 0 ? first : rows.Count;

        foreach ((string name, string label) in choices)
        {
            JsonArray row = [];
            SetCell(row, listColumn, list);
            SetCell(row, nameColumn, name);
            SetCell(row, labelColumn, label);
            rows.Insert(place++, row);
        }
    }
}
