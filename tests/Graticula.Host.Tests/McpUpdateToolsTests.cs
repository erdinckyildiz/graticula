using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using System.Text.Json.Nodes;
using System.Threading;
using System.Threading.Tasks;
using Graticula.Host.Forms;
using Graticula.Host.Mcp;
using Graticula.Platform.Admin;
using Graticula.Platform.Identity;
using Xunit;

namespace Graticula.Host.Tests;

/// <summary>
/// The tools that change an item — ADR-347 — against a fake REST surface that keeps the items, so that the contract the
/// assistant's <i>Undo</i> depends on can be tested: change, send <c>before</c> back, and the item is what it was. That the
/// server does it through Studio's own endpoints is the conformance suite's (<c>McpChangesItemsThroughTheServerTests</c>).
/// </summary>
public sealed class McpUpdateToolsTests
{
    private const string Origin = "https://gis.example.org";
    private const string MapId = "0123456789abcdef0123456789abcdef";
    private const string FormId = "1123456789abcdef0123456789abcdef";
    private const string BoardId = "2123456789abcdef0123456789abcdef";
    private const string ServiceItemId = "3123456789abcdef0123456789abcdef";

    private static readonly McpServer Server = new(McpCatalog.Tools, "test");

    private static readonly McpCaller Owner =
        new(false, false, "ayse", Authorization.Resolve(UserTypes.Unrestricted, [Roles.Publisher]));

    private const string Trees = """
        {"id":0,"name":"Trees","geometryType":"esriGeometryPoint","displayField":"species",
         "fields":[
          {"name":"objectid","type":"esriFieldTypeOID","alias":"OBJECTID","editable":false},
          {"name":"species","type":"esriFieldTypeString","alias":"Species","editable":true},
          {"name":"height","type":"esriFieldTypeDouble","editable":true},
          {"name":"planted","type":"esriFieldTypeDate","editable":true}]}
        """;

    /// <summary>A portal with a few items, kept as the endpoints keep them.</summary>
    private sealed class FakePortal : IRestDispatcher
    {
        public Dictionary<string, JsonObject> Items { get; } = [];

        public Dictionary<string, JsonNode> Data { get; } = [];

        public Dictionary<string, JsonObject> Maps { get; } = [];

        public Dictionary<string, JsonObject> Forms { get; } = [];

        public List<RestRequest> Asked { get; } = [];

        public bool FormPublished { get; set; }

        /// <summary>What a query of the trees layer answers: its species, counted.</summary>
        public string GroupAnswer { get; set; } = """{"features":[{"attributes":{"species":"Oak","n":3}},{"attributes":{"species":"Elm","n":2}}]}""";

        public string? RefuseUpdate { get; set; }

        public Task<RestAnswer> SendAsync(RestRequest request, CancellationToken cancellationToken)
        {
            Asked.Add(request);

            return Task.FromResult(Answer(request));
        }

        private static RestAnswer Json(JsonNode json, int status = 200) => new(status, "application/json", Encoding.UTF8.GetBytes(json.ToJsonString()));

        private static RestAnswer Json(string json, int status = 200) => new(status, "application/json", Encoding.UTF8.GetBytes(json));

        private static RestAnswer No(int status = 404) => Json($$$"""{"error":{"code":{{{status}}},"message":"no"}}""", status);

        private RestAnswer Answer(RestRequest r)
        {
            string[] p = r.Path.Trim('/').Split('/');

            if (r.Path == "/rest/services/hosted/trees/FeatureServer/0")
            {
                return Json(Trees);
            }

            if (r.Path == "/rest/services/hosted/trees/FeatureServer/0/query")
            {
                return Json(GroupAnswer);
            }

            if (r.Path == "/rest/services/hosted/trees/FeatureServer")
            {
                return Json("""{"layers":[{"id":0,"name":"Trees"},{"id":1,"name":"Paths"}]}""");
            }

            if (r.Path == "/rest/services/hosted/paths/FeatureServer/1" || r.Path == "/rest/services/hosted/trees/FeatureServer/1")
            {
                return Json("""{"id":1,"name":"Paths","geometryType":"esriGeometryPolyline","fields":[{"name":"objectid","type":"esriFieldTypeOID"}]}""");
            }

            if (r.Path == "/sharing/rest/search")
            {
                return Json($$"""{"total":1,"nextStart":-1,"results":[{"id":"{{ServiceItemId}}","type":"Feature Service","url":"{{Origin}}/rest/services/hosted/trees/FeatureServer"}]}""");
            }

            if (p is ["sharing", "rest", "content", "items", var id] && r.Method == "GET")
            {
                return Items.TryGetValue(id, out JsonObject? item) ? Json(item) : No();
            }

            if (p is ["sharing", "rest", "content", "items", var id2, "data"] && r.Method == "GET")
            {
                return Data.TryGetValue(id2, out JsonNode? data) ? Json(data) : No();
            }

            if (p is ["sharing", "rest", "content", "users", var user, "items", var id3, "update"] && r.Method == "POST")
            {
                if (RefuseUpdate is not null)
                {
                    return Json($$$"""{"error":{"code":400,"message":"{{{RefuseUpdate}}}"}}""", 400);
                }

                if (!Items.TryGetValue(id3, out JsonObject? item) || item["owner"]!.ToString() != user)
                {
                    return No();
                }

                foreach ((string key, string value) in r.Form!)
                {
                    switch (key)
                    {
                        case "f":
                            break;
                        case "tags":
                            item["tags"] = new JsonArray([.. value.Split(',', StringSplitOptions.RemoveEmptyEntries).Select(x => (JsonNode)x)]);
                            break;
                        case "text":
                            Data[id3] = JsonNode.Parse(value)!;
                            break;
                        default:
                            item[key] = value.Length == 0 ? null : value;
                            break;
                    }
                }

                return Json("""{"success":true}""");
            }

            if (p is ["content", "webmaps", var mapId, "tags"] && r.Method == "PUT")
            {
                Items[mapId]["tags"] = new JsonArray();

                return Json("""{"tags":[]}""");
            }

            if (p is ["content", "webmaps", var mapId2])
            {
                if (!Maps.TryGetValue(mapId2, out JsonObject? map))
                {
                    return No();
                }

                if (r.Method == "GET")
                {
                    return Json(map);
                }

                JsonObject body = JsonNode.Parse(r.Json!)!.AsObject();
                map["title"] = body["title"]?.DeepClone();
                map["snippet"] = body["snippet"]?.DeepClone();
                map["sharing"] = body["sharing"]?.DeepClone();
                map["document"] = body["document"]!.DeepClone();

                return Json(map);
            }

            if (p is ["admin", "forms", var formId])
            {
                return Forms.TryGetValue(formId, out JsonObject? form) ? Json(WithPublication(form)) : No();
            }

            if (p is ["admin", "forms", var formId2, "model"] && r.Method == "PUT")
            {
                if (!Forms.TryGetValue(formId2, out JsonObject? form))
                {
                    return No();
                }

                JsonObject sent = JsonNode.Parse(r.Json!)!.AsObject();

                if (sent["sheets"] is not JsonArray)
                {
                    return Json("""{"error":{"code":400,"message":"The model was not saved."}}""", 400);
                }

                bool stale = FormPublished;
                form["model"] = sent;

                return Json($$"""{"id":"{{formId2}}","notices":[],"changedSincePublished":{{(stale ? "true" : "false")}}}""");
            }

            return No();
        }

