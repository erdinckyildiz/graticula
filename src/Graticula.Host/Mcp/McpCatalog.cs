using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;
using Graticula.Platform.Identity;

namespace Graticula.Host.Mcp;

/// <summary>
/// The tools — ADR-341 §5.5. One catalogue for both transports: the stdio program relays to <c>/mcp</c>, which answers
/// from here. <b>Every tool is a REST call</b> (or a few) through <see cref="IRestDispatcher"/>, so its authority is the
/// REST call's; nothing here reads or writes the store, and nothing here checks a privilege — the listing's
/// <see cref="McpTool.Offered"/> is a courtesy only.
/// </summary>
internal static partial class McpCatalog
{
    /// <summary>Features a query returns when the caller does not say — ADR-341 §5.6 (INFERRED f).</summary>
    public const int DefaultRecords = 100;

    /// <summary>Most features one query returns through MCP, inside the server's own <c>maxRecordCount</c>.</summary>
    public const int MostRecords = 2000;

    /// <summary>Most bytes of an attachment sent through MCP, before base64.</summary>
    public const int MostAttachmentBytes = 512 * 1024;

    /// <summary>The catalogue.</summary>
    public static IReadOnlyList<McpTool> Tools { get; } = [.. Build(), .. BuildGis(), .. BuildCreate(), .. BuildUpdate(), .. BuildAdmin()];

