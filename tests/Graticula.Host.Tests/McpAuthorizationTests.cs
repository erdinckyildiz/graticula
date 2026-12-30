using System;
using System.Net;
using System.Net.Http;
using System.Text;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using Graticula.Host.Mcp;
using Graticula.Platform.Identity;
using Microsoft.AspNetCore.Http;
using Xunit;

namespace Graticula.Host.Tests;

/// <summary>
/// The pure parts of MCP authorization — ADR-342: the switches as stored, the resource's canonical form, the challenge,
/// the redirect rules, a client's registration and its metadata document, and the refusal to fetch a document from inside
/// the network. The flow itself, against a running server, is <c>McpAuthorizationConformanceTests</c>.
/// </summary>
public sealed class McpAuthorizationTests
{
    private static HttpRequest RequestTo(string scheme, string host, string pathBase = "")
    {
        DefaultHttpContext context = new();
        context.Request.Scheme = scheme;
        context.Request.Host = new HostString(host);
        context.Request.PathBase = pathBase;

        return context.Request;
    }

    // ---------------------------------------------------------------- what a connector opens under /admin

    [Theory]
    [InlineData("POST", "/admin/forms", true)]
    [InlineData("GET", "/admin/forms/0123456789abcdef0123456789abcdef", true)]
    [InlineData("PUT", "/admin/forms/0123456789abcdef0123456789abcdef/model", true)]
    [InlineData("POST", "/admin/forms/0123456789abcdef0123456789abcdef/publish", true)]
    [InlineData("GET", "/admin/forms", false)]
    [InlineData("DELETE", "/admin/forms/0123456789abcdef0123456789abcdef", false)]
    [InlineData("PUT", "/admin/forms/0123456789abcdef0123456789abcdef/sharing", false)]
    [InlineData("POST", "/admin/forms/0123456789abcdef0123456789abcdef/model", false)]
    [InlineData("GET", "/admin/forms/0123456789abcdef0123456789abcdef/inbox", false)]
    [InlineData("POST", "/admin/forms/0123456789abcdef0123456789abcdef/publish/x", false)]
    [InlineData("GET", "/admin/forms/", false)]
    [InlineData("GET", "/admin/forms/..", false)]
    [InlineData("POST", "/admin/formsx", false)]
    [InlineData("POST", "/admin/members", false)]
    [InlineData("POST", null, false)]
    public void A_connector_opens_the_form_tools_requests_and_nothing_else_there(string method, string? path, bool opens) =>
        Assert.Equal(opens, McpPipeline.IsAnEditToolsRequest(method, path));

    // ---------------------------------------------------------------- the switches

    [Fact]
    public void The_switches_are_stored_beside_the_tiers_and_read_back()
    {
        string stored = McpAuth.Format(McpTiers.Read | McpTiers.Edit, McpSignIn.SignIn | McpSignIn.Metadata);

        Assert.Equal("read,edit,signin,register-metadata", stored);
        Assert.Equal(McpSignIn.SignIn | McpSignIn.Metadata, McpAuth.Parse(stored));
        Assert.Equal(McpTiers.Read | McpTiers.Edit, McpEndpoints.Parse(stored));
    }

    [Fact]
    public void Nothing_is_on_by_default_and_registration_without_sign_in_means_nothing()
    {
        Assert.Equal(McpSignIn.None, McpAuth.Parse(null));
        Assert.Equal(McpSignIn.None, McpAuth.Parse("read,edit"));
        Assert.Equal(McpSignIn.None, McpAuth.Parse("off"));

        // Registration stored without sign-in is not read as either.
        Assert.Equal(McpSignIn.None, McpAuth.Parse("read,register-dynamic,register-metadata"));
        Assert.Equal("read", McpAuth.Format(McpTiers.Read, McpSignIn.Dynamic));

        // With MCP off, nothing about sign-in is kept.
        Assert.Equal("off", McpAuth.Format(McpTiers.None, McpSignIn.SignIn | McpSignIn.Dynamic));
    }