        private JsonObject WithPublication(JsonObject form)
        {
            JsonObject copy = (JsonObject)form.DeepClone();
            copy["publication"] = FormPublished ? new JsonObject { ["service"] = "hosted/trees" } : null;

            return copy;
        }
    }

    private static (FakePortal Portal, McpScope Scope) Setup()
    {
        FakePortal portal = new();
        portal.Items[MapId] = Parse($$"""{"id":"{{MapId}}","type":"Web Map","title":"Trees map","snippet":"Where the trees are","description":"Long text","owner":"ayse","tags":["trees","city"],"licenseInfo":null,"accessInformation":null}""");
        portal.Maps[MapId] = Parse($$$"""
            {"id":"{{{MapId}}}","title":"Trees map","snippet":"Where the trees are","sharing":"organization","document":{"operationalLayers":[
              {"id":"a1","layerType":"ArcGISFeatureLayer","url":"{{{Origin}}}/rest/services/hosted/trees/FeatureServer/0","title":"Trees","visibility":true,"opacity":1},
              {"id":"b2","layerType":"ArcGISFeatureLayer","url":"{{{Origin}}}/rest/services/hosted/trees/FeatureServer/1","title":"Paths","visibility":true,"opacity":1}],
             "baseMap":{"baseMapLayers":[{"id":"OpenStreetMap","layerType":"OpenStreetMap","title":"OpenStreetMap","visibility":true,"opacity":1}],"title":"OpenStreetMap"},
             "spatialReference":{"wkid":102100},"version":"2.31"}}
            """);

        IReadOnlyList<FormQuestionSpec> questions =
        [
            new("text", "species", "Species", true, null, []),
            new("select_one", "health", "Health", false, "How is it", [("good", "Good"), ("poor", "Poor")]),
            new("integer", "age", "Age", false, null, []),
        ];
        portal.Forms[FormId] = new JsonObject
        {
            ["id"] = FormId,
            ["title"] = "Tree survey",
            ["model"] = FormFromLayer.Model("Tree survey", questions, null),
        };
        portal.Items[FormId] = Parse($$"""{"id":"{{FormId}}","type":"Form","title":"Tree survey","owner":"ayse","tags":[]}""");

        portal.Items[BoardId] = Parse($$"""{"id":"{{BoardId}}","type":"Dashboard","title":"Ops","owner":"ayse","tags":[]}""");
        portal.Data[BoardId] = McpCatalog.BlankDashboard("Ops");

        return (portal, new McpScope(Owner, McpTiers.Read | McpTiers.Edit, portal, (_, _) => Task.CompletedTask, null, Origin));
    }

    private static JsonObject Parse(string json) => JsonNode.Parse(json)!.AsObject();

    private static async Task<JsonObject> CallAsync(McpScope scope, string tool, JsonObject arguments) =>
        (await Server.HandleAsync(new JsonObject
        {
            ["jsonrpc"] = "2.0",
            ["id"] = 1,
            ["method"] = "tools/call",
            ["params"] = new JsonObject { ["name"] = tool, ["arguments"] = arguments },
        }, scope, CancellationToken.None))!;

    private static JsonObject Result(JsonObject response) =>
        response["result"]!["structuredContent"] as JsonObject
        ?? JsonNode.Parse(response["result"]!["content"]!.AsArray().Select(c => c!["text"]?.GetValue<string>()).Last(s => s is not null && s.StartsWith('{'))!)!.AsObject();

    private static bool IsError(JsonObject response) => response["result"]!["isError"]?.GetValue<bool>() == true;

    private static JsonObject Ok(JsonObject response)
    {
        Assert.False(IsError(response), response.ToJsonString());

        return Result(response);
    }

    // ------------------------------------------------------------------------------------------------------ the catalog

