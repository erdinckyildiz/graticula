using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text.Json.Nodes;
using System.Threading;
using System.Threading.Tasks;

namespace Graticula.Host.Mcp;

/// <summary>
/// <c>update_dashboard</c> — ADR-347. A widget is written in the shapes Studio's dashboard designer writes
/// (<c>dashboard-designer.js</c> <c>template</c> and <c>setSource</c>, <c>dashboard-core.js</c> <c>addWidget</c> and
/// <c>removeWidget</c>), and the dashboard is saved through the item's own <c>update</c>, as the designer saves it.
/// </summary>
internal static partial class McpCatalog
{
    /// <summary>The most widgets one call adds.</summary>
    public const int MostWidgetsAtOnce = 10;

    private static readonly string[] Slices = ["31,95,168", "184,66,46", "47,122,85", "146,98,13", "107,63,160", "11,97,87", "196,110,20", "90,90,90"];

    private static async Task<McpToolResult> UpdateDashboardAsync(McpToolContext c, CancellationToken t)
    {
        JsonObject a = c.Arguments;
        string id = ItemId(a.Required("id"));
        string[] edits = ["addWidgets", "removeWidgets"];

        if (a["document"] is null && !edits.Any(e => a[e] is not null))
        {
            throw new McpArgumentException("Say what to change: addWidgets, removeWidgets, or document.");
        }

        if (a["document"] is not null && a["document"] is not JsonObject)
        {
            throw new McpArgumentException("'document' is a dashboard JSON object.");
        }

        if (a["document"] is not null && edits.Any(e => a[e] is not null))
        {
            throw new McpArgumentException("'document' replaces the whole dashboard; send it alone.");
        }

        if (a["addWidgets"] is not null && a["addWidgets"] is not JsonArray)
        {
            throw new McpArgumentException("'addWidgets' is a list of widget objects.");
        }

        (JsonObject? item, McpToolResult? failure) = await ReadItemAsync(c, id, t).ConfigureAwait(false);

        if (item is null)
        {
            return failure!;
        }

        if (!string.Equals(item["type"]?.ToString(), "Dashboard", StringComparison.Ordinal))
        {
            return McpToolResult.Bad($"'{id}' is a {item["type"]}, not a dashboard.");
        }

        if (item["owner"]?.ToString() is not { Length: > 0 } owner)
        {
            return McpToolResult.Bad($"'{id}' names no owner, so it cannot be changed here.");
        }

        RestAnswer data = await c.Rest.SendAsync(new RestRequest("GET", $"/sharing/rest/content/items/{id}/data", F()), t).ConfigureAwait(false);

        if (data.Refused || data.Json is not JsonObject held)
        {
            return data.Refused ? McpToolResult.Refused(data, id) : McpToolResult.Bad($"The dashboard's data is not a JSON object, so there is nothing to change in it; send 'document' to write it.");
        }

        JsonObject document = (JsonObject)held.DeepClone();
        List<string> changed = [];
        List<string> notes = [];

        if (a["document"] is JsonObject whole)
        {
            document = (JsonObject)whole.DeepClone();
            changed.Add("replaced the whole dashboard");
        }
        else
        {
            foreach (string gone in a.Texts("removeWidgets") ?? [])
            {
                string? name = AllWidgets(document).FirstOrDefault(w => w["id"]?.ToString() == gone)?["name"]?.ToString();

                if (name is null && !AllWidgets(document).Any(w => w["id"]?.ToString() == gone))
                {
                    throw new McpArgumentException($"The dashboard has no widget '{gone}'. Its widgets: {string.Join(", ", AllWidgets(document).Select(w => $"'{w["name"]}' ({w["id"]})"))}.");
                }

                RemoveDashboardWidget(document, gone);
                changed.Add($"removed '{name ?? gone}'");
            }

            JsonArray? added = a["addWidgets"] as JsonArray;

            if (added is { Count: > MostWidgetsAtOnce })
            {
                throw new McpArgumentException($"At most {MostWidgetsAtOnce} widgets are added at a time.");
            }

            foreach (JsonNode? node in added ?? [])
            {
                if (node is not JsonObject spec)
                {
                    throw new McpArgumentException("Each of 'addWidgets' is an object {type, ...}.");
                }

                (JsonObject? widget, McpToolResult? bad) = await BuildWidgetAsync(c, spec, document, notes, t).ConfigureAwait(false);

                if (widget is null)
                {
                    return bad!;
                }

                AddDashboardWidget(document, widget, spec.Optional("nextTo"), spec.Optional("side") ?? "right");
                changed.Add($"added '{widget["name"]}' ({widget["type"]})");
            }
        }

        // Through the item's own update, with the document as `text`, as the designer saves it.
        Dictionary<string, string> form = F();
        form["text"] = document.ToJsonString();
        RestAnswer saved = await c.Rest.SendAsync(
            new RestRequest("POST", $"/sharing/rest/content/users/{Uri.EscapeDataString(owner)}/items/{id}/update", Form: form), t).ConfigureAwait(false);

        if (saved.Refused || saved.Json?["success"]?.GetValueKind() == System.Text.Json.JsonValueKind.False)
        {
            return McpToolResult.Refused(saved, id);
        }

        JsonObject result = new()
        {
            ["id"] = id,
            ["title"] = item["title"]?.DeepClone(),
            ["changed"] = new JsonArray([.. changed.Select(x => (JsonNode)x)]),
            ["widgets"] = new JsonArray([.. AllWidgets(document).Select(w => (JsonNode)new JsonObject
            {
                ["id"] = w["id"]?.DeepClone(),
                ["type"] = w["type"]?.DeepClone(),
                ["name"] = w["name"]?.DeepClone(),
            })]),
            ["before"] = new JsonObject { ["id"] = id, ["document"] = held.DeepClone() },
            ["designer"] = c.Origin is null ? null : $"{c.Origin}/studio/dashboard.html?id={id}#mode=edit",
        };

        if (notes.Count > 0)
        {
            result["notes"] = new JsonArray([.. notes.Select(x => (JsonNode)x)]);
        }

        return McpToolResult.Ok(result, id, saved.Status);
    }

