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
/// ADR-344 condition 3, the server's half: an item of type <c>MCP Catalog</c> offers its tools, and no others, at
/// <c>/mcp/{id}</c>; a member who cannot see it is answered 404 there; sharing it opens it; updating its content changes
/// what it offers on the next listing; and Studio's form reads the tools from <c>/content/mcp/tools</c>.
/// </summary>
/// <remarks>Written 2026-12-11.</remarks>
[Collection("catalogue walk")]
public sealed class AnMcpCatalogOffersItsToolsTests : ArcGisClient
{
    private const string Password = "Zz-mcp-catalog-member-9!";

    private int _id;

    [Fact]
    public async Task A_catalog_offers_its_tools_at_its_own_address_to_whoever_can_see_it()
    {
        string root = await RequireServerAsync();
        string admin = (await TokenAsync(root))!;
        string owner = Environment.GetEnvironmentVariable(UserVariable)!;
        string run = Guid.NewGuid().ToString("N")[..8];
        string member = "zz_mcp_cat_user_" + run;
        string? catalog = null;
        string? other = null;

        (HttpStatusCode readStatus, string before) = await RequestAsync(HttpMethod.Get, $"{root}/admin/settings/mcp", admin, null);
        Assert.True(readStatus == HttpStatusCode.OK, before);
        JsonNode was = JsonNode.Parse(before)!;
        (HttpStatusCode on, string onBody) = await RequestAsync(HttpMethod.Put, $"{root}/admin/settings/mcp", admin,
            JsonSerializer.Serialize(new { enabled = true, edit = true, admin = false }));
        Assert.True(on == HttpStatusCode.OK, onBody);

        await RequestAsync(HttpMethod.Delete, $"{root}/admin/members/{member}?deleteOwned=true", admin, null);

        try
        {
            // ---- Studio's form reads what this member is offered
            (HttpStatusCode toolsStatus, string toolsBody) = await RequestAsync(HttpMethod.Get, $"{root}/content/mcp/tools", admin, null);
            Assert.True(toolsStatus == HttpStatusCode.OK, toolsBody);
            JsonNode offered = JsonNode.Parse(toolsBody)!;
            Assert.True(offered["enabled"]!.GetValue<bool>());
            Assert.Contains(offered["tools"]!.AsArray(), t => t!["name"]!.GetValue<string>() == "apply_edits" && t["tier"]!.GetValue<string>() == "edit");
            Assert.Equal(["describe_service", "get_item", "search_items"], offered["always"]!.AsArray().Select(n => n!.GetValue<string>()));
            Assert.Equal(["describe_gp_task", "gp_job_status"], offered["withTasks"]!.AsArray().Select(n => n!.GetValue<string>()));

            // ---- the default catalog, /mcp/default, is /mcp under ArcGIS's address (ADR-344 §5.8 (p))
            string[] everything = await ListedAsync($"{root}/mcp", admin);
            Assert.Equal(everything, await ListedAsync($"{root}/mcp/default", admin));
            Assert.Equal(everything, await ListedAsync($"{root}/mcp/Default", admin));

            // ---- a catalog of two tools and a name that is not one, with the three every catalog includes (ADR-344 §5.8 (o))
            catalog = await AddAsync(root, admin, owner, "MCP Catalog", "zz catalog " + run, """{"tools":["search_items","query_features","no_such_tool"]}""");
            string at = $"{root}/mcp/{catalog}";

            Assert.Equal(["describe_service", "get_item", "query_features", "search_items"], (await ListedAsync(at, admin)).Order(StringComparer.Ordinal));

            JsonObject outside = await RpcAsync(at, admin, "tools/call", new JsonObject { ["name"] = "list_services", ["arguments"] = new JsonObject() });
            Assert.True(outside["error"] is JsonObject, $"A tool the catalog does not carry was called: {outside}");

            JsonObject searched = await RpcAsync(at, admin, "tools/call", new JsonObject { ["name"] = "search_items", ["arguments"] = new JsonObject { ["q"] = "zz" } });
            Assert.False(searched["result"]!["isError"]!.GetValue<bool>(), searched.ToJsonString());

            // ---- not a catalog, and not an id: not found
            other = await AddAsync(root, admin, owner, "Web Mapping Application", "zz app " + run, """{"values":{}}""");
            Assert.Equal(HttpStatusCode.NotFound, await StatusAsync($"{root}/mcp/{other}", admin));
            Assert.Equal(HttpStatusCode.NotFound, await StatusAsync($"{root}/mcp/not-an-item", admin));

            // ---- private to its owner: a member is answered 404, as for any item they cannot see; shared, they are offered it
            string token = await NewMemberAsync(root, admin, member);
            Assert.Equal(HttpStatusCode.NotFound, await StatusAsync(at, token));

            (HttpStatusCode shared, string sharedBody) = await PostFormAsync($"{root}/sharing/rest/content/users/{owner}/items/{catalog}/share", admin,
                new() { ["f"] = "json", ["org"] = "true" });
            Assert.True(shared == HttpStatusCode.OK, sharedBody);
            Assert.Equal(["describe_service", "get_item", "query_features", "search_items"], (await ListedAsync(at, token)).Order(StringComparer.Ordinal));

            // ---- its content updated: the next listing offers what it now names, within the tiers on; a task brings the
            // two task tools with it, as a web tool does in ArcGIS's
            (HttpStatusCode updated, string updatedBody) = await PostFormAsync($"{root}/sharing/rest/content/users/{owner}/items/{catalog}/update", admin,
                new() { ["f"] = "json", ["text"] = """{"tools":["list_services","apply_edits","run_gp_task","create_member"]}""" });
            Assert.True(updated == HttpStatusCode.OK, updatedBody);
            Assert.Equal(
                ["apply_edits", "describe_gp_task", "describe_service", "get_item", "gp_job_status", "list_services", "run_gp_task", "search_items"],
                (await ListedAsync(at, admin)).Order(StringComparer.Ordinal));

            // ---- and its type is listed as the portal names it
            JsonNode item = JsonNode.Parse((await RequestAsync(HttpMethod.Get, $"{root}/sharing/rest/content/items/{catalog}?f=json", admin, null)).Item2)!;
            Assert.Equal("MCP Catalog", item["type"]!.GetValue<string>());
        }
        finally
        {
            foreach (string? id in new[] { catalog, other })
            {
                if (id is not null)
                {
                    await PostFormAsync($"{root}/sharing/rest/content/users/{owner}/items/{id}/delete", admin, new() { ["f"] = "json", ["permanentDelete"] = "true" });
                }
            }

            await RequestAsync(HttpMethod.Delete, $"{root}/admin/members/{member}?deleteOwned=true", admin, null);
            await RequestAsync(HttpMethod.Put, $"{root}/admin/settings/mcp", admin, JsonSerializer.Serialize(new
            {
                enabled = was["enabled"]!.GetValue<bool>(),
                edit = was["edit"]!.GetValue<bool>(),
                admin = was["admin"]!.GetValue<bool>(),
            }));
        }
    }

