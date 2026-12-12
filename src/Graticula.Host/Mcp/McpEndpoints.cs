using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Threading;
using System.Threading.Tasks;
using Graticula.Platform.Admin;
using Graticula.Platform.Identity;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.DependencyInjection;

namespace Graticula.Host.Mcp;

/// <summary>Whether MCP answers, and which tiers — ADR-341 §5.7.</summary>
/// <param name="Enabled">Whether <c>/mcp</c> answers at all.</param>
/// <param name="Edit">Whether the edit tier is offered.</param>
/// <param name="Admin">Whether the administration tier is offered.</param>
/// <param name="SignIn">Whether a remote connector may sign a member in through OAuth (ADR-342); null leaves it as it is.</param>
/// <param name="RegisterDynamic">Whether a client may register itself (RFC 7591); null leaves it as it is.</param>
/// <param name="RegisterMetadata">Whether a client may be a metadata document's URL; null leaves it as it is.</param>
internal sealed record McpSettingRequest(
    bool Enabled, bool Edit, bool Admin, bool? SignIn = null, bool? RegisterDynamic = null, bool? RegisterMetadata = null);

/// <summary>
/// <c>POST /mcp</c>, the Streamable HTTP transport of MCP 2025-11-25 (ADR-341 §5.3), and <c>/admin/settings/mcp</c>, its
/// switch (§5.7).
/// </summary>
internal static class McpEndpoints
{
    /// <summary>The endpoint's path.</summary>
    public const string Path = "/mcp";

    /// <summary>2026-07-28's <c>MissingRequiredClientCapabilityError</c>.</summary>
    private const int MissingCapability = -32021;

    /// <summary>The setting's name in the server settings store.</summary>
    public const string Setting = "mcp";

    /// <summary>The tiers a deployment that never set the switch offers — ADR-341 §5.9 (INFERRED c).</summary>
    public const McpTiers Default = McpTiers.Read;

    /// <summary>Most bytes of one message — ADR-341 §5.3 (INFERRED f).</summary>
    public const int MostRequestBytes = 1024 * 1024;

    private static readonly string Version =
        typeof(McpEndpoints).Assembly.GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion?.Split('+')[0]
        ?? "0";

    internal static readonly McpServer Server = new(McpCatalog.Tools, Version, McpCatalog.ToolboxToolsAsync);

    /// <summary>Maps the endpoint and the switch.</summary>
    /// <param name="app">The application.</param>
    public static void Map(WebApplication app)
    {
        app.MapPost(Path, (HttpContext context, IServerSettingStore settings, McpPipeline pipeline, IAuditLog audit) =>
            McpAsync(context, settings, pipeline, audit, null)).DisableAntiforgery();
        app.MapMethods(Path, ["GET", "DELETE"], NoStream);

        // ADR-344 §5.3: a catalog's own address, which offers its tools and no others.
        app.MapPost(Path + "/{catalog}", (HttpContext context, string catalog, IServerSettingStore settings, McpPipeline pipeline, IAuditLog audit) =>
            McpAsync(context, settings, pipeline, audit, catalog)).DisableAntiforgery();
        app.MapMethods(Path + "/{catalog}", ["GET", "DELETE"], NoStream);
        app.MapGet("/content/mcp/tools", ToolsAsync);
        app.MapGet("/admin/settings/mcp", SettingAsync);
        app.MapPut("/admin/settings/mcp", SetSettingAsync);
        McpAuth.Map(app);
    }