    // ------------------------------------------------------------------------------------------------------- widgets

    private static string WidgetName(string type) => type switch
    {
        "indicatorWidget" => "Indicator",
        "serialChartWidget" => "Serial chart",
        "pieChartWidget" => "Pie chart",
        "listWidget" => "List",
        "detailsWidget" => "Details",
        "mapWidget" => "Map",
        _ => throw new McpArgumentException($"'{type}' is not a widget this tool adds."),
    };

    /// <summary>A caption as the designer writes one: a heading of the text, escaped by the markup type.</summary>
    private static string Caption(string text) => $"<h3>{Graticula.Core.Markup.Html.Text(text)}</h3>";

    private static JsonNode Parse(string json) => JsonNode.Parse(json)!;

    private static JsonObject State() => (JsonObject)Parse("""{"verticalAlignment":"middle","showCaption":true,"showDescription":true}""");

    private static JsonObject Format(string name, string style = "decimal", bool prefix = false) => new()
    {
        ["name"] = name,
        ["prefix"] = prefix,
        ["style"] = style,
        ["useGrouping"] = true,
        ["minimumFractionDigits"] = 0,
        ["maximumFractionDigits"] = style == "percent" ? 1 : 2,
        ["valuePrefix"] = string.Empty,
        ["valueSuffix"] = string.Empty,
    };

    /// <summary>A statistic's output name as the Dashboards app writes it: <c>COUNT_OBJECTID</c> (dashboard-designer.js statName).</summary>
    internal static string StatisticName(string type, string field) =>
        $"{(string.IsNullOrEmpty(type) ? "count" : type).ToUpperInvariant()}_{(string.IsNullOrEmpty(field) ? "OBJECTID" : field).ToUpperInvariant()}";

    private static string WidgetType(string kind, string? chart) => kind.Trim() switch
    {
        "indicator" => "indicatorWidget",
        "list" => "listWidget",
        "details" => "detailsWidget",
        "map" => "mapWidget",
        "chart" => chart switch
        {
            null or "" or "bar" => "serialChartWidget",
            "pie" => "pieChartWidget",
            _ => throw new McpArgumentException("A chart is bar or pie."),
        },
        var other => throw new McpArgumentException($"'{other}' is not a widget this tool adds: indicator, list, chart, map or details."),
    };