    [Fact]
    public void An_older_node_reading_the_new_value_still_gets_its_tiers()
    {
        // McpEndpoints.Parse ignores a part it does not know, which is what a node of v2.0.0 does with "signin".
        Assert.Equal(McpTiers.Read | McpTiers.Admin, McpEndpoints.Parse("read,admin,signin,register-dynamic"));
    }

    // ---------------------------------------------------------------- the resource

    [Theory]
    [InlineData("https://host.example/mcp", true)]
    [InlineData("https://host.example/mcp/", true)]
    [InlineData("HTTPS://HOST.EXAMPLE/mcp", true)]
    [InlineData("https://host.example:443/mcp", true)]
    [InlineData("https://host.example", false)]
    [InlineData("https://host.example/", false)]
    [InlineData("https://host.example/other", false)]
    [InlineData("https://host.example/mcp?x=1", false)]
    [InlineData("https://host.example/mcp#frag", false)]
    [InlineData("http://host.example/mcp", false)]
    [InlineData("https://evil.example/mcp", false)]
    [InlineData("https://host.example:8443/mcp", false)]
    [InlineData("https://user@host.example/mcp", false)]
    [InlineData("host.example/mcp", false)]
    [InlineData("", false)]
    [InlineData(null, false)]
    public void A_resource_is_the_mcp_endpoint_in_the_form_the_specification_allows_or_it_is_not(string? asked, bool expected) =>
        Assert.Equal(expected, McpAuth.IsThisResource(asked, "https://host.example/mcp"));

    [Fact]
    public void The_addresses_follow_the_request_and_its_path_base()
    {
        HttpRequest root = RequestTo("https", "host.example:8443");
        Assert.Equal("https://host.example:8443", McpAuth.Origin(root));
        Assert.Equal("https://host.example:8443/mcp", McpAuth.ResourceOf(root));
        Assert.Equal("https://host.example:8443/.well-known/oauth-protected-resource/mcp", McpAuth.MetadataUrlOf(root));

        // RFC 9728 §3.1: the path is inserted after the well-known prefix, so the portal's own path base is kept.
        HttpRequest studio = RequestTo("https", "host.example", "/studio");
        Assert.Equal("https://host.example/studio/mcp", McpAuth.ResourceOf(studio));
        Assert.Equal("https://host.example/.well-known/oauth-protected-resource/studio/mcp", McpAuth.MetadataUrlOf(studio));
    }

    [Fact]
    public void The_challenge_names_the_metadata_and_the_scope_and_says_why_a_token_was_refused()
    {
        HttpRequest request = RequestTo("https", "host.example");

        Assert.Equal(
            "Bearer resource_metadata=\"https://host.example/.well-known/oauth-protected-resource/mcp\", scope=\"mcp\"",
            McpAuth.Challenge(request));

        string refused = McpAuth.Challenge(request, "invalid_token", "It \"expired\"");
        Assert.StartsWith("Bearer error=\"invalid_token\", error_description=\"It 'expired'\", resource_metadata=", refused, StringComparison.Ordinal);
        Assert.EndsWith("scope=\"mcp\"", refused, StringComparison.Ordinal);
    }

    // ---------------------------------------------------------------- redirects

    [Theory]
    [InlineData("https://claude.ai/api/mcp/auth_callback", true)]
    [InlineData("http://127.0.0.1:3118/callback", true)]
    [InlineData("http://localhost/callback", true)]
    [InlineData("http://[::1]:5000/cb", true)]
    [InlineData("http://example.com/callback", false)]
    [InlineData("http://192.168.1.5/callback", false)]
    [InlineData("myapp://callback", false)]
    [InlineData("urn:ietf:wg:oauth:2.0:oob", false)]
    [InlineData("javascript:alert(1)", false)]
    [InlineData("https://claude.ai/cb#frag", false)]
    [InlineData("https://user:pass@claude.ai/cb", false)]
    [InlineData("https://claude.ai\\@evil.example/cb", false)]
    [InlineData("/relative", false)]
    [InlineData("", false)]
    [InlineData(null, false)]
    public void A_client_that_registered_itself_may_name_https_or_this_machine_and_nothing_else(string? uri, bool expected) =>
        Assert.Equal(expected, OAuthRules.IsAcceptableSelfRegisteredRedirect(uri, out _));

