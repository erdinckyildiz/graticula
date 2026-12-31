using System;
using System.Collections.Generic;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using System.Threading.Tasks;
using Xunit;

namespace Graticula.Conformance.Tests;

/// <summary>
/// OAuth 2.0 authorization code with PKCE, end to end against a running server — ADR-076.
/// </summary>
/// <remarks>
/// <para>
/// <b>Driven the way a browser drives it</b>: the authorize page is fetched, its form token and cookie
/// are carried back, the redirect is read rather than followed, and the code is exchanged with the
/// verifier. What a real client does with the result is condition 1, measured separately with the
/// Maps SDK; this is the protocol's own contract, including each refusal.
/// </para>
/// </remarks>
[Collection("catalogue walk")]
public sealed partial class OAuthConformanceTests : ArcGisClient
{
    private const string Redirect = "https://app.example/callback";

    /// <summary>
    /// ArcGIS Pro's own sign-in, as Pro sends it: out of band, no PKCE, as <c>arcgisprodesktop</c> to ArcGIS Online and as
    /// <c>arcgispro</c> to an Enterprise portal, which this server is to it (Pro 3.7's window against dev, 2026-12-31).
    /// </summary>
    /// <remarks>
    /// <b>2026-10-16, ADR-076 condition 3.</b> The request is the one Pro's embedded browser recorded opening against
    /// ArcGIS Online. The page signs the person in, the out-of-band page's title carries the code — which is where Pro
    /// reads it — and the code is exchanged for a token without a secret, as Pro has none.
    /// </remarks>
    [Theory]
    [InlineData("arcgisprodesktop", "-1")]
    [InlineData("arcgispro", "129600")]
    public async Task ArcGIS_Pros_own_sign_in_ends_in_a_token(string clientId, string expiration)
    {
        string root = await RequireServerAsync();
        string? user = Environment.GetEnvironmentVariable(UserVariable);
        string? password = Environment.GetEnvironmentVariable(PasswordVariable);
        Assert.False(user is null || password is null, "No administrator credential.");

        using HttpClient browser = new(new HttpClientHandler
        {
            AllowAutoRedirect = false,
            UseCookies = false,
            ServerCertificateCustomValidationCallback = HttpClientHandler.DangerousAcceptAnyServerCertificateValidator,
        });

        const string Oob = "urn:ietf:wg:oauth:2.0:oob";
        string authorize = $"{root}/sharing/rest/oauth2/authorize?client_id={clientId}&expiration={expiration}"
            + "&redirect_uri=urn:ietf:wg:oauth:2.0:oob&response_type=code&sessionName=ArcGISPro_60&locale=en-US";

        using HttpResponseMessage page = await browser.GetAsync(authorize);
        string html = await page.Content.ReadAsStringAsync();
        Assert.True(page.StatusCode == HttpStatusCode.OK, $"Pro's authorize page answered {(int)page.StatusCode}: {html}");

        string formToken = FormToken().Match(html).Groups[1].Value;
        string cookie = page.Headers.GetValues("Set-Cookie").Single(c => c.StartsWith("graticula_oauth_form=", StringComparison.Ordinal)).Split(';')[0];

        string code;

        using (HttpResponseMessage signedIn = await PostFormAsync(browser, $"{root}/sharing/rest/oauth2/signin", cookie,
            [("form_token", formToken), ("client_id", clientId), ("response_type", "code"), ("redirect_uri", Oob),
             ("username", user!), ("password", password!)]))
        {
            Assert.Equal(HttpStatusCode.Redirect, signedIn.StatusCode);

            using HttpResponseMessage approval = await browser.GetAsync(new Uri(new Uri(root), signedIn.Headers.Location!));
            string approved = await approval.Content.ReadAsStringAsync();
            code = Regex.Match(approved, "<title>SUCCESS code=(.*?)</title>").Groups[1].Value;
            Assert.False(string.IsNullOrEmpty(code), $"The out-of-band page carries no code in its title: {approved}");
        }

        JsonElement issued = await TokenAsync(browser, root, ("client_id", clientId), ("grant_type", "authorization_code"),
            ("code", code), ("redirect_uri", Oob), ("f", "json"));

        Assert.True(issued.TryGetProperty("access_token", out JsonElement access), $"Pro's code was not exchanged: {issued}");
        Assert.True(issued.TryGetProperty("refresh_token", out _), $"Pro is given no refresh token: {issued}");

        JsonElement self = await GetWithAsync(browser, $"{root}/sharing/rest/portals/self?f=json", access.GetString()!);
        Assert.Equal(user, self.GetProperty("user").GetProperty("username").GetString());
    }

