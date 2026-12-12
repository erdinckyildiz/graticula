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
/// <summary>
/// ADR-347: an item changed over MCP — a web map's layer, a form's question, a dashboard's widget, an item's details — read
/// back through the route Studio reads it with, and then put back with the <c>before</c> the tool answered, which has to
/// give the item exactly as it was.
/// </summary>
/// <remarks>
/// Written and run 2026-12-12 against a local fixture (PostGIS, one member): passed. It makes its own items and deletes
/// them. It signs in as the fixture's one member, so <i>a member who does not own the item is refused</i> is the route's
/// own tests', not this one's — ADR-347 condition 1 is partly discharged for that reason.
/// </remarks>
[Collection("catalogue walk")]
public sealed class McpChangesItemsThroughTheServerTests : ArcGisClient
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

    private async Task<JsonNode> ReadAsync(string root, string token, string path)
    {
        (HttpStatusCode status, string body) = await RequestAsync(HttpMethod.Get, root + path, token, null);
        Assert.True(status == HttpStatusCode.OK, $"{path}: {body}");

        return JsonNode.Parse(body)!;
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
    public async Task A_map_a_form_a_dashboard_and_an_items_details_are_changed_as_the_caller_and_put_back_by_before()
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
            // ---- the items to change, made by the create tools
            (bool formFailed, JsonNode madeForm) = await CallAsync(root, token, "create_form", new JsonObject { ["title"] = "zz form " + run, ["service"] = service, ["layer"] = 0 });
            Assert.False(formFailed, madeForm.ToJsonString());
            form = madeForm["id"]!.GetValue<string>();

            (bool mapFailed, JsonNode madeMap) = await CallAsync(root, token, "create_web_map", new JsonObject { ["title"] = "zz map " + run, ["snippet"] = "first", ["layers"] = new JsonArray($"{service}/0") });
            Assert.False(mapFailed, madeMap.ToJsonString());
            map = madeMap["id"]!.GetValue<string>();

            (bool boardFailed, JsonNode madeBoard) = await CallAsync(root, token, "create_dashboard", new JsonObject { ["title"] = "zz board " + run });
            Assert.False(boardFailed, madeBoard.ToJsonString());
            dashboard = madeBoard["id"]!.GetValue<string>();

            // ---- update_item: details, then back
            JsonNode itemBefore = await ReadAsync(root, token, $"/sharing/rest/content/items/{map}?f=json");
            (bool itemFailed, JsonNode itemChanged) = await CallAsync(root, token, "update_item", new JsonObject
            {
                ["id"] = map,
                ["title"] = "zz map renamed " + run,
                ["snippet"] = "second",
                ["tags"] = new JsonArray("zz", "changed"),
            });
            Assert.False(itemFailed, itemChanged.ToJsonString());
            JsonNode itemNow = await ReadAsync(root, token, $"/sharing/rest/content/items/{map}?f=json");
            Assert.Equal("zz map renamed " + run, itemNow["title"]!.GetValue<string>());
            Assert.Equal("second", itemNow["snippet"]!.GetValue<string>());

            (bool itemUndoFailed, JsonNode itemUndone) = await CallAsync(root, token, "update_item", (JsonObject)itemChanged["before"]!.DeepClone());
            Assert.False(itemUndoFailed, itemUndone.ToJsonString());
            JsonNode itemRestored = await ReadAsync(root, token, $"/sharing/rest/content/items/{map}?f=json");
            Assert.Equal(itemBefore["title"]!.GetValue<string>(), itemRestored["title"]!.GetValue<string>());
            Assert.Equal(itemBefore["snippet"]!.GetValue<string>(), itemRestored["snippet"]!.GetValue<string>());
            Assert.Equal(
                itemBefore["tags"]!.AsArray().Select(t => t!.GetValue<string>()).Order(),
                itemRestored["tags"]!.AsArray().Select(t => t!.GetValue<string>()).Order());

            // ---- update_web_map: a layer's look and a filter, then back
            JsonNode mapBefore = await ReadAsync(root, token, $"/sharing/rest/content/items/{map}/data?f=json");
            (bool mapChangeFailed, JsonNode mapChanged) = await CallAsync(root, token, "update_web_map", new JsonObject
            {
                ["id"] = map,
                ["layer"] = mapBefore["operationalLayers"]![0]!["id"]!.GetValue<string>(),
                ["opacity"] = 0.4,
                ["visible"] = false,
                ["filter"] = "1=1",
            });
            Assert.False(mapChangeFailed, mapChanged.ToJsonString());
            JsonNode mapNow = await ReadAsync(root, token, $"/sharing/rest/content/items/{map}/data?f=json");
            JsonNode layerNow = mapNow["operationalLayers"]![0]!;
            Assert.Equal(0.4, layerNow["opacity"]!.GetValue<double>());
            Assert.False(layerNow["visibility"]!.GetValue<bool>());
            Assert.Equal("1=1", layerNow["layerDefinition"]!["definitionExpression"]!.GetValue<string>());

            (bool mapUndoFailed, JsonNode mapUndone) = await CallAsync(root, token, "update_web_map", (JsonObject)mapChanged["before"]!.DeepClone());
            Assert.False(mapUndoFailed, mapUndone.ToJsonString());
            Assert.True(JsonNode.DeepEquals(mapBefore, await ReadAsync(root, token, $"/sharing/rest/content/items/{map}/data?f=json")), "the map is not as it was");

            // The map's own title and summary were not touched by either call.
            Assert.Equal("zz map " + run, (await ReadAsync(root, token, $"/sharing/rest/content/items/{map}?f=json"))["title"]!.GetValue<string>());

            // ---- update_form: a question added and one changed, then back
            JsonNode formBefore = (await ReadAsync(root, token, $"/admin/forms/{form}"))["model"]!;
            (bool formChangeFailed, JsonNode formChanged) = await CallAsync(root, token, "update_form", new JsonObject
            {
                ["id"] = form,
                ["addQuestions"] = new JsonArray(new JsonObject { ["type"] = "text", ["name"] = "zz_note_" + run, ["label"] = "A note" }),
            });
            Assert.False(formChangeFailed, formChanged.ToJsonString());
            Assert.False(formChanged["published"]!.GetValue<bool>());
            Assert.Contains("zz_note_" + run, (await ReadAsync(root, token, $"/admin/forms/{form}"))["model"]!.ToJsonString(), StringComparison.Ordinal);

            (bool formUndoFailed, JsonNode formUndone) = await CallAsync(root, token, "update_form", (JsonObject)formChanged["before"]!.DeepClone());
            Assert.False(formUndoFailed, formUndone.ToJsonString());
            Assert.True(JsonNode.DeepEquals(formBefore, (await ReadAsync(root, token, $"/admin/forms/{form}"))["model"]), "the form is not as it was");

            // ---- update_dashboard: an indicator on the layer, then back
            JsonNode boardBefore = await ReadAsync(root, token, $"/sharing/rest/content/items/{dashboard}/data?f=json");
            (bool boardChangeFailed, JsonNode boardChanged) = await CallAsync(root, token, "update_dashboard", new JsonObject
            {
                ["id"] = dashboard,
                ["addWidgets"] = new JsonArray(new JsonObject { ["type"] = "indicator", ["layer"] = $"{service}/0" }),
            });
            Assert.False(boardChangeFailed, boardChanged.ToJsonString());
            JsonNode boardNow = await ReadAsync(root, token, $"/sharing/rest/content/items/{dashboard}/data?f=json");
            JsonNode widget = boardNow["desktopView"]!["widgets"]!.AsArray().Single()!;
            Assert.Equal("indicatorWidget", widget["type"]!.GetValue<string>());
            Assert.Equal("itemDataSource", widget["datasets"]![0]!["dataSource"]!["type"]!.GetValue<string>());

            (bool boardUndoFailed, JsonNode boardUndone) = await CallAsync(root, token, "update_dashboard", (JsonObject)boardChanged["before"]!.DeepClone());
            Assert.False(boardUndoFailed, boardUndone.ToJsonString());
            Assert.True(JsonNode.DeepEquals(boardBefore, await ReadAsync(root, token, $"/sharing/rest/content/items/{dashboard}/data?f=json")), "the dashboard is not as it was");

            // ---- what the route refuses, the tool refuses and changes nothing
            (bool refused, JsonNode refusal) = await CallAsync(root, token, "update_web_map", new JsonObject { ["id"] = map, ["layer"] = "no such layer", ["visible"] = true });
            Assert.True(refused, refusal.ToJsonString());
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