    private static List<McpTool> Build() =>
    [
        // ------------------------------------------------------------------ read
        new("whoami", "Who am I",
            "Who this client is signed in as on this server: name, organisation, role, user type and privileges. Anonymous when no token was given.",
            McpTiers.Read, McpAnnotations.Reading, new Schema().Build(), _ => true,
            async (c, t) => Pass(await c.Rest.SendAsync(new RestRequest("GET", "/rest/whoami"), t).ConfigureAwait(false))),

        new("server_status", "Server status",
            "Whether the server is healthy: its readiness, and — for an administrator — the platform store, version, serving certificate and unopenable sources.",
            McpTiers.Read, McpAnnotations.Reading, new Schema().Build(), _ => true, ServerStatusAsync),

        new("search_items", "Search items",
            "Searches the portal's items the caller can see (services, web maps, documents…) with ArcGIS search syntax, e.g. 'roads', 'type:\"Feature Service\"', 'owner:jane tags:parcels'.",
            McpTiers.Read, McpAnnotations.Reading,
            new Schema()
                .Text("q", "The query. '*' for everything visible.", required: true)
                .Integer("num", "How many, 1–100. Default 20.")
                .Integer("start", "The 1-based position to start from, for the next page.")
                .Text("sortField", "title, modified, created, type or owner.")
                .Text("sortOrder", "asc or desc.", false, "asc", "desc")
                .Build(),
            _ => true, SearchAsync),

        new("get_item", "Get an item",
            "One item's description: title, type, owner, sharing, URL, tags, snippet, description; with includeData, its data (a web map's JSON, a document's text).",
            McpTiers.Read, McpAnnotations.Reading,
            new Schema()
                .Text("id", "The item's id (32 hexadecimal characters).", required: true)
                .Flag("includeData", "Also return the item's data. Default false.")
                .Build(),
            _ => true, GetItemAsync),

        new("list_groups", "List groups",
            "Groups the caller can see, with their ids, titles, owners and access.",
            McpTiers.Read, McpAnnotations.Reading,
            new Schema()
                .Text("q", "A search over group titles and tags. Default '*'.")
                .Integer("num", "How many, 1–100. Default 50.")
                .Build(),
            _ => true, ListGroupsAsync),

        new("list_services", "List services",
            "The services directory: folders and services (name and type) the caller can see, at the root or in one folder.",
            McpTiers.Read, McpAnnotations.Reading,
            new Schema().Text("folder", "A folder's name, or nothing for the root.").Build(),
            _ => true, ListServicesAsync),

        new("describe_service", "Describe a service",
            "A feature service and its layers and tables: each layer's id, name, geometry type, fields (name, type, alias), extent, spatial reference, object id field, capabilities and record limit; with includeCounts, each layer's feature count.",
            McpTiers.Read, McpAnnotations.Reading,
            new Schema()
                .Text("service", "The service as folder/name, e.g. hosted/roads.", required: true)
                .Flag("includeCounts", "Count each layer's features (one query per layer). Default false.")
                .Build(),
            _ => true, DescribeAsync),

        new("query_features", "Query features",
            "Queries one layer of a feature service: a where clause, a geometry filter, chosen fields, ordering, paging, a count, or statistics. Geometry is left out unless returnGeometry is true. At most "
            + $"{MostRecords} features, and never more than the layer's own maxRecordCount.",
            McpTiers.Read, McpAnnotations.Reading,
            new Schema()
                .Text("service", "The service as folder/name.", required: true)
                .Integer("layer", "The layer's id (describe_service lists them).", required: true)
                .Text("where", "A SQL where clause over the layer's fields. Default 1=1.")
                .Text("outFields", "Comma-separated field names, or *. Default *.")
                .Json("geometry", "An ArcGIS JSON geometry to filter by (an envelope {xmin,ymin,xmax,ymax} or a point, polyline or polygon).")
                .Text("geometryType", "The geometry's type.", false, "esriGeometryEnvelope", "esriGeometryPoint", "esriGeometryMultipoint", "esriGeometryPolyline", "esriGeometryPolygon")
                .Integer("inSR", "The geometry's spatial reference (EPSG/WKID). Default the layer's.")
                .Text("spatialRel", "The relation. Default esriSpatialRelIntersects.", false, "esriSpatialRelIntersects", "esriSpatialRelContains", "esriSpatialRelWithin", "esriSpatialRelCrosses", "esriSpatialRelTouches", "esriSpatialRelOverlaps", "esriSpatialRelEnvelopeIntersects")
                .Flag("returnGeometry", "Include each feature's geometry. Default false.")
                .Integer("outSR", "The spatial reference to return geometry in.")
                .Flag("returnCountOnly", "Return only how many features match.")
                .Flag("returnDistinctValues", "Return distinct values of outFields.")
                .Text("orderByFields", "e.g. 'population DESC'.")
                .Integer("resultOffset", "Skip this many, for the next page.")
                .Integer("resultRecordCount", $"How many to return. Default {DefaultRecords}, at most {MostRecords}.")
                .Objects("outStatistics", "ArcGIS statistics definitions.", new Schema()
                    .Text("statisticType", "The statistic.", true, "count", "sum", "min", "max", "avg", "stddev", "var")
                    .Text("onStatisticField", "The field it is of.", required: true)
                    .Text("outStatisticFieldName", "What to call it in the answer."))
                .Text("groupByFieldsForStatistics", "Comma-separated fields to group statistics by.")
                .Build(),
            _ => true, QueryAsync),

        // ------------------------------------------------------------------ edit
        new("apply_edits", "Apply edits",
            "Adds, updates and deletes features in one layer, as ArcGIS applyEdits does — attribute rules, contingent values, editor tracking, history and sync all apply. "
            + "adds/updates are arrays of {attributes:{…}, geometry:{…}}; updates name the object id (or global id) in attributes; deletes is a list of object ids.",
            McpTiers.Edit, new McpAnnotations(false, true, false),
            new Schema()
                .Text("service", "The service as folder/name.", required: true)
                .Integer("layer", "The layer's id.", required: true)
                .Objects("adds", "Features to add.", FeatureShape())
                .Objects("updates", "Features to change.", FeatureShape())
                .Texts("deletes", "Object ids (or global ids with useGlobalIds) to delete.")
                .Flag("useGlobalIds", "Name features by global id rather than object id.")
                .Flag("rollbackOnFailure", "All or nothing. Default true.")
                .Build(),
            Edits, ApplyEditsAsync),

        new("add_attachment", "Add an attachment",
            $"Attaches a file (base64, at most {MostAttachmentBytes / 1024} KiB) to one feature of a layer that has attachments.",
            McpTiers.Edit, new McpAnnotations(false, false, false),
            new Schema()
                .Text("service", "The service as folder/name.", required: true)
                .Integer("layer", "The layer's id.", required: true)
                .Integer("objectId", "The feature's object id.", required: true)
                .Text("fileName", "The file's name, e.g. photo.jpg.", required: true)
                .Text("contentType", "Its media type, e.g. image/jpeg.", required: true)
                .Text("base64", "The file's bytes, base64-encoded.", required: true)
                .Build(),
            Edits, AddAttachmentAsync),

        new("delete_attachments", "Delete attachments",
            "Deletes attachments from one feature.",
            McpTiers.Edit, new McpAnnotations(false, true, true),
            new Schema()
                .Text("service", "The service as folder/name.", required: true)
                .Integer("layer", "The layer's id.", required: true)
                .Integer("objectId", "The feature's object id.", required: true)
                .Integers("attachmentIds", "The attachment ids.", required: true)
                .Build(),
            Edits, DeleteAttachmentsAsync),
    ];

