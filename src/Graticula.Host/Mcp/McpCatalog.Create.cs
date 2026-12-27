using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Threading;
using System.Threading.Tasks;
using Graticula.Platform.Identity;

namespace Graticula.Host.Mcp;

/// <summary>
/// Tools that make an item — a form, a web map, a dashboard — each with the REST call Studio's own screen makes, as the
/// caller (ADR-345). They make the item private to its maker; sharing it is <c>share_item</c>'s, and a form is published
/// only when asked.
/// </summary>
internal static partial class McpCatalog
{
    /// <summary>The most questions a form made from a layer is given — one per field, so a wide table is cut, and said.</summary>
    public const int MostDerivedQuestions = 100;

    /// <summary>The most layers one web map is made with.</summary>
    public const int MostMapLayers = 25;

    private static readonly string[] SkippedFieldTypes =
        ["esriFieldTypeOID", "esriFieldTypeGlobalID", "esriFieldTypeGeometry"];

    private static readonly string[] Prefixes =
        ["yotta:Y:1", "zeta:Z:1", "exa:E:1", "peta:P:1", "tera:T:1", "giga:G:1", "mega:M:1", "kilo:k:1", "base::1", "deci:d:0", "centi:c:0", "milli:m:0", "micro:µ:0", "nano:n:0"];

    private static List<McpTool> BuildCreate() =>
    [
        new("create_form", "Create a form",
            "Makes a form (Survey123-style XLSForm) as a new item, private to you. Name a layer and every editable field becomes a question, "
            + "with a location question for its geometry and a choice list for a coded-value domain, and answers are written to that layer when it is published. "
            + "Or pass 'questions' to write the form yourself, or 'model' for the whole XLSForm. With publish true it is published at once, which needs the privilege to publish.",
            McpTiers.Edit, new McpAnnotations(false, false, false),
            new Schema()
                .Text("title", "The form's title.", required: true)
                .Text("service", "A hosted feature service as folder/name (list_services) whose layer the answers are written to.")
                .Integer("layer", "The layer's id in that service (describe_service). Default 0.")
                .Objects("questions", "The questions, in order. With a layer, each name must be one of its fields.", QuestionShape())
                .Json("model", "The whole form as {format: \"xlsform/1\", sheets: [{name, columns, rows}]}; overrides 'questions'.")
                .Flag("publish", "Publish it after making it. Default false: it is published from its page in Studio.")
                .Build(),
            c => c.HoldsAny(Privilege.ContentCreate), CreateFormAsync),

        new("create_web_map", "Create a web map",
            "Makes a web map as a new item, private to you, with the layers named and a pop-up on each from its fields, over OpenStreetMap. "
            + "Or pass 'document' for the whole web map JSON.",
            McpTiers.Edit, new McpAnnotations(false, false, false),
            new Schema()
                .Text("title", "The map's title.", required: true)
                .Text("snippet", "A line on what the map shows.")
                .Texts("layers", "Its layers, top first: a service as folder/name for all its layers, or folder/name/{layer id} for one.")
                .Json("document", "The whole web map document (operationalLayers, baseMap, spatialReference); overrides 'layers'.")
                .Build(),
            c => c.HoldsAny(Privilege.ContentCreate), CreateWebMapAsync),

        new("create_dashboard", "Create a dashboard",
            "Makes a dashboard as a new item, private to you, with its title in the header. Send 'widgets' to fill it (the same objects as update_dashboard's addWidgets: "
            + WidgetKinds + "), and the server writes each in the shape Studio's designer writes, lays them out in rows and wires each selector to the widgets and map layers that read its layer. "
            + "Read 'notes' in the answer: a field that is mostly empty, a group field it chose for you, a selector with nothing to filter. "
            + "Sent with neither, the dashboard is empty, to be laid out in Studio's designer; 'document' is ArcGIS Dashboards' whole JSON instead, which is not checked beyond being an object.",
            McpTiers.Edit, new McpAnnotations(false, false, false),
            new Schema()
                .Text("title", "The dashboard's title.", required: true)
                .Text("snippet", "A line on what it shows.")
                .Objects("widgets", "Widgets to put in it.", WidgetShape())
                .Json("document", "The whole dashboard (desktopView with widgets and layout); not with 'widgets'.")
                .Build(),
            c => c.HoldsAny(Privilege.ContentCreate), CreateDashboardAsync),
    ];

