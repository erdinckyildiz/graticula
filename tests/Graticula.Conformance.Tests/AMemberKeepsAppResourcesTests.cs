using System;
using System.Collections.Generic;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Text.Json;
using System.Threading.Tasks;
using Xunit;

namespace Graticula.Conformance.Tests;

/// <summary>
/// A member keeps files for the apps they use — Portal's user app resources — and the two other requests Experience
/// Builder Developer Edition makes on every load are refused in ArcGIS's words rather than 404 — ADR-321 §5.7, D-504.
/// </summary>
public sealed class AMemberKeepsAppResourcesTests : ArcGisClient
{
    private async Task<(HttpStatusCode Status, string Body)> SendAsync(
        string root, HttpMethod method, string path, string? token, HttpContent? content = null)
    {
        using HttpRequestMessage request = new(method, new Uri(root + path)) { Content = content };

        if (token is not null)
        {
            request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);
        }

        using HttpResponseMessage response = await Http.SendAsync(request);
        return (response.StatusCode, await response.Content.ReadAsStringAsync());
    }

    private static int? ErrorCode(string body) =>
        JsonDocument.Parse(body).RootElement.TryGetProperty("error", out JsonElement error) ? error.GetProperty("code").GetInt32() : null;

    [Fact]
    public async Task A_member_adds_lists_reads_and_removes_an_app_resource_and_nobody_else_sees_it()
    {
        string root = await RequireServerAsync();
        string token = await TokenAsync(root) ?? throw new InvalidOperationException(
            $"{UserVariable} and {PasswordVariable} are not set, so this test FAILS rather than skips.");
        string user = Environment.GetEnvironmentVariable(UserVariable)!;
        string key = $"zz_settings_{Guid.NewGuid():N}.json";
        string users = $"/sharing/rest/community/users/{Uri.EscapeDataString(user)}";

        try
        {
            (HttpStatusCode added, string addBody) = await SendAsync(root, HttpMethod.Post, $"{users}/addResource", token,
                new FormUrlEncodedContent(new Dictionary<string, string>
                {
                    ["key"] = key, ["text"] = "{\"theme\":\"dark\"}", ["clientId"] = "experienceBuilder", ["f"] = "json",
                }));
            Assert.True(added == HttpStatusCode.OK && addBody.Contains("\"success\":true", StringComparison.Ordinal), addBody);

            // The listing, as the builder asks it: POST to resources/ with its slash.
            (HttpStatusCode listed, string listBody) = await SendAsync(root, HttpMethod.Post, $"{users}/resources/", token,
                new FormUrlEncodedContent(new Dictionary<string, string> { ["f"] = "json", ["num"] = "100" }));
            Assert.Equal(HttpStatusCode.OK, listed);
            JsonElement entry = JsonDocument.Parse(listBody).RootElement.GetProperty("userResources").EnumerateArray()
                .Single(r => r.GetProperty("key").GetString() == key);
            Assert.Equal("experienceBuilder", entry.GetProperty("clientId").GetString());
            Assert.Equal("userappprivate", entry.GetProperty("access").GetString());
            Assert.Equal(16, entry.GetProperty("size").GetInt64());

            (HttpStatusCode read, string readBody) = await SendAsync(root, HttpMethod.Get, $"{users}/resources/{key}", token);
            Assert.Equal(HttpStatusCode.OK, read);
            Assert.Equal("{\"theme\":\"dark\"}", readBody);

            // Nobody else: anonymous is told what ArcGIS Online tells it, and never the file.
            (HttpStatusCode stranger, string strangerBody) = await SendAsync(root, HttpMethod.Get, $"{users}/resources/{key}", null);
            Assert.DoesNotContain("dark", strangerBody, StringComparison.Ordinal);
            Assert.True(stranger is HttpStatusCode.OK or HttpStatusCode.Unauthorized or HttpStatusCode.Forbidden, strangerBody);
            (_, string anonymousList) = await SendAsync(root, HttpMethod.Get, $"{users}/resources?f=json", null);
            Assert.Equal(403, ErrorCode(anonymousList));

            // A resource anybody may read is an item's, and is refused here by name.
            (_, string publicBody) = await SendAsync(root, HttpMethod.Post, $"{users}/addResource", token,
                new FormUrlEncodedContent(new Dictionary<string, string> { ["key"] = "p.json", ["text"] = "{}", ["access"] = "public" }));
            Assert.Equal(400, ErrorCode(publicBody));

            (HttpStatusCode removed, string removeBody) = await SendAsync(root, HttpMethod.Post, $"{users}/removeResource", token,
                new FormUrlEncodedContent(new Dictionary<string, string> { ["key"] = key, ["f"] = "json" }));
            Assert.True(removed == HttpStatusCode.OK && removeBody.Contains("\"success\":true", StringComparison.Ordinal), removeBody);

            (_, string gone) = await SendAsync(root, HttpMethod.Get, $"{users}/resources/{key}", token);
            Assert.Equal(404, ErrorCode(gone));
        }
        finally
        {
            await SendAsync(root, HttpMethod.Post, $"{users}/removeResource", token,
                new FormUrlEncodedContent(new Dictionary<string, string> { ["key"] = key }));
        }
    }

    [Fact]
    public async Task PlatformSelf_and_exchangeToken_are_refused_in_arcgis_words_not_404()
    {
        string root = await RequireServerAsync();

        (HttpStatusCode platform, string platformBody) = await SendAsync(root, HttpMethod.Post, "/sharing/rest/oauth2/platformSelf?f=json", null);
        Assert.Equal(HttpStatusCode.OK, platform);
        Assert.Equal(403, ErrorCode(platformBody));

        (HttpStatusCode noClient, string noClientBody) = await SendAsync(root, HttpMethod.Post, "/sharing/rest/oauth2/exchangeToken", null,
            new FormUrlEncodedContent(new Dictionary<string, string> { ["f"] = "json" }));
        Assert.Equal(HttpStatusCode.OK, noClient);
        Assert.Contains("client_id not specified", noClientBody, StringComparison.Ordinal);

        // With the session's good token, as the builder sends it: refused with the reason, never 498.
        string token = await TokenAsync(root) ?? throw new InvalidOperationException(
            $"{UserVariable} and {PasswordVariable} are not set, so this test FAILS rather than skips.");
        (HttpStatusCode exchanged, string exchangedBody) = await SendAsync(root, HttpMethod.Post, "/sharing/rest/oauth2/exchangeToken", null,
            new FormUrlEncodedContent(new Dictionary<string, string> { ["f"] = "json", ["client_id"] = "experienceBuilder", ["token"] = token }));
        Assert.Equal(HttpStatusCode.OK, exchanged);
        Assert.Equal(400, ErrorCode(exchangedBody));
    }
}
