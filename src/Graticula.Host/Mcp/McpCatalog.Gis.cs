using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text.Json.Nodes;
using System.Threading;
using System.Threading.Tasks;
using Graticula.Api.ArcGis;
using Graticula.Geometries;

namespace Graticula.Host.Mcp;

/// <summary>
/// The tools that draw, place, route and analyse — ADR-344 §5.1. Like every tool here each is one REST call or a few, made
/// as the caller; none reads the store or checks a privilege, and the edit-tier tool is audited by <see cref="McpServer"/>.
/// </summary>
internal static partial class McpCatalog
{
    /// <summary>The longest side of a map image, in pixels — ADR-344 §5.8 (c).</summary>
    public const int MostImageSide = 2048;

    /// <summary>The size of a map image when none is asked for — ADR-344 §5.8 (c).</summary>
    public const int DefaultImageWidth = 800, DefaultImageHeight = 600;

    /// <summary>Most candidates one address search returns through MCP.</summary>
    public const int MostCandidates = 50;

    /// <summary>Most characters of one geoprocessing result value shown to a model, before it is replaced by a preview.</summary>
    public const int MostValueCharacters = 20_000;

    /// <summary>Most messages of a job shown to a model, the latest ones.</summary>
    public const int MostJobMessages = 30;

    private const string GeocoderPath = "/rest/services/Utilities/Geocode/GeocodeServer";

    private static readonly string[] CandidateAttributes =
        ["Addr_type", "Match_addr", "LongLabel", "ShortLabel", "AddNum", "StAddr", "City", "Region", "Postal", "Country", "Type", "PlaceName"];

    private static readonly string[] BoxKeys = ["xmin", "ymin", "xmax", "ymax"];

