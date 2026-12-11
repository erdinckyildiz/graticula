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
/// D-634: the per-request revision 2026-07-28 beside the handshake revisions — <c>server/discover</c>, the revision and the
/// client's capabilities in each request's <c>_meta</c>, <c>UnsupportedProtocolVersionError</c>, and every result marked
/// complete. The HTTP headers are the conformance suite's.
/// </summary>
public sealed class McpPerRequestRevisionTests
{
    private static readonly McpServer Server = new(McpCatalog.Tools, "9.9.9");

    private static readonly McpCaller Administrator =
        new(false, false, "boss", Authorization.Resolve(UserTypes.Unrestricted, [Roles.Administrator]));

    private sealed class EmptyRest : IRestDispatcher
    {
        public Task<RestAnswer> SendAsync(RestRequest request, CancellationToken cancellationToken) =>
            Task.FromResult(new RestAnswer(200, "application/json", Encoding.UTF8.GetBytes("{}")));
    }

    private static readonly McpScope Scope = new(Administrator, McpTiers.Read, new EmptyRest(), (_, _) => Task.CompletedTask);

    private static JsonObject Modern(string method, string revision = "2026-07-28", bool capabilities = true, JsonObject? more = null)
    {
        JsonObject meta = new() { [McpServer.ProtocolVersionKey] = revision };

        if (capabilities)
        {
            meta[McpServer.ClientCapabilitiesKey] = new JsonObject();
        }

        JsonObject parameters = more ?? [];
        parameters["_meta"] = meta;
        return new JsonObject { ["jsonrpc"] = "2.0", ["id"] = 7, ["method"] = method, ["params"] = parameters };
    }

    [Fact]
    public async Task Discover_names_every_revision_the_capabilities_and_the_server()
    {
        JsonObject result = (await Server.HandleAsync(Modern("server/discover"), Scope, CancellationToken.None))!["result"]!.AsObject();

        Assert.Equal("complete", result["resultType"]!.GetValue<string>());
        Assert.Equal(["2026-07-28", "2025-11-25", "2025-06-18", "2025-03-26"], result["supportedVersions"]!.AsArray().Select(v => v!.GetValue<string>()));
        Assert.NotNull(result["capabilities"]!["tools"]);
        Assert.Equal("9.9.9", result["_meta"]!["io.modelcontextprotocol/serverInfo"]!["version"]!.GetValue<string>());
        Assert.Equal(0, result["ttlMs"]!.GetValue<int>());
        Assert.Equal("private", result["cacheScope"]!.GetValue<string>());
        Assert.Contains("GIS server", result["instructions"]!.GetValue<string>(), System.StringComparison.Ordinal);
    }

    [Fact]
    public async Task A_list_is_complete_signed_and_not_to_be_cached()
    {
        JsonObject result = (await Server.HandleAsync(Modern("tools/list"), Scope, CancellationToken.None))!["result"]!.AsObject();

        Assert.Equal("complete", result["resultType"]!.GetValue<string>());
        Assert.Contains(result["tools"]!.AsArray(), t => t!["name"]!.GetValue<string>() == "search_items");
        Assert.Equal("private", result["cacheScope"]!.GetValue<string>());
        Assert.NotNull(result["_meta"]!["io.modelcontextprotocol/serverInfo"]);
    }

    [Fact]
    public async Task A_revision_not_spoken_is_refused_with_the_ones_that_are()
    {
        JsonObject error = (await Server.HandleAsync(Modern("tools/list", "2099-01-01"), Scope, CancellationToken.None))!["error"]!.AsObject();

        Assert.Equal(-32022, error["code"]!.GetValue<int>());
        Assert.Equal("2099-01-01", error["data"]!["requested"]!.GetValue<string>());
        Assert.Contains(error["data"]!["supported"]!.AsArray(), v => v!.GetValue<string>() == "2026-07-28");
    }

    [Fact]
    public async Task Capabilities_are_required_and_the_handshake_methods_are_not_per_request_ones()
    {
        JsonObject missing = (await Server.HandleAsync(Modern("tools/list", capabilities: false), Scope, CancellationToken.None))!;
        Assert.Equal(-32602, missing["error"]!["code"]!.GetValue<int>());

        JsonObject ping = (await Server.HandleAsync(Modern("ping"), Scope, CancellationToken.None))!;
        Assert.Equal(-32601, ping["error"]!["code"]!.GetValue<int>());
    }

    [Fact]
    public async Task A_handshake_client_is_answered_as_before()
    {
        JsonObject answer = (await Server.HandleAsync(JsonNode.Parse("""
            {"jsonrpc":"2.0","id":1,"method":"initialize","params":{"protocolVersion":"2025-11-25","capabilities":{},"clientInfo":{"name":"t","version":"1"}}}
            """), Scope, CancellationToken.None))!;

        Assert.Equal("2025-11-25", answer["result"]!["protocolVersion"]!.GetValue<string>());
        Assert.Null(answer["result"]!["resultType"]);
    }
}