    /// <summary>One feature, as <c>apply_edits</c> takes it.</summary>
    private static Schema FeatureShape() => new Schema()
        .Json("attributes", "Its values by field name; a change names the feature's object id (or global id) here.")
        .Json("geometry", "Its ArcGIS JSON geometry.");

    private static bool Edits(McpCaller caller) =>
        caller.HoldsAny(Privilege.FeaturesEdit, Privilege.FeaturesFullEdit)
        || (!caller.Anonymous && !caller.Authorization.EditableGroups.IsEmpty);

    // ---------------------------------------------------------------------- read tools

    private static async Task<McpToolResult> ServerStatusAsync(McpToolContext c, CancellationToken t)
    {
        RestAnswer ready = await c.Rest.SendAsync(new RestRequest("GET", "/rest/info/healthcheck", F()), t).ConfigureAwait(false);
        JsonObject answer = new() { ["healthcheck"] = ready.Json ?? new JsonObject { ["status"] = ready.Status } };

        if (c.Caller.HoldsAny(Privilege.AdminManageServer))
        {
            RestAnswer health = await c.Rest.SendAsync(new RestRequest("GET", "/admin/health"), t).ConfigureAwait(false);

            answer["health"] = health.Refused
                ? new JsonObject { ["unavailable"] = Message(health) }
                : health.Json is JsonObject h ? Pick(h, "status", "version", "platformStore", "servingCertificate", "unopenableSources", "datumShifts", "runtime") : null;
        }

        return McpToolResult.Ok(answer, null, ready.Status);
    }

    private static async Task<McpToolResult> SearchAsync(McpToolContext c, CancellationToken t)
    {
        Dictionary<string, string> query = F();
        query["q"] = c.Arguments.Required("q");
        query["num"] = Clamp(c.Arguments.Integer("num") ?? 20, 1, 100).ToString(CultureInfo.InvariantCulture);
        query["start"] = Math.Max(1, c.Arguments.Integer("start") ?? 1).ToString(CultureInfo.InvariantCulture);

        if (c.Arguments.Optional("sortField") is { } sort)
        {
            query["sortField"] = sort;
            query["sortOrder"] = c.Arguments.Optional("sortOrder") ?? "asc";
        }

        RestAnswer answer = await c.Rest.SendAsync(new RestRequest("GET", "/sharing/rest/search", query), t).ConfigureAwait(false);

        if (answer.Refused || answer.Json is not JsonObject body)
        {
            return McpToolResult.Refused(answer);
        }

        return McpToolResult.Ok(new JsonObject
        {
            ["total"] = body["total"]?.DeepClone(),
            ["nextStart"] = body["nextStart"]?.DeepClone(),
            ["results"] = new JsonArray([.. (body["results"] as JsonArray ?? []).OfType<JsonObject>()
                .Select(i => (JsonNode)Pick(i, "id", "title", "type", "owner", "access", "url", "snippet", "tags", "modified"))]),
        });
    }

