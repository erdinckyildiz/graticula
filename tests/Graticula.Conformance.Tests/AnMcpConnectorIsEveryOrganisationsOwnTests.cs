using System;
using System.Collections.Generic;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using System.Threading.Tasks;
using Npgsql;
using Xunit;

namespace Graticula.Conformance.Tests;

/// <summary>
/// MCP in a deployment of several organisations — ADR-344 conditions 4 and 5, D-642: <c>/mcp</c> at each organisation's
/// host answers that organisation's switch and its own content, one metadata client id signs a member in at both, and
/// ArcGIS Pro's built-in app still signs in at the second.
/// </summary>
/// <remarks>
/// <para>
/// <b>Why the metadata client's row is written by the test.</b> The server reads a client's document from its address over
/// https and refuses an address inside its own network (ADR-342 §5.6), so a test cannot have it fetch a document from a local
/// listener; what it keeps is a row, <c>kind = metadata</c> with a fresh <c>fetched_at</c>, and that is what the test writes
/// — through the platform store's own database, once per organisation, as a fetch made at each organisation's host would
/// have. Reading a document and keeping it per organisation is the store's, and is tested there
/// (<c>AClientIdIsAnOrganisationsOwnTests</c>); what is asserted here is that the flow a connector drives, over HTTP, finds
/// the row of the organisation whose host it came to.
/// </para>
/// <para>
/// <b>Returns early where the store's role is a superuser</b>, as every organisation test does (ADR-204 condition 9). Alone,
/// in the collection that runs by itself, while a second organisation exists.
/// </para>
/// </remarks>
[Collection("server settings")]
public sealed class AnMcpConnectorIsEveryOrganisationsOwnTests : ArcGisClient
{
    private const string Callback = "https://claude.ai/api/mcp/auth_callback";
    private const string Oob = "urn:ietf:wg:oauth:2.0:oob";

    private string _root = string.Empty;
    private int _id;

    private sealed record Organisation(string Host, string? HostHeader, string Token, string User, string Password);

    private async Task<(HttpStatusCode Status, JsonElement Body)> SendAsync(
        HttpMethod method, string path, string? host = null, string? token = null, object? json = null)
    {
        using HttpRequestMessage request = new(method, $"{_root}{path}");

        if (host is not null)
        {
            request.Headers.Host = host;
        }

        if (token is not null)
        {
            request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);
        }

        if (json is not null)
        {
            request.Content = JsonContent.Create(json);
        }