    /// <summary>The tiers a stored value names.</summary>
    /// <param name="stored">The stored value, or null when never set.</param>
    /// <returns>The tiers.</returns>
    public static McpTiers Parse(string? stored)
    {
        if (stored is null)
        {
            return Default;
        }

        if (stored == "off")
        {
            return McpTiers.None;
        }

        McpTiers tiers = McpTiers.Read;

        foreach (string part in stored.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
        {
            tiers |= part switch
            {
                "edit" => McpTiers.Edit,
                "admin" => McpTiers.Admin,
                _ => McpTiers.None,
            };
        }

        return tiers;
    }

    /// <summary>The stored value for these tiers.</summary>
    /// <param name="tiers">The tiers.</param>
    /// <returns>The value.</returns>
    public static string Format(McpTiers tiers) =>
        (tiers & McpTiers.Read) == 0
            ? "off"
            : string.Join(',', new[] { "read", (tiers & McpTiers.Edit) != 0 ? "edit" : null, (tiers & McpTiers.Admin) != 0 ? "admin" : null }
                .OfType<string>());

    private static IResult NoStream() =>
        Results.Json(
            McpServer.Error(null, -32000, "This server opens no stream and keeps no session: send each message as a POST."),
            statusCode: StatusCodes.Status405MethodNotAllowed);

    /// <summary>Whether a path segment is an item id as an MCP catalog's address carries it: 32 hex digits.</summary>
    /// <param name="value">The segment.</param>
    /// <returns>Whether it could be one.</returns>
    public static bool IsCatalogId(string? value) =>
        value is { Length: 32 } && value.All(c => c is (>= '0' and <= '9') or (>= 'a' and <= 'f') or (>= 'A' and <= 'F'));

    /// <summary>
    /// The default catalog's name, <c>/mcp/default</c> — ArcGIS Enterprise's address for every tool the organization offers,
    /// which is not an item. Here it is <c>/mcp</c> under a second address, so a client configured for ArcGIS's reaches it
    /// (ADR-344 §5.8 (p)).
    /// </summary>
    public const string DefaultCatalog = "default";

    /// <summary>Whether a path segment names the default catalog.</summary>
    /// <param name="value">The segment.</param>
    /// <returns>Whether it is <c>default</c>, in any case.</returns>
    public static bool IsDefaultCatalog(string? value) => string.Equals(value, DefaultCatalog, StringComparison.OrdinalIgnoreCase);

    /// <summary>
    /// The tool names a catalog offers, read as the caller through the portal's own item routes — so a catalog the caller
    /// cannot see is not found, as any item is (ADR-344 §5.3) — or null when there is none to offer.
    /// </summary>
    private static async Task<IReadOnlySet<string>?> CatalogAsync(InProcessRest rest, string id, CancellationToken cancellation)
    {
        Dictionary<string, string> f = new(StringComparer.Ordinal) { ["f"] = "json" };
        RestAnswer item = await rest.SendAsync(new RestRequest("GET", $"/sharing/rest/content/items/{id}", f), cancellation).ConfigureAwait(false);

        if (item.Refused || item.Json?["error"] is not null
            || !string.Equals(item.Json?["type"]?.ToString(), Graticula.Platform.Catalog.Documents.McpCatalogType, StringComparison.OrdinalIgnoreCase))
        {
            return null;
        }

        RestAnswer data = await rest.SendAsync(new RestRequest("GET", $"/sharing/rest/content/items/{id}/data", f), cancellation).ConfigureAwait(false);

        // A catalog whose content is unreadable offers nothing rather than everything.
        return new HashSet<string>(
            (data.Refused ? null : data.Json?["tools"] as JsonArray ?? [])
                ?.Select(t => t is JsonValue v && v.TryGetValue(out string? name) ? name : null).OfType<string>() ?? [],
            StringComparer.Ordinal);
    }

    /// <summary>
    /// <c>GET /content/mcp/tools</c> — the tools this member would be offered at <c>/mcp</c> now, for Studio's catalog form
    /// (ADR-344 §5.3): what is on, and each tool's name, title, tier and description.
    /// </summary>
    private static async Task ToolsAsync(HttpContext context, IServerSettingStore settings, McpPipeline pipeline)
    {
        RequestPrincipal? principal = context.Features.Get<RequestPrincipal>();

        if (principal is null or { Principal.IsAnonymous: true })
        {
            await Results.Json(new { error = new { code = 401, message = "Sign in to see the tools AI clients are offered.", details = Array.Empty<string>() } }, statusCode: 401)
                .ExecuteAsync(context).ConfigureAwait(false);
            return;
        }

        (McpTiers offered, _) = await McpAuth.ReadAsync(settings, context.RequestAborted).ConfigureAwait(false);
        IReadOnlyList<McpTool> tools = [];

        if (offered != McpTiers.None && pipeline.Pipeline is { } composed)
        {
            McpScope scope = new(McpCaller.Of(principal), offered, new InProcessRest(context, composed), (_, _) => Task.CompletedTask);
            tools = await Server.ListedAsync(scope, context.RequestAborted).ConfigureAwait(false);
        }

        await Results.Json(new
        {
            enabled = offered != McpTiers.None,
            edit = (offered & McpTiers.Edit) != 0,
            admin = (offered & McpTiers.Admin) != 0,
            endpoint = McpAuth.ResourceOf(context.Request),
            always = McpScope.Always.Order(StringComparer.Ordinal),
            withTasks = McpScope.WithTasks.Order(StringComparer.Ordinal),
            tools =tools.Select(t => new { name = t.Name, title = t.Title, tier = t.Tier.ToString().ToLowerInvariant(), description = t.Description }),
        }).ExecuteAsync(context).ConfigureAwait(false);
    }

    private static async Task McpAsync(HttpContext context, IServerSettingStore settings, McpPipeline pipeline, IAuditLog audit, string? catalog)
    {
        HttpRequest request = context.Request;
        CancellationToken cancellation = context.RequestAborted;

        // The DNS-rebinding guard the transport requires: an Origin that is not this server's is a web page somewhere else.
        if (Authentication.CrossOrigin(request))
        {
            await RefuseAsync(context, 403, -32000, "A request from another origin is not answered.").ConfigureAwait(false);
            return;
        }

        // The token travels in one place (ADR-341 §5.3 e): never in the URL, and not in ArcGIS's own header either.
        if (request.Query.ContainsKey("token") || request.Headers.ContainsKey("X-Esri-Authorization"))
        {
            await RefuseAsync(context, 400, -32000,
                "Send the token as 'Authorization: Bearer <token>' — never in the URL — and nowhere else.").ConfigureAwait(false);
            return;
        }

        (McpTiers offered, McpSignIn signIn) = await McpAuth.ReadAsync(settings, cancellation).ConfigureAwait(false);

        if (offered == McpTiers.None)
        {
            await RefuseAsync(context, 404, -32000,
                "MCP is turned off on this server. An administrator turns it on in Studio, Organization › Settings, or with PUT /admin/settings/mcp.")
                .ConfigureAwait(false);
            return;
        }

        RequestPrincipal? principal = context.Features.Get<RequestPrincipal>();

        bool signingIn = (signIn & McpSignIn.SignIn) != 0;

        if (principal is { TokenWasRejected: true } or { TokenOutsideScope: true })
        {
            // MCP authorization 2025-11-25 §Token Handling: "Invalid or expired tokens MUST receive a HTTP 401 response", and
            // §Protected Resource Metadata Discovery: the challenge carries where to find the authorization server, so a client
            // that holds a dead token starts again at the sign-in rather than giving up (ADR-342 §5.2).
            context.Response.Headers.WWWAuthenticate = signingIn
                ? McpAuth.Challenge(request, "invalid_token", "The access token expired or is not valid for this server")
                : "Bearer error=\"invalid_token\"";
            await RefuseAsync(context, 401, -32001,
                "The token was not accepted: it has expired, was revoked, or is not this server's. Sign in again for a new one.")
                .ConfigureAwait(false);
            return;
        }

        // <b>With sign-in on, a request that brings no token is asked for one.</b> Claude starts its sign-in only on a 401 and
        // "ignores a WWW-Authenticate header on a 200 response" — so a server that answered an anonymous caller would be used
        // anonymously and never signed in to. That ends ADR-341 §5.4's anonymous read tier for as long as an administrator has
        // sign-in on, which is the administrator's choice and said so on the switch (ADR-342 §5.2, INFERRED).
        if (signingIn && principal is null or { Principal.IsAnonymous: true })
        {
            context.Response.Headers.WWWAuthenticate = McpAuth.Challenge(request);
            await RefuseAsync(context, 401, -32001,
                "Sign in to use this server's MCP tools: send 'Authorization: Bearer <token>', or let your client sign in (OAuth).")
                .ConfigureAwait(false);
            return;
        }

        if (request.ContentLength > MostRequestBytes)
        {
            await RefuseAsync(context, 413, -32600, $"A message may be at most {MostRequestBytes:N0} bytes.").ConfigureAwait(false);
            return;
        }

        JsonNode? message;

        try
        {
            byte[] body = await ReadAsync(request.Body, MostRequestBytes, cancellation).ConfigureAwait(false);
            message = JsonNode.Parse(body);
        }
        catch (InvalidDataException)
        {
            await RefuseAsync(context, 413, -32600, $"A message may be at most {MostRequestBytes:N0} bytes.").ConfigureAwait(false);
            return;
        }
        catch (JsonException)
        {
            message = null;
        }

        string header = request.Headers["MCP-Protocol-Version"].ToString();
        string? modern = McpServer.ModernRevisionOf(message);

        if (modern is null)
        {
            // A handshake-era message. An unknown revision in its header is refused without a modern error body, which is
            // what tells a client of either era to start again at initialize.
            if (McpServer.ModernRevisions.Contains(header))
            {
                // The header names a per-request revision and the message carries none: the two disagree.
                context.Response.StatusCode = StatusCodes.Status400BadRequest;
                context.Response.ContentType = "application/json; charset=utf-8";
                await context.Response.WriteAsync(McpServer.Error(message?["id"]?.DeepClone(), McpServer.HeaderMismatch,
                    $"The MCP-Protocol-Version header names {header}, and the message carries no _meta[\"{McpServer.ProtocolVersionKey}\"].")
                    .ToJsonString(McpServer.Wire), cancellation).ConfigureAwait(false);
                return;
            }

            if (header.Length > 0 && !McpServer.Revisions.Contains(header))
            {
                await RefuseAsync(context, 400, -32000,
                    $"Protocol revision '{header}' is not spoken here. This server speaks {string.Join(", ", McpServer.ModernRevisions.Concat(McpServer.Revisions))}; send initialize.")
                    .ConfigureAwait(false);
                return;
            }
        }
        else if (ModernRefusal(request, message!, modern, header) is { } refusal)
        {
            context.Response.StatusCode = StatusCodes.Status400BadRequest;
            context.Response.ContentType = "application/json; charset=utf-8";
            await context.Response.WriteAsync(refusal.ToJsonString(McpServer.Wire), cancellation).ConfigureAwait(false);
            return;
        }

        if (pipeline.Pipeline is not { } composed)
        {
            await RefuseAsync(context, 503, -32603, "The server is still starting.").ConfigureAwait(false);
            return;
        }

        InProcessRest rest = new(context, composed);
        IReadOnlySet<string>? carried = null;

        if (IsDefaultCatalog(catalog))
        {
            catalog = null;
        }

        if (catalog is not null)
        {
            carried = IsCatalogId(catalog) ? await CatalogAsync(rest, catalog.ToLowerInvariant(), cancellation).ConfigureAwait(false) : null;

            if (carried is null)
            {
                // Not found, whatever the reason — absent, not a catalog, or not shared with this caller — as any item is.
                await RefuseAsync(context, 404, -32000, $"There is no MCP catalog '{catalog}' that you can see.").ConfigureAwait(false);
                return;
            }
        }

        McpScope scope = new(
            McpCaller.Of(principal),
            offered,
            rest,
            (record, token) => AdminEndpoints.AuditAsync(
                context, audit, "mcp.call", record.Resource ?? record.Tool,
                AdminEndpoints.Detail(new
                {
                    transport = "mcp",
                    tool = record.Tool,
                    tier = record.Tier.ToString().ToLowerInvariant(),
                    status = record.Status,
                    catalog,
                }),
                record.Succeeded, token),
            carried,
            McpAuth.Origin(request));

        JsonObject? answer = await Server.HandleAsync(message, scope, cancellation).ConfigureAwait(false);

        if (answer is null)
        {
            context.Response.StatusCode = StatusCodes.Status202Accepted;
            return;
        }

        // A message that is not JSON, or not JSON-RPC, is the client's error at the HTTP level too; and a per-request message
        // for a method there is not is a 404, as 2026-07-28's transport says.
        int? code = answer["error"] is JsonObject e ? e["code"]?.GetValue<int>() : null;
        int status = message is null || code is -32700 or -32600 ? StatusCodes.Status400BadRequest
            : modern is not null && code == -32601 ? StatusCodes.Status404NotFound
            : modern is not null && (code == McpServer.UnsupportedProtocolVersion || code == McpServer.HeaderMismatch || code == MissingCapability) ? StatusCodes.Status400BadRequest
            : StatusCodes.Status200OK;

        context.Response.StatusCode = status;
        context.Response.ContentType = "application/json; charset=utf-8";
        context.Response.Headers.CacheControl = "no-store";
        await context.Response.WriteAsync(answer.ToJsonString(McpServer.Wire), cancellation).ConfigureAwait(false);
    }

    /// <summary>
    /// What a per-request message (2026-07-28) is refused with before it is answered, or null: a revision this server does
    /// not speak, its headers disagreeing with the message they carry (<c>MCP-Protocol-Version</c>, <c>Mcp-Method</c>,
    /// <c>Mcp-Name</c>), or no client capabilities — D-634.
    /// </summary>
    private static JsonObject? ModernRefusal(HttpRequest request, JsonNode message, string revision, string header)
    {
        JsonNode? id = message["id"]?.DeepClone();

        if (!McpServer.ModernRevisions.Contains(revision))
        {
            return McpServer.Unsupported(id, revision);
        }

        string method = message["method"] is JsonValue m && m.TryGetValue(out string? named) ? named : string.Empty;

        if (!string.Equals(header, revision, StringComparison.Ordinal))
        {
            return McpServer.Error(id, McpServer.HeaderMismatch,
                $"The MCP-Protocol-Version header ('{header}') must be the revision the message names ('{revision}').");
        }

        if (!string.Equals(request.Headers["Mcp-Method"].ToString(), method, StringComparison.Ordinal))
        {
            return McpServer.Error(id, McpServer.HeaderMismatch, $"The Mcp-Method header must be the message's method, '{method}'.");
        }

        string? name = method switch
        {
            "tools/call" or "prompts/get" => message["params"]?["name"]?.ToString(),
            "resources/read" => message["params"]?["uri"]?.ToString(),
            _ => null,
        };

        if (name is not null && !string.Equals(request.Headers["Mcp-Name"].ToString(), name, StringComparison.Ordinal))
        {
            return McpServer.Error(id, McpServer.HeaderMismatch, $"The Mcp-Name header must be the message's {(method == "resources/read" ? "uri" : "name")}, '{name}'.");
        }

        return message["params"]?["_meta"]?[McpServer.ClientCapabilitiesKey] is JsonObject
            ? null
            : McpServer.Error(id, -32602, $"A request of revision {revision} carries _meta[\"{McpServer.ClientCapabilitiesKey}\"], an object (empty if it has none).");
    }

    private static async Task<byte[]> ReadAsync(Stream body, int most, CancellationToken cancellation)
    {
        using MemoryStream kept = new();
        byte[] buffer = new byte[16 * 1024];
        int read;

        while ((read = await body.ReadAsync(buffer, cancellation).ConfigureAwait(false)) > 0)
        {
            if (kept.Length + read > most)
            {
                throw new InvalidDataException("too large");
            }

            kept.Write(buffer, 0, read);
        }

        return kept.ToArray();
    }

    private static Task RefuseAsync(HttpContext context, int status, int code, string message)
    {
        context.Response.StatusCode = status;
        context.Response.ContentType = "application/json; charset=utf-8";

        return context.Response.WriteAsync(McpServer.Error(null, code, message).ToJsonString(McpServer.Wire), context.RequestAborted);
    }

    private static async Task SettingAsync(HttpContext context, IServerSettingStore store, CancellationToken cancellation)
    {
        if (!await Authorize.RequireAsync(context, Privilege.AdminManageServer).ConfigureAwait(false))
        {
            return;
        }

        StoredSetting? stored = await store.ReadAsync(Setting, cancellation).ConfigureAwait(false);
        McpTiers tiers = Parse(stored?.Value);

        await Results.Json(View(context, stored, tiers, McpAuth.Parse(stored?.Value), withTools: true)).ExecuteAsync(context).ConfigureAwait(false);
    }

    private static Dictionary<string, object?> View(HttpContext context, StoredSetting? stored, McpTiers tiers, McpSignIn signIn, bool withTools)
    {
        Dictionary<string, object?> view = new()
        {
            ["enabled"] = tiers != McpTiers.None,
            ["read"] = (tiers & McpTiers.Read) != 0,
            ["edit"] = (tiers & McpTiers.Edit) != 0,
            ["admin"] = (tiers & McpTiers.Admin) != 0,
            ["signIn"] = (signIn & McpSignIn.SignIn) != 0,
            ["registerDynamic"] = (signIn & McpSignIn.Dynamic) != 0,
            ["registerMetadata"] = (signIn & McpSignIn.Metadata) != 0,
        };

        if (withTools)
        {
            view["isDefault"] = stored is null;
            view["changedAt"] = stored?.ChangedAt;
            view["endpoint"] = McpAuth.ResourceOf(context.Request);
            view["tools"] = McpCatalog.Tools.Select(t => new { name = t.Name, tier = t.Tier.ToString().ToLowerInvariant() });
        }

        return view;
    }

    private static async Task SetSettingAsync(
        HttpContext context, McpSettingRequest request, IServerSettingStore store, IAuditLog audit, CancellationToken cancellation)
    {
        ArgumentNullException.ThrowIfNull(request);

        if (!await Authorize.RequireAsync(context, Privilege.AdminManageServer).ConfigureAwait(false))
        {
            return;
        }

        McpTiers tiers = !request.Enabled
            ? McpTiers.None
            : McpTiers.Read | (request.Edit ? McpTiers.Edit : McpTiers.None) | (request.Admin ? McpTiers.Admin : McpTiers.None);

        // A switch left out of the request is left as it is, so a caller that knows only the three tier boxes (Studio before
        // ADR-342, the conformance tests that put a setting back) cannot turn sign-in off by saying nothing about it.
        StoredSetting? existing = await store.ReadAsync(Setting, cancellation).ConfigureAwait(false);
        McpSignIn kept = McpAuth.Parse(existing?.Value);
        McpSignIn signIn = McpSignIn.None;

        bool signing = request.SignIn ?? (kept & McpSignIn.SignIn) != 0;

        if (tiers != McpTiers.None && signing)
        {
            signIn = McpSignIn.SignIn
                | ((request.RegisterDynamic ?? (kept & McpSignIn.Dynamic) != 0) ? McpSignIn.Dynamic : McpSignIn.None)
                | ((request.RegisterMetadata ?? (kept & McpSignIn.Metadata) != 0) ? McpSignIn.Metadata : McpSignIn.None);
        }

        RequestPrincipal? current = context.Features.Get<RequestPrincipal>();
        StoredSetting? before = await store.WriteAsync(Setting, McpAuth.Format(tiers, signIn), current?.Principal.Id, cancellation)
            .ConfigureAwait(false);

        await AdminEndpoints.AuditAsync(context, audit, "server.settings", Setting,
            AdminEndpoints.Detail(new
            {
                from = McpAuth.Format(Parse(before?.Value), McpAuth.Parse(before?.Value)),
                to = McpAuth.Format(tiers, signIn),
            }), succeeded: true, cancellation)
            .ConfigureAwait(false);

        await Results.Json(View(context, null, tiers, signIn, withTools: false)).ExecuteAsync(context).ConfigureAwait(false);
    }
}