    [Fact]
    public async Task A_registered_app_signs_a_person_in_and_every_misuse_is_refused()
    {
        string root = await RequireServerAsync();
        string? administrator = await TokenAsync(root);
        string? user = Environment.GetEnvironmentVariable(UserVariable);
        string? password = Environment.GetEnvironmentVariable(PasswordVariable);

        Assert.False(administrator is null || user is null || password is null, "No administrator credential.");

        string clientId = "zz_adr076_" + Guid.NewGuid().ToString("N")[..8];

        (HttpStatusCode registered, string app) = await RequestAsync(
            HttpMethod.Post, $"{root}/admin/oauth/apps", administrator!,
            JsonSerializer.Serialize(new { clientId, title = "ADR-076 probe", redirectUris = new[] { Redirect } }));

        Assert.True(registered == HttpStatusCode.Created, $"Registering an app answered {(int)registered}: {app}");

        using HttpClient browser = new(new HttpClientHandler
        {
            AllowAutoRedirect = false,
            UseCookies = false,
            ServerCertificateCustomValidationCallback = HttpClientHandler.DangerousAcceptAnyServerCertificateValidator,
        });

        try
        {
            // ---- an unregistered redirect is shown, never followed ----
            using (HttpResponseMessage elsewhere = await browser.GetAsync(Authorize(root, clientId, "https://evil.example/cb", "x")))
            {
                Assert.Equal(HttpStatusCode.BadRequest, elsewhere.StatusCode);
                Assert.Null(elsewhere.Headers.Location);
            }

            // ---- the sign-in page, with its form token and its cookie ----
            string verifier = Base64Url(RandomNumberGenerator.GetBytes(32));
            string challenge = Base64Url(SHA256.HashData(Encoding.ASCII.GetBytes(verifier)));

            (string formToken, string cookie, string page) = await SignInPageAsync(browser, Authorize(root, clientId, Redirect, challenge));

            Assert.Contains("ADR-076 probe", page, StringComparison.Ordinal);

            // ---- a post without the cookie is refused: login CSRF ----
            using (HttpResponseMessage forged = await PostFormAsync(browser, $"{root}/sharing/rest/oauth2/signin", cookie: null,
                SignInFields(clientId, challenge, formToken, user!, password!)))
            {
                Assert.Equal(HttpStatusCode.BadRequest, forged.StatusCode);
                Assert.Null(forged.Headers.Location);
            }

            // ---- a wrong password stays on the page, says the one sentence, and issues nothing ----
            (formToken, cookie, _) = await SignInPageAsync(browser, Authorize(root, clientId, Redirect, challenge));

            using (HttpResponseMessage wrong = await PostFormAsync(browser, $"{root}/sharing/rest/oauth2/signin", cookie,
                SignInFields(clientId, challenge, formToken, user!, password + "-not")))
            {
                Assert.Equal(HttpStatusCode.Unauthorized, wrong.StatusCode);
                string again = await wrong.Content.ReadAsStringAsync();
                Assert.Contains("The name or password is incorrect.", again, StringComparison.Ordinal);
                Assert.Matches("<input id=\"password\"[^>]* autofocus>", again); // the name is kept, so the password is typed next
            }

            // ---- the right one: a redirect to the registered address, with the code and the state ----
            (formToken, cookie, _) = await SignInPageAsync(browser, Authorize(root, clientId, Redirect, challenge));

            string code;

            using (HttpResponseMessage signedIn = await PostFormAsync(browser, $"{root}/sharing/rest/oauth2/signin", cookie,
                SignInFields(clientId, challenge, formToken, user!, password!)))
            {
                Assert.Equal(HttpStatusCode.Redirect, signedIn.StatusCode);

                Uri back = signedIn.Headers.Location!;
                Assert.StartsWith(Redirect + "?", back.ToString(), StringComparison.Ordinal);

                Dictionary<string, string> query = Query(back);
                Assert.Equal("state-76", query["state"]);
                code = query["code"];
            }

            // ---- the wrong verifier is refused, and the code is spent by it ----
            JsonElement badVerifier = await TokenAsync(browser, root, ("client_id", clientId), ("grant_type", "authorization_code"),
                ("code", code), ("redirect_uri", Redirect), ("code_verifier", Base64Url(RandomNumberGenerator.GetBytes(32))));

            Assert.Equal("invalid_grant", badVerifier.GetProperty("error").GetProperty("error").GetString());

            // <b>A code is spent by its first exchange, verified or not.</b> So a fresh sign-in is needed —
            // which is the behaviour to want: a guessed verifier gets one attempt per code.
            (formToken, cookie, _) = await SignInPageAsync(browser, Authorize(root, clientId, Redirect, challenge));

            using (HttpResponseMessage again = await PostFormAsync(browser, $"{root}/sharing/rest/oauth2/signin", cookie,
                SignInFields(clientId, challenge, formToken, user!, password!)))
            {
                code = Query(again.Headers.Location!)["code"];
            }

            JsonElement issued = await TokenAsync(browser, root, ("client_id", clientId), ("grant_type", "authorization_code"),
                ("code", code), ("redirect_uri", Redirect), ("code_verifier", verifier));

            string access = issued.GetProperty("access_token").GetString()!;
            string refresh = issued.GetProperty("refresh_token").GetString()!;

            Assert.Equal(user, issued.GetProperty("username").GetString());
            Assert.InRange(issued.GetProperty("expires_in").GetInt64(), 60, 30 * 60);
            Assert.True(issued.GetProperty("refresh_token_expires_in").GetInt64() > 24 * 3600);

            // ---- the access token opens the portal as that person ----
            JsonElement self = await GetWithAsync(browser, $"{root}/sharing/rest/portals/self?f=json", access);
            Assert.Equal(user, self.GetProperty("user").GetProperty("username").GetString());

            // ---- and it does not open the native administration API (Q-154) ----
            using (HttpRequestMessage admin = new(HttpMethod.Get, $"{root}/admin/oauth/apps"))
            {
                admin.Headers.Authorization = new AuthenticationHeaderValue("Bearer", access);
                using HttpResponseMessage refused = await browser.SendAsync(admin);
                Assert.True((int)refused.StatusCode is 401 or 403, $"An OAuth access token opened /admin: {(int)refused.StatusCode}");
            }

            // ---- a refresh token issues a new access token ----
            JsonElement refreshed = await TokenAsync(browser, root, ("client_id", clientId), ("grant_type", "refresh_token"), ("refresh_token", refresh));
            Assert.NotEqual(access, refreshed.GetProperty("access_token").GetString());
            Assert.False(refreshed.TryGetProperty("refresh_token", out _));

            // ---- the code a second time: refused, and its refresh token revoked with it ----
            JsonElement replay = await TokenAsync(browser, root, ("client_id", clientId), ("grant_type", "authorization_code"),
                ("code", code), ("redirect_uri", Redirect), ("code_verifier", verifier));

            Assert.Equal("invalid_grant", replay.GetProperty("error").GetProperty("error").GetString());

            JsonElement dead = await TokenAsync(browser, root, ("client_id", clientId), ("grant_type", "refresh_token"), ("refresh_token", refresh));
            Assert.Equal("invalid_grant", dead.GetProperty("error").GetProperty("error").GetString());

            // ---- what the Maps SDK actually sends: the other prefix, and its page's own query ----
            // Measured 2026-09-16 driving the SDK 4.30: it opens /sharing/oauth2/authorize, not
            // /sharing/rest/oauth2/authorize, and sends the page it is on — query and all — as the
            // redirect. Both have to be accepted, and the path and origin still have to match.
            using (HttpResponseMessage sdkShaped = await browser.GetAsync(
                Authorize(root, clientId, Redirect + "?portal=x&appId=y", challenge).Replace("/sharing/rest/oauth2/", "/sharing/oauth2/", StringComparison.Ordinal)))
            {
                Assert.Equal(HttpStatusCode.OK, sdkShaped.StatusCode);
            }

            using (HttpResponseMessage otherPath = await browser.GetAsync(Authorize(root, clientId, "https://app.example/callback/elsewhere", challenge)))
            {
                Assert.Equal(HttpStatusCode.BadRequest, otherPath.StatusCode);
                Assert.Null(otherPath.Headers.Location);
            }

            // ---- the implicit grant is sent back to the app, refused ----
            using (HttpResponseMessage implicitGrant = await browser.GetAsync(
                $"{root}/sharing/rest/oauth2/authorize?client_id={clientId}&response_type=token&redirect_uri={Uri.EscapeDataString(Redirect)}"))
            {
                Assert.Equal(HttpStatusCode.Redirect, implicitGrant.StatusCode);
                Assert.Equal("unsupported_response_type", Query(implicitGrant.Headers.Location!)["error"]);
            }
        }
        finally
        {
            await RequestAsync(HttpMethod.Delete, $"{root}/admin/oauth/apps/{clientId}", administrator!, json: null);
        }
    }

