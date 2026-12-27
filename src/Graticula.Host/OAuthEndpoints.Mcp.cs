using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using Graticula.Core.Markup;
using Graticula.Host.Mcp;
using Graticula.Platform.Admin;
using Graticula.Platform.Identity;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.DependencyInjection;

namespace Graticula.Host;

/// <summary>
/// What the OAuth server does for a remote MCP connector beyond what it does for an ArcGIS app — ADR-342. The protocol is
/// still ADR-076's; this is the part that asks for the MCP endpoint, names it as the token's audience and keeps the clients
/// that were not typed in by an administrator inside it.
/// </summary>
internal static partial class OAuthEndpoints
{
    /// <summary>Where an MCP flow's token lifetime is: thirty minutes, with a refresh token that is rotated on use.</summary>
    private static readonly TimeSpan McpAccessLifetime = OAuthRules.DefaultAccessLifetime;

    /// <summary>
    /// The key in <c>HttpContext.Items</c> that tells <see cref="TokenErrorAsync"/> the caller is an MCP client, whose
    /// libraries read RFC 6749 §5.2's flat <c>{"error": "invalid_grant"}</c> and not ArcGIS's nested object.
    /// </summary>
    private const string StandardErrors = "graticula.oauth.standard-errors";

    /// <summary>
    /// The client a request names: an app an administrator registered, a client that registered itself, or a client whose id
    /// is a URL and whose document is read now — never one the current switches do not allow.
    /// </summary>
    /// <returns>The client, or null with a sentence for the page when the reason is not simply that there is none.</returns>
    private static async Task<(OAuthApp? App, string? Why)> McpResolveClientAsync(
        HttpContext context, IOAuthStore store, string clientId, CancellationToken cancellation)
    {
        if (clientId.Length == 0)
        {
            return (null, null);
        }

        if (clientId.StartsWith("https://", StringComparison.Ordinal))
        {
            return await MetadataClientAsync(context, store, clientId, cancellation).ConfigureAwait(false);
        }

        OAuthApp? app = await store.FindAppAsync(clientId, cancellation).ConfigureAwait(false);

        if (app is { Kind: not OAuthClientKind.Registered } && !await McpAllowsAsync(context, app.Kind, cancellation).ConfigureAwait(false))
        {
            return (null, "This server does not accept self-registered clients at the moment. An administrator allows them in Studio, Organization › Settings › AI assistants, AI clients (MCP).");
        }

        return (app, null);
    }

    private static async Task<bool> McpAllowsAsync(HttpContext context, OAuthClientKind kind, CancellationToken cancellation)
    {
        (McpTiers tiers, McpSignIn signIn) = await McpAuth
            .ReadAsync(context.RequestServices.GetRequiredService<IServerSettingStore>(), cancellation).ConfigureAwait(false);

        McpSignIn needed = kind switch
        {
            OAuthClientKind.Dynamic => McpSignIn.SignIn | McpSignIn.Dynamic,
            OAuthClientKind.Metadata => McpSignIn.SignIn | McpSignIn.Metadata,
            _ => McpSignIn.None,
        };

        return tiers != McpTiers.None && (signIn & needed) == needed;
    }

