using System;
using System.Net;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;
using System.Threading.Tasks;
using Xunit;

namespace Graticula.Conformance.Tests;

/// <summary>
/// ADR-350 condition 2: one organisation sets a theme, and the stylesheet the other's pages load is still empty. The
/// stylesheet is public, so it is the address asked, and not a member, that says whose it is.
/// </summary>
[Collection("server settings")]
public sealed class AnOrganisationsThemeIsItsOwnTests : ArcGisClient
{
    private string _root = string.Empty;

    private async Task<(HttpStatusCode Status, string Text)> SendAsync(
        HttpMethod method, string path, string? host = null, string? token = null, object? json = null)
    {
        using HttpRequestMessage request = new(method, $"{_root}{path}");
        request.Headers.Host = host;
        request.Headers.Authorization = token is null ? null : new AuthenticationHeaderValue("Bearer", token);
        request.Content = json is null ? null : JsonContent.Create(json);

        using HttpResponseMessage response = await Http.SendAsync(request);
        return (response.StatusCode, await response.Content.ReadAsStringAsync());
    }

    private async Task<string> SignedInAsync(string name, string issued, string host)
    {
        static string Token(string text) => JsonDocument.Parse(text).RootElement.GetProperty("token").GetString()!;
        string first = Token((await SendAsync(HttpMethod.Post, "/rest/auth/login", host, json: new { name, password = issued })).Text);
        string own = "Own-" + Guid.NewGuid().ToString("N");
        await SendAsync(HttpMethod.Post, "/rest/auth/password", host, first, new { currentPassword = issued, newPassword = own });
        return Token((await SendAsync(HttpMethod.Post, "/rest/auth/login", host, json: new { name, password = own })).Text);
    }

    [Fact]
    public async Task One_organisations_theme_is_not_drawn_on_anothers_pages()
    {
        _root = await RequireServerAsync();
        string admin = await TokenAsync(_root) ?? throw new InvalidOperationException("No administrator credential.");
        string run = Guid.NewGuid().ToString("N")[..6];
        string themed = $"tha{run}", plain = $"thb{run}";
        string? password = null;

        try
        {
            foreach (string key in new[] { themed, plain })
            {
                (HttpStatusCode made, string text) = await SendAsync(HttpMethod.Post, "/admin/tenants", token: admin, json: new
                {
                    key, name = $"Theme {key}", hosts = new[] { $"{key}.localhost" }, administrator = $"{key}admin",
                });

                if (made == HttpStatusCode.Conflict && text.Contains("superuser", StringComparison.Ordinal))
                {
                    return;
                }

                Assert.True(made == HttpStatusCode.Created, $"Making an organisation answered {(int)made}.");
                password ??= JsonDocument.Parse(text).RootElement.GetProperty("administrator").GetProperty("password").GetString();
            }

            string before = (await SendAsync(HttpMethod.Get, "/studio/org-theme.css")).Text;
            string theirs = await SignedInAsync($"{themed}admin", password!, $"{themed}.localhost");
            Assert.Equal(HttpStatusCode.OK,
                (await SendAsync(HttpMethod.Put, "/admin/settings/theme", $"{themed}.localhost", theirs, new { palette = "forest" })).Status);

            string own = (await SendAsync(HttpMethod.Get, "/studio/org-theme.css", $"{themed}.localhost")).Text;
            Assert.Contains("--org-bar: #172924", own, StringComparison.Ordinal);

            (HttpStatusCode status, string other) = await SendAsync(HttpMethod.Get, "/studio/org-theme.css", $"{plain}.localhost");
            Assert.Equal(HttpStatusCode.OK, status);
            Assert.DoesNotContain("{", other, StringComparison.Ordinal);

            // The deployment's own organisation is a third, and reads as it did.
            Assert.Equal(before, (await SendAsync(HttpMethod.Get, "/studio/org-theme.css")).Text);
        }
        finally
        {
            foreach (string key in new[] { themed, plain })
            {
                await SendAsync(HttpMethod.Delete, $"/admin/tenants/{key}?purge=true", token: admin);
            }
        }
    }
}
