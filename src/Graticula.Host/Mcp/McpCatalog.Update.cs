using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Threading;
using System.Threading.Tasks;

namespace Graticula.Host.Mcp;

/// <summary>
/// Tools that change an item that exists — its details, a web map's layers, a form's questions, a dashboard's widgets —
/// each by the REST call Studio's own screen makes, as the caller (ADR-347). The owner-or-administrator rule is REST's.
/// </summary>
/// <remarks>
/// <para>
/// <b>The undo contract.</b> Every one of these tools answers with <c>before</c>: an object that, sent back to the same
/// tool as its arguments, puts the item as it was. <c>update_item</c> answers the old values of the fields it was given;
/// <c>update_web_map</c> and <c>update_dashboard</c> the whole document as <c>document</c>; <c>update_form</c> the whole
/// model as <c>model</c>. The assistant's <i>Undo</i> is a call of that kind (ADR-346), so it is a promise the tests keep.
/// </para>
/// </remarks>
internal static partial class McpCatalog
{
    private const string UndoSentence = " The answer carries 'before': send it back to this tool as it is, and the item is put as it was.";

    private static readonly string[] ItemTextFields = ["title", "snippet", "description", "accessInformation", "licenseInfo"];

    private static List<McpTool> BuildUpdate() =>
    [
        new("update_item", "Change an item's details",
            "Changes the details of an item you may edit (its owner, or an administrator): title, snippet (summary), description, tags (replaces them all), accessInformation (credits) and licenseInfo (terms of use). "
            + "Only what you send is changed; an empty string clears a text. Which of them an item keeps is the portal's: a service keeps one text for snippet and description, and credits are a service's only — a field the item does not keep is refused and nothing is changed."
            + UndoSentence,
            McpTiers.Edit, new McpAnnotations(false, false, true),
            new Schema()
                .Text("id", "The item's id (32 hexadecimal characters).", required: true)
                .Text("title", "The new title.")
                .Text("snippet", "The new summary line.")
                .Text("description", "The new description.")
                .Texts("tags", "The new tags, which replace all the item's tags; an empty list removes them.")
                .Text("accessInformation", "The new credits.")
                .Text("licenseInfo", "The new terms of use.")
                .Build(),
            c => !c.Anonymous, UpdateItemAsync),

        new("update_web_map", "Change a web map",
            "Changes a web map you may edit. Add layers ('addLayers', each folder/name for all its layers or folder/name/{layer id}), then say what to do to one layer with 'layer' (its id in the map, or its title): "
            + "remove it, move it, set its visibility, opacity, title, filter (a where clause), renderer (drawingInfo.renderer: simple, uniqueValue or classBreaks), popupInfo or labelingInfo. 'basemap' sets the basemap, or 'document' replaces the whole web map JSON (alone). "
            + "The map is saved as Studio's map screen saves it; its title, summary and sharing are kept. Use update_item for the title and summary." + UndoSentence + " Restore: update_web_map with {id, document: before.document}.",
            McpTiers.Edit, new McpAnnotations(false, false, false),
            new Schema()
                .Text("id", "The web map's id.", required: true)
                .Texts("addLayers", "Layers to add on top of the map, top first: a service as folder/name for all its layers, or folder/name/{layer id} for one.")
                .Text("layer", "The layer the next arguments act on: its id in the map's document, or its title.")
                .Flag("remove", "Remove that layer from the map.")
                .Text("position", "Move that layer: top, bottom, up, down, or a number counting from the top (0 is the top).")
                .Flag("visible", "Show or hide that layer.")
                .Number("opacity", "That layer's opacity, 0 (clear) to 1 (opaque).")
                .Text("layerTitle", "That layer's title in this map.")
                .Text("filter", "A where clause the layer is drawn with, e.g. \"status = 'open'\"; an empty string clears it.")
                .Json("renderer", "That layer's renderer, the object drawingInfo.renderer holds: {type: \"simple\", symbol} or {type: \"uniqueValue\", field1, uniqueValueInfos} or {type: \"classBreaks\", field, classBreakInfos}.", "object")
                .Json("popupInfo", "That layer's pop-up, as ArcGIS's popupInfo.", "object")
                .Json("labelingInfo", "That layer's labels, as ArcGIS's labelingInfo (a list); an empty list removes them.", "array")
                .Text("basemap", "The basemap.", false, "osm", "none")
                .Json("document", "The whole web map document, replacing what is there; send it alone.", "object")
                .Build(),
            c => !c.Anonymous, UpdateWebMapAsync),

        new("update_form", "Change a form",
            "Changes a form (Survey123-style XLSForm) you may edit: add questions ('addQuestions', the shape create_form's questions take), remove questions by name ('removeQuestions'), or change a question ('changeQuestions': {name, label?, required?, hint?, choices?}). "
            + "Or 'model' replaces the whole XLSForm (alone). The change is saved as the form designer saves it. A form that is published is saved as a draft: the form people fill in does not change until the form is published again from its page in Studio, and the answer says so — this tool never publishes."
            + UndoSentence + " Restore: update_form with {id, model: before.model}.",
            McpTiers.Edit, new McpAnnotations(false, false, false),
            new Schema()
                .Text("id", "The form's item id.", required: true)
                .Json("addQuestions", "Questions to add, each {type, name, label, required?, hint?, choices?} as create_form's; a name already in the form is refused.", "array")
                .Text("after", "The name of the question the added ones follow. Default: the end of the form.")
                .Texts("removeQuestions", "Names of the questions to remove (and their choice lists when no other question uses them).")
                .Json("changeQuestions", "Questions to change, each {name, label?, required?, hint?, choices?}; choices replaces a select question's choices.", "array")
                .Json("model", "The whole form as {format: \"xlsform/1\", sheets: [...]}, replacing what is there; send it alone.", "object")
                .Build(),
            c => !c.Anonymous, UpdateFormAsync),

        new("update_dashboard", "Change a dashboard",
            "Changes a dashboard you may edit: add widgets ('addWidgets', each {type: " + McpCatalog.WidgetKinds + ", ...}), remove widgets by id ('removeWidgets'), or 'document' replaces the whole dashboard JSON (alone). "
            + "A widget is written in the shape Studio's dashboard designer writes; its layer is named as folder/name/{layer id}. Without 'nextTo' widgets are laid out in rows: figures and controls (indicator, gauge, text, selectors) four to a short row, the rest three to a row, a map taking two places. "
            + "A selector filters every other widget, and every map layer, that reads its layer; a legend shows the first map. A chart or category selector without 'groupBy' gets a field with 2 to 25 values that is mostly filled. Read 'notes' in the answer before you report. "
            + "The dashboard is saved through the item's update, as the designer saves it." + UndoSentence + " Restore: update_dashboard with {id, document: before.document}.",
            McpTiers.Edit, new McpAnnotations(false, false, false),
            new Schema()
                .Text("id", "The dashboard's item id.", required: true)
                .Json("addWidgets", "Widgets to add, each {type: indicator|gauge|chart|list|table|details|map|legend|text|embed|categorySelector|numberSelector|dateSelector, name?, caption?, "
                    + "layer?: \"folder/name/{layer id}\" (the data of every kind but map, legend, text and embed), statistic?: count|sum|avg|min|max (indicator, gauge, chart), "
                    + "field?: the field a sum, average, minimum or maximum is of, or the field a number or date selector filters by, groupBy?: a chart's or category selector's field, chart?: \"bar\"|\"pie\", "
                    + "fields?: [field names] a list or table shows (a list's first is its bold line), max?: a gauge's end (else a count's or sum's total over the whole layer, or the field's greatest value for avg, min and max), mapItemId?: the web map a map widget shows, "
                    + "text?: what a text widget says, url?: an embed's https address, content?: image|document|video, nextTo?: a widget's id, side?: left|right|above|below}.", "array")
                .Texts("removeWidgets", "Ids of the widgets to remove (they are in the dashboard's document).")
                .Json("document", "The whole dashboard document, replacing what is there; send it alone.", "object")
                .Build(),
            c => !c.Anonymous, UpdateDashboardAsync),
    ];