    /// <summary>
    /// A client whose id is a URL — Client ID Metadata Documents. Read when none is held or the one held is older than
    /// <see cref="McpAuth.DocumentLifetime"/>, validated, and kept as a row so the token endpoint (which never fetches)
    /// and the administrator's list both see it.
    /// </summary>
    private static async Task<(OAuthApp? App, string? Why)> MetadataClientAsync(
        HttpContext context, IOAuthStore store, string clientId, CancellationToken cancellation)
    {
        if (!await McpAllowsAsync(context, OAuthClientKind.Metadata, cancellation).ConfigureAwait(false))
        {
            return (null, "This server does not accept clients that identify themselves by a metadata document at the moment. An administrator allows them in Studio, Organization › Settings › AI assistants, AI clients (MCP).");
        }

        OAuthApp? held = await store.FindAppAsync(clientId, cancellation).ConfigureAwait(false);

        if (held is { Kind: OAuthClientKind.Metadata, FetchedAt: { } at } && DateTimeOffset.UtcNow - at < McpAuth.DocumentLifetime)
        {
            return (held, null);
        }

        if (held is { Kind: not OAuthClientKind.Metadata })
        {
            return (null, null);
        }

        // A client id on an anonymous request makes this server fetch an address and keep a row: the address is held to
        // the registration limiter, and an address that just failed is not fetched again for a few minutes.
        string address = CallerAddress.Of(context)?.ToString() ?? "unknown";

        if (McpAuth.RecentFailure(clientId, DateTimeOffset.UtcNow) is { } remembered)
        {
            return (null, remembered);
        }

        if (!McpAuth.MayRegister(address, DateTimeOffset.UtcNow))
        {
            return (null, "Too many clients have asked this server to read an address recently. Try again later.");
        }

        HostSettings settings = context.RequestServices.GetRequiredService<HostSettings>();
        (ClientMetadataDocuments.Document? document, string? error) = await ClientMetadataDocuments
            .FetchAsync(clientId, settings.WebhooksAllowPrivate, cancellation).ConfigureAwait(false);

        if (document is null)
        {
            McpAuth.NoteFailure(clientId, error ?? "The client's metadata document could not be read.", DateTimeOffset.UtcNow);

            return (null, error);
        }

        if (!await store.RegisterClientAsync(clientId, document.Title, document.RedirectUris, OAuthClientKind.Metadata, McpAuth.MostSelfMadeClients, cancellation, address, McpAuth.MostLivePerAddress)
                .ConfigureAwait(false))
        {
            return (null, "This server cannot keep another client at the moment (the limit is reached, or this address is held by another organization on this server).");
        }

        IAuditLog audit = context.RequestServices.GetRequiredService<IAuditLog>();

        if (held is null)
        {
            await audit.RecordAsync(
                new AuditEvent(Guid.Empty, "(client)", CallerAddress.Of(context)?.ToString(), "oauth.client.register", clientId,
                    JsonSerializer.Serialize(new { kind = "metadata", name = document.Title, redirects = document.RedirectUris.Length }), true),
                cancellation).ConfigureAwait(false);
        }

        return (new OAuthApp(clientId, document.Title, document.RedirectUris, false, DateTimeOffset.UtcNow, OAuthClientKind.Metadata, DateTimeOffset.UtcNow), null);
    }

    /// <summary>
    /// What an authorize request for the MCP endpoint must satisfy beyond an ArcGIS app's — MCP authorization 2025-11-25.
    /// The redirect is already known to be the client's, so a refusal here goes back to it in OAuth's words.
    /// </summary>
    /// <returns>Whether the request may go on to the sign-in page.</returns>
    private static async Task<bool> McpAuthorizeChecksAsync(HttpContext context, Request request, CancellationToken cancellation)
    {
        (McpTiers tiers, McpSignIn signIn) = await McpAuth
            .ReadAsync(context.RequestServices.GetRequiredService<IServerSettingStore>(), cancellation).ConfigureAwait(false);

        if (request.Resource is null)
        {
            Redirect(context, request, ("error", "invalid_request"),
                ("error_description", "resource is required: it names the MCP endpoint the token is for (RFC 8707)."));
            return false;
        }

        if (tiers == McpTiers.None || (signIn & McpSignIn.SignIn) == 0)
        {
            Redirect(context, request, ("error", "access_denied"),
                ("error_description", "MCP sign-in is turned off on this server. An administrator turns it on in Studio, Organization › Settings › AI assistants, AI clients (MCP)."));
            return false;
        }

        // RFC 8707 §2 and MCP authorization §Resource Parameter Implementation: the audience is the MCP endpoint, in the
        // canonical form this request reaches it by. Anything else is `invalid_target` (RFC 8707 §2) — not silently reduced.
        if (!McpAuth.IsMcpResource(request.Resource, McpAuth.ResourceOf(context.Request)))
        {
            Redirect(context, request, ("error", "invalid_target"),
                ("error_description", $"resource must be this server's MCP endpoint, {McpAuth.ResourceOf(context.Request)}, or one of its catalogs."));
            return false;
        }

        // MCP authorization §Authorization Code Protection: PKCE with S256. `plain` is refused here although ArcGIS apps may
        // still use it, and a request with no challenge at all cannot be redeemed by anyone who does not hold the verifier.
        if (request.Challenge is null || !string.Equals(request.ChallengeMethod, "S256", StringComparison.Ordinal))
        {
            Redirect(context, request, ("error", "invalid_request"),
                ("error_description", "An MCP sign-in needs PKCE: code_challenge with code_challenge_method=S256."));
            return false;
        }

        return true;
    }

