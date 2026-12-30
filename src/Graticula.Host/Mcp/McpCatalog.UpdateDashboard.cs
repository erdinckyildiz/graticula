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
    public const int MostWidgetsAtOnce = 16;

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

            if (await AddWidgetsAsync(c, document, a["addWidgets"] as JsonArray, "addWidgets", notes, changed, t).ConfigureAwait(false) is { } bad)
            {
                return bad;
            }
        }

        // Through the item's own update, with the document as `text`, as the designer saves it.
        Dictionary<string, string> form = F();
        form["text"] = document.ToJsonString();
        RestAnswer saved = await c.Rest.SendAsync(
            new RestRequest("POST", $"/sharing/rest/content/users/{Uri.EscapeDataString(WritesAs(c, owner))}/items/{id}/update", Form: form), t).ConfigureAwait(false);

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
        "gaugeWidget" => "Gauge",
        "tableWidget" => "Table",
        "legendWidget" => "Map legend",
        "richTextWidget" => "Rich text",
        "embeddedContentWidget" => "Embedded content",
        "categorySelectorWidget" => "Category selector",
        "numericSelectorWidget" => "Number selector",
        "dateSelectorWidget" => "Date selector",
        _ => throw new McpArgumentException($"'{type}' is not a widget this tool adds."),
    };

    /// <summary>The kinds a widget spec names, in the order the tools' descriptions list them.</summary>
    internal const string WidgetKinds = "indicator, gauge, chart, list, table, details, map, legend, text, embed, categorySelector, numberSelector or dateSelector";

    /// <summary>One widget, as <c>create_dashboard</c> and <c>update_dashboard</c> take it.</summary>
    private static Schema WidgetShape() => new Schema()
        .Text("type", "What kind it is.", true, "indicator", "gauge", "chart", "list", "table", "details", "map", "legend", "text", "embed", "categorySelector", "numberSelector", "dateSelector")
        .Text("name", "Its name in the designer.")
        .Text("caption", "The heading over it.")
        .Text("layer", "Its data, as folder/name/{layer id}: every kind but map, legend, text and embed.")
        .Text("statistic", "What an indicator, gauge or chart shows.", false, "count", "sum", "avg", "min", "max")
        .Text("field", "The field a sum, average, minimum or maximum is of, or the field a number or date selector filters by.")
        .Text("groupBy", "A chart's or category selector's field.")
        .Text("chart", "A chart's kind. Default bar.", false, "bar", "pie")
        .Texts("fields", "The fields a list or table shows; a list's first is its bold line.")
        .Number("max", "A gauge's end. Default a count's or sum's total over the whole layer, or the field's greatest value for avg, min and max.")
        .Text("mapItemId", "The web map a map widget shows.")
        .Text("text", "What a text widget says; a blank line starts a new paragraph.")
        .Text("url", "An embed's https address.")
        .Text("content", "What an embed shows.", false, "image", "document", "video");

    /// <summary>
    /// Widgets that hold one figure or one control: they share a short band, four to a row (the grid's small kind). A
    /// gauge is not one: its arc was cut off in the short row (dev, 2026-12-16).
    /// </summary>
    private static bool IsSmallWidget(string type) => type is "indicatorWidget" or "richTextWidget"
        or "categorySelectorWidget" or "numericSelectorWidget" or "dateSelectorWidget";

    /// <summary>A caption as the designer writes one: a heading of the text, escaped by the markup type.</summary>
    private static string Caption(string text) => $"<h3>{Graticula.Core.Markup.Html.Text(text)}</h3>";

    private static JsonNode Parse(string json) => JsonNode.Parse(json)!;

    /// <summary>A chart text of a weight, as the designer's <c>TEXT</c> writes one, ready to put into JSON.</summary>
    private static string ChartText(string weight) =>
        new JsonObject { ["type"] = "chartText", ["visible"] = true, ["content"] = new JsonObject { ["type"] = "esriTS", ["angle"] = 0, ["font"] = new JsonObject { ["family"] = "inherit", ["style"] = "normal", ["weight"] = weight } } }.ToJsonString();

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

    internal static string WidgetType(string kind, string? chart) => kind.Trim() switch
    {
        "indicator" => "indicatorWidget",
        "list" => "listWidget",
        "details" => "detailsWidget",
        "map" => "mapWidget",
        "gauge" => "gaugeWidget",
        "table" => "tableWidget",
        "legend" => "legendWidget",
        "text" => "richTextWidget",
        "embed" => "embeddedContentWidget",
        "categorySelector" => "categorySelectorWidget",
        "numberSelector" => "numericSelectorWidget",
        "dateSelector" => "dateSelectorWidget",
        "chart" => chart switch
        {
            null or "" or "bar" => "serialChartWidget",
            "pie" => "pieChartWidget",
            _ => throw new McpArgumentException("A chart is bar or pie."),
        },
        var other => throw new McpArgumentException($"'{other}' is not a widget this tool adds: {WidgetKinds}."),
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
            case "gaugeWidget":
                // Whole, as the designer writes it: ArcGIS Dashboards stops with a fatal error on a gauge without its arc
                // (measured 2026-11-24, ADR-320 condition 2), and draws no value without the two guides (observed, 4.33.0).
                widget["valueType"] = "statistic";
                widget["style"] = "progress";
                widget["displayAsPercentage"] = false;
                widget["datasets"] = Parse("""[{"type":"staticDataset","name":"min","data":0},{"type":"staticDataset","name":"max","data":100}]""");
                widget["valueFormat"] = Format("value");
                widget["chartConfig"] = Parse($$$"""
                    {"version":"9.7.0","type":"chart","subType":"statisticGauge","innerRadius":75,"startAngle":-210,"endAngle":30,
                     "axes":[{"type":"chartAxis","visible":true,"title":{{{ChartText("bold")}}},
                       "valueFormat":{"type":"number","intlOptions":{"style":"decimal","notation":"standard","minimumFractionDigits":0,"maximumFractionDigits":1}},
                       "lineSymbol":{"type":"esriSLS","style":"esriSLSSolid","color":[200,200,200,255],"width":0},
                       "labels":{{{ChartText("normal")}}},
                       "guides":[{"type":"chartGuide","name":"background","visible":true,"above":false,"start":"0%","end":"100%","tooltipReverseColor":true,"style":{"type":"esriSFS","style":"esriSFSSolid","color":[214,214,214,255]}},
                         {"type":"chartGuide","name":"value","visible":true,"above":false,"start":"0%","tooltipReverseColor":true,"style":{"type":"esriSFS","style":"esriSFSSolid","color":[20,158,206,255]}}],
                       "innerLabel":{"type":"chartText","visible":true,"content":{"type":"esriTS","angle":0,"font":{"family":"inherit","style":"normal","weight":"normal"},"verticalAlignment":"middle"}},
                       "needle":{"type":"gaugeNeedle","visible":false,"startWidth":8,"endWidth":1,"innerRadius":0,"symbol":{"type":"esriSFS","style":"esriSFSSolid","color":[80,80,80,255]}},
                       "ticks":{"type":"gaugeAxisTick","visible":false},"onlyShowFirstAndLastLabels":true}],
                     "series":[{"type":"gaugeSeries","id":"main","name":"main","x":"{{{count1}}}","dataLabels":{{{ChartText("normal")}}},"dataTooltipVisible":true,"dataTooltipReverseColor":true}]}
                    """);
                widget["colorThresholds"] = new JsonArray();
                break;
            case "tableWidget":
                // As the app writes one (observed, 4.33.0): the fields in dataSettings, each column's look in columnSettings.
                widget["datasets"] = new JsonArray();
                widget["dataSettings"] = Parse("""{"type":"features","valueFields":[]}""");
                widget["columnSettings"] = new JsonArray();
                widget["tableSettings"] = Parse("""
                    {"layout":"fit-columns","scale":"medium","hoverText":false,"rowStriping":false,"selectionMode":"single",
                     "verticalGrid":{"thickness":1},"horizontalGrid":{"thickness":1},"headerSettings":{"rule":{"thickness":3}}}
                    """);
                widget["editingEnabled"] = false;
                widget["editColumnPlacement"] = "end";
                break;
            case "legendWidget":
                widget["mapWidgetId"] = string.Empty;
                break;
            case "richTextWidget":
                widget["text"] = "<p>Text</p>";
                break;
            case "embeddedContentWidget":
                widget["url"] = string.Empty;
                widget["contentType"] = "image";
                widget["imageRefreshInterval"] = 0;
                break;
            case "categorySelectorWidget":
                widget["category"] = Parse("""{"type":"groupByValues","nullLabel":"Null","blankLabel":"Blank","labelOverrides":[]}""");
                widget["selection"] = Parse("""{"type":"single","operator":"equal","allowNone":true,"noneLabelPlacement":"first"}""");
                widget["displayType"] = "dropdown";
                widget["datasets"] = new JsonArray();
                widget["events"] = new JsonArray();
                break;
            case "numericSelectorWidget":
                // As the app writes one (observed, 4.33.0): no dataset, fixed limits, the defaults it filters with.
                widget["datasets"] = new JsonArray();
                widget["events"] = new JsonArray();
                widget["displayType"] = "spinner";
                widget["selectionType"] = "range";
                widget["operator"] = "equal";
                widget["allowNone"] = true;
                widget["firstDefault"] = null;
                widget["secondDefault"] = null;
                widget["increment"] = 1;
                widget["precision"] = 0;
                widget["valueFormat"] = Parse("""{"name":"value","prefix":false,"style":"decimal","useGrouping":true}""");
                widget["constraint"] = Parse("""{"type":"fixed","lowerLimit":0,"upperLimit":100}""");
                widget["presentationMode"] = "dropdown";
                break;
            case "dateSelectorWidget":
                widget["optionType"] = "datePicker";
                widget["datePickerOption"] = Parse("""{"type":"datePicker","selectionType":"range","operator":"between","minDefaultValue":null,"maxDefaultValue":null}""");
                widget["events"] = new JsonArray();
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

    /// <summary>
    /// Builds and lays out a call's widgets, then wires its selectors and legends; a failure to answer with, or null.
    /// Shared by <c>update_dashboard</c>'s addWidgets and <c>create_dashboard</c>'s widgets.
    /// </summary>
    internal static async Task<McpToolResult?> AddWidgetsAsync(McpToolContext c, JsonObject document, JsonArray? specs, string argument,
        List<string> notes, List<string> changed, CancellationToken t)
    {
        if (specs is { Count: > MostWidgetsAtOnce })
        {
            throw new McpArgumentException($"At most {MostWidgetsAtOnce} widgets are added at a time.");
        }

        List<JsonObject> added = [];

        foreach (JsonNode? node in specs ?? [])
        {
            if (node.ObjectOrNull() is not { } spec)
            {
                throw new McpArgumentException($"Each of '{argument}' is an object {{type, ...}}.");
            }

            (JsonObject? widget, McpToolResult? bad) = await BuildWidgetAsync(c, spec, document, notes, t).ConfigureAwait(false);

            if (widget is null)
            {
                return bad!;
            }

            AddDashboardWidget(document, widget, spec.Optional("nextTo"), spec.Optional("side") ?? "right");
            added.Add(widget);
            changed.Add($"added '{widget["name"]}' ({widget["type"]})");
        }

        await WireAddedWidgetsAsync(c, document, added, notes, t).ConfigureAwait(false);

        return null;
    }

    /// <summary>
    /// A widget from a spec. Selectors and legends are wired after every widget of the call is in the dashboard
    /// (<see cref="WireAddedWidgetsAsync"/>): what a selector filters, and the map a legend reads, may come after it.
    /// </summary>
    private static async Task<(JsonObject? Widget, McpToolResult? Failure)> BuildWidgetAsync(
        McpToolContext c, JsonObject spec, JsonObject document, List<string> notes, CancellationToken t)
    {
        string type = WidgetType(spec.Required("type"), spec.Optional("chart"));
        JsonObject widget = WidgetTemplate(type, document, spec.Optional("name"));

        if (spec.Optional("caption") is { Length: > 0 } caption)
        {
            widget["caption"] = Caption(caption);
        }

        switch (type)
        {
            case "mapWidget":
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

            case "richTextWidget":
            {
                string text = spec.Optional("text") ?? throw new McpArgumentException("A text widget needs 'text': what it says. A blank line starts a new paragraph.");
                string[] paragraphs = [.. text.Replace("\r\n", "\n", StringComparison.Ordinal).Split("\n\n").Select(p => p.Trim()).Where(p => p.Length > 0)];
                widget["text"] = paragraphs.Length == 0 ? "<p></p>"
                    : string.Concat(paragraphs.Select(p => $"<p>{Graticula.Core.Markup.Html.Text(p).ToString().Replace("\n", "<br>", StringComparison.Ordinal)}</p>"));

                return (widget, null);
            }

            case "embeddedContentWidget":
            {
                string url = spec.Optional("url") ?? throw new McpArgumentException("An embed widget needs 'url': the https address of the picture, page or video it shows.");

                if (!Uri.TryCreate(url, UriKind.Absolute, out Uri? address) || address.Scheme != Uri.UriSchemeHttps)
                {
                    throw new McpArgumentException("An embed's 'url' is an https address.");
                }

                string content = spec.Optional("content") ?? (System.Text.RegularExpressions.Regex.IsMatch(address.AbsolutePath, @"\.(png|jpe?g|gif|webp|svg)$", System.Text.RegularExpressions.RegexOptions.IgnoreCase) ? "image" : "document");

                if (content is not ("image" or "document" or "video"))
                {
                    throw new McpArgumentException("An embed's 'content' is image, document or video.");
                }

                widget["url"] = address.AbsoluteUri;
                widget["contentType"] = content;

                return (widget, null);
            }

            case "legendWidget":
                // Its map is named after every widget of the call is in (a map added after it in the same call counts).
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
        LayerAt at = new(service, layerNumber);

        JsonObject FieldNamed(string name, string what) =>
            fields.FirstOrDefault(f => string.Equals(f["name"]?.ToString(), name, StringComparison.OrdinalIgnoreCase))
            ?? throw new McpArgumentException($"The layer has no field '{name}' {what}. Its fields: {string.Join(", ", fields.Select(f => f["name"]?.ToString()))}.");

        // The selectors that carry no dataset: the layer and field they filter by are kept for the wiring.
        if (type is "numericSelectorWidget" or "dateSelectorWidget")
        {
            string fieldName = spec.Optional("field") ?? throw new McpArgumentException($"A {(type == "dateSelectorWidget" ? "date" : "number")} selector needs 'field': the {(type == "dateSelectorWidget" ? "date" : "number")} field it filters by.");
            JsonObject field = FieldNamed(fieldName, "to filter by");
            string fieldType = field["type"]?.ToString() ?? string.Empty;
            bool fits = type == "dateSelectorWidget"
                ? fieldType is "esriFieldTypeDate" or "esriFieldTypeDateOnly" or "esriFieldTypeTimestampOffset"
                : fieldType is "esriFieldTypeInteger" or "esriFieldTypeSmallInteger" or "esriFieldTypeBigInteger" or "esriFieldTypeDouble" or "esriFieldTypeSingle";

            if (!fits)
            {
                throw new McpArgumentException($"'{field["name"]}' is a {fieldType.Replace("esriFieldType", string.Empty, StringComparison.Ordinal)} field; a {(type == "dateSelectorWidget" ? "date selector needs a date" : "number selector needs a number")} field.");
            }

            if (type == "numericSelectorWidget")
            {
                (double? low, double? high) = await RangeOfAsync(c, at, field["name"]!.ToString(), t).ConfigureAwait(false);

                if (low is not null && high is not null)
                {
                    widget["constraint"] = new JsonObject { ["type"] = "fixed", ["lowerLimit"] = Math.Floor(low.Value), ["upperLimit"] = Math.Ceiling(high.Value) };
                }
                else
                {
                    notes.Add($"'{widget["name"]}' could not read the range of '{field["name"]}', so it runs from 0 to 100; set it in the designer.");
                }
            }

            widget[SelectorFilterKey] = new JsonObject { ["itemId"] = itemId, ["layerId"] = layerNumber, ["field"] = field["name"]!.ToString() };

            return (widget, null);
        }

        string statisticType = spec.Optional("statistic")?.ToLowerInvariant() ?? "count";

        if (statisticType is not ("count" or "sum" or "avg" or "min" or "max"))
        {
            throw new McpArgumentException("'statistic' is count, sum, avg, min or max.");
        }

        string statisticField = statisticType == "count" ? oid : spec.Optional("field") ?? throw new McpArgumentException($"A {statisticType} is of a field: say 'field'.");

        if (statisticType != "count")
        {
            statisticField = FieldNamed(statisticField, $"to take the {statisticType} of")["name"]!.ToString();
        }

        string statistic = StatisticName(statisticType, statisticField);
        JsonObject definition = new() { ["statisticType"] = statisticType, ["onStatisticField"] = statisticField, ["outStatisticFieldName"] = statistic };

        switch (type)
        {
            case "indicatorWidget" or "gaugeWidget":
                main["statisticDefinitions"] = new JsonArray(definition);

                if (widget["caption"] is null && layerTitle.Length > 0)
                {
                    string basis = statisticType == "count" ? $"Count of {layerTitle}" : $"{statisticType} of {statisticField}";
                    string title = basis;
                    HashSet<string> taken = [.. AllWidgets(document).Select(w => w["caption"]?.ToString() ?? string.Empty)];

                    for (int n = 2; taken.Contains(Caption(title)); n++)
                    {
                        title = $"{basis} ({n})";
                    }

                    widget["caption"] = Caption(title);
                }

                if (type == "gaugeWidget")
                {
                    widget["chartConfig"]!["series"]![0]!["x"] = statistic;

                    // The arc's end: what was said, else what the value can reach over the whole layer, so a filtered
                    // value is read against all of it. A gauge left at 0 to 100 showed a count of a million as a full
                    // arc. A count or a sum reaches its own total; an average, a least or a greatest value reaches the
                    // field's greatest, and its own total would be a full arc before any filter and past the end after
                    // one (an average capacity on dev, 2026-12-26: 100.5 of 100.5).
                    JsonObject reach = statisticType is "count" or "sum" ? definition
                        : new JsonObject { ["statisticType"] = "max", ["onStatisticField"] = statisticField, ["outStatisticFieldName"] = "high" };
                    double? max = spec["max"] is JsonValue m && m.TryGetValue(out double said) ? said : await StatisticOfAsync(c, at, reach, t).ConfigureAwait(false);

                    if (max is > 0)
                    {
                        ((JsonArray)widget["datasets"]!)[1]!["data"] = max.Value;
                    }
                    else
                    {
                        notes.Add($"'{widget["name"]}' runs from 0 to 100: say 'max' for the end of its arc.");
                    }

                    widget["datasets"]!.AsArray().Add(main);

                    return (widget, null);
                }

                break;
            case "serialChartWidget" or "pieChartWidget" or "categorySelectorWidget":
            {
                string? group = await GroupFieldAsync(c, at, fields, spec.Optional("groupBy") ?? spec.Optional("field"), widget["name"]!.ToString(), notes, t).ConfigureAwait(false);

                if (type == "categorySelectorWidget")
                {
                    group ??= firstText ?? oid;
                    main["groupByFields"] = new JsonArray(group);
                    main["orderByFields"] = new JsonArray($"{group} asc");
                    main["maxFeatures"] = 100;
                    main["statisticDefinitions"] = new JsonArray(new JsonObject
                    {
                        ["statisticType"] = "count",
                        ["onStatisticField"] = group,
                        ["outStatisticFieldName"] = StatisticName("count", group),
                    });
                    widget[SelectorFilterKey] = new JsonObject { ["itemId"] = itemId, ["layerId"] = layerNumber, ["field"] = group };

                    break;
                }

                group ??= string.Empty;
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
            }

            case "listWidget":
            {
                main["maxFeatures"] = 100;
                string[] shown = [.. (spec.Texts("fields") ?? [firstText ?? oid]).Select(f => FieldNamed(f, "to list")["name"]!.ToString())];
                widget["text"] = string.Concat(shown.Select((f, i) => i == 0 ? $"<p><b>{{field/{f}}}</b></p>" : $"<p>{{field/{f}}}</p>"));

                // The bold first line is what a reader scans by: a field that is mostly empty leaves the list without one.
                if (await EmptyShareAsync(c, at, fields.First(f => f["name"]!.ToString() == shown[0]), t).ConfigureAwait(false) is >= EmptyEnough and var empty)
                {
                    notes.Add(string.Create(CultureInfo.InvariantCulture, $"'{shown[0]}' is empty in {empty * 100:0}% of the features, and it is the list's bold first line: put a field that is filled first."));
                }

                break;
            }

            case "tableWidget":
            {
                main["maxFeatures"] = 100;
                string[] columns = spec.Texts("fields") is { } asked
                    ? [.. asked.Select(f => FieldNamed(f, "to show")["name"]!.ToString())]
                    : [.. fields.Where(f => f["type"]?.ToString() is not ("esriFieldTypeGeometry" or "esriFieldTypeOID" or "esriFieldTypeGlobalID")).Take(6).Select(f => f["name"]!.ToString())];
                widget["dataSettings"] = new JsonObject { ["type"] = "features", ["valueFields"] = new JsonArray([.. columns.Select(n => (JsonNode)n)]) };
                widget["columnSettings"] = new JsonArray([.. columns.Select(n =>
                {
                    JsonObject f = fields.First(x => x["name"]!.ToString() == n);
                    bool numeric = f["type"]?.ToString() is "esriFieldTypeInteger" or "esriFieldTypeSmallInteger" or "esriFieldTypeBigInteger" or "esriFieldTypeDouble" or "esriFieldTypeSingle" or "esriFieldTypeOID";

                    return (JsonNode)new JsonObject
                    {
                        ["title"] = f["alias"]?.ToString() is { Length: > 0 } alias ? alias : n,
                        ["fieldName"] = n,
                        ["textAlign"] = numeric ? "right" : "left",
                        ["isBold"] = false,
                        ["isItalic"] = false,
                        ["isUnderlined"] = false,
                    };
                })]);

                break;
            }

            case "detailsWidget":
                main["maxFeatures"] = 10;
                break;
            default:
                throw new McpArgumentException($"'{type}' is not a widget this tool adds.");
        }

        widget["datasets"] = new JsonArray(main);

        return (widget, null);
    }

    /// <summary>Where a widget's layer is: the service as folder/name and the layer's number.</summary>
    private readonly record struct LayerAt(string Service, int Layer)
    {
        public string Query => $"/rest/services/{Service}/FeatureServer/{Layer}/query";
    }

    /// <summary>
    /// The share of features at which a field counts as mostly empty. The 2026-12-16 dashboard grouped 1.66 million
    /// buildings by a field that was null in 1.5 million of them, and its chart was one bar.
    /// </summary>
    private const double EmptyEnough = 0.5;

    /// <summary>
    /// The field a chart or a category selector groups by. One that was named is checked, and kept with a note when it
    /// is mostly empty. Otherwise the first text field with between 2 and 25 values, no value held by one feature only,
    /// and mostly filled (the designer's <c>groupFieldOf</c>, with the emptiness added); else the first text field, said.
    /// </summary>
    private static async Task<string?> GroupFieldAsync(McpToolContext c, LayerAt at, JsonObject[] fields, string? named, string widget,
        List<string> notes, CancellationToken t)
    {
        if (named is { Length: > 0 })
        {
            JsonObject field = fields.FirstOrDefault(f => string.Equals(f["name"]?.ToString(), named, StringComparison.OrdinalIgnoreCase))
                ?? throw new McpArgumentException($"The layer has no field '{named}' to group by. Its fields: {string.Join(", ", fields.Select(f => f["name"]?.ToString()))}.");
            string name = field["name"]!.ToString();

            if (await EmptinessAsync(c, at, field, t).ConfigureAwait(false) is >= EmptyEnough and var empty)
            {
                notes.Add(string.Create(CultureInfo.InvariantCulture, $"'{name}' is empty in {empty * 100:0}% of the features, so '{widget}' shows mostly one bar of nulls: group by a field that is filled, or filter the empty ones out in the designer."));
            }

            return name;
        }

        // A field whose values repeat, however empty: grouping by one whose every value differs - an id - draws one bar per feature.
        (string Name, double Empty)? repeating = null;

        foreach (JsonObject field in fields.Where(f => f["type"]?.ToString() is "esriFieldTypeString" or "esriFieldTypeSmallInteger").Take(8))
        {
            string name = field["name"]!.ToString();

            if (await GroupsOfAsync(c, at, name, t).ConfigureAwait(false) is not { Distinct: >= 2, Largest: > 1 } groups)
            {
                continue;
            }

            double empty = await EmptyShareAsync(c, at, field, t).ConfigureAwait(false) ?? groups.Empty;

            if (groups.Distinct <= 25 && empty < EmptyEnough)
            {
                notes.Add($"'{widget}' groups by '{name}', which has {groups.Distinct} values; say 'groupBy' to choose another.");

                return name;
            }

            if (repeating is null || empty < repeating.Value.Empty)
            {
                repeating = (name, empty);
            }
        }

        if (repeating is { } fallback)
        {
            notes.Add(string.Create(CultureInfo.InvariantCulture, $"'{widget}' groups by '{fallback.Name}', which is empty in {fallback.Empty * 100:0}% of the features; no text field has between 2 and 25 values with most features filled, so say 'groupBy' to choose another."));

            return fallback.Name;
        }

        string? first = fields.FirstOrDefault(f => f["type"]?.ToString() == "esriFieldTypeString")?["name"]?.ToString();
        notes.Add(first is null
            ? $"'{widget}' has no category: the layer has no text field, so say 'groupBy'."
            : $"'{widget}' groups by '{first}', the layer's first text field, though no text field has values that repeat; say 'groupBy' to choose another.");

        return first;
    }

    /// <summary>A field's empty share by count, else as its groups say, else null.</summary>
    private static async Task<double?> EmptinessAsync(McpToolContext c, LayerAt at, JsonObject field, CancellationToken t) =>
        await EmptyShareAsync(c, at, field, t).ConfigureAwait(false)
        ?? (await GroupsOfAsync(c, at, field["name"]!.ToString(), t).ConfigureAwait(false))?.Empty;

    /// <summary>A field's groups as the layer counts them: how many values, the largest group, and the share that is null or blank. Null when the layer does not answer.</summary>
    private static async Task<(int Distinct, long Largest, double Empty)?> GroupsOfAsync(McpToolContext c, LayerAt at, string field, CancellationToken t)
    {
        Dictionary<string, string> query = F();
        query["where"] = "1=1";
        query["returnGeometry"] = "false";
        query["groupByFieldsForStatistics"] = field;
        query["outStatistics"] = new JsonArray(new JsonObject { ["statisticType"] = "count", ["onStatisticField"] = field, ["outStatisticFieldName"] = "n" }).ToJsonString();
        RestAnswer answered = await c.Rest.SendAsync(new RestRequest("GET", at.Query, query), t).ConfigureAwait(false);

        if (answered.Refused || answered.Json?["features"] is not JsonArray features)
        {
            return null;
        }

        int distinct = 0;
        long largest = 0, total = 0, empty = 0;

        foreach (JsonObject attributes in features.OfType<JsonObject>().Select(f => f["attributes"]).OfType<JsonObject>())
        {
            JsonNode? value = attributes.FirstOrDefault(p => string.Equals(p.Key, field, StringComparison.OrdinalIgnoreCase)).Value;
            long n = attributes["n"] is JsonValue v && v.TryGetValue(out long count) ? count : 0;
            total += n;

            if (value is null || value.ToString().Length == 0)
            {
                empty += n;
                continue;
            }

            distinct++;
            largest = Math.Max(largest, n);
        }

        return (distinct, largest, total > 0 ? (double)empty / total : 0);
    }

    /// <summary>The share of a layer's features where a field is null (or blank, for text). Null when the layer does not count.</summary>
    private static async Task<double?> EmptyShareAsync(McpToolContext c, LayerAt at, JsonObject field, CancellationToken t)
    {
        string name = field["name"]!.ToString();
        string where = field["type"]?.ToString() == "esriFieldTypeString" ? $"{name} IS NULL OR {name} = ''" : $"{name} IS NULL";
        long? all = await CountAsync(c, at, "1=1", t).ConfigureAwait(false);
        long? empty = all is > 0 ? await CountAsync(c, at, where, t).ConfigureAwait(false) : null;

        return all is > 0 && empty is not null ? (double)empty.Value / all.Value : null;
    }

    private static async Task<long?> CountAsync(McpToolContext c, LayerAt at, string where, CancellationToken t)
    {
        Dictionary<string, string> query = F();
        query["where"] = where;
        query["returnCountOnly"] = "true";
        RestAnswer answered = await c.Rest.SendAsync(new RestRequest("GET", at.Query, query), t).ConfigureAwait(false);

        return !answered.Refused && answered.Json?["count"] is JsonValue v && v.TryGetValue(out long n) ? n : null;
    }

    /// <summary>One statistic over the whole layer, or null when the layer does not answer.</summary>
    private static async Task<double?> StatisticOfAsync(McpToolContext c, LayerAt at, JsonObject definition, CancellationToken t)
    {
        Dictionary<string, string> query = F();
        query["where"] = "1=1";
        query["returnGeometry"] = "false";
        query["outStatistics"] = new JsonArray(definition.DeepClone()).ToJsonString();
        RestAnswer answered = await c.Rest.SendAsync(new RestRequest("GET", at.Query, query), t).ConfigureAwait(false);
        string name = definition["outStatisticFieldName"]!.ToString();

        return !answered.Refused && answered.Json?["features"] is JsonArray { Count: 1 } features
            && features[0]?["attributes"] is JsonObject attributes
            && attributes.FirstOrDefault(p => string.Equals(p.Key, name, StringComparison.OrdinalIgnoreCase)).Value is JsonValue v
            && v.TryGetValue(out double value) ? value : null;
    }

    /// <summary>A number field's least and greatest value, or nulls when the layer does not answer.</summary>
    private static async Task<(double? Low, double? High)> RangeOfAsync(McpToolContext c, LayerAt at, string field, CancellationToken t)
    {
        double? low = await StatisticOfAsync(c, at, new JsonObject { ["statisticType"] = "min", ["onStatisticField"] = field, ["outStatisticFieldName"] = "low" }, t).ConfigureAwait(false);
        double? high = await StatisticOfAsync(c, at, new JsonObject { ["statisticType"] = "max", ["onStatisticField"] = field, ["outStatisticFieldName"] = "high" }, t).ConfigureAwait(false);

        return (low, high);
    }

    /// <summary>
    /// What a selector made in this call filters by, kept on the widget until it is wired and then taken off: a
    /// dashboard never carries it.
    /// </summary>
    private const string SelectorFilterKey = "__filterBy";

    /// <summary>
    /// After a call's widgets are in: each selector filters every other widget that reads its layer, and every map layer
    /// drawn from it (the designer's targets, <c>{widget id}#{dataset}</c> and <c>{map id}#{layer id}</c>); each legend
    /// reads the dashboard's first map.
    /// </summary>
    internal static async Task WireAddedWidgetsAsync(McpToolContext c, JsonObject document, IReadOnlyList<JsonObject> added, List<string> notes, CancellationToken t)
    {
        IReadOnlyList<JsonObject> all = AllWidgets(document);
        string? firstMap = all.FirstOrDefault(w => w["type"]?.ToString() == "mapWidget" && w["itemId"]?.ToString() is { Length: > 0 })?["id"]?.ToString();

        foreach (JsonObject legend in added.Where(w => w["type"]?.ToString() == "legendWidget"))
        {
            if (firstMap is null)
            {
                notes.Add($"'{legend["name"]}' has no map to show the legend of: add a map widget, then choose it in the designer.");
            }
            else
            {
                legend["mapWidgetId"] = firstMap;
            }
        }

        Dictionary<string, List<(string MapId, string LayerId, string Url)>> mapLayers = [];

        foreach (JsonObject selector in added.Where(w => w[SelectorFilterKey] is JsonObject))
        {
            JsonObject by = (JsonObject)selector[SelectorFilterKey]!;
            selector.Remove(SelectorFilterKey);
            string itemId = by["itemId"]!.ToString();
            int layerId = by["layerId"]!.GetValue<int>();
            string field = by["field"]!.ToString();
            // Both selectors' source name is `filterField`: the number selector's observed at 4.33.0, the date
            // selector's on 2026-12-26, when ArcGIS Dashboards 5.0.0 wrote it and ignored the `value` written here
            // before, so a date range filtered nothing there (ADR-358 condition 3).
            const string sourceName = "filterField";
            bool needsField = selector["type"]?.ToString() is "numericSelectorWidget" or "dateSelectorWidget";
            JsonArray targets = [];

            foreach (JsonObject other in all.Where(w => !ReferenceEquals(w, selector) && w["id"] is not null))
            {
                foreach (JsonObject dataset in (other["datasets"] as JsonArray ?? []).OfType<JsonObject>())
                {
                    if (dataset["type"]?.ToString() == "serviceDataset" && dataset["dataSource"] is JsonObject s
                        && s["itemId"]?.ToString() == itemId && s["layerId"] is JsonValue l && l.TryGetValue(out int lid) && lid == layerId)
                    {
                        targets.Add(Target($"{other["id"]}#{dataset["name"]}"));
                    }
                }
            }

            string? serviceUrl = await ServiceUrlOfAsync(c, itemId, t).ConfigureAwait(false);

            foreach (JsonObject map in all.Where(w => w["type"]?.ToString() == "mapWidget" && w["itemId"]?.ToString() is { Length: > 0 }))
            {
                string mapId = map["id"]!.ToString();

                if (!mapLayers.TryGetValue(mapId, out List<(string MapId, string LayerId, string Url)>? layers))
                {
                    layers = await OperationalLayersAsync(c, map["itemId"]!.ToString(), t).ConfigureAwait(false);
                    mapLayers[mapId] = layers;
                }

                foreach ((_, string opId, string url) in layers)
                {
                    if (serviceUrl is not null && url.TrimEnd('/').Equals($"{serviceUrl.TrimEnd('/')}/{layerId}", StringComparison.OrdinalIgnoreCase))
                    {
                        targets.Add(Target($"{mapId}#{opId}"));
                    }
                }
            }

            JsonObject Target(string key)
            {
                JsonObject target = new() { ["targetId"] = key, ["by"] = "whereClause", ["requiresSelection"] = false };

                if (needsField)
                {
                    target["fieldMap"] = new JsonArray(new JsonObject { ["sourceName"] = sourceName, ["targetName"] = field });
                }

                return target;
            }

            if (targets.Count == 0)
            {
                notes.Add($"'{selector["name"]}' filters nothing yet: no other widget reads its layer. Choose what it filters in the designer.");
                continue;
            }

            selector["events"] = new JsonArray(new JsonObject
            {
                ["type"] = "selectionChanged",
                ["actions"] = new JsonArray(new JsonObject { ["type"] = "filter", ["targets"] = targets }),
            });
        }
    }

    /// <summary>A feature service item's address, or null when it cannot be read.</summary>
    private static async Task<string?> ServiceUrlOfAsync(McpToolContext c, string itemId, CancellationToken t)
    {
        (JsonObject? item, _) = await ReadItemAsync(c, itemId, t).ConfigureAwait(false);

        return item?["url"]?.ToString() is { Length: > 0 } url ? System.Text.RegularExpressions.Regex.Replace(url, @"/\d+/?$", string.Empty) : null;
    }

    /// <summary>A web map's operational layers that have an address: its widget's id is filled in by the caller.</summary>
    private static async Task<List<(string MapId, string LayerId, string Url)>> OperationalLayersAsync(McpToolContext c, string webMapId, CancellationToken t)
    {
        RestAnswer data = await c.Rest.SendAsync(new RestRequest("GET", $"/sharing/rest/content/items/{webMapId}/data", F()), t).ConfigureAwait(false);
        List<(string, string, string)> layers = [];

        foreach (JsonObject op in (data.Json?["operationalLayers"] as JsonArray ?? []).OfType<JsonObject>())
        {
            if (op["id"]?.ToString() is { Length: > 0 } id && op["url"]?.ToString() is { Length: > 0 } url)
            {
                layers.Add((webMapId, id, url));
            }
        }

        return layers;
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

        if (hit is null)
        {
            PlaceInGrid(root, item, widget["type"]?.ToString() ?? string.Empty);

            return;
        }

        if (hit.Value.Parent is null || hit.Value.Parent["type"]?.ToString() == "tabsLayoutElement")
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

    /// <summary>
    /// Where a widget goes when no neighbour is named: in rows, top to bottom. Figures and controls (indicators, gauges,
    /// text, selectors) share a short row, four to a row; the rest three to a row, a map taking two places. Until
    /// 2026-12-16 each went at the end of the root, beside the last: the assistant's "every widget" dashboard was five
    /// columns the height of the page.
    /// </summary>
    private static void PlaceInGrid(JsonObject root, JsonObject item, string type)
    {
        if (root["elements"] is not JsonArray elements)
        {
            root["elements"] = elements = [];
        }

        // A root that runs across (the designer's, and every dashboard laid out before this) becomes the first row.
        if (root["orientation"]?.ToString() != "row")
        {
            if (elements.Count > 0)
            {
                JsonObject first = new()
                {
                    ["type"] = "stackLayoutElement",
                    ["id"] = Guid.NewGuid().ToString(),
                    ["orientation"] = "col",
                    ["width"] = 1,
                    ["height"] = 1,
                    ["elements"] = new JsonArray([.. elements.Select(e => e!.DeepClone())]),
                };
                elements.Clear();
                elements.Add(first);
            }

            root["orientation"] = "row";
        }

        bool small = IsSmallWidget(type);
        int places = type == "mapWidget" ? 2 : 1;
        int room = small ? 4 : 3;
        // The first row of its kind with room: figures and controls added after a chart still join the short row above.
        JsonArray? row = elements.OfType<JsonObject>()
            .Where(r => r["type"]?.ToString() == "stackLayoutElement" && r["orientation"]?.ToString() == "col")
            .Select(r => r["elements"] as JsonArray)
            .FirstOrDefault(r => r is { Count: > 0 } && r.All(e => e?["type"]?.ToString() == "itemLayoutElement")
                && RowIsSmall(root, r) == small && RowPlaces(root, r) + places <= room);

        if (row is not null)
        {
            row.Add(item);
            int total = RowPlaces(root, row);

            foreach (JsonObject kid in row.OfType<JsonObject>())
            {
                kid["width"] = (TypeOf(root, kid) == "mapWidget" ? 2.0 : 1.0) / total;
                kid["height"] = 1;
            }
        }
        else
        {
            item["width"] = 1;
            elements.Add(new JsonObject
            {
                ["type"] = "stackLayoutElement",
                ["id"] = Guid.NewGuid().ToString(),
                ["orientation"] = "col",
                ["width"] = 1,
                ["height"] = 1,
                ["elements"] = new JsonArray(item),
            });
        }

        // A short row half a tall one: the share each row has of the page. A third (until 2026-12-26) left an
        // indicator 58 px in ArcGIS Dashboards at 1600 by 1000, its caption under its number; at a half it read whole.
        foreach (JsonObject r in elements.OfType<JsonObject>())
        {
            r["width"] = 1;
            r["height"] = r["elements"] is JsonArray kids && kids.Count > 0 && RowIsSmall(root, kids) ? 1.0 : 2.0;
        }

        NormaliseFractions(root);
    }

    /// <summary>Whether a row holds figures and controls only: its widgets' types, read from the dashboard the root is in.</summary>
    private static bool RowIsSmall(JsonObject root, JsonArray row) => row.OfType<JsonObject>().All(e => IsSmallWidget(TypeOf(root, e)));

    private static int RowPlaces(JsonObject root, JsonArray row) => row.OfType<JsonObject>().Sum(e => TypeOf(root, e) == "mapWidget" ? 2 : 1);

    /// <summary>A layout element's widget type, found in the dashboard the root belongs to.</summary>
    private static string TypeOf(JsonObject root, JsonObject element)
    {
        if (element["type"]?.ToString() != "itemLayoutElement")
        {
            return string.Empty;
        }

        JsonNode? node = root;

        while (node?.Parent is not null)
        {
            node = node.Parent;
        }

        string id = element["id"]?.ToString() ?? string.Empty;

        return node is JsonObject raw
            ? AllWidgets(raw).FirstOrDefault(w => w["id"]?.ToString() == id)?["type"]?.ToString() ?? string.Empty
            : string.Empty;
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
