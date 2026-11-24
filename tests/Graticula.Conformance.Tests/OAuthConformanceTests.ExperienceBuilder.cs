using System;
using System.Collections.Generic;
using System.Net;
using System.Net.Http;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Threading.Tasks;
using Xunit;

namespace Graticula.Conformance.Tests;

/// <summary>
/// Experience Builder Developer Edition's sign-in, as 1.17 sends it — ADR-321.
/// </summary>
public sealed partial class OAuthConformanceTests
{
    /// <summary>What Esri's install guide tells a customer to register, on a host of the test's own.</summary>
    private const string ExbFolder = "https://exb.example:3001/";

    private static readonly string[] NoSlash = ["https://app.example/cb"];

    /// <summary>
    /// Registered as Esri's guide says, signed in from the page the builder sends, and asked about
    /// <c>experienceBuilder</c> afterwards — ADR-321 §5.1 and §5.2.
    /// </summary>
    /// <remarks>
    /// <b>The redirect is the one Developer Edition 1.17 sent</b> (measured 2026-11-24): its callback page under the
    /// registered folder, with a query of its own. Before §5.1 the authorize page refused it, so a customer who followed
    /// the guide could not sign in. Before §5.2 the builder, signed in, said the account could not create content.
    /// </remarks>
    [Fact]
    public async Task Experience_Builder_signs_in_below_the_folder_it_was_registered_with()
    {
        string root = await RequireServerAsync();
        string? administrator = await TokenAsync(root);
        string? user = Environment.GetEnvironmentVariable(UserVariable);
        string? password = Environment.GetEnvironmentVariable(PasswordVariable);

        Assert.False(administrator is null || user is null || password is null, "No administrator credential.");

        string clientId = "zz_adr321_" + Guid.NewGuid().ToString("N")[..8];
        string callback = ExbFolder + "jimu-core/oauth-callback.html?clientId=" + clientId
            + "&portal=" + Uri.EscapeDataString(root + "/sharing/rest") + "&isDevEdition=true&enablePkce=true";

        (HttpStatusCode registered, string app) = await RequestAsync(
            HttpMethod.Post, $"{root}/admin/oauth/apps", administrator!,
            JsonSerializer.Serialize(new { clientId, title = "ADR-321 probe", redirectUris = new[] { ExbFolder } }));

        Assert.True(registered == HttpStatusCode.Created, $"Registering an app answered {(int)registered}: {app}");

        using HttpClient browser = new(new HttpClientHandler
        {
            AllowAutoRedirect = false,
            UseCookies = false,
            ServerCertificateCustomValidationCallback = HttpClientHandler.DangerousAcceptAnyServerCertificateValidator,
        });

        try
        {
            // ---- what must still be refused: out of the folder, another port, a scheme, a lookalike host ----
            foreach (string elsewhere in (string[])[
                         ExbFolder + "a/../../elsewhere",
                         ExbFolder + "%2e%2e/elsewhere",
                         ExbFolder + "a%2f..%2felsewhere",
                         ExbFolder + "a\\..\\elsewhere",
                         ExbFolder + "page#fragment",
                         "https://exb.example:3002/jimu-core/oauth-callback.html",
                         "http://exb.example:3001/jimu-core/oauth-callback.html",
                         "https://exb.example.evil:3001/jimu-core/oauth-callback.html",
                         "https://exb.example:3001@evil.example/jimu-core/oauth-callback.html"])
            {
                using HttpResponseMessage refused = await browser.GetAsync(Authorize(root, clientId, elsewhere, "x"));
                // A refused redirect is shown as a page and never followed (OAuth 2.0 §4.1.2.1).
                Assert.True(refused.StatusCode == HttpStatusCode.BadRequest && refused.Headers.Location is null,
                    $"'{elsewhere}' was accepted as a redirect below '{ExbFolder}': {(int)refused.StatusCode}");
            }

            // ---- the builder's own callback: the page, a code back at it, and the code exchanged ----
            string verifier = Base64Url(RandomNumberGenerator.GetBytes(32));
            string challenge = Base64Url(SHA256.HashData(Encoding.ASCII.GetBytes(verifier)));

            (string formToken, string cookie, string page) = await SignInPageAsync(browser, Authorize(root, clientId, callback, challenge), "https://exb.example:3001");
            Assert.Contains("ADR-321 probe", page, StringComparison.Ordinal);

            string code;

            using (HttpResponseMessage signedIn = await PostFormAsync(browser, $"{root}/sharing/rest/oauth2/signin", cookie,
                [
                    ("form_token", formToken), ("client_id", clientId), ("response_type", "code"), ("redirect_uri", callback),
                    ("state", "state-76"), ("code_challenge", challenge), ("code_challenge_method", "S256"),
                    ("username", user!), ("password", password!),
                ]))
            {
                Assert.Equal(HttpStatusCode.Redirect, signedIn.StatusCode);
                Uri back = signedIn.Headers.Location!;
                Assert.StartsWith(callback + "&", back.ToString(), StringComparison.Ordinal);
                code = Query(back)["code"];
            }

            JsonElement issued = await TokenAsync(browser, root, ("client_id", clientId), ("grant_type", "authorization_code"),
                ("code", code), ("redirect_uri", callback), ("code_verifier", verifier));
            Assert.True(issued.TryGetProperty("access_token", out JsonElement access), $"The builder's code was not exchanged: {issued}");

            // ---- and what the builder asks next, about Experience Builder's own name rather than its registration ----
            JsonElement allowed = await GetWithAsync(
                browser, $"{root}/sharing/rest/oauth2/validateAppAccess?f=json&client_id=experienceBuilder", access.GetString()!);
            Assert.True(allowed.TryGetProperty("valid", out JsonElement valid) && valid.GetBoolean(),
                $"validateAppAccess for experienceBuilder answered {allowed}, and the builder stops at 'requires an ArcGIS "
                + "organization account with a user type that includes privileges to create content'.");

            JsonElement unknown = await GetWithAsync(
                browser, $"{root}/sharing/rest/oauth2/validateAppAccess?f=json&client_id=experienceBuilderX", access.GetString()!);
            Assert.Equal(400, unknown.GetProperty("error").GetProperty("code").GetInt32());
        }
        finally
        {
            await RequestAsync(HttpMethod.Delete, $"{root}/admin/oauth/apps/{clientId}", administrator!, json: null);
        }
    }