    /// <summary>
    /// What the sign-in page says to a person asked to let an MCP client in: who is asking, what it will be able to do, and
    /// where it will be sent back — MCP authorization §Localhost Redirect URI Risks: "MUST clearly display the redirect URI
    /// hostname", and a warning for an address on the person's own computer.
    /// </summary>
    private static async Task<Html> McpConsentAsync(HttpContext context, OAuthApp app, Request request, string server)
    {
        (McpTiers tiers, _) = await McpAuth
            .ReadAsync(context.RequestServices.GetRequiredService<IServerSettingStore>(), context.RequestAborted).ConfigureAwait(false);

        Uri.TryCreate(request.RedirectUri, UriKind.Absolute, out Uri? back);
        // The host as a person can tell it from another: the punycode form is shown beside the Unicode one when they differ, so a
        // lookalike name is not read as the real one (MCP authorization §Open Redirection).
        string host = back is null ? request.RedirectUri
            : string.Equals(back.IdnHost, back.Host, StringComparison.OrdinalIgnoreCase) ? back.Authority
            : $"{back.Authority} ({back.IdnHost}{(back.IsDefaultPort ? string.Empty : ':' + back.Port.ToString(CultureInfo.InvariantCulture))})";
        bool local = back is not null && OAuthRules.IsLoopbackHost(back.Host);
        bool editing = (tiers & McpTiers.Edit) != 0;

        Html page = Html.OfReferenced($"<p class=\"who\"><b>{app.Title}</b> wants to use the AI tools of <b>{server}</b> as you.</p>")
            + (editing
                ? Html.Markup("<p class=\"small\" id=\"mcpCan\">It will be able to read what you can read and to add, change and delete features and attachments where you could. It will also be able to make and change items as you: forms, which it can publish, web maps and dashboards; and to run geoprocessing tools. It cannot share or delete items or use the other administration tools: those need you signed in to Graticula itself.</p>")
                : Html.Markup("<p class=\"small\" id=\"mcpCan\">It will be able to read what you can read. It will not be able to change anything.</p>"))
            + Html.OfReferenced($"<p class=\"small\" id=\"mcpBack\">After you sign in you are sent back to <b>{host}</b>. Continue only if you started this from there.</p>");

        if (app.Kind != OAuthClientKind.Registered)
        {
            page += Html.OfReferenced($"<p class=\"small\" id=\"mcpKind\">This client was not set up by an administrator of this server; it identified itself as <code>{app.ClientId}</code>.</p>");
        }

        if (local)
        {
            page += Html.Markup("<p class=\"small bad\" id=\"mcpLocal\">That address is on this computer. Any program running here could be the one receiving the sign-in; continue only if you opened a program on this computer yourself.</p>");
        }

        return page;
    }

