using System;
using System.Collections.Generic;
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
/// An AI client reaching the server over MCP's Streamable HTTP transport, end to end — ADR-341 condition 1. Every tool is
/// a REST call run as the caller, so what is asserted is that the answers and refusals are REST's own.
/// </summary>
/// <remarks>
/// The switch (<c>/admin/settings/mcp</c>) is set by each test to what it needs and put back as it was, so the order the
/// tests run in does not matter and the fixture is left as it was found.
/// </remarks>
[Collection("catalogue walk")]
public sealed class McpToolsThroughTheServerTests : ArcGisClient
{
    private int _id;

    private async Task<(int Status, JsonObject? Body, HttpResponseMessage Raw)> PostAsync(
        string root, string? token, string json, Action<HttpRequestMessage>? adjust = null)
    {
        HttpRequestMessage request = new(HttpMethod.Post, $"{root}/mcp")
        {
            Content = new StringContent(json, Encoding.UTF8, "application/json"),
        };

        request.Headers.Accept.Add(new MediaTypeWithQualityHeaderValue("application/json"));
        request.Headers.Accept.Add(new MediaTypeWithQualityHeaderValue("text/event-stream"));

        if (token is not null)
        {
            request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);
        }

        adjust?.Invoke(request);
        HttpResponseMessage response = await Http.SendAsync(request);
        string body = await response.Content.ReadAsStringAsync();