    private static async Task<McpToolResult> GetItemAsync(McpToolContext c, CancellationToken t)
    {
        string id = ItemId(c.Arguments.Required("id"));
        RestAnswer item = await c.Rest.SendAsync(new RestRequest("GET", $"/sharing/rest/content/items/{id}", F()), t).ConfigureAwait(false);

        if (item.Refused || item.Json is not JsonObject body)
        {
            return McpToolResult.Refused(item, id);
        }

        JsonObject answer = Pick(body, "id", "title", "type", "typeKeywords", "owner", "access", "url", "snippet", "description",
            "tags", "categories", "created", "modified", "extent", "spatialReference", "accessInformation", "licenseInfo", "size");

        if (c.Arguments.Flag("includeData") == true)
        {
            RestAnswer data = await c.Rest.SendAsync(new RestRequest("GET", $"/sharing/rest/content/items/{id}/data", F()), t).ConfigureAwait(false);

            answer["data"] = data.Refused
                ? new JsonObject { ["unavailable"] = Message(data) }
                : data.Json ?? (JsonNode)(data.ContentType?.StartsWith("text/", StringComparison.OrdinalIgnoreCase) == true
                    ? data.Text
                    : $"{data.Body.Length:N0} bytes of {data.ContentType ?? "unknown type"}, not shown.");
        }

        return McpToolResult.Ok(answer, id);
    }

    private static async Task<McpToolResult> ListGroupsAsync(McpToolContext c, CancellationToken t)
    {
        Dictionary<string, string> query = F();
        query["q"] = c.Arguments.Optional("q") ?? "*";
        query["num"] = Clamp(c.Arguments.Integer("num") ?? 50, 1, 100).ToString(CultureInfo.InvariantCulture);

        RestAnswer answer = await c.Rest.SendAsync(new RestRequest("GET", "/sharing/rest/community/groups", query), t).ConfigureAwait(false);

        if (answer.Refused || answer.Json is not JsonObject body)
        {
            return McpToolResult.Refused(answer);
        }

        return McpToolResult.Ok(new JsonObject
        {
            ["total"] = body["total"]?.DeepClone(),
            ["groups"] = new JsonArray([.. (body["results"] as JsonArray ?? []).OfType<JsonObject>()
                .Select(g => (JsonNode)Pick(g, "id", "title", "owner", "access", "snippet", "tags", "isViewOnly"))]),
        });
    }

    private static async Task<McpToolResult> ListServicesAsync(McpToolContext c, CancellationToken t)
    {
        string path = c.Arguments.Optional("folder") is { Length: > 0 } folder ? $"/rest/services/{Segment(folder)}" : "/rest/services";
        RestAnswer answer = await c.Rest.SendAsync(new RestRequest("GET", path, F()), t).ConfigureAwait(false);

        return answer.Refused || answer.Json is not JsonObject body
            ? McpToolResult.Refused(answer)
            : McpToolResult.Ok(Pick(body, "folders", "services"));
    }