    [Theory]
    [InlineData("https://claude.ai/api/mcp/auth_callback", "https://claude.ai/api/mcp/auth_callback", true)]
    [InlineData("https://claude.ai/api/mcp/auth_callback", "https://claude.ai/api/mcp/auth_callback/", false)]
    [InlineData("https://claude.ai/api/mcp/auth_callback", "https://claude.ai/api/mcp/auth_callback?x=1", false)]
    [InlineData("https://claude.ai/api/mcp/auth_callback", "https://claude.ai/api/mcp/other", false)]
    [InlineData("https://claude.ai/api/mcp/auth_callback", "https://claude.ai:8443/api/mcp/auth_callback", false)]
    [InlineData("https://claude.ai/api/mcp/auth_callback", "https://evil.example/api/mcp/auth_callback", false)]
    // RFC 8252 §7.3: a loopback address matches whatever the port, and only the same host spelling.
    [InlineData("http://localhost/callback", "http://localhost:3118/callback", true)]
    [InlineData("http://127.0.0.1/callback", "http://127.0.0.1:61234/callback", true)]
    [InlineData("http://127.0.0.1:3118/callback", "http://127.0.0.1:9/callback", true)]
    [InlineData("http://localhost/callback", "http://127.0.0.1:3118/callback", false)]
    [InlineData("http://127.0.0.1/callback", "http://127.0.0.1:3118/other", false)]
    [InlineData("http://127.0.0.1/callback", "http://127.0.0.1:3118/callback?x=1", false)]
    [InlineData("http://127.0.0.1/callback", "https://127.0.0.1:3118/callback", false)]
    [InlineData("https://claude.ai/cb", "http://localhost:3118/cb", false)]
    public void A_redirect_is_the_clients_own_exactly_and_a_loopback_one_whatever_its_port(string registered, string requested, bool expected) =>
        Assert.Equal(expected, OAuthRules.RedirectMatchesExactly(registered, requested));

    // ---------------------------------------------------------------- dynamic registration

    private static (bool Ok, McpAuth.Registration? Registration, string? Code) Register(string json)
    {
        using JsonDocument body = JsonDocument.Parse(json);
        bool ok = McpAuth.TryReadRegistration(body.RootElement, out McpAuth.Registration? registration, out string? code, out _);

        return (ok, registration, code);
    }

    [Fact]
    public void A_public_client_asking_for_the_code_grant_is_registered_with_its_name_cleaned()
    {
        (bool ok, McpAuth.Registration? registration, _) = Register(
            """{"client_name":"  Claude\u0007  \n AI ","redirect_uris":["https://claude.ai/api/mcp/auth_callback"],"token_endpoint_auth_method":"none","grant_types":["authorization_code","refresh_token"],"response_types":["code"]}""");

        Assert.True(ok);
        Assert.Equal("Claude AI", registration!.Name);
        Assert.Equal(["https://claude.ai/api/mcp/auth_callback"], registration.RedirectUris);
    }

    [Theory]
    [InlineData("""{"redirect_uris":[]}""", "invalid_redirect_uri")]
    [InlineData("""{"client_name":"x"}""", "invalid_redirect_uri")]
    [InlineData("""{"redirect_uris":["http://evil.example/cb"]}""", "invalid_redirect_uri")]
    [InlineData("""{"redirect_uris":["myapp://cb"]}""", "invalid_redirect_uri")]
    [InlineData("""{"redirect_uris":[7]}""", "invalid_redirect_uri")]
    [InlineData("""{"redirect_uris":["https://a.example/cb"],"token_endpoint_auth_method":"client_secret_basic"}""", "invalid_client_metadata")]
    [InlineData("""{"redirect_uris":["https://a.example/cb"],"grant_types":["implicit"]}""", "invalid_client_metadata")]
    [InlineData("""{"redirect_uris":["https://a.example/cb"],"response_types":["token"]}""", "invalid_client_metadata")]
    [InlineData("[]", "invalid_client_metadata")]
    public void A_registration_this_server_would_have_to_misread_is_refused_in_rfc_7591s_words(string json, string expected)
    {
        (bool ok, _, string? code) = Register(json);

        Assert.False(ok);
        Assert.Equal(expected, code);
    }

