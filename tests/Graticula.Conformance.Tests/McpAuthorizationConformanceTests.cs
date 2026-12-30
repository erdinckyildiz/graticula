using System;
using System.Collections.Generic;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using System.Threading.Tasks;
using Xunit;

namespace Graticula.Conformance.Tests;

/// <summary>
/// A remote MCP connector signing in through the MCP 2025-11-25 authorization flow, headlessly and end to end — ADR-342:
/// discovery from a 401, registration, authorize with PKCE and <c>resource</c>, the code exchange, a call to <c>/mcp</c>
/// with the token, refresh rotation, and each refusal the specification or the threat notes require.
/// </summary>
/// <remarks>
/// <para>
/// <b>Driven the way a connector is</b>: nothing is configured by hand but what an administrator would switch on, and the
/// browser's part is played by a client that reads the sign-in page's form token and cookie. Every test sets the switches it
/// needs and puts them back as they were, so the order does not matter. What a real client (Claude Code) does is condition 4
/// of the ADR and is measured separately.
/// </para>
/// </remarks>
[Collection("catalogue walk")]
public sealed class McpAuthorizationConformanceTests : ArcGisClient
{
    private const string Callback = "https://claude.ai/api/mcp/auth_callback";

    private static readonly string[] OnlyS256 = ["S256"];
    private static readonly string[] CodeAndRefresh = ["authorization_code", "refresh_token"];
    private static readonly string[] CodeOnly = ["code"];

    private sealed record Switches(bool Enabled, bool Edit, bool Admin, bool SignIn, bool Dynamic, bool Metadata);

    private static HttpClient Browser() => new(new HttpClientHandler
    {
        AllowAutoRedirect = false,
        UseCookies = false,
        ServerCertificateCustomValidationCallback = HttpClientHandler.DangerousAcceptAnyServerCertificateValidator,
    });

    private async Task<Func<Task>> SetAsync(string root, string admin, Switches wanted)
    {
        (HttpStatusCode read, string before) = await RequestAsync(HttpMethod.Get, $"{root}/admin/settings/mcp", admin, null);
        Assert.True(read == HttpStatusCode.OK, $"Reading the MCP setting answered {(int)read}: {before}");
        JsonNode was = JsonNode.Parse(before)!;

        (HttpStatusCode status, string body) = await RequestAsync(HttpMethod.Put, $"{root}/admin/settings/mcp", admin, JsonSerializer.Serialize(new
        {
            enabled = wanted.Enabled,
            edit = wanted.Edit,
            admin = wanted.Admin,
            signIn = wanted.SignIn,
            registerDynamic = wanted.Dynamic,
            registerMetadata = wanted.Metadata,
        }));
        Assert.True(status == HttpStatusCode.OK, $"Setting MCP answered {(int)status}: {body}");

        return async () => await RequestAsync(HttpMethod.Put, $"{root}/admin/settings/mcp", admin, JsonSerializer.Serialize(new
        {
            enabled = was["enabled"]!.GetValue<bool>(),
            edit = was["edit"]!.GetValue<bool>(),
            admin = was["admin"]!.GetValue<bool>(),
            signIn = was["signIn"]!.GetValue<bool>(),
            registerDynamic = was["registerDynamic"]!.GetValue<bool>(),
            registerMetadata = was["registerMetadata"]!.GetValue<bool>(),
        }));
    }