    /// <summary>A new widget of a type, in the current family's shape — the designer's <c>template</c>.</summary>
    internal static JsonObject WidgetTemplate(string type, JsonObject document, string? name)
    {
        HashSet<string> taken = [.. AllWidgets(document).Select(w => w["name"]?.ToString() ?? string.Empty)];
        int count = AllWidgets(document).Count(w => w["type"]?.ToString() == type) + 1;

        while (taken.Contains($"{WidgetName(type)} ({count})"))
        {
            count++;
        }

        JsonObject widget = new()
        {
            ["id"] = Guid.NewGuid().ToString(),
            ["type"] = type,
            ["name"] = name is { Length: > 0 } ? name : $"{WidgetName(type)} ({count})",
            ["showLastUpdate"] = false,
            ["noDataState"] = State(),
            ["noFilterState"] = State(),
        };
        string count1 = StatisticName("count", "OBJECTID");

        switch (type)
        {
            case "indicatorWidget":
                widget["valueType"] = "statistic";
                widget["comparison"] = "none";
                widget["datasets"] = new JsonArray();
                widget["defaultSettings"] = Parse("""
                    {"topSection":{"fontSize":80,"textInfo":{}},"middleSection":{"fontSize":160,"textInfo":{"text":"{calculated/value}"}},"bottomSection":{"fontSize":80,"textInfo":{}}}
                    """);
                widget["valueFormat"] = Format("value");
                widget["percentageFormat"] = Format("percentage", "percent");
                widget["ratioFormat"] = Format("ratio");
                widget["noValueState"] = State();
                break;
            case "serialChartWidget":
                widget["categoryType"] = "groupByValues";
                widget["actionMode"] = "monoSelection";
                widget["datasets"] = new JsonArray();
                widget["category"] = Parse("""{"nullLabel":"null","blankLabel":"blank","labelOverrides":[]}""");
                widget["chartConfig"] = Parse($$"""
                    {"version":"9.7.0","type":"chart","series":[{"type":"barSeries","id":"main","name":"main","x":"","y":"{{count1}}","stackedType":"sideBySide"}]}
                    """);
                widget["valueFormat"] = Format("value", prefix: true);
                widget["labelFormat"] = Format("label", prefix: true);
                break;
            case "pieChartWidget":
                widget["categoryType"] = "groupByValues";
                widget["actionMode"] = "monoSelection";
                widget["datasets"] = new JsonArray();
                widget["category"] = Parse("""{"nullLabel":"null","blankLabel":"blank","labelOverrides":[]}""");

                // A pie's slices take their colours from a unique-value renderer, which ArcGIS Dashboards reads unguarded.
                widget["chartConfig"] = Parse($$"""
                    {"version":"9.7.0","type":"chart","sortLabelsBy":"originalValue","colorMatch":true,
                     "chartRenderer":{"type":"uniqueValue","field1":"","uniqueValueInfos":[]},
                     "series":[{"type":"pieSeries","id":"main","name":"main","x":"","y":"{{count1}}","innerRadius":0,"startAngle":270}]}
                    """);
                widget["dataLabelsFormat"] = "percentage";
                widget["valueFormat"] = Format("value", prefix: true);
                widget["percentageFormat"] = Format("percentage", "percent");
                break;
            case "listWidget":
                widget["selectionMode"] = "single";
                widget["iconType"] = "none";
                widget["datasets"] = new JsonArray();
                widget["text"] = "<p>{field/OBJECTID}</p>";
                widget["showFilter"] = false;
                break;
            case "detailsWidget":
                widget["datasets"] = new JsonArray();
                widget["showTitle"] = true;
                widget["showContents"] = true;
                widget["showMedia"] = true;
                widget["showAttachments"] = true;
                break;
            case "mapWidget":
                widget["itemId"] = string.Empty;
                widget["mapTools"] = Parse("""[{"type":"legendTool"}]""");
                widget["showNavigation"] = true;
                widget["showPopup"] = true;
                widget["scalebarStyle"] = "none";
                widget["flashRepeats"] = 3;
                break;
            default:
                throw new McpArgumentException($"'{type}' is not a widget this tool adds.");
        }

        return widget;
    }

