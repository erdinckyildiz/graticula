using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Net.Http;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using Graticula.Platform.Admin;
using Graticula.Platform.Identity;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.DependencyInjection;

namespace Graticula.Host.Mcp;

/// <summary>What an administrator allows a remote MCP connector to do about signing in — ADR-342 §5.1.</summary>
[Flags]
internal enum McpSignIn
{
    /// <summary>Nothing: <c>/mcp</c> takes a token its user was handed, as ADR-341 has it.</summary>
    None = 0,

    /// <summary>
    /// A connector may sign a member in through OAuth (MCP authorization 2025-11-25): the metadata documents are served,
    /// an anonymous <c>/mcp</c> request is answered 401, and an app an administrator registered may ask for a token for the
    /// MCP endpoint.
    /// </summary>
    SignIn = 1,

    /// <summary>A client may register itself — RFC 7591 dynamic client registration.</summary>
    Dynamic = 2,

    /// <summary>A client may be a URL whose document this server reads — OAuth Client ID Metadata Documents.</summary>
    Metadata = 4,
}

/// <summary>
/// MCP authorization — the 2025-11-25 specification's protected-resource side of it, and the pieces the existing OAuth server
/// (ADR-076) lacked to be the authorization server it names — ADR-342.
/// </summary>
/// <remarks>
/// <para>
/// <b>One authorization server.</b> <c>/sharing/rest/oauth2/*</c> is it. What this file adds is the RFC 9728 and RFC 8414
/// documents that let a client find it, the RFC 7591 endpoint, and the pure rules (the resource's canonical form, the
/// challenge, a client's document) that the endpoints and the tests share. Specification:
/// https://modelcontextprotocol.io/specification/2025-11-25/basic/authorization.
/// </para>
/// </remarks>
internal static class McpAuth
{
    /// <summary>The one scope: use this server's MCP tools as the member who signed in.</summary>
    public const string Scope = "mcp";

    /// <summary>The scope a client adds to be given a refresh token (Claude does, when the server lists it).</summary>
    public const string OfflineAccess = "offline_access";

    /// <summary>Most clients of each self-made kind a deployment keeps — ADR-342 §5.3 (INFERRED).</summary>
    public const int MostSelfMadeClients = 500;

    /// <summary>How long a read metadata document is believed before it is read again — ADR-342 §5.3 (INFERRED).</summary>
    public static readonly TimeSpan DocumentLifetime = TimeSpan.FromHours(1);

    private const string Root = "/sharing/rest/oauth2";

    private static readonly string[] Header = ["header"];
    private static readonly string[] Grants = ["authorization_code", "refresh_token"];
    private static readonly string[] CodeOnly = ["code"];
    private static readonly string[] NoAuthentication = ["none"];
    private static readonly string[] OnlyS256 = ["S256"];
    private static readonly string[] Scopes = [Scope, OfflineAccess];
    private static readonly string[] ScopeOnly = [Scope];