    /// <summary>
    /// The ArcGIS API for Python's own sign-in: <c>pythonapi</c>, out of band, the page's <c>oAuthInfo</c> and its
    /// <c>oauth_state</c> posted alone to <c>/sharing/oauth2/signin</c> — owner decision 2026-10-15, Q-170.
    /// </summary>
    /// <remarks>
    /// <b>Walked as arcgis 2.4.3's <c>_init_token_auth_handshake</c> walks it</b>: no hidden field of the form is sent
    /// back, only the state, the name and the password; the code is read from the out-of-band page's title; a refusal
    /// is read from <c>oAuthInfo.messages</c>.
    /// </remarks>
    [Fact]
    public async Task The_python_api_signs_in_with_a_password_through_the_page_state()
    {
        string root = await RequireServerAsync();
        string? user = Environment.GetEnvironmentVariable(UserVariable);
        string? password = Environment.GetEnvironmentVariable(PasswordVariable);
        Assert.False(user is null || password is null, "No administrator credential.");

        using HttpClient browser = new(new HttpClientHandler
        {
            AllowAutoRedirect = false,
            UseCookies = false,
            ServerCertificateCustomValidationCallback = HttpClientHandler.DangerousAcceptAnyServerCertificateValidator,
        });

        string authorize = $"{root}/sharing/rest/oauth2/authorize?response_type=code&client_id=pythonapi"
            + "&redirect_uri=urn%3Aietf%3Awg%3Aoauth%3A2.0%3Aoob&state=py&expiration=20160&allow_verification=false";

        async Task<(string State, string Cookie)> PageAsync()
        {
            using HttpResponseMessage response = await browser.GetAsync(authorize);
            string page = await response.Content.ReadAsStringAsync();
            Assert.True(response.StatusCode == HttpStatusCode.OK, $"pythonapi's authorize page answered {(int)response.StatusCode}: {page}");
            string cookie = response.Headers.GetValues("Set-Cookie").Single(c => c.StartsWith("graticula_oauth_form=", StringComparison.Ordinal));
            Assert.Contains("path=/sharing;", cookie + ";", StringComparison.OrdinalIgnoreCase);
            return (Info(page).GetProperty("oauth_state").GetString()!, cookie.Split(';')[0]);
        }

        (string Key, string Value)[] Fields(string state, string secret) =>
            [("oauth_state", state), ("authorize", "true"), ("username", user!), ("password", secret)];

        // ---- without the cookie the state is not enough ----
        (string state, string cookie) = await PageAsync();
        using (HttpResponseMessage forged = await PostFormAsync(browser, $"{root}/sharing/oauth2/signin", null, Fields(state, password!)))
        {
            Assert.Equal(HttpStatusCode.BadRequest, forged.StatusCode);
        }

        // ---- a wrong password is said in oAuthInfo.messages ----
        (state, cookie) = await PageAsync();
        using (HttpResponseMessage wrong = await PostFormAsync(browser, $"{root}/sharing/oauth2/signin", cookie, Fields(state, password + "-not")))
        {
            string said = await wrong.Content.ReadAsStringAsync();
            Assert.Contains("Invalid username or password.",
                string.Join("|", Info(said).GetProperty("messages").EnumerateArray().Select(m => m.GetString())), StringComparison.Ordinal);
        }

        // ---- the right one: to the out-of-band page, whose title carries the code ----
        (state, cookie) = await PageAsync();
        string code;

        using (HttpResponseMessage signedIn = await PostFormAsync(browser, $"{root}/sharing/oauth2/signin", cookie, Fields(state, password!)))
        {
            Assert.Equal(HttpStatusCode.Redirect, signedIn.StatusCode);
            using HttpResponseMessage approval = await browser.GetAsync(new Uri(new Uri(root), signedIn.Headers.Location!));
            string page = await approval.Content.ReadAsStringAsync();
            code = Regex.Match(page, "<title>SUCCESS code=(.*?)</title>").Groups[1].Value;
            Assert.False(string.IsNullOrEmpty(code), $"The out-of-band page carries no code: {page}");

            // The API reads oAuthInfo from the answer to its sign-in as well, and fails on a page without one.
            Assert.Equal(JsonValueKind.Object, Info(page).ValueKind);
        }

        JsonElement token = await TokenAsync(browser, root, ("grant_type", "authorization_code"), ("code", code),
            ("redirect_uri", "urn:ietf:wg:oauth:2.0:oob"), ("client_id", "pythonapi"), ("expiration", "20160"));
        Assert.True(token.TryGetProperty("access_token", out JsonElement access) && access.GetString() is { Length: > 0 },
            $"Exchanging pythonapi's code answered {token}");
    }

