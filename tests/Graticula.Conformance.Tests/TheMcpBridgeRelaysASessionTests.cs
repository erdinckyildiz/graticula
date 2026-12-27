using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Net.Http;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Threading.Tasks;
using Xunit;

namespace Graticula.Conformance.Tests;

/// <summary>
/// The stdio MCP program, launched as a process the way an MCP client launches it, relays a whole session to the
/// fixture — ADR-341 condition 2.
/// </summary>
/// <remarks>
/// <b>The program is found, not referenced</b>: <c>GRATICULA_TEST_MCP_STDIO</c> names its <c>.dll</c>, or it is looked
/// for where this suite's build put it (the project reference builds it without exposing its types). Not finding it
/// fails, rather than skips: a relay nobody ran is not known to relay.
/// </remarks>
[Collection("catalogue walk")]
public sealed class TheMcpBridgeRelaysASessionTests : ArcGisClient
{
    private static string Bridge()
    {
        if (Environment.GetEnvironmentVariable("GRATICULA_TEST_MCP_STDIO") is { Length: > 0 } named)
        {
            return named;
        }

        DirectoryInfo? at = new(AppContext.BaseDirectory);

        while (at is not null && !File.Exists(Path.Combine(at.FullName, "graticula.sln")))
        {
            at = at.Parent;
        }

        Assert.True(at is not null, "The repository root (graticula.sln) is not above this suite; set GRATICULA_TEST_MCP_STDIO.");

        string? found = Directory.EnumerateFiles(Path.Combine(at!.FullName, "src", "Graticula.Mcp.Stdio", "bin"),
                "Graticula.Mcp.Stdio.dll", SearchOption.AllDirectories)
            .OrderByDescending(File.GetLastWriteTimeUtc)
            .FirstOrDefault();

        Assert.True(found is not null, "Graticula.Mcp.Stdio.dll is not built; build the suite, or set GRATICULA_TEST_MCP_STDIO.");

        return found!;
    }

    [Fact]
    public async Task A_session_is_relayed_line_by_line_and_a_notification_answers_nothing()
    {
        string root = await RequireServerAsync();
        string token = await TokenAsync(root) ?? throw new InvalidOperationException("This test signs in.");
        string service = Environment.GetEnvironmentVariable("GRATICULA_TEST_QUERYABLE") ?? "hosted/ci_buildings";

        // The token goes to the program the way docs/mcp.md says: in its environment, never on its command line.
        ProcessStartInfo start = new("dotnet")
        {
            RedirectStandardInput = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            UseShellExecute = false,
            StandardOutputEncoding = new UTF8Encoding(false),
            StandardInputEncoding = new UTF8Encoding(false),
        };
        start.ArgumentList.Add(Bridge());
        start.Environment["GRATICULA_URL"] = root;
        start.Environment["GRATICULA_TOKEN"] = token;
        start.Environment["GRATICULA_INSECURE_TLS"] = "1";

        using Process bridge = Process.Start(start)!;
        Task<string> errors = bridge.StandardError.ReadToEndAsync();

        string[] session =
        [
            """{"jsonrpc":"2.0","id":1,"method":"initialize","params":{"protocolVersion":"2025-11-25","capabilities":{},"clientInfo":{"name":"bridge-test","version":"1"}}}""",
            """{"jsonrpc":"2.0","method":"notifications/initialized"}""",
            """{"jsonrpc":"2.0","id":2,"method":"tools/list"}""",
            "{\"jsonrpc\":\"2.0\",\"id\":3,\"method\":\"tools/call\",\"params\":{\"name\":\"query_features\",\"arguments\":{\"service\":\""
                + service + "\",\"layer\":0,\"returnCountOnly\":true}}}",
            """{"jsonrpc":"2.0","id":"four","method":"ping"}""",
        ];

        foreach (string line in session)
        {
            await bridge.StandardInput.WriteLineAsync(line);
        }

        bridge.StandardInput.Close();

        List<JsonObject> answers = [];

        while (await bridge.StandardOutput.ReadLineAsync() is { } line)
        {
            // The transport's one rule: nothing but MCP messages on stdout, one per line.
            answers.Add(Assert.IsType<JsonObject>(JsonNode.Parse(line)));
        }

        Assert.True(bridge.WaitForExit(30_000), "The program did not exit when its input closed.");
        Assert.Equal(0, bridge.ExitCode);

        string log = await errors;
        Assert.DoesNotContain(token, log, StringComparison.Ordinal);
        Assert.Contains("relaying to", log, StringComparison.Ordinal);

        // Four requests, four answers; the notification answered nothing.
        Assert.Equal(4, answers.Count);
        Dictionary<string, JsonObject> byId = answers.ToDictionary(a => a["id"]!.ToJsonString());

        Assert.Equal("2025-11-25", byId["1"]["result"]!["protocolVersion"]!.GetValue<string>());
        Assert.Contains(byId["2"]["result"]!["tools"]!.AsArray(), t => t!["name"]!.GetValue<string>() == "query_features");

        JsonObject call = byId["3"];
        Assert.False(call["result"]!["isError"]!.GetValue<bool>(), call.ToJsonString());
        int relayed = JsonNode.Parse(call["result"]!["content"]![1]!["text"]!.GetValue<string>())!["count"]!.GetValue<int>();

        (System.Net.HttpStatusCode _, string direct) = await RequestAsync(HttpMethod.Get,
            $"{root}/rest/services/{service}/FeatureServer/0/query?where=1%3D1&returnCountOnly=true&f=json", token, null);
        Assert.Equal(JsonNode.Parse(direct)!["count"]!.GetValue<int>(), relayed);

        Assert.Empty(byId["\"four\""]["result"]!.AsObject());
    }