    /// <summary>A service dataset named <c>main</c> (the designer's <c>dataset</c>).</summary>
    internal static JsonObject WidgetDataset(JsonObject source) => new()
    {
        ["type"] = "serviceDataset",
        ["name"] = "main",
        ["dataSource"] = source,
        ["outFields"] = new JsonArray("*"),
        ["groupByFields"] = new JsonArray(),
        ["orderByFields"] = new JsonArray(),
        ["statisticDefinitions"] = new JsonArray(),
        ["clientSideStatistics"] = false,
        ["returnDistinctValues"] = false,
        ["allowSourceDownload"] = false,
        ["allowSummaryDownload"] = false,
    };

    private static async Task<(JsonObject? Widget, McpToolResult? Failure)> BuildWidgetAsync(
        McpToolContext c, JsonObject spec, JsonObject document, List<string> notes, CancellationToken t)
    {
        string type = WidgetType(spec.Required("type"), spec.Optional("chart"));
        JsonObject widget = WidgetTemplate(type, document, spec.Optional("name"));

        if (spec.Optional("caption") is { Length: > 0 } caption)
        {
            widget["caption"] = Caption(caption);
        }

        if (type == "mapWidget")
        {
            string mapId = ItemId(spec.Optional("mapItemId") ?? throw new McpArgumentException("A map widget needs 'mapItemId': the item id of the web map it shows."));
            (JsonObject? map, McpToolResult? refused) = await ReadItemAsync(c, mapId, t).ConfigureAwait(false);

            if (map is null)
            {
                return (null, refused);
            }

            if (map["type"]?.ToString() != "Web Map")
            {
                return (null, McpToolResult.Bad($"'{mapId}' is a {map["type"]}, not a web map."));
            }

            widget["itemId"] = mapId;

            return (widget, null);
        }

        if (spec.Optional("layer") is not { Length: > 0 } named)
        {
            notes.Add($"'{widget["name"]}' has no data yet: name a layer, or choose it in the dashboard's designer.");

            return (widget, null);
        }

        if (c.Origin is null)
        {
            return (null, McpToolResult.Bad("This server's address is not known here, so a widget cannot name its layer."));
        }

        (string service, int? layerId) = ServiceAndLayer(named);
        int layerNumber = layerId ?? throw new McpArgumentException($"'{named}' names a service; a widget reads one layer: folder/name/{{layer id}}.");

        RestAnswer described = await c.Rest.SendAsync(new RestRequest("GET", $"/rest/services/{service}/FeatureServer/{layerNumber}", F()), t).ConfigureAwait(false);

        if (described.Refused || described.Json is not JsonObject layer || layer["error"] is not null)
        {
            return (null, McpToolResult.Refused(described, $"{service}/{layerNumber}"));
        }

        string? itemId = await ServiceItemIdAsync(c, service, t).ConfigureAwait(false);

        if (itemId is null)
        {
            return (null, McpToolResult.Bad($"No feature service item for '{service}' that you can read, so a widget cannot name it."));
        }

        JsonObject[] fields = [.. (layer["fields"] as JsonArray ?? []).OfType<JsonObject>()];
        string oid = fields.FirstOrDefault(f => f["type"]?.ToString() == "esriFieldTypeOID")?["name"]?.ToString() ?? "OBJECTID";
        string? firstText = fields.FirstOrDefault(f => f["type"]?.ToString() == "esriFieldTypeString")?["name"]?.ToString();
        JsonObject source = new() { ["type"] = "itemDataSource", ["itemId"] = itemId, ["layerId"] = layerNumber };
        JsonObject main = WidgetDataset(source);
        string layerTitle = layer["name"]?.ToString() ?? string.Empty;

        string statisticType = spec.Optional("statistic")?.ToLowerInvariant() ?? "count";

        if (statisticType is not ("count" or "sum" or "avg" or "min" or "max"))
        {
            throw new McpArgumentException("'statistic' is count, sum, avg, min or max.");
        }

        string statisticField = statisticType == "count" ? oid : spec.Optional("field") ?? throw new McpArgumentException($"A {statisticType} is of a field: say 'field'.");

        if (statisticType != "count" && !fields.Any(f => string.Equals(f["name"]?.ToString(), statisticField, StringComparison.OrdinalIgnoreCase)))
        {
            throw new McpArgumentException($"The layer has no field '{statisticField}'.");
        }

        string statistic = StatisticName(statisticType, statisticField);
        JsonObject definition = new() { ["statisticType"] = statisticType, ["onStatisticField"] = statisticField, ["outStatisticFieldName"] = statistic };

        switch (type)
        {
            case "indicatorWidget":
                main["statisticDefinitions"] = new JsonArray(definition);

                if (widget["caption"] is null && layerTitle.Length > 0)
                {
                    widget["caption"] = Caption(statisticType == "count" ? $"Count of {layerTitle}" : $"{statisticType} of {statisticField}");
                }

                break;
            case "serialChartWidget" or "pieChartWidget":
                string group = spec.Optional("groupBy") ?? firstText ?? string.Empty;

                if (group.Length == 0)
                {
                    notes.Add($"'{widget["name"]}' has no category: the layer has no text field, so say 'groupBy'.");
                }
                else if (!fields.Any(f => string.Equals(f["name"]?.ToString(), group, StringComparison.OrdinalIgnoreCase)))
                {
                    throw new McpArgumentException($"The layer has no field '{group}' to group by.");
                }
                else if (spec.Optional("groupBy") is null)
                {
                    notes.Add($"'{widget["name"]}' groups by '{group}', the layer's first text field; say 'groupBy' to choose another.");
                }

                main["groupByFields"] = group.Length > 0 ? new JsonArray(group) : new JsonArray();
                main["orderByFields"] = group.Length > 0 ? new JsonArray($"{statistic} DESC") : new JsonArray();
                main["statisticDefinitions"] = new JsonArray(definition);
                JsonObject series = (JsonObject)widget["chartConfig"]!["series"]![0]!;
                series["x"] = group;
                series["y"] = statistic;
                widget["category"]!["fieldName"] = group;

                if (type == "pieChartWidget" && group.Length > 0)
                {
                    JsonObject renderer = (JsonObject)widget["chartConfig"]!["chartRenderer"]!;
                    renderer["field1"] = group;
                    renderer["uniqueValueInfos"] = await SliceColoursAsync(c, service, layerNumber, group, t).ConfigureAwait(false);
                }

                break;
            case "listWidget":
                main["maxFeatures"] = 100;
                string[] shown = [.. spec.Texts("fields") ?? [firstText ?? oid]];

                foreach (string f in shown)
                {
                    if (!fields.Any(x => string.Equals(x["name"]?.ToString(), f, StringComparison.OrdinalIgnoreCase)))
                    {
                        throw new McpArgumentException($"The layer has no field '{f}' to list.");
                    }
                }

                widget["text"] = string.Concat(shown.Select((f, i) => i == 0 ? $"<p><b>{{field/{f}}}</b></p>" : $"<p>{{field/{f}}}</p>"));
                break;
            case "detailsWidget":
                main["maxFeatures"] = 10;
                break;
            default:
                throw new McpArgumentException($"'{type}' is not a widget this tool adds.");
        }

        widget["datasets"] = new JsonArray(main);

        return (widget, null);
    }