    /// <summary>What a stored setting says about sign-in.</summary>
    /// <param name="stored">The stored value, or null.</param>
    /// <returns>The sign-in switches; none when MCP is off or the value names none.</returns>
    public static McpSignIn Parse(string? stored)
    {
        if (stored is null || stored == "off")
        {
            return McpSignIn.None;
        }

        McpSignIn result = McpSignIn.None;

        foreach (string part in stored.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
        {
            result |= part switch
            {
                "signin" => McpSignIn.SignIn,
                "register-dynamic" => McpSignIn.Dynamic,
                "register-metadata" => McpSignIn.Metadata,
                _ => McpSignIn.None,
            };
        }

        // Registration without sign-in means nothing: a client that registered could never be given a token.
        return (result & McpSignIn.SignIn) == 0 ? McpSignIn.None : result;
    }

    /// <summary>The stored value for these tiers and these sign-in switches.</summary>
    /// <param name="tiers">The tiers.</param>
    /// <param name="signIn">The sign-in switches.</param>
    /// <returns>The value.</returns>
    public static string Format(McpTiers tiers, McpSignIn signIn)
    {
        string basic = McpEndpoints.Format(tiers);

        if (tiers == McpTiers.None || (signIn & McpSignIn.SignIn) == 0)
        {
            return basic;
        }

        return basic + ",signin"
            + ((signIn & McpSignIn.Dynamic) != 0 ? ",register-dynamic" : string.Empty)
            + ((signIn & McpSignIn.Metadata) != 0 ? ",register-metadata" : string.Empty);
    }

    /// <summary>Reads what this organisation's setting says.</summary>
    /// <param name="settings">The store.</param>
    /// <param name="cancellation">Cancellation.</param>
    /// <returns>The tiers and the sign-in switches.</returns>
    public static async Task<(McpTiers Tiers, McpSignIn SignIn)> ReadAsync(IServerSettingStore settings, CancellationToken cancellation)
    {
        ArgumentNullException.ThrowIfNull(settings);

        string? stored = (await settings.ReadAsync(McpEndpoints.Setting, cancellation).ConfigureAwait(false))?.Value;
        McpTiers tiers = McpEndpoints.Parse(stored);

        return (tiers, tiers == McpTiers.None ? McpSignIn.None : Parse(stored));
    }

    // ---------------------------------------------------------------- the addresses

    /// <summary>The origin this request was made to: <c>https://host[:port]</c>, which is the issuer.</summary>
    /// <param name="request">The request.</param>
    /// <returns>The origin, with no trailing slash.</returns>
    public static string Origin(HttpRequest request)
    {
        ArgumentNullException.ThrowIfNull(request);

        return $"{request.Scheme}://{request.Host.Value}";
    }

    /// <summary>The MCP endpoint's canonical URI as this request reaches it — RFC 8707 §2, MCP authorization §Canonical Server URI.</summary>
    /// <param name="request">The request.</param>
    /// <returns>For example <c>https://host/mcp</c>.</returns>
    public static string ResourceOf(HttpRequest request) =>
        Origin(request) + request.PathBase.Value?.TrimEnd('/') + McpEndpoints.Path;

    /// <summary>
    /// Where the protected-resource metadata for the MCP endpoint this request reached is — RFC 9728 §3.1, the path inserted
    /// after the well-known prefix: <c>/mcp</c>'s, or a catalog's at <c>/mcp/{id}</c> (ADR-344 §5.3).
    /// </summary>
    /// <param name="request">A request to <c>/mcp</c> or to a catalog.</param>
    /// <returns>The URL.</returns>
    public static string MetadataUrlOf(HttpRequest request)
    {
        ArgumentNullException.ThrowIfNull(request);

        string path = request.Path.StartsWithSegments(McpEndpoints.Path) ? request.Path.Value!.TrimEnd('/') : McpEndpoints.Path;
        return Origin(request) + "/.well-known/oauth-protected-resource" + request.PathBase.Value?.TrimEnd('/') + path;
    }

    /// <summary>
    /// Whether a <c>resource</c> names this server's MCP endpoint or one of its catalogs, <c>/mcp/{id}</c> or
    /// <c>/mcp/default</c> — ADR-344 §5.3, §5.9 (p). A
    /// token asked for either opens both: a catalog narrows what a model is offered, not what its member may do, so it is
    /// not a boundary a token needs to be held to (ADR-344 §5.8 (n), INFERRED).
    /// </summary>
    /// <param name="asked">The parameter.</param>
    /// <param name="canonical">The endpoint's canonical URI (<see cref="ResourceOf"/>).</param>
    /// <returns>Whether it is the endpoint or a catalog of it.</returns>
    public static bool IsMcpResource(string? asked, string canonical)
    {
        if (IsThisResource(asked, canonical))
        {
            return true;
        }

        if (asked is null || !Uri.TryCreate(asked, UriKind.Absolute, out Uri? want))
        {
            return false;
        }

        string last = want.AbsolutePath.TrimEnd('/').Split('/')[^1];
        return (McpEndpoints.IsCatalogId(last) || McpEndpoints.IsDefaultCatalog(last)) && IsThisResource(asked, canonical + "/" + last);
    }

    /// <summary>The <c>WWW-Authenticate</c> value for a request that needs a token — RFC 9728 §5.1, RFC 6750 §3.</summary>
    /// <param name="request">The request.</param>
    /// <param name="error">RFC 6750's <c>invalid_token</c> when a token was sent and refused, else null.</param>
    /// <param name="description">A sentence for a person, with <paramref name="error"/>.</param>
    /// <returns>The header value.</returns>
    public static string Challenge(HttpRequest request, string? error = null, string? description = null)
    {
        StringBuilder value = new("Bearer ");

        if (error is not null)
        {
            value.Append("error=\"").Append(error).Append("\", ");

            if (description is not null)
            {
                value.Append("error_description=\"").Append(description.Replace("\"", "'", StringComparison.Ordinal)).Append("\", ");
            }
        }

        return value.Append("resource_metadata=\"").Append(MetadataUrlOf(request)).Append("\", scope=\"").Append(Scope).Append('"').ToString();
    }

    /// <summary>
    /// Whether a <c>resource</c> parameter names this MCP endpoint — RFC 8707, MCP authorization §Resource Parameter
    /// Implementation. Scheme and host are compared without case and the default port is the same as none; one trailing
    /// slash is tolerated (the specification's note); a query or a fragment is never the endpoint.
    /// </summary>
    /// <param name="asked">The parameter.</param>
    /// <param name="canonical">The endpoint's canonical URI (<see cref="ResourceOf"/>).</param>
    /// <returns>Whether it is the endpoint.</returns>
    public static bool IsThisResource(string? asked, string canonical)
    {
        if (string.IsNullOrEmpty(asked) || asked.Length > 2048
            || !Uri.TryCreate(asked, UriKind.Absolute, out Uri? want)
            || !Uri.TryCreate(canonical, UriKind.Absolute, out Uri? have)
            || want.Query.Length > 0 || want.Fragment.Length > 0 || want.UserInfo.Length > 0
            || asked.Contains('?', StringComparison.Ordinal) || asked.Contains('#', StringComparison.Ordinal))
        {
            return false;
        }

        return string.Equals(want.Scheme, have.Scheme, StringComparison.OrdinalIgnoreCase)
            && string.Equals(want.IdnHost, have.IdnHost, StringComparison.OrdinalIgnoreCase)
            && want.Port == have.Port
            && string.Equals(want.AbsolutePath.TrimEnd('/'), have.AbsolutePath.TrimEnd('/'), StringComparison.Ordinal);
    }

    // ---------------------------------------------------------------- the documents

    /// <summary>Maps the metadata documents and the registration endpoint.</summary>
    /// <param name="app">The application.</param>
    public static void Map(WebApplication app)
    {
        ArgumentNullException.ThrowIfNull(app);

        app.MapGet("/.well-known/oauth-protected-resource", ProtectedResourceAsync);
        app.MapGet("/.well-known/oauth-protected-resource/{**rest}", ProtectedResourceAsync);
        app.MapGet("/.well-known/oauth-authorization-server", AuthorizationServerAsync);
        app.MapPost($"{Root}/register", RegisterAsync).Governed(SharingGovernedExtensions.Public).DisableAntiforgery();
    }

    /// <summary>RFC 9728 — which authorization server issues tokens for this endpoint.</summary>
    private static async Task ProtectedResourceAsync(HttpContext context, IServerSettingStore settings)
    {
        (McpTiers tiers, McpSignIn signIn) = await ReadAsync(settings, context.RequestAborted).ConfigureAwait(false);
        string rest = (context.Request.RouteValues["rest"] as string)?.Trim('/') ?? string.Empty;

        // The path-suffixed form (RFC 9728 §3.1) for the endpoint, and the root form; and the endpoint under the two path
        // bases the portal answers at (/studio, /portal), which a client given that address derives its own from.
        // A catalog's own, /mcp/{id} (ADR-344 §5.3), under either base too. Whether the catalog exists, or whom it is shared
        // with, is not said here: the document names only where tokens come from, the same for every catalog.
        string? catalog = null;

        if (rest.Split('/') is [.. var head, "mcp", var id] && (McpEndpoints.IsCatalogId(id) || McpEndpoints.IsDefaultCatalog(id)))
        {
            catalog = id;
            rest = string.Join('/', [.. head, "mcp"]);
        }

        string? pathBase = rest switch
        {
            "" when catalog is null => string.Empty,
            "mcp" => string.Empty,
            "studio/mcp" => "/studio",
            "portal/mcp" => "/portal",
            _ => null,
        };

        if (tiers == McpTiers.None || (signIn & McpSignIn.SignIn) == 0 || pathBase is null)
        {
            await NotFoundAsync(context).ConfigureAwait(false);
            return;
        }

        string origin = Origin(context.Request);

        await DocumentAsync(context, new Dictionary<string, object?>
        {
            ["resource"] = origin + pathBase + McpEndpoints.Path + (catalog is null ? "" : "/" + catalog),
            ["authorization_servers"] = new[] { origin },
            ["scopes_supported"] = ScopeOnly,
            ["bearer_methods_supported"] = Header,
            ["resource_name"] = "Graticula MCP",
        }).ConfigureAwait(false);
    }

    /// <summary>RFC 8414 — where this server's OAuth endpoints are and what they support, for MCP.</summary>
    private static async Task AuthorizationServerAsync(HttpContext context, IServerSettingStore settings)
    {
        (McpTiers tiers, McpSignIn signIn) = await ReadAsync(settings, context.RequestAborted).ConfigureAwait(false);

        if (tiers == McpTiers.None || (signIn & McpSignIn.SignIn) == 0)
        {
            await NotFoundAsync(context).ConfigureAwait(false);
            return;
        }

        string origin = Origin(context.Request);
        Dictionary<string, object?> document = new()
        {
            ["issuer"] = origin,
            ["authorization_endpoint"] = origin + Root + "/authorize",
            ["token_endpoint"] = origin + Root + "/token",
            ["revocation_endpoint"] = origin + Root + "/revokeToken",
            ["response_types_supported"] = CodeOnly,
            ["grant_types_supported"] = Grants,
            ["token_endpoint_auth_methods_supported"] = NoAuthentication,

            // MCP authorization §Authorization Code Protection: a client MUST refuse to proceed when this is absent. For the
            // MCP flow S256 is the only method accepted; the older ArcGIS apps' `plain` is not offered to a connector.
            ["code_challenge_methods_supported"] = OnlyS256,
            ["scopes_supported"] = Scopes,
        };

        if ((signIn & McpSignIn.Dynamic) != 0)
        {
            document["registration_endpoint"] = origin + Root + "/register";
        }

        if ((signIn & McpSignIn.Metadata) != 0)
        {
            document["client_id_metadata_document_supported"] = true;
        }

        await DocumentAsync(context, document).ConfigureAwait(false);
    }

    private static Task NotFoundAsync(HttpContext context)
    {
        context.Response.StatusCode = StatusCodes.Status404NotFound;
        context.Response.Headers.CacheControl = "no-store";
        return Task.CompletedTask;
    }

    private static async Task DocumentAsync(HttpContext context, Dictionary<string, object?> document)
    {
        // Public documents: any page may read them (a browser-based MCP client such as the MCP Inspector does), which is
        // the same as any other client reading them. Nothing here is a secret and nothing is sent with credentials.
        context.Response.Headers.AccessControlAllowOrigin = "*";
        context.Response.Headers.CacheControl = "public, max-age=60";
        await Results.Json(document).ExecuteAsync(context).ConfigureAwait(false);
    }

    // ---------------------------------------------------------------- dynamic registration

    /// <summary>What RFC 7591 asked to be registered, once checked.</summary>
    /// <param name="Name">What the sign-in page shows.</param>
    /// <param name="RedirectUris">Where a code may be sent.</param>
    internal sealed record Registration(string Name, string[] RedirectUris);

    /// <summary>
    /// Reads a client registration request — RFC 7591 §2 and §3.2.2 — keeping only what this server supports: a public client,
    /// the authorization code grant, https or loopback redirects.
    /// </summary>
    /// <param name="body">The request's JSON.</param>
    /// <param name="registration">What it asks for, when it is acceptable.</param>
    /// <param name="code">RFC 7591's <c>error</c>, when it is not.</param>
    /// <param name="description">Why not.</param>
    /// <returns>Whether it is acceptable.</returns>
    internal static bool TryReadRegistration(
        JsonElement body, out Registration? registration, out string? code, out string? description)
    {
        registration = null;
        code = null;
        description = null;

        if (body.ValueKind != JsonValueKind.Object)
        {
            (code, description) = ("invalid_client_metadata", "The request body must be a JSON object.");
            return false;
        }

        if (!body.TryGetProperty("redirect_uris", out JsonElement uris) || uris.ValueKind != JsonValueKind.Array
            || uris.GetArrayLength() is 0 or > 20)
        {
            (code, description) = ("invalid_redirect_uri", "redirect_uris must be an array of one to twenty addresses.");
            return false;
        }

        List<string> redirects = [];

        foreach (JsonElement uri in uris.EnumerateArray())
        {
            string? why = null;

            if (uri.ValueKind != JsonValueKind.String
                || !OAuthRules.IsAcceptableSelfRegisteredRedirect(uri.GetString(), out why))
            {
                (code, description) = ("invalid_redirect_uri", why ?? "A redirect URI must be a string.");
                return false;
            }

            redirects.Add(uri.GetString()!);
        }

        // A public client only: this server keeps no secret for a client that registered itself, and says so rather than
        // issuing one that nothing would check (RFC 7591 §3.2.1 allows the server to replace what it does not support, but
        // a client that asked for a secret needs to be told it will not have one).
        if (body.TryGetProperty("token_endpoint_auth_method", out JsonElement method)
            && !(method.ValueKind == JsonValueKind.String && method.GetString() == "none"))
        {
            (code, description) = ("invalid_client_metadata", "Only token_endpoint_auth_method \"none\" is supported: a client that registers itself is a public client.");
            return false;
        }

        if (!OnlyFrom(body, "grant_types", Grants)
            || !OnlyFrom(body, "response_types", CodeOnly))
        {
            (code, description) = ("invalid_client_metadata", "grant_types may be authorization_code and refresh_token, and response_types code.");
            return false;
        }

        string name = body.TryGetProperty("client_name", out JsonElement title) && title.ValueKind == JsonValueKind.String
            ? Clean(title.GetString())
            : string.Empty;

        registration = new Registration(name.Length == 0 ? "An MCP client" : name, [.. redirects]);

        return true;
    }

    private static bool OnlyFrom(JsonElement body, string property, string[] allowed) =>
        !body.TryGetProperty(property, out JsonElement list)
        || (list.ValueKind == JsonValueKind.Array
            && list.EnumerateArray().All(v => v.ValueKind == JsonValueKind.String && allowed.Contains(v.GetString())));

    /// <summary>A name as the sign-in page may show it: no control characters, at most 100 characters.</summary>
    /// <param name="name">What the client said.</param>
    /// <returns>The cleaned name, possibly empty.</returns>
    internal static string Clean(string? name)
    {
        if (string.IsNullOrWhiteSpace(name))
        {
            return string.Empty;
        }

        // Control characters, and the format characters (bidirectional overrides and isolates, zero-width joiners and spaces)
        // and the line and paragraph separators with them: a name that reads one way on the page and another in the source
        // is how a consent page is made to say what its client chose.
        string cleaned = new([.. name.Where(c => !char.IsControl(c) && CharUnicodeInfo.GetUnicodeCategory(c) is not
            (UnicodeCategory.Format or UnicodeCategory.LineSeparator or UnicodeCategory.ParagraphSeparator))]);
        cleaned = string.Join(' ', cleaned.Split(' ', StringSplitOptions.RemoveEmptyEntries));

        return cleaned.Length > 100 ? cleaned[..100] : cleaned;
    }

    private static readonly ConcurrentDictionary<string, Queue<DateTimeOffset>> Registered = new();

    /// <summary>Most registrations one address may make in an hour — ADR-342 §5.3 (INFERRED).</summary>
    public const int MostPerAddressPerHour = 60;

    /// <summary>
    /// How long after a refresh token was rotated its presentation is still taken for a retry rather than a replay — a client
    /// whose response was lost sends it again. ADR-342 §5.6 (INFERRED).
    /// </summary>
    public static readonly TimeSpan RotationGrace = TimeSpan.FromSeconds(10);

    /// <summary>Most self-made clients one address may have at once, whatever the global limit — ADR-342 §5.3 (INFERRED).</summary>
    public const int MostLivePerAddress = 20;

    /// <summary>How long a self-made client that nobody signed in through is kept — ADR-342 §5.3 (INFERRED).</summary>
    public static readonly TimeSpan UnusedClientLifetime = TimeSpan.FromHours(1);

    private static readonly ConcurrentDictionary<string, (DateTimeOffset At, string Error)> FailedDocuments = new();

    /// <summary>How long a document that could not be read is not asked for again — ADR-342 §5.3 (INFERRED).</summary>
    public static readonly TimeSpan FailedDocumentMemory = TimeSpan.FromMinutes(5);

    /// <summary>The reason a document's last read failed, while it is remembered.</summary>
    /// <param name="url">The client id.</param>
    /// <param name="now">The time.</param>
    /// <returns>The reason, or null.</returns>
    internal static string? RecentFailure(string url, DateTimeOffset now) =>
        FailedDocuments.TryGetValue(url, out (DateTimeOffset At, string Error) held) && now - held.At < FailedDocumentMemory ? held.Error : null;

    /// <summary>Remembers that a document could not be read, so the same address is not fetched again at once.</summary>
    /// <param name="url">The client id.</param>
    /// <param name="error">Why.</param>
    /// <param name="now">The time.</param>
    internal static void NoteFailure(string url, string error, DateTimeOffset now)
    {
        if (FailedDocuments.Count >= 1000)
        {
            foreach (string stale in FailedDocuments.Where(p => now - p.Value.At >= FailedDocumentMemory).Select(p => p.Key).ToList())
            {
                FailedDocuments.TryRemove(stale, out _);
            }

            if (FailedDocuments.Count >= 1000)
            {
                return;
            }
        }

        FailedDocuments[url] = (now, error);
    }

    /// <summary>Whether this address may register another client now, and counts it if so.</summary>
    /// <param name="address">The caller's address.</param>
    /// <param name="now">The time.</param>
    /// <returns>Whether it may.</returns>
    internal static bool MayRegister(string address, DateTimeOffset now)
    {
        Queue<DateTimeOffset> times = Registered.GetOrAdd(address, _ => new Queue<DateTimeOffset>());

        lock (times)
        {
            while (times.Count > 0 && now - times.Peek() > TimeSpan.FromHours(1))
            {
                times.Dequeue();
            }

            if (times.Count >= MostPerAddressPerHour)
            {
                return false;
            }

            times.Enqueue(now);
        }

        if (Registered.Count > 10_000)
        {
            foreach (string stale in Registered.Where(p => { lock (p.Value) { return p.Value.Count == 0 || now - p.Value.Peek() > TimeSpan.FromHours(1); } }).Select(p => p.Key).ToList())
            {
                Registered.TryRemove(stale, out _);
            }
        }

        return true;
    }

    /// <summary>
    /// <c>POST /sharing/rest/oauth2/register</c> — RFC 7591, only while an administrator has allowed a client to register
    /// itself (ADR-342 §5.3). Answers 404 otherwise, as though the endpoint did not exist, which is what the server's
    /// metadata says too.
    /// </summary>
    private static async Task RegisterAsync(
        HttpContext context, IServerSettingStore settings, IOAuthStore store, IAuditLog audit, CancellationToken cancellation)
    {
        context.Response.Headers.CacheControl = "no-store";
        (McpTiers tiers, McpSignIn signIn) = await ReadAsync(settings, cancellation).ConfigureAwait(false);

        if (tiers == McpTiers.None || (signIn & (McpSignIn.SignIn | McpSignIn.Dynamic)) != (McpSignIn.SignIn | McpSignIn.Dynamic))
        {
            await Results.Json(
                new { error = "registration_not_supported", error_description = "This server does not let a client register itself. An administrator can allow it in Studio, Organization › Settings › AI assistants, AI clients (MCP)." },
                statusCode: StatusCodes.Status404NotFound).ExecuteAsync(context).ConfigureAwait(false);
            return;
        }

        string address = CallerAddress.Of(context)?.ToString() ?? "unknown";

        if (!MayRegister(address, DateTimeOffset.UtcNow))
        {
            await Results.Json(
                new { error = "temporarily_unavailable", error_description = "Too many registrations from this address. Try again later." },
                statusCode: StatusCodes.Status429TooManyRequests).ExecuteAsync(context).ConfigureAwait(false);
            return;
        }

        JsonElement body;

        try
        {
            using MemoryStream kept = new();
            await ReadBoundedAsync(context.Request.Body, kept, 16 * 1024, cancellation).ConfigureAwait(false);
            using JsonDocument document = JsonDocument.Parse(kept.ToArray());
            body = document.RootElement.Clone();
        }
        catch (Exception e) when (e is JsonException or InvalidDataException)
        {
            await Results.Json(
                new { error = "invalid_client_metadata", error_description = "The body must be a JSON object of at most 16 KiB." },
                statusCode: StatusCodes.Status400BadRequest).ExecuteAsync(context).ConfigureAwait(false);
            return;
        }

        if (!TryReadRegistration(body, out Registration? registration, out string? code, out string? description))
        {
            await Results.Json(new { error = code, error_description = description }, statusCode: StatusCodes.Status400BadRequest)
                .ExecuteAsync(context).ConfigureAwait(false);
            return;
        }

        string clientId = "mcp_" + Convert.ToHexString(RandomNumberGenerator.GetBytes(12)).ToLowerInvariant();

        if (!await store.RegisterClientAsync(clientId, registration!.Name, registration.RedirectUris, OAuthClientKind.Dynamic, MostSelfMadeClients, cancellation, address, MostLivePerAddress)
                .ConfigureAwait(false))
        {
            await Results.Json(
                new { error = "temporarily_unavailable", error_description = "This server holds as many self-registered clients as it will. An administrator can remove unused ones." },
                statusCode: StatusCodes.Status503ServiceUnavailable).ExecuteAsync(context).ConfigureAwait(false);
            return;
        }

        await audit.RecordAsync(
            new AuditEvent(Guid.Empty, "(client)", address, "oauth.client.register", clientId,
                JsonSerializer.Serialize(new { kind = "dynamic", name = registration.Name, redirects = registration.RedirectUris.Length }), true),
            cancellation).ConfigureAwait(false);

        await Results.Json(new Dictionary<string, object?>
        {
            ["client_id"] = clientId,
            ["client_id_issued_at"] = DateTimeOffset.UtcNow.ToUnixTimeSeconds(),
            ["client_name"] = registration.Name,
            ["redirect_uris"] = registration.RedirectUris,
            ["grant_types"] = Grants,
            ["response_types"] = CodeOnly,
            ["token_endpoint_auth_method"] = "none",
            ["scope"] = Scope,
        }, statusCode: StatusCodes.Status201Created).ExecuteAsync(context).ConfigureAwait(false);
    }

    internal static async Task ReadBoundedAsync(Stream from, Stream to, int most, CancellationToken cancellation)
    {
        byte[] buffer = new byte[8 * 1024];
        int total = 0;
        int read;

        while ((read = await from.ReadAsync(buffer, cancellation).ConfigureAwait(false)) > 0)
        {
            total += read;

            if (total > most)
            {
                throw new InvalidDataException("too large");
            }

            to.Write(buffer, 0, read);
        }
    }
}

/// <summary>
/// An OAuth Client ID Metadata Document — draft-ietf-oauth-client-id-metadata-document-00 — read from the URL that is the
/// client's id (MCP authorization §Client ID Metadata Documents), under the outbound rules of a webhook (ADR-266 §4).
/// </summary>
internal static class ClientMetadataDocuments
{
    /// <summary>Most bytes read of a document.</summary>
    public const int MostBytes = 32 * 1024;