    /// <summary>
    /// Field Maps signs in at the /studio portal address the way its browser does: the page's form is posted where its
    /// <c>action</c> says, resolved against the page, with the cookies a browser keeps by path.
    /// </summary>
    /// <remarks>
    /// <b>2026-11-08, on an emulator.</b> From 2026-10-31 the form's cookie was kept for <c>/studio/sharing</c> while the
    /// form posted to <c>/sharing/rest/oauth2/signin</c>, so no browser sent the cookie back and every sign-in at
    /// <c>/studio</c> was refused <i>This sign-in form has expired</i>. Every test of the form posted to an address it
    /// wrote itself and attached the cookie by hand, so none of them could see where the page sent the browser.
    /// </remarks>
    [Fact]
    public async Task Field_Maps_signs_in_at_the_studio_address_through_the_form_its_browser_posts()
    {
        string root = await RequireServerAsync();
        string? user = Environment.GetEnvironmentVariable(UserVariable);
        string? password = Environment.GetEnvironmentVariable(PasswordVariable);
        Assert.False(user is null || password is null, "No administrator credential.");

        using HttpClient browser = new(new HttpClientHandler
        {
            AllowAutoRedirect = false,
            CookieContainer = new CookieContainer(),
            ServerCertificateCustomValidationCallback = HttpClientHandler.DangerousAcceptAnyServerCertificateValidator,
        });

        const string FieldMaps = "arcgis-fieldmaps://auth/";
        string verifier = Base64Url(RandomNumberGenerator.GetBytes(32));
        string challenge = Base64Url(SHA256.HashData(Encoding.ASCII.GetBytes(verifier)));
        Uri authorize = new($"{root}/studio/sharing/rest/oauth2/authorize?client_id=fieldmaps&response_type=code"
            + $"&redirect_uri={Uri.EscapeDataString(FieldMaps)}&code_challenge={challenge}&code_challenge_method=S256");

        using HttpResponseMessage page = await browser.GetAsync(authorize);
        string html = await page.Content.ReadAsStringAsync();
        Assert.True(page.StatusCode == HttpStatusCode.OK, $"Field Maps' authorize page under /studio answered {(int)page.StatusCode}: {html}");

        Match form = Regex.Match(html, "<form method=\"post\" action=\"([^\"]+)\">(.*?)</form>", RegexOptions.Singleline);
        Assert.True(form.Success, "The sign-in page has no form.");
        Uri action = new(authorize, WebUtility.HtmlDecode(form.Groups[1].Value));

        List<KeyValuePair<string, string>> fields = [.. Regex.Matches(form.Groups[2].Value, "<input type=\"hidden\" name=\"([^\"]+)\" value=\"([^\"]*)\">")
            .Select(m => new KeyValuePair<string, string>(m.Groups[1].Value, WebUtility.HtmlDecode(m.Groups[2].Value)))];
        fields.Add(new("username", user!));
        fields.Add(new("password", password!));

        using HttpResponseMessage signedIn = await browser.PostAsync(action, new FormUrlEncodedContent(fields));
        string said = signedIn.StatusCode == HttpStatusCode.Redirect ? string.Empty : await signedIn.Content.ReadAsStringAsync();
        Assert.True(signedIn.StatusCode == HttpStatusCode.Redirect,
            $"The form posted to {action.AbsolutePath} answered {(int)signedIn.StatusCode}, so Field Maps' browser stays on the "
            + $"page: {Regex.Match(said, "<p>(.*?)</p>").Groups[1].Value}");

        string back = signedIn.Headers.Location!.OriginalString;
        Assert.StartsWith(FieldMaps, back, StringComparison.Ordinal);
        string code = Query(new Uri(back))["code"];

        JsonElement issued = await TokenAsync(browser, $"{root}/studio", ("client_id", "fieldmaps"), ("grant_type", "authorization_code"),
            ("code", code), ("redirect_uri", FieldMaps), ("code_verifier", verifier), ("f", "json"));
        Assert.True(issued.TryGetProperty("access_token", out JsonElement access), $"Field Maps' code was not exchanged under /studio: {issued}");

        // What Field Maps asks next, and reads anything but `valid: true` from as "Access to this application has been
        // blocked" — the 404 it got until 2026-11-08 signed the person straight back out.
        string validate = $"{root}/studio/sharing/rest/oauth2/validateAppAccess?f=json";
        JsonElement allowed = await GetWithAsync(browser, $"{validate}&client_id=fieldmaps", access.GetString()!);
        Assert.True(allowed.TryGetProperty("valid", out JsonElement valid) && valid.GetBoolean(), $"validateAppAccess answered {allowed}");
        Assert.False(allowed.GetProperty("viewOnlyUserTypeApp").GetBoolean());

        JsonElement unknown = await GetWithAsync(browser, $"{validate}&client_id=no-such-app", access.GetString()!);
        Assert.Equal(400, unknown.GetProperty("error").GetProperty("code").GetInt32());

        using HttpResponseMessage anonymous = await browser.GetAsync($"{validate}&client_id=fieldmaps");
        JsonElement challenged = JsonDocument.Parse(await anonymous.Content.ReadAsStringAsync()).RootElement;
        Assert.Equal(499, challenged.GetProperty("error").GetProperty("code").GetInt32());
    }