    /// <summary>One question of a form, as <c>create_form</c> and <c>update_form</c> take it.</summary>
    private static Schema QuestionShape() => new Schema()
        .Text("type", "Its XLSForm type.", true, "text", "integer", "decimal", "date", "dateTime", "select_one", "select_multiple", "geopoint", "geotrace", "geoshape", "note", "image")
        .Text("name", "Its name: the field it is stored in.", required: true)
        .Text("label", "What it asks. Default its name.")
        .Flag("required", "Whether it must be answered.")
        .Text("hint", "A hint under it.")
        .Objects("choices", "For select_one and select_multiple, what to choose from.", ChoiceShape());

    private static Schema ChoiceShape() => new Schema()
        .Text("name", "The value stored.", required: true)
        .Text("label", "What is shown. Default its name.");

    // ------------------------------------------------------------------------------------------------------- form

    private static async Task<McpToolResult> CreateFormAsync(McpToolContext c, CancellationToken t)
    {
        JsonObject a = c.Arguments;
        string title = a.Required("title").Trim();
        string? service = a.Optional("service") is { Length: > 0 } s ? Service(s) : null;
        int layer = a.Integer("layer") ?? 0;
        string? submission = null;
        JsonObject? fields = null;
        List<string> said = [];

        if (service is not null)
        {
            if (c.Origin is null)
            {
                return McpToolResult.Bad("This server's address is not known here, so a form cannot name a layer to write to.");
            }

            RestAnswer described = await c.Rest.SendAsync(new RestRequest("GET", $"/rest/services/{service}/FeatureServer/{layer}", F()), t).ConfigureAwait(false);

            if (described.Refused || described.Json is not JsonObject json || json["error"] is not null)
            {
                return McpToolResult.Refused(described, $"{service}/{layer}");
            }

            fields = json;
            submission = $"{c.Origin}/rest/services/{service}/FeatureServer/{layer}";
        }

        JsonObject model;

        if (a["model"] is JsonObject whole)
        {
            model = (JsonObject)whole.DeepClone();
        }
        else if (a["questions"] is JsonArray questions)
        {
            model = FormModel(title, Questions(questions), submission);
        }
        else if (fields is not null)
        {
            (IReadOnlyList<FormQuestionSpec> derived, IReadOnlyList<string> left) = QuestionsOf(fields);
            model = FormModel(title, derived, submission);
            said.AddRange(left);
        }
        else
        {
            throw new McpArgumentException("Say what the form asks: name a layer ('service' and 'layer'), or pass 'questions' or 'model'.");
        }

        RestAnswer made = await c.Rest.SendAsync(
            new RestRequest("POST", "/admin/forms", Json: new JsonObject { ["title"] = title, ["model"] = model }.ToJsonString()), t).ConfigureAwait(false);

        if (made.Refused || made.Json is not JsonObject answer || answer["id"]?.ToString() is not { Length: > 0 } id)
        {
            return McpToolResult.Refused(made, title);
        }

        JsonObject result = new()
        {
            ["id"] = id,
            ["title"] = title,
            ["questions"] = (model["sheets"] as JsonArray)?.OfType<JsonObject>().FirstOrDefault(sh => sh["name"]?.ToString() == "survey")?["rows"]?.AsArray().Count,
            ["writesTo"] = submission,
            ["page"] = $"{c.Origin}/studio/#/item/{id}",
            ["notices"] = answer["notices"]?.DeepClone(),
        };

        if (said.Count > 0)
        {
            result["leftOut"] = new JsonArray([.. said.Select(x => (JsonNode)x)]);
        }

        if (a.Flag("publish") == true)
        {
            RestAnswer published = await c.Rest.SendAsync(new RestRequest("POST", $"/admin/forms/{Uri.EscapeDataString(id)}/publish", Json: "{}"), t).ConfigureAwait(false);
            result["published"] = !published.Refused && published.Json?["error"] is null;

            if (published.Refused || published.Json?["error"] is not null)
            {
                result["publishing"] = published.Json?.DeepClone() ?? Message(published);
            }
        }
        else
        {
            result["published"] = false;
        }

        return McpToolResult.Ok(result, id, made.Status);
    }

    /// <summary>One question as the tool writes it into the survey sheet.</summary>
    /// <param name="Type">Its XLSForm type, without a list name.</param>
    /// <param name="Name">Its name, the field it is stored in.</param>
    /// <param name="Label">What it asks.</param>
    /// <param name="Required">Whether it must be answered.</param>
    /// <param name="Hint">A hint, or null.</param>
    /// <param name="Choices">For a select, its choices as (name, label).</param>
    internal sealed record FormQuestionSpec(string Type, string Name, string Label, bool Required, string? Hint, IReadOnlyList<(string Name, string Label)> Choices);