    [Fact]
    public async Task The_four_tools_are_edit_tier_and_change_things()
    {
        (_, McpScope scope) = Setup();
        JsonObject listed = (await Server.HandleAsync(new JsonObject { ["jsonrpc"] = "2.0", ["id"] = 1, ["method"] = "tools/list" }, scope, CancellationToken.None))!;
        JsonObject[] tools = [.. listed["result"]!["tools"]!.AsArray().OfType<JsonObject>()];

        foreach (string name in new[] { "update_item", "update_web_map", "update_form", "update_dashboard" })
        {
            JsonObject tool = tools.Single(x => x["name"]!.GetValue<string>() == name);
            Assert.False(tool["annotations"]!["readOnlyHint"]!.GetValue<bool>());
            Assert.Contains("before", tool["description"]!.GetValue<string>(), StringComparison.Ordinal);
            Assert.Equal(McpTiers.Edit, McpCatalog.Tools.Single(x => x.Name == name).Tier);
        }

        McpScope readOnly = new(Owner, McpTiers.Read, new FakePortal(), (_, _) => Task.CompletedTask, null, Origin);
        JsonObject readList = (await Server.HandleAsync(new JsonObject { ["jsonrpc"] = "2.0", ["id"] = 1, ["method"] = "tools/list" }, readOnly, CancellationToken.None))!;
        Assert.DoesNotContain(readList["result"]!["tools"]!.AsArray(), x => x!["name"]!.GetValue<string>().StartsWith("update_", StringComparison.Ordinal));
    }

    // ------------------------------------------------------------------------------------------------------ update_item

    [Fact]
    public async Task Update_item_changes_what_is_sent_as_the_owner_and_undoes_with_before()
    {
        (FakePortal portal, McpScope scope) = Setup();
        JsonObject original = (JsonObject)portal.Items[MapId].DeepClone();

        JsonObject result = Ok(await CallAsync(scope, "update_item", new JsonObject
        {
            ["id"] = MapId,
            ["title"] = "Street trees",
            ["tags"] = new JsonArray("trees", "streets"),
            ["licenseInfo"] = "CC-BY",
        }));

        RestRequest sent = portal.Asked.Single(r => r.Method == "POST");
        Assert.Equal($"/sharing/rest/content/users/ayse/items/{MapId}/update", sent.Path);
        Assert.Equal("Street trees", portal.Items[MapId]["title"]!.ToString());
        Assert.Equal("trees,streets", sent.Form!["tags"]);
        Assert.Equal(["licenseInfo", "tags", "title"], result["changed"]!.AsArray().Select(x => x!.ToString()).Order());
        Assert.Equal("Where the trees are", portal.Items[MapId]["snippet"]!.ToString());

        // The contract: before, passed back, restores exactly (a field that was empty is cleared again).
        JsonObject before = result["before"]!.AsObject();
        Assert.Equal("Trees map", before["title"]!.ToString());
        Assert.Equal(MapId, before["id"]!.ToString());
        Ok(await CallAsync(scope, "update_item", (JsonObject)before.DeepClone()));

        Assert.Equal(original["title"]!.ToString(), portal.Items[MapId]["title"]!.ToString());
        Assert.Equal(original["snippet"]!.ToString(), portal.Items[MapId]["snippet"]!.ToString());
        Assert.Equal(["trees", "city"], portal.Items[MapId]["tags"]!.AsArray().Select(x => x!.ToString()));
        Assert.True(string.IsNullOrEmpty(portal.Items[MapId]["licenseInfo"]?.ToString()));
    }

    [Fact]
    public async Task Update_item_clears_a_web_maps_tags_through_its_own_call_and_undoes_that_too()
    {
        (FakePortal portal, McpScope scope) = Setup();
        JsonObject result = Ok(await CallAsync(scope, "update_item", new JsonObject { ["id"] = MapId, ["tags"] = new JsonArray() }));

        Assert.Contains(portal.Asked, r => r.Method == "PUT" && r.Path == $"/content/webmaps/{MapId}/tags");
        Assert.Empty(portal.Items[MapId]["tags"]!.AsArray());

        Ok(await CallAsync(scope, "update_item", (JsonObject)result["before"]!.DeepClone()));
        Assert.Equal(["trees", "city"], portal.Items[MapId]["tags"]!.AsArray().Select(x => x!.ToString()));
    }

    [Fact]
    public async Task Update_item_wants_something_to_change_and_passes_on_a_refusal()
    {
        (FakePortal portal, McpScope scope) = Setup();

        Assert.True(IsError(await CallAsync(scope, "update_item", new JsonObject { ["id"] = MapId })));
        Assert.True(IsError(await CallAsync(scope, "update_item", new JsonObject { ["id"] = MapId, ["title"] = "  " })));

        portal.RefuseUpdate = "this portal does not keep 'accessInformation' for a web map item";
        JsonObject refused = await CallAsync(scope, "update_item", new JsonObject { ["id"] = MapId, ["accessInformation"] = "x" });
        Assert.True(IsError(refused));
        Assert.Contains("does not keep", refused.ToJsonString(), StringComparison.Ordinal);
    }

    // -------------------------------------------------------------------------------------------------- update_web_map

    [Fact]
    public async Task Update_web_map_edits_a_layer_by_title_and_keeps_the_maps_title_snippet_and_sharing()
    {
        (FakePortal portal, McpScope scope) = Setup();
        JsonObject original = (JsonObject)portal.Maps[MapId]["document"]!.DeepClone();

        JsonObject result = Ok(await CallAsync(scope, "update_web_map", new JsonObject
        {
            ["id"] = MapId,
            ["layer"] = "trees",
            ["visible"] = false,
            ["opacity"] = 0.5,
            ["layerTitle"] = "Street trees",
            ["filter"] = "species = 'Oak'",
            ["renderer"] = Parse("""{"type":"simple","symbol":{"type":"esriSMS","color":[255,0,0,255],"size":6}}"""),
        }));

        RestRequest put = portal.Asked.Single(r => r.Method == "PUT");
        JsonObject body = JsonNode.Parse(put.Json!)!.AsObject();
        Assert.Equal("Trees map", body["title"]!.ToString());
        Assert.Equal("Where the trees are", body["snippet"]!.ToString());
        Assert.Equal("organization", body["sharing"]!.ToString());

        JsonObject layer = portal.Maps[MapId]["document"]!["operationalLayers"]!.AsArray()[0]!.AsObject();
        Assert.False(layer["visibility"]!.GetValue<bool>());
        Assert.Equal(0.5, layer["opacity"]!.GetValue<double>());
        Assert.Equal("Street trees", layer["title"]!.ToString());
        Assert.Equal("species = 'Oak'", layer["layerDefinition"]!["definitionExpression"]!.ToString());
        Assert.Equal("simple", layer["layerDefinition"]!["drawingInfo"]!["renderer"]!["type"]!.ToString());

        // The filter was tried on the layer first, as Studio's filter box does.
        Assert.Contains(portal.Asked, r => r.Path == "/rest/services/hosted/trees/FeatureServer/0/query" && r.Query!["returnCountOnly"] == "true");

        // The contract.
        Assert.True(JsonNode.DeepEquals(original, result["before"]!["document"]));
        Ok(await CallAsync(scope, "update_web_map", new JsonObject { ["id"] = MapId, ["document"] = result["before"]!["document"]!.DeepClone() }));
        Assert.True(JsonNode.DeepEquals(original, portal.Maps[MapId]["document"]));
    }