    private static List<McpTool> BuildGis() =>
    [
        new("export_map", "Export a map image",
            "Draws a map service (folder/name) for an extent and returns it as a PNG image, with the extent, size and scale as text. "
            + $"The picture is at most {MostImageSide} pixels a side and {DefaultImageWidth}x{DefaultImageHeight} unless told otherwise.",
            McpTiers.Read, McpAnnotations.Reading,
            new Schema()
                .Text("service", "The map service as folder/name, e.g. hosted/roads (describe_service or list_services name it).", required: true)
                .Text("bbox", "The extent to draw: 'xmin,ymin,xmax,ymax' in bboxSR's units (longitude, latitude by default).", required: true)
                .Integer("bboxSR", "The extent's spatial reference (EPSG/WKID), and the picture's. Default 4326; use 3857 for a web-mercator picture.")
                .Integer("width", $"Pixels across, 16–{MostImageSide}. Default {DefaultImageWidth}.")
                .Integer("height", $"Pixels down, 16–{MostImageSide}. Default {DefaultImageHeight}.")
                .Text("layers", "The layer ids to draw, e.g. '0,2'. Default every layer.")
                .Flag("transparent", "A transparent background rather than white. Default false.")
                .Integer("dpi", "The picture's resolution, when it matters to the layers' symbols.")
                .Build(),
            _ => true, ExportMapAsync),

        new("find_address", "Find an address or place",
            "Finds candidates for an address or place name with the organisation's geocoder, or with a named locator: each candidate's address, "
            + "location, score out of 100 and a few attributes.",
            McpTiers.Read, McpAnnotations.Reading,
            new Schema()
                .Text("singleLine", "The address or place, as one line.", required: true)
                .Integer("maxLocations", $"How many candidates, 1–{MostCandidates}. Default 5.")
                .Integer("outSR", "The spatial reference to return locations in. Default 4326.")
                .Text("countryCode", "A country to look in, as the geocoder takes it (e.g. TUR). A locator built from a layer does not take one.")
                .Json("location", "A point {x,y} (optionally with spatialReference) to rank nearer candidates first.")
                .Integer("distance", "With location: a radius in metres within which candidates are ranked first.")
                .Text("locator", "The id of a locator item to search instead of the organisation's geocoder.")
                .Build(),
            _ => true, FindAddressAsync),

        new("reverse_geocode", "Find the address at a point",
            "The address or place nearest a point, from the organisation's geocoder or a named locator.",
            McpTiers.Read, McpAnnotations.Reading,
            new Schema()
                .Json("location", "The point {x,y} (longitude, latitude unless it carries a spatialReference).", required: true)
                .Integer("outSR", "The spatial reference to return the location in. Default 4326.")
                .Integer("distance", "How far to look, in metres.")
                .Text("locator", "The id of a locator item to search instead of the organisation's geocoder.")
                .Build(),
            _ => true, ReverseGeocodeAsync),

        new("solve_route", "Solve a route",
            "The best route through two or more stops on a network service: total length and time, turn-by-turn directions, and the route's geometry only when asked.",
            McpTiers.Read, McpAnnotations.Reading,
            new Schema()
                .Objects("stops", "Two or more stops in order.", new Schema()
                    .Number("x", "Longitude, unless inSR says otherwise.")
                    .Number("y", "Latitude, unless inSR says otherwise.")
                    .Text("name", "What the directions call it."), required: true)
                .Text("service", "The network service, as Network/name or just the name. Default the first one the caller can see.")
                .Integer("inSR", "The stops' spatial reference, when it is not 4326.")
                .Json("travelMode", "A travel mode object, when the network has them.")
                .Flag("returnDirections", "Include turn-by-turn directions. Default true.")
                .Flag("returnGeometry", "Include the route's line. Default false.")
                .Integer("outSR", "The spatial reference to return geometry in. Default 4326.")
                .Build(),
            _ => true, SolveRouteAsync),

        new("describe_gp_task", "Describe a geoprocessing task",
            "A geoprocessing service's tasks, or with 'task' one task's parameters (name, type, direction, required or not, default, choices). "
            + "The services are the analysis tools (System/SpatialAnalysisTools, System/RasterAnalysisTools) and members' toolboxes (Tools/name).",
            McpTiers.Read, McpAnnotations.Reading,
            new Schema()
                .Text("service", "The geoprocessing service as folder/name, e.g. System/SpatialAnalysisTools.", required: true)
                .Text("task", "A task's name. Without it, the service's tasks are listed.")
                .Build(),
            _ => true, DescribeGpTaskAsync),

        new("run_gp_task", "Run a geoprocessing task",
            "Runs a geoprocessing task as the caller. A synchronous task answers with its results; an asynchronous one answers with a job id to follow with gp_job_status. "
            + "A task may write (a toolbox's own code, or an analysis that saves a layer), so this tool is in the edit tier. Describe the task first.",
            McpTiers.Edit, new McpAnnotations(false, false, false),
            new Schema()
                .Text("service", "The geoprocessing service as folder/name.", required: true)
                .Text("task", "The task's name.", required: true)
                .Json("parameters", "The task's input parameters by name; an object or array value is sent as JSON, as REST takes it.")
                .Build(),
            c => !c.Anonymous, RunGpTaskAsync),

        new("gp_job_status", "Geoprocessing job status",
            "The status of a geoprocessing job and its messages; once it has succeeded, its result parameters' values too.",
            McpTiers.Read, McpAnnotations.Reading,
            new Schema()
                .Text("service", "The geoprocessing service as folder/name.", required: true)
                .Text("task", "The task's name.", required: true)
                .Text("jobId", "The job id run_gp_task answered.", required: true)
                .Build(),
            _ => true, GpJobStatusAsync),
    ];

    // ---------------------------------------------------------------------- maps