    [Fact]
    public void A_client_with_no_name_is_shown_as_an_unnamed_mcp_client_and_a_long_one_is_cut()
    {
        Assert.Equal("An MCP client", Register("""{"redirect_uris":["https://a.example/cb"]}""").Registration!.Name);
        Assert.Equal(100, McpAuth.Clean(new string('x', 400)).Length);
        Assert.Equal(string.Empty, McpAuth.Clean("\u0001\u0002"));
    }

    [Fact]
    public void One_address_may_register_only_so_many_clients_an_hour()
    {
        string address = "203.0.113." + Guid.NewGuid().ToString("N")[..2];
        DateTimeOffset now = DateTimeOffset.UtcNow;

        for (int i = 0; i < McpAuth.MostPerAddressPerHour; i++)
        {
            Assert.True(McpAuth.MayRegister(address, now));
        }

        Assert.False(McpAuth.MayRegister(address, now));
        Assert.True(McpAuth.MayRegister(address, now.AddMinutes(61)));
    }

    // ---------------------------------------------------------------- metadata documents

    private const string Id = "https://app.example/oauth/client.json";

    private static string Document(string? clientId = Id, string extra = "") =>
        $$"""{"client_id":"{{clientId}}","client_name":"Example MCP Client","redirect_uris":["http://127.0.0.1:3000/callback","https://app.example/cb"]{{extra}}}""";

    [Fact]
    public void A_document_that_names_its_own_address_is_a_client()
    {
        Assert.True(ClientMetadataDocuments.TryRead(Id, Document(extra: ",\"token_endpoint_auth_method\":\"none\",\"grant_types\":[\"authorization_code\"]"), out var document, out _));
        Assert.Equal("Example MCP Client", document!.Title);
        Assert.Equal(2, document.RedirectUris.Length);
    }

    [Theory]
    [InlineData("""{"client_id":"https://other.example/client.json","client_name":"x","redirect_uris":["https://a.example/cb"]}""")]
    [InlineData("""{"client_name":"x","redirect_uris":["https://a.example/cb"]}""")]
    [InlineData("""{"client_id":"https://app.example/oauth/client.json","redirect_uris":["https://a.example/cb"]}""")]
    [InlineData("""{"client_id":"https://app.example/oauth/client.json","client_name":"x"}""")]
    [InlineData("""{"client_id":"https://app.example/oauth/client.json","client_name":"x","redirect_uris":["http://evil.example/cb"]}""")]
    [InlineData("""{"client_id":"https://app.example/oauth/client.json","client_name":"x","redirect_uris":["https://a.example/cb"],"client_secret":"s"}""")]
    [InlineData("""{"client_id":"https://app.example/oauth/client.json","client_name":"x","redirect_uris":["https://a.example/cb"],"token_endpoint_auth_method":"private_key_jwt"}""")]
    [InlineData("""{"client_id":"https://app.example/oauth/client.json","client_name":"x","redirect_uris":["https://a.example/cb"],"grant_types":["client_credentials"]}""")]
    [InlineData("not json")]
    [InlineData("[]")]
    public void A_document_that_is_not_the_clients_own_or_asks_for_what_is_not_offered_is_refused(string json) =>
        Assert.False(ClientMetadataDocuments.TryRead(Id, json, out _, out string? error) || error is null);

    [Theory]
    [InlineData("https://app.example/oauth/client.json", true)]
    [InlineData("https://claude.ai/oauth/claude-code-client-metadata", true)]
    [InlineData("http://app.example/client.json", false)]
    [InlineData("https://app.example", false)]
    [InlineData("https://app.example/", false)]
    [InlineData("https://user@app.example/client.json", false)]
    [InlineData("https://app.example/client.json#x", false)]
    [InlineData("https://app.example/a/../client.json", false)]
    [InlineData("https://app.example/a\\b.json", false)]
    [InlineData("ftp://app.example/client.json", false)]
    public void A_client_id_that_is_a_url_is_a_plain_https_address_with_a_path(string id, bool expected) =>
        Assert.Equal(expected, ClientMetadataDocuments.IsAcceptableId(id, out _));