    [Fact]
    public async Task Update_web_map_adds_layers_on_top_moves_and_removes_and_undoes_it_all()
    {
        (FakePortal portal, McpScope scope) = Setup();
        JsonObject original = (JsonObject)portal.Maps[MapId]["document"]!.DeepClone();

        JsonObject added = Ok(await CallAsync(scope, "update_web_map", new JsonObject
        {
            ["id"] = MapId,
            ["addLayers"] = new JsonArray("hosted/trees/1"),
            ["basemap"] = "none",
        }));

        JsonArray layers = portal.Maps[MapId]["document"]!["operationalLayers"]!.AsArray();
        Assert.Equal(3, layers.Count);
        Assert.Equal("Paths", layers[2]!["title"]!.ToString());
        Assert.Empty(portal.Maps[MapId]["document"]!["baseMap"]!["baseMapLayers"]!.AsArray());
        Assert.Equal("Paths", added["layers"]![0]!["title"]!.ToString());

        Ok(await CallAsync(scope, "update_web_map", new JsonObject { ["id"] = MapId, ["layer"] = "b2", ["position"] = "bottom" }));
        Assert.Equal("b2", portal.Maps[MapId]["document"]!["operationalLayers"]![0]!["id"]!.ToString());

        Ok(await CallAsync(scope, "update_web_map", new JsonObject { ["id"] = MapId, ["layer"] = "Trees", ["remove"] = true }));
        Assert.DoesNotContain(portal.Maps[MapId]["document"]!["operationalLayers"]!.AsArray(), l => l!["id"]!.ToString() == "a1");

        // Undo the first change: what it said was before it, is back.
        Ok(await CallAsync(scope, "update_web_map", new JsonObject { ["id"] = MapId, ["document"] = added["before"]!["document"]!.DeepClone() }));
        Assert.True(JsonNode.DeepEquals(original, portal.Maps[MapId]["document"]));
    }

    [Fact]
    public async Task Update_web_map_sets_unique_value_labels_and_pop_up_and_removes_the_labels_again()
    {
        (FakePortal portal, McpScope scope) = Setup();

        Ok(await CallAsync(scope, "update_web_map", new JsonObject
        {
            ["id"] = MapId,
            ["layer"] = "a1",
            ["renderer"] = Parse("""{"type":"uniqueValue","field1":"species","uniqueValueInfos":[{"value":"Oak","label":"Oak","symbol":{"type":"esriSMS"}}]}"""),
            ["labelingInfo"] = new JsonArray(Parse("""{"labelExpression":"[species]","symbol":{"type":"esriTS"}}""")),
            ["popupInfo"] = Parse("""{"title":"{species}"}"""),
        }));

        JsonObject layer = portal.Maps[MapId]["document"]!["operationalLayers"]![0]!.AsObject();
        Assert.True(layer["showLabels"]!.GetValue<bool>());
        Assert.Equal("{species}", layer["popupInfo"]!["title"]!.ToString());
        Assert.Single(layer["layerDefinition"]!["drawingInfo"]!["labelingInfo"]!.AsArray());

        Ok(await CallAsync(scope, "update_web_map", new JsonObject { ["id"] = MapId, ["layer"] = "a1", ["labelingInfo"] = new JsonArray() }));
        layer = portal.Maps[MapId]["document"]!["operationalLayers"]![0]!.AsObject();
        Assert.Null(layer["showLabels"]);
        Assert.Null(layer["layerDefinition"]!["drawingInfo"]!["labelingInfo"]);
        Assert.NotNull(layer["layerDefinition"]!["drawingInfo"]!["renderer"]);
    }

    [Fact]
    public async Task Update_web_map_refuses_what_it_cannot_do_before_it_saves_anything()
    {
        (FakePortal portal, McpScope scope) = Setup();
        JsonObject Two(string title) => Parse($$"""{"id":"c3","title":"{{title}}","visibility":true,"opacity":1}""");

        ((JsonArray)portal.Maps[MapId]["document"]!["operationalLayers"]!).Add(Two("Trees"));

        JsonObject[] wrong =
        [
            new() { ["id"] = MapId },
            new() { ["id"] = MapId, ["visible"] = true },
            new() { ["id"] = MapId, ["layer"] = "Trees" },
            new() { ["id"] = MapId, ["layer"] = "Trees", ["visible"] = false },
            new() { ["id"] = MapId, ["layer"] = "nope", ["visible"] = false },
            new() { ["id"] = MapId, ["layer"] = "a1", ["opacity"] = 2 },
            new() { ["id"] = MapId, ["layer"] = "a1", ["renderer"] = Parse("""{"type":"heatmap"}""") },
            new() { ["id"] = MapId, ["layer"] = "a1", ["renderer"] = Parse("""{"type":"uniqueValue"}""") },
            new() { ["id"] = MapId, ["layer"] = "a1", ["position"] = "sideways" },
            new() { ["id"] = MapId, ["layer"] = "a1", ["remove"] = true, ["visible"] = true },
            new() { ["id"] = MapId, ["document"] = Parse("""{"operationalLayers":[]}"""), ["basemap"] = "osm" },
        ];

        foreach (JsonObject arguments in wrong)
        {
            Assert.True(IsError(await CallAsync(scope, "update_web_map", arguments)), arguments.ToJsonString());
        }

        Assert.DoesNotContain(portal.Asked, r => r.Method == "PUT");
    }