    private static async Task<McpToolResult> ExportMapAsync(McpToolContext c, CancellationToken t)
    {
        string service = Service(c.Arguments.Required("service"));
        (double xmin, double ymin, double xmax, double ymax) = Box(c.Arguments);
        int srid = c.Arguments.Integer("bboxSR") ?? 4326;
        int width = Clamp(c.Arguments.Integer("width") ?? DefaultImageWidth, 16, MostImageSide);
        int height = Clamp(c.Arguments.Integer("height") ?? DefaultImageHeight, 16, MostImageSide);

        Dictionary<string, string> query = new(StringComparer.Ordinal)
        {
            ["f"] = "image",
            ["format"] = "png",
            ["bbox"] = string.Join(',', Number(xmin), Number(ymin), Number(xmax), Number(ymax)),
            ["bboxSR"] = srid.ToString(CultureInfo.InvariantCulture),
            ["size"] = $"{width},{height}",
            ["transparent"] = c.Arguments.Flag("transparent") == true ? "true" : "false",
        };

        if (c.Arguments.Optional("layers") is { Length: > 0 } layers)
        {
            query["layers"] = layers.Contains(':', StringComparison.Ordinal) ? layers : "show:" + layers;
        }

        if (c.Arguments.Integer("dpi") is { } dpi and > 0)
        {
            query["dpi"] = dpi.ToString(CultureInfo.InvariantCulture);
        }

        RestAnswer answer = await c.Rest.SendAsync(new RestRequest("GET", $"/rest/services/{service}/MapServer/export", query), t).ConfigureAwait(false);

        if (answer.Refused)
        {
            return McpToolResult.Refused(answer, service);
        }

        if (answer.Truncated)
        {
            throw new McpArgumentException("The picture is larger than this server sends through MCP; ask for a smaller width and height or fewer layers.");
        }

        if (!IsPng(answer.Body))
        {
            throw new McpArgumentException($"The map service answered {answer.ContentType ?? "something"} where a PNG was expected.");
        }

        JsonObject described = new()
        {
            ["service"] = service,
            ["extent"] = new JsonObject { ["xmin"] = xmin, ["ymin"] = ymin, ["xmax"] = xmax, ["ymax"] = ymax, ["spatialReference"] = new JsonObject { ["wkid"] = srid } },
            ["width"] = width,
            ["height"] = height,
            ["scale"] = Math.Round(MapServerMetadataWriter.Scale(new Envelope(xmin, ymin, xmax, ymax), width, srid)),
            ["format"] = "png",
            ["bytes"] = answer.Body.Length,
        };

        return McpToolResult.WithImage(described, new McpImage(answer.Body, "image/png"), service, answer.Status);
    }

    private static bool IsPng(byte[] body) =>
        body.Length > 8 && body[0] == 0x89 && body[1] == 0x50 && body[2] == 0x4E && body[3] == 0x47;

    private static (double Xmin, double Ymin, double Xmax, double Ymax) Box(JsonObject arguments)
    {
        double[] v;

        if (arguments["bbox"] is JsonObject o)
        {
            v = [.. BoxKeys.Select(k => o[k] is JsonValue n && n.TryGetValue(out double d) ? d : double.NaN)];
        }
        else
        {
            string[] parts = arguments.Required("bbox").Split(',', StringSplitOptions.TrimEntries);
            v = parts.Length == 4
                ? [.. parts.Select(p => double.TryParse(p, NumberStyles.Float, CultureInfo.InvariantCulture, out double d) ? d : double.NaN)]
                : [double.NaN];
        }

        if (v.Length != 4 || v.Any(d => !double.IsFinite(d)))
        {
            throw new McpArgumentException("'bbox' is four numbers: xmin,ymin,xmax,ymax.");
        }

        if (v[0] >= v[2] || v[1] >= v[3])
        {
            throw new McpArgumentException("'bbox' must have xmin < xmax and ymin < ymax.");
        }

        return (v[0], v[1], v[2], v[3]);
    }

    private static string Number(double value) => value.ToString("R", CultureInfo.InvariantCulture);

    // ---------------------------------------------------------------------- places

    private static string GeocoderOf(JsonObject arguments) =>
        arguments.Optional("locator") is { Length: > 0 } locator
            ? $"/rest/services/locators/{ItemId(locator)}/GeocodeServer"
            : GeocoderPath;

    private static McpToolResult NoGeocoder(RestAnswer answer, JsonObject arguments) =>
        answer.Status == 404 && arguments.Optional("locator") is null
            ? new McpToolResult(
                new JsonObject
                {
                    ["error"] = new JsonObject
                    {
                        ["code"] = 404,
                        ["message"] = "This organisation has no default geocoder. Name a locator the caller can see with 'locator' (the id of a locator item).",
                    },
                },
                true, null, 404)
            : McpToolResult.Refused(answer);