    /// <summary>The RustGIS extension and the QGIS plugin ship registered, at any port of 127.0.0.1 and nowhere else — ADR-391, ADR-393.</summary>
    [Theory]
    [InlineData("graticula-rustgis", "http://127.0.0.1:54321/", true)]
    [InlineData("graticula-rustgis", "http://localhost:54321/", false)]
    [InlineData("graticula-rustgis", "http://127.0.0.1:54321/elsewhere", false)]
    [InlineData("graticula-rustgis", "https://127.0.0.1:54321/", false)]
    [InlineData("graticula-rustgis", "http://192.0.2.1/", false)]
    [InlineData("graticula-qgis", "http://127.0.0.1:7071/", true)]
    [InlineData("graticula-qgis", "http://localhost:7071/", false)]
    public async Task A_desktop_extension_is_answered_at_this_machine_only(string app, string redirect, bool admitted)
    {
        string root = await RequireServerAsync();
        using HttpClient browser = new(new HttpClientHandler
        {
            AllowAutoRedirect = false,
            ServerCertificateCustomValidationCallback = HttpClientHandler.DangerousAcceptAnyServerCertificateValidator,
        });

        using HttpResponseMessage page = await browser.GetAsync(
            $"{root}/sharing/rest/oauth2/authorize?client_id={app}&response_type=code"
            + $"&redirect_uri={Uri.EscapeDataString(redirect)}&code_challenge={new string('x', 43)}&code_challenge_method=S256");

        Assert.Equal(admitted ? HttpStatusCode.OK : HttpStatusCode.BadRequest, page.StatusCode);
    }