    /// <summary>The questions a model wrote, read and checked enough to be put into sheets.</summary>
    internal static IReadOnlyList<FormQuestionSpec> Questions(JsonArray questions)
    {
        List<FormQuestionSpec> read = [];

        foreach (JsonNode? node in questions)
        {
            if (node.ObjectOrNull() is not { } q)
            {
                throw new McpArgumentException("Each question is an object {type, name, label}.");
            }

            string type = q.Required("type").Trim();
            string name = q.Required("name").Trim();
            string label = q.Optional("label") ?? name;
            List<(string, string)> choices = [];

            if (q["choices"] is JsonArray list)
            {
                foreach (JsonNode? choice in list)
                {
                    choices.Add((choice.ObjectOrNull() ?? choice) switch
                    {
                        JsonObject o => (o.Required("name"), o.Optional("label") ?? o.Required("name")),
                        JsonValue v when v.TryGetValue(out string? text) => (text, text),
                        _ => throw new McpArgumentException($"A choice of '{name}' is neither {{name, label}} nor a string."),
                    });
                }
            }

            if (type is "select_one" or "select_multiple" && choices.Count == 0)
            {
                throw new McpArgumentException($"'{name}' is a {type} and has no choices.");
            }

            read.Add(new FormQuestionSpec(type, name, label, q.Flag("required") == true, q.Optional("hint"), choices));
        }

        return read.Count > 0 ? read : throw new McpArgumentException("'questions' is empty.");
    }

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
            var other => throw new McpArgumentException($"The layer's geometry is {other}, which a form has no question for; name a point, line or polygon layer, or a table."),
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
    internal static JsonObject FormModel(string title, IReadOnlyList<FormQuestionSpec> questions, string? submission)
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

    // ------------------------------------------------------------------------------------------------------- web map

    private static async Task<McpToolResult> CreateWebMapAsync(McpToolContext c, CancellationToken t)
    {
        JsonObject a = c.Arguments;
        string title = a.Required("title").Trim();
        JsonObject document;

        if (a["document"] is JsonObject whole)
        {
            document = (JsonObject)whole.DeepClone();
        }
        else
        {
            IReadOnlyList<string> named = a.Texts("layers") ?? [];

            if (named.Count > 0 && c.Origin is null)
            {
                return McpToolResult.Bad("This server's address is not known here, so a map cannot name its layers.");
            }

            (List<JsonObject>? resolved, McpToolResult? failure) = await OperationalLayersAsync(c, named, t).ConfigureAwait(false);

            if (failure is not null)
            {
                return failure;
            }

            // Top first as it was named, which is the last in operationalLayers (ArcGIS draws the list bottom up).
            JsonArray operational = [];

            foreach (JsonObject one in resolved!)
            {
                operational.Insert(0, one);
            }

            document = WebMapDocument(operational);
        }

        JsonObject body = new()
        {
            ["title"] = title,
            ["snippet"] = a.Optional("snippet"),
            ["sharing"] = "private",
            ["document"] = document,
        };

        RestAnswer made = await c.Rest.SendAsync(new RestRequest("POST", "/content/webmaps", Json: body.ToJsonString()), t).ConfigureAwait(false);

        if (made.Refused || made.Json is not JsonObject answer)
        {
            return McpToolResult.Refused(made, title);
        }

        string? madeId = answer["id"]?.ToString();
        JsonObject result = new()
        {
            ["id"] = madeId,
            ["title"] = title,
            ["layers"] = (document["operationalLayers"] as JsonArray)?.Count ?? 0,
            ["page"] = madeId is null ? null : $"{c.Origin}/studio/#/item/{madeId}",
        };

        return McpToolResult.Ok(result, madeId, made.Status);
    }