    private static async Task<McpToolResult> FindAddressAsync(McpToolContext c, CancellationToken t)
    {
        Dictionary<string, string> query = F();
        query["SingleLine"] = c.Arguments.Required("singleLine");
        query["maxLocations"] = Clamp(c.Arguments.Integer("maxLocations") ?? 5, 1, MostCandidates).ToString(CultureInfo.InvariantCulture);
        query["outFields"] = "*";

        if (c.Arguments.Integer("outSR") is { } outSr)
        {
            query["outSR"] = outSr.ToString(CultureInfo.InvariantCulture);
        }

        if (c.Arguments.Optional("countryCode") is { Length: > 0 } country)
        {
            query["countryCode"] = country;
        }

        if (c.Arguments.JsonText("location") is { } location)
        {
            query["location"] = location;

            if (c.Arguments.Integer("distance") is { } distance and > 0)
            {
                query["distance"] = distance.ToString(CultureInfo.InvariantCulture);
            }
        }

        RestAnswer answer = await c.Rest.SendAsync(new RestRequest("GET", GeocoderOf(c.Arguments) + "/findAddressCandidates", query), t).ConfigureAwait(false);

        if (answer.Refused || answer.Json is not JsonObject body)
        {
            return NoGeocoder(answer, c.Arguments);
        }

        return McpToolResult.Ok(new JsonObject
        {
            ["spatialReference"] = body["spatialReference"]?.DeepClone(),
            ["candidates"] = new JsonArray([.. (body["candidates"] as JsonArray ?? []).OfType<JsonObject>().Select(candidate =>
            {
                JsonObject one = Pick(candidate, "address", "location", "score");

                if (candidate["attributes"] is JsonObject attributes)
                {
                    one["attributes"] = Pick(attributes, CandidateAttributes);
                }

                return (JsonNode)one;
            })]),
        });
    }

    private static async Task<McpToolResult> ReverseGeocodeAsync(McpToolContext c, CancellationToken t)
    {
        Dictionary<string, string> query = F();
        query["location"] = c.Arguments.JsonText("location") ?? throw new McpArgumentException("'location' is required: a point {x,y}.");

        if (c.Arguments.Integer("outSR") is { } outSr)
        {
            query["outSR"] = outSr.ToString(CultureInfo.InvariantCulture);
        }

        if (c.Arguments.Integer("distance") is { } distance and > 0)
        {
            query["distance"] = distance.ToString(CultureInfo.InvariantCulture);
        }

        RestAnswer answer = await c.Rest.SendAsync(new RestRequest("GET", GeocoderOf(c.Arguments) + "/reverseGeocode", query), t).ConfigureAwait(false);

        return answer.Refused || answer.Json is not JsonObject body
            ? NoGeocoder(answer, c.Arguments)
            : McpToolResult.Ok(Pick(body, "address", "location"));
    }

    // ---------------------------------------------------------------------- routes