    /// <summary>The portal item of a feature service, found as the dashboard designer finds one: the search for feature services, by address.</summary>
    private static async Task<string?> ServiceItemIdAsync(McpToolContext c, string service, CancellationToken t)
    {
        string suffix = $"/rest/services/{service}/FeatureServer";
        int start = 1;

        for (int page = 0; page < 10 && start > 0; page++)
        {
            Dictionary<string, string> query = F();
            query["q"] = "type:\"Feature Service\"";
            query["num"] = "100";
            query["start"] = start.ToString(CultureInfo.InvariantCulture);
            RestAnswer found = await c.Rest.SendAsync(new RestRequest("GET", "/sharing/rest/search", query), t).ConfigureAwait(false);

            if (found.Refused || found.Json is not JsonObject body)
            {
                return null;
            }

            foreach (JsonObject hit in (body["results"] as JsonArray ?? []).OfType<JsonObject>())
            {
                string url = hit["url"]?.ToString() ?? string.Empty;
                int layerAt = url.LastIndexOf('/');

                if ((url.EndsWith(suffix, StringComparison.OrdinalIgnoreCase)
                        || (layerAt > 0 && int.TryParse(url[(layerAt + 1)..], NumberStyles.None, CultureInfo.InvariantCulture, out _)
                            && url[..layerAt].EndsWith(suffix, StringComparison.OrdinalIgnoreCase)))
                    && hit["id"]?.ToString() is { Length: > 0 } id)
                {
                    return id;
                }
            }

            start = body["nextStart"]?.GetValue<int>() ?? -1;
        }

        return null;
    }

