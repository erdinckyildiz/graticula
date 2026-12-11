using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using System.Text.Json.Nodes;
using System.Threading;
using System.Threading.Tasks;
using Graticula.Host.Mcp;
using Graticula.Platform.Admin;
using Graticula.Platform.Identity;
using Xunit;

namespace Graticula.Host.Tests;

/// <summary>
/// The tools that draw, place, route and analyse — ADR-344 §5.1 — against a fake REST surface that records what they ask.
/// That the requests are answered as REST answers them is the conformance suite's (<c>McpGisToolsThroughTheServerTests</c>).
/// </summary>
public sealed class McpGisToolsTests
{
    private static readonly McpServer Server = new(McpCatalog.Tools, "test");

    private static readonly McpCaller Administrator =
        new(false, false, "boss", Authorization.Resolve(UserTypes.Unrestricted, [Roles.Administrator]));

    private static readonly string[] Seven =
        ["export_map", "find_address", "reverse_geocode", "solve_route", "describe_gp_task", "run_gp_task", "gp_job_status"];

    private sealed class FakeRest(Func<RestRequest, RestAnswer> answer) : IRestDispatcher
    {
        public List<RestRequest> Asked { get; } = [];

        public Task<RestAnswer> SendAsync(RestRequest request, CancellationToken cancellationToken)
        {
            Asked.Add(request);
            return Task.FromResult(answer(request));
        }
    }

    private static RestAnswer Json(string json, int status = 200) => new(status, "application/json", Encoding.UTF8.GetBytes(json));

    private static (McpScope Scope, FakeRest Fake, List<McpCallRecord> Records) Scope(
        McpCaller caller, McpTiers tiers, Func<RestRequest, RestAnswer>? answer = null)
    {
        FakeRest rest = new(answer ?? (_ => Json("{}")));
        List<McpCallRecord> records = [];
        return (new McpScope(caller, tiers, rest, (r, _) => { records.Add(r); return Task.CompletedTask; }), rest, records);
    }

    private static async Task<JsonObject> CallAsync(McpScope scope, string tool, JsonObject? arguments = null)
    {
        JsonObject request = new()
        {
            ["jsonrpc"] = "2.0",
            ["id"] = 1,
            ["method"] = "tools/call",
            ["params"] = new JsonObject { ["name"] = tool, ["arguments"] = arguments ?? [] },
        };

        return (await Server.HandleAsync(request, scope, CancellationToken.None))!;
    }

    private static JsonNode Answer(JsonObject response) =>
        JsonNode.Parse(response["result"]!["content"]![1]!["text"]!.GetValue<string>())!;

    private static bool IsError(JsonObject response) => response["result"]!["isError"]!.GetValue<bool>();

    private static async Task<string[]> ListedAsync(McpCaller caller, McpTiers tiers)
    {
        JsonObject? response = await Server.HandleAsync(
            JsonNode.Parse("""{"jsonrpc":"2.0","id":1,"method":"tools/list"}"""), Scope(caller, tiers).Scope, CancellationToken.None);
        return [.. response!["result"]!["tools"]!.AsArray().Select(t => t!["name"]!.GetValue<string>())];
    }

    [Fact]
    public async Task The_seven_tools_are_listed_and_only_running_a_task_is_in_the_edit_tier()
    {
        string[] reads = await ListedAsync(Administrator, McpTiers.Read);

        foreach (string name in Seven.Where(n => n != "run_gp_task"))
        {
            Assert.Contains(name, reads);
        }

        Assert.DoesNotContain("run_gp_task", reads);
        Assert.Contains("run_gp_task", await ListedAsync(Administrator, McpTiers.Read | McpTiers.Edit));
        Assert.DoesNotContain("run_gp_task", await ListedAsync(McpCaller.Nobody, McpTiers.Read | McpTiers.Edit | McpTiers.Admin));

        McpTool run = McpCatalog.Tools.Single(t => t.Name == "run_gp_task");
        Assert.Equal(McpTiers.Edit, run.Tier);
        JsonObject annotations = run.Describe()["annotations"]!.AsObject();
        Assert.False(annotations["readOnlyHint"]!.GetValue<bool>());
        Assert.False(annotations["destructiveHint"]!.GetValue<bool>());
        Assert.False(annotations["idempotentHint"]!.GetValue<bool>());

        // With the edit tier off the tool is unknown, as the switch says.
        JsonObject refused = await CallAsync(Scope(Administrator, McpTiers.Read).Scope, "run_gp_task",
            new JsonObject { ["service"] = "Tools/x", ["task"] = "T" });
        Assert.Equal(-32602, refused["error"]!["code"]!.GetValue<int>());
    }