    private static async Task<McpToolResult> SolveRouteAsync(McpToolContext c, CancellationToken t)
    {
        string stops = Stops(c.Arguments);
        string service;

        if (c.Arguments.Optional("service") is { Length: > 0 } named)
        {
            string qualified = Service(named);
            service = qualified.Contains('/', StringComparison.Ordinal) ? qualified : "Network/" + qualified;
        }
        else
        {
            RestAnswer directory = await c.Rest.SendAsync(new RestRequest("GET", "/rest/services/Network", F()), t).ConfigureAwait(false);

            if (directory.Refused || directory.Json is not JsonObject listing)
            {
                throw new McpArgumentException("There is no network service the caller can see; publish a line layer as one first.");
            }

            string? first = (listing["services"] as JsonArray ?? []).OfType<JsonObject>()
                .Where(s => s["type"]?.ToString() == "NAServer" && s["name"]?.ToString() is { Length: > 0 })
                .Select(s => s["name"]!.ToString())
                .FirstOrDefault();

            service = first is null
                ? throw new McpArgumentException("There is no network service the caller can see; publish a line layer as one first.")
                : Service(first);
        }

        bool directions = c.Arguments.Flag("returnDirections") != false;
        bool geometry = c.Arguments.Flag("returnGeometry") == true;

        Dictionary<string, string> form = F();
        form["stops"] = stops;
        form["returnRoutes"] = "true";
        form["returnDirections"] = directions ? "true" : "false";
        form["returnStops"] = "false";
        form["outputLines"] = geometry ? "esriNAOutputLineTrueShape" : "esriNAOutputLineNone";

        if (c.Arguments.Integer("outSR") is { } outSr)
        {
            form["outSR"] = outSr.ToString(CultureInfo.InvariantCulture);
        }

        if (c.Arguments.JsonText("travelMode") is { } mode)
        {
            form["travelMode"] = mode;
        }

        RestAnswer answer = await c.Rest.SendAsync(new RestRequest("POST", $"/rest/services/{service}/NAServer/Route/solve", Form: form), t).ConfigureAwait(false);

        if (answer.Refused || answer.Json is not JsonObject body)
        {
            return McpToolResult.Refused(answer, service);
        }

        JsonObject summary = new() { ["service"] = service };
        JsonObject? route = (body["routes"]?["features"] as JsonArray)?.FirstOrDefault() as JsonObject;

        if (route?["attributes"] is JsonObject attributes)
        {
            summary["route"] = Pick(attributes, "Name", "Total_Kilometers", "Total_Miles", "Total_Minutes");
        }

        if (directions && (body["directions"] as JsonArray)?.FirstOrDefault() is JsonObject set)
        {
            summary["directions"] = new JsonObject
            {
                ["summary"] = set["summary"] is JsonObject s ? Pick(s, "totalLength", "totalTime", "envelope") : null,
                ["steps"] = new JsonArray([.. (set["features"] as JsonArray ?? []).OfType<JsonObject>()
                    .Select(f => f["attributes"] is JsonObject a ? (JsonNode)Pick(a, "text", "length", "time", "maneuverType") : new JsonObject())]),
            };
        }

        if (geometry && route?["geometry"] is { } line)
        {
            summary["geometry"] = line.DeepClone();
            summary["spatialReference"] = body["routes"]?["spatialReference"]?.DeepClone();
        }

        if (body["messages"] is JsonArray { Count: > 0 } messages)
        {
            summary["messages"] = messages.DeepClone();
        }

        return McpToolResult.Ok(summary, service, answer.Status);
    }

    /// <summary>The stops as REST's <c>stops</c> parameter, from text, points or features.</summary>
    private static string Stops(JsonObject arguments)
    {
        switch (arguments["stops"])
        {
            case null:
                throw new McpArgumentException("'stops' is required: two or more points.");
            case JsonValue v when v.TryGetValue(out string? text) && !string.IsNullOrWhiteSpace(text):
                return text;
            case JsonObject set:
                return set.ToJsonString();
            case JsonArray { Count: < 2 }:
                throw new McpArgumentException("A route needs at least two stops.");
            case JsonArray list:
                List<JsonObject> features = [];

                foreach (JsonNode? item in list)
                {
                    features.Add((item.ObjectOrNull() ?? item) switch
                    {
                        JsonArray { Count: >= 2 } pair when Coordinate(pair[0]) is { } x && Coordinate(pair[1]) is { } y => PointFeature(x, y),
                        JsonObject { } o when o["geometry"] is JsonObject g && Coordinate(g["x"]) is { } x && Coordinate(g["y"]) is { } y
                            => PointFeature(x, y, o["attributes"] as JsonObject),
                        JsonObject { } o when Coordinate(o["x"]) is { } x && Coordinate(o["y"]) is { } y
                            => PointFeature(x, y, o.Optional("name") is { Length: > 0 } called ? new JsonObject { ["Name"] = called } : null),
                        _ => throw new McpArgumentException("Each stop is a point {x,y}, a pair [x,y], or a feature {geometry:{x,y}}."),
                    });
                }

                bool plain = features.All(f => f["attributes"] is null);

                if (plain && arguments.Integer("inSR") is null)
                {
                    return string.Join(';', features.Select(f => $"{Number(f["geometry"]!["x"]!.GetValue<double>())},{Number(f["geometry"]!["y"]!.GetValue<double>())}"));
                }

                return new JsonObject
                {
                    ["features"] = new JsonArray([.. features]),
                    ["spatialReference"] = new JsonObject { ["wkid"] = arguments.Integer("inSR") ?? 4326 },
                }.ToJsonString();
            default:
                throw new McpArgumentException("'stops' is a list of points, or text 'x,y;x,y'.");
        }
    }