    private static async Task<McpToolResult> DescribeAsync(McpToolContext c, CancellationToken t)
    {
        string service = Service(c.Arguments.Required("service"));
        string root = $"/rest/services/{service}/FeatureServer";

        RestAnswer about = await c.Rest.SendAsync(new RestRequest("GET", root, F()), t).ConfigureAwait(false);

        if (about.Refused || about.Json is not JsonObject document)
        {
            return McpToolResult.Refused(about, service);
        }

        RestAnswer layers = await c.Rest.SendAsync(new RestRequest("GET", root + "/layers", F()), t).ConfigureAwait(false);

        if (layers.Refused || layers.Json is not JsonObject listed)
        {
            return McpToolResult.Refused(layers, service);
        }

        bool counts = c.Arguments.Flag("includeCounts") == true;

        async Task<JsonArray> ShapeAsync(JsonArray? from)
        {
            JsonArray shaped = [];

            foreach (JsonObject layer in (from ?? []).OfType<JsonObject>())
            {
                JsonObject one = Pick(layer, "id", "name", "type", "geometryType", "objectIdField", "globalIdField", "displayField",
                    "hasAttachments", "maxRecordCount", "capabilities", "extent", "relationships");

                one["fields"] = new JsonArray([.. (layer["fields"] as JsonArray ?? []).OfType<JsonObject>()
                    .Select(f => (JsonNode)Pick(f, "name", "type", "alias", "nullable", "editable", "domain"))]);

                if (counts && layer["id"] is JsonValue idValue && idValue.TryGetValue(out int layerId))
                {
                    Dictionary<string, string> query = F();
                    query["where"] = "1=1";
                    query["returnCountOnly"] = "true";
                    RestAnswer count = await c.Rest.SendAsync(new RestRequest("GET", $"{root}/{layerId}/query", query), t).ConfigureAwait(false);
                    one["count"] = count.Refused ? null : count.Json?["count"]?.DeepClone();
                }

                shaped.Add(one);
            }

            return shaped;
        }

        JsonObject answer = Pick(document, "serviceDescription", "description", "capabilities", "maxRecordCount", "spatialReference",
            "initialExtent", "fullExtent", "units", "supportsApplyEditsWithGlobalIds", "copyrightText");
        answer["service"] = service;
        answer["url"] = root;
        answer["layers"] = await ShapeAsync(listed["layers"] as JsonArray).ConfigureAwait(false);
        answer["tables"] = await ShapeAsync(listed["tables"] as JsonArray).ConfigureAwait(false);

        return McpToolResult.Ok(answer, service);
    }

    private static async Task<McpToolResult> QueryAsync(McpToolContext c, CancellationToken t)
    {
        string service = Service(c.Arguments.Required("service"));
        int layer = Layer(c.Arguments);
        JsonObject a = c.Arguments;

        Dictionary<string, string> query = F();
        query["where"] = a.Optional("where") ?? "1=1";
        query["outFields"] = a.Optional("outFields") ?? "*";
        query["returnGeometry"] = (a.Flag("returnGeometry") ?? false) ? "true" : "false";

        if (a.JsonText("geometry") is { } geometry)
        {
            query["geometry"] = geometry;
            query["geometryType"] = a.Optional("geometryType") ?? "esriGeometryEnvelope";
            query["spatialRel"] = a.Optional("spatialRel") ?? "esriSpatialRelIntersects";

            if (a.Integer("inSR") is { } inSr)
            {
                query["inSR"] = inSr.ToString(CultureInfo.InvariantCulture);
            }
        }

        if (a.Integer("outSR") is { } outSr)
        {
            query["outSR"] = outSr.ToString(CultureInfo.InvariantCulture);
        }

        bool countOnly = a.Flag("returnCountOnly") == true;
        bool statistics = a.JsonText("outStatistics") is not null;

        if (countOnly)
        {
            query["returnCountOnly"] = "true";
        }

        if (a.Flag("returnDistinctValues") == true)
        {
            query["returnDistinctValues"] = "true";
        }

        if (a.Optional("orderByFields") is { } order)
        {
            query["orderByFields"] = order;
        }

        if (statistics)
        {
            query["outStatistics"] = a.JsonText("outStatistics")!;

            if (a.Optional("groupByFieldsForStatistics") is { } groupBy)
            {
                query["groupByFieldsForStatistics"] = groupBy;
            }
        }

        if (!countOnly && !statistics)
        {
            query["resultOffset"] = Math.Max(0, a.Integer("resultOffset") ?? 0).ToString(CultureInfo.InvariantCulture);
            query["resultRecordCount"] = Clamp(a.Integer("resultRecordCount") ?? DefaultRecords, 1, MostRecords).ToString(CultureInfo.InvariantCulture);
        }

        string resource = $"{service}/{layer}";
        RestAnswer answer = await c.Rest.SendAsync(new RestRequest("GET", $"/rest/services/{service}/FeatureServer/{layer}/query", query), t)
            .ConfigureAwait(false);

        if (answer.Refused || answer.Json is not JsonObject body)
        {
            return McpToolResult.Refused(answer, resource);
        }

        if (countOnly)
        {
            return McpToolResult.Ok(Pick(body, "count"), resource);
        }

        JsonObject shaped = Pick(body, "objectIdFieldName", "geometryType", "spatialReference", "exceededTransferLimit");
        shaped["fields"] = new JsonArray([.. (body["fields"] as JsonArray ?? []).OfType<JsonObject>()
            .Select(f => (JsonNode)Pick(f, "name", "type", "alias"))]);
        JsonArray features = body["features"] as JsonArray ?? [];
        shaped["count"] = features.Count;
        shaped["features"] = new JsonArray([.. features.OfType<JsonObject>().Select(f => (JsonNode)Pick(f, "attributes", "geometry"))]);

        return McpToolResult.Ok(shaped, resource);
    }