    // ------------------------------------------------------------------------------------------------------- item

    /// <summary>
    /// The account an item write is sent through: the owner's, as ArcGIS builds these paths, unless the item names the
    /// product as its owner. An item's <c>owner</c> names a member only to that member and the product otherwise (Q-127),
    /// so a path built from it named <c>graticula</c>, nobody, and a member trying an item not theirs was told <i>User
    /// does not exist or is inaccessible</i> (seen on dev 2026-12-26); an administrator acting on a member's form or
    /// dashboard met the same. The route decides by the caller's rights over the item (<c>Manages</c>, which honours an
    /// administrator's) whichever account the path names, so the caller's own path then refuses the same people by the
    /// right reason, <i>'…' is not yours to change</i>, and lets an administrator through.
    /// </summary>
    internal static string WritesAs(McpToolContext c, string owner) =>
        string.Equals(owner, "graticula", StringComparison.Ordinal) && c.Caller.Name is { Length: > 0 } me ? me : owner;

    private static async Task<McpToolResult> UpdateItemAsync(McpToolContext c, CancellationToken t)
    {
        JsonObject a = c.Arguments;
        string id = ItemId(a.Required("id"));
        Dictionary<string, string> supplied = new(StringComparer.Ordinal);

        foreach (string field in ItemTextFields)
        {
            if (a.Optional(field) is { } value)
            {
                supplied[field] = value;
            }
        }

        IReadOnlyList<string>? tags = a.Texts("tags");

        if (supplied.Count == 0 && tags is null)
        {
            throw new McpArgumentException("Say what to change: title, snippet, description, tags, accessInformation or licenseInfo.");
        }

        if (supplied.TryGetValue("title", out string? title) && title.Trim().Length == 0)
        {
            throw new McpArgumentException("'title' cannot be empty: an item has a title.");
        }

        (JsonObject? held, McpToolResult? failure) = await ReadItemAsync(c, id, t).ConfigureAwait(false);

        if (held is null)
        {
            return failure!;
        }

        string owner = held["owner"]?.ToString() is { Length: > 0 } o ? o : string.Empty;

        if (owner.Length == 0)
        {
            return McpToolResult.Bad($"'{id}' names no owner, so it cannot be changed here.");
        }

        JsonObject before = new() { ["id"] = id };

        foreach ((string field, _) in supplied)
        {
            before[field] = held[field]?.ToString() ?? string.Empty;
        }

        if (tags is not null)
        {
            before["tags"] = new JsonArray([.. (held["tags"] as JsonArray ?? []).Select(x => (JsonNode)(x?.ToString() ?? string.Empty))]);
        }

        Dictionary<string, string> form = F();

        foreach ((string field, string value) in supplied)
        {
            form[field] = value;
        }

        if (tags is not null)
        {
            form["tags"] = string.Join(',', tags);
        }

        RestAnswer sent = await c.Rest.SendAsync(
            new RestRequest("POST", $"/sharing/rest/content/users/{Uri.EscapeDataString(WritesAs(c, owner))}/items/{id}/update", Form: form), t).ConfigureAwait(false);

        if (sent.Refused || sent.Json?["success"]?.GetValueKind() == JsonValueKind.False)
        {
            return McpToolResult.Refused(sent, id);
        }

        // A web map keeps its tags through the portal's update only when there are some; no tags is its own call.
        if (tags is { Count: 0 } && held["type"]?.ToString() == "Web Map")
        {
            RestAnswer cleared = await c.Rest.SendAsync(
                new RestRequest("PUT", $"/content/webmaps/{id}/tags", Json: new JsonObject { ["tags"] = new JsonArray() }.ToJsonString()), t).ConfigureAwait(false);

            if (cleared.Refused)
            {
                return McpToolResult.Refused(cleared, id);
            }
        }

        // Read again, so that what the server kept is what is said — a field it dropped is not reported as changed.
        (JsonObject? now, _) = await ReadItemAsync(c, id, t).ConfigureAwait(false);
        JsonObject after = [];
        JsonArray changed = [];

        foreach ((string field, _) in supplied)
        {
            string was = before[field]!.ToString();
            string is_ = now?[field]?.ToString() ?? string.Empty;
            after[field] = is_;

            if (is_ != was)
            {
                changed.Add(field);
            }
        }

        if (tags is not null)
        {
            JsonArray now_ = new([.. (now?["tags"] as JsonArray ?? []).Select(x => (JsonNode)(x?.ToString() ?? string.Empty))]);
            after["tags"] = now_;

            if (!JsonNode.DeepEquals(now_, before["tags"]))
            {
                changed.Add("tags");
            }
        }

        return McpToolResult.Ok(new JsonObject
        {
            ["id"] = id,
            ["title"] = now?["title"]?.ToString() ?? held["title"]?.ToString(),
            ["changed"] = changed,
            ["after"] = after,
            ["before"] = before,
            ["page"] = c.Origin is null ? null : $"{c.Origin}/studio/#/item/{id}",
        }, id, sent.Status);
    }