    /// <summary>How long the read may take.</summary>
    public static readonly TimeSpan Timeout = TimeSpan.FromSeconds(5);

    private static HttpClient? _http;
    private static bool _httpAllowsPrivate;

    /// <summary>The document a client id names, as this server may use it.</summary>
    /// <param name="Title">The client's name.</param>
    /// <param name="RedirectUris">Where a code may be sent.</param>
    internal sealed record Document(string Title, string[] RedirectUris);

    /// <summary>
    /// Whether a client id is a URL this server may fetch: <c>https</c>, with a path, no credentials, no fragment, no query
    /// ambiguity — the specification's requirement that it "MUST use the https scheme and contain a path component".
    /// </summary>
    /// <param name="clientId">The id.</param>
    /// <param name="error">Why not.</param>
    /// <returns>Whether it is.</returns>
    public static bool IsAcceptableId(string clientId, out string? error)
    {
        error = null;

        if (clientId.Length > 512 || !Uri.TryCreate(clientId, UriKind.Absolute, out Uri? url)
            || url.Scheme != Uri.UriSchemeHttps || url.UserInfo.Length > 0 || url.Fragment.Length > 0
            || url.AbsolutePath.Length <= 1 || clientId.Contains('\\', StringComparison.Ordinal)
            || url.AbsolutePath.Split('/').Any(s => s is "." or "..")
            || !string.Equals(url.AbsoluteUri, clientId, StringComparison.Ordinal))
        {
            error = "A client id that is a URL must be a plain https:// address with a path, no credentials and no fragment.";
            return false;
        }

        return true;
    }