    /// <summary>A pie's slices, one colour for each value of its category field and a grey for null and blank (the designer's colourSlices); empty when the layer does not answer.</summary>
    private static async Task<JsonArray> SliceColoursAsync(McpToolContext c, string service, int layer, string field, CancellationToken t)
    {
        JsonArray infos = [];
        Dictionary<string, string> query = F();
        query["where"] = "1=1";
        query["returnGeometry"] = "false";
        query["groupByFieldsForStatistics"] = field;
        query["outStatistics"] = new JsonArray(new JsonObject { ["statisticType"] = "count", ["onStatisticField"] = field, ["outStatisticFieldName"] = "n" }).ToJsonString();
        RestAnswer answered = await c.Rest.SendAsync(new RestRequest("GET", $"/rest/services/{service}/FeatureServer/{layer}/query", query), t).ConfigureAwait(false);

        static JsonNode Fill(string colour) => new JsonObject
        {
            ["type"] = "esriSFS",
            ["style"] = "esriSFSSolid",
            ["color"] = new JsonArray([.. colour.Split(',').Select(n => (JsonNode)int.Parse(n, CultureInfo.InvariantCulture)), 255]),
            ["outline"] = new JsonObject { ["type"] = "esriSLS", ["style"] = "esriSLSSolid", ["width"] = 0 },
        };

        if (!answered.Refused && answered.Json?["features"] is JsonArray features)
        {
            int i = 0;

            foreach (JsonNode? value in features.OfType<JsonObject>()
                .Select(f => (f["attributes"] as JsonObject)?.FirstOrDefault(p => string.Equals(p.Key, field, StringComparison.OrdinalIgnoreCase)).Value)
                .Where(v => v is not null && v.ToString().Length > 0)
                .Take(50))
            {
                infos.Add(new JsonObject
                {
                    ["label"] = value!.ToString(),
                    ["value"] = value.DeepClone(),
                    ["symbol"] = Fill(Slices[i++ % Slices.Length]),
                });
            }
        }

        infos.Add(new JsonObject { ["label"] = "null", ["value"] = null, ["symbol"] = Fill("214,214,214") });
        infos.Add(new JsonObject { ["label"] = "blank", ["value"] = string.Empty, ["symbol"] = Fill("214,214,214") });

        return infos;
    }

    // ------------------------------------------------------------------------------------------------------- the layout

    private static (JsonObject View, JsonObject Root, JsonArray Widgets) Containers(JsonObject raw)
    {
        JsonObject view = raw["desktopView"] as JsonObject ?? raw;

        if (view["widgets"] is not JsonArray)
        {
            view["widgets"] = new JsonArray();
        }

        if (view["layout"] is not JsonObject)
        {
            view["layout"] = new JsonObject();
        }

        JsonObject layout = (JsonObject)view["layout"]!;

        if (layout["rootElement"] is not JsonObject)
        {
            layout["rootElement"] = new JsonObject { ["type"] = "stackLayoutElement", ["orientation"] = "col", ["width"] = 1, ["height"] = 1, ["elements"] = new JsonArray() };
        }

        return (view, (JsonObject)layout["rootElement"]!, (JsonArray)view["widgets"]!);
    }

    /// <summary>Every widget of a dashboard, the header's selectors too — the designer's <c>allWidgets</c>.</summary>
    internal static IReadOnlyList<JsonObject> AllWidgets(JsonObject raw)
    {
        (JsonObject view, _, JsonArray widgets) = Containers(raw);
        JsonObject? header = view["header"] as JsonObject ?? raw["headerPanel"] as JsonObject;

        return [.. widgets.OfType<JsonObject>().Concat((header?["selectors"] as JsonArray ?? []).OfType<JsonObject>()).Where(w => w["id"] is not null)];
    }