    private static async Task<(JsonObject? Item, McpToolResult? Failure)> ReadItemAsync(McpToolContext c, string id, CancellationToken t)
    {
        RestAnswer item = await c.Rest.SendAsync(new RestRequest("GET", $"/sharing/rest/content/items/{id}", F()), t).ConfigureAwait(false);

        return item.Refused || item.Json is not JsonObject body ? (null, McpToolResult.Refused(item, id)) : (body, null);
    }

    // ------------------------------------------------------------------------------------------------------- web map

    private static async Task<McpToolResult> UpdateWebMapAsync(McpToolContext c, CancellationToken t)
    {
        JsonObject a = c.Arguments;
        string id = ItemId(a.Required("id"));
        string[] edits = ["addLayers", "layer", "remove", "position", "visible", "opacity", "layerTitle", "filter", "renderer", "popupInfo", "labelingInfo", "basemap"];

        if (a["document"] is not JsonObject && !edits.Any(e => a[e] is not null))
        {
            throw new McpArgumentException("Say what to change: addLayers, a layer and what to do to it, basemap, or document.");
        }

        if (a["document"] is not null && a["document"] is not JsonObject)
        {
            throw new McpArgumentException("'document' is a web map JSON object.");
        }

        if (a["document"] is not null && edits.Any(e => a[e] is not null))
        {
            throw new McpArgumentException("'document' replaces the whole map; send it alone.");
        }

        IReadOnlyList<string> named = a.Texts("addLayers") ?? [];

        if (named.Count > 0 && c.Origin is null)
        {
            return McpToolResult.Bad("This server's address is not known here, so a map cannot name its layers.");
        }

        // The map as Studio's map screen opens it (GET /content/webmaps/{id}), saved as it saves it (PUT), so the same rules apply.
        RestAnswer read = await c.Rest.SendAsync(new RestRequest("GET", $"/content/webmaps/{id}", F()), t).ConfigureAwait(false);

        if (read.Refused || read.Json is not JsonObject map || map["document"] is not JsonObject held)
        {
            return McpToolResult.Refused(read, id);
        }

        JsonObject document = (JsonObject)held.DeepClone();
        List<string> changed = [];

        if (a["document"] is JsonObject whole)
        {
            document = (JsonObject)whole.DeepClone();
            changed.Add("replaced the whole document");
        }
        else
        {
            List<JsonObject> added = [];

            if (named.Count > 0)
            {
                (List<JsonObject>? made, McpToolResult? failure) = await OperationalLayersAsync(c, named, t).ConfigureAwait(false);

                if (failure is not null)
                {
                    return failure;
                }

                added = made!;
            }

            if (a.Optional("filter") is { Length: > 0 } clause && FindLayer(document, a.Optional("layer")) is { } target
                && await FilterProblemAsync(c, target, clause, t).ConfigureAwait(false) is { } problem)
            {
                return problem;
            }

            ApplyWebMapEdits(document, a, added, changed);
        }

        JsonObject body = new()
        {
            ["title"] = map["title"]?.ToString(),
            ["snippet"] = map["snippet"]?.ToString(),
            ["sharing"] = map["sharing"]?.ToString() ?? "private",
            ["document"] = document,
        };

        RestAnswer saved = await c.Rest.SendAsync(new RestRequest("PUT", $"/content/webmaps/{id}", Json: body.ToJsonString()), t).ConfigureAwait(false);

        if (saved.Refused)
        {
            return McpToolResult.Refused(saved, id);
        }

        return McpToolResult.Ok(new JsonObject
        {
            ["id"] = id,
            ["title"] = map["title"]?.ToString(),
            ["changed"] = new JsonArray([.. changed.Select(x => (JsonNode)x)]),
            ["layers"] = LayerSummary(document),
            ["before"] = new JsonObject { ["id"] = id, ["document"] = held.DeepClone() },
            ["page"] = c.Origin is null ? null : $"{c.Origin}/studio/#/item/{id}",
        }, id, saved.Status);
    }