    /// <summary>
    /// The operational layers a list of services names — a service as folder/name for all its layers, or folder/name/{id} for
    /// one — each read as the caller, in the order named (ADR-345, and ADR-347 for a map that is changed).
    /// </summary>
    internal static async Task<(List<JsonObject>? Layers, McpToolResult? Failure)> OperationalLayersAsync(
        McpToolContext c, IReadOnlyList<string> named, CancellationToken t)
    {
        List<JsonObject> operational = [];

        foreach (string one in named)
        {
            (string service, int? only) = ServiceAndLayer(one);
            IReadOnlyList<int> ids;

            if (only is { } single)
            {
                ids = [single];
            }
            else
            {
                RestAnswer listed = await c.Rest.SendAsync(new RestRequest("GET", $"/rest/services/{service}/FeatureServer", F()), t).ConfigureAwait(false);

                if (listed.Refused || listed.Json?["error"] is not null)
                {
                    return (null, McpToolResult.Refused(listed, service));
                }

                ids = [.. (listed.Json?["layers"] as JsonArray ?? []).OfType<JsonObject>()
                    .Select(l => l["id"]?.GetValue<int>() ?? -1).Where(i => i >= 0)];
            }

            foreach (int id in ids)
            {
                if (operational.Count >= MostMapLayers)
                {
                    throw new McpArgumentException($"A map made here has at most {MostMapLayers} layers.");
                }

                RestAnswer layer = await c.Rest.SendAsync(new RestRequest("GET", $"/rest/services/{service}/FeatureServer/{id}", F()), t).ConfigureAwait(false);

                if (layer.Refused || layer.Json is not JsonObject json || json["error"] is not null)
                {
                    return (null, McpToolResult.Refused(layer, $"{service}/{id}"));
                }

                operational.Add(OperationalLayer(json, $"{c.Origin}/rest/services/{service}/FeatureServer/{id}"));
            }
        }

        return (operational, null);
    }

    /// <summary>A service as folder/name with an optional trailing layer id.</summary>
    internal static (string Service, int? Layer) ServiceAndLayer(string named)
    {
        string[] parts = named.Trim().Trim('/').Split('/');

        if (parts.Length >= 2 && int.TryParse(parts[^1], NumberStyles.None, CultureInfo.InvariantCulture, out int layer))
        {
            return (Service(string.Join('/', parts[..^1])), layer);
        }

        return (Service(named), null);
    }

    /// <summary>A feature layer as a web map names it, with a pop-up from its fields — what Studio's map writes (webmap.js).</summary>
    internal static JsonObject OperationalLayer(JsonObject layer, string url)
    {
        string title = layer["name"]?.ToString() ?? url;
        string display = layer["displayField"]?.ToString() is { Length: > 0 } d ? $"{{{d}}}" : title;
        JsonArray infos = [];

        foreach (JsonObject field in (layer["fields"] as JsonArray ?? []).OfType<JsonObject>())
        {
            string type = field["type"]?.ToString() ?? string.Empty;

            if (type is "esriFieldTypeGeometry" or "esriFieldTypeBlob" or "esriFieldTypeRaster" or "esriFieldTypeXML")
            {
                continue;
            }

            string name = field["name"]?.ToString() ?? string.Empty;
            infos.Add(new JsonObject
            {
                ["fieldName"] = name,
                ["label"] = field["alias"]?.ToString() is { Length: > 0 } alias ? alias : name,
                ["visible"] = type is not ("esriFieldTypeOID" or "esriFieldTypeGlobalID"),
                ["isEditable"] = field["editable"]?.GetValueKind() != JsonValueKind.False && type is not ("esriFieldTypeOID" or "esriFieldTypeGlobalID"),
            });
        }

        return new JsonObject
        {
            ["id"] = $"layer_{Guid.NewGuid():N}"[..20],
            ["layerType"] = "ArcGISFeatureLayer",
            ["url"] = url,
            ["title"] = title,
            ["visibility"] = true,
            ["opacity"] = 1,
            ["popupInfo"] = new JsonObject
            {
                ["title"] = display,
                ["showAttachments"] = true,
                ["fieldInfos"] = infos,
            },
        };
    }

    /// <summary>An empty web map over OpenStreetMap with these layers, as Studio's new map is (webmap.js wmEmptyDocument).</summary>
    internal static JsonObject WebMapDocument(JsonArray operational) => new()
    {
        ["operationalLayers"] = operational,
        ["baseMap"] = OsmBaseMap(),
        ["spatialReference"] = new JsonObject { ["wkid"] = 102100, ["latestWkid"] = 3857 },
        ["authoringApp"] = "Graticula",
        ["authoringAppVersion"] = "1",
        ["version"] = "2.31",
    };

    /// <summary>OpenStreetMap as a web map's basemap (webmap.js wmBaseMapJson).</summary>
    internal static JsonObject OsmBaseMap() => new()
    {
        ["baseMapLayers"] = new JsonArray(new JsonObject
        {
            ["id"] = "OpenStreetMap",
            ["layerType"] = "OpenStreetMap",
            ["title"] = "OpenStreetMap",
            ["visibility"] = true,
            ["opacity"] = 1,
        }),
        ["title"] = "OpenStreetMap",
    };

