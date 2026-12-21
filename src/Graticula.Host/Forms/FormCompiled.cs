using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json.Nodes;

namespace Graticula.Host.Forms;

/// <summary>
/// A checked form as the client reads it: questions, groups and repeats as a tree, choice lists, languages, settings.
/// </summary>
/// <remarks>
/// <b>Worked out here, once.</b> The client is sent this rather than the model's sheets, so it never reads XLSForm's
/// columns or aliases (<c>select one</c>, <c>begin_group</c>, <c>readonly</c>) and cannot read them differently from
/// the checker. Expressions are passed as written: evaluating them is the client's (ADR-287 §5.9 (i)).
/// </remarks>
public static class FormCompiled
{
    /// <summary>The client's JSON of a definition.</summary>
    /// <param name="definition">The checked form.</param>
    /// <param name="geocoders">
    /// The GeocodeServer address each address question searches with, for the person the form is sent to (ADR-362 §5.16):
    /// by locator id, and under the empty key the organization's default; a missing or null entry is no locator, and the
    /// question is then a plain text box. Worked out where the request is, since it depends on who asks.
    /// </param>
    public static JsonObject Json(FormDefinition definition, IReadOnlyDictionary<string, string?>? geocoders = null)
    {
        ArgumentNullException.ThrowIfNull(definition);
        Func<FormQuestion, string?> geocoder = q => q.Geocodes && geocoders is not null ? geocoders.GetValueOrDefault(q.Locator ?? string.Empty) : null;

        return new JsonObject
        {
            ["format"] = "graticula-form/1",
            ["title"] = definition.Settings.Title,
            ["formId"] = definition.Settings.FormId,
            ["version"] = definition.Settings.Version,
            ["defaultLanguage"] = definition.Settings.DefaultLanguage,
            ["languages"] = Strings(definition.Languages),
            ["pages"] = definition.Settings.Pages,
            ["instanceName"] = definition.Settings.InstanceName,
            ["basemap"] = definition.Settings.Basemap,
            ["thankYou"] = definition.Settings.ThankYou,
            ["redirect"] = definition.Settings.Redirect,
            ["grid"] = definition.Settings.Grid,
            ["appearance"] = Appearance(definition.Settings.Appearance),
            ["root"] = Table(definition.Root, geocoder),
            ["choices"] = new JsonObject([.. definition.ChoiceLists.Select(list => KeyValuePair.Create(list.Key, (JsonNode?)new JsonArray(
                [.. list.Value.Select(c => (JsonNode)new JsonObject
                {
                    ["name"] = c.Name,
                    ["labels"] = Texts(c.Labels),
                    ["images"] = Texts(c.Images),
                    ["audio"] = c.Audio.Count > 0 ? Texts(c.Audio) : null,
                    ["filters"] = Texts(c.Filters),
                    ["auto"] = c.Automatic ? true : null,
                })])))]),
        };
    }

    private static JsonObject Table(FormTable table, Func<FormQuestion, string?> geocoder) => new()
    {
        ["kind"] = "repeat",
        ["name"] = table.Name,
        ["labels"] = Texts(table.Label ?? new Dictionary<string, string>()),
        ["relevant"] = table.Relevant,
        ["repeatCount"] = table.RepeatCount,
        ["appearance"] = Strings(table.Appearance),
        ["parameters"] = new JsonObject { ["allowAdds"] = table.AllowAdds, ["allowUpdates"] = table.AllowUpdates },
        ["body"] = Body(table.Body, geocoder),
    };

    private static JsonArray Body(IReadOnlyList<object> body, Func<FormQuestion, string?> geocoder) => new([.. body.Select(node => (JsonNode)(node switch
    {
        FormQuestion q => Question(q, geocoder(q)),
        FormGroup g => new JsonObject
        {
            ["kind"] = "group",
            ["name"] = g.Name,
            ["labels"] = Texts(g.Labels),
            ["relevant"] = g.Relevant,
            ["appearance"] = Strings(g.Appearance),
            ["body"] = Body(g.Body, geocoder),
        },
        FormTable t => Table(t, geocoder),
        _ => throw new InvalidOperationException($"A form body holds questions, groups and repeats, not {node.GetType().Name}."),
    }))]);