    /// <summary>The layers of a web map, top first, as the model needs to name them.</summary>
    internal static JsonArray LayerSummary(JsonObject document) =>
        new([.. (document["operationalLayers"] as JsonArray ?? []).OfType<JsonObject>().Reverse().Select(l => (JsonNode)new JsonObject
        {
            ["id"] = l["id"]?.DeepClone(),
            ["title"] = l["title"]?.DeepClone(),
            ["visible"] = l["visibility"]?.DeepClone() ?? true,
        })]);

    /// <summary>The layer of a document that an id or a title names, or null; two layers of one title is an argument error.</summary>
    internal static JsonObject? FindLayer(JsonObject document, string? which)
    {
        if (string.IsNullOrWhiteSpace(which))
        {
            return null;
        }

        JsonObject[] layers = [.. (document["operationalLayers"] as JsonArray ?? []).OfType<JsonObject>()];

        if (layers.FirstOrDefault(l => string.Equals(l["id"]?.ToString(), which, StringComparison.Ordinal)) is { } byId)
        {
            return byId;
        }

        JsonObject[] titled = [.. layers.Where(l => string.Equals(l["title"]?.ToString(), which.Trim(), StringComparison.OrdinalIgnoreCase))];

        return titled.Length switch
        {
            1 => titled[0],
            0 => throw new McpArgumentException($"The map has no layer '{which}'. Its layers: {string.Join(", ", layers.Select(l => $"'{l["title"]}' ({l["id"]})"))}."),
            _ => throw new McpArgumentException($"{titled.Length} layers are titled '{which}'; name one by its id: {string.Join(", ", titled.Select(l => l["id"]))}."),
        };
    }