    private static (JsonObject Node, JsonObject? Parent, int Index)? FindElement(JsonNode? node, string id, JsonObject? parent = null)
    {
        if (node is not JsonObject element)
        {
            return null;
        }

        if (element["type"]?.ToString() == "itemLayoutElement" && element["id"]?.ToString() == id)
        {
            return (element, parent, parent?["elements"] is JsonArray siblings ? siblings.IndexOf(element) : -1);
        }

        foreach (JsonNode? child in element["elements"] as JsonArray ?? [])
        {
            if (FindElement(child, id, element) is { } hit)
            {
                return hit;
            }
        }

        return null;
    }

    private static double Fraction(JsonObject element, string along) =>
        element[along] is JsonValue v && v.TryGetValue(out double d) && d > 0 ? d : 0;

    private static void Rebalance(JsonObject stack)
    {
        JsonObject[] kids = [.. (stack["elements"] as JsonArray ?? []).OfType<JsonObject>()];

        if (kids.Length == 0)
        {
            return;
        }

        string along = stack["orientation"]?.ToString() == "row" ? "height" : "width";
        string across = along == "height" ? "width" : "height";

        foreach (JsonObject kid in kids)
        {
            kid[along] = 1.0 / kids.Length;
            kid[across] = 1;
        }
    }

    private static void NormaliseFractions(JsonObject stack)
    {
        JsonObject[] kids = [.. (stack["elements"] as JsonArray ?? []).OfType<JsonObject>()];
        string along = stack["orientation"]?.ToString() == "row" ? "height" : "width";
        double total = kids.Sum(k => Fraction(k, along));

        if (!(total > 0))
        {
            Rebalance(stack);

            return;
        }

        foreach (JsonObject kid in kids)
        {
            kid[along] = Fraction(kid, along) / total;
        }
    }

    /// <summary>
    /// Adds a widget to a dashboard — into the widget list and into the layout, beside <paramref name="nextTo"/> on a side, or
    /// at the end of the root when there is none (dashboard-core.js <c>addWidget</c>). A widget beside one that is in a tab is
    /// put at the end of the root instead.
    /// </summary>
    internal static void AddDashboardWidget(JsonObject raw, JsonObject widget, string? nextTo, string side)
    {
        if (side is not ("left" or "right" or "above" or "below"))
        {
            throw new McpArgumentException("'side' is left, right, above or below.");
        }

        (_, JsonObject root, JsonArray widgets) = Containers(raw);
        widgets.Add(widget);
        JsonObject item = new() { ["type"] = "itemLayoutElement", ["id"] = widget["id"]!.ToString(), ["width"] = 1, ["height"] = 1 };
        (JsonObject Node, JsonObject? Parent, int Index)? hit = nextTo is { Length: > 0 } ? FindElement(root, nextTo) : null;

        if (nextTo is { Length: > 0 } && hit is null)
        {
            throw new McpArgumentException($"The dashboard's layout has no widget '{nextTo}' to put it beside.");
        }

        if (hit is null || hit.Value.Parent is null || hit.Value.Parent["type"]?.ToString() == "tabsLayoutElement")
        {
            if (root["elements"] is not JsonArray)
            {
                root["elements"] = new JsonArray();
            }

            ((JsonArray)root["elements"]!).Add(item);
            Rebalance(root);

            return;
        }

        string dir = side is "above" or "below" ? "row" : "col";
        bool after = side is "right" or "below";
        JsonObject parent = hit.Value.Parent;
        JsonObject neighbour = hit.Value.Node;
        JsonArray siblings = (JsonArray)parent["elements"]!;

        if (parent["type"]?.ToString() == "stackLayoutElement" && parent["orientation"]?.ToString() == dir)
        {
            string along = dir == "row" ? "height" : "width";
            double half = (Fraction(neighbour, along) is > 0 and var f ? f : 1.0 / siblings.Count) / 2;
            neighbour[along] = half;
            item[along] = half;
            item[dir == "row" ? "width" : "height"] = 1;
            siblings.Insert(after ? hit.Value.Index + 1 : hit.Value.Index, item);
            NormaliseFractions(parent);

            return;
        }

        // Across the parent's direction: the neighbour and the new widget go into a stack of their own, in its place.
        int at = hit.Value.Index;
        JsonNode? width = neighbour["width"]?.DeepClone();
        JsonNode? height = neighbour["height"]?.DeepClone();
        siblings.RemoveAt(at);
        neighbour["width"] = 1;
        neighbour["height"] = 1;
        JsonObject stack = new()
        {
            ["type"] = "stackLayoutElement",
            ["id"] = Guid.NewGuid().ToString(),
            ["orientation"] = dir,
            ["width"] = width,
            ["height"] = height,
            ["elements"] = after ? new JsonArray(neighbour, item) : new JsonArray(item, neighbour),
        };
        Rebalance(stack);
        siblings.Insert(at, stack);
    }