    /// <summary>
    /// A client that speaks 2026-07-28 sends no initialize and names the revision in each message; the program writes the
    /// headers the server asks for beside it. Found when ChatGPT's desktop app was refused (2026-12-27).
    /// </summary>
    [Fact]
    public async Task A_client_that_names_the_revision_in_each_message_is_relayed_too()
    {
        string root = await RequireServerAsync();
        string token = await TokenAsync(root) ?? throw new InvalidOperationException("This test signs in.");

        ProcessStartInfo start = new("dotnet")
        {
            RedirectStandardInput = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            UseShellExecute = false,
        };
        start.ArgumentList.Add(Bridge());
        start.Environment["GRATICULA_URL"] = root;
        start.Environment["GRATICULA_TOKEN"] = token;
        start.Environment["GRATICULA_INSECURE_TLS"] = "1";

        using Process bridge = Process.Start(start)!;
        Task<string> errors = bridge.StandardError.ReadToEndAsync();

        static string Message(int id, string method, string parameters, string revision = "2026-07-28") =>
            "{\"jsonrpc\":\"2.0\",\"id\":" + id + ",\"method\":\"" + method + "\",\"params\":{" + parameters
                + "\"_meta\":{\"io.modelcontextprotocol/protocolVersion\":\"" + revision
                + "\",\"io.modelcontextprotocol/clientCapabilities\":{}}}}";

        await bridge.StandardInput.WriteLineAsync(Message(1, "server/discover", string.Empty));
        await bridge.StandardInput.WriteLineAsync(Message(2, "tools/list", string.Empty));
        await bridge.StandardInput.WriteLineAsync(Message(3, "tools/call", "\"name\":\"whoami\",\"arguments\":{},"));
        await bridge.StandardInput.WriteLineAsync(Message(4, "tools/list", string.Empty, "2099-01-01"));
        bridge.StandardInput.Close();

        Dictionary<int, JsonObject> byId = [];

        while (await bridge.StandardOutput.ReadLineAsync() is { } line)
        {
            JsonObject answer = Assert.IsType<JsonObject>(JsonNode.Parse(line));
            byId[answer["id"]!.GetValue<int>()] = answer;
        }

        Assert.True(bridge.WaitForExit(30_000), "The program did not exit when its input closed.");
        await errors;

        Assert.True(byId[1]["result"] is JsonObject, byId[1].ToJsonString());
        Assert.True(byId[2]["result"]?["tools"] is JsonArray { Count: > 0 }, byId[2].ToJsonString());
        Assert.False(byId[3]["result"]?["isError"]?.GetValue<bool>() ?? true, byId[3].ToJsonString());

        // A revision the server does not speak comes back with the ones it does, which is what a client falls back by.
        Assert.Contains("2026-07-28", byId[4]["error"]!["data"]!["supported"]!.AsArray().Select(r => r!.GetValue<string>()));
    }

    [Fact]
    public async Task A_refused_token_comes_back_as_an_error_with_the_requests_id()
    {
        string root = await RequireServerAsync();

        ProcessStartInfo start = new("dotnet")
        {
            RedirectStandardInput = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            UseShellExecute = false,
        };
        start.ArgumentList.Add(Bridge());
        start.Environment["GRATICULA_URL"] = root;
        start.Environment["GRATICULA_TOKEN"] = "not-a-token-the-server-knows-000000";
        start.Environment["GRATICULA_INSECURE_TLS"] = "1";

        using Process bridge = Process.Start(start)!;
        Task<string> errors = bridge.StandardError.ReadToEndAsync();

        await bridge.StandardInput.WriteLineAsync("""{"jsonrpc":"2.0","id":41,"method":"tools/list"}""");
        bridge.StandardInput.Close();

        string? line = await bridge.StandardOutput.ReadLineAsync();
        Assert.True(bridge.WaitForExit(30_000));
        await errors;

        JsonObject answer = Assert.IsType<JsonObject>(JsonNode.Parse(line!));
        Assert.Equal(41, answer["id"]!.GetValue<int>());
        Assert.Contains("not accepted", answer["error"]!["message"]!.GetValue<string>(), StringComparison.Ordinal);
        Assert.Null(await bridge.StandardOutput.ReadLineAsync());
    }
}