    /// <summary>A where clause tried against the layer it filters, as Studio's filter box does; null when it answers.</summary>
    private static async Task<McpToolResult?> FilterProblemAsync(McpToolContext c, JsonObject layer, string clause, CancellationToken t)
    {
        if (layer["url"]?.ToString() is not { } url || c.Origin is null || !url.StartsWith(c.Origin + "/", StringComparison.OrdinalIgnoreCase))
        {
            return null;
        }

        Dictionary<string, string> query = F();
        query["where"] = clause;
        query["returnCountOnly"] = "true";
        RestAnswer tried = await c.Rest.SendAsync(new RestRequest("GET", url[c.Origin.Length..].TrimEnd('/') + "/query", query), t).ConfigureAwait(false);

        return tried.Refused
            ? McpToolResult.Bad($"The filter was not applied, because the layer refused it: {Message(tried)}")
            : null;
    }

    /// <summary>Applies the arguments of <c>update_web_map</c> to a document, in place, and says what it did.</summary>
    internal static void ApplyWebMapEdits(JsonObject document, JsonObject a, IReadOnlyList<JsonObject> added, List<string> changed)
    {
        JsonArray operational;

        if (document["operationalLayers"] is JsonArray existing)
        {
            operational = existing;
        }
        else
        {
            operational = [];
            document["operationalLayers"] = operational;
        }

        // The last of operationalLayers is the top; the first named is to be the top of what is added.
        foreach (JsonObject layer in added.AsEnumerable().Reverse())
        {
            operational.Add(layer);
            changed.Add($"added '{layer["title"]}'");
        }

        string? which = a.Optional("layer");
        string[] acts = ["remove", "position", "visible", "opacity", "layerTitle", "filter", "renderer", "popupInfo", "labelingInfo"];
        bool acting = acts.Any(x => a[x] is not null);

        if (which is null && acting)
        {
            throw new McpArgumentException("Name the layer ('layer': its id in the map, or its title) the other arguments act on.");
        }

        if (which is not null && !acting)
        {
            throw new McpArgumentException($"Say what to do to '{which}': remove, position, visible, opacity, layerTitle, filter, renderer, popupInfo or labelingInfo.");
        }

        if (which is not null)
        {
            JsonObject layer = FindLayer(document, which)!;
            string name = layer["title"]?.ToString() ?? which;

            if (a.Flag("remove") == true)
            {
                if (acts.Any(x => x != "remove" && a[x] is not null))
                {
                    throw new McpArgumentException("A layer that is removed has nothing else done to it.");
                }

                operational.Remove(layer);
                changed.Add($"removed '{name}'");
            }
            else
            {
                if (a.Flag("visible") is { } visible)
                {
                    layer["visibility"] = visible;
                    changed.Add($"{(visible ? "showed" : "hid")} '{name}'");
                }

                if (a.Number("opacity") is { } opacity)
                {
                    if (opacity is < 0 or > 1)
                    {
                        throw new McpArgumentException("'opacity' is from 0 (clear) to 1 (opaque).");
                    }

                    layer["opacity"] = opacity;
                    changed.Add($"set the opacity of '{name}' to {opacity.ToString(CultureInfo.InvariantCulture)}");
                }

                if (a.Optional("layerTitle") is { } newTitle)
                {
                    if (newTitle.Trim().Length == 0)
                    {
                        throw new McpArgumentException("'layerTitle' cannot be empty.");
                    }

                    layer["title"] = newTitle.Trim();
                    changed.Add($"renamed '{name}' to '{newTitle.Trim()}'");
                }

                if (a.Optional("filter") is { } filter)
                {
                    JsonObject definition = Definition(layer);

                    if (filter.Trim().Length == 0)
                    {
                        definition.Remove("definitionExpression");
                        changed.Add($"cleared the filter of '{name}'");
                    }
                    else
                    {
                        definition["definitionExpression"] = filter.Trim();
                        changed.Add($"filtered '{name}' by {filter.Trim()}");
                    }
                }

                if (a["renderer"] is JsonObject renderer)
                {
                    CheckRenderer(renderer);
                    Drawing(layer)["renderer"] = renderer.DeepClone();
                    changed.Add($"set the {renderer["type"]} renderer of '{name}'");
                }
                else if (a["renderer"] is not null)
                {
                    throw new McpArgumentException("'renderer' is an object: {type, ...}.");
                }

                if (a["popupInfo"] is JsonObject popup)
                {
                    layer["popupInfo"] = popup.DeepClone();
                    changed.Add($"set the pop-up of '{name}'");
                }
                else if (a["popupInfo"] is not null)
                {
                    throw new McpArgumentException("'popupInfo' is an object.");
                }

                if (a["labelingInfo"] is JsonArray labels)
                {
                    JsonObject drawing = Drawing(layer);

                    if (labels.Count == 0)
                    {
                        drawing.Remove("labelingInfo");
                        layer.Remove("showLabels");

                        if (drawing.Count == 0)
                        {
                            Definition(layer).Remove("drawingInfo");
                        }

                        changed.Add($"removed the labels of '{name}'");
                    }
                    else
                    {
                        drawing["labelingInfo"] = labels.DeepClone();
                        layer["showLabels"] = true;
                        changed.Add($"labelled '{name}'");
                    }
                }
                else if (a["labelingInfo"] is not null)
                {
                    throw new McpArgumentException("'labelingInfo' is a list of labelling objects.");
                }

                if (a.Optional("position") is { } position)
                {
                    int at = operational.IndexOf(layer);
                    int top = operational.Count - 1;
                    int to = position.Trim().ToLowerInvariant() switch
                    {
                        "top" => top,
                        "bottom" => 0,
                        "up" => Math.Min(top, at + 1),
                        "down" => Math.Max(0, at - 1),
                        var n when int.TryParse(n, NumberStyles.None, CultureInfo.InvariantCulture, out int fromTop) => top - Math.Min(fromTop, top),
                        _ => throw new McpArgumentException("'position' is top, bottom, up, down, or a number counting from the top."),
                    };

                    operational.RemoveAt(at);
                    operational.Insert(to, layer);
                    changed.Add($"moved '{name}' to {(to == top ? "the top" : to == 0 ? "the bottom" : $"place {top - to} from the top")}");
                }
            }
        }

        if (a.Optional("basemap") is { } basemap)
        {
            document["baseMap"] = basemap switch
            {
                "osm" => OsmBaseMap(),
                "none" => new JsonObject { ["baseMapLayers"] = new JsonArray(), ["title"] = "No basemap" },
                _ => throw new McpArgumentException("'basemap' is osm or none; send 'document' for another."),
            };
            changed.Add($"set the basemap to {basemap}");
        }

        if (changed.Count == 0)
        {
            changed.Add("nothing needed changing");
        }
    }