    private async Task<string> AddAsync(string root, string token, string owner, string type, string title, string text)
    {
        (HttpStatusCode status, string body) = await PostFormAsync($"{root}/sharing/rest/content/users/{owner}/addItem", token,
            new() { ["f"] = "json", ["type"] = type, ["title"] = title, ["text"] = text });
        Assert.True(status == HttpStatusCode.OK && JsonNode.Parse(body)?["id"] is not null, $"Adding a {type} answered {(int)status}: {body}");
        return JsonNode.Parse(body)!["id"]!.GetValue<string>();
    }

    private async Task<string[]> ListedAsync(string at, string token)
    {
        JsonObject response = await RpcAsync(at, token, "tools/list");
        Assert.True(response["result"] is JsonObject, $"tools/list at {at} answered {response}");
        return [.. response["result"]!["tools"]!.AsArray().Select(t => t!["name"]!.GetValue<string>())];
    }

    private async Task<HttpStatusCode> StatusAsync(string at, string token)
    {
        using HttpRequestMessage request = Rpc(at, token, "tools/list", null);
        using HttpResponseMessage response = await Http.SendAsync(request);
        return response.StatusCode;
    }

    private HttpRequestMessage Rpc(string at, string token, string method, JsonObject? parameters)
    {
        JsonObject message = new() { ["jsonrpc"] = "2.0", ["id"] = ++_id, ["method"] = method };

        if (parameters is not null)
        {
            message["params"] = parameters;
        }

        HttpRequestMessage request = new(HttpMethod.Post, at) { Content = new StringContent(message.ToJsonString(), Encoding.UTF8, "application/json") };
        request.Headers.Accept.Add(new MediaTypeWithQualityHeaderValue("application/json"));
        request.Headers.Accept.Add(new MediaTypeWithQualityHeaderValue("text/event-stream"));
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);
        return request;
    }

    private async Task<JsonObject> RpcAsync(string at, string token, string method, JsonObject? parameters = null)
    {
        using HttpRequestMessage request = Rpc(at, token, method, parameters);
        using HttpResponseMessage response = await Http.SendAsync(request);
        string body = await response.Content.ReadAsStringAsync();
        Assert.True(response.StatusCode == HttpStatusCode.OK, $"{method} at {at} answered HTTP {(int)response.StatusCode}: {body}");
        return (JsonObject)JsonNode.Parse(body)!;
    }

    private async Task<(HttpStatusCode Status, string Body)> PostFormAsync(string url, string token, Dictionary<string, string> form)
    {
        using HttpRequestMessage request = new(HttpMethod.Post, url) { Content = new FormUrlEncodedContent(form) };
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);
        using HttpResponseMessage response = await Http.SendAsync(request);
        return (response.StatusCode, await response.Content.ReadAsStringAsync());
    }

    private async Task<string> NewMemberAsync(string root, string token, string name)
    {
        (HttpStatusCode status, string body) = await RequestAsync(HttpMethod.Post, $"{root}/admin/members", token,
            JsonSerializer.Serialize(new { name, role = "user", userType = "creator" }));
        Assert.True((int)status is >= 200 and < 300, $"Making the member '{name}' answered {(int)status}.");
        string generated = JsonDocument.Parse(body).RootElement.GetProperty("password").GetString()!;
        string first = await SignInAsync(root, name, generated);
        (HttpStatusCode changed, _) = await RequestAsync(HttpMethod.Post, $"{root}/rest/auth/password", first,
            JsonSerializer.Serialize(new { currentPassword = generated, newPassword = Password }));
        Assert.True(changed is HttpStatusCode.OK or HttpStatusCode.NoContent, $"Setting '{name}''s password answered {(int)changed}.");
        return await SignInAsync(root, name, Password);
    }

    private async Task<string> SignInAsync(string root, string name, string password)
    {
        using StringContent body = new(JsonSerializer.Serialize(new { name, password }), Encoding.UTF8, "application/json");
        using HttpResponseMessage response = await Http.PostAsync(new Uri($"{root}/rest/auth/login"), body);
        string said = await response.Content.ReadAsStringAsync();
        Assert.True(response.IsSuccessStatusCode, $"Signing in as '{name}' answered {(int)response.StatusCode}.");
        return JsonDocument.Parse(said).RootElement.GetProperty("token").GetString()!;
    }
}