    /// <summary>
    /// The access token (and the refresh token that is rotated) for an MCP flow — a session scoped to the MCP endpoint, for
    /// <see cref="McpAccessLifetime"/> whatever <c>expiration</c> the request names.
    /// </summary>
    private static async Task IssueMcpAsync(
        HttpContext context,
        IOAuthStore store,
        LoginService login,
        IAuditLog audit,
        OAuthApp app,
        Principal principal,
        string resource,
        string grant,
        byte[]? fromCode,
        byte[]? rotateFrom,
        DateTimeOffset now,
        CancellationToken cancellation,
        DateTimeOffset? carriedExpiry = null)
    {
        string refresh = SessionToken.Generate();

        // A rotation does not extend the sign-in: the new refresh token ends when the first one of the chain would have, so
        // a stolen chain is not kept alive by being used, and a member signs in again at least every fourteen days.
        DateTimeOffset refreshExpires = carriedExpiry is { } carried && carried < now + OAuthRules.DefaultRefreshLifetime
            ? carried
            : now + OAuthRules.DefaultRefreshLifetime;

        // The refresh token first, and for a refresh by taking the presented one in the same statement: a request that lost the
        // race for it is refused before a session is made, and a token presented twice is answered once.
        if (rotateFrom is not null)
        {
            if (!await store.RotateRefreshAsync(rotateFrom, SessionToken.HashOf(refresh), refreshExpires, now, cancellation).ConfigureAwait(false))
            {
                await TokenErrorAsync(context, "invalid_grant",
                    "The refresh token is unknown, expired, revoked, issued to another app, or its account is disabled.")
                    .ConfigureAwait(false);
                return;
            }
        }
        else
        {
            await store.IssueRefreshAsync(SessionToken.HashOf(refresh), app.ClientId, principal.Id, refreshExpires, fromCode, cancellation, resource)
                .ConfigureAwait(false);
        }

        (string token, AuthenticatedSession session) = await login
            .IssueAsync(principal, CallerAddress.Of(context), cancellation, McpAccessLifetime, boundTo: null, scope: SessionScopes.ArcGis, audience: SessionScopes.McpAudience)
            .ConfigureAwait(false);

        // Before the token is handed out: a replayed code or refresh token of this sign-in revokes it with the refresh tokens (D-645).
        await store.TieSessionToRefreshAsync(session.SessionId, SessionToken.HashOf(refresh), cancellation).ConfigureAwait(false);

        // Never the token, never the refresh token — the row says who was given one and for what.
        await audit.RecordAsync(
            new AuditEvent(principal.Id, principal.Name, CallerAddress.Of(context)?.ToString(), "oauth.token", app.ClientId,
                JsonSerializer.Serialize(new { grant, resource, scope = McpAuth.Scope, kind = app.Kind.ToString().ToLowerInvariant() }), true),
            cancellation).ConfigureAwait(false);

        await Results.Json(new Dictionary<string, object>
        {
            ["access_token"] = token,
            ["token_type"] = "Bearer",
            ["expires_in"] = (long)Math.Max(0, (session.ExpiresAt - now).TotalSeconds),
            ["scope"] = McpAuth.Scope,
            ["refresh_token"] = refresh,
            ["refresh_token_expires_in"] = (long)Math.Max(0, (refreshExpires - now).TotalSeconds),
        }).ExecuteAsync(context).ConfigureAwait(false);
    }

    /// <summary>Whether a client of this kind may be given a token at the token endpoint now.</summary>
    private static async Task<bool> McpTokenAllowedAsync(HttpContext context, OAuthApp app, CancellationToken cancellation) =>
        app.Kind == OAuthClientKind.Registered || await McpAllowsAsync(context, app.Kind, cancellation).ConfigureAwait(false);

    /// <summary>The canonical resource when the request's resource is this endpoint or absent; null when it names another.</summary>
    private static bool McpResourceAgrees(HttpContext context, string? asked, string stored) =>
        McpAuth.IsMcpResource(stored, McpAuth.ResourceOf(context.Request))
        && (asked is null || McpAuth.IsThisResource(asked, stored));
}