    // ------------------------------------------------------------------------------------------------------ update_form

    private static string[] SurveyNames(JsonObject model) =>
        [.. McpCatalog.QuestionSummary(model).Select(q => q!["name"]!.ToString())];

    [Fact]
    public async Task Update_form_adds_changes_and_removes_questions_and_undoes_it_with_before()
    {
        (FakePortal portal, McpScope scope) = Setup();
        JsonObject original = (JsonObject)portal.Forms[FormId]["model"]!.DeepClone();

        JsonObject result = Ok(await CallAsync(scope, "update_form", new JsonObject
        {
            ["id"] = FormId,
            ["addQuestions"] = new JsonArray(
                Parse("""{"type":"select_one","name":"condition","label":"Condition","required":true,"choices":["fine","bad"]}"""),
                Parse("""{"type":"note","name":"remark","label":"Remark"}""")),
            ["after"] = "species",
            ["changeQuestions"] = new JsonArray(Parse("""{"name":"health","label":"Tree health","required":true,"hint":"Pick one","choices":[{"name":"ok","label":"OK"},{"name":"ill","label":"Ill"},{"name":"dead","label":"Dead"}]}""")),
            ["removeQuestions"] = new JsonArray("age"),
        }));

        JsonObject model = portal.Forms[FormId]["model"]!.AsObject();
        Assert.Equal(["species", "condition", "remark", "health"], SurveyNames(model));
        JsonObject survey = model["sheets"]!.AsArray().OfType<JsonObject>().Single(s => s["name"]!.ToString() == "survey");
        JsonArray health = survey["rows"]!.AsArray().OfType<JsonArray>().Single(r => r[1]!.ToString() == "health");
        Assert.Equal("Tree health", health[2]!.ToString());
        Assert.Equal("yes", health[3]!.ToString());
        Assert.Equal("Pick one", health[4]!.ToString());
        JsonArray choices = model["sheets"]!.AsArray().OfType<JsonObject>().Single(s => s["name"]!.ToString() == "choices")["rows"]!.AsArray();
        Assert.Equal(3, choices.Count(r => r![0]!.ToString() == "health_list"));
        Assert.Equal(2, choices.Count(r => r![0]!.ToString() == "condition_list"));
        Assert.False(result["published"]!.GetValue<bool>());

        // The contract.
        Assert.True(JsonNode.DeepEquals(original, result["before"]!["model"]));
        Ok(await CallAsync(scope, "update_form", new JsonObject { ["id"] = FormId, ["model"] = result["before"]!["model"]!.DeepClone() }));
        Assert.True(JsonNode.DeepEquals(original, portal.Forms[FormId]["model"]));
    }

    [Fact]
    public async Task Update_form_says_a_published_form_must_be_published_again_and_never_publishes()
    {
        (FakePortal portal, McpScope scope) = Setup();
        portal.FormPublished = true;

        JsonObject result = Ok(await CallAsync(scope, "update_form", new JsonObject
        {
            ["id"] = FormId,
            ["changeQuestions"] = new JsonArray(Parse("""{"name":"species","label":"Tree species"}""")),
        }));

        Assert.True(result["published"]!.GetValue<bool>());
        Assert.True(result["changedSincePublished"]!.GetValue<bool>());
        Assert.Contains("published again", result["republish"]!.ToString(), StringComparison.Ordinal);
        Assert.DoesNotContain(portal.Asked, r => r.Path.EndsWith("/publish", StringComparison.Ordinal));
    }

    [Fact]
    public async Task Update_form_drops_a_choice_list_nothing_uses_and_refuses_the_wrong_edits()
    {
        (FakePortal portal, McpScope scope) = Setup();
        Ok(await CallAsync(scope, "update_form", new JsonObject { ["id"] = FormId, ["removeQuestions"] = new JsonArray("health") }));
        JsonObject model = portal.Forms[FormId]["model"]!.AsObject();
        Assert.Empty(model["sheets"]!.AsArray().OfType<JsonObject>().Single(s => s["name"]!.ToString() == "choices")["rows"]!.AsArray());

        JsonObject[] wrong =
        [
            new() { ["id"] = FormId },
            new() { ["id"] = FormId, ["removeQuestions"] = new JsonArray("nope") },
            new() { ["id"] = FormId, ["addQuestions"] = new JsonArray(Parse("""{"type":"text","name":"species","label":"Again"}""")) },
            new() { ["id"] = FormId, ["addQuestions"] = new JsonArray(Parse("""{"type":"select_one","name":"x","label":"X"}""")) },
            new() { ["id"] = FormId, ["changeQuestions"] = new JsonArray(Parse("""{"name":"age","choices":["a"]}""")) },
            new() { ["id"] = FormId, ["addQuestions"] = new JsonArray(Parse("""{"type":"text","name":"y","label":"Y"}""")), ["after"] = "nope" },
            new() { ["id"] = FormId, ["model"] = Parse("""{"format":"xlsform/1","sheets":[]}"""), ["removeQuestions"] = new JsonArray("age") },
        ];

        foreach (JsonObject arguments in wrong)
        {
            Assert.True(IsError(await CallAsync(scope, "update_form", arguments)), arguments.ToJsonString());
        }
    }

    // ------------------------------------------------------------------------------------------------ update_dashboard