    private async Task<(HttpStatusCode Status, string Body)> PostFormAsync(string url, string token, Dictionary<string, string> form)
    {
        using HttpRequestMessage request = new(HttpMethod.Post, url) { Content = new FormUrlEncodedContent(form) };
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);
        using HttpResponseMessage response = await Http.SendAsync(request);
        return (response.StatusCode, await response.Content.ReadAsStringAsync());
    }

    private static string Base64Url(byte[] bytes) => Convert.ToBase64String(bytes).TrimEnd('=').Replace('+', '-').Replace('/', '_');

    private static (string Verifier, string Challenge) Pkce()
    {
        string verifier = Base64Url(RandomNumberGenerator.GetBytes(32));
        return (verifier, Base64Url(SHA256.HashData(Encoding.ASCII.GetBytes(verifier))));
    }

    private static Dictionary<string, string> Query(Uri uri) =>
        uri.Query.TrimStart('?').Split('&', StringSplitOptions.RemoveEmptyEntries)
            .Select(p => p.Split('=', 2))
            .ToDictionary(p => Uri.UnescapeDataString(p[0]), p => Uri.UnescapeDataString(p.Length > 1 ? p[1] : string.Empty));

    private static string AuthorizeUrl(
        string root, string clientId, string redirect, string? challenge, string? method = "S256", string? resource = "default", string state = "st-342")
    {
        List<string> parts =
        [
            $"client_id={Uri.EscapeDataString(clientId)}",
            "response_type=code",
            $"redirect_uri={Uri.EscapeDataString(redirect)}",
            $"state={state}",
            "scope=mcp",
        ];

        if (challenge is not null)
        {
            parts.Add($"code_challenge={challenge}");
        }

        if (method is not null)
        {
            parts.Add($"code_challenge_method={method}");
        }

        if (resource is not null)
        {
            parts.Add($"resource={Uri.EscapeDataString(resource == "default" ? root + "/mcp" : resource)}");
        }

        return $"{root}/sharing/rest/oauth2/authorize?{string.Join('&', parts)}";
    }

    /// <summary>Opens the authorize address, signs the person in on the page it shows, and returns the redirect it ends in.</summary>
    private static async Task<(HttpStatusCode Status, Uri? Back, string Page)> SignInThroughAsync(
        HttpClient browser, string root, string authorize, string clientId, string redirect, string? challenge, string? resource, string user, string password)
    {
        using HttpResponseMessage page = await browser.GetAsync(authorize);
        string html = await page.Content.ReadAsStringAsync();

        if (page.StatusCode != HttpStatusCode.OK)
        {
            return (page.StatusCode, page.Headers.Location, html);
        }

        string formToken = Regex.Match(html, "name=\"form_token\" value=\"([^\"]+)\"").Groups[1].Value;
        string cookie = page.Headers.GetValues("Set-Cookie").Single(c => c.StartsWith("graticula_oauth_form=", StringComparison.Ordinal)).Split(';')[0];

        List<KeyValuePair<string, string>> fields =
        [
            new("form_token", formToken), new("client_id", clientId), new("response_type", "code"), new("redirect_uri", redirect),
            new("state", "st-342"), new("username", user), new("password", password),
        ];

        if (challenge is not null)
        {
            fields.Add(new("code_challenge", challenge));
            fields.Add(new("code_challenge_method", "S256"));
        }

        if (resource is not null)
        {
            fields.Add(new("resource", resource));
            fields.Add(new("scope", "mcp"));
        }

        using HttpRequestMessage post = new(HttpMethod.Post, $"{root}/sharing/rest/oauth2/signin") { Content = new FormUrlEncodedContent(fields) };
        post.Headers.Add("Cookie", cookie);
        using HttpResponseMessage answer = await browser.SendAsync(post);

        return (answer.StatusCode, answer.Headers.Location, html);
    }

    private static async Task<(HttpStatusCode Status, JsonObject Body)> TokenEndpointAsync(HttpClient browser, string root, params (string, string)[] fields)
    {
        using HttpResponseMessage response = await browser.PostAsync(
            $"{root}/sharing/rest/oauth2/token",
            new FormUrlEncodedContent(fields.Select(f => new KeyValuePair<string, string>(f.Item1, f.Item2))));

        return (response.StatusCode, (JsonNode.Parse(await response.Content.ReadAsStringAsync()) as JsonObject)!);
    }

    private static async Task<(HttpStatusCode Status, JsonObject? Body, HttpResponseMessage Raw)> McpAsync(
        HttpClient browser, string root, string? token, string method, JsonObject? parameters = null)
    {
        JsonObject message = new() { ["jsonrpc"] = "2.0", ["id"] = 1, ["method"] = method };

        if (parameters is not null)
        {
            message["params"] = parameters;
        }

        HttpRequestMessage request = new(HttpMethod.Post, $"{root}/mcp") { Content = new StringContent(message.ToJsonString(), Encoding.UTF8, "application/json") };
        request.Headers.Accept.Add(new MediaTypeWithQualityHeaderValue("application/json"));
        request.Headers.Accept.Add(new MediaTypeWithQualityHeaderValue("text/event-stream"));

        if (token is not null)
        {
            request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);
        }

        HttpResponseMessage response = await browser.SendAsync(request);
        string body = await response.Content.ReadAsStringAsync();

        return (response.StatusCode, body.Length == 0 ? null : JsonNode.Parse(body) as JsonObject, response);
    }

    private static async Task<JsonObject> RegisterAsync(HttpClient browser, string root, string redirect, string name = "Claude (conformance)")
    {
        using HttpResponseMessage response = await browser.PostAsync($"{root}/sharing/rest/oauth2/register", new StringContent(
            JsonSerializer.Serialize(new
            {
                client_name = name,
                redirect_uris = new[] { redirect },
                grant_types = CodeAndRefresh,
                response_types = CodeOnly,
                token_endpoint_auth_method = "none",
            }), Encoding.UTF8, "application/json"));
        string body = await response.Content.ReadAsStringAsync();
        Assert.True(response.StatusCode == HttpStatusCode.Created, $"Registration answered {(int)response.StatusCode}: {body}");

        return (JsonNode.Parse(body) as JsonObject)!;
    }

    /// <summary>POST /rest/auth/session as a page of this server would: the token as the browsing cookie, same-origin.</summary>
    private static async Task<(HttpStatusCode Status, string Body)> ExchangeAsCookieAsync(HttpClient browser, string root, string token)
    {
        using HttpRequestMessage request = new(HttpMethod.Post, $"{root}/rest/auth/session");
        request.Headers.Add("Cookie", $"gis-session={token}");
        request.Headers.Add("Sec-Fetch-Site", "same-origin");
        using HttpResponseMessage response = await browser.SendAsync(request);

        return (response.StatusCode, await response.Content.ReadAsStringAsync());
    }

    // ---------------------------------------------------------------- the flow

    [Fact]
    public async Task A_sign_in_form_with_its_pkce_challenge_taken_out_is_not_believed()
    {
        string root = await RequireServerAsync();
        string admin = await TokenAsync(root) ?? throw new InvalidOperationException("This test signs in.");
        string user = Environment.GetEnvironmentVariable(UserVariable)!;
        string password = Environment.GetEnvironmentVariable(PasswordVariable)!;
        Func<Task> restore = await SetAsync(root, admin, new Switches(true, Edit: false, Admin: false, SignIn: true, Dynamic: true, Metadata: false));
        using HttpClient browser = Browser();

        try
        {
            string clientId = (await RegisterAsync(browser, root, Callback))["client_id"]!.GetValue<string>();
            (_, string challenge) = Pkce();

            // The page is asked for properly; the form posted back has lost its challenge.
            (HttpStatusCode status, Uri? back, _) = await SignInThroughAsync(
                browser, root, AuthorizeUrl(root, clientId, Callback, challenge), clientId, Callback, null, root + "/mcp", user, password);

            Assert.Equal(HttpStatusCode.Redirect, status);
            Assert.Equal("invalid_request", Query(back!)["error"]);
            Assert.False(Query(back!).ContainsKey("code"));
        }
        finally
        {
            await restore();
        }
    }

    [Fact]
    public async Task Only_a_browsing_session_is_exchanged_for_a_token()
    {
        string root = await RequireServerAsync();
        string user = Environment.GetEnvironmentVariable(UserVariable)!;
        string password = Environment.GetEnvironmentVariable(PasswordVariable)!;
        using HttpClient browser = Browser();

        // An ArcGIS token (generateToken) is scoped, and sent as the cookie it is refused rather than widened.
        using HttpResponseMessage generated = await browser.PostAsync($"{root}/sharing/rest/generateToken", new FormUrlEncodedContent(
        [
            new KeyValuePair<string, string>("username", user), new("password", password), new("f", "json"), new("client", "requestip"),
        ]));
        string arcgisToken = (JsonNode.Parse(await generated.Content.ReadAsStringAsync()) as JsonObject)!["token"]!.GetValue<string>();
        (HttpStatusCode scoped, string scopedBody) = await ExchangeAsCookieAsync(browser, root, arcgisToken);
        Assert.Equal(HttpStatusCode.Unauthorized, scoped);
        Assert.DoesNotContain("\"token\"", scopedBody, StringComparison.Ordinal);

        // A browsing session (the cookie the console's sign-in sets) still is.
        using HttpResponseMessage login = await browser.PostAsync($"{root}/rest/auth/login", new StringContent(
            JsonSerializer.Serialize(new { name = user, password }), Encoding.UTF8, "application/json"));
        Assert.Equal(HttpStatusCode.OK, login.StatusCode);
        string cookie = login.Headers.GetValues("Set-Cookie").First(c => c.StartsWith("gis-session=", StringComparison.Ordinal)).Split(';')[0]["gis-session=".Length..];
        (HttpStatusCode browsing, string browsingBody) = await ExchangeAsCookieAsync(browser, root, cookie);
        Assert.True(browsing == HttpStatusCode.OK, browsingBody);
        Assert.Contains("\"token\"", browsingBody, StringComparison.Ordinal);
    }

    [Fact]
    public async Task A_connector_finds_the_server_registers_signs_a_member_in_and_calls_a_tool()
    {
        string root = await RequireServerAsync();
        string admin = await TokenAsync(root) ?? throw new InvalidOperationException("This test signs in.");
        string user = Environment.GetEnvironmentVariable(UserVariable)!;
        string password = Environment.GetEnvironmentVariable(PasswordVariable)!;
        Func<Task> restore = await SetAsync(root, admin, new Switches(true, Edit: true, Admin: true, SignIn: true, Dynamic: true, Metadata: false));
        using HttpClient browser = Browser();

        try
        {
            // ---- 1. A request without a token is answered 401 and says where the metadata is (§Protected Resource Metadata Discovery)
            (HttpStatusCode refused, _, HttpResponseMessage raw) = await McpAsync(browser, root, null, "tools/list");
            Assert.Equal(HttpStatusCode.Unauthorized, refused);
            string challenge = raw.Headers.WwwAuthenticate.ToString();
            Match located = Regex.Match(challenge, "resource_metadata=\"([^\"]+)\"");
            Assert.True(located.Success, $"The 401 names no resource_metadata: {challenge}");
            Assert.Contains("scope=\"mcp\"", challenge, StringComparison.Ordinal);

            // ---- 2. RFC 9728: the resource, and the authorization server that issues tokens for it
            using HttpResponseMessage prmResponse = await browser.GetAsync(located.Groups[1].Value);
            Assert.Equal(HttpStatusCode.OK, prmResponse.StatusCode);
            JsonObject prm = (JsonNode.Parse(await prmResponse.Content.ReadAsStringAsync()) as JsonObject)!;
            Assert.Equal(root + "/mcp", prm["resource"]!.GetValue<string>());
            string issuer = prm["authorization_servers"]![0]!.GetValue<string>();

            // The path-less form a client falls back to answers the same.
            using HttpResponseMessage rootPrm = await browser.GetAsync($"{root}/.well-known/oauth-protected-resource");
            Assert.Equal(HttpStatusCode.OK, rootPrm.StatusCode);

            // ---- 3. RFC 8414: what the authorization server supports; S256 is advertised, as a client must see
            using HttpResponseMessage asResponse = await browser.GetAsync($"{issuer}/.well-known/oauth-authorization-server");
            Assert.Equal(HttpStatusCode.OK, asResponse.StatusCode);
            JsonObject server = (JsonNode.Parse(await asResponse.Content.ReadAsStringAsync()) as JsonObject)!;
            Assert.Equal(issuer, server["issuer"]!.GetValue<string>());
            Assert.Equal(OnlyS256, server["code_challenge_methods_supported"]!.AsArray().Select(n => n!.GetValue<string>()));
            Assert.Contains("none", server["token_endpoint_auth_methods_supported"]!.AsArray().Select(n => n!.GetValue<string>()));
            Assert.NotNull(server["registration_endpoint"]);
            Assert.Null(server["client_id_metadata_document_supported"]);

            // ---- 4. RFC 7591: the client registers itself
            JsonObject client = await RegisterAsync(browser, root, Callback);
            string clientId = client["client_id"]!.GetValue<string>();
            Assert.Equal("none", client["token_endpoint_auth_method"]!.GetValue<string>());
            Assert.Null(client["client_secret"]);

            // ---- 5. authorize with PKCE S256 and resource; the page names the client and where it goes back to
            (string verifier, string challenge256) = Pkce();
            (HttpStatusCode signedIn, Uri? back, string page) = await SignInThroughAsync(
                browser, root, AuthorizeUrl(root, clientId, Callback, challenge256), clientId, Callback, challenge256, root + "/mcp", user, password);
            Assert.Contains("Claude (conformance)", page, StringComparison.Ordinal);
            Assert.Contains("claude.ai", page, StringComparison.Ordinal);
            Assert.Contains("was not set up by an administrator", page, StringComparison.Ordinal);
            Assert.Equal(HttpStatusCode.Redirect, signedIn);
            Assert.StartsWith(Callback + "?", back!.ToString(), StringComparison.Ordinal);
            Dictionary<string, string> returned = Query(back);
            Assert.Equal("st-342", returned["state"]);
            string code = returned["code"];

            // ---- 6. the code is exchanged with the verifier and the resource; the token is for the endpoint
            (HttpStatusCode exchanged, JsonObject token) = await TokenEndpointAsync(browser, root,
                ("grant_type", "authorization_code"), ("client_id", clientId), ("code", code), ("redirect_uri", Callback),
                ("code_verifier", verifier), ("resource", root + "/mcp"));
            Assert.True(exchanged == HttpStatusCode.OK, token.ToJsonString());
            Assert.Equal("Bearer", token["token_type"]!.GetValue<string>());
            Assert.Equal("mcp", token["scope"]!.GetValue<string>());
            Assert.InRange(token["expires_in"]!.GetValue<long>(), 60, 30 * 60);
            string access = token["access_token"]!.GetValue<string>();
            string refresh = token["refresh_token"]!.GetValue<string>();

            // ---- 7. the token opens /mcp as the member who signed in
            (HttpStatusCode called, JsonObject? whoami, HttpResponseMessage rawCall) = await McpAsync(browser, root, access, "tools/call",
                new JsonObject { ["name"] = "whoami", ["arguments"] = new JsonObject() });
            rawCall.Dispose();
            Assert.Equal(HttpStatusCode.OK, called);
            Assert.Contains(user, whoami!["result"]!["content"]![1]!["text"]!.GetValue<string>(), StringComparison.Ordinal);

            (_, JsonObject? listed, HttpResponseMessage rawList) = await McpAsync(browser, root, access, "tools/list");
            rawList.Dispose();
            string[] tools = [.. listed!["result"]!["tools"]!.AsArray().Select(t => t!["name"]!.GetValue<string>())];
            Assert.Contains("apply_edits", tools);
            Assert.DoesNotContain("share_item", tools);
            Assert.DoesNotContain("delete_item", tools);

            // ---- 7b. the connector's token, sent as the browsing cookie, is not exchanged for a wider session (ADR-342 §5.11)
            (HttpStatusCode widened, string widenedBody) = await ExchangeAsCookieAsync(browser, root, access);
            Assert.Equal(HttpStatusCode.Unauthorized, widened);
            Assert.DoesNotContain("\"token\"", widenedBody, StringComparison.Ordinal);

            // ---- 8. the administration tier is on, and the connector's token still runs none of its tools
            (_, JsonObject? adminCall, HttpResponseMessage rawAdmin) = await McpAsync(browser, root, access, "tools/call",
                new JsonObject { ["name"] = "list_data_sources", ["arguments"] = new JsonObject() });
            rawAdmin.Dispose();
            Assert.True(adminCall!["result"]!["isError"]!.GetValue<bool>(), adminCall.ToJsonString());
            Assert.Contains("remote AI connector", adminCall["result"]!["content"]![1]!["text"]!.GetValue<string>(), StringComparison.Ordinal);

            // ---- 8b. making a form is an edit tool, so the connector has it (§5.5); the same address asked for directly stays closed
            (_, JsonObject? formCall, HttpResponseMessage rawForm) = await McpAsync(browser, root, access, "tools/call",
                new JsonObject
                {
                    ["name"] = "create_form",
                    ["arguments"] = new JsonObject
                    {
                        ["title"] = "zz connector form",
                        ["questions"] = new JsonArray(new JsonObject { ["type"] = "text", ["name"] = "species", ["label"] = "Species" }),
                    },
                });
            rawForm.Dispose();
            Assert.False(formCall!["result"]!["isError"]!.GetValue<bool>(), formCall.ToJsonString());
            string formId = JsonNode.Parse(formCall["result"]!["content"]![1]!["text"]!.GetValue<string>())!["id"]!.GetValue<string>();
            (HttpStatusCode directly, _) = await RequestAsync(HttpMethod.Get, $"{root}/admin/forms/{formId}", access, null);
            // 404 for a form the caller may not open, as for one that is not there: the token is nobody at this address.
            Assert.True(directly is HttpStatusCode.Unauthorized or HttpStatusCode.Forbidden or HttpStatusCode.NotFound, $"The connector's token opened /admin/forms: {(int)directly}");
            (_, JsonObject? shareCall, HttpResponseMessage rawShare) = await McpAsync(browser, root, access, "tools/call",
                new JsonObject { ["name"] = "share_item", ["arguments"] = new JsonObject { ["id"] = formId, ["everyone"] = true } });
            rawShare.Dispose();
            Assert.True(shareCall!["result"]!["isError"]!.GetValue<bool>(), shareCall.ToJsonString());
            (HttpStatusCode formDeleted, string formDeletedBody) = await PostFormAsync(
                $"{root}/sharing/rest/content/users/{user}/items/{formId}/delete", admin, new() { ["f"] = "json", ["permanentDelete"] = "true" });
            Assert.True(formDeleted == HttpStatusCode.OK, formDeletedBody);

            // ---- 9. audience: the same token is not a token anywhere else (RFC 8707; §Token Handling)
            using (HttpRequestMessage elsewhere = new(HttpMethod.Get, $"{root}/sharing/rest/portals/self?f=json"))
            {
                elsewhere.Headers.Authorization = new AuthenticationHeaderValue("Bearer", access);
                using HttpResponseMessage portal = await browser.SendAsync(elsewhere);
                string said = await portal.Content.ReadAsStringAsync();
                Assert.DoesNotContain($"\"username\":\"{user}\"", said, StringComparison.Ordinal);
                Assert.True(portal.StatusCode != HttpStatusCode.OK || said.Contains("\"error\"", StringComparison.Ordinal),
                    $"A token for the MCP endpoint opened the portal: {(int)portal.StatusCode} {said}");
            }

            using (HttpRequestMessage elsewhere = new(HttpMethod.Get, $"{root}/rest/whoami"))
            {
                elsewhere.Headers.Authorization = new AuthenticationHeaderValue("Bearer", access);
                using HttpResponseMessage whoamiRest = await browser.SendAsync(elsewhere);
                string said = await whoamiRest.Content.ReadAsStringAsync();
                Assert.DoesNotContain(user, said, StringComparison.Ordinal);
            }

            // ---- 10. refresh: a new token, and the refresh token is rotated — the old one is spent (§Token Theft)
            (HttpStatusCode refreshed, JsonObject renewed) = await TokenEndpointAsync(browser, root,
                ("grant_type", "refresh_token"), ("client_id", clientId), ("refresh_token", refresh), ("resource", root + "/mcp"));
            Assert.True(refreshed == HttpStatusCode.OK, renewed.ToJsonString());
            Assert.NotEqual(refresh, renewed["refresh_token"]!.GetValue<string>());
            Assert.Equal("mcp", renewed["scope"]!.GetValue<string>());

            // Rotation does not extend the sign-in: the chain ends when its first token would have.
            Assert.True(renewed["refresh_token_expires_in"]!.GetValue<long>() <= token["refresh_token_expires_in"]!.GetValue<long>());

            (HttpStatusCode spent, JsonObject spentBody) = await TokenEndpointAsync(browser, root,
                ("grant_type", "refresh_token"), ("client_id", clientId), ("refresh_token", refresh), ("resource", root + "/mcp"));
            Assert.Equal(HttpStatusCode.BadRequest, spent);
            Assert.Equal("invalid_grant", spentBody["error"]!.GetValue<string>());

            (_, JsonObject? again2, HttpResponseMessage rawAgain) = await McpAsync(browser, root, renewed["access_token"]!.GetValue<string>(), "tools/list");
            rawAgain.Dispose();
            Assert.NotNull(again2!["result"]);

            // Reuse detection: after a few seconds' grace for a lost response, presenting the rotated token again means it was
            // copied, and the sign-in's newest refresh token is revoked with it (OAuth 2.1 §4.3.1, ADR-342 §5.6).
            await Task.Delay(TimeSpan.FromSeconds(11));
            (HttpStatusCode reused, _) = await TokenEndpointAsync(browser, root,
                ("grant_type", "refresh_token"), ("client_id", clientId), ("refresh_token", refresh), ("resource", root + "/mcp"));
            Assert.Equal(HttpStatusCode.BadRequest, reused);
            (HttpStatusCode familyGone, _) = await TokenEndpointAsync(browser, root,
                ("grant_type", "refresh_token"), ("client_id", clientId), ("refresh_token", renewed["refresh_token"]!.GetValue<string>()), ("resource", root + "/mcp"));
            Assert.Equal(HttpStatusCode.BadRequest, familyGone);

            // And the access tokens that sign-in was given go with it, rather than living out their thirty minutes (D-645).
            foreach (string given in new[] { access, renewed["access_token"]!.GetValue<string>() })
            {
                (HttpStatusCode afterReuse, _, HttpResponseMessage rawReuse) = await McpAsync(browser, root, given, "tools/list");
                rawReuse.Dispose();
                Assert.Equal(HttpStatusCode.Unauthorized, afterReuse);
            }

            // A code is spent by its first exchange (RFC 6749 §4.1.2), the answer is RFC 6749 §5.2's own shape — and a code
            // presented again means it has leaked, so what the sign-in has become (the rotated refresh token) is revoked too.
            (HttpStatusCode replayed, JsonObject again) = await TokenEndpointAsync(browser, root,
                ("grant_type", "authorization_code"), ("client_id", clientId), ("code", code), ("redirect_uri", Callback),
                ("code_verifier", verifier), ("resource", root + "/mcp"));
            Assert.Equal(HttpStatusCode.BadRequest, replayed);
            Assert.Equal("invalid_grant", again["error"]!.GetValue<string>());

            (HttpStatusCode afterReplay, _) = await TokenEndpointAsync(browser, root,
                ("grant_type", "refresh_token"), ("client_id", clientId), ("refresh_token", renewed["refresh_token"]!.GetValue<string>()), ("resource", root + "/mcp"));
            Assert.Equal(HttpStatusCode.BadRequest, afterReplay);

            // Sign in once more so the rest of the test has a live refresh token to remove with its client.
            (string verifier2, string challenge2) = Pkce();
            (_, Uri? back2, _) = await SignInThroughAsync(
                browser, root, AuthorizeUrl(root, clientId, Callback, challenge2), clientId, Callback, challenge2, root + "/mcp", user, password);
            (_, JsonObject second) = await TokenEndpointAsync(browser, root,
                ("grant_type", "authorization_code"), ("client_id", clientId), ("code", Query(back2!)["code"]), ("redirect_uri", Callback),
                ("code_verifier", verifier2), ("resource", root + "/mcp"));
            renewed = second;

            // ---- 11. the audit trail: the registration and the token issue each have a row, and neither carries a secret
            (HttpStatusCode logStatus, string log) = await RequestAsync(HttpMethod.Get, $"{root}/admin/logs/audit?limit=60", admin, null);
            Assert.Equal(HttpStatusCode.OK, logStatus);
            JsonArray rows = JsonNode.Parse(log)!["rows"]!.AsArray();
            Assert.Contains(rows, r => r!["what"]!.GetValue<string>() == "oauth.client.register" && r["detail"]!.GetValue<string>().Contains("dynamic", StringComparison.Ordinal));
            Assert.Contains(rows, r => r!["what"]!.GetValue<string>() == "oauth.token" && r["detail"]!.GetValue<string>().Contains(root + "/mcp", StringComparison.Ordinal));
            Assert.DoesNotContain(rows, r => r!["detail"]!.GetValue<string>().Contains(access, StringComparison.Ordinal)
                || r["detail"]!.GetValue<string>().Contains(refresh, StringComparison.Ordinal));

            // ---- 12. the administrator sees the client in the list of apps, as a self-registered one, and removes it
            (HttpStatusCode appsStatus, string apps) = await RequestAsync(HttpMethod.Get, $"{root}/admin/oauth/apps", admin, null);
            Assert.Equal(HttpStatusCode.OK, appsStatus);
            Assert.Contains(JsonNode.Parse(apps)!["apps"]!.AsArray(), a => a!["clientId"]!.GetValue<string>() == clientId && a["kind"]!.GetValue<string>() == "dynamic");

            (HttpStatusCode removed, _) = await RequestAsync(HttpMethod.Delete, $"{root}/admin/oauth/apps/{Uri.EscapeDataString(clientId)}", admin, null);
            Assert.Equal(HttpStatusCode.OK, removed);

            (HttpStatusCode afterRemoval, JsonObject gone) = await TokenEndpointAsync(browser, root,
                ("grant_type", "refresh_token"), ("client_id", clientId), ("refresh_token", renewed["refresh_token"]!.GetValue<string>()), ("resource", root + "/mcp"));
            Assert.NotEqual(HttpStatusCode.OK, afterRemoval);
            Assert.Equal("invalid_client", gone["error"]!.GetValue<string>());
        }
        finally
        {
            await restore();
        }
    }

    [Fact]
    public async Task An_app_an_administrator_registered_signs_in_to_the_endpoint_without_any_registration_switch()
    {
        string root = await RequireServerAsync();
        string admin = await TokenAsync(root) ?? throw new InvalidOperationException("This test signs in.");
        string user = Environment.GetEnvironmentVariable(UserVariable)!;
        string password = Environment.GetEnvironmentVariable(PasswordVariable)!;
        Func<Task> restore = await SetAsync(root, admin, new Switches(true, Edit: false, Admin: false, SignIn: true, Dynamic: false, Metadata: false));
        using HttpClient browser = Browser();
        string clientId = "zz_adr342_" + Guid.NewGuid().ToString("N")[..8];

        try
        {
            (HttpStatusCode created, string made) = await RequestAsync(HttpMethod.Post, $"{root}/admin/oauth/apps", admin,
                JsonSerializer.Serialize(new { clientId, title = "Claude (pre-registered)", redirectUris = new[] { Callback } }));
            Assert.True(created == HttpStatusCode.Created, made);

            // With self-registration off the metadata names no registration endpoint, and the endpoint itself is not there.
            using HttpResponseMessage asResponse = await browser.GetAsync($"{root}/.well-known/oauth-authorization-server");
            JsonObject server = (JsonNode.Parse(await asResponse.Content.ReadAsStringAsync()) as JsonObject)!;
            Assert.Null(server["registration_endpoint"]);
            Assert.Null(server["client_id_metadata_document_supported"]);

            using HttpResponseMessage registered = await browser.PostAsync($"{root}/sharing/rest/oauth2/register", new StringContent(
                """{"redirect_uris":["https://claude.ai/api/mcp/auth_callback"]}""", Encoding.UTF8, "application/json"));
            Assert.Equal(HttpStatusCode.NotFound, registered.StatusCode);

            (string verifier, string challenge) = Pkce();
            (HttpStatusCode signedIn, Uri? back, string page) = await SignInThroughAsync(
                browser, root, AuthorizeUrl(root, clientId, Callback, challenge), clientId, Callback, challenge, root + "/mcp", user, password);
            Assert.Contains("Claude (pre-registered)", page, StringComparison.Ordinal);
            Assert.DoesNotContain("was not set up by an administrator", page, StringComparison.Ordinal);
            Assert.Equal(HttpStatusCode.Redirect, signedIn);

            (HttpStatusCode exchanged, JsonObject token) = await TokenEndpointAsync(browser, root,
                ("grant_type", "authorization_code"), ("client_id", clientId), ("code", Query(back!)["code"]), ("redirect_uri", Callback),
                ("code_verifier", verifier), ("resource", root + "/mcp"));
            Assert.True(exchanged == HttpStatusCode.OK, token.ToJsonString());

            (HttpStatusCode called, JsonObject? list, HttpResponseMessage rawList) = await McpAsync(browser, root, token["access_token"]!.GetValue<string>(), "tools/list");
            rawList.Dispose();
            Assert.Equal(HttpStatusCode.OK, called);
            Assert.DoesNotContain(list!["result"]!["tools"]!.AsArray(), t => t!["name"]!.GetValue<string>() == "apply_edits");
        }
        finally
        {
            await RequestAsync(HttpMethod.Delete, $"{root}/admin/oauth/apps/{clientId}", admin, null);
            await restore();
        }
    }

    /// <summary>
    /// ADR-344 §5.3 and condition 3: a catalog's address is a protected resource of its own — its metadata names it, an
    /// anonymous call there is challenged with it, and a connector that signs in for it is offered the catalog's tools
    /// and no others there. The same token opens /mcp too (§5.8 (n), INFERRED): a catalog narrows what is offered, it is
    /// not a boundary on what its member may do.
    /// </summary>
    [Fact]
    public async Task A_catalog_is_a_resource_a_connector_signs_in_for_and_is_offered_its_tools_there()
    {
        string root = await RequireServerAsync();
        string admin = await TokenAsync(root) ?? throw new InvalidOperationException("This test signs in.");
        string user = Environment.GetEnvironmentVariable(UserVariable)!;
        string password = Environment.GetEnvironmentVariable(PasswordVariable)!;
        Func<Task> restore = await SetAsync(root, admin, new Switches(true, Edit: false, Admin: false, SignIn: true, Dynamic: false, Metadata: false));
        using HttpClient browser = Browser();
        string clientId = "zz_adr344_" + Guid.NewGuid().ToString("N")[..8];
        string? catalog = null;

        try
        {
            (HttpStatusCode added, string addedBody) = await PostFormAsync($"{root}/sharing/rest/content/users/{user}/addItem", admin, new()
            {
                ["f"] = "json", ["type"] = "MCP Catalog", ["title"] = "zz catalog " + clientId,
                ["text"] = """{"tools":["search_items"]}""",
            });
            Assert.True(added == HttpStatusCode.OK, addedBody);
            catalog = JsonNode.Parse(addedBody)!["id"]!.GetValue<string>();
            string resource = $"{root}/mcp/{catalog}";

            using (HttpResponseMessage metadata = await browser.GetAsync($"{root}/.well-known/oauth-protected-resource/mcp/{catalog}"))
            {
                string said = await metadata.Content.ReadAsStringAsync();
                Assert.True(metadata.StatusCode == HttpStatusCode.OK, said);
                Assert.Equal(resource, JsonNode.Parse(said)!["resource"]!.GetValue<string>());
            }

            // The default catalog, ArcGIS's /mcp/default, has a document of its own too (ADR-344 §5.8 (p)).
            using (HttpResponseMessage metadata = await browser.GetAsync($"{root}/.well-known/oauth-protected-resource/mcp/default"))
            {
                string said = await metadata.Content.ReadAsStringAsync();
                Assert.True(metadata.StatusCode == HttpStatusCode.OK, said);
                Assert.Equal($"{root}/mcp/default", JsonNode.Parse(said)!["resource"]!.GetValue<string>());
            }

            using (HttpRequestMessage anonymous = new(HttpMethod.Post, resource)
            {
                Content = new StringContent("""{"jsonrpc":"2.0","id":1,"method":"tools/list"}""", Encoding.UTF8, "application/json"),
            })
            {
                anonymous.Headers.Accept.Add(new MediaTypeWithQualityHeaderValue("application/json"));
                anonymous.Headers.Accept.Add(new MediaTypeWithQualityHeaderValue("text/event-stream"));
                using HttpResponseMessage challenged = await browser.SendAsync(anonymous);
                Assert.Equal(HttpStatusCode.Unauthorized, challenged.StatusCode);
                Assert.Contains($"oauth-protected-resource/mcp/{catalog}\"", challenged.Headers.WwwAuthenticate.ToString(), StringComparison.Ordinal);
            }

            (HttpStatusCode created, string made) = await RequestAsync(HttpMethod.Post, $"{root}/admin/oauth/apps", admin,
                JsonSerializer.Serialize(new { clientId, title = "Claude (catalog)", redirectUris = new[] { Callback } }));
            Assert.True(created == HttpStatusCode.Created, made);

            (string verifier, string challenge) = Pkce();
            (HttpStatusCode signedIn, Uri? back, _) = await SignInThroughAsync(
                browser, root, AuthorizeUrl(root, clientId, Callback, challenge, resource: resource), clientId, Callback, challenge, resource, user, password);
            Assert.Equal(HttpStatusCode.Redirect, signedIn);
            Assert.True(Query(back!).ContainsKey("code"), $"The sign-in for the catalog did not answer a code: {back}");

            (HttpStatusCode exchanged, JsonObject token) = await TokenEndpointAsync(browser, root,
                ("grant_type", "authorization_code"), ("client_id", clientId), ("code", Query(back!)["code"]), ("redirect_uri", Callback),
                ("code_verifier", verifier), ("resource", resource));
            Assert.True(exchanged == HttpStatusCode.OK, token.ToJsonString());
            string access = token["access_token"]!.GetValue<string>();

            using (HttpRequestMessage listing = new(HttpMethod.Post, resource)
            {
                Content = new StringContent("""{"jsonrpc":"2.0","id":1,"method":"tools/list"}""", Encoding.UTF8, "application/json"),
            })
            {
                listing.Headers.Accept.Add(new MediaTypeWithQualityHeaderValue("application/json"));
                listing.Headers.Accept.Add(new MediaTypeWithQualityHeaderValue("text/event-stream"));
                listing.Headers.Authorization = new AuthenticationHeaderValue("Bearer", access);
                using HttpResponseMessage listed = await browser.SendAsync(listing);
                string said = await listed.Content.ReadAsStringAsync();
                Assert.True(listed.StatusCode == HttpStatusCode.OK, said);
                // What it names, and the three every catalog includes (ADR-344 §5.8 (o)).
                Assert.Equal(
                    ["describe_service", "get_item", "search_items"],
                    JsonNode.Parse(said)!["result"]!["tools"]!.AsArray().Select(t => t!["name"]!.GetValue<string>()).Order(StringComparer.Ordinal));
            }

            (HttpStatusCode atDefault, JsonObject? whole, HttpResponseMessage raw) = await McpAsync(browser, root, access, "tools/list");
            raw.Dispose();
            Assert.Equal(HttpStatusCode.OK, atDefault);
            Assert.True(whole!["result"]!["tools"]!.AsArray().Count > 1, "The same token at /mcp should be offered every read tool.");
        }
        finally
        {
            await RequestAsync(HttpMethod.Delete, $"{root}/admin/oauth/apps/{clientId}", admin, null);

            if (catalog is not null)
            {
                await PostFormAsync($"{root}/sharing/rest/content/users/{user}/items/{catalog}/delete", admin, new() { ["f"] = "json", ["permanentDelete"] = "true" });
            }

            await restore();
        }
    }

    // ---------------------------------------------------------------- refusals

    [Fact]
    public async Task Every_misuse_of_the_authorization_flow_is_refused()
    {
        string root = await RequireServerAsync();
        string admin = await TokenAsync(root) ?? throw new InvalidOperationException("This test signs in.");
        string user = Environment.GetEnvironmentVariable(UserVariable)!;
        string password = Environment.GetEnvironmentVariable(PasswordVariable)!;
        Func<Task> restore = await SetAsync(root, admin, new Switches(true, Edit: false, Admin: false, SignIn: true, Dynamic: true, Metadata: true));
        using HttpClient browser = Browser();

        try
        {
            // ---- registration refuses what a self-registered client must not be
            foreach ((string body, string error) in new[]
            {
                ("""{"redirect_uris":["http://evil.example/cb"]}""", "invalid_redirect_uri"),
                ("""{"redirect_uris":["myapp://cb"]}""", "invalid_redirect_uri"),
                ("""{"redirect_uris":["https://a.example/cb"],"token_endpoint_auth_method":"client_secret_basic"}""", "invalid_client_metadata"),
                ("""{"client_name":"nobody"}""", "invalid_redirect_uri"),
            })
            {
                using HttpResponseMessage refused = await browser.PostAsync($"{root}/sharing/rest/oauth2/register", new StringContent(body, Encoding.UTF8, "application/json"));
                Assert.Equal(HttpStatusCode.BadRequest, refused.StatusCode);
                Assert.Equal(error, JsonNode.Parse(await refused.Content.ReadAsStringAsync())!["error"]!.GetValue<string>());
            }

            JsonObject client = await RegisterAsync(browser, root, Callback);
            string clientId = client["client_id"]!.GetValue<string>();
            (string verifier, string challenge) = Pkce();

            // ---- a redirect the client did not register is shown, never followed
            using (HttpResponseMessage elsewhere = await browser.GetAsync(AuthorizeUrl(root, clientId, "https://evil.example/cb", challenge)))
            {
                Assert.Equal(HttpStatusCode.BadRequest, elsewhere.StatusCode);
                Assert.Null(elsewhere.Headers.Location);
            }

            // The registered address with anything added is not that address either.
            using (HttpResponseMessage added = await browser.GetAsync(AuthorizeUrl(root, clientId, Callback + "?x=1", challenge)))
            {
                Assert.Equal(HttpStatusCode.BadRequest, added.StatusCode);
                Assert.Null(added.Headers.Location);
            }

            // ---- a client that registered itself may only ever ask for the MCP endpoint
            using (HttpResponseMessage noResource = await browser.GetAsync(AuthorizeUrl(root, clientId, Callback, challenge, resource: null)))
            {
                Assert.Equal(HttpStatusCode.BadRequest, noResource.StatusCode);
                Assert.Null(noResource.Headers.Location);
            }

            // ---- a resource that is not this endpoint is invalid_target, sent back to the client with its state
            foreach (string other in new[] { "https://evil.example/mcp", root, root + "/rest/services", root + "/mcp?x=1" })
            {
                using HttpResponseMessage wrong = await browser.GetAsync(AuthorizeUrl(root, clientId, Callback, challenge, resource: other));
                Assert.Equal(HttpStatusCode.Redirect, wrong.StatusCode);
                Dictionary<string, string> sent = Query(wrong.Headers.Location!);
                Assert.Equal("invalid_target", sent["error"]);
                Assert.Equal("st-342", sent["state"]);
                Assert.False(sent.ContainsKey("code"));
            }

            // ---- PKCE is required, and it is S256: plain and none are refused for these clients
            foreach ((string? sentChallenge, string? method) in new (string?, string?)[] { (verifier, "plain"), (verifier, null), (null, null), (null, "S256") })
            {
                using HttpResponseMessage weak = await browser.GetAsync(AuthorizeUrl(root, clientId, Callback, sentChallenge, method));
                Assert.Equal(HttpStatusCode.Redirect, weak.StatusCode);
                Assert.Equal("invalid_request", Query(weak.Headers.Location!)["error"]);
            }

            // ---- a loopback address is matched whatever its port (RFC 8252 §7.3), and only that
            JsonObject local = await RegisterAsync(browser, root, "http://127.0.0.1/callback", "Local (conformance)");
            string localId = local["client_id"]!.GetValue<string>();
            (HttpStatusCode localStatus, Uri? localBack, string localPage) = await SignInThroughAsync(
                browser, root, AuthorizeUrl(root, localId, "http://127.0.0.1:54321/callback", challenge), localId,
                "http://127.0.0.1:54321/callback", challenge, root + "/mcp", user, password);
            Assert.Contains("on this computer", localPage, StringComparison.Ordinal);
            Assert.Equal(HttpStatusCode.Redirect, localStatus);
            Assert.StartsWith("http://127.0.0.1:54321/callback?code=", localBack!.ToString(), StringComparison.Ordinal);

            using (HttpResponseMessage otherHost = await browser.GetAsync(AuthorizeUrl(root, localId, "http://localhost:54321/callback", challenge)))
            {
                Assert.Equal(HttpStatusCode.BadRequest, otherHost.StatusCode);
            }

            // ---- the token endpoint: the wrong verifier, the wrong resource, the wrong redirect
            (HttpStatusCode _, Uri? back, string _) = await SignInThroughAsync(
                browser, root, AuthorizeUrl(root, clientId, Callback, challenge), clientId, Callback, challenge, root + "/mcp", user, password);
            string code = Query(back!)["code"];

            (HttpStatusCode badResource, JsonObject target) = await TokenEndpointAsync(browser, root,
                ("grant_type", "authorization_code"), ("client_id", clientId), ("code", code), ("redirect_uri", Callback),
                ("code_verifier", verifier), ("resource", "https://evil.example/mcp"));
            Assert.Equal(HttpStatusCode.BadRequest, badResource);
            Assert.Equal("invalid_target", target["error"]!.GetValue<string>());

            // The refused exchange spent the code: one attempt per code.
            (HttpStatusCode spent, _) = await TokenEndpointAsync(browser, root,
                ("grant_type", "authorization_code"), ("client_id", clientId), ("code", code), ("redirect_uri", Callback),
                ("code_verifier", verifier), ("resource", root + "/mcp"));
            Assert.Equal(HttpStatusCode.BadRequest, spent);

            (_, back, _) = await SignInThroughAsync(
                browser, root, AuthorizeUrl(root, clientId, Callback, challenge), clientId, Callback, challenge, root + "/mcp", user, password);
            (HttpStatusCode badVerifier, JsonObject verifierBody) = await TokenEndpointAsync(browser, root,
                ("grant_type", "authorization_code"), ("client_id", clientId), ("code", Query(back!)["code"]), ("redirect_uri", Callback),
                ("code_verifier", Base64Url(RandomNumberGenerator.GetBytes(32))), ("resource", root + "/mcp"));
            Assert.Equal(HttpStatusCode.BadRequest, badVerifier);
            Assert.Equal("invalid_grant", verifierBody["error"]!.GetValue<string>());

            (_, back, _) = await SignInThroughAsync(
                browser, root, AuthorizeUrl(root, clientId, Callback, challenge), clientId, Callback, challenge, root + "/mcp", user, password);
            (HttpStatusCode badRedirect, _) = await TokenEndpointAsync(browser, root,
                ("grant_type", "authorization_code"), ("client_id", clientId), ("code", Query(back!)["code"]), ("redirect_uri", "https://evil.example/cb"),
                ("code_verifier", verifier), ("resource", root + "/mcp"));
            Assert.Equal(HttpStatusCode.BadRequest, badRedirect);

            // ---- a client id that is a URL is read by this server only from outside the network
            foreach (string id in new[] { "https://127.0.0.1:1/client.json", "https://169.254.169.254/latest/client.json", "https://localhost:1/client.json" })
            {
                using HttpResponseMessage inward = await browser.GetAsync(AuthorizeUrl(root, id, Callback, challenge));
                Assert.Equal(HttpStatusCode.BadRequest, inward.StatusCode);
                Assert.Null(inward.Headers.Location);
            }

            // ---- registration switched off: the endpoint and the clients it made are gone from the flow, at once
            await SetAsync(root, admin, new Switches(true, Edit: false, Admin: false, SignIn: true, Dynamic: false, Metadata: false));

            using (HttpResponseMessage off = await browser.PostAsync($"{root}/sharing/rest/oauth2/register", new StringContent(
                """{"redirect_uris":["https://claude.ai/api/mcp/auth_callback"]}""", Encoding.UTF8, "application/json")))
            {
                Assert.Equal(HttpStatusCode.NotFound, off.StatusCode);
            }

            using (HttpResponseMessage stale = await browser.GetAsync(AuthorizeUrl(root, clientId, Callback, challenge)))
            {
                Assert.Equal(HttpStatusCode.BadRequest, stale.StatusCode);
                Assert.Null(stale.Headers.Location);
            }

            using (HttpResponseMessage address = await browser.GetAsync(AuthorizeUrl(root, "https://claude.ai/oauth/claude-code-client-metadata", Callback, challenge)))
            {
                Assert.Equal(HttpStatusCode.BadRequest, address.StatusCode);
                Assert.Null(address.Headers.Location);
            }

            // ---- sign-in switched off altogether: the documents are gone, /mcp answers an anonymous caller as it always did
            await SetAsync(root, admin, new Switches(true, Edit: false, Admin: false, SignIn: false, Dynamic: false, Metadata: false));

            foreach (string path in new[] { "/.well-known/oauth-protected-resource/mcp", "/.well-known/oauth-protected-resource", "/.well-known/oauth-authorization-server" })
            {
                using HttpResponseMessage gone = await browser.GetAsync(root + path);
                Assert.Equal(HttpStatusCode.NotFound, gone.StatusCode);
            }

            (HttpStatusCode anonymous, _, HttpResponseMessage rawAnonymous) = await McpAsync(browser, root, null, "tools/list");
            Assert.Equal(HttpStatusCode.OK, anonymous);
            Assert.False(rawAnonymous.Headers.Contains("WWW-Authenticate"));
            rawAnonymous.Dispose();

            // A client that registered itself is no longer accepted at all; an app an administrator registered is told, in OAuth's
            // words and at its own address, that MCP sign-in is off.
            using (HttpResponseMessage closed = await browser.GetAsync(AuthorizeUrl(root, localId, "http://127.0.0.1:54321/callback", challenge)))
            {
                Assert.Equal(HttpStatusCode.BadRequest, closed.StatusCode);
                Assert.Null(closed.Headers.Location);
            }

            using (HttpResponseMessage denied = await browser.GetAsync(AuthorizeUrl(root, "fieldmaps", "arcgis-fieldmaps://auth/", challenge)))
            {
                Assert.Equal(HttpStatusCode.Redirect, denied.StatusCode);
                Assert.Equal("access_denied", Query(denied.Headers.Location!)["error"]);
            }

            await RequestAsync(HttpMethod.Delete, $"{root}/admin/oauth/apps/{clientId}", admin, null);
            await RequestAsync(HttpMethod.Delete, $"{root}/admin/oauth/apps/{localId}", admin, null);
        }
        finally
        {
            await restore();
        }
    }

    [Fact]
    public async Task A_token_that_is_not_accepted_is_a_401_that_says_where_to_sign_in_again()
    {
        string root = await RequireServerAsync();
        string admin = await TokenAsync(root) ?? throw new InvalidOperationException("This test signs in.");
        Func<Task> restore = await SetAsync(root, admin, new Switches(true, Edit: false, Admin: false, SignIn: true, Dynamic: false, Metadata: false));
        using HttpClient browser = Browser();

        try
        {
            (HttpStatusCode status, JsonObject? body, HttpResponseMessage raw) = await McpAsync(browser, root, "not-a-token-this-server-issued", "tools/list");
            Assert.Equal(HttpStatusCode.Unauthorized, status);
            Assert.NotNull(body!["error"]);
            string challenge = raw.Headers.WwwAuthenticate.ToString();
            raw.Dispose();
            Assert.Contains("error=\"invalid_token\"", challenge, StringComparison.Ordinal);
            Assert.Contains("resource_metadata=", challenge, StringComparison.Ordinal);

            // A token handed over the old way still works beside sign-in (ADR-341 §5.3): it is the member's own.
            (HttpStatusCode handed, _, HttpResponseMessage rawHanded) = await McpAsync(browser, root, admin, "tools/list");
            rawHanded.Dispose();
            Assert.Equal(HttpStatusCode.OK, handed);
        }
        finally
        {
            await restore();
        }
    }
}
