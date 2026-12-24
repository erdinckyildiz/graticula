using System;
using System.IO;
using System.Net;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Threading.Tasks;
using Xunit;

namespace Graticula.Conformance.Tests;

/// <summary>
/// A Dashboard item opens in Studio — ADR-320: the JSON the runtime reads and the designer saves goes through the
/// portal's own doors whole, the page that draws it is served, and ArcGIS's address for a dashboard lands on it.
/// </summary>
/// <remarks>
/// The runtime itself is tested headless (tests/studio-js/dashboard-core.test.js); what is tested here is what a server
/// has to keep true for it: `addItem` and the item's `update` — the designer's save — keep every widget, action and
/// layout element of this project's own fixture, and `/data` answers it as it was given.
/// </remarks>
[Collection("catalogue walk")]
// Reads the browser's files from the server: CI runs it for a change to nothing else (ADR-365).
[Trait("Reads", "Web")]
public sealed class ADashboardOpensInStudioTests : ArcGisClient
{
    private static string StudioFixture(string name)
    {
        // Copied beside the assembly by the project file; else above it, or above the working directory.
        string beside = Path.Combine(AppContext.BaseDirectory, "studio-js-fixtures", name);
        if (File.Exists(beside)) return File.ReadAllText(beside);

        string? Find(string? at)
        {
            while (at is not null && !File.Exists(Path.Combine(at, "tests", "studio-js", "fixtures", name)))
            {
                at = Path.GetDirectoryName(at);
            }

            return at;
        }

        string? at = Find(AppContext.BaseDirectory) ?? Find(Directory.GetCurrentDirectory());
        Assert.False(at is null, $"tests/studio-js/fixtures/{name} was not found above {AppContext.BaseDirectory} or the working directory.");
        return File.ReadAllText(Path.Combine(at!, "tests", "studio-js", "fixtures", name));
    }

    private async Task<JsonNode?> PostFormAsync(string root, string token, string path, params (string Key, string Value)[] form)
    {
        using HttpRequestMessage request = new(HttpMethod.Post, $"{root}{path}")
        {
            Content = new FormUrlEncodedContent(Array.ConvertAll(form, f => new System.Collections.Generic.KeyValuePair<string, string>(f.Key, f.Value))),
        };
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);
        using HttpResponseMessage response = await Http.SendAsync(request);
        string body = await response.Content.ReadAsStringAsync();
        Assert.True(response.IsSuccessStatusCode, $"{path} answered {(int)response.StatusCode}: {body}");
        JsonNode? parsed = JsonNode.Parse(body);
        Assert.True(parsed?["error"] is null, $"{path} refused: {body}");
        return parsed;
    }

    private async Task<JsonNode?> GetDataAsync(string root, string token, string id)
    {
        using HttpRequestMessage request = new(HttpMethod.Get, $"{root}/sharing/rest/content/items/{id}/data?f=json");
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);
        using HttpResponseMessage response = await Http.SendAsync(request);
        string body = await response.Content.ReadAsStringAsync();
        Assert.True(response.IsSuccessStatusCode, $"/data answered {(int)response.StatusCode}: {body}");
        return JsonNode.Parse(body);
    }

    [Theory]
    [InlineData("dashboard-current.json")]
    [InlineData("dashboard-classic.json")]
    public async Task A_dashboards_JSON_survives_addItem_update_and_data_whole(string fixture)
    {
        string root = await RequireServerAsync();
        string? token = await TokenAsync(root);
        Assert.False(token is null, "No administrator credential; set the suite's user and password.");
        string user = Environment.GetEnvironmentVariable(UserVariable) ?? "root";

        JsonNode given = JsonNode.Parse(StudioFixture(fixture))!;
        string tag = Guid.NewGuid().ToString("N")[..8];
        JsonNode? made = await PostFormAsync(root, token!, $"/sharing/rest/content/users/{user}/addItem",
            ("f", "json"), ("type", "Dashboard"), ("title", $"zz dashboard {tag}"),
            ("typeKeywords", "Dashboard,Operations Dashboard,ArcGIS Dashboards"), ("text", given.ToJsonString()));
        string id = made!["id"]!.GetValue<string>();

        try
        {
            Assert.True(JsonNode.DeepEquals(given, await GetDataAsync(root, token!, id)), "/data did not answer the JSON addItem was given.");

            // The designer's save: the whole JSON through the item's own update.
            JsonNode changed = given.DeepClone();
            changed["designedHere"] = JsonValue.Create(true);
            await PostFormAsync(root, token!, $"/sharing/rest/content/users/{user}/items/{id}/update", ("f", "json"), ("text", changed.ToJsonString()));
            Assert.True(JsonNode.DeepEquals(changed, await GetDataAsync(root, token!, id)), "/data did not answer the JSON update was given.");
        }
        finally
        {
            await PostFormAsync(root, token!, $"/sharing/rest/content/users/{user}/items/{id}/delete", ("f", "json"));
        }
    }

    [Fact]
    public async Task The_runtime_page_is_served_and_ArcGIS_s_address_for_a_dashboard_lands_on_it()
    {
        string page = await GetHtmlAsync("/studio/dashboard.html?id=0123456789abcdef0123456789abcdef");
        Assert.Contains("dashboard-core.js", page, StringComparison.Ordinal);
        Assert.Contains("dashboard-designer.js", page, StringComparison.Ordinal);

        string root = await RequireServerAsync();
        using HttpClientHandler handler = new()
        {
            AllowAutoRedirect = false,
            ServerCertificateCustomValidationCallback = HttpClientHandler.DangerousAcceptAnyServerCertificateValidator,
        };
        using HttpClient client = new(handler);

        using HttpResponseMessage response = await client.GetAsync(new Uri($"{root}/apps/dashboards/0123456789abcdef0123456789abcdef"));
        Assert.Equal(HttpStatusCode.Redirect, response.StatusCode);
        Assert.Equal("/studio/dashboard.html?id=0123456789abcdef0123456789abcdef", response.Headers.Location?.OriginalString);

        using HttpResponseMessage odd = await client.GetAsync(new Uri($"{root}/apps/dashboards/not%20an%20id"));
        Assert.Equal(HttpStatusCode.NotFound, odd.StatusCode);
    }
}