    /// <summary>
    /// A registered address without the trailing slash still admits only itself — ADR-321 §5.1's boundary.
    /// </summary>
    [Fact]
    public async Task A_redirect_registered_without_a_slash_admits_no_path_below_it()
    {
        string root = await RequireServerAsync();
        string? administrator = await TokenAsync(root);
        Assert.False(administrator is null, "No administrator credential.");

        string clientId = "zz_adr321b_" + Guid.NewGuid().ToString("N")[..8];

        (HttpStatusCode registered, string app) = await RequestAsync(
            HttpMethod.Post, $"{root}/admin/oauth/apps", administrator!,
            JsonSerializer.Serialize(new { clientId, title = "ADR-321 boundary", redirectUris = NoSlash }));
        Assert.True(registered == HttpStatusCode.Created, $"Registering an app answered {(int)registered}: {app}");

        using HttpClient browser = new(new HttpClientHandler
        {
            AllowAutoRedirect = false,
            ServerCertificateCustomValidationCallback = HttpClientHandler.DangerousAcceptAnyServerCertificateValidator,
        });

        try
        {
            string challenge = Base64Url(SHA256.HashData(Encoding.ASCII.GetBytes(Base64Url(RandomNumberGenerator.GetBytes(32)))));
            Dictionary<string, HttpStatusCode> expected = new()
            {
                ["https://app.example/cb"] = HttpStatusCode.OK,
                ["https://app.example/cb?x=1"] = HttpStatusCode.OK,
                ["https://app.example/cb/x"] = HttpStatusCode.BadRequest,
                ["https://app.example/cbx"] = HttpStatusCode.BadRequest,
            };

            foreach ((string redirect, HttpStatusCode status) in expected)
            {
                using HttpResponseMessage answer = await browser.GetAsync(Authorize(root, clientId, redirect, challenge));
                Assert.True(answer.StatusCode == status, $"'{redirect}' answered {(int)answer.StatusCode}, not {(int)status}.");
            }
        }
        finally
        {
            await RequestAsync(HttpMethod.Delete, $"{root}/admin/oauth/apps/{clientId}", administrator!, json: null);
        }
    }
}