    private sealed class Answering(Func<HttpRequestMessage, HttpResponseMessage> answer) : HttpMessageHandler
    {
        public int Calls { get; private set; }

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            Calls++;
            return Task.FromResult(answer(request));
        }
    }

    private static HttpResponseMessage Json(string body, string type = "application/json") =>
        new(HttpStatusCode.OK) { Content = new StringContent(body, Encoding.UTF8, type) };

    private static readonly Func<string, IPAddress[]> Public = _ => [IPAddress.Parse("93.184.216.34")];

    [Fact]
    public async Task A_document_is_read_from_its_address_and_checked_against_it()
    {
        using HttpClient http = new(new Answering(_ => Json(Document())));

        (ClientMetadataDocuments.Document? document, string? error) = await ClientMetadataDocuments
            .FetchAsync(Id, allowPrivate: false, CancellationToken.None, http, Public);

        Assert.Null(error);
        Assert.Equal("Example MCP Client", document!.Title);
    }

    [Fact]
    public async Task A_document_that_is_not_json_that_answers_an_error_or_that_is_too_large_is_not_a_client()
    {
        foreach (HttpClient http in new[]
        {
            new HttpClient(new Answering(_ => Json(Document(), "text/html"))),
            new HttpClient(new Answering(_ => new HttpResponseMessage(HttpStatusCode.NotFound))),
            new HttpClient(new Answering(_ => new HttpResponseMessage(HttpStatusCode.Redirect))),
            new HttpClient(new Answering(_ => Json(Document(extra: ",\"pad\":\"" + new string('x', ClientMetadataDocuments.MostBytes) + "\"")))),
        })
        {
            using (http)
            {
                (ClientMetadataDocuments.Document? document, string? error) = await ClientMetadataDocuments
                    .FetchAsync(Id, allowPrivate: false, CancellationToken.None, http, Public);

                Assert.Null(document);
                Assert.False(string.IsNullOrEmpty(error));
            }
        }
    }

    [Theory]
    [InlineData("https://127.0.0.1/client.json", "127.0.0.1")]
    [InlineData("https://169.254.169.254/latest/meta-data/client.json", "169.254.169.254")]
    [InlineData("https://10.0.0.5/client.json", "10.0.0.5")]
    [InlineData("https://[::1]/client.json", "::1")]
    [InlineData("https://192.168.1.1/client.json", "192.168.1.1")]
    public async Task A_client_id_that_points_inside_the_network_is_never_fetched(string id, string address)
    {
        Answering handler = new(_ => Json(Document(id)));
        using HttpClient http = new(handler);

        (ClientMetadataDocuments.Document? document, string? error) = await ClientMetadataDocuments
            .FetchAsync(id, allowPrivate: false, CancellationToken.None, http);

        Assert.Null(document);
        Assert.Contains("private, loopback or link-local", error, StringComparison.Ordinal);
        Assert.Contains(address, error, StringComparison.Ordinal);
        Assert.Equal(0, handler.Calls);
    }

    [Fact]
    public async Task A_name_that_resolves_inside_the_network_is_never_fetched_either()
    {
        Answering handler = new(_ => Json(Document()));
        using HttpClient http = new(handler);

        (ClientMetadataDocuments.Document? document, string? error) = await ClientMetadataDocuments
            .FetchAsync(Id, allowPrivate: false, CancellationToken.None, http, _ => [IPAddress.Parse("93.184.216.34"), IPAddress.Parse("10.1.2.3")]);

        Assert.Null(document);
        Assert.Contains("10.1.2.3", error, StringComparison.Ordinal);
        Assert.Equal(0, handler.Calls);
    }

    // ---------------------------------------------------------------- tokens for the endpoint, and nowhere else

    [Fact]
    public void A_token_for_the_endpoint_has_a_scope_of_its_own()
    {
        Assert.Equal("mcp", SessionScopes.McpAudience);
        Assert.NotEqual(SessionScopes.ArcGis, SessionScopes.McpAudience);
        Assert.True(SessionScopes.IsNativeAdministration("/admin/members"));
    }
}