    private static JsonObject Question(FormQuestion q, string? geocoder) => new()
    {
        ["kind"] = "question",
        ["name"] = q.Name,
        ["type"] = q.Type,
        ["list"] = FormCatalog.ListTypes.Contains(q.Type) ? q.Argument : null,
        ["file"] = q.Type.EndsWith("_from_file", StringComparison.Ordinal) ? q.Argument : null,
        ["labels"] = Texts(q.Labels),
        ["hints"] = Texts(q.Hints),
        ["guidanceHints"] = Texts(q.GuidanceHints),
        ["images"] = Texts(q.Images),
        ["requiredMessages"] = Texts(q.RequiredMessages),
        ["constraintMessages"] = Texts(q.ConstraintMessages),
        ["required"] = q.Required,
        ["relevant"] = q.Relevant,
        ["constraint"] = q.Constraint,
        ["calculation"] = q.Calculation,
        ["default"] = q.Default,
        ["readOnly"] = q.ReadOnly,
        ["choiceFilter"] = q.ChoiceFilter,
        ["appearance"] = Strings([.. q.Appearance.Select(a => a.ToLowerInvariant())]),
        ["parameters"] = Texts(q.Parameters),
        ["visible"] = q.Visible,
        ["accuracyThreshold"] = q.AccuracyThreshold,
        ["accept"] = q.Accept,
        ["calculationMode"] = q.CalculationMode,
        ["inputMask"] = q.InputMask,
        ["warning"] = q.Warning,
        ["warningMessages"] = q.WarningMessages.Count > 0 ? Texts(q.WarningMessages) : null,
        ["audio"] = q.Audio.Count > 0 ? Texts(q.Audio) : null,
        ["maxDuration"] = q.MaxDuration,
        // ADR-362 §5.16: where an address question's suggestions come from, or null for a plain text box.
        ["geocoder"] = geocoder,
        ["search"] = q.Search is { } s ? new JsonObject
        {
            ["table"] = s.Table,
            ["file"] = s.File,
            ["url"] = s.Url,
            ["query"] = new JsonObject([.. s.Query.Select(p => KeyValuePair.Create(p.Key, (JsonNode?)JsonValue.Create(p.Value)))]),
            ["type"] = s.SearchType,
            ["column"] = s.SearchColumn,
            ["text"] = s.SearchText,
            ["filterColumn"] = s.FilterColumn,
            ["filterText"] = s.FilterText,
        } : null,
    };

    /// <summary>A form's appearance for its page (ADR-362 §5.1), or null when it sets none.</summary>
    private static JsonObject? Appearance(FormAppearance a) => a == FormAppearance.None ? null : new JsonObject
    {
        ["description"] = a.Description,
        ["footer"] = a.Footer,
        ["headerImage"] = a.HeaderImage,
        ["headerColor"] = a.HeaderColour,
        ["headerTextColor"] = a.HeaderTextColour,
        ["accentColor"] = a.AccentColour,
        ["pageColor"] = a.PageColour,
        ["pageImage"] = a.PageImage,
        ["inputColor"] = a.InputColour,
        ["inputTextColor"] = a.InputTextColour,
        ["autoReload"] = a.AutoReload,
    };

    private static JsonArray Strings(IEnumerable<string> items) => new([.. items.Select(i => (JsonNode?)JsonValue.Create(i))]);

    private static JsonObject Texts(IReadOnlyDictionary<string, string> texts) =>
        new([.. texts.Select(t => KeyValuePair.Create(t.Key, (JsonNode?)JsonValue.Create(t.Value)))]);
}