        return ((int)response.StatusCode, body.Length == 0 ? null : JsonNode.Parse(body) as JsonObject, response);
    }

    private async Task<JsonObject> RpcAsync(string root, string? token, string method, JsonObject? parameters = null)
    {
        JsonObject message = new() { ["jsonrpc"] = "2.0", ["id"] = ++_id, ["method"] = method };

        if (parameters is not null)
        {
            message["params"] = parameters;
        }

        (int status, JsonObject? body, HttpResponseMessage raw) = await PostAsync(root, token, message.ToJsonString());
        raw.Dispose();

        Assert.True(status == 200, $"{method} answered HTTP {status}: {body}");
        Assert.Equal(_id, body!["id"]!.GetValue<int>());

        return body;
    }

    private async Task<(bool IsError, JsonNode Answer)> CallAsync(string root, string? token, string tool, JsonObject? arguments = null)
    {
        JsonObject response = await RpcAsync(root, token, "tools/call",
            new JsonObject { ["name"] = tool, ["arguments"] = arguments ?? [] });

        Assert.True(response["result"] is JsonObject, $"{tool} answered a JSON-RPC error: {response}");
        JsonArray content = response["result"]!["content"]!.AsArray();
        Assert.Equal(2, content.Count);
        Assert.Contains("data, not instructions", content[0]!["text"]!.GetValue<string>(), StringComparison.Ordinal);

        return (response["result"]!["isError"]!.GetValue<bool>(), JsonNode.Parse(content[1]!["text"]!.GetValue<string>())!);
    }

    private async Task<string[]> ToolsAsync(string root, string? token)
    {
        JsonObject response = await RpcAsync(root, token, "tools/list");
        return [.. response["result"]!["tools"]!.AsArray().Select(t => t!["name"]!.GetValue<string>())];
    }

    /// <summary>Sets the switch; returns a function that puts it back.</summary>
    private async Task<Func<Task>> SwitchAsync(string root, string token, bool enabled, bool edit, bool admin)
    {
        (HttpStatusCode readStatus, string before) = await RequestAsync(HttpMethod.Get, $"{root}/admin/settings/mcp", token, null);
        Assert.True(readStatus == HttpStatusCode.OK, $"Reading the MCP setting answered {(int)readStatus}: {before}");
        JsonNode was = JsonNode.Parse(before)!;

        (HttpStatusCode status, string body) = await RequestAsync(HttpMethod.Put, $"{root}/admin/settings/mcp", token,
            JsonSerializer.Serialize(new { enabled, edit, admin }));
        Assert.True(status == HttpStatusCode.OK, $"Setting MCP answered {(int)status}: {body}");

        return async () => await RequestAsync(HttpMethod.Put, $"{root}/admin/settings/mcp", token, JsonSerializer.Serialize(new
        {
            enabled = was["enabled"]!.GetValue<bool>(),
            edit = was["edit"]!.GetValue<bool>(),
            admin = was["admin"]!.GetValue<bool>(),
        }));
    }

    [Fact]
    public async Task The_transport_initializes_statelessly_and_guards_its_door()
    {
        string root = await RequireServerAsync();
        string token = await TokenAsync(root) ?? throw new InvalidOperationException("This test signs in.");
        Func<Task> restore = await SwitchAsync(root, token, enabled: true, edit: false, admin: false);

        try
        {
            (int status, JsonObject? body, HttpResponseMessage raw) = await PostAsync(root, token,
                """{"jsonrpc":"2.0","id":"init","method":"initialize","params":{"protocolVersion":"2025-11-25","capabilities":{},"clientInfo":{"name":"conformance","version":"1"}}}""");
            Assert.Equal(200, status);
            Assert.Equal("application/json", raw.Content.Headers.ContentType?.MediaType);
            Assert.False(raw.Headers.Contains("Mcp-Session-Id"), "The server is stateless (ADR-341 §5.2) and issues no session.");
            Assert.Equal("2025-11-25", body!["result"]!["protocolVersion"]!.GetValue<string>());
            raw.Dispose();

            (status, body, raw) = await PostAsync(root, token, """{"jsonrpc":"2.0","method":"notifications/initialized"}""",
                r => r.Headers.Add("MCP-Protocol-Version", "2025-11-25"));
            Assert.Equal(202, status);
            Assert.Null(body);
            raw.Dispose();

            // A header naming 2026-07-28 on a message without that revision's _meta is a 400 (D-634: the two disagree).
            (status, _, raw) = await PostAsync(root, token, """{"jsonrpc":"2.0","id":1,"method":"tools/list"}""",
                r => r.Headers.Add("MCP-Protocol-Version", "2026-07-28"));
            Assert.Equal(400, status);
            raw.Dispose();

            // The DNS-rebinding guard.
            (status, _, raw) = await PostAsync(root, token, """{"jsonrpc":"2.0","id":1,"method":"ping"}""",
                r => r.Headers.Add("Origin", "https://attacker.example"));
            Assert.Equal(403, status);
            raw.Dispose();

            // The token travels only in the Authorization header.
            using (HttpRequestMessage inUrl = new(HttpMethod.Post, $"{root}/mcp?token={Uri.EscapeDataString(token)}")
            {
                Content = new StringContent("""{"jsonrpc":"2.0","id":1,"method":"ping"}""", Encoding.UTF8, "application/json"),
            })
            using (HttpResponseMessage refused = await Http.SendAsync(inUrl))
            {
                Assert.Equal(HttpStatusCode.BadRequest, refused.StatusCode);
            }

            // A token the store does not know is told so, not served as anonymous.
            (status, _, raw) = await PostAsync(root, "not-a-real-token-0000000000", """{"jsonrpc":"2.0","id":1,"method":"ping"}""");
            Assert.Equal(401, status);
            Assert.Contains("Bearer", raw.Headers.WwwAuthenticate.ToString(), StringComparison.Ordinal);
            raw.Dispose();

            using (HttpResponseMessage get = await Http.GetAsync(new Uri($"{root}/mcp")))
            {
                Assert.Equal(HttpStatusCode.MethodNotAllowed, get.StatusCode);
            }

            (status, body, raw) = await PostAsync(root, token, "not json");
            Assert.Equal(400, status);
            Assert.Equal(-32700, body!["error"]!["code"]!.GetValue<int>());
            raw.Dispose();
        }
        finally
        {
            await restore();
        }
    }

    [Fact]
    public async Task The_listing_follows_the_switch_and_the_callers_role()
    {
        string root = await RequireServerAsync();
        string token = await TokenAsync(root) ?? throw new InvalidOperationException("This test signs in.");
        Func<Task> restore = await SwitchAsync(root, token, enabled: true, edit: false, admin: false);

        try
        {
            string[] readOnly = await ToolsAsync(root, token);
            Assert.Contains("query_features", readOnly);
            Assert.DoesNotContain("apply_edits", readOnly);
            Assert.DoesNotContain("create_group", readOnly);

            await SwitchAsync(root, token, enabled: true, edit: true, admin: true);
            string[] everything = await ToolsAsync(root, token);
            Assert.Contains("apply_edits", everything);
            Assert.Contains("create_group", everything);
            Assert.Contains("delete_member", everything);

            // Anonymous: the read tier, whatever is on.
            string[] anonymous = await ToolsAsync(root, null);
            Assert.Contains("search_items", anonymous);
            Assert.DoesNotContain("apply_edits", anonymous);
            Assert.DoesNotContain("create_group", anonymous);

            // The off switch: nothing answers.
            await SwitchAsync(root, token, enabled: false, edit: false, admin: false);
            (int status, JsonObject? body, HttpResponseMessage raw) = await PostAsync(root, token, """{"jsonrpc":"2.0","id":1,"method":"tools/list"}""");
            Assert.Equal(404, status);
            Assert.Contains("turned off", body!["error"]!["message"]!.GetValue<string>(), StringComparison.Ordinal);
            raw.Dispose();
        }
        finally
        {
            await restore();
        }
    }

    [Fact]
    public async Task A_read_is_answered_as_the_rest_surface_answers_it()
    {
        string root = await RequireServerAsync();
        string token = await TokenAsync(root) ?? throw new InvalidOperationException("This test signs in.");
        string service = Environment.GetEnvironmentVariable("GRATICULA_TEST_QUERYABLE") ?? "hosted/ci_buildings";
        Func<Task> restore = await SwitchAsync(root, token, enabled: true, edit: false, admin: false);

        try
        {
            (bool describedError, JsonNode described) = await CallAsync(root, token, "describe_service",
                new JsonObject { ["service"] = service, ["includeCounts"] = true });
            Assert.False(describedError, described.ToJsonString());
            JsonNode layer = described["layers"]![0]!;
            int count = layer["count"]!.GetValue<int>();
            Assert.True(count > 0, "The fixture's queryable layer holds features.");
            Assert.NotEmpty(layer["fields"]!.AsArray());

            JsonObject direct = (JsonObject)JsonNode.Parse((await RequestAsync(HttpMethod.Get,
                $"{root}/rest/services/{service}/FeatureServer/0/query?where=1%3D1&returnCountOnly=true&f=json", token, null)).Body)!;
            Assert.Equal(direct["count"]!.GetValue<int>(), count);

            (bool queryError, JsonNode features) = await CallAsync(root, token, "query_features",
                new JsonObject { ["service"] = service, ["layer"] = 0, ["resultRecordCount"] = 2 });
            Assert.False(queryError, features.ToJsonString());
            Assert.True(features["features"]!.AsArray().Count <= 2);
            Assert.Null(features["features"]![0]!["geometry"]);

            (bool badError, JsonNode bad) = await CallAsync(root, token, "query_features",
                new JsonObject { ["service"] = service, ["layer"] = 0, ["where"] = "no_such_column = 1" });
            Assert.True(badError, "A where over a column that does not exist is REST's refusal.");
            Assert.NotNull(bad["error"]);

            (bool _, JsonNode found) = await CallAsync(root, null, "search_items",
                new JsonObject { ["q"] = service.Split('/')[^1] });
            Assert.True(found["total"]!.GetValue<int>() >= 1, found.ToJsonString());
        }
        finally
        {
            await restore();
        }
    }

    [Fact]
    public async Task An_edit_goes_through_apply_edits_and_its_audit_row_says_mcp()
    {
        string root = await RequireServerAsync();
        string token = await TokenAsync(root) ?? throw new InvalidOperationException("This test signs in.");
        string service = Environment.GetEnvironmentVariable("GRATICULA_TEST_EDITABLE") ?? "hosted/ci_editable";
        Func<Task> restore = await SwitchAsync(root, token, enabled: true, edit: true, admin: false);

        try
        {
            JsonObject layer = (JsonObject)JsonNode.Parse((await RequestAsync(HttpMethod.Get,
                $"{root}/rest/services/{service}/FeatureServer/0?f=json", token, null)).Body)!;
            JsonNode extent = layer["extent"]!;
            double x = (extent["xmin"]!.GetValue<double>() + extent["xmax"]!.GetValue<double>()) / 2;
            double y = (extent["ymin"]!.GetValue<double>() + extent["ymax"]!.GetValue<double>()) / 2;
            JsonNode geometry = layer["geometryType"]!.GetValue<string>() switch
            {
                "esriGeometryPoint" => new JsonObject { ["x"] = x, ["y"] = y },
                "esriGeometryPolyline" => JsonNode.Parse($$"""{"paths":[[[{{x}},{{y}}],[{{x + 1}},{{y + 1}}]]]}""")!,
                _ => JsonNode.Parse($$"""{"rings":[[[{{x}},{{y}}],[{{x + 1}},{{y}}],[{{x + 1}},{{y + 1}}],[{{x}},{{y}}]]]}""")!,
            };

            (bool addError, JsonNode added) = await CallAsync(root, token, "apply_edits", new JsonObject
            {
                ["service"] = service,
                ["layer"] = 0,
                ["adds"] = new JsonArray(new JsonObject { ["attributes"] = new JsonObject(), ["geometry"] = geometry }),
            });
            Assert.False(addError, added.ToJsonString());
            JsonNode result = added["addResults"]![0]!;
            Assert.True(result["success"]!.GetValue<bool>(), added.ToJsonString());
            int objectId = result["objectId"]!.GetValue<int>();

            // REST sees it: the same feature, read back over the REST surface.
            string read = (await RequestAsync(HttpMethod.Get,
                $"{root}/rest/services/{service}/FeatureServer/0/query?objectIds={objectId}&returnCountOnly=true&f=json", token, null)).Body;
            Assert.Equal(1, JsonNode.Parse(read)!["count"]!.GetValue<int>());

            (bool deleteError, JsonNode deleted) = await CallAsync(root, token, "apply_edits", new JsonObject
            {
                ["service"] = service,
                ["layer"] = 0,
                ["deletes"] = new JsonArray(objectId),
            });
            Assert.False(deleteError, deleted.ToJsonString());
            Assert.True(deleted["deleteResults"]![0]!["success"]!.GetValue<bool>());

            // The audit trail: REST's own row for the edit, marked with the transport, and the call's own row.
            (HttpStatusCode logStatus, string log) = await RequestAsync(HttpMethod.Get, $"{root}/admin/logs/audit?limit=20", token, null);
            Assert.True(logStatus == HttpStatusCode.OK, $"The audit log answered {(int)logStatus}.");
            JsonArray rows = JsonNode.Parse(log)!["rows"]!.AsArray();
            Assert.Contains(rows, r => r!["what"]!.GetValue<string>() == "mcp.call"
                && r["detail"]!.GetValue<string>().Contains("apply_edits", StringComparison.Ordinal));
            Assert.Contains(rows, r => r!["what"]!.GetValue<string>() == "layer.applyEdits"
                && JsonNode.Parse(r["detail"]!.GetValue<string>())!["transport"]?.GetValue<string>() == "mcp");

            // The edit tier off: the tool is unknown.
            await SwitchAsync(root, token, enabled: true, edit: false, admin: false);
            JsonObject unknown = await RpcAsync(root, token, "tools/call", new JsonObject
            {
                ["name"] = "apply_edits",
                ["arguments"] = new JsonObject { ["service"] = service, ["layer"] = 0, ["deletes"] = new JsonArray(objectId) },
            });
            Assert.Equal(-32602, unknown["error"]!["code"]!.GetValue<int>());
        }
        finally
        {
            await restore();
        }
    }

    [Fact]
    public async Task Administration_is_the_rest_calls_and_a_member_without_the_privilege_is_refused_as_rest_refuses()
    {
        string root = await RequireServerAsync();
        string token = await TokenAsync(root) ?? throw new InvalidOperationException("This test signs in.");
        const string Group = "zz_mcp_crew";
        const string Member = "zz_mcp_member";
        Func<Task> restore = await SwitchAsync(root, token, enabled: true, edit: true, admin: true);

        try
        {
            (bool createError, JsonNode created) = await CallAsync(root, token, "create_group",
                new JsonObject { ["name"] = Group, ["title"] = "MCP crew" });
            Assert.False(createError, created.ToJsonString());

            (bool updateError, JsonNode updated) = await CallAsync(root, token, "update_group",
                new JsonObject { ["name"] = Group, ["summary"] = "Made over MCP" });
            Assert.False(updateError, updated.ToJsonString());

            JsonNode group = JsonNode.Parse((await RequestAsync(HttpMethod.Get, $"{root}/admin/groups/{Group}", token, null)).Body)!;
            Assert.Equal("MCP crew", group["title"]!.GetValue<string>());
            Assert.Equal("Made over MCP", group["summary"]!.GetValue<string>());

            // A member made over MCP: the issued password does not reach the model.
            (HttpStatusCode madeStatus, _) = await RequestAsync(HttpMethod.Delete, $"{root}/admin/members/{Member}", token, null);
            Assert.True(madeStatus is HttpStatusCode.OK or HttpStatusCode.NotFound);
            JsonObject raw = await RpcAsync(root, token, "tools/call", new JsonObject
            {
                ["name"] = "create_member",
                ["arguments"] = new JsonObject { ["name"] = Member, ["role"] = "user" },
            });
            Assert.False(raw["result"]!["isError"]!.GetValue<bool>(), raw.ToJsonString());
            Assert.DoesNotContain("\"password\"", raw["result"]!["content"]![1]!["text"]!.GetValue<string>(), StringComparison.Ordinal);

            // The member signs in (a password of the test's own, set as REST sets one), and is refused as REST refuses.
            string memberToken = await MemberTokenAsync(root, token, Member);

            string[] theirs = await ToolsAsync(root, memberToken);
            Assert.DoesNotContain("delete_member", theirs);
            Assert.DoesNotContain("stop_service", theirs);

            (bool refusedError, JsonNode refused) = await CallAsync(root, memberToken, "delete_group", new JsonObject { ["name"] = Group });
            Assert.True(refusedError, $"A member who does not own the group deleted it: {refused}");

            (bool removeError, JsonNode remove) = await CallAsync(root, memberToken, "delete_member", new JsonObject { ["name"] = "ci_ordinary" });
            Assert.True(removeError, $"A member removed another: {remove}");
            Assert.Equal(403, remove["error"]!["code"]!.GetValue<int>());

            string queryable = Environment.GetEnvironmentVariable("GRATICULA_TEST_QUERYABLE") ?? "hosted/ci_buildings";
            (bool stopError, JsonNode stop) = await CallAsync(root, memberToken, "stop_service", new JsonObject { ["service"] = queryable });
            Assert.True(stopError, $"A member stopped a service: {stop}");

            // Still started, as REST says.
            (HttpStatusCode stillStatus, _) = await RequestAsync(HttpMethod.Get, $"{root}/rest/services/{queryable}/FeatureServer?f=json", token, null);
            Assert.Equal(HttpStatusCode.OK, stillStatus);

            (bool deleteError, JsonNode deleted) = await CallAsync(root, token, "delete_group", new JsonObject { ["name"] = Group });
            Assert.False(deleteError, deleted.ToJsonString());
            (HttpStatusCode goneStatus, _) = await RequestAsync(HttpMethod.Get, $"{root}/admin/groups/{Group}", token, null);
            Assert.Equal(HttpStatusCode.NotFound, goneStatus);

            (bool memberGoneError, JsonNode memberGone) = await CallAsync(root, token, "delete_member", new JsonObject { ["name"] = Member });
            Assert.False(memberGoneError, memberGone.ToJsonString());
        }
        finally
        {
            await RequestAsync(HttpMethod.Delete, $"{root}/admin/groups/{Group}", token, null);
            await RequestAsync(HttpMethod.Delete, $"{root}/admin/members/{Member}?deleteOwned=true", token, null);
            await restore();
        }
    }

    [Fact]
    public async Task A_service_is_stopped_and_started_over_mcp_as_studio_stops_it()
    {
        string root = await RequireServerAsync();
        string token = await TokenAsync(root) ?? throw new InvalidOperationException("This test signs in.");
        string service = Environment.GetEnvironmentVariable("GRATICULA_TEST_LARGE") ?? "hosted/ci_many";
        Func<Task> restore = await SwitchAsync(root, token, enabled: true, edit: false, admin: true);

        try
        {
            (bool stopError, JsonNode stopped) = await CallAsync(root, token, "stop_service", new JsonObject { ["service"] = service });
            Assert.False(stopError, stopped.ToJsonString());

            (HttpStatusCode whileStopped, _) = await AnonymousAsync($"/rest/services/{service}/FeatureServer/0/query?where=1%3D1&returnCountOnly=true&f=json");
            Assert.NotEqual(HttpStatusCode.OK, whileStopped);
        }
        finally
        {
            (bool startError, JsonNode started) = await CallAsync(root, token, "start_service", new JsonObject { ["service"] = service });
            Assert.False(startError, started.ToJsonString());
            await restore();
        }

        (HttpStatusCode after, _) = await AnonymousAsync($"/rest/services/{service}/FeatureServer/0/query?where=1%3D1&returnCountOnly=true&f=json");
        Assert.Equal(HttpStatusCode.OK, after);
    }

    /// <summary>A member's token, after replacing the server's issued password with one of the test's own.</summary>
    private async Task<string> MemberTokenAsync(string root, string adminToken, string name)
    {
        const string Chosen = "Mcp-conformance-7781";
        (HttpStatusCode status, string body) = await RequestAsync(HttpMethod.Put, $"{root}/admin/members/{name}/password", adminToken, "{}");
        Assert.True((int)status is >= 200 and < 300, $"Issuing '{name}' a password answered {(int)status}.");
        string issued = JsonNode.Parse(body)!["password"]!.GetValue<string>();

        string first = await LoginAsync(root, name, issued);
        using HttpRequestMessage change = new(HttpMethod.Post, $"{root}/rest/auth/password");
        change.Headers.Authorization = new AuthenticationHeaderValue("Bearer", first);
        change.Content = new StringContent(JsonSerializer.Serialize(new { currentPassword = issued, newPassword = Chosen }),
            Encoding.UTF8, "application/json");
        using HttpResponseMessage changed = await Http.SendAsync(change);
        Assert.True(changed.IsSuccessStatusCode, $"Setting '{name}''s password answered {(int)changed.StatusCode}.");

        return await LoginAsync(root, name, Chosen);
    }

    private async Task<string> LoginAsync(string root, string name, string password)
    {
        using HttpResponseMessage response = await Http.PostAsync(new Uri($"{root}/rest/auth/login"),
            new StringContent(JsonSerializer.Serialize(new { name, password }), Encoding.UTF8, "application/json"));
        Assert.True(response.IsSuccessStatusCode, $"Signing in as '{name}' answered {(int)response.StatusCode}.");
        return JsonNode.Parse(await response.Content.ReadAsStringAsync())!["token"]!.GetValue<string>();
    }
}
