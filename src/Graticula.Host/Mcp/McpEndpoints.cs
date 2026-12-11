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
internal sealed record McpSettingRequest(bool Enabled, bool Edit, bool Admin);

/// <summary>
/// <c>POST /mcp</c>, the Streamable HTTP transport of MCP 2025-11-25 (ADR-341 §5.3), and <c>/admin/settings/mcp</c>, its
/// switch (§5.7).
/// </summary>
internal static class McpEndpoints
{
    /// <summary>The endpoint's path.</summary>
    public const string Path = "/mcp";

    /// <summary>The setting's name in the server settings store.</summary>
    public const string Setting = "mcp";

    /// <summary>The tiers a deployment that never set the switch offers — ADR-341 §5.9 (INFERRED c).</summary>
    public const McpTiers Default = McpTiers.Read;

    /// <summary>Most bytes of one message — ADR-341 §5.3 (INFERRED f).</summary>
    public const int MostRequestBytes = 1024 * 1024;

    private static readonly string Version =
        typeof(McpEndpoints).Assembly.GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion?.Split('+')[0]
        ?? "0";

    private static readonly McpServer Server = new(McpCatalog.Tools, Version);

    /// <summary>Maps the endpoint and the switch.</summary>
    /// <param name="app">The application.</param>
    public static void Map(WebApplication app)
    {
        app.MapPost(Path, McpAsync).DisableAntiforgery();
        app.MapMethods(Path, ["GET", "DELETE"], NoStream);
        app.MapGet("/admin/settings/mcp", SettingAsync);
        app.MapPut("/admin/settings/mcp", SetSettingAsync);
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

    private static async Task McpAsync(HttpContext context, IServerSettingStore settings, McpPipeline pipeline, IAuditLog audit)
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

        McpTiers offered = Parse((await settings.ReadAsync(Setting, cancellation).ConfigureAwait(false))?.Value);

        if (offered == McpTiers.None)
        {
            await RefuseAsync(context, 404, -32000,
                "MCP is turned off on this server. An administrator turns it on in Studio, Organization › Settings, or with PUT /admin/settings/mcp.")
                .ConfigureAwait(false);
            return;
        }

        RequestPrincipal? principal = context.Features.Get<RequestPrincipal>();

        if (principal is { TokenWasRejected: true } or { TokenOutsideScope: true })
        {
            context.Response.Headers.WWWAuthenticate = "Bearer error=\"invalid_token\"";
            await RefuseAsync(context, 401, -32001,
                "The token was not accepted: it has expired, was revoked, or is not this server's. Sign in again for a new one.")
                .ConfigureAwait(false);
            return;
        }

        if (request.Headers["MCP-Protocol-Version"].ToString() is { Length: > 0 } revision && !McpServer.Revisions.Contains(revision))
        {
            await RefuseAsync(context, 400, -32000,
                $"Protocol revision '{revision}' is not spoken here. This server speaks {string.Join(", ", McpServer.Revisions)}; send initialize.")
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

        if (pipeline.Pipeline is not { } composed)
        {
            await RefuseAsync(context, 503, -32603, "The server is still starting.").ConfigureAwait(false);
            return;
        }

        McpScope scope = new(
            McpCaller.Of(principal),
            offered,
            new InProcessRest(context, composed),
            (record, token) => AdminEndpoints.AuditAsync(
                context, audit, "mcp.call", record.Resource ?? record.Tool,
                AdminEndpoints.Detail(new
                {
                    transport = "mcp",
                    tool = record.Tool,
                    tier = record.Tier.ToString().ToLowerInvariant(),
                    status = record.Status,
                }),
                record.Succeeded, token));

        JsonObject? answer = await Server.HandleAsync(message, scope, cancellation).ConfigureAwait(false);

        if (answer is null)
        {
            context.Response.StatusCode = StatusCodes.Status202Accepted;
            return;
        }

        // A message that is not JSON, or not JSON-RPC, is the client's error at the HTTP level too.
        int status = message is null || (answer["error"] is JsonObject e && e["code"]?.GetValue<int>() is -32700 or -32600)
            ? StatusCodes.Status400BadRequest
            : StatusCodes.Status200OK;

        context.Response.StatusCode = status;
        context.Response.ContentType = "application/json; charset=utf-8";
        context.Response.Headers.CacheControl = "no-store";
        await context.Response.WriteAsync(answer.ToJsonString(McpServer.Wire), cancellation).ConfigureAwait(false);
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

        await Results.Json(new
        {
            enabled = tiers != McpTiers.None,
            read = (tiers & McpTiers.Read) != 0,
            edit = (tiers & McpTiers.Edit) != 0,
            admin = (tiers & McpTiers.Admin) != 0,
            isDefault = stored is null,
            changedAt = stored?.ChangedAt,
            endpoint = $"{context.Request.Scheme}://{context.Request.Host}{context.Request.PathBase}{Path}",
            tools = McpCatalog.Tools.Select(t => new { name = t.Name, tier = t.Tier.ToString().ToLowerInvariant() }),
        }).ExecuteAsync(context).ConfigureAwait(false);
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

        RequestPrincipal? current = context.Features.Get<RequestPrincipal>();
        StoredSetting? before = await store.WriteAsync(Setting, Format(tiers), current?.Principal.Id, cancellation).ConfigureAwait(false);

        await AdminEndpoints.AuditAsync(context, audit, "server.settings", Setting,
            AdminEndpoints.Detail(new { from = Format(Parse(before?.Value)), to = Format(tiers) }), succeeded: true, cancellation)
            .ConfigureAwait(false);

        await Results.Json(new
        {
            enabled = tiers != McpTiers.None,
            read = (tiers & McpTiers.Read) != 0,
            edit = (tiers & McpTiers.Edit) != 0,
            admin = (tiers & McpTiers.Admin) != 0,
        }).ExecuteAsync(context).ConfigureAwait(false);
    }
}