    private static double? Coordinate(JsonNode? node) =>
        node is JsonValue v && v.TryGetValue(out double d) && double.IsFinite(d) ? d : null;

    private static JsonObject PointFeature(double x, double y, JsonObject? attributes = null)
    {
        JsonObject feature = new() { ["geometry"] = new JsonObject { ["x"] = x, ["y"] = y } };

        if (attributes is not null)
        {
            feature["attributes"] = attributes.DeepClone();
        }

        return feature;
    }

    // ---------------------------------------------------------------------- geoprocessing

    private static string GpOf(JsonObject arguments)
    {
        string service = Service(arguments.Required("service"));

        return service.Contains('/', StringComparison.Ordinal)
            ? $"/rest/services/{service}/GPServer"
            : throw new McpArgumentException($"'{arguments.Required("service")}' is not a geoprocessing service: name it folder/name, e.g. System/SpatialAnalysisTools.");
    }

    private static async Task<McpToolResult> DescribeGpTaskAsync(McpToolContext c, CancellationToken t)
    {
        string root = GpOf(c.Arguments);
        string service = c.Arguments.Required("service").Trim('/');

        if (c.Arguments.Optional("task") is not { Length: > 0 } task)
        {
            RestAnswer about = await c.Rest.SendAsync(new RestRequest("GET", root, F()), t).ConfigureAwait(false);

            return about.Refused || about.Json is not JsonObject body
                ? McpToolResult.Refused(about, service)
                : McpToolResult.Ok(Pick(body, "serviceDescription", "executionType", "tasks"), service);
        }

        RestAnswer answer = await c.Rest.SendAsync(new RestRequest("GET", $"{root}/{Segment(task)}", F()), t).ConfigureAwait(false);

        if (answer.Refused || answer.Json is not JsonObject doc)
        {
            return McpToolResult.Refused(answer, $"{service}/{task}");
        }

        JsonObject described = Pick(doc, "name", "displayName", "description", "category", "executionType", "helpUrl");
        described["service"] = service;
        described["parameters"] = new JsonArray([.. (doc["parameters"] as JsonArray ?? []).OfType<JsonObject>()
            .Select(p => (JsonNode)Pick(p, "name", "dataType", "displayName", "description", "direction", "parameterType", "defaultValue", "choiceList", "category"))]);

        return McpToolResult.Ok(described, $"{service}/{task}");
    }

