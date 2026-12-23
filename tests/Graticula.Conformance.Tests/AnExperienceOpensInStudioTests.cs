using System;
using System.Collections.Generic;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Text.Json.Nodes;
using System.Threading.Tasks;
using Xunit;

namespace Graticula.Conformance.Tests;

/// <summary>
/// A Web Experience item opens in Studio — ADR-361: the draft and the published configuration are kept where ArcGIS
/// keeps them (docs/research/web-experience-format.md §1), the page that draws one is served, and ArcGIS's address for
/// an experience lands on it.
/// </summary>
/// <remarks>
/// The runtime itself is tested headless (tests/studio-js/experience-core.test.js); what is tested here is what a server
/// has to keep true for it: the draft as the resource `config/config.json`, replaced by `updateResources`, and the
/// published configuration as the item's data, each answered as it was given.
/// </remarks>
[Collection("catalogue walk")]
// Reads the browser's files from the server: CI runs it for a change to nothing else (ADR-365).
[Trait("Reads", "Web")]
public sealed class AnExperienceOpensInStudioTests : ArcGisClient
{
    private static readonly JsonNode Config = JsonNode.Parse("""
        {
          "pages": { "page_0": { "id": "page_0", "mode": "FIT_WINDOW", "type": "NORMAL", "layout": { "LARGE": "layout_0" }, "isDefault": true } },
          "layouts": { "layout_0": { "type": "FIXED", "order": ["0"], "content": { "0": { "type": "WIDGET", "widgetId": "widget_1",
            "bbox": { "left": "10%", "top": "10%", "width": "40%", "height": "20%" } } } } },
          "widgets": { "widget_1": { "id": "widget_1", "uri": "widgets/common/text/", "version": "1.17.0", "config": { "text": "<p>Hello</p>" } } },
          "exbVersion": "1.17.0", "mainSizeMode": "LARGE", "theme": "themes/default/", "template": "blankfullscreen",
          "views": {}, "sections": {}, "dialogs": {}, "messageConfigs": {}, "widgetsManifest": {}, "forBuilderAttributes": { "lockLayout": false }
        }
        """)!;