    /// <summary>The <c>oAuthInfo</c> a page carries, as the Python API finds it.</summary>
    /// <remarks>
    /// <b>By the API's own expression, not by the assignment's name</b>: arcgis 2.4.3 takes the first <c>{</c> in the
    /// page to the last <c>}</c> on that line — <c>re.search(r"\{.*\}", page, re.MULTILINE)</c> — and parses it. Read by
    /// name, as this did until 2026-10-31, the test passed while every password sign-in through the API failed,
    /// because the page's inline style came first on the same line (ADR-204 condition 3).
    /// </remarks>
    private static JsonElement Info(string page)
    {
        Match found = Regex.Match(page, @"\{.*\}");
        Assert.True(found.Success, $"The page carries no oAuthInfo: {page}");

        try
        {
            return JsonDocument.Parse(found.Value).RootElement.Clone();
        }
        catch (JsonException)
        {
            Assert.Fail($"The first braces of the page are not oAuthInfo, so the ArcGIS API for Python cannot read it: {found.Value[..Math.Min(200, found.Value.Length)]}");
            throw;
        }
    }

    private static string Authorize(string root, string clientId, string redirect, string challenge) =>
        $"{root}/sharing/rest/oauth2/authorize?client_id={Uri.EscapeDataString(clientId)}&response_type=code"
        + $"&redirect_uri={Uri.EscapeDataString(redirect)}&state=state-76"
        + $"&code_challenge={challenge}&code_challenge_method=S256";

