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
/// ADR-345: a form, a web map and a dashboard made over MCP, each read back through the route Studio reads it with — the
/// form from a hosted layer and published to it, the map over that layer, the dashboard empty — and then deleted.
/// </summary>
/// <remarks>Written 2026-12-12.</remarks>
[Collection("catalogue walk")]
public sealed class McpMakesItemsThroughTheServerTests : ArcGisClient
{
    private int _id;

    private async Task<(bool IsError, JsonNode Answer)> CallAsync(string root, string token, string tool, JsonObject arguments)
    {
        JsonObject message = new()
        {
            ["jsonrpc"] = "2.0",
            ["id"] = ++_id,
            ["method"] = "tools/call",
            ["params"] = new JsonObject { ["name"] = tool, ["arguments"] = arguments },
        };

        using HttpRequestMessage request = new(HttpMethod.Post, $"{root}/mcp")
        {
            Content = new StringContent(message.ToJsonString(), Encoding.UTF8, "application/json"),
        };
        request.Headers.Accept.Add(new MediaTypeWithQualityHeaderValue("application/json"));
        request.Headers.Accept.Add(new MediaTypeWithQualityHeaderValue("text/event-stream"));
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);

        using HttpResponseMessage response = await Http.SendAsync(request);
        string body = await response.Content.ReadAsStringAsync();
        Assert.True(response.StatusCode == HttpStatusCode.OK, $"{tool} answered HTTP {(int)response.StatusCode}: {body}");
        JsonObject answer = (JsonObject)JsonNode.Parse(body)!;
        Assert.True(answer["result"] is JsonObject, $"{tool} answered a JSON-RPC error: {answer}");
        JsonArray content = answer["result"]!["content"]!.AsArray();

        return (answer["result"]!["isError"]!.GetValue<bool>(), JsonNode.Parse(content[1]!["text"]!.GetValue<string>())!);
    }

    private async Task DeleteItemAsync(string root, string token, string owner, string? id)
    {
        if (id is null)
        {
            return;
        }

        using HttpRequestMessage request = new(HttpMethod.Post, $"{root}/sharing/rest/content/users/{owner}/items/{id}/delete")
        {
            Content = new StringContent("f=json&permanentDelete=true", Encoding.UTF8, "application/x-www-form-urlencoded"),
        };
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);
        using HttpResponseMessage _ = await Http.SendAsync(request);
    }

    [Fact]
    public async Task A_form_a_map_and_a_dashboard_are_made_as_the_caller_and_read_back_as_studio_reads_them()
    {
        string root = await RequireServerAsync();
        string token = await TokenAsync(root) ?? throw new InvalidOperationException("This test signs in.");
        string owner = Environment.GetEnvironmentVariable(UserVariable)!;
        string service = (Environment.GetEnvironmentVariable("GRATICULA_TEST_QUERYABLE") ?? "hosted/ci_buildings").Trim('/');
        string run = Guid.NewGuid().ToString("N")[..8];
        string? form = null;
        string? map = null;
        string? dashboard = null;

        (HttpStatusCode readStatus, string before) = await RequestAsync(HttpMethod.Get, $"{root}/admin/settings/mcp", token, null);
        Assert.True(readStatus == HttpStatusCode.OK, before);
        JsonNode was = JsonNode.Parse(before)!;
        (HttpStatusCode on, string onBody) = await RequestAsync(HttpMethod.Put, $"{root}/admin/settings/mcp", token,
            JsonSerializer.Serialize(new { enabled = true, edit = true, admin = false }));
        Assert.True(on == HttpStatusCode.OK, onBody);

        try
        {
            // ---- a form from the layer, every editable field a question, published to it
            (bool formFailed, JsonNode made) = await CallAsync(root, token, "create_form", new JsonObject
            {
                ["title"] = "zz form " + run,
                ["service"] = service,
                ["layer"] = 0,
                ["publish"] = true,
            });
            Assert.False(formFailed, made.ToJsonString());
            form = made["id"]!.GetValue<string>();
            Assert.True(made["published"]!.GetValue<bool>(), made.ToJsonString());
            Assert.EndsWith($"/rest/services/{service}/FeatureServer/0", made["writesTo"]!.GetValue<string>(), StringComparison.Ordinal);

            (HttpStatusCode formRead, string formBody) = await RequestAsync(HttpMethod.Get, $"{root}/admin/forms/{form}", token, null);
            Assert.True(formRead == HttpStatusCode.OK, formBody);
            Assert.Contains("submission_url", formBody, StringComparison.Ordinal);

            // What Studio shows before publishing is that layer and its own fields, not a new service (2026-12-27).
            (HttpStatusCode checkedForm, string checkBody) = await RequestAsync(HttpMethod.Post, $"{root}/admin/forms/{form}/check", token,
                new JsonObject { ["model"] = JsonNode.Parse(formBody)!["model"]!.DeepClone() }.ToJsonString());
            Assert.True(checkedForm == HttpStatusCode.OK, checkBody);
            JsonNode target = JsonNode.Parse(checkBody)!["writesTo"]!;
            Assert.Equal(service.Split('/')[^1], target["service"]!.GetValue<string>());
            Assert.Empty(target["refusals"]!.AsArray());
            Assert.NotEmpty(target["layers"]![0]!["fields"]!.AsArray());

            // ---- a map over the same layer, with a pop-up from its fields
            (bool mapFailed, JsonNode drawn) = await CallAsync(root, token, "create_web_map", new JsonObject
            {
                ["title"] = "zz map " + run,
                ["layers"] = new JsonArray($"{service}/0"),
            });
            Assert.False(mapFailed, drawn.ToJsonString());
            map = drawn["id"]!.GetValue<string>();

            (HttpStatusCode mapRead, string mapBody) = await RequestAsync(HttpMethod.Get, $"{root}/sharing/rest/content/items/{map}/data?f=json", token, null);
            Assert.True(mapRead == HttpStatusCode.OK, mapBody);
            JsonObject layer = JsonNode.Parse(mapBody)!["operationalLayers"]!.AsArray().Single()!.AsObject();
            Assert.EndsWith($"/rest/services/{service}/FeatureServer/0", layer["url"]!.GetValue<string>(), StringComparison.Ordinal);
            Assert.NotEmpty(layer["popupInfo"]!["fieldInfos"]!.AsArray());

            // ---- an empty dashboard, owned by the caller and private
            (bool boardFailed, JsonNode board) = await CallAsync(root, token, "create_dashboard", new JsonObject { ["title"] = "zz board " + run });
            Assert.False(boardFailed, board.ToJsonString());
            dashboard = board["id"]!.GetValue<string>();

            JsonNode item = JsonNode.Parse((await RequestAsync(HttpMethod.Get, $"{root}/sharing/rest/content/items/{dashboard}?f=json", token, null)).Item2)!;
            Assert.Equal("Dashboard", item["type"]!.GetValue<string>());
            Assert.Equal(owner, item["owner"]!.GetValue<string>());
            Assert.Equal("private", item["access"]!.GetValue<string>());
        }
        finally
        {
            foreach (string? id in new[] { form, map, dashboard })
            {
                await DeleteItemAsync(root, token, owner, id);
            }

            await RequestAsync(HttpMethod.Put, $"{root}/admin/settings/mcp", token, JsonSerializer.Serialize(new
            {
                enabled = was["enabled"]!.GetValue<bool>(),
                edit = was["edit"]!.GetValue<bool>(),
                admin = was["admin"]!.GetValue<bool>(),
            }));
        }
    }
}