    /// <summary>Removes a widget from the list, the header's selectors, the layout and every action's targets (dashboard-core.js <c>removeWidget</c>).</summary>
    internal static void RemoveDashboardWidget(JsonObject raw, string id)
    {
        (JsonObject view, JsonObject root, JsonArray widgets) = Containers(raw);

        for (int i = widgets.Count - 1; i >= 0; i--)
        {
            if (widgets[i] is JsonObject w && w["id"]?.ToString() == id)
            {
                widgets.RemoveAt(i);
            }
        }

        JsonObject? header = view["header"] as JsonObject ?? raw["headerPanel"] as JsonObject;

        if (header?["selectors"] is JsonArray selectors)
        {
            for (int i = selectors.Count - 1; i >= 0; i--)
            {
                if (selectors[i] is JsonObject s && s["id"]?.ToString() == id)
                {
                    selectors.RemoveAt(i);
                }
            }
        }

        PruneLayout(root, id);

        foreach (JsonObject w in widgets.OfType<JsonObject>().Concat((header?["selectors"] as JsonArray ?? []).OfType<JsonObject>()).ToList())
        {
            if (w["events"] is not JsonArray events)
            {
                continue;
            }

            foreach (JsonObject e in events.OfType<JsonObject>())
            {
                if (e["actions"] is not JsonArray actions)
                {
                    continue;
                }

                foreach (JsonObject action in actions.OfType<JsonObject>())
                {
                    if (action["targets"] is JsonArray targets)
                    {
                        for (int i = targets.Count - 1; i >= 0; i--)
                        {
                            if (targets[i] is JsonObject target && (target["targetId"]?.ToString() ?? string.Empty).Split('#')[0] == id)
                            {
                                targets.RemoveAt(i);
                            }
                        }
                    }
                }

                for (int i = actions.Count - 1; i >= 0; i--)
                {
                    if (actions[i] is JsonObject action
                        && (action["targets"] is JsonArray left ? left.Count == 0 : (action["targetId"]?.ToString() ?? string.Empty).Split('#')[0] == id))
                    {
                        actions.RemoveAt(i);
                    }
                }
            }

            for (int i = events.Count - 1; i >= 0; i--)
            {
                if (events[i] is JsonObject e && (e["actions"] as JsonArray ?? []).Count == 0)
                {
                    events.RemoveAt(i);
                }
            }
        }
    }

    /// <summary>Takes an item out of the layout tree, collapsing a container left with one child or none.</summary>
    private static void PruneLayout(JsonObject node, string id)
    {
        if (node["elements"] is not JsonArray elements)
        {
            return;
        }

        List<JsonObject> kept = [.. elements.OfType<JsonObject>().Where(e => !(e["type"]?.ToString() == "itemLayoutElement" && e["id"]?.ToString() == id))];

        foreach (JsonObject child in kept)
        {
            PruneLayout(child, id);
        }

        kept = [.. kept.Where(e => e["type"]?.ToString() == "itemLayoutElement" || (e["elements"] as JsonArray ?? []).Count > 0)];
        kept = [.. kept.Select(e =>
        {
            if (e["type"]?.ToString() == "stackLayoutElement" && e["elements"] is JsonArray { Count: 1 } one && one[0] is JsonObject only)
            {
                JsonNode? width = e["width"]?.DeepClone();
                JsonNode? height = e["height"]?.DeepClone();
                one.RemoveAt(0);
                only["width"] = width;
                only["height"] = height;

                return only;
            }

            return e;
        })];

        elements.Clear();

        foreach (JsonObject e in kept)
        {
            elements.Add(e);
        }

        if (node["type"]?.ToString() == "stackLayoutElement")
        {
            NormaliseFractions(node);
        }
    }
}