    [Fact]
    public async Task Update_dashboard_adds_widgets_as_the_designer_writes_them_and_undoes_it()
    {
        (FakePortal portal, McpScope scope) = Setup();
        JsonNode original = portal.Data[BoardId].DeepClone();

        JsonObject result = Ok(await CallAsync(scope, "update_dashboard", new JsonObject
        {
            ["id"] = BoardId,
            ["addWidgets"] = new JsonArray(
                Parse("""{"type":"indicator","layer":"hosted/trees/0"}"""),
                Parse("""{"type":"chart","chart":"pie","layer":"hosted/trees/0","name":"By species"}"""),
                Parse("""{"type":"list","layer":"hosted/trees/0","fields":["species","height"]}"""),
                Parse($$"""{"type":"details","layer":"hosted/trees/0"}"""),
                Parse($$"""{"type":"map","mapItemId":"{{MapId}}"}""")),
        }));

        JsonObject saved = portal.Data[BoardId].AsObject();
        JsonArray widgets = saved["desktopView"]!["widgets"]!.AsArray();
        Assert.Equal(["indicatorWidget", "pieChartWidget", "listWidget", "detailsWidget", "mapWidget"], widgets.Select(w => w!["type"]!.ToString()));

        JsonObject indicator = widgets[0]!.AsObject();
        Assert.Equal(ServiceItemId, indicator["datasets"]![0]!["dataSource"]!["itemId"]!.ToString());
        Assert.Equal("COUNT_OBJECTID", indicator["datasets"]![0]!["statisticDefinitions"]![0]!["outStatisticFieldName"]!.ToString());
        Assert.Contains("Count of Trees", indicator["caption"]!.ToString(), StringComparison.Ordinal);

        JsonObject pie = widgets[1]!.AsObject();
        Assert.Equal("species", pie["datasets"]![0]!["groupByFields"]![0]!.ToString());
        Assert.Equal("species", pie["chartConfig"]!["chartRenderer"]!["field1"]!.ToString());
        Assert.Equal(4, pie["chartConfig"]!["chartRenderer"]!["uniqueValueInfos"]!.AsArray().Count);
        Assert.Equal("{field/species}", widgets[2]!["text"]!.ToString().Split("</p>")[0].Replace("<p><b>", string.Empty, StringComparison.Ordinal).Replace("</b>", string.Empty, StringComparison.Ordinal));
        Assert.Equal(MapId, widgets[4]!["itemId"]!.ToString());

        // Each widget is in the layout, in rows: the indicator in a short row of its own, the pie, list and details three
        // to a row, the map in the next.
        JsonObject root = saved["desktopView"]!["layout"]!["rootElement"]!.AsObject();
        Assert.Equal("row", root["orientation"]!.ToString());
        string[][] rows = [.. root["elements"]!.AsArray().Select(r => r!["elements"]!.AsArray().Select(e => e!["id"]!.ToString()).ToArray())];
        string[] ids = [.. widgets.Select(w => w!["id"]!.ToString())];
        Assert.Equal([[ids[0]], [ids[1], ids[2], ids[3]], [ids[4]]], rows);
        Assert.True(root["elements"]![0]!["height"]!.GetValue<double>() < root["elements"]![1]!["height"]!.GetValue<double>());
        Assert.Equal(5, result["widgets"]!.AsArray().Count);

        // The save was the item's own update, with the dashboard as text.
        RestRequest update = portal.Asked.Single(r => r.Method == "POST");
        Assert.Equal($"/sharing/rest/content/users/ayse/items/{BoardId}/update", update.Path);
        Assert.True(update.Form!.ContainsKey("text"));

        Assert.True(JsonNode.DeepEquals(original, result["before"]!["document"]));
        Ok(await CallAsync(scope, "update_dashboard", new JsonObject { ["id"] = BoardId, ["document"] = result["before"]!["document"]!.DeepClone() }));
        Assert.True(JsonNode.DeepEquals(original, portal.Data[BoardId]));
    }

    [Fact]
    public async Task Update_dashboard_removes_a_widget_and_the_layout_closes_over_it()
    {
        (FakePortal portal, McpScope scope) = Setup();
        JsonObject added = Ok(await CallAsync(scope, "update_dashboard", new JsonObject
        {
            ["id"] = BoardId,
            ["addWidgets"] = new JsonArray(Parse("""{"type":"list"}"""), Parse("""{"type":"details"}""")),
        }));

        string first = added["widgets"]![0]!["id"]!.ToString();
        string second = added["widgets"]![1]!["id"]!.ToString();
        Assert.Contains("no data yet", added["notes"]![0]!.ToString(), StringComparison.Ordinal);

        // A third beside the first, across the root's direction: the two share a stack of their own.
        Ok(await CallAsync(scope, "update_dashboard", new JsonObject
        {
            ["id"] = BoardId,
            ["addWidgets"] = new JsonArray(Parse($$"""{"type":"list","nextTo":"{{first}}","side":"below"}""")),
        }));
        JsonArray elements = portal.Data[BoardId]["desktopView"]!["layout"]!["rootElement"]!["elements"]!.AsArray();
        JsonObject firstRow = elements[0]!.AsObject();
        Assert.Equal("stackLayoutElement", firstRow["elements"]![0]!["type"]!.ToString());
        Assert.Equal(2, firstRow["elements"]![0]!["elements"]!.AsArray().Count);

        Ok(await CallAsync(scope, "update_dashboard", new JsonObject { ["id"] = BoardId, ["removeWidgets"] = new JsonArray(first) }));
        JsonArray widgets = portal.Data[BoardId]["desktopView"]!["widgets"]!.AsArray();
        Assert.DoesNotContain(widgets, w => w!["id"]!.ToString() == first);
        Assert.Equal(2, widgets.Count);

        // The stack that was left with one widget is gone: its widget stands in the row, beside the second.
        JsonArray row = portal.Data[BoardId]["desktopView"]!["layout"]!["rootElement"]!["elements"]![0]!["elements"]!.AsArray();
        Assert.All(row, e => Assert.Equal("itemLayoutElement", e!["type"]!.ToString()));
        Assert.Contains(row, e => e!["id"]!.ToString() == second);
        Assert.Equal(1.0, row.Sum(e => e!["width"]!.GetValue<double>()), 6);
    }