    /// <summary>Checks a fetched document against the URL it was fetched from.</summary>
    /// <param name="clientId">The URL.</param>
    /// <param name="json">The document.</param>
    /// <param name="document">The document, when it is good.</param>
    /// <param name="error">Why not.</param>
    /// <returns>Whether it is good.</returns>
    public static bool TryRead(string clientId, string json, out Document? document, out string? error)
    {
        document = null;
        error = null;

        JsonDocument parsed;

        try
        {
            parsed = JsonDocument.Parse(json);
        }
        catch (JsonException)
        {
            error = "The client's metadata document is not JSON.";
            return false;
        }

        using (parsed)
        {
            JsonElement root = parsed.RootElement;

            // The draft: client_id "MUST" match the document's URL exactly — otherwise one site could claim another's id.
            if (root.ValueKind != JsonValueKind.Object
                || !root.TryGetProperty("client_id", out JsonElement id) || id.ValueKind != JsonValueKind.String
                || !string.Equals(id.GetString(), clientId, StringComparison.Ordinal))
            {
                error = "The metadata document's client_id is not the address it was read from.";
                return false;
            }

            if (!root.TryGetProperty("client_name", out JsonElement name) || name.ValueKind != JsonValueKind.String
                || McpAuth.Clean(name.GetString()).Length == 0)
            {
                error = "The metadata document names no client_name.";
                return false;
            }

            if (!root.TryGetProperty("redirect_uris", out JsonElement uris) || uris.ValueKind != JsonValueKind.Array
                || uris.GetArrayLength() is 0 or > 20)
            {
                error = "The metadata document needs one to twenty redirect_uris.";
                return false;
            }

            List<string> redirects = [];

            foreach (JsonElement uri in uris.EnumerateArray())
            {
                string? why = null;

                if (uri.ValueKind != JsonValueKind.String
                    || !OAuthRules.IsAcceptableSelfRegisteredRedirect(uri.GetString(), out why))
                {
                    error = $"A redirect_uri in the metadata document is not acceptable. {why}";
                    return false;
                }

                redirects.Add(uri.GetString()!);
            }

            // This server authenticates no client: a document that wants a secret or a key is asking for a security this
            // server would silently not give, so it is refused rather than half-served.
            if (root.TryGetProperty("client_secret", out _) || root.TryGetProperty("client_secret_expires_at", out _)
                || (root.TryGetProperty("token_endpoint_auth_method", out JsonElement method)
                    && !(method.ValueKind == JsonValueKind.String && method.GetString() == "none")))
            {
                error = "The metadata document asks for client authentication, which this server does not do; it must say token_endpoint_auth_method \"none\".";
                return false;
            }

            if (root.TryGetProperty("grant_types", out JsonElement grants)
                && !(grants.ValueKind == JsonValueKind.Array && grants.EnumerateArray().Any(g => g.ValueKind == JsonValueKind.String && g.GetString() == "authorization_code")))
            {
                error = "The metadata document does not use the authorization_code grant.";
                return false;
            }

            document = new Document(McpAuth.Clean(name.GetString()), [.. redirects]);
            return true;
        }
    }