    // ------------------------------------------------------------------------------------------------------- dashboard

    private static async Task<McpToolResult> CreateDashboardAsync(McpToolContext c, CancellationToken t)
    {
        JsonObject a = c.Arguments;
        string title = a.Required("title").Trim();

        if (c.Caller.Name is not { Length: > 0 } me)
        {
            return McpToolResult.Bad("Sign in to make a dashboard: an item has an owner.");
        }

        if (a["document"] is not null && a["widgets"] is not null)
        {
            throw new McpArgumentException("'document' is the whole dashboard; send 'widgets' without it.");
        }

        if (a["widgets"] is not null && a["widgets"] is not JsonArray)
        {
            throw new McpArgumentException("'widgets' is a list of widget objects.");
        }

        JsonObject document = a["document"] is JsonObject whole ? (JsonObject)whole.DeepClone() : BlankDashboard(title);
        List<string> notes = [];
        List<string> changed = [];

        // Built before the item is made, so a widget that cannot be made leaves no half-made dashboard behind.
        if (await AddWidgetsAsync(c, document, a["widgets"] as JsonArray, "widgets", notes, changed, t).ConfigureAwait(false) is { } bad)
        {
            return bad;
        }

        Dictionary<string, string> form = F();
        form["type"] = "Dashboard";
        form["title"] = title;
        form["typeKeywords"] = "Dashboard,Operations Dashboard,ArcGIS Dashboards";
        form["text"] = document.ToJsonString();

        if (a.Optional("snippet") is { Length: > 0 } snippet)
        {
            form["snippet"] = snippet;
        }

        RestAnswer made = await c.Rest.SendAsync(
            new RestRequest("POST", $"/sharing/rest/content/users/{Uri.EscapeDataString(me)}/addItem", Form: form), t).ConfigureAwait(false);

        if (made.Refused || made.Json is not JsonObject answer || answer["error"] is not null || answer["id"]?.ToString() is not { Length: > 0 } id)
        {
            return McpToolResult.Refused(made, title);
        }

        JsonObject result = new()
        {
            ["id"] = id,
            ["title"] = title,
            ["designer"] = $"{c.Origin}/studio/dashboard.html?id={id}#mode=edit",
        };

        if (changed.Count > 0)
        {
            result["widgets"] = new JsonArray([.. AllWidgets(document).Select(w => (JsonNode)new JsonObject
            {
                ["id"] = w["id"]?.DeepClone(),
                ["type"] = w["type"]?.DeepClone(),
                ["name"] = w["name"]?.DeepClone(),
            })]);
        }

        if (notes.Count > 0)
        {
            result["notes"] = new JsonArray([.. notes.Select(x => (JsonNode)x)]);
        }

        return McpToolResult.Ok(result, id, made.Status);
    }

    /// <summary>The current family's empty dashboard, as Studio's designer saves one (dashboard-core.js blankDashboard).</summary>
    internal static JsonObject BlankDashboard(string title) => new()
    {
        ["version"] = "4.30.0",
        ["authoringApp"] = "Graticula Studio",
        ["authoringAppVersion"] = "1",
        ["maxPaginationRecords"] = 50000,
        ["maxChartRecords"] = 10000,
        ["timeZone"] = "system",
        ["theme"] = new JsonObject { ["type"] = "defined", ["id"] = "light" },
        ["numberPrefixOverrides"] = new JsonArray([.. Prefixes.Select(p => p.Split(':')).Select(p => (JsonNode)new JsonObject
        {
            ["key"] = p[0],
            ["symbol"] = p[1],
            ["enabled"] = p[2] == "1",
        })]),
        ["desktopView"] = new JsonObject
        {
            ["type"] = "desktop",
            ["header"] = new JsonObject
            {
                ["type"] = "header",
                ["title"] = title,
                ["logoSize"] = "small",
                ["showSignOutMenu"] = false,
                ["selectors"] = new JsonArray(),
            },
            ["widgets"] = new JsonArray(),
            ["layout"] = new JsonObject
            {
                ["type"] = "dockingLayout",
                ["rootElement"] = new JsonObject
                {
                    ["type"] = "stackLayoutElement",
                    ["id"] = Guid.NewGuid().ToString(),
                    ["orientation"] = "col",
                    ["width"] = 1,
                    ["height"] = 1,
                    ["elements"] = new JsonArray(),
                },
            },
            ["settings"] = new JsonObject { ["allowElementResizing"] = false, ["allowElementExpansion"] = true, ["allowReset"] = false },
        },
    };
}