    private static async Task<McpToolResult> RunGpTaskAsync(McpToolContext c, CancellationToken t)
    {
        string root = GpOf(c.Arguments);
        string service = c.Arguments.Required("service").Trim('/');
        string task = c.Arguments.Required("task");
        string path = $"{root}/{Segment(task)}";
        string resource = $"{service}/{task}";

        Dictionary<string, string> form = F();

        if (c.Arguments["parameters"] is not null and not JsonObject)
        {
            throw new McpArgumentException("'parameters' must be an object of the task's parameters by name.");
        }

        foreach ((string name, JsonNode? value) in c.Arguments["parameters"]?.AsObject() ?? [])
        {
            if (name is "f" or "token" || name.Length == 0)
            {
                throw new McpArgumentException($"'{name}' is not a task parameter.");
            }

            if (value is not null)
            {
                form[name] = value is JsonValue v && v.TryGetValue(out string? text) ? text : value.ToJsonString();
            }
        }

        RestAnswer described = await c.Rest.SendAsync(new RestRequest("GET", path, F()), t).ConfigureAwait(false);

        if (described.Refused || described.Json is not JsonObject doc)
        {
            return McpToolResult.Refused(described, resource);
        }

        string? execution = doc["executionType"]?.ToString();

        if (execution is null)
        {
            RestAnswer service0 = await c.Rest.SendAsync(new RestRequest("GET", root, F()), t).ConfigureAwait(false);
            execution = service0.Json?["executionType"]?.ToString();
        }

        bool synchronous = string.Equals(execution, "esriExecutionTypeSynchronous", StringComparison.Ordinal);
        RestAnswer ran = await c.Rest.SendAsync(new RestRequest("POST", path + (synchronous ? "/execute" : "/submitJob"), Form: form), t).ConfigureAwait(false);

        if (ran.Refused || ran.Json is not JsonObject body)
        {
            return McpToolResult.Refused(ran, resource);
        }

        if (!synchronous)
        {
            JsonObject job = Pick(body, "jobId", "jobStatus", "messages");
            job["next"] = "The job runs on the server. Call gp_job_status with this service, task and jobId until jobStatus is esriJobSucceeded or esriJobFailed.";

            return McpToolResult.Ok(job, resource, ran.Status);
        }

        JsonObject answer = new()
        {
            ["results"] = new JsonArray([.. (body["results"] as JsonArray ?? []).OfType<JsonObject>().Select(ResultValue)]),
        };

        if (body["messages"] is JsonArray messages)
        {
            answer["messages"] = Latest(messages);
        }

        return McpToolResult.Ok(answer, resource, ran.Status);
    }

    private static async Task<McpToolResult> GpJobStatusAsync(McpToolContext c, CancellationToken t)
    {
        string root = GpOf(c.Arguments);
        string service = c.Arguments.Required("service").Trim('/');
        string task = c.Arguments.Required("task");
        string job = Segment(c.Arguments.Required("jobId"));
        string path = $"{root}/{Segment(task)}/jobs/{job}";
        string resource = $"{service}/{task}/{c.Arguments.Required("jobId").Trim()}";

        RestAnswer status = await c.Rest.SendAsync(new RestRequest("GET", path, F()), t).ConfigureAwait(false);

        if (status.Refused || status.Json is not JsonObject body)
        {
            return McpToolResult.Refused(status, resource);
        }

        JsonObject answer = Pick(body, "jobId", "jobStatus");

        if (body["messages"] is JsonArray messages)
        {
            answer["messages"] = Latest(messages);
        }

        if (body["jobStatus"]?.ToString() == "esriJobSucceeded" && body["results"] is JsonObject results)
        {
            JsonObject values = [];

            foreach (string name in results.Select(r => r.Key))
            {
                RestAnswer value = await c.Rest.SendAsync(new RestRequest("GET", $"{path}/results/{Segment(name)}", F()), t).ConfigureAwait(false);
                values[name] = value.Refused || value.Json is not JsonObject one
                    ? new JsonObject { ["unavailable"] = Message(value) }
                    : ResultValue(one);
            }

            answer["results"] = values;
        }

        return McpToolResult.Ok(answer, resource, status.Status);
    }

    /// <summary>One result parameter, with a value too long to read replaced by how long it is and its start.</summary>
    private static JsonNode ResultValue(JsonObject result)
    {
        JsonObject shaped = Pick(result, "paramName", "dataType");

        if (result["value"] is { } value)
        {
            string text = value.ToJsonString();

            shaped["value"] = text.Length <= MostValueCharacters
                ? value.DeepClone()
                : new JsonObject
                {
                    ["truncated"] = true,
                    ["characters"] = text.Length,
                    ["preview"] = text[..2000],
                    ["note"] = "The value is too long to show. A result that is a layer is saved by the task and named by its url; read it with query_features.",
                };
        }

        return shaped;
    }

    private static JsonArray Latest(JsonArray messages) =>
        new([.. messages.Skip(Math.Max(0, messages.Count - MostJobMessages)).Select(m => m?.DeepClone())]);
}