    private static (string Key, string Value)[] SignInFields(string clientId, string challenge, string formToken, string user, string password) =>
    [
        ("form_token", formToken), ("client_id", clientId), ("response_type", "code"), ("redirect_uri", Redirect),
        ("state", "state-76"), ("code_challenge", challenge), ("code_challenge_method", "S256"),
        ("username", user), ("password", password),
    ];

    private static async Task<(string FormToken, string Cookie, string Page)> SignInPageAsync(
        HttpClient browser, string url, string formTarget = "https://app.example")
    {
        using HttpResponseMessage response = await browser.GetAsync(url);
        string page = await response.Content.ReadAsStringAsync();

        Assert.True(response.StatusCode == HttpStatusCode.OK, $"The authorize page answered {(int)response.StatusCode}: {page}");

        // <b>No script may run on it</b>, and its form may post only here and to the one registered redirect.
        string policy = response.Headers.GetValues("Content-Security-Policy").Single();
        Assert.Contains("form-action 'self' " + formTarget, policy, StringComparison.Ordinal);
        Assert.DoesNotContain("script-src", policy, StringComparison.Ordinal);
        // The one script element is data — `oAuthInfo`, for the ArcGIS API for Python (Q-170) — typed so no browser runs it.
        Assert.DoesNotMatch("<script(?![^>]*type=\"application/json\")", page);

        string token = FormToken().Match(page).Groups[1].Value;
        string cookie = response.Headers.GetValues("Set-Cookie").Single(c => c.StartsWith("graticula_oauth_form=", StringComparison.Ordinal));

        Assert.Contains("samesite=strict", cookie, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("httponly", cookie, StringComparison.OrdinalIgnoreCase);

        return (token, cookie.Split(';')[0], page);
    }

    /// <summary>
    /// <b>What ArcGIS Field Maps asks after it signs in, in the shapes ArcGIS answers with</b> (ADR-077 condition 5,
    /// 2026-11-08). Both answered 404 until then: the server's <c>/rest/self</c>, whose shape was measured on Esri's
    /// sample server, and <c>community/users/{name}/userLicenseType</c>, whose shape is Esri's REST reference.
    /// </summary>
    [Fact]
    public async Task Field_Maps_learns_who_it_signed_in_as_and_the_licence_that_carries()
    {
        string root = await RequireServerAsync();
        string? user = Environment.GetEnvironmentVariable(UserVariable);
        Assert.False(user is null, "No administrator credential.");
        string token = await ArcGisClient.TokenAsync(root) ?? throw new InvalidOperationException("No token.");

        using HttpClient client = new(new HttpClientHandler
        {
            ServerCertificateCustomValidationCallback = HttpClientHandler.DangerousAcceptAnyServerCertificateValidator,
        });

        using (HttpResponseMessage anonymous = await client.GetAsync($"{root}/rest/self?f=json"))
        {
            Assert.Equal(HttpStatusCode.OK, anonymous.StatusCode);
            JsonElement nobody = JsonDocument.Parse(await anonymous.Content.ReadAsStringAsync()).RootElement;
            Assert.Equal(JsonValueKind.Object, nobody.GetProperty("user").ValueKind);
            Assert.Empty(nobody.GetProperty("user").EnumerateObject());
        }

        JsonElement self = (await GetWithAsync(client, $"{root}/rest/self?f=json", token)).GetProperty("user");
        Assert.Equal(user, self.GetProperty("username").GetString(), ignoreCase: true);
        Assert.Equal("User", self.GetProperty("privilege").GetString());
        Assert.Equal(JsonValueKind.Array, self.GetProperty("roles").ValueKind);

        JsonElement licence = await GetWithAsync(client, $"{root}/sharing/rest/community/users/{Uri.EscapeDataString(user!)}/userLicenseType?f=json", token);
        JsonElement profile = await GetWithAsync(client, $"{root}/sharing/rest/community/users/{Uri.EscapeDataString(user!)}?f=json", token);
        Assert.Equal(profile.GetProperty("userLicenseTypeId").GetString(), licence.GetProperty("id").GetString());
        Assert.False(string.IsNullOrEmpty(licence.GetProperty("name").GetString()));
        Assert.NotEmpty(licence.GetProperty("apps").EnumerateArray());
        Assert.Equal(JsonValueKind.Array, licence.GetProperty("extensions").ValueKind);

        // `userLicensedItems` only when asked for, as a real portal answers, and Field Maps among them.
        JsonElement plain = await GetWithAsync(client, $"{root}/sharing/rest/community/self?f=json", token);
        Assert.False(plain.TryGetProperty("userLicensedItems", out _));
        JsonElement asked = await GetWithAsync(client, $"{root}/sharing/rest/community/self?f=json&returnUserLicensedItems=true", token);
        Assert.Equal(user, asked.GetProperty("username").GetString(), ignoreCase: true);
        Assert.Contains(asked.GetProperty("userLicensedItems").EnumerateArray(), i =>
            i.GetProperty("itemId").GetString()!.Length == 32
            && i.GetProperty("entitlements").EnumerateArray().Any(e => e.GetString() == "fieldmaps"));

        // Another member's licence is not the caller's to read, as a portal's user resource is not.
        JsonElement other = await GetWithAsync(client, $"{root}/sharing/rest/community/users/zz-nobody-{Guid.NewGuid():N}/userLicenseType?f=json", token);
        Assert.True(other.TryGetProperty("error", out _), "Another user's licence was answered.");
    }

    private static async Task<HttpResponseMessage> PostFormAsync(HttpClient browser, string url, string? cookie, (string Key, string Value)[] fields)
    {
        HttpRequestMessage request = new(HttpMethod.Post, url)
        {
            Content = new FormUrlEncodedContent(fields.Select(f => new KeyValuePair<string, string>(f.Key, f.Value))),
        };

        if (cookie is not null)
        {
            request.Headers.Add("Cookie", cookie);
        }

        return await browser.SendAsync(request);
    }

    private static async Task<JsonElement> TokenAsync(HttpClient browser, string root, params (string Key, string Value)[] fields)
    {
        using HttpResponseMessage response = await PostFormAsync(browser, $"{root}/sharing/rest/oauth2/token", null, fields);
        return JsonDocument.Parse(await response.Content.ReadAsStringAsync()).RootElement.Clone();
    }

    private static async Task<JsonElement> GetWithAsync(HttpClient browser, string url, string token)
    {
        using HttpRequestMessage request = new(HttpMethod.Get, url);
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);

        using HttpResponseMessage response = await browser.SendAsync(request);
        return JsonDocument.Parse(await response.Content.ReadAsStringAsync()).RootElement.Clone();
    }

    private static Dictionary<string, string> Query(Uri uri) =>
        uri.Query.TrimStart('?').Split('&', StringSplitOptions.RemoveEmptyEntries)
            .Select(pair => pair.Split('=', 2))
            .ToDictionary(p => Uri.UnescapeDataString(p[0]), p => p.Length > 1 ? Uri.UnescapeDataString(p[1]) : string.Empty);

    private static string Base64Url(byte[] bytes) =>
        Convert.ToBase64String(bytes).TrimEnd('=').Replace('+', '-').Replace('/', '_');

    [GeneratedRegex("name=\"form_token\" value=\"([^\"]+)\"")]
    private static partial Regex FormToken();
}