    private async Task<(int Status, string Body)> SendAsync(HttpMethod method, string url, string token, IEnumerable<KeyValuePair<string, string>>? form = null)
    {
        using HttpRequestMessage request = new(method, url);
        if (form is not null) request.Content = new FormUrlEncodedContent(form);
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);
        using HttpResponseMessage response = await Http.SendAsync(request);
        return ((int)response.StatusCode, await response.Content.ReadAsStringAsync());
    }

    private async Task<JsonNode?> PostAsync(string root, string token, string path, params (string Key, string Value)[] form)
    {
        (int status, string body) = await SendAsync(HttpMethod.Post, $"{root}{path}", token,
            Array.ConvertAll(form, f => new KeyValuePair<string, string>(f.Key, f.Value)));
        Assert.True(status is >= 200 and < 300, $"{path} answered {status}: {body}");
        JsonNode? parsed = JsonNode.Parse(body);
        Assert.True(parsed?["error"] is null, $"{path} refused: {body}");
        return parsed;
    }

    private async Task<JsonNode?> GetJsonAsync(string root, string token, string path)
    {
        (int status, string body) = await SendAsync(HttpMethod.Get, $"{root}{path}", token);
        Assert.True(status is >= 200 and < 300, $"{path} answered {status}: {body}");
        return JsonNode.Parse(body);
    }

    [Fact]
    public async Task A_draft_is_kept_as_a_resource_and_publishing_makes_it_the_items_data()
    {
        string root = await RequireServerAsync();
        string? token = await TokenAsync(root);
        Assert.False(token is null, "No administrator credential; set the suite's user and password.");
        string user = Environment.GetEnvironmentVariable(UserVariable) ?? "root";

        string tag = Guid.NewGuid().ToString("N")[..8];
        JsonNode? made = await PostAsync(root, token!, $"/sharing/rest/content/users/{user}/addItem",
            ("f", "json"), ("type", "Web Experience"), ("title", $"zz experience {tag}"),
            ("typeKeywords", "EXB Experience,JavaScript,Ready To Use,status: Draft,version:1.17.0,Web Application,Web Experience,Web Mapping Application,Web Page,Web Site"),
            ("text", """{"__not_publish":true}"""));
        string id = made!["id"]!.GetValue<string>();

        try
        {
            // Unpublished: the data says so, and the draft is a resource.
            JsonNode? data = await GetJsonAsync(root, token!, $"/sharing/rest/content/items/{id}/data?f=json");
            Assert.True(data?["__not_publish"]?.GetValue<bool>() == true, "An unpublished experience's data should be {\"__not_publish\":true}.");

            await PostAsync(root, token!, $"/sharing/rest/content/users/{user}/items/{id}/addResources",
                ("f", "json"), ("resourcesPrefix", "config"), ("fileName", "config.json"), ("text", Config.ToJsonString()));
            Assert.True(JsonNode.DeepEquals(Config, await GetJsonAsync(root, token!, $"/sharing/rest/content/items/{id}/resources/config/config.json")),
                "The draft did not come back as it was given.");

            // A later save replaces the draft.
            JsonNode changed = Config.DeepClone();
            changed["widgets"]!["widget_1"]!["config"]!["text"] = "<p>Changed</p>";
            await PostAsync(root, token!, $"/sharing/rest/content/users/{user}/items/{id}/updateResources",
                ("f", "json"), ("resourcesPrefix", "config"), ("fileName", "config.json"), ("text", changed.ToJsonString()));
            Assert.True(JsonNode.DeepEquals(changed, await GetJsonAsync(root, token!, $"/sharing/rest/content/items/{id}/resources/config/config.json")),
                "updateResources did not replace the draft.");

            // Publishing: the configuration as the item's data, and the keywords that say so.
            await PostAsync(root, token!, $"/sharing/rest/content/users/{user}/items/{id}/update",
                ("f", "json"), ("text", changed.ToJsonString()),
                ("typeKeywords", "EXB Experience,JavaScript,publishVersion:1.17.0,Ready To Use,status: Published,version:1.17.0,Web Application,Web Experience,Web Mapping Application,Web Page,Web Site"));
            Assert.True(JsonNode.DeepEquals(changed, await GetJsonAsync(root, token!, $"/sharing/rest/content/items/{id}/data?f=json")),
                "The published configuration is not the item's data.");
            JsonNode? item = await GetJsonAsync(root, token!, $"/sharing/rest/content/items/{id}?f=json");
            Assert.Contains("status: Published", item!["typeKeywords"]!.AsArray().Select(k => k!.GetValue<string>()));
        }
        finally
        {
            await PostAsync(root, token!, $"/sharing/rest/content/users/{user}/items/{id}/delete", ("f", "json"));
        }
    }

    [Fact]
    public async Task The_runtime_page_is_served_and_ArcGIS_s_address_for_an_experience_lands_on_it()
    {
        string page = await GetHtmlAsync("/studio/experience.html?id=0123456789abcdef0123456789abcdef");
        Assert.Contains("experience-core.js", page, StringComparison.Ordinal);
        Assert.Contains("data-dashboard-embed", page, StringComparison.Ordinal);

        string root = await RequireServerAsync();
        using HttpClientHandler handler = new()
        {
            AllowAutoRedirect = false,
            ServerCertificateCustomValidationCallback = HttpClientHandler.DangerousAcceptAnyServerCertificateValidator,
        };
        using HttpClient client = new(handler);

        using HttpResponseMessage response = await client.GetAsync(new Uri($"{root}/apps/experiencebuilder/experience/?id=0123456789abcdef0123456789abcdef"));
        Assert.Equal(HttpStatusCode.Redirect, response.StatusCode);
        Assert.Equal("/studio/experience.html?id=0123456789abcdef0123456789abcdef", response.Headers.Location?.OriginalString);

        using HttpResponseMessage draft = await client.GetAsync(new Uri($"{root}/apps/experiencebuilder/experience?id=0123456789abcdef0123456789abcdef&draft=true"));
        Assert.Equal("/studio/experience.html?id=0123456789abcdef0123456789abcdef&draft=true", draft.Headers.Location?.OriginalString);

        using HttpResponseMessage odd = await client.GetAsync(new Uri($"{root}/apps/experiencebuilder/experience/?id=not%20an%20id"));
        Assert.Equal(HttpStatusCode.NotFound, odd.StatusCode);
    }
}