    /// <summary>Reads and checks the document at a client id.</summary>
    /// <param name="clientId">The URL.</param>
    /// <param name="allowPrivate">Whether the deployment lets webhooks reach its own network (<c>Graticula:WebhooksAllowPrivate</c>).</param>
    /// <param name="cancellation">Cancellation.</param>
    /// <param name="client">A client to read with, for a test; the one with the webhook rules otherwise.</param>
    /// <param name="resolve">A resolver, for a test; the system's otherwise.</param>
    /// <returns>The document, or why not.</returns>
    public static async Task<(Document? Document, string? Error)> FetchAsync(
        string clientId, bool allowPrivate, CancellationToken cancellation, HttpClient? client = null,
        Func<string, System.Net.IPAddress[]>? resolve = null)
    {
        if (!IsAcceptableId(clientId, out string? bad))
        {
            return (null, bad);
        }

        // The same rule a webhook keeps (ADR-266 §4): not a private, loopback or link-local address unless the deployment
        // allows it, checked now and again at the connection, no redirect followed. A client id is a URL an unknown party
        // chose and this server fetches from inside the network.
        if (!WebhookTargets.TryCheck(clientId, allowPrivate, out Uri? url, out string? refused, resolve))
        {
            return (null, "The client's metadata document cannot be read: " + refused);
        }

        HttpClient http = client ?? ClientFor(allowPrivate);

        try
        {
            using HttpRequestMessage request = new(HttpMethod.Get, url);
            request.Headers.Accept.ParseAdd("application/json");
            using HttpResponseMessage response = await http
                .SendAsync(request, HttpCompletionOption.ResponseHeadersRead, cancellation).ConfigureAwait(false);

            if ((int)response.StatusCode != 200)
            {
                return (null, $"The client's metadata document answered HTTP {(int)response.StatusCode}.");
            }

            if (response.Content.Headers.ContentType?.MediaType?.Contains("json", StringComparison.OrdinalIgnoreCase) != true)
            {
                return (null, "The client's metadata document is not served as JSON.");
            }

            using MemoryStream kept = new();
            await using Stream stream = await response.Content.ReadAsStreamAsync(cancellation).ConfigureAwait(false);
            await McpAuth.ReadBoundedAsync(stream, kept, MostBytes, cancellation).ConfigureAwait(false);

            return TryRead(clientId, Encoding.UTF8.GetString(kept.ToArray()), out Document? document, out string? error)
                ? (document, null)
                : (null, error);
        }
        catch (InvalidDataException)
        {
            return (null, $"The client's metadata document is larger than {MostBytes / 1024} KiB.");
        }
        catch (Exception e) when (e is HttpRequestException or TaskCanceledException or OperationCanceledException or IOException)
        {
            return (null, cancellation.IsCancellationRequested
                ? "The request was cancelled."
                : "The client's metadata document could not be read (" + (e is HttpRequestException { InnerException: WebhookTargetRefusedException } ? "the address is refused" : "no answer in time or the connection failed") + ").");
        }
    }

    private static HttpClient ClientFor(bool allowPrivate)
    {
        lock (typeof(ClientMetadataDocuments))
        {
            if (_http is null || _httpAllowsPrivate != allowPrivate)
            {
                _http = new HttpClient(WebhookTargets.Handler(allowPrivate), disposeHandler: true) { Timeout = Timeout };
                _httpAllowsPrivate = allowPrivate;
            }

            return _http;
        }
    }
}