    // ---------------------------------------------------------------------- edit tools

    private static async Task<McpToolResult> ApplyEditsAsync(McpToolContext c, CancellationToken t)
    {
        string service = Service(c.Arguments.Required("service"));
        int layer = Layer(c.Arguments);
        JsonObject a = c.Arguments;

        Dictionary<string, string> form = F();

        foreach (string part in new[] { "adds", "updates" })
        {
            if (a.JsonText(part) is { } json)
            {
                form[part] = json;
            }
        }

        if (a["deletes"] is { } deletes)
        {
            form["deletes"] = deletes is JsonArray ids
                ? string.Join(',', ids.Select(i => i is JsonValue v && v.TryGetValue(out string? s) ? s : i?.ToJsonString()))
                : a.Optional("deletes") ?? string.Empty;
        }

        if (!form.ContainsKey("adds") && !form.ContainsKey("updates") && !form.ContainsKey("deletes"))
        {
            throw new McpArgumentException("Send at least one of 'adds', 'updates' or 'deletes'.");
        }

        form["useGlobalIds"] = a.Flag("useGlobalIds") == true ? "true" : "false";
        form["rollbackOnFailure"] = a.Flag("rollbackOnFailure") == false ? "false" : "true";

        string resource = $"{service}/{layer}";
        RestAnswer answer = await c.Rest.SendAsync(
            new RestRequest("POST", $"/rest/services/{service}/FeatureServer/{layer}/applyEdits", Form: form), t).ConfigureAwait(false);

        return answer.Refused || answer.Json is not JsonNode body
            ? McpToolResult.Refused(answer, resource)
            : McpToolResult.Ok(body, resource, answer.Status);
    }

    private static async Task<McpToolResult> AddAttachmentAsync(McpToolContext c, CancellationToken t)
    {
        string service = Service(c.Arguments.Required("service"));
        int layer = Layer(c.Arguments);
        int objectId = c.Arguments.Integer("objectId") ?? throw new McpArgumentException("'objectId' is required.");
        string fileName = c.Arguments.Required("fileName");
        string contentType = c.Arguments.Required("contentType");

        byte[] bytes;

        try
        {
            bytes = Convert.FromBase64String(c.Arguments.Required("base64"));
        }
        catch (FormatException)
        {
            throw new McpArgumentException("'base64' is not base64.");
        }

        if (bytes.Length > MostAttachmentBytes)
        {
            throw new McpArgumentException($"The file is {bytes.Length:N0} bytes; MCP sends at most {MostAttachmentBytes:N0}.");
        }

        if (!System.Net.Http.Headers.MediaTypeHeaderValue.TryParse(contentType, out _))
        {
            throw new McpArgumentException($"'{contentType}' is not a media type.");
        }

        string resource = $"{service}/{layer}/{objectId}";
        RestAnswer answer = await c.Rest.SendAsync(
            new RestRequest("POST", $"/rest/services/{service}/FeatureServer/{layer}/{objectId}/addAttachment",
                Form: F(), File: new RestFile("attachment", fileName, contentType, bytes)), t).ConfigureAwait(false);

        return answer.Refused || answer.Json is not JsonNode body
            ? McpToolResult.Refused(answer, resource)
            : McpToolResult.Ok(body, resource, answer.Status);
    }