    [Fact]
    public async Task Update_dashboard_adds_every_kind_and_wires_each_selector_to_what_reads_its_layer()
    {
        (FakePortal portal, McpScope scope) = Setup();
        portal.Items[ServiceItemId] = Parse($$"""{"id":"{{ServiceItemId}}","type":"Feature Service","title":"Trees","owner":"ayse","url":"{{Origin}}/rest/services/hosted/trees/FeatureServer"}""");
        portal.Data[MapId] = Parse($$"""{"operationalLayers":[{"id":"a1","url":"{{Origin}}/rest/services/hosted/trees/FeatureServer/0"},{"id":"b2","url":"{{Origin}}/rest/services/hosted/trees/FeatureServer/1"}]}""");

        JsonObject result = Ok(await CallAsync(scope, "update_dashboard", new JsonObject
        {
            ["id"] = BoardId,
            ["addWidgets"] = new JsonArray(
                Parse("""{"type":"categorySelector","layer":"hosted/trees/0"}"""),
                Parse("""{"type":"numberSelector","layer":"hosted/trees/0","field":"height"}"""),
                Parse("""{"type":"gauge","layer":"hosted/trees/0","max":40}"""),
                Parse("""{"type":"text","text":"Trees of the city.\n\nUpdated <daily>."}"""),
                Parse("""{"type":"chart","layer":"hosted/trees/0"}"""),
                Parse("""{"type":"table","layer":"hosted/trees/0"}"""),
                Parse($$"""{"type":"map","mapItemId":"{{MapId}}"}"""),
                Parse("""{"type":"legend"}"""),
                Parse("""{"type":"embed","url":"https://example.com/logo.png"}""")),
        }));

        JsonArray widgets = portal.Data[BoardId]["desktopView"]!["widgets"]!.AsArray();
        Assert.Equal(["categorySelectorWidget", "numericSelectorWidget", "gaugeWidget", "richTextWidget", "serialChartWidget", "tableWidget", "mapWidget", "legendWidget", "embeddedContentWidget"],
            widgets.Select(w => w!["type"]!.ToString()));
        JsonObject Of(string type) => widgets.Single(w => w!["type"]!.ToString() == type)!.AsObject();
        string IdOf(string type) => Of(type)["id"]!.ToString();

        // Nothing the server keeps for itself is left in what is saved.
        Assert.DoesNotContain("__filterBy", portal.Data[BoardId].ToJsonString(), StringComparison.Ordinal);

        // The category selector filters the gauge, chart and table, and the map's layer drawn from the same layer; not the other map layer.
        JsonArray targets = Of("categorySelectorWidget")["events"]![0]!["actions"]![0]!["targets"]!.AsArray();
        Assert.Equal(
            new[] { $"{IdOf("gaugeWidget")}#main", $"{IdOf("serialChartWidget")}#main", $"{IdOf("tableWidget")}#main", $"{IdOf("mapWidget")}#a1" }.Order(),
            targets.Select(x => x!["targetId"]!.ToString()).Order());
        Assert.Equal("species", Of("categorySelectorWidget")["datasets"]![0]!["groupByFields"]![0]!.ToString());

        // The number selector says which field of each target it filters, by the name the app writes.
        JsonObject numberTarget = Of("numericSelectorWidget")["events"]![0]!["actions"]![0]!["targets"]![0]!.AsObject();
        Assert.Equal("filterField", numberTarget["fieldMap"]![0]!["sourceName"]!.ToString());
        Assert.Equal("height", numberTarget["fieldMap"]![0]!["targetName"]!.ToString());

        Assert.Equal(40, Of("gaugeWidget")["datasets"]![1]!["data"]!.GetValue<double>());
        Assert.Equal("COUNT_OBJECTID", Of("gaugeWidget")["chartConfig"]!["series"]![0]!["x"]!.ToString());
        Assert.Equal("<p>Trees of the city.</p><p>Updated &lt;daily&gt;.</p>", Of("richTextWidget")["text"]!.ToString());
        Assert.Equal(["species", "height", "planted"], Of("tableWidget")["dataSettings"]!["valueFields"]!.AsArray().Select(x => x!.ToString()));
        Assert.Equal("right", Of("tableWidget")["columnSettings"]![1]!["textAlign"]!.ToString());
        Assert.Equal(IdOf("mapWidget"), Of("legendWidget")["mapWidgetId"]!.ToString());
        Assert.Equal("image", Of("embeddedContentWidget")["contentType"]!.ToString());

        // The selectors and the text share the first row (a gauge needs a tall one); the map takes two of three places in its row.
        JsonArray rows = portal.Data[BoardId]["desktopView"]!["layout"]!["rootElement"]!["elements"]!.AsArray();
        Assert.Equal(3, rows[0]!["elements"]!.AsArray().Count);
        JsonObject mapElement = rows.SelectMany(r => r!["elements"]!.AsArray()).Single(e => e!["id"]!.ToString() == IdOf("mapWidget"))!.AsObject();
        Assert.Equal(2.0 / 3, mapElement["width"]!.GetValue<double>(), 6);
        Assert.NotNull(result["notes"]);
    }
    [Theory]
    [InlineData("numberSelector", "height")]
    [InlineData("dateSelector", "planted")]
    public async Task A_selector_maps_its_field_as_filterField_as_ArcGIS_Dashboards_writes_it(string kind, string field)
    {
        // The date selector's `value` filtered nothing in ArcGIS Dashboards 5.0.0, which wrote `filterField` for it
        // (2026-12-26); the number selector's `filterField` was observed at 4.33.0.
        (FakePortal portal, McpScope scope) = Setup();

        Ok(await CallAsync(scope, "update_dashboard", new JsonObject
        {
            ["id"] = BoardId,
            ["addWidgets"] = new JsonArray(
                Parse($$"""{"type":"{{kind}}","layer":"hosted/trees/0","field":"{{field}}"}"""),
                Parse("""{"type":"indicator","layer":"hosted/trees/0"}""")),
        }));

        JsonObject selector = portal.Data[BoardId]["desktopView"]!["widgets"]!.AsArray()
            .Single(w => w!["type"]!.ToString() is "numericSelectorWidget" or "dateSelectorWidget")!.AsObject();
        JsonObject map = selector["events"]![0]!["actions"]![0]!["targets"]![0]!["fieldMap"]![0]!.AsObject();
        Assert.Equal("filterField", map["sourceName"]!.ToString());
        Assert.Equal(field, map["targetName"]!.ToString());
    }


