using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace Graticula.Host.Forms;

/// <summary>One question as the tool writes it into the survey sheet.</summary>
/// <param name="Type">Its XLSForm type, without a list name.</param>
/// <param name="Name">Its name, the field it is stored in.</param>
/// <param name="Label">What it asks.</param>
/// <param name="Required">Whether it must be answered.</param>
/// <param name="Hint">A hint, or null.</param>
/// <param name="Choices">For a select, its choices as (name, label).</param>
internal sealed record FormQuestionSpec(string Type, string Name, string Label, bool Required, string? Hint, IReadOnlyList<(string Name, string Label)> Choices);

/// <summary>
/// A form made from a layer that is here already, as Survey123 makes one from an existing feature layer. One rule for the
/// assistant's and an AI client's <c>create_form</c> (ADR-345 §5.2) and for Studio's New form (ADR-353 §5.6).
/// </summary>
internal static class FormFromLayer
{
    /// <summary>The most questions a form made from a layer is given — one per field, so a wide table is cut, and said.</summary>
    public const int MostDerivedQuestions = 100;

    private static readonly string[] SkippedFieldTypes =
        ["esriFieldTypeOID", "esriFieldTypeGlobalID", "esriFieldTypeGeometry"];

    /// <summary>
    /// A question for each field of a layer a person fills in, and a location question for its geometry — the form
    /// Survey123 makes from an existing layer (ADR-345 §5.2). Returns what was left out and why.
    /// </summary>
    internal static (IReadOnlyList<FormQuestionSpec> Questions, IReadOnlyList<string> LeftOut) QuestionsOf(JsonObject layer)
    {
        List<FormQuestionSpec> questions = [];
        List<string> left = [];
        string? geometry = layer["geometryType"]?.ToString() switch
        {
            "esriGeometryPoint" => "geopoint",
            "esriGeometryPolyline" => "geotrace",
            "esriGeometryPolygon" => "geoshape",
            null or "" => null,
            var other => throw new FormWorkbookException($"The layer's geometry is {other}, which a form has no question for; name a point, line or polygon layer, or a table."),
        };

        if (geometry is not null)
        {
            questions.Add(new FormQuestionSpec(geometry, "location", "Location", true, null, []));
        }

        HashSet<string> tracking = new(StringComparer.OrdinalIgnoreCase);

        if (layer["editFieldsInfo"] is JsonObject editing)
        {
            foreach (string key in new[] { "creationDateField", "creatorField", "editDateField", "editorField" })
            {
                if (editing[key]?.ToString() is { Length: > 0 } f)
                {
                    tracking.Add(f);
                }
            }
        }

        foreach (JsonObject field in (layer["fields"] as JsonArray ?? []).OfType<JsonObject>())
        {
            string name = field["name"]?.ToString() ?? string.Empty;
            string type = field["type"]?.ToString() ?? string.Empty;

            if (name.Length == 0 || SkippedFieldTypes.Contains(type) || tracking.Contains(name)
                || field["editable"]?.GetValueKind() == JsonValueKind.False)
            {
                continue;
            }

            if (questions.Count >= MostDerivedQuestions)
            {
                left.Add($"{name}: a form made from a layer has at most {MostDerivedQuestions} questions.");
                continue;
            }

            string label = field["alias"]?.ToString() is { Length: > 0 } alias ? alias : name;
            bool required = field["nullable"]?.GetValueKind() == JsonValueKind.False;
            List<(string, string)> coded = (field["domain"]?["codedValues"] as JsonArray ?? [])
                .OfType<JsonObject>()
                .Select(v => (v["code"]?.ToString() ?? string.Empty, v["name"]?.ToString() ?? v["code"]?.ToString() ?? string.Empty))
                .Where(v => v.Item1.Length > 0)
                .ToList();

            string? question = coded.Count > 0 && type is "esriFieldTypeString" or "esriFieldTypeSmallInteger" or "esriFieldTypeInteger"
                ? "select_one"
                : type switch
                {
                    "esriFieldTypeString" => "text",
                    "esriFieldTypeSmallInteger" or "esriFieldTypeInteger" or "esriFieldTypeBigInteger" => "integer",
                    "esriFieldTypeDouble" or "esriFieldTypeSingle" => "decimal",
                    "esriFieldTypeDate" => "dateTime",
                    "esriFieldTypeDateOnly" => "date",
                    _ => null,
                };

            if (question is null)
            {
                left.Add($"{name}: a {type} field has no question that writes it.");
                continue;
            }

            questions.Add(new FormQuestionSpec(question, name, label, required, null, coded));
        }

        return (questions, left);
    }

    /// <summary>The XLSForm model POST <c>/admin/forms</c> takes: survey, choices and settings sheets.</summary>
    internal static JsonObject Model(string title, IReadOnlyList<FormQuestionSpec> questions, string? submission)
    {
        JsonArray survey = [];
        JsonArray choices = [];

        foreach (FormQuestionSpec q in questions)
        {
            string type = q.Type;

            if (q.Type is "select_one" or "select_multiple")
            {
                string list = $"{q.Name}_list";
                type = $"{q.Type} {list}";

                foreach ((string name, string label) in q.Choices)
                {
                    choices.Add(new JsonArray(list, name, label));
                }
            }

            survey.Add(new JsonArray(type, q.Name, q.Label, q.Required ? "yes" : string.Empty, q.Hint ?? string.Empty));
        }

        JsonArray sheets =
        [
            new JsonObject { ["name"] = "survey", ["columns"] = new JsonArray("type", "name", "label", "required", "hint"), ["rows"] = survey },
        ];

        if (choices.Count > 0)
        {
            sheets.Add(new JsonObject { ["name"] = "choices", ["columns"] = new JsonArray("list_name", "name", "label"), ["rows"] = choices });
        }

        JsonArray settings = submission is null ? new JsonArray("form_title") : new JsonArray("form_title", "submission_url");
        JsonArray values = submission is null ? new JsonArray(title) : new JsonArray(title, submission);
        sheets.Add(new JsonObject { ["name"] = "settings", ["columns"] = settings, ["rows"] = new JsonArray(values) });

        return new JsonObject { ["format"] = "xlsform/1", ["sheets"] = sheets };
    }
}
