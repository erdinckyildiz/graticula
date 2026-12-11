using System;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Threading.Tasks;
using Xunit;

namespace Graticula.Conformance.Tests;

/// <summary>
/// D-634: <c>/mcp</c> answers a client of revision 2026-07-28 — per request, with its headers checked against its message —
/// and a client of the handshake era as before, on the same endpoint.
/// </summary>
/// <remarks>Written 2026-12-11. Specification: https://modelcontextprotocol.io/specification/2026-07-28/basic/transports/streamable-http.</remarks>
[Collection("catalogue walk")]
public sealed class APerRequestMcpClientIsAnsweredTests : ArcGisClient
{
    [Fact]
    public async Task Both_eras_are_answered_on_one_endpoint_and_a_modern_request_is_held_to_its_headers()
    {
        string root = await RequireServerAsync();
        string admin = (await TokenAsync(root))!;

        (HttpStatusCode readStatus, string before) = await RequestAsync(HttpMethod.Get, $"{root}/admin/settings/mcp", admin, null);
        Assert.True(readStatus == HttpStatusCode.OK, before);
        JsonNode was = JsonNode.Parse(before)!;
        await RequestAsync(HttpMethod.Put, $"{root}/admin/settings/mcp", admin, JsonSerializer.Serialize(new { enabled = true, edit = false, admin = false }));

        try
        {
            (HttpStatusCode discovered, JsonNode discover) = await SendAsync(root, admin, "server/discover", null, "2026-07-28", "2026-07-28", "server/discover");
            Assert.Equal(HttpStatusCode.OK, discovered);
            Assert.Equal("complete", discover["result"]!["resultType"]!.GetValue<string>());
            Assert.Contains(discover["result"]!["supportedVersions"]!.AsArray(), v => v!.GetValue<string>() == "2026-07-28");

            (HttpStatusCode called, JsonNode call) = await SendAsync(root, admin, "tools/call",
                new JsonObject { ["name"] = "whoami", ["arguments"] = new JsonObject() }, "2026-07-28", "2026-07-28", "tools/call", "whoami");
            Assert.True(called == HttpStatusCode.OK, call.ToJsonString());
            Assert.Equal("complete", call["result"]!["resultType"]!.GetValue<string>());

            // ---- the headers must say what the message says
            (HttpStatusCode wrongName, JsonNode nameError) = await SendAsync(root, admin, "tools/call",
                new JsonObject { ["name"] = "whoami", ["arguments"] = new JsonObject() }, "2026-07-28", "2026-07-28", "tools/call", "search_items");
            Assert.Equal(HttpStatusCode.BadRequest, wrongName);
            Assert.Equal(-32020, nameError["error"]!["code"]!.GetValue<int>());

            (HttpStatusCode wrongVersion, JsonNode versionError) = await SendAsync(root, admin, "tools/list", null, "2026-07-28", "2025-11-25", "tools/list");
            Assert.Equal(HttpStatusCode.BadRequest, wrongVersion);
            Assert.Equal(-32020, versionError["error"]!["code"]!.GetValue<int>());

            // ---- a revision not spoken names the ones that are, so the client can ask again
            (HttpStatusCode unknown, JsonNode unknownError) = await SendAsync(root, admin, "tools/list", null, "2099-01-01", "2099-01-01", "tools/list");
            Assert.Equal(HttpStatusCode.BadRequest, unknown);
            Assert.Equal(-32022, unknownError["error"]!["code"]!.GetValue<int>());
            Assert.Contains(unknownError["error"]!["data"]!["supported"]!.AsArray(), v => v!.GetValue<string>() == "2026-07-28");

            // ---- a handshake method is not a per-request one
            (HttpStatusCode pinged, _) = await SendAsync(root, admin, "ping", null, "2026-07-28", "2026-07-28", "ping");
            Assert.Equal(HttpStatusCode.NotFound, pinged);

            // ---- and the handshake era is answered as it was
            (HttpStatusCode initialized, JsonNode init) = await SendAsync(root, admin, "initialize",
                new JsonObject { ["protocolVersion"] = "2025-11-25", ["capabilities"] = new JsonObject(), ["clientInfo"] = new JsonObject { ["name"] = "t", ["version"] = "1" } },
                null, null, null);
            Assert.Equal(HttpStatusCode.OK, initialized);
            Assert.Equal("2025-11-25", init["result"]!["protocolVersion"]!.GetValue<string>());
        }
        finally
        {
            await RequestAsync(HttpMethod.Put, $"{root}/admin/settings/mcp", admin, JsonSerializer.Serialize(new
            {
                enabled = was["enabled"]!.GetValue<bool>(),
                edit = was["edit"]!.GetValue<bool>(),
                admin = was["admin"]!.GetValue<bool>(),
            }));
        }
    }

    /// <summary>One message; a per-request one when <paramref name="revision"/> is given, carrying it in <c>_meta</c>.</summary>
    private async Task<(HttpStatusCode Status, JsonNode Body)> SendAsync(
        string root, string token, string method, JsonObject? parameters, string? revision, string? header, string? methodHeader, string? nameHeader = null)
    {
        JsonObject p = parameters ?? [];

        if (revision is not null)
        {
            p["_meta"] = new JsonObject
            {
                ["io.modelcontextprotocol/protocolVersion"] = revision,
                ["io.modelcontextprotocol/clientCapabilities"] = new JsonObject(),
            };
        }

        JsonObject message = new() { ["jsonrpc"] = "2.0", ["id"] = 1, ["method"] = method, ["params"] = p };
        using HttpRequestMessage request = new(HttpMethod.Post, $"{root}/mcp") { Content = new StringContent(message.ToJsonString(), Encoding.UTF8, "application/json") };
        request.Headers.Accept.Add(new MediaTypeWithQualityHeaderValue("application/json"));
        request.Headers.Accept.Add(new MediaTypeWithQualityHeaderValue("text/event-stream"));
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);

        if (header is not null)
        {
            request.Headers.Add("MCP-Protocol-Version", header);
        }

        if (methodHeader is not null)
        {
            request.Headers.Add("Mcp-Method", methodHeader);
        }

        if (nameHeader is not null)
        {
            request.Headers.Add("Mcp-Name", nameHeader);
        }

        using HttpResponseMessage response = await Http.SendAsync(request);
        string body = await response.Content.ReadAsStringAsync();
        return (response.StatusCode, body.Length == 0 ? new JsonObject() : JsonNode.Parse(body)!);
    }
}