    [Theory]
    [InlineData("avg", 30)]
    [InlineData("max", 30)]
    [InlineData("sum", 12)]
    public async Task A_gauge_without_a_max_ends_where_its_statistic_can_reach(string statistic, double end)
    {
        // An average's own total is a full arc before any filter and past the end after one (dev, 2026-12-26: an
        // average capacity drawn as 100.5 of 100.5); it ends at the field's greatest value. A sum ends at its total.
        (FakePortal portal, McpScope scope) = Setup();
        portal.GroupAnswer = $$$"""{"features":[{"attributes":{"high":30,"{{{statistic.ToUpperInvariant()}}}_HEIGHT":12}}]}""";

        Ok(await CallAsync(scope, "update_dashboard", new JsonObject
        {
            ["id"] = BoardId,
            ["addWidgets"] = new JsonArray(Parse($$"""{"type":"gauge","layer":"hosted/trees/0","statistic":"{{statistic}}","field":"height"}""")),
        }));

        JsonObject gauge = portal.Data[BoardId]["desktopView"]!["widgets"]!.AsArray().Single(w => w!["type"]!.ToString() == "gaugeWidget")!.AsObject();
        Assert.Equal(end, gauge["datasets"]![1]!["data"]!.GetValue<double>());
    }

    [Fact]
    public async Task A_chart_grouped_by_a_mostly_empty_field_says_so()
    {
        (FakePortal portal, McpScope scope) = Setup();
        portal.GroupAnswer = """{"features":[{"attributes":{"species":null,"n":90}},{"attributes":{"species":"Oak","n":6}},{"attributes":{"species":"Elm","n":4}}]}""";

        JsonObject named = Ok(await CallAsync(scope, "update_dashboard", new JsonObject
        {
            ["id"] = BoardId,
            ["addWidgets"] = new JsonArray(Parse("""{"type":"chart","layer":"hosted/trees/0","groupBy":"species"}""")),
        }));
        Assert.Contains(named["notes"]!.AsArray(), n => n!.ToString().Contains("empty in 90", StringComparison.Ordinal));

        // Not named, a mostly empty field is chosen only because nothing better repeats, and the answer says so:
        // a field whose every value differs - an id - would draw one bar per feature.
        JsonObject chosen = Ok(await CallAsync(scope, "update_dashboard", new JsonObject
        {
            ["id"] = BoardId,
            ["addWidgets"] = new JsonArray(Parse("""{"type":"chart","layer":"hosted/trees/0"}""")),
        }));
        Assert.Contains(chosen["notes"]!.AsArray(), n => n!.ToString().Contains("groups by 'species', which is empty in 90", StringComparison.Ordinal));
    }

    [Fact]
    public async Task Update_dashboard_refuses_what_is_not_a_dashboard_or_not_possible()
    {
        (FakePortal portal, McpScope scope) = Setup();

        JsonObject[] wrong =
        [
            new() { ["id"] = MapId, ["removeWidgets"] = new JsonArray("x") },
            new() { ["id"] = BoardId },
            new() { ["id"] = BoardId, ["removeWidgets"] = new JsonArray("nope") },
            new() { ["id"] = BoardId, ["addWidgets"] = new JsonArray(Parse("""{"type":"sparkline"}""")) },
            new() { ["id"] = BoardId, ["addWidgets"] = new JsonArray(Parse("""{"type":"text"}""")) },
            new() { ["id"] = BoardId, ["addWidgets"] = new JsonArray(Parse("""{"type":"embed","url":"http://example.com/a.png"}""")) },
            new() { ["id"] = BoardId, ["addWidgets"] = new JsonArray(Parse("""{"type":"numberSelector","layer":"hosted/trees/0","field":"species"}""")) },
            new() { ["id"] = BoardId, ["addWidgets"] = new JsonArray(Parse("""{"type":"dateSelector","layer":"hosted/trees/0"}""")) },
            new() { ["id"] = BoardId, ["addWidgets"] = new JsonArray(Parse("""{"type":"table","layer":"hosted/trees/0","fields":["nope"]}""")) },
            new() { ["id"] = BoardId, ["addWidgets"] = new JsonArray(Parse("""{"type":"map"}""")) },
            new() { ["id"] = BoardId, ["addWidgets"] = new JsonArray(Parse($$"""{"type":"map","mapItemId":"{{FormId}}"}""")) },
            new() { ["id"] = BoardId, ["addWidgets"] = new JsonArray(Parse("""{"type":"indicator","layer":"hosted/trees"}""")) },
            new() { ["id"] = BoardId, ["addWidgets"] = new JsonArray(Parse("""{"type":"indicator","layer":"hosted/trees/0","statistic":"sum"}""")) },
            new() { ["id"] = BoardId, ["addWidgets"] = new JsonArray(Parse("""{"type":"chart","layer":"hosted/trees/0","groupBy":"nope"}""")) },
            new() { ["id"] = BoardId, ["document"] = Parse("""{}"""), ["removeWidgets"] = new JsonArray("x") },
        ];

        foreach (JsonObject arguments in wrong)
        {
            Assert.True(IsError(await CallAsync(scope, "update_dashboard", arguments)), arguments.ToJsonString());
        }

        Assert.DoesNotContain(portal.Asked, r => r.Method == "POST");
    }
}