    [Fact]
    public async Task A_map_comes_back_as_image_content_after_the_label_and_the_text()
    {
        byte[] png = [0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A, 1, 2, 3, 4];
        (McpScope scope, FakeRest rest, List<McpCallRecord> records) = Scope(McpCaller.Nobody, McpTiers.Read,
            _ => new RestAnswer(200, "image/png", png));

        JsonObject response = await CallAsync(scope, "export_map", new JsonObject
        {
            ["service"] = "hosted/roads",
            ["bbox"] = "32.8,39.9,32.9,40.0",
            ["layers"] = "0,2",
            ["width"] = 5000,
        });

        Assert.False(IsError(response));
        JsonArray content = response["result"]!["content"]!.AsArray();
        Assert.Equal(3, content.Count);
        Assert.Equal(McpServer.DataLabel, content[0]!["text"]!.GetValue<string>());
        Assert.Equal("text", content[1]!["type"]!.GetValue<string>());
        Assert.Equal("image", content[2]!["type"]!.GetValue<string>());
        Assert.Equal("image/png", content[2]!["mimeType"]!.GetValue<string>());
        Assert.Equal(png, Convert.FromBase64String(content[2]!["data"]!.GetValue<string>()));

        JsonNode text = Answer(response);
        Assert.Equal(McpCatalog.MostImageSide, text["width"]!.GetValue<int>());
        Assert.Equal(McpCatalog.DefaultImageHeight, text["height"]!.GetValue<int>());
        Assert.True(text["scale"]!.GetValue<double>() > 0);
        Assert.Equal(32.8, text["extent"]!["xmin"]!.GetValue<double>());

        RestRequest asked = Assert.Single(rest.Asked);
        Assert.Equal("/rest/services/hosted/roads/MapServer/export", asked.Path);
        Assert.Equal("image", asked.Query!["f"]);
        Assert.Equal("png", asked.Query["format"]);
        Assert.Equal("4326", asked.Query["bboxSR"]);
        Assert.Equal("2048,600", asked.Query["size"]);
        Assert.Equal("show:0,2", asked.Query["layers"]);
        Assert.Equal("32.8,39.9,32.9,40", asked.Query["bbox"]);
        Assert.Empty(records);
    }

    [Theory]
    [InlineData("1,2,3")]
    [InlineData("a,b,c,d")]
    [InlineData("5,5,1,1")]
    public async Task A_bbox_that_is_not_an_extent_is_refused_before_rest(string bbox)
    {
        (McpScope scope, FakeRest rest, _) = Scope(McpCaller.Nobody, McpTiers.Read);

        JsonObject response = await CallAsync(scope, "export_map", new JsonObject { ["service"] = "hosted/roads", ["bbox"] = bbox });

        Assert.True(IsError(response));
        Assert.Empty(rest.Asked);
    }

    [Fact]
    public async Task An_answer_that_is_not_a_png_is_not_sent_as_one()
    {
        (McpScope scope, _, _) = Scope(McpCaller.Nobody, McpTiers.Read, _ => new RestAnswer(200, "text/html", Encoding.UTF8.GetBytes("<html>no</html>")));

        JsonObject response = await CallAsync(scope, "export_map", new JsonObject { ["service"] = "a/b", ["bbox"] = "0,0,1,1" });

        Assert.True(IsError(response));
        Assert.Equal(2, response["result"]!["content"]!.AsArray().Count);
    }

