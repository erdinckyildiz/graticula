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
/// ADR-344 §5.2: a toolbox tagged <c>mcp</c> lists its tasks as tools, read as the caller from <c>/content/toolboxes</c>,
/// against a fake REST surface. That the server answers them as REST does is the conformance suite's.
/// </summary>
public sealed class McpToolboxToolsTests
{
    private static readonly McpServer Server = new(McpCatalog.Tools, "test", McpCatalog.ToolboxToolsAsync);

    private static readonly McpCaller Member =
        new(false, false, "ayse", Authorization.Resolve(UserTypes.Unrestricted, [Roles.User]));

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

    private const string Toolboxes = """
        {"toolboxes":[
          {"name":"Survey-Tools","title":"Survey tools","owner":"ayse","created":"2026-12-01T00:00:00Z","tags":["MCP","field"],
           "tools":[{"name":"CountTrees","label":"Count trees","description":"Counts the trees in an area.","parameters":[
             {"name":"area_name","displayName":"Area","dataType":"GPString","direction":"Input","required":true,"choiceList":["north","south"]},
             {"name":"min_height","displayName":"Smallest height","dataType":"GPDouble","direction":"Input","required":false,"defaultValue":2.5},
             {"name":"layer","displayName":"Layer","dataType":"GPFeatureRecordSetLayer","direction":"Input","required":false},
             {"name":"count","displayName":"Count","dataType":"GPLong","direction":"Output","required":false}]}]},
          {"name":"untagged","title":"Untagged","owner":"ayse","created":"2026-12-02T00:00:00Z","tags":["field"],
           "tools":[{"name":"Hidden","parameters":[]}]}
        ]}
        """;

    private static (McpScope Scope, FakeRest Fake, List<McpCallRecord> Records) Scope(
        McpCaller caller, McpTiers tiers, Func<RestRequest, RestAnswer>? answer = null)
    {
        FakeRest rest = new(answer ?? (r => r.Path == "/content/toolboxes" ? Json(Toolboxes) : Json("{}")));
        List<McpCallRecord> records = [];
        return (new McpScope(caller, tiers, rest, (r, _) => { records.Add(r); return Task.CompletedTask; }), rest, records);
    }

    private static async Task<JsonArray> ListAsync(McpScope scope)
    {
        JsonObject? response = await Server.HandleAsync(
            JsonNode.Parse("""{"jsonrpc":"2.0","id":1,"method":"tools/list"}"""), scope, CancellationToken.None);
        return response!["result"]!["tools"]!.AsArray();
    }

    [Fact]
    public async Task A_tagged_toolboxs_task_is_listed_under_its_own_name_with_its_parameters_as_a_schema()
    {
        JsonArray tools = await ListAsync(Scope(Member, McpTiers.Read | McpTiers.Edit).Scope);
        JsonObject tool = tools.OfType<JsonObject>().Single(t => t["name"]!.GetValue<string>() == "survey_tools__counttrees");

        Assert.DoesNotContain(tools, t => t!["name"]!.GetValue<string>().StartsWith("untagged", StringComparison.Ordinal));
        Assert.Equal("Count trees (Survey tools)", tool["title"]!.GetValue<string>());
        Assert.StartsWith("Counts the trees in an area.", tool["description"]!.GetValue<string>(), StringComparison.Ordinal);
        Assert.False(tool["annotations"]!["readOnlyHint"]!.GetValue<bool>());

        JsonObject properties = tool["inputSchema"]!["properties"]!.AsObject();
        Assert.Equal(["area_name", "min_height", "layer"], properties.Select(p => p.Key));
        Assert.Equal("string", properties["area_name"]!["type"]!.GetValue<string>());
        Assert.Equal(["north", "south"], properties["area_name"]!["enum"]!.AsArray().Select(c => c!.GetValue<string>()));
        Assert.Equal("number", properties["min_height"]!["type"]!.GetValue<string>());
        Assert.Equal(2.5, properties["min_height"]!["default"]!.GetValue<double>());
        Assert.Null(properties["layer"]!["type"]);
        Assert.Equal(["area_name"], tool["inputSchema"]!["required"]!.AsArray().Select(r => r!.GetValue<string>()));
    }