        using HttpResponseMessage response = await Http.SendAsync(request);
        string text = await response.Content.ReadAsStringAsync();
        return (response.StatusCode, text.Length == 0 ? default : JsonDocument.Parse(text).RootElement.Clone());
    }

    private async Task<string?> SignInAsync(string name, string password, string? host)
    {
        (HttpStatusCode status, JsonElement body) = await SendAsync(HttpMethod.Post, "/rest/auth/login", host, json: new { name, password });
        return status == HttpStatusCode.OK ? body.GetProperty("token").GetString() : null;
    }

    private static HttpClient Browser() => new(new HttpClientHandler
    {
        AllowAutoRedirect = false,
        UseCookies = false,
        ServerCertificateCustomValidationCallback = HttpClientHandler.DangerousAcceptAnyServerCertificateValidator,
    });

    // ---------------------------------------------------------------- MCP, at an organisation's host

    private async Task<(int Status, JsonObject? Body)> McpPostAsync(string? host, string? token, JsonObject message)
    {
        using HttpRequestMessage request = new(HttpMethod.Post, $"{_root}/mcp")
        {
            Content = new StringContent(message.ToJsonString(), Encoding.UTF8, "application/json"),
        };
        request.Headers.Accept.Add(new MediaTypeWithQualityHeaderValue("application/json"));
        request.Headers.Accept.Add(new MediaTypeWithQualityHeaderValue("text/event-stream"));

        if (host is not null)
        {
            request.Headers.Host = host;
        }

        if (token is not null)
        {
            request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);
        }

        using HttpResponseMessage response = await Http.SendAsync(request);
        string body = await response.Content.ReadAsStringAsync();

        return ((int)response.StatusCode, body.Length == 0 ? null : JsonNode.Parse(body) as JsonObject);
    }

    private async Task<(int Status, JsonObject? Body)> RpcAsync(string? host, string? token, string method, JsonObject? parameters = null)
    {
        JsonObject message = new() { ["jsonrpc"] = "2.0", ["id"] = ++_id, ["method"] = method };

        if (parameters is not null)
        {
            message["params"] = parameters;
        }

        return await McpPostAsync(host, token, message);
    }

    private async Task<string[]> ToolsAsync(string? host, string token)
    {
        (int status, JsonObject? body) = await RpcAsync(host, token, "tools/list");
        Assert.True(status == 200, $"tools/list at {host ?? "the main host"} answered {status}: {body}");
        return [.. body!["result"]!["tools"]!.AsArray().Select(t => t!["name"]!.GetValue<string>())];
    }

    private async Task<(bool IsError, JsonNode Answer)> CallAsync(string? host, string token, string tool, JsonObject arguments)
    {
        (int status, JsonObject? body) = await RpcAsync(host, token, "tools/call", new JsonObject { ["name"] = tool, ["arguments"] = arguments });
        Assert.True(status == 200 && body!["result"] is JsonObject, $"{tool} at {host ?? "the main host"} answered {status}: {body}");
        JsonArray content = body["result"]!["content"]!.AsArray();

        return (body["result"]!["isError"]!.GetValue<bool>(), JsonNode.Parse(content[^1]!["text"]!.GetValue<string>())!);
    }

    private async Task SetMcpAsync(string? host, string token, bool enabled, bool edit)
    {
        (HttpStatusCode status, JsonElement body) = await SendAsync(HttpMethod.Put, "/admin/settings/mcp", host, token, new
        {
            enabled,
            edit,
            admin = false,
            signIn = true,
            registerDynamic = false,
            registerMetadata = true,
        });
        Assert.True(status == HttpStatusCode.OK, $"Setting MCP at {host ?? "the main host"} answered {(int)status}: {body}");
    }

    // ---------------------------------------------------------------- the connector flow, at an organisation's host

    private static string Base64Url(byte[] bytes) => Convert.ToBase64String(bytes).TrimEnd('=').Replace('+', '-').Replace('/', '_');

    private static Dictionary<string, string> Query(Uri uri) =>
        uri.Query.TrimStart('?').Split('&', StringSplitOptions.RemoveEmptyEntries)
            .Select(p => p.Split('=', 2))
            .ToDictionary(p => Uri.UnescapeDataString(p[0]), p => Uri.UnescapeDataString(p.Length > 1 ? p[1] : string.Empty));

    private async Task<HttpResponseMessage> BrowserSendAsync(HttpClient browser, HttpMethod method, string path, string? host, HttpContent? content = null, string? cookie = null)
    {
        HttpRequestMessage request = new(method, $"{_root}{path}") { Content = content };

        if (host is not null)
        {
            request.Headers.Host = host;
        }

        if (cookie is not null)
        {
            request.Headers.Add("Cookie", cookie);
        }

        return await browser.SendAsync(request);
    }

    /// <summary>The page, the form's token and cookie, and the sign-in post: what a browser does for a connector.</summary>
    private async Task<(HttpStatusCode Status, Uri? Location)> SignInPageAsync(
        HttpClient browser, string authorize, string? host, string clientId, string redirect, string? challenge, string? resource, Organisation who)
    {
        using HttpResponseMessage page = await BrowserSendAsync(browser, HttpMethod.Get, authorize, host);
        string html = await page.Content.ReadAsStringAsync();
        Assert.True(page.StatusCode == HttpStatusCode.OK, $"The sign-in page for {clientId} at {host ?? "the main host"} answered {(int)page.StatusCode}: {html}");

        string formToken = Regex.Match(html, "name=\"form_token\" value=\"([^\"]+)\"").Groups[1].Value;
        string cookie = page.Headers.GetValues("Set-Cookie").Single(c => c.StartsWith("graticula_oauth_form=", StringComparison.Ordinal)).Split(';')[0];

        List<KeyValuePair<string, string>> fields =
        [
            new("form_token", formToken), new("client_id", clientId), new("response_type", "code"), new("redirect_uri", redirect),
            new("state", "st-344"), new("username", who.User), new("password", who.Password),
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

        using HttpResponseMessage answer = await BrowserSendAsync(
            browser, HttpMethod.Post, "/sharing/rest/oauth2/signin", host, new FormUrlEncodedContent(fields), cookie);

        return (answer.StatusCode, answer.Headers.Location);
    }

    private async Task<(HttpStatusCode Status, JsonObject Body)> TokenEndpointAsync(HttpClient browser, string? host, params (string, string)[] fields)
    {
        using HttpResponseMessage response = await BrowserSendAsync(
            browser, HttpMethod.Post, "/sharing/rest/oauth2/token", host,
            new FormUrlEncodedContent(fields.Select(f => new KeyValuePair<string, string>(f.Item1, f.Item2))));

        return (response.StatusCode, (JsonNode.Parse(await response.Content.ReadAsStringAsync()) as JsonObject)!);
    }

    /// <summary>A connector signs a member in with a metadata client id and calls a tool with what it was given.</summary>
    private async Task<string> ConnectAsync(Organisation where, string clientId)
    {
        using HttpClient browser = Browser();
        string verifier = Base64Url(RandomNumberGenerator.GetBytes(32));
        string challenge = Base64Url(SHA256.HashData(Encoding.ASCII.GetBytes(verifier)));
        string resource = $"https://{where.HostHeader ?? new Uri(_root).Authority}/mcp";

        string authorize = "/sharing/rest/oauth2/authorize?client_id=" + Uri.EscapeDataString(clientId)
            + $"&response_type=code&redirect_uri={Uri.EscapeDataString(Callback)}&state=st-344&scope=mcp"
            + $"&code_challenge={challenge}&code_challenge_method=S256&resource={Uri.EscapeDataString(resource)}";

        (HttpStatusCode signedIn, Uri? back) = await SignInPageAsync(browser, authorize, where.HostHeader, clientId, Callback, challenge, resource, where);
        Assert.True(signedIn == HttpStatusCode.Redirect, $"Signing in at {where.Host} answered {(int)signedIn}.");
        Assert.True(Query(back!).ContainsKey("code"), $"The connector was sent back without a code at {where.Host}: {back}");

        (HttpStatusCode exchanged, JsonObject token) = await TokenEndpointAsync(browser, where.HostHeader,
            ("grant_type", "authorization_code"), ("client_id", clientId), ("code", Query(back!)["code"]), ("redirect_uri", Callback),
            ("code_verifier", verifier), ("resource", resource));
        Assert.True(exchanged == HttpStatusCode.OK, $"Exchanging the code at {where.Host} answered {(int)exchanged}: {token}");
        Assert.NotNull(token["refresh_token"]);

        string access = token["access_token"]!.GetValue<string>();

        // The token opens /mcp at the organisation it was issued at, as the member who signed in.
        (bool isError, JsonNode me) = await CallAsync(where.HostHeader, access, "whoami", []);
        Assert.False(isError, me.ToJsonString());
        Assert.Contains(where.User, me.ToJsonString(), StringComparison.OrdinalIgnoreCase);

        // And it rotates: the refresh token is the organisation's own grant of the same app.
        (HttpStatusCode refreshed, JsonObject again) = await TokenEndpointAsync(browser, where.HostHeader,
            ("grant_type", "refresh_token"), ("client_id", clientId), ("refresh_token", token["refresh_token"]!.GetValue<string>()), ("resource", resource));
        Assert.True(refreshed == HttpStatusCode.OK, $"Refreshing at {where.Host} answered {(int)refreshed}: {again}");

        return access;
    }

    /// <summary>Pro's sign-in as it sends it: a built-in app, out of band, no PKCE.</summary>
    private async Task<string> SignInAsProAsync(Organisation where)
    {
        using HttpClient browser = Browser();
        string authorize = "/sharing/rest/oauth2/authorize?client_id=arcgisprodesktop&expiration=-1"
            + $"&redirect_uri={Oob}&response_type=code&sessionName=ArcGISPro_60&locale=en-US";

        (HttpStatusCode signedIn, Uri? back) = await SignInPageAsync(browser, authorize, where.HostHeader, "arcgisprodesktop", Oob, null, null, where);
        Assert.Equal(HttpStatusCode.Redirect, signedIn);

        using HttpResponseMessage approval = await BrowserSendAsync(browser, HttpMethod.Get, back!.IsAbsoluteUri ? back.PathAndQuery : back.ToString(), where.HostHeader);
        string code = Regex.Match(await approval.Content.ReadAsStringAsync(), "<title>SUCCESS code=(.*?)</title>").Groups[1].Value;
        Assert.False(string.IsNullOrEmpty(code), $"Pro was given no code at {where.Host}.");

        (HttpStatusCode exchanged, JsonObject issued) = await TokenEndpointAsync(browser, where.HostHeader,
            ("client_id", "arcgisprodesktop"), ("grant_type", "authorization_code"), ("code", code), ("redirect_uri", Oob), ("f", "json"));
        Assert.True(exchanged == HttpStatusCode.OK && issued["access_token"] is not null, $"Pro's code at {where.Host} was not exchanged: {issued}");
        Assert.NotNull(issued["refresh_token"]);

        return issued["access_token"]!.GetValue<string>();
    }

    // ---------------------------------------------------------------- the metadata client's row

    /// <summary>
    /// Keeps a metadata client for an organisation as a fetch made at its host would have, in whichever schema of the
    /// platform store's database holds that organisation.
    /// </summary>
    private static async Task SeedMetadataClientAsync(string tenantKey, string clientId)
    {
        string connection = ARegisteredLayerLeavesNothingBehindTests.Connection
            ?? throw new InvalidOperationException("GRATICULA_TEST_PG is not set, so this FAILS rather than skips: it keeps a client row.");
        await using NpgsqlConnection db = new(connection);
        await db.OpenAsync();

        string? schema = null;

        await using (NpgsqlCommand find = new(
            "select table_schema from information_schema.tables where table_name = 'oauth_app' order by table_schema", db))
        await using (NpgsqlDataReader schemas = await find.ExecuteReaderAsync())
        {
            List<string> candidates = [];

            while (await schemas.ReadAsync())
            {
                candidates.Add(schemas.GetString(0));
            }

            await schemas.CloseAsync();

            foreach (string candidate in candidates)
            {
                await using NpgsqlCommand has = new($"select count(*) from \"{candidate}\".tenant where key = @key", db);
                has.Parameters.AddWithValue("key", tenantKey);

                if ((long)(await has.ExecuteScalarAsync())! > 0)
                {
                    schema = candidate;
                    break;
                }
            }
        }

        Assert.False(schema is null, $"No schema of the database GRATICULA_TEST_PG names holds the organisation '{tenantKey}': the platform store must be in it.");

        // The store's own triggers name its tables unqualified, as the server's connection resolves them.
        await using (NpgsqlCommand path = new($"set search_path to \"{schema}\", public", db))
        {
            await path.ExecuteNonQueryAsync();
        }

        await using NpgsqlCommand seed = new(
            $"insert into \"{schema}\".oauth_app (tenant_id, client_id, title, redirect_uris, kind, fetched_at) "
            + $"select t.id, @id, 'Claude (conformance)', array['{Callback}'], 'metadata', now() from \"{schema}\".tenant t where t.key = @key",
            db);
        seed.Parameters.AddWithValue("id", clientId);
        seed.Parameters.AddWithValue("key", tenantKey);
        Assert.Equal(1, await seed.ExecuteNonQueryAsync());
    }

    private static async Task ForgetMetadataClientAsync(string clientId)
    {
        await using NpgsqlConnection db = new(ARegisteredLayerLeavesNothingBehindTests.Connection);
        await db.OpenAsync();

        await using NpgsqlCommand find = new("select table_schema from information_schema.tables where table_name = 'oauth_app'", db);
        List<string> schemas = [];

        await using (NpgsqlDataReader reader = await find.ExecuteReaderAsync())
        {
            while (await reader.ReadAsync())
            {
                schemas.Add(reader.GetString(0));
            }
        }

        foreach (string schema in schemas)
        {
            await using NpgsqlCommand delete = new($"delete from \"{schema}\".oauth_app where client_id = @id", db);
            delete.Parameters.AddWithValue("id", clientId);
            await delete.ExecuteNonQueryAsync();
        }
    }

    // ---------------------------------------------------------------- the test

    [Fact]
    public async Task Mcp_answers_each_organisation_its_own_and_one_connector_signs_in_at_both()
    {
        _root = await RequireServerAsync();
        string admin = await TokenAsync(_root) ?? throw new InvalidOperationException("No administrator credential.");
        string mainUser = Environment.GetEnvironmentVariable(UserVariable)!;
        string mainPassword = Environment.GetEnvironmentVariable(PasswordVariable)!;
        string run = Guid.NewGuid().ToString("N")[..6];
        string key = $"mc{run}";
        string host = $"{key}.localhost";
        string clientId = $"https://claude.ai/oauth/zz-conformance-{run}";

        (HttpStatusCode made, JsonElement tenant) = await SendAsync(HttpMethod.Post, "/admin/tenants", token: admin, json: new
        {
            key, name = $"MCP {run}", hosts = new[] { host }, administrator = $"mcadmin{run}",
        });

        if (made == HttpStatusCode.Conflict
            && tenant.GetProperty("error").GetProperty("message").GetString()!.Contains("superuser", StringComparison.Ordinal))
        {
            // Condition 9: the store's role is not bound by the floor, so a second organisation is refused — and says why.
            return;
        }

        Assert.True(made == HttpStatusCode.Created, $"Making an organisation answered {(int)made}: {tenant}");

        (HttpStatusCode readMain, JsonElement mainBefore) = await SendAsync(HttpMethod.Get, "/admin/settings/mcp", token: admin);
        Assert.True(readMain == HttpStatusCode.OK, $"Reading the main organisation's MCP setting answered {(int)readMain}.");

        try
        {
            string issued = tenant.GetProperty("administrator").GetProperty("password").GetString()!;
            string first = await SignInAsync($"mcadmin{run}", issued, host) ?? throw new InvalidOperationException("The organisation's administrator could not sign in.");
            string own = "Own-" + Guid.NewGuid().ToString("N");
            await SendAsync(HttpMethod.Post, "/rest/auth/password", host, first, new { currentPassword = issued, newPassword = own });
            string venture = await SignInAsync($"mcadmin{run}", own, host) ?? throw new InvalidOperationException("The administrator could not sign in again.");

            Organisation main = new("the main host", null, admin, mainUser, mainPassword);
            Organisation second = new(host, host, venture, $"mcadmin{run}", own);

            // ---- each organisation has its own content, and a query answers that organisation's data only (condition 4)
            await SetMcpAsync(null, admin, enabled: true, edit: true);
            await SetMcpAsync(host, venture, enabled: true, edit: true);

            string shared = $"mc_shared_{run}", only = $"mc_only_{run}";

            foreach ((string name, string? at, string token) in new[] { (shared, (string?)null, admin), (shared, host, venture), (only, host, venture) })
            {
                (HttpStatusCode defined, JsonElement design) = await SendAsync(HttpMethod.Post, "/admin/hosted/define", at, token, new
                {
                    name, geometryType = "Point", srid = 4326, fields = new[] { new { name = "label", type = "text", nullable = true, length = 20 } },
                });
                Assert.True(defined == HttpStatusCode.Created, $"Defining {name} at {at ?? "the main host"} answered {(int)defined}: {design}");
            }

            foreach ((string? at, string token, int features) in new[] { ((string?)null, admin, 1), (host, venture, 2) })
            {
                JsonArray adds = [];

                for (int i = 0; i < features; i++)
                {
                    adds.Add(new JsonObject
                    {
                        ["attributes"] = new JsonObject { ["label"] = $"f{i}" },
                        ["geometry"] = new JsonObject { ["x"] = 32.8 + i, ["y"] = 39.9, ["spatialReference"] = new JsonObject { ["wkid"] = 4326 } },
                    });
                }

                (bool editFailed, JsonNode edited) = await CallAsync(at, token, "apply_edits",
                    new JsonObject { ["service"] = $"hosted/{shared}", ["layer"] = 0, ["adds"] = adds });
                Assert.False(editFailed, $"Adding features at {at ?? "the main host"}: {edited}");
            }

            foreach ((string? at, string token, int expected) in new[] { ((string?)null, admin, 1), (host, venture, 2) })
            {
                (bool failed, JsonNode counted) = await CallAsync(at, token, "query_features",
                    new JsonObject { ["service"] = $"hosted/{shared}", ["layer"] = 0, ["returnCountOnly"] = true });
                Assert.False(failed, counted.ToJsonString());
                Assert.True(counted["count"]!.GetValue<int>() == expected, $"query_features at {at ?? "the main host"} counted {counted}, not the {expected} of its own organisation.");
            }

            // What only the second organisation holds is not there for the first, by a query or by a search.
            (bool otherFailed, _) = await CallAsync(null, admin, "query_features",
                new JsonObject { ["service"] = $"hosted/{only}", ["layer"] = 0, ["returnCountOnly"] = true });
            Assert.True(otherFailed, "The main organisation's query reached a layer of the second.");
            (bool ownFailed, _) = await CallAsync(host, venture, "query_features",
                new JsonObject { ["service"] = $"hosted/{only}", ["layer"] = 0, ["returnCountOnly"] = true });
            Assert.False(ownFailed);

            (_, JsonNode searchedMain) = await CallAsync(null, admin, "search_items", new JsonObject { ["q"] = only });
            (_, JsonNode searchedSecond) = await CallAsync(host, venture, "search_items", new JsonObject { ["q"] = only });
            Assert.Equal(0, searchedMain["total"]!.GetValue<int>());
            Assert.True(searchedSecond["total"]!.GetValue<int>() >= 1, searchedSecond.ToJsonString());

            // ---- /mcp answers each organisation's own switch (§5.4.1)
            await SetMcpAsync(host, venture, enabled: true, edit: false);
            Assert.Contains("apply_edits", await ToolsAsync(null, admin));
            Assert.DoesNotContain("apply_edits", await ToolsAsync(host, venture));

            await SetMcpAsync(host, venture, enabled: false, edit: false);
            (int off, JsonObject? offBody) = await RpcAsync(host, venture, "tools/list");
            Assert.Equal(404, off);
            Assert.Contains("turned off", offBody!["error"]!["message"]!.GetValue<string>(), StringComparison.Ordinal);
            Assert.Contains("query_features", await ToolsAsync(null, admin));

            await SetMcpAsync(host, venture, enabled: true, edit: false);

            // ---- one metadata client id signs a member in at both organisations (D-642, condition 5)
            await SeedMetadataClientAsync("default", clientId);
            await SeedMetadataClientAsync(key, clientId);

            await ConnectAsync(main, clientId);
            await ConnectAsync(second, clientId);

            // ---- and Pro, a built-in app that is the main organisation's row, signs in at the second
            string pro = await SignInAsProAsync(second);
            (HttpStatusCode self, JsonElement portal) = await SendAsync(HttpMethod.Get, $"/sharing/rest/portals/self?f=json&token={Uri.EscapeDataString(pro)}", host);
            Assert.Equal(HttpStatusCode.OK, self);
            Assert.Equal($"mcadmin{run}", portal.GetProperty("user").GetProperty("username").GetString());
            await SignInAsProAsync(main);
        }
        finally
        {
            await ForgetMetadataClientAsync(clientId);

            await SendAsync(HttpMethod.Put, "/admin/settings/mcp", token: admin, json: new
            {
                enabled = mainBefore.GetProperty("enabled").GetBoolean(),
                edit = mainBefore.GetProperty("edit").GetBoolean(),
                admin = mainBefore.GetProperty("admin").GetBoolean(),
                signIn = mainBefore.GetProperty("signIn").GetBoolean(),
                registerDynamic = mainBefore.GetProperty("registerDynamic").GetBoolean(),
                registerMetadata = mainBefore.GetProperty("registerMetadata").GetBoolean(),
            });
            await SendAsync(HttpMethod.Delete, $"/admin/featureservices/mc_shared_{run}?folder=hosted&drop=true", token: admin);

            (HttpStatusCode purged, JsonElement said) = await SendAsync(HttpMethod.Delete, $"/admin/tenants/{key}?purge=true", token: admin);
            Assert.True(purged == HttpStatusCode.OK, $"Purging the organisation answered {(int)purged}: {said}");
        }
    }
}