    [Fact]
    public async Task An_address_is_searched_on_the_organisations_geocoder_or_on_a_named_locator()
    {
        (McpScope scope, FakeRest rest, _) = Scope(McpCaller.Nobody, McpTiers.Read, _ => Json(
            """{"spatialReference":{"wkid":4326},"candidates":[{"address":"12 Lale Sokak","location":{"x":32.85,"y":39.91},"score":97.5,"attributes":{"Addr_type":"PointAddress","Secret_field":"x","AddNum":"12"}}]}"""));

        JsonObject response = await CallAsync(scope, "find_address", new JsonObject
        {
            ["singleLine"] = "lale sk 12",
            ["maxLocations"] = 500,
            ["location"] = JsonNode.Parse("""{"x":32.8,"y":39.9}"""),
            ["distance"] = 2000,
        });

        Assert.False(IsError(response));
        JsonNode candidate = Answer(response)["candidates"]![0]!;
        Assert.Equal(97.5, candidate["score"]!.GetValue<double>());
        Assert.Equal("12", candidate["attributes"]!["AddNum"]!.GetValue<string>());
        Assert.Null(candidate["attributes"]!["Secret_field"]);

        RestRequest asked = rest.Asked[0];
        Assert.Equal("/rest/services/Utilities/Geocode/GeocodeServer/findAddressCandidates", asked.Path);
        Assert.Equal("50", asked.Query!["maxLocations"]);
        Assert.Equal("lale sk 12", asked.Query["SingleLine"]);
        Assert.Equal("2000", asked.Query["distance"]);

        await CallAsync(scope, "find_address", new JsonObject { ["singleLine"] = "x", ["locator"] = "0123456789abcdef0123456789abcdef" });
        Assert.Equal("/rest/services/locators/0123456789abcdef0123456789abcdef/GeocodeServer/findAddressCandidates", rest.Asked[1].Path);

        JsonObject bad = await CallAsync(scope, "find_address", new JsonObject { ["singleLine"] = "x", ["locator"] = "../admin" });
        Assert.True(IsError(bad));
        Assert.Equal(2, rest.Asked.Count);
    }

    [Fact]
    public async Task No_default_geocoder_is_said_in_a_sentence_and_a_point_is_reversed()
    {
        (McpScope none, _, _) = Scope(McpCaller.Nobody, McpTiers.Read, _ => new RestAnswer(404, null, []));
        JsonObject missing = await CallAsync(none, "find_address", new JsonObject { ["singleLine"] = "x" });
        Assert.True(IsError(missing));
        Assert.Contains("no default geocoder", Answer(missing)["error"]!["message"]!.GetValue<string>(), StringComparison.Ordinal);

        (McpScope scope, FakeRest rest, _) = Scope(McpCaller.Nobody, McpTiers.Read,
            _ => Json("""{"address":{"Match_addr":"5 Lale Sokak"},"location":{"x":32.85,"y":39.91}}"""));
        JsonObject response = await CallAsync(scope, "reverse_geocode", new JsonObject
        {
            ["location"] = JsonNode.Parse("""{"x":32.85,"y":39.91}"""),
            ["distance"] = 100,
        });

        Assert.Equal("5 Lale Sokak", Answer(response)["address"]!["Match_addr"]!.GetValue<string>());
        Assert.Equal("/rest/services/Utilities/Geocode/GeocodeServer/reverseGeocode", rest.Asked[0].Path);
        Assert.Contains("\"x\":32.85", rest.Asked[0].Query!["location"], StringComparison.Ordinal);
    }