    private static JsonObject Definition(JsonObject layer)
    {
        if (layer["layerDefinition"] is JsonObject definition)
        {
            return definition;
        }

        JsonObject made = [];
        layer["layerDefinition"] = made;

        return made;
    }

    private static JsonObject Drawing(JsonObject layer)
    {
        JsonObject definition = Definition(layer);

        if (definition["drawingInfo"] is JsonObject drawing)
        {
            return drawing;
        }

        JsonObject made = [];
        definition["drawingInfo"] = made;

        return made;
    }

    /// <summary>A renderer checked for what each kind needs to draw, so a layer is not saved into a map that cannot draw it.</summary>
    internal static void CheckRenderer(JsonObject renderer)
    {
        string type = renderer["type"]?.ToString() ?? string.Empty;
        bool Has(string name, JsonValueKind kind) => renderer[name]?.GetValueKind() == kind;

        switch (type)
        {
            case "simple" when !Has("symbol", JsonValueKind.Object):
                throw new McpArgumentException("A simple renderer has a 'symbol'.");
            case "uniqueValue" when !(Has("field1", JsonValueKind.String) || Has("valueExpression", JsonValueKind.String)) || !Has("uniqueValueInfos", JsonValueKind.Array):
                throw new McpArgumentException("A uniqueValue renderer has 'field1' and 'uniqueValueInfos' (each {value, label, symbol}).");
            case "classBreaks" when !(Has("field", JsonValueKind.String) || Has("valueExpression", JsonValueKind.String)) || !Has("classBreakInfos", JsonValueKind.Array):
                throw new McpArgumentException("A classBreaks renderer has 'field' and 'classBreakInfos' (each {classMaxValue, label, symbol}).");
            case "simple" or "uniqueValue" or "classBreaks":
                return;
            default:
                throw new McpArgumentException("A renderer's 'type' is simple, uniqueValue or classBreaks.");
        }
    }
}
