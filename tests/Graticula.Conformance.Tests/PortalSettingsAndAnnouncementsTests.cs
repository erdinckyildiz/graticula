using System;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Text.Json;
using System.Threading.Tasks;
using Xunit;

namespace Graticula.Conformance.Tests;

/// <summary>
/// ADR-382: <c>portals/self/settings</c> as the ArcGIS API for Python reads it and sends it back whole, the script every page
/// loads, and who may read <c>/portaladmin/system/announcements</c>.
/// </summary>
[Collection("catalogue walk")]
public sealed class PortalSettingsAndAnnouncementsTests : ArcGisClient
{
    private const string Settings = "/sharing/rest/portals/self/settings";

    private async Task<(HttpStatusCode Status, string Text)> SendAsync(HttpMethod method, string path, bool anonymous, params (string Key, string Value)[] fields)
    {
        string root = await RequireServerAsync();
        using HttpRequestMessage request = new(method, $"{root}{path}");

        if (!anonymous)
        {
            request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", await TokenAsync(root));
        }

        if (method == HttpMethod.Post)
        {
            request.Content = new FormUrlEncodedContent(fields.ToDictionary(f => f.Key, f => f.Value));
        }

        using HttpResponseMessage response = await Http.SendAsync(request);
        return (response.StatusCode, await response.Content.ReadAsStringAsync());
    }

    private static bool Refused(string text) => JsonDocument.Parse(text).RootElement.TryGetProperty("error", out _);

    [Fact]
    public async Task The_settings_are_read_by_anybody_and_come_back_as_they_were_sent()
    {
        (_, string before) = await SendAsync(HttpMethod.Get, $"{Settings}?f=json", anonymous: true);
        (string, string)[] whole = [.. JsonDocument.Parse(before).RootElement.EnumerateObject().Select(p => (p.Name, p.Value.GetRawText())), ("f", "json"), ("culture", "en")];

        try
        {
            (_, string sent) = await SendAsync(HttpMethod.Post, $"{Settings}/update", anonymous: false, ("f", "json"),
                ("informationalBanner", """{"text":"Test </script> system","bgColor":"#fff4ce","fontColor":"black","enabled":true}"""));
            Assert.Contains("\"success\":true", sent, StringComparison.Ordinal);

            (_, string now) = await SendAsync(HttpMethod.Get, $"{Settings}?f=json", anonymous: true);
            Assert.Equal("Test </script> system", JsonDocument.Parse(now).RootElement.GetProperty("informationalBanner").GetProperty("text").GetString());

            (HttpStatusCode status, string script) = await SendAsync(HttpMethod.Get, "/studio/org-notices.js", anonymous: true);
            Assert.Equal(HttpStatusCode.OK, status);
            Assert.Contains("GraticulaNotices.show(", script, StringComparison.Ordinal);
            Assert.DoesNotContain("</script>", script, StringComparison.Ordinal);
        }
        finally
        {
            (_, string back) = await SendAsync(HttpMethod.Post, $"{Settings}/update", anonymous: false, whole);
            Assert.Contains("\"success\":true", back, StringComparison.Ordinal);
        }

        (_, string after) = await SendAsync(HttpMethod.Get, $"{Settings}?f=json", anonymous: true);
        Assert.Equal(before, after);
    }

    [Fact]
    public async Task A_setting_this_portal_does_not_have_is_refused_and_so_is_somebody_who_may_not()
    {
        (_, string unknown) = await SendAsync(HttpMethod.Post, $"{Settings}/update", anonymous: false, ("f", "json"), ("mcpEnabled", "true"));
        Assert.Contains("mcpEnabled", unknown, StringComparison.Ordinal);
        Assert.True(Refused(unknown), unknown);

        (_, string anonymous) = await SendAsync(HttpMethod.Post, $"{Settings}/update", anonymous: true, ("f", "json"), ("informationalBanner", "{}"));
        Assert.True(Refused(anonymous), anonymous);
    }

    [Fact]
    public async Task Announcements_are_an_administrators()
    {
        (_, string text) = await SendAsync(HttpMethod.Get, "/portaladmin/system/announcements?f=json", anonymous: false);
        Assert.Equal(JsonValueKind.Array, JsonDocument.Parse(text).RootElement.GetProperty("announcements").ValueKind);

        (_, string anonymous) = await SendAsync(HttpMethod.Get, "/portaladmin/system/announcements?f=json", anonymous: true);
        Assert.True(Refused(anonymous), anonymous);

        (HttpStatusCode status, _) = await SendAsync(HttpMethod.Post, "/portaladmin/system/announcements/nosuch/dismiss", anonymous: false, ("f", "json"));
        Assert.Equal(HttpStatusCode.NotFound, status);
    }
}
