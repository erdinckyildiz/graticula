using System;
using System.Globalization;
using System.Linq;
using System.Net.WebSockets;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using Graticula.Platform.Admin;
using Graticula.Platform.Identity;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.Hosting;

namespace Graticula.Host.Notebooks.Remote;

/// <summary>
/// How a machine joins by address — ADR-397 §5.2: an administrator makes a code, the machine changes it for a key, and with the key it
/// keeps one connection open.
/// </summary>
internal static class NotebookLinkEndpoints
{
    public const string Join = "/notebook-machines/join";
    public const string Link = "/notebook-machines/link";

    /// <summary>The header the key is sent in: the id, a full stop and the key.</summary>
    public const string KeyHeader = "X-Graticula-Machine";

    /// <summary>The header that says which version of the connection's messages it speaks.</summary>
    public const string SpeaksHeader = "X-Graticula-Speaks";

    /// <summary>The header that says which build it runs.</summary>
    public const string VersionHeader = "X-Graticula-Version";

    public static void Map(WebApplication app)
    {
        ArgumentNullException.ThrowIfNull(app);

        app.MapPost("/admin/site/notebook-machines", InviteAsync).Governed(SharingGovernedExtensions.ByPrivilege);
        app.MapPut("/admin/site/notebook-machines/{id:guid}", SetAsync).Governed(SharingGovernedExtensions.ByPrivilege);
        app.MapDelete("/admin/site/notebook-machines/{id:guid}", RemoveAsync).Governed(SharingGovernedExtensions.ByPrivilege);
        app.MapPost(Join, JoinAsync);
        app.MapGet(Link, LinkAsync);
    }

    private static IResult Refuse(int status, string message) =>
        Results.Json(new { error = new { code = status, message, details = Array.Empty<string>() } }, statusCode: status);

    private sealed record Named(string? Name);

    private static async Task<IResult> InviteAsync(HttpContext context, NotebookLinks links, IAuditLog audit, CancellationToken cancellation)
    {
        if (!await Authorize.RequireAsync(context, Privilege.AdminManageServer).ConfigureAwait(false))
        {
            return Results.Empty;
        }

        string name = ((await ReadAsync<Named>(context, cancellation).ConfigureAwait(false))?.Name ?? string.Empty).Trim();

        if (!IsName(name))
        {
            return Refuse(400, "A machine's name is letters, digits, '.', '_' and '-', up to 64 characters.");
        }

        if (await links.InviteAsync(name, cancellation).ConfigureAwait(false) is not { } made)
        {
            return Refuse(409, $"'{name}' is a machine of this site that is up. Choose another name, or stop that one first.");
        }

        await AdminEndpoints.AuditAsync(context, audit, "site.notebook-machine.invite", name, AdminEndpoints.Detail(new { expires = made.Expires }), succeeded: true, cancellation)
            .ConfigureAwait(false);
        return Results.Ok(new { name, code = Coded(made.Code, ServingCertificate.Current), expires = made.Expires, version = Backups.ProductVersion() });
    }

    internal static bool IsName(string name)
    {
        if (name.Length is 0 or > 64)
        {
            return false;
        }

        foreach (char c in name)
        {
            if (!char.IsAsciiLetterOrDigit(c) && c is not ('.' or '_' or '-'))
            {
                return false;
            }
        }

        return true;
    }

    /// <summary>
    /// The code as it is shown: the secret, and the fingerprint of the certificate this server presents, so that a machine given the code
    /// trusts a server whose certificate nobody signed, and no other.
    /// </summary>
    internal static string Coded(string secret, X509Certificate2? certificate) =>
        certificate is null ? secret : secret + "." + Fingerprint(certificate);

    internal static string Fingerprint(X509Certificate2 certificate) => Convert.ToHexString(SHA256.HashData(certificate.RawData)).ToLowerInvariant();