    [Fact]
    public async Task Without_the_edit_tier_or_signed_in_no_toolbox_is_read_and_none_is_listed()
    {
        (McpScope reading, FakeRest readFake, _) = Scope(Member, McpTiers.Read);
        Assert.DoesNotContain(await ListAsync(reading), t => t!["name"]!.GetValue<string>().Contains("__", StringComparison.Ordinal));
        Assert.DoesNotContain(readFake.Asked, r => r.Path == "/content/toolboxes");

        (McpScope anonymous, FakeRest anonymousFake, _) = Scope(McpCaller.Nobody, McpTiers.Read | McpTiers.Edit);
        Assert.DoesNotContain(await ListAsync(anonymous), t => t!["name"]!.GetValue<string>().Contains("__", StringComparison.Ordinal));
        Assert.DoesNotContain(anonymousFake.Asked, r => r.Path == "/content/toolboxes");
    }

    [Fact]
    public async Task Calling_one_submits_the_task_with_its_arguments_as_the_tasks_parameters_and_is_audited()
    {
        (McpScope scope, FakeRest fake, List<McpCallRecord> records) = Scope(Member, McpTiers.Read | McpTiers.Edit, r => r.Path switch
        {
            "/content/toolboxes" => Json(Toolboxes),
            "/rest/services/Tools/Survey-Tools/GPServer/CountTrees" => Json("""{"name":"CountTrees","executionType":"esriExecutionTypeAsynchronous"}"""),
            "/rest/services/Tools/Survey-Tools/GPServer/CountTrees/submitJob" => Json("""{"jobId":"j1","jobStatus":"esriJobSubmitted"}"""),
            _ => Json("""{"error":{"code":404,"message":"no"}}""", 404),
        });

        JsonObject? response = await Server.HandleAsync(JsonNode.Parse("""
            {"jsonrpc":"2.0","id":2,"method":"tools/call","params":{"name":"survey_tools__counttrees",
             "arguments":{"area_name":"north","min_height":3}}}
            """), scope, CancellationToken.None);

        Assert.False(response!["result"]!["isError"]!.GetValue<bool>());
        RestRequest submitted = Assert.Single(fake.Asked, r => r.Path.EndsWith("/submitJob", StringComparison.Ordinal));
        Assert.Equal("POST", submitted.Method);
        Assert.Equal("north", submitted.Form!["area_name"]);
        Assert.Equal("3", submitted.Form["min_height"]);

        McpCallRecord record = Assert.Single(records);
        Assert.Equal("survey_tools__counttrees", record.Tool);
        Assert.Equal(McpTiers.Edit, record.Tier);
    }

    [Fact]
    public async Task A_tool_the_caller_can_no_longer_see_is_unknown()
    {
        (McpScope scope, _, _) = Scope(Member, McpTiers.Read | McpTiers.Edit, r => r.Path == "/content/toolboxes" ? Json("""{"toolboxes":[]}""") : Json("{}"));

        JsonObject? response = await Server.HandleAsync(JsonNode.Parse("""
            {"jsonrpc":"2.0","id":3,"method":"tools/call","params":{"name":"survey_tools__counttrees","arguments":{}}}
            """), scope, CancellationToken.None);

        Assert.Equal(-32602, response!["error"]!["code"]!.GetValue<int>());
        Assert.Contains("no tool 'survey_tools__counttrees'", response["error"]!["message"]!.GetValue<string>(), StringComparison.Ordinal);
    }

    [Fact]
    public async Task At_most_fifty_are_listed_and_a_name_is_the_toolbox_and_the_task_made_safe()
    {
        JsonArray many = [];

        for (int i = 0; i < 60; i++)
        {
            many.Add(new JsonObject { ["name"] = $"Task{i}", ["parameters"] = new JsonArray() });
        }

        string body = new JsonObject
        {
            ["toolboxes"] = new JsonArray(new JsonObject
            {
                ["name"] = "big", ["title"] = "Big", ["created"] = "2026-12-01T00:00:00Z", ["tags"] = new JsonArray("mcp"), ["tools"] = many,
            }),
        }.ToJsonString();

        JsonArray tools = await ListAsync(Scope(Member, McpTiers.Read | McpTiers.Edit, r => Json(body)).Scope);

        Assert.Equal(McpCatalog.MostToolboxTools, tools.Count(t => t!["name"]!.GetValue<string>().StartsWith("big__", StringComparison.Ordinal)));
        Assert.Equal("a_b__c_d", McpCatalog.ToolNameOf("A-b", "C.d"));
    }
}