    [Fact]
    public async Task A_route_uses_the_first_network_service_the_caller_can_see_and_leaves_the_line_out_unless_asked()
    {
        (McpScope scope, FakeRest rest, _) = Scope(McpCaller.Nobody, McpTiers.Read, r => r.Path == "/rest/services/Network"
            ? Json("""{"services":[{"name":"Network/zz_grid","type":"NAServer"},{"name":"Network/other","type":"NAServer"}]}""")
            : Json("""{"routes":{"spatialReference":{"wkid":4326},"features":[{"attributes":{"Name":"A - B","Total_Kilometers":1.5,"Total_Minutes":3.1,"Shape_Length":9},"geometry":{"paths":[]}}]},"directions":[{"summary":{"totalLength":1.5,"totalTime":3.1},"features":[{"attributes":{"text":"Start at A","length":0,"time":0}},{"attributes":{"text":"Finish at B","length":1.5,"time":3.1}}]}],"messages":[]}"""));

        JsonObject response = await CallAsync(scope, "solve_route", new JsonObject
        {
            ["stops"] = JsonNode.Parse("[[32.85,39.92],{\"x\":32.852,\"y\":39.922}]"),
        });

        Assert.False(IsError(response));
        RestRequest solve = rest.Asked[^1];
        Assert.Equal("POST", solve.Method);
        Assert.Equal("/rest/services/Network/zz_grid/NAServer/Route/solve", solve.Path);
        Assert.Equal("32.85,39.92;32.852,39.922", solve.Form!["stops"]);
        Assert.Equal("esriNAOutputLineNone", solve.Form["outputLines"]);
        Assert.Equal("true", solve.Form["returnDirections"]);

        JsonNode answer = Answer(response);
        Assert.Equal(1.5, answer["route"]!["Total_Kilometers"]!.GetValue<double>());
        Assert.Null(answer["route"]!["Shape_Length"]);
        Assert.Null(answer["geometry"]);
        Assert.Equal("Finish at B", answer["directions"]!["steps"]![1]!["text"]!.GetValue<string>());

        JsonObject drawn = await CallAsync(scope, "solve_route", new JsonObject
        {
            ["stops"] = JsonNode.Parse("[[1,2],[3,4]]"),
            ["service"] = "other",
            ["returnGeometry"] = true,
            ["returnDirections"] = false,
        });

        Assert.Equal("/rest/services/Network/other/NAServer/Route/solve", rest.Asked[^1].Path);
        Assert.Equal("esriNAOutputLineTrueShape", rest.Asked[^1].Form!["outputLines"]);
        Assert.NotNull(Answer(drawn)["geometry"]);
        Assert.Null(Answer(drawn)["directions"]);

        JsonObject one = await CallAsync(scope, "solve_route", new JsonObject { ["stops"] = JsonNode.Parse("[[1,2]]") });
        Assert.True(IsError(one));
    }

    [Fact]
    public async Task A_task_is_described_and_a_service_lists_its_tasks()
    {
        (McpScope scope, FakeRest rest, _) = Scope(McpCaller.Nobody, McpTiers.Read, r => r.Path.EndsWith("CreateBuffers", StringComparison.Ordinal)
            ? Json("""{"name":"CreateBuffers","executionType":"esriExecutionTypeAsynchronous","parameters":[{"name":"inputLayer","dataType":"GPFeatureRecordSetLayer","direction":"esriGPParameterDirectionInput","parameterType":"esriGPParameterTypeRequired","internal":1}]}""")
            : Json("""{"serviceDescription":"x","executionType":"esriExecutionTypeAsynchronous","tasks":["CreateBuffers"],"currentVersion":11}"""));

        JsonNode listed = Answer(await CallAsync(scope, "describe_gp_task", new JsonObject { ["service"] = "System/SpatialAnalysisTools" }));
        Assert.Equal("CreateBuffers", listed["tasks"]![0]!.GetValue<string>());
        Assert.Null(listed["currentVersion"]);
        Assert.Equal("/rest/services/System/SpatialAnalysisTools/GPServer", rest.Asked[0].Path);

        JsonNode described = Answer(await CallAsync(scope, "describe_gp_task",
            new JsonObject { ["service"] = "System/SpatialAnalysisTools", ["task"] = "CreateBuffers" }));
        Assert.Equal("inputLayer", described["parameters"]![0]!["name"]!.GetValue<string>());
        Assert.Null(described["parameters"]![0]!["internal"]);

        JsonObject bare = await CallAsync(scope, "describe_gp_task", new JsonObject { ["service"] = "Analysis" });
        Assert.True(IsError(bare));
    }

