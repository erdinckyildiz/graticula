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
/// ADR-344 §5.3: a catalog narrows what <c>/mcp</c> offers to the names it carries and never widens it, and its address is
/// a resource a token may be asked for. Against a fake REST surface; the conformance suite drives the endpoint.
/// </summary>
public sealed class McpCatalogScopeTests
{
    private static readonly McpServer Server = new(McpCatalog.Tools, "test", McpCatalog.ToolboxToolsAsync);

    private static readonly McpCaller Member =
        new(false, false, "ayse", Authorization.Resolve(UserTypes.Unrestricted, [Roles.User]));

    private sealed class FakeRest : IRestDispatcher
    {
        public List<RestRequest> Asked { get; } = [];

        public Task<RestAnswer> SendAsync(RestRequest request, CancellationToken cancellationToken)
        {
            Asked.Add(request);
            return Task.FromResult(new RestAnswer(200, "application/json", Encoding.UTF8.GetBytes(
                request.Path == "/content/toolboxes"
                    ? """{"toolboxes":[{"name":"tb","title":"Tb","created":"2026-12-01T00:00:00Z","tags":["mcp"],"tools":[{"name":"Go","parameters":[]}]}]}"""
                    : "{}")));
        }
    }

    private static McpScope Scope(McpTiers tiers, params string[] carried) =>
        new(Member, tiers, new FakeRest(), (_, _) => Task.CompletedTask, carried.Length == 0 ? null : new HashSet<string>(carried, StringComparer.Ordinal));

    private static async Task<string[]> ListedAsync(McpScope scope)
    {
        JsonObject? response = await Server.HandleAsync(
            JsonNode.Parse("""{"jsonrpc":"2.0","id":1,"method":"tools/list"}"""), scope, CancellationToken.None);
        return [.. response!["result"]!["tools"]!.AsArray().Select(t => t!["name"]!.GetValue<string>())];
    }

    [Fact]
    public async Task A_catalog_lists_only_its_tools_and_only_those_its_tiers_offer()
    {
        string[] listed = await ListedAsync(Scope(McpTiers.Read, "query_features", "list_groups", "apply_edits", "no_such_tool"));

        // apply_edits is an edit tool and the edit tier is off: a catalog never offers more than /mcp would. The three every
        // catalog includes are there too (ADR-344 §5.8 (o)).
        Assert.Equal(["describe_service", "get_item", "list_groups", "query_features", "search_items"], listed.Order(StringComparer.Ordinal));
    }

    [Fact]
    public async Task A_catalog_carries_a_toolbox_tool_by_its_name_and_reads_no_toolbox_when_it_carries_none()
    {
        // A toolbox's tool is a task: it brings the two task tools with it, as a web tool does in ArcGIS's.
        McpScope withToolbox = Scope(McpTiers.Read | McpTiers.Edit, "tb__go", "search_items");
        Assert.Equal(
            ["describe_gp_task", "describe_service", "get_item", "gp_job_status", "search_items", "tb__go"],
            (await ListedAsync(withToolbox)).Order(StringComparer.Ordinal));

        McpScope without = Scope(McpTiers.Read | McpTiers.Edit, "search_items");
        Assert.Equal(["describe_service", "get_item", "search_items"], (await ListedAsync(without)).Order(StringComparer.Ordinal));
        Assert.DoesNotContain(((FakeRest)without.Rest).Asked, r => r.Path == "/content/toolboxes");
    }

    [Fact]
    public async Task A_tool_the_catalog_does_not_carry_is_unknown_there()
    {
        JsonObject? response = await Server.HandleAsync(JsonNode.Parse("""
            {"jsonrpc":"2.0","id":2,"method":"tools/call","params":{"name":"list_services","arguments":{}}}
            """), Scope(McpTiers.Read, "query_features"), CancellationToken.None);

        Assert.Equal(-32602, response!["error"]!["code"]!.GetValue<int>());
    }

    [Fact]
    public async Task The_task_tools_come_with_a_task_and_not_without_one()
    {
        Assert.Contains("gp_job_status", await ListedAsync(Scope(McpTiers.Read | McpTiers.Edit, "run_gp_task")));
        Assert.DoesNotContain("gp_job_status", await ListedAsync(Scope(McpTiers.Read | McpTiers.Edit, "query_features")));

        // Chosen by hand, a task tool is offered without a task, as any tool is.
        Assert.Contains("describe_gp_task", await ListedAsync(Scope(McpTiers.Read, "describe_gp_task")));
    }

    [Theory]
    [InlineData("https://gis.example.org/mcp", true)]
    [InlineData("https://gis.example.org/mcp/default", true)]
    [InlineData("https://gis.example.org/mcp/DEFAULT/", true)]
    [InlineData("https://gis.example.org/mcp/0123456789abcdef0123456789abcdef/default", false)]
    [InlineData("https://gis.example.org/mcp/0123456789abcdef0123456789abcdef", true)]
    [InlineData("https://GIS.example.org:443/mcp/0123456789ABCDEF0123456789ABCDEF/", true)]
    [InlineData("https://gis.example.org/mcp/not-an-id", false)]
    [InlineData("https://gis.example.org/mcp/0123456789abcdef0123456789abcdef/more", false)]
    [InlineData("https://gis.example.org/other/0123456789abcdef0123456789abcdef", false)]
    [InlineData("https://elsewhere.example.org/mcp/0123456789abcdef0123456789abcdef", false)]
    [InlineData("https://gis.example.org/mcp/0123456789abcdef0123456789abcdef?x=1", false)]
    public void A_resource_is_the_endpoint_or_one_of_its_catalogs(string asked, bool expected) =>
        Assert.Equal(expected, McpAuth.IsMcpResource(asked, "https://gis.example.org/mcp"));
}