    private static async Task<IResult> SetAsync(HttpContext context, Guid id, SiteEndpoints.StateRequest request, NotebookLinks links, IAuditLog audit, CancellationToken cancellation)
    {
        if (!await Authorize.RequireAsync(context, Privilege.AdminManageServer).ConfigureAwait(false))
        {
            return Results.Empty;
        }

        if (request.State?.Trim().ToLowerInvariant() is not { } state || !Enumerable.Contains(SiteNode.States, state))
        {
            return Refuse(400, $"'state' is one of {string.Join(", ", SiteNode.States)}.");
        }

        if (await links.SetStateAsync(id, state, cancellation).ConfigureAwait(false) is not { } name)
        {
            return Refuse(404, "There is no such machine for notebooks in this site.");
        }

        await AdminEndpoints.AuditAsync(context, audit, "site.machine", name, AdminEndpoints.Detail(new { state }), succeeded: true, cancellation).ConfigureAwait(false);
        return Results.Ok(new { id, name, configuredState = state });
    }

    private static async Task<IResult> RemoveAsync(HttpContext context, Guid id, NotebookLinks links, IAuditLog audit, CancellationToken cancellation)
    {
        if (!await Authorize.RequireAsync(context, Privilege.AdminManageServer).ConfigureAwait(false))
        {
            return Results.Empty;
        }

        if (await links.RemoveAsync(id, cancellation).ConfigureAwait(false) is not { } name)
        {
            return Refuse(404, "There is no such machine for notebooks in this site.");
        }

        await AdminEndpoints.AuditAsync(context, audit, "site.machine.remove", name, AdminEndpoints.Detail(new { removed = true }), succeeded: true, cancellation)
            .ConfigureAwait(false);
        return Results.Ok(new { id, name, removed = true });
    }

    private sealed record SentCode(string? Code);

    /// <summary>A code for a key. Nobody is signed in: the code is what is known here, and it is good once and for an hour.</summary>
    private static async Task<IResult> JoinAsync(HttpContext context, NotebookLinks links, CancellationToken cancellation)
    {
        string secret = ((await ReadAsync<SentCode>(context, cancellation).ConfigureAwait(false))?.Code ?? string.Empty).Split('.')[0];

        return secret.Length > 0 && await links.JoinAsync(secret, cancellation).ConfigureAwait(false) is { } joined
            ? Results.Ok(new { id = joined.Id, name = joined.Name, key = joined.Key })
            : Refuse(403, "The code is not one this server is waiting for. It was mistyped, has been used, or is older than an hour; make a new one under System › Machines.");
    }

    private static async Task<IResult> LinkAsync(HttpContext context, NotebookLinks links, IHostApplicationLifetime lifetime, CancellationToken cancellation)
    {
        string[] sent = context.Request.Headers[KeyHeader].ToString().Split('.', 2);

        if (sent.Length != 2 || !Guid.TryParse(sent[0], out Guid id) || await links.KnownAsync(id, sent[1], cancellation).ConfigureAwait(false) is not { } name)
        {
            return Refuse(401, "This machine is not one of this site's. An administrator adds it under System › Machines.");
        }

        if (context.Request.Headers[SpeaksHeader].ToString() != NotebookWire.Speaks.ToString(CultureInfo.InvariantCulture))
        {
            return Refuse(409, "This machine runs another version than the server and the two do not understand each other. Give it the server's version.");
        }

        if (!context.WebSockets.IsWebSocketRequest)
        {
            return Refuse(400, "This address takes a WebSocket connection.");
        }

        string version = context.Request.Headers[VersionHeader].ToString();
        using WebSocket socket = await context.WebSockets.AcceptWebSocketAsync(new WebSocketAcceptContext
        {
            KeepAliveInterval = TimeSpan.FromSeconds(15), KeepAliveTimeout = TimeSpan.FromSeconds(45),
        }).ConfigureAwait(false);
        using CancellationTokenSource ending = CancellationTokenSource.CreateLinkedTokenSource(cancellation, lifetime.ApplicationStopping);
        await links.ServeAsync(id, name, context.Connection.RemoteIpAddress?.ToString() ?? "?", version.Length is 0 or > 64 ? "?" : version, socket, ending.Token).ConfigureAwait(false);
        return Results.Empty;
    }

    private static async Task<T?> ReadAsync<T>(HttpContext context, CancellationToken cancellation)
        where T : class
    {
        try
        {
            return await context.Request.ReadFromJsonAsync<T>(cancellation).ConfigureAwait(false);
        }
        catch (Exception unread) when (unread is JsonException or InvalidOperationException)
        {
            return null;
        }
    }
}
