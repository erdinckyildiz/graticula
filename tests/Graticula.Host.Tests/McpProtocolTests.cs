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
/// The Model Context Protocol's JSON-RPC handling and the tool catalogue, without a server — ADR-341. What each tool asks
/// of REST is checked against a fake REST surface that records the requests; that the requests are answered as REST
/// answers them is the conformance suite's (<c>McpToolsThroughTheServerTests</c>).
/// </summary>
public sealed class McpProtocolTests
{
    private static readonly McpServer Server = new(McpCatalog.Tools, "test");

    private static readonly McpCaller Administrator =
        new(false, false, "boss", Authorization.Resolve(UserTypes.Unrestricted, [Roles.Administrator]));

    private static readonly McpCaller Member =
        new(false, false, "jane", Authorization.Resolve(UserTypes.Unrestricted, [Roles.User]));

    private const McpTiers Everything = McpTiers.Read | McpTiers.Edit | McpTiers.Admin;

    /// <summary>A REST surface that answers from a function and remembers what it was asked.</summary>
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
        McpCaller caller, McpTiers tiers = Everything, Func<RestRequest, RestAnswer>? answer = null)
    {
        FakeRest rest = new(answer ?? (_ => Json("{}")));
        List<McpCallRecord> records = [];
        return (new McpScope(caller, tiers, rest, (r, _) => { records.Add(r); return Task.CompletedTask; }), rest, records);
    }

    private static Task<JsonObject?> SendAsync(string json, McpScope scope) =>
        Server.HandleAsync(JsonNode.Parse(json), scope, CancellationToken.None);

    private static async Task<JsonObject> CallAsync(McpScope scope, string tool, JsonObject? arguments = null)
    {
        JsonObject request = new()
        {
            ["jsonrpc"] = "2.0",
            ["id"] = 7,
            ["method"] = "tools/call",
            ["params"] = new JsonObject { ["name"] = tool, ["arguments"] = arguments ?? [] },
        };

        return (await Server.HandleAsync(request, scope, CancellationToken.None))!;
    }

    private static JsonNode Answer(JsonObject response) =>
        JsonNode.Parse(response["result"]!["content"]![1]!["text"]!.GetValue<string>())!;

    [Theory]
    [InlineData("2025-11-25", "2025-11-25")]
    [InlineData("2025-06-18", "2025-06-18")]
    [InlineData("2025-03-26", "2025-03-26")]
    [InlineData("2024-11-05", "2025-11-25")]
    [InlineData("2099-01-01", "2025-11-25")]
    public async Task Initialize_answers_the_asked_revision_when_spoken_and_the_latest_otherwise(string asked, string answered)
    {
        JsonObject? response = await SendAsync(
            "{\"jsonrpc\":\"2.0\",\"id\":1,\"method\":\"initialize\",\"params\":{\"protocolVersion\":\"" + asked
                + "\",\"capabilities\":{},\"clientInfo\":{\"name\":\"t\",\"version\":\"1\"}}}",
            Scope(McpCaller.Nobody).Scope);

        Assert.Equal(answered, response!["result"]!["protocolVersion"]!.GetValue<string>());
        Assert.Equal("graticula", response["result"]!["serverInfo"]!["name"]!.GetValue<string>());
        Assert.NotNull(response["result"]!["capabilities"]!["tools"]);
        Assert.Equal(1, response["id"]!.GetValue<int>());
    }

    [Fact]
    public async Task A_notification_and_a_clients_response_are_answered_with_nothing()
    {
        McpScope scope = Scope(McpCaller.Nobody).Scope;

        Assert.Null(await SendAsync("""{"jsonrpc":"2.0","method":"notifications/initialized"}""", scope));
        Assert.Null(await SendAsync("""{"jsonrpc":"2.0","method":"notifications/cancelled","params":{"requestId":3}}""", scope));
        Assert.Null(await SendAsync("""{"jsonrpc":"2.0","id":"x","result":{}}""", scope));
    }

    [Theory]
    [InlineData("""[{"jsonrpc":"2.0","id":1,"method":"ping"}]""", -32600)]
    [InlineData("""{"jsonrpc":"1.0","id":1,"method":"ping"}""", -32600)]
    [InlineData("""{"id":1,"method":"ping"}""", -32600)]
    [InlineData("""{"jsonrpc":"2.0","id":1}""", -32600)]
    [InlineData("""{"jsonrpc":"2.0","id":{"a":1},"method":"ping"}""", -32600)]
    [InlineData("""{"jsonrpc":"2.0","id":1,"method":"prompts/list"}""", -32601)]
    [InlineData("""{"jsonrpc":"2.0","id":1,"method":"tools/call","params":{}}""", -32602)]
    [InlineData("""{"jsonrpc":"2.0","id":1,"method":"tools/call","params":{"name":"no_such_tool"}}""", -32602)]
    [InlineData("""{"jsonrpc":"2.0","id":1,"method":"tools/call","params":{"name":"whoami","arguments":[1]}}""", -32602)]
    public async Task A_malformed_or_unknown_request_is_a_json_rpc_error(string json, int code)
    {
        JsonObject? response = await SendAsync(json, Scope(Administrator).Scope);

        Assert.Equal(code, response!["error"]!["code"]!.GetValue<int>());
        Assert.Equal("2.0", response["jsonrpc"]!.GetValue<string>());
    }

    [Fact]
    public async Task A_body_that_is_not_json_is_a_parse_error()
    {
        JsonObject? response = await Server.HandleAsync(null, Scope(McpCaller.Nobody).Scope, CancellationToken.None);

        Assert.Equal(-32700, response!["error"]!["code"]!.GetValue<int>());
        Assert.Null(response["id"]);
    }

    [Fact]
    public async Task Ping_answers_an_empty_result()
    {
        JsonObject? response = await SendAsync("""{"jsonrpc":"2.0","id":"p","method":"ping"}""", Scope(McpCaller.Nobody).Scope);

        Assert.Empty(response!["result"]!.AsObject());
        Assert.Equal("p", response["id"]!.GetValue<string>());
    }

    private static async Task<string[]> ListedAsync(McpCaller caller, McpTiers tiers)
    {
        JsonObject? response = await SendAsync("""{"jsonrpc":"2.0","id":1,"method":"tools/list"}""", Scope(caller, tiers).Scope);
        return [.. response!["result"]!["tools"]!.AsArray().Select(t => t!["name"]!.GetValue<string>())];
    }

    [Fact]
    public async Task The_listing_is_the_tiers_on_and_within_them_what_the_role_could_use()
    {
        string[] reads = [.. McpCatalog.Tools.Where(t => t.Tier == McpTiers.Read).Select(t => t.Name)];

        Assert.Equal(reads, await ListedAsync(Administrator, McpTiers.Read));
        Assert.Equal(McpCatalog.Tools.Select(t => t.Name), await ListedAsync(Administrator, Everything));
        Assert.Equal(reads, await ListedAsync(McpCaller.Nobody, Everything));

        string[] member = await ListedAsync(Member, Everything);
        Assert.DoesNotContain("apply_edits", member);
        Assert.DoesNotContain("delete_member", member);
        Assert.DoesNotContain("stop_service", member);
        Assert.Contains("share_item", member);

        McpCaller editor = new(false, false, "ed", Authorization.Resolve(UserTypes.Unrestricted, [Roles.DataEditor]));
        string[] edits = await ListedAsync(editor, Everything);
        Assert.Contains("apply_edits", edits);
        Assert.DoesNotContain("create_group", edits);

        McpCaller machine = new(false, true, "robot",
            Authorization.Resolve(UserTypes.Unrestricted, [Roles.Administrator]).ForAMachine());
        Assert.DoesNotContain("create_member", await ListedAsync(machine, Everything));
    }

    [Fact]
    public void Every_tool_is_annotated_and_a_destructive_one_says_so()
    {
        foreach (McpTool tool in McpCatalog.Tools)
        {
            JsonObject described = tool.Describe();
            JsonObject annotations = described["annotations"]!.AsObject();

            Assert.Equal("object", described["inputSchema"]!["type"]!.GetValue<string>());
            Assert.False(annotations["openWorldHint"]!.GetValue<bool>());
            if (tool.Tier == McpTiers.Read)
            {
                Assert.True(annotations["readOnlyHint"]!.GetValue<bool>(), $"{tool.Name} is in the read tier.");
            }

            if (tool.Tier == McpTiers.Edit)
            {
                Assert.False(annotations["readOnlyHint"]!.GetValue<bool>(), $"{tool.Name} writes.");
            }

            if (tool.Name.StartsWith("delete_", StringComparison.Ordinal) || tool.Name is "stop_service" or "apply_edits")
            {
                Assert.True(annotations["destructiveHint"]!.GetValue<bool>(), $"{tool.Name} removes or stops something.");
            }

            if (tool.Annotations.ReadOnly)
            {
                Assert.False(annotations["destructiveHint"]!.GetValue<bool>(), $"{tool.Name} reads.");
            }
        }

        Assert.Equal(McpCatalog.Tools.Count, McpCatalog.Tools.Select(t => t.Name).Distinct().Count());
    }

    [Fact]
    public async Task A_connector_is_neither_offered_nor_runs_an_administration_tool()
    {
        // share_item and delete_item go through the portal's routes, which a connector's session opens: until 2026-12-27 it
        // was listed both and could use them, against ADR-342 §5.5.
        McpCaller connector = new(false, false, "ayse", Authorization.Resolve(UserTypes.Unrestricted, [Roles.Administrator]), Connector: true);
        string[] listed = await ListedAsync(connector, Everything);

        Assert.Contains("create_form", listed);
        Assert.All(McpCatalog.Tools.Where(t => t.Tier == McpTiers.Admin), t => Assert.DoesNotContain(t.Name, listed));

        (McpScope scope, FakeRest rest, _) = Scope(connector);
        JsonObject response = await CallAsync(scope, "share_item", new JsonObject { ["id"] = "0123456789abcdef0123456789abcdef", ["everyone"] = true });

        Assert.True(response["result"]!["isError"]!.GetValue<bool>(), response.ToJsonString());
        Assert.Empty(rest.Asked);
    }

    [Fact]
    public void Every_array_argument_says_what_it_holds()
    {
        // An array without its items is read as a list of strings by ChatGPT's desktop agent: it sent a form's
        // questions as text and was refused (2026-12-27, ADR-345 condition 2).
        static IEnumerable<string> Silent(string at, JsonNode? schema)
        {
            if (schema is not JsonObject s)
            {
                yield break;
            }

            if (s["type"]?.ToString() == "array" && s["items"]?["type"] is null)
            {
                yield return at;
            }

            foreach ((string name, JsonNode? property) in s["properties"] as JsonObject ?? [])
            {
                foreach (string found in Silent($"{at}.{name}", property))
                {
                    yield return found;
                }
            }

            foreach (string found in Silent($"{at}[]", s["items"]))
            {
                yield return found;
            }
        }

        Assert.Empty(McpCatalog.Tools.SelectMany(t => Silent(t.Name, t.Describe()["inputSchema"])));
    }

    [Fact]
    public async Task A_tier_turned_off_is_unknown_to_tools_call()
    {
        JsonObject response = await CallAsync(Scope(Administrator, McpTiers.Read).Scope, "apply_edits",
            new JsonObject { ["service"] = "hosted/a", ["layer"] = 0, ["deletes"] = new JsonArray(1) });

        Assert.Equal(-32602, response["error"]!["code"]!.GetValue<int>());
    }

    [Fact]
    public async Task A_query_asks_rest_for_no_geometry_and_a_bounded_page_by_default()
    {
        (McpScope scope, FakeRest rest, _) = Scope(McpCaller.Nobody,
            answer: _ => Json("""{"objectIdFieldName":"oid","fields":[{"name":"oid","type":"esriFieldTypeOID","length":4}],"features":[{"attributes":{"oid":1},"geometry":{"x":1,"y":2}}]}"""));

        JsonObject response = await CallAsync(scope, "query_features",
            new JsonObject { ["service"] = "hosted/roads", ["layer"] = 2, ["resultRecordCount"] = 50_000 });

        RestRequest asked = Assert.Single(rest.Asked);
        Assert.Equal("GET", asked.Method);
        Assert.Equal("/rest/services/hosted/roads/FeatureServer/2/query", asked.Path);
        Assert.Equal("false", asked.Query!["returnGeometry"]);
        Assert.Equal("1=1", asked.Query["where"]);
        Assert.Equal(McpCatalog.MostRecords.ToString(System.Globalization.CultureInfo.InvariantCulture), asked.Query["resultRecordCount"]);

        Assert.False(response["result"]!["isError"]!.GetValue<bool>());
        Assert.Equal(McpServer.DataLabel, response["result"]!["content"]![0]!["text"]!.GetValue<string>());
        JsonNode answer = Answer(response);
        Assert.Equal(1, answer["count"]!.GetValue<int>());
        Assert.Null(answer["fields"]![0]!["length"]);
    }

    [Fact]
    public async Task A_count_and_statistics_ask_for_no_page()
    {
        (McpScope scope, FakeRest rest, _) = Scope(McpCaller.Nobody, answer: _ => Json("""{"count":12}"""));

        JsonObject response = await CallAsync(scope, "query_features",
            new JsonObject { ["service"] = "roads", ["layer"] = 0, ["returnCountOnly"] = true, ["where"] = "lanes > 2" });

        Assert.False(rest.Asked[0].Query!.ContainsKey("resultRecordCount"));
        Assert.Equal("lanes > 2", rest.Asked[0].Query!["where"]);
        Assert.Equal(12, Answer(response)["count"]!.GetValue<int>());
    }

    [Theory]
    [InlineData("../admin")]
    [InlineData("hosted/../../admin")]
    [InlineData("a/b/c")]
    [InlineData("roads?x=1")]
    [InlineData("roads#x")]
    public async Task A_service_name_that_could_leave_its_place_in_the_path_is_refused_before_rest(string service)
    {
        (McpScope scope, FakeRest rest, _) = Scope(Administrator);

        JsonObject response = await CallAsync(scope, "describe_service", new JsonObject { ["service"] = service });

        Assert.True(response["result"]!["isError"]!.GetValue<bool>());
        Assert.Empty(rest.Asked);
    }

    [Fact]
    public async Task A_wrong_argument_is_a_tool_error_the_model_can_correct()
    {
        JsonObject response = await CallAsync(Scope(McpCaller.Nobody).Scope, "query_features", new JsonObject { ["service"] = "roads" });

        Assert.True(response["result"]!["isError"]!.GetValue<bool>());
        Assert.Contains("'layer'", Answer(response)["error"]!["message"]!.GetValue<string>(), StringComparison.Ordinal);
    }

    [Fact]
    public async Task A_rest_refusal_is_a_tool_error_in_rests_own_words()
    {
        (McpScope scope, _, List<McpCallRecord> records) = Scope(Member, answer: _ =>
            Json("""{"error":{"code":403,"message":"Removing a member is an administrator's (admin:manageMembers).","details":[]}}""", 403));

        JsonObject response = await CallAsync(scope, "delete_member", new JsonObject { ["name"] = "bob" });

        Assert.True(response["result"]!["isError"]!.GetValue<bool>());
        Assert.Equal(403, Answer(response)["error"]!["code"]!.GetValue<int>());
        Assert.Contains("admin:manageMembers", Answer(response)["error"]!["message"]!.GetValue<string>(), StringComparison.Ordinal);

        McpCallRecord record = Assert.Single(records);
        Assert.Equal("delete_member", record.Tool);
        Assert.False(record.Succeeded);
        Assert.Equal(403, record.Status);
        Assert.Equal("bob", record.Resource);
    }

    [Fact]
    public async Task An_arcgis_error_in_a_200_is_a_refusal_too()
    {
        (McpScope scope, _, _) = Scope(McpCaller.Nobody, answer: _ => Json("""{"error":{"code":400,"message":"Invalid where."}}"""));

        JsonObject response = await CallAsync(scope, "query_features", new JsonObject { ["service"] = "roads", ["layer"] = 0 });

        Assert.True(response["result"]!["isError"]!.GetValue<bool>());
    }

    [Fact]
    public async Task A_read_writes_no_audit_row_and_an_edit_writes_one()
    {
        (McpScope scope, FakeRest rest, List<McpCallRecord> records) = Scope(Administrator,
            answer: _ => Json("""{"addResults":[{"objectId":4,"success":true}],"updateResults":[],"deleteResults":[]}"""));

        await CallAsync(scope, "whoami");
        Assert.Empty(records);

        JsonObject response = await CallAsync(scope, "apply_edits", new JsonObject
        {
            ["service"] = "hosted/roads",
            ["layer"] = 0,
            ["adds"] = JsonNode.Parse("""[{"attributes":{"name":"x"}}]"""),
            ["deletes"] = new JsonArray(3, 5),
        });

        Assert.False(response["result"]!["isError"]!.GetValue<bool>());
        RestRequest edit = rest.Asked[^1];
        Assert.Equal("POST", edit.Method);
        Assert.Equal("/rest/services/hosted/roads/FeatureServer/0/applyEdits", edit.Path);
        Assert.Equal("3,5", edit.Form!["deletes"]);
        Assert.Equal("true", edit.Form["rollbackOnFailure"]);
        Assert.Contains("\"name\":\"x\"", edit.Form["adds"], StringComparison.Ordinal);

        McpCallRecord record = Assert.Single(records);
        Assert.Equal(McpTiers.Edit, record.Tier);
        Assert.True(record.Succeeded);
        Assert.Equal("hosted/roads/0", record.Resource);
    }

    [Fact]
    public async Task An_issued_password_never_reaches_the_model()
    {
        (McpScope scope, _, _) = Scope(Administrator, answer: _ =>
            Json("""{"name":"bob","role":"user","password":"Very-Secret-1","mustChange":true,"note":"Give this password to 'bob'."}""", 201));

        JsonObject response = await CallAsync(scope, "create_member", new JsonObject { ["name"] = "bob", ["role"] = "user" });

        string text = response.ToJsonString();
        Assert.DoesNotContain("Very-Secret-1", text, StringComparison.Ordinal);
        Assert.Equal(McpCatalog.IssuedPasswordWithheld, Answer(response)["note"]!.GetValue<string>());
    }

    [Fact]
    public void Credentials_are_scrubbed_from_any_answer_and_flags_are_kept()
    {
        JsonNode scrubbed = McpServer.Scrubbed(JsonNode.Parse(
            """{"token":"t1","nested":[{"apiKey":"k","accessToken":"a","name":"n"}],"mustChangePassword":true,"client_secret":"s","password":"p"}""")!);

        string text = scrubbed.ToJsonString();
        foreach (string secret in new[] { "t1", "\"k\"", "\"a\"", "\"s\"", "\"p\"" })
        {
            Assert.DoesNotContain(secret, text, StringComparison.Ordinal);
        }

        Assert.True(scrubbed["mustChangePassword"]!.GetValue<bool>());
        Assert.Equal("n", scrubbed["nested"]![0]!["name"]!.GetValue<string>());
    }

    [Fact]
    public void A_long_answer_is_cut_with_a_sentence_saying_how_to_ask_for_less()
    {
        string text = McpServer.Text(new JsonObject { ["big"] = new string('x', McpServer.TextCeiling * 2) });

        Assert.True(text.Length < McpServer.TextCeiling + 400);
        Assert.Contains("Ask for less", text, StringComparison.Ordinal);
    }

    /// <summary>
    /// An item that is not the caller's names the product as its owner (Q-127), and a path built from that named nobody:
    /// a member was told <i>User does not exist</i>, an administrator was refused outright (dev, 2026-12-26). The write
    /// goes through the caller's own address then, and the route decides by the caller's rights over the item.
    /// </summary>
    [Theory]
    [InlineData("share_item")]
    [InlineData("delete_item")]
    public async Task An_item_that_names_the_product_as_owner_is_written_through_the_callers_own_address(string tool)
    {
        (McpScope scope, FakeRest rest, _) = Scope(Administrator, answer: r => r.Method == "GET"
            ? Json("""{"id":"abc123","owner":"graticula"}""")
            : Json("""{"success":true,"itemId":"abc123","notSharedWith":[]}"""));

        await CallAsync(scope, tool, tool == "share_item" ? new JsonObject { ["id"] = "abc123", ["org"] = true } : new JsonObject { ["id"] = "abc123" });

        RestRequest sent = rest.Asked[^1];
        Assert.StartsWith($"/sharing/rest/content/users/{Uri.EscapeDataString(Administrator.Name!)}/items/abc123/", sent.Path, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Sharing_reads_the_owner_and_shares_through_the_owners_address()
    {
        (McpScope scope, FakeRest rest, _) = Scope(Administrator, answer: r => r.Method == "GET"
            ? Json("""{"id":"abc123","owner":"jane doe"}""")
            : Json("""{"notSharedWith":[],"itemId":"abc123"}"""));

        await CallAsync(scope, "share_item", new JsonObject { ["id"] = "abc123", ["org"] = true, ["groups"] = new JsonArray("g1", "g2") });

        RestRequest share = rest.Asked[^1];
        Assert.Equal("/sharing/rest/content/users/jane%20doe/items/abc123/share", share.Path);
        Assert.Equal("true", share.Form!["org"]);
        Assert.Equal("g1,g2", share.Form["groups"]);
        Assert.False(share.Form.ContainsKey("everyone"));
    }

    [Fact]
    public async Task A_group_update_sends_back_what_was_not_changed()
    {
        (McpScope scope, FakeRest rest, _) = Scope(Administrator, answer: r => r.Method == "GET"
            ? Json("""{"name":"crew","title":"Crew","summary":"s","description":"d","visibility":"members","joinPolicy":"invitation","contribute":"managers","deleteLocked":true,"memberList":"managers","membersMayLeave":false}""")
            : Json("""{"name":"crew"}"""));

        await CallAsync(scope, "update_group", new JsonObject { ["name"] = "crew", ["title"] = "Field crew" });

        JsonNode sent = JsonNode.Parse(rest.Asked[^1].Json!)!;
        Assert.Equal("PUT", rest.Asked[^1].Method);
        Assert.Equal("Field crew", sent["title"]!.GetValue<string>());
        Assert.Equal("d", sent["description"]!.GetValue<string>());
        Assert.True(sent["deleteLocked"]!.GetValue<bool>());
        Assert.Equal("managers", sent["memberList"]!.GetValue<string>());
        Assert.False(sent["membersMayLeave"]!.GetValue<bool>());
    }

    [Fact]
    public async Task Resources_list_the_feature_services_the_directory_lists()
    {
        (McpScope scope, _, _) = Scope(McpCaller.Nobody, answer: r => r.Path switch
        {
            "/rest/services" => Json("""{"folders":["hosted"],"services":[{"name":"Utilities/Geometry","type":"GeometryServer"}]}"""),
            "/rest/services/hosted" => Json("""{"folders":[],"services":[{"name":"hosted/roads","type":"FeatureServer"},{"name":"hosted/roads","type":"MapServer"}]}"""),
            _ => Json("{}", 404),
        });

        JsonObject? response = await SendAsync("""{"jsonrpc":"2.0","id":1,"method":"resources/list"}""", scope);
        JsonArray resources = response!["result"]!["resources"]!.AsArray();

        JsonNode only = Assert.Single(resources)!;
        Assert.Equal("graticula:///rest/services/hosted/roads/FeatureServer", only["uri"]!.GetValue<string>());
    }

    [Theory]
    [InlineData(null, 1)]
    [InlineData("off", 0)]
    [InlineData("read", 1)]
    [InlineData("read,edit", 3)]
    [InlineData("read,edit,admin", 7)]
    [InlineData("read,admin", 5)]
    public void The_switch_round_trips(string? stored, int bits)
    {
        McpTiers tiers = (McpTiers)bits;

        Assert.Equal(tiers, McpEndpoints.Parse(stored));

        if (stored is not null)
        {
            Assert.Equal(stored, McpEndpoints.Format(tiers));
        }
    }

    [Fact]
    public async Task An_audit_row_written_during_a_tool_call_says_mcp_and_one_outside_does_not()
    {
        List<AuditEvent> written = [];
        McpAuditLog log = new(new RecordingAudit(written));
        AuditEvent entry = new(Guid.NewGuid(), "jane", "127.0.0.1", "layer.applyEdits", "roads/0", """{"adds":1}""", true);

        await log.RecordAsync(entry, CancellationToken.None);

        using (McpTransport.Enter("apply_edits"))
        {
            await log.RecordAsync(entry, CancellationToken.None);
        }

        await log.RecordAsync(entry with { Detail = "not json" }, CancellationToken.None);

        Assert.Equal("""{"adds":1}""", written[0].Detail);
        JsonNode marked = JsonNode.Parse(written[1].Detail)!;
        Assert.Equal("mcp", marked["transport"]!.GetValue<string>());
        Assert.Equal("apply_edits", marked["mcpTool"]!.GetValue<string>());
        Assert.Equal(1, marked["adds"]!.GetValue<int>());
        Assert.Equal("not json", written[2].Detail);
        Assert.Contains("\"transport\":\"mcp\"", McpAuditLog.Marked("not json", "x"), StringComparison.Ordinal);
    }

    private sealed class RecordingAudit(List<AuditEvent> into) : IAuditLog
    {
        public Task RecordAsync(AuditEvent entry, CancellationToken cancellationToken)
        {
            into.Add(entry);
            return Task.CompletedTask;
        }
    }
}