    private static async Task<McpToolResult> DeleteAttachmentsAsync(McpToolContext c, CancellationToken t)
    {
        string service = Service(c.Arguments.Required("service"));
        int layer = Layer(c.Arguments);
        int objectId = c.Arguments.Integer("objectId") ?? throw new McpArgumentException("'objectId' is required.");
        string ids = c.Arguments["attachmentIds"] is JsonArray list && list.Count > 0
            ? string.Join(',', list.Select(i => i?.ToString()))
            : throw new McpArgumentException("'attachmentIds' must list at least one id.");

        Dictionary<string, string> form = F();
        form["attachmentIds"] = ids;

        string resource = $"{service}/{layer}/{objectId}";
        RestAnswer answer = await c.Rest.SendAsync(
            new RestRequest("POST", $"/rest/services/{service}/FeatureServer/{layer}/{objectId}/deleteAttachments", Form: form), t)
            .ConfigureAwait(false);

        return answer.Refused || answer.Json is not JsonNode body
            ? McpToolResult.Refused(answer, resource)
            : McpToolResult.Ok(body, resource, answer.Status);
    }

    // ---------------------------------------------------------------------- helpers

    /// <summary>A fresh <c>f=json</c>.</summary>
    internal static Dictionary<string, string> F() => new(StringComparer.Ordinal) { ["f"] = "json" };

    /// <summary>REST's answer passed on, or its refusal.</summary>
    internal static McpToolResult Pass(RestAnswer answer, string? resource = null) =>
        answer.Refused || answer.Json is not JsonNode body
            ? McpToolResult.Refused(answer, resource)
            : McpToolResult.Ok(body, resource, answer.Status);

    /// <summary>The named properties of an object, copied, in that order; those absent are left out.</summary>
    internal static JsonObject Pick(JsonObject from, params string[] names)
    {
        JsonObject picked = [];

        foreach (string name in names)
        {
            if (from.TryGetPropertyValue(name, out JsonNode? value))
            {
                picked[name] = value?.DeepClone();
            }
        }

        return picked;
    }

    /// <summary>A refusal's sentence.</summary>
    internal static string Message(RestAnswer answer) =>
        answer.Json?["error"]?["message"]?.ToString() ?? answer.Json?["message"]?.ToString() ?? $"answered {answer.Status}";

    private static int Clamp(int value, int least, int most) => Math.Min(most, Math.Max(least, value));

    [GeneratedRegex(@"^[\p{L}\p{N}_\-\. ]{1,128}$")]
    private static partial Regex SegmentPattern();

    [GeneratedRegex("^[A-Za-z0-9]{1,64}$")]
    private static partial Regex ItemIdPattern();

    /// <summary>One path segment from a tool argument, refused if it could leave its place in the path.</summary>
    internal static string Segment(string value)
    {
        string trimmed = value.Trim();

        if (!SegmentPattern().IsMatch(trimmed) || trimmed is "." or "..")
        {
            throw new McpArgumentException($"'{value}' is not a name this server uses (letters, digits, _, - and . only).");
        }

        return Uri.EscapeDataString(trimmed);
    }

    /// <summary>A service as <c>folder/name</c> (or <c>name</c>), each part checked and escaped.</summary>
    internal static string Service(string qualified)
    {
        string[] parts = qualified.Trim().Trim('/').Split('/');

        if (parts.Length is < 1 or > 2)
        {
            throw new McpArgumentException($"'{qualified}' is not a service: name it folder/name, as list_services shows.");
        }

        return string.Join('/', parts.Select(Segment));
    }

    /// <summary>An item id.</summary>
    internal static string ItemId(string id) =>
        ItemIdPattern().IsMatch(id.Trim())
            ? id.Trim()
            : throw new McpArgumentException($"'{id}' is not an item id.");

    private static int Layer(JsonObject arguments) =>
        arguments.Integer("layer") is { } layer and >= 0
            ? layer
            : throw new McpArgumentException("'layer' is required: a layer's id, 0 or more (describe_service lists them).");
}