    [Fact]
    public async Task A_synchronous_task_is_executed_an_asynchronous_one_is_submitted_and_the_run_is_audited()
    {
        string execution = "esriExecutionTypeSynchronous";
        (McpScope scope, FakeRest rest, List<McpCallRecord> records) = Scope(Administrator, McpTiers.Read | McpTiers.Edit, r =>
            r.Method == "GET" ? Json($$"""{"executionType":"{{execution}}"}""")
            : r.Path.EndsWith("/execute", StringComparison.Ordinal) ? Json("""{"results":[{"paramName":"out","dataType":"GPString","value":"ok"}],"messages":[{"type":"esriJobMessageTypeInformative","description":"done"}]}""")
            : Json("""{"jobId":"j0123","jobStatus":"esriJobSubmitted"}"""));

        JsonObject ran = await CallAsync(scope, "run_gp_task", new JsonObject
        {
            ["service"] = "Tools/probe",
            ["task"] = "Count",
            ["parameters"] = JsonNode.Parse("""{"in_features":{"url":"/rest/services/hosted/a/FeatureServer/0"},"metres":50,"label":"x"}"""),
        });

        Assert.False(IsError(ran));
        Assert.Equal("ok", Answer(ran)["results"]![0]!["value"]!.GetValue<string>());
        RestRequest executed = rest.Asked[^1];
        Assert.Equal("POST", executed.Method);
        Assert.Equal("/rest/services/Tools/probe/GPServer/Count/execute", executed.Path);
        Assert.Equal("50", executed.Form!["metres"]);
        Assert.Equal("x", executed.Form["label"]);
        Assert.Contains("\"url\"", executed.Form["in_features"], StringComparison.Ordinal);
        Assert.Equal("json", executed.Form["f"]);

        execution = "esriExecutionTypeAsynchronous";
        JsonObject submitted = await CallAsync(scope, "run_gp_task", new JsonObject { ["service"] = "Tools/probe", ["task"] = "Count" });
        Assert.Equal("/rest/services/Tools/probe/GPServer/Count/submitJob", rest.Asked[^1].Path);
        Assert.Equal("j0123", Answer(submitted)["jobId"]!.GetValue<string>());

        Assert.Equal(2, records.Count);
        Assert.All(records, r => Assert.Equal(McpTiers.Edit, r.Tier));
        Assert.Equal("Tools/probe/Count", records[0].Resource);

        JsonObject reserved = await CallAsync(scope, "run_gp_task", new JsonObject
        {
            ["service"] = "Tools/probe",
            ["task"] = "Count",
            ["parameters"] = JsonNode.Parse("""{"f":"html"}"""),
        });
        Assert.True(IsError(reserved));
    }

    [Fact]
    public async Task A_finished_job_answers_its_results_and_a_huge_one_is_replaced_by_a_preview()
    {
        string huge = new('x', McpCatalog.MostValueCharacters + 10);
        (McpScope scope, FakeRest rest, _) = Scope(McpCaller.Nobody, McpTiers.Read, r =>
            r.Path.EndsWith("/results/count", StringComparison.Ordinal) ? Json("""{"paramName":"count","dataType":"GPLong","value":7}""")
            : r.Path.EndsWith("/results/big", StringComparison.Ordinal) ? Json($$"""{"paramName":"big","dataType":"GPString","value":"{{huge}}"}""")
            : Json("""{"jobId":"j1","jobStatus":"esriJobSucceeded","messages":[],"results":{"count":{"paramUrl":"results/count"},"big":{"paramUrl":"results/big"}}}"""));

        JsonNode answer = Answer(await CallAsync(scope, "gp_job_status",
            new JsonObject { ["service"] = "Tools/probe", ["task"] = "Count", ["jobId"] = "j1" }));

        Assert.Equal("esriJobSucceeded", answer["jobStatus"]!.GetValue<string>());
        Assert.Equal(7, answer["results"]!["count"]!["value"]!.GetValue<int>());
        Assert.True(answer["results"]!["big"]!["value"]!["truncated"]!.GetValue<bool>());
        Assert.Equal("/rest/services/Tools/probe/GPServer/Count/jobs/j1/results/count", rest.Asked[1].Path);

        // Not finished: the status only, with no result fetched.
        (McpScope running, FakeRest runRest, _) = Scope(McpCaller.Nobody, McpTiers.Read,
            _ => Json("""{"jobId":"j2","jobStatus":"esriJobExecuting","messages":[]}"""));
        JsonNode pending = Answer(await CallAsync(running, "gp_job_status",
            new JsonObject { ["service"] = "Tools/probe", ["task"] = "Count", ["jobId"] = "j2" }));
        Assert.Null(pending["results"]);
        Assert.Single(runRest.Asked);

        JsonObject wrong = await CallAsync(running, "gp_job_status",
            new JsonObject { ["service"] = "Tools/probe", ["task"] = "Count", ["jobId"] = "../x" });
        Assert.True(IsError(wrong));
    }
}
