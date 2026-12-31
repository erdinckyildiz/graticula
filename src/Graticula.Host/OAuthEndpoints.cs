using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using Graticula.Core.Markup;
using Graticula.Host.Mcp;
using Graticula.Platform.Admin;
using Graticula.Platform.Identity;
using Graticula.Platform.Secrets;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;
using Microsoft.AspNetCore.WebUtilities;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Primitives;

namespace Graticula.Host;

/// <summary>
/// OAuth 2.0 authorization code with PKCE, for registered apps — ADR-076.
/// </summary>
/// <remarks>
/// <para>
/// <b>The protocol is Esri's published REST reference</b> — <c>/sharing/rest/oauth2/authorize</c> and
/// <c>/token</c> — so an app written against an Enterprise portal needs nothing changed to sign in here.
/// </para>
/// <para>
/// <b>Nothing new decides who a person is.</b> The password goes through
/// <see cref="LoginService.VerifyAsync"/>, with its throttle and its timing equalisation; an access token
/// is a session scoped to the ArcGIS surfaces (Q-154), checked by the same middleware as every other
/// token and refused by <c>/admin</c>. What is new is the registered app, the one-use code and the
/// refresh token.
/// </para>
/// </remarks>
internal static partial class OAuthEndpoints
{
    private const string Root = "/sharing/rest/oauth2";

    private const string LegacyRoot = "/sharing/oauth2";

    private const string FormCookie = "graticula_oauth_form";

    /// <summary>Where the form cookie is sent: both sign-in addresses (Q-170).</summary>
    private const string CookiePath = "/sharing";

    /// <summary>
    /// What ties a sign-in through a provider to the browser that left this page for it — ADR-088 condition 2.
    /// </summary>
    /// <remarks>
    /// <b><c>SameSite=None</c>, and only under <c>/rest/auth</c>,</b> because the sign-in comes back as a cross-site
    /// POST from a SAML provider and a cross-site navigation from an OpenID one, and a stricter cookie is sent on
    /// neither. It carries a random value and nothing else.
    /// </remarks>
    private const string HandoffCookie = "graticula_oauth_handoff";

    private const string HandoffPath = "/rest/auth";

    private static readonly TimeSpan HandoffLifetime = TimeSpan.FromMinutes(10);

    /// <summary>
    /// The OAuth request and its form token, sealed into the page's <c>oauth_state</c> — Q-170: a client that posts only
    /// that, its name and its password, as the ArcGIS API for Python does, is signed in to the app the page was for.
    /// </summary>
    private sealed record SealedState(
        string ClientId, string ResponseType, string RedirectUri, string? State, string? Challenge, string? ChallengeMethod,
        string FormToken, long At, string? Resource = null, string? Scope = null);

    /// <summary>The OAuth request a provider sign-in carries through, sealed — ADR-088 condition 2.</summary>
    private sealed record Handoff(
        string ClientId, string RedirectUri, string? State, string? Challenge, string? ChallengeMethod, string Nonce, long At,
        string? Resource = null, string? Scope = null);

    /// <summary>Maps the protocol and the administration of registered apps.</summary>
    /// <param name="app">The application.</param>
    public static void Map(WebApplication app)
    {
        ArgumentNullException.ThrowIfNull(app);

        // <b>Under both prefixes, because the Maps SDK asks the one the reference does not name.</b>
        // Esri's REST reference documents `/sharing/rest/oauth2/…`; the ArcGIS Maps SDK for
        // JavaScript 4.30, given a portal URL, sends its user to `/sharing/oauth2/authorize` —
        // measured 2026-09-16 driving the SDK against a fixture, where the first attempt ended in a
        // 404. An Enterprise portal answers both, so this does too.
        foreach (string root in (string[])[Root, LegacyRoot])
        {
            app.MapGet($"{root}/authorize", AuthorizeAsync).Governed(SharingGovernedExtensions.Public);
            app.MapPost($"{root}/token", TokenAsync).Governed(SharingGovernedExtensions.Public).DisableAntiforgery();
            app.MapPost($"{root}/revokeToken", RevokeAsync).Governed(SharingGovernedExtensions.Public).DisableAntiforgery();

            // Asked by Esri's own apps right after signing in; Field Maps reads anything but `valid: true` as
            // "Access to this application has been blocked" and signs the person out (found 2026-11-08 on an emulator).
            app.MapGet($"{root}/validateAppAccess", ValidateAppAccessAsync).Governed(SharingGovernedExtensions.Public);
            app.MapPost($"{root}/validateAppAccess", ValidateAppAccessAsync).Governed(SharingGovernedExtensions.Public).DisableAntiforgery();
        }

        // ADR-321 §5.7, D-504: two requests Experience Builder Developer Edition makes on every load, refused in ArcGIS's
        // words rather than answered 404 — neither has anything here to give.
        app.MapPost($"{Root}/platformSelf", PlatformSelfAsync).Governed(SharingGovernedExtensions.Public).DisableAntiforgery();
        app.MapPost($"{Root}/exchangeToken", ExchangeTokenAsync).Governed(SharingGovernedExtensions.Public).DisableAntiforgery();

        app.MapPost($"{Root}/signin", SignInAsync).Governed(SharingGovernedExtensions.Public).DisableAntiforgery();

        // <b>And without `rest`, which is where the ArcGIS API for Python posts — Q-170, 2026-10-15.</b> Its
        // `GIS(url, username, password)` reads the sign-in page's `oAuthInfo` and posts its `oauth_state` here, as a
        // Portal's own page is posted.
        app.MapPost($"{LegacyRoot}/signin", SignInAsync).Governed(SharingGovernedExtensions.Public).DisableAntiforgery();

        // ADR-088 condition 2: the way from this page to an organisation's own sign-in.
        app.MapGet($"{Root}/external", ExternalAsync).Governed(SharingGovernedExtensions.Public);
        app.MapGet($"{Root}/approval", Approval).Governed(SharingGovernedExtensions.Public);

        app.MapGet("/admin/oauth/apps", ListAppsAsync);
        app.MapPost("/admin/oauth/apps", CreateAppAsync);
        app.MapDelete("/admin/oauth/apps/{**clientId}", DeleteAppAsync);
    }

    // ---------------------------------------------------------------- app access

    private static readonly string[] NoSuchApp = ["client_id names no app registered here."];

    /// <summary>The client id Experience Builder Developer Edition asks <c>validateAppAccess</c> about — ADR-321 §5.2.</summary>
    internal const string ExperienceBuilderAppId = "experienceBuilder";

    /// <summary>
    /// Whether the token's holder may use the app <c>client_id</c> names — <c>{"valid": true, "viewOnlyUserTypeApp": false}</c>.
    /// </summary>
    /// <remarks>
    /// <para>
    /// <b>The contract is the public one</b>: arcgis-rest-js's <c>validateAppAccess</c> and its <c>IAppAccess</c> —
    /// <c>client_id</c> and a token in, <c>valid</c> and <c>viewOnlyUserTypeApp</c> out, 498 <i>Invalid token.</i> for
    /// a token that is not good and 400 for a client id that is not. No token at all is 499, as everywhere else here.
    /// </para>
    /// <para>
    /// <b>Every registered app is allowed to every member.</b> This server has no per-app access list and no view-only
    /// user type, so the answer says so rather than inventing either. A rejected token never reaches here: the
    /// authentication step answers it 498 first, as on the rest of <c>/sharing/rest</c>.
    /// </para>
    /// </remarks>
    private static async Task ValidateAppAccessAsync(HttpContext context, IOAuthStore store, CancellationToken cancellation)
    {
        string? clientId = context.Request.Query["client_id"].FirstOrDefault();

        if (string.IsNullOrEmpty(clientId) && context.Request.HasFormContentType)
        {
            clientId = (await context.Request.ReadFormAsync(cancellation).ConfigureAwait(false))["client_id"].FirstOrDefault();
        }

        context.Response.Headers.CacheControl = "no-store";
        RequestPrincipal? current = context.Features.Get<RequestPrincipal>();

        if (current is null || current.Principal == Principal.Anonymous)
        {
            await TokenRequired.WriteAsync(context).ConfigureAwait(false);
            return;
        }

        // ADR-321 §5.2: Experience Builder's own name in an ArcGIS portal, asked by the Developer Edition after sign-in about
        // the member rather than about the customer's registration. Nobody signs in through it — it has no redirect — so it
        // is answered without a row, as every registered app is answered: every member may use it.
        if (string.IsNullOrEmpty(clientId)
            || (!string.Equals(clientId, ExperienceBuilderAppId, StringComparison.Ordinal)
                && await store.FindAppAsync(clientId, cancellation).ConfigureAwait(false) is null))
        {
            await Results.Json(new { error = new { code = 400, message = "Invalid request", details = NoSuchApp } })
                .ExecuteAsync(context).ConfigureAwait(false);
            return;
        }

        await Results.Json(new { valid = true, viewOnlyUserTypeApp = false }).ExecuteAsync(context).ConfigureAwait(false);
    }

    /// <summary>
    /// <c>platformSelf</c>: an app-specific token for a browser carrying ArcGIS Online's own platform cookie — ADR-321 §5.7.
    /// </summary>
    /// <remarks>
    /// This server sets no such cookie, so there is never one to exchange: the answer is ArcGIS Online's to a request
    /// without it, measured 2026-12-10 — HTTP 200, <c>{"error":{"code":403,"messageCode":"GWM_0003",…}}</c>. The builder
    /// then signs in as it already did.
    /// </remarks>
    private static Task PlatformSelfAsync(HttpContext context)
    {
        context.Response.Headers.CacheControl = "no-store";
        return Results.Json(new
        {
            error = new
            {
                code = 403,
                messageCode = "GWM_0003",
                message = "You do not have permissions to access this resource or perform this operation.",
                details = Array.Empty<string>(),
            },
        }).ExecuteAsync(context);
    }

    /// <summary><c>exchangeToken</c>: a token for one app in place of the session's — ADR-321 §5.7, refused.</summary>
    /// <remarks>
    /// No public reference describes it, so its answer is not guessed at: <c>client_id</c> missing is ArcGIS Online's
    /// <i>client_id not specified</i> (measured 2026-12-10, HTTP 200, code 400), and anything else is a refusal that says
    /// why — a token here is not bound to an app, so the session's own serves every app. Never 498, which would tell a
    /// client holding a good token to sign in again. The builder logs that it is using the session's token, which it is.
    /// </remarks>
    private static async Task ExchangeTokenAsync(HttpContext context, CancellationToken cancellation)
    {
        IFormCollection form = context.Request.HasFormContentType
            ? await context.Request.ReadFormAsync(cancellation).ConfigureAwait(false)
            : FormCollection.Empty;
        string clientId = form["client_id"].FirstOrDefault() ?? context.Request.Query["client_id"].FirstOrDefault() ?? string.Empty;

        context.Response.Headers.CacheControl = "no-store";
        string message = clientId.Length == 0
            ? "client_id not specified"
            : "Exchanging a token is not offered: a token from this portal is not bound to an app, so the session's own token "
              + "serves every app.";

        await Results.Json(new { error = new { code = 400, message, details = Array.Empty<string>() } })
            .ExecuteAsync(context).ConfigureAwait(false);
    }

    // ---------------------------------------------------------------- authorize and sign in

    /// <summary>The parameters an authorize request carries, and the sign-in form carries back.</summary>
    private sealed record Request(
        string ClientId,
        string ResponseType,
        string RedirectUri,
        string? State,
        string? Challenge,
        string? ChallengeMethod,
        string? Resource = null,
        string? Scope = null);

    private static Request Read(Func<string, string?> value) =>
        new(
            value("client_id") ?? string.Empty,
            value("response_type") ?? string.Empty,
            value("redirect_uri") ?? string.Empty,
            value("state"),
            NullIfEmpty(value("code_challenge")),
            NullIfEmpty(value("code_challenge_method")),
            NullIfEmpty(value("resource")),
            NullIfEmpty(value("scope")));

    private static async Task AuthorizeAsync(HttpContext context, IOAuthStore store, CancellationToken cancellation)
    {
        Request request = Read(name => context.Request.Query[name].FirstOrDefault());

        if (await VerifiedAppAsync(context, store, request, cancellation).ConfigureAwait(false) is not { } app)
        {
            return;
        }

        // <b>From here the redirect is known to be the app's, so a mistake is sent back to it</b> in
        // OAuth's words rather than shown as a page the app never sees.
        if (request.Resource is not null || app.Kind != OAuthClientKind.Registered)
        {
            if (!await McpAuthorizeChecksAsync(context, request, cancellation).ConfigureAwait(false))
            {
                return;
            }
        }

        if (!string.Equals(request.ResponseType, "code", StringComparison.Ordinal))
        {
            Redirect(context, request, ("error", "unsupported_response_type"),
                ("error_description", "This server issues authorization codes only; response_type=token is not offered (ADR-076)."));
            return;
        }

        if (!OAuthRules.IsKnownMethod(request.ChallengeMethod) || (request.ChallengeMethod is not null && request.Challenge is null))
        {
            Redirect(context, request, ("error", "invalid_request"),
                ("error_description", "code_challenge_method must be S256 or plain, and needs a code_challenge."));
            return;
        }

        await SignInPageAsync(context, app, request, message: null, status: 200).ConfigureAwait(false);
    }

    private static async Task SignInAsync(
        HttpContext context, IOAuthStore store, LoginService login, IAuditLog audit, CancellationToken cancellation)
    {
        if (!context.Request.HasFormContentType)
        {
            await ErrorPageAsync(context, 400, "This address takes the sign-in form this server shows, and nothing else.")
                .ConfigureAwait(false);
            return;
        }

        IFormCollection form = await context.Request.ReadFormAsync(cancellation).ConfigureAwait(false);
        Request request = Read(name => form[name].FirstOrDefault());
        string? posted = form["form_token"].FirstOrDefault();

        // <b>Or the sealed `oauth_state` alone, as the ArcGIS API for Python posts it — Q-170.</b> The request it
        // carries is the server's own, sealed with its key, so nothing in it is the client's to change; the form token
        // inside it is held to the cookie exactly as the field is.
        if (string.IsNullOrEmpty(posted)
            && form["oauth_state"].FirstOrDefault() is { Length: > 0 } carriedState
            && UnsealState(carriedState, context.RequestServices.GetRequiredService<SecretProtector>()) is { } unsealed)
        {
            request = new Request(
                unsealed.ClientId, unsealed.ResponseType, unsealed.RedirectUri, unsealed.State, unsealed.Challenge,
                unsealed.ChallengeMethod, unsealed.Resource, unsealed.Scope);
            posted = unsealed.FormToken;
        }

        // <b>The form token against its cookie, before anything else is believed.</b> A page elsewhere
        // can post this form but cannot read or send the cookie, so it cannot sign a visitor in as
        // somebody of its choosing (ADR-076 §4).
        string? kept = context.Request.Cookies[FormCookie];

        if (string.IsNullOrEmpty(posted) || string.IsNullOrEmpty(kept)
            || !CryptographicOperations.FixedTimeEquals(Encoding.ASCII.GetBytes(posted), Encoding.ASCII.GetBytes(kept)))
        {
            await ErrorPageAsync(context, 400,
                "This sign-in form has expired, or did not come from this server. Go back to the app and start signing in again.")
                .ConfigureAwait(false);
            return;
        }

        // The client and redirect are checked again: the form's fields are the browser's to change.
        if (await VerifiedAppAsync(context, store, request, cancellation).ConfigureAwait(false) is not { } app)
        {
            return;
        }

        // And the MCP rules again: S256, the resource and the switches were enforced when the form was shown, but the form's
        // fields are the browser's, and one dropped here would otherwise be believed.
        if ((request.Resource is not null || app.Kind != OAuthClientKind.Registered)
            && !await McpAuthorizeChecksAsync(context, request, cancellation).ConfigureAwait(false))
        {
            return;
        }

        string name = form["username"].FirstOrDefault() ?? string.Empty;
        string password = form["password"].FirstOrDefault() ?? string.Empty;

        (LoginFailure failure, Principal? principal) = string.IsNullOrWhiteSpace(name)
            ? (LoginFailure.InvalidCredentials, null)
            : await login.VerifyAsync(name, password, CallerAddress.Of(context), cancellation).ConfigureAwait(false);

        if (failure != LoginFailure.None)
        {
            await RecordAsync(context, audit, Guid.Empty, name, "oauth.signin", app.ClientId, succeeded: false, cancellation)
                .ConfigureAwait(false);

            // The same two sentences the generateToken doors give, so this door tells nobody more.
            bool throttled = failure is LoginFailure.AddressThrottled or LoginFailure.AccountThrottled;
            await SignInPageAsync(
                    context, app, request,
                    throttled ? "Too many failed sign-in attempts. Wait and try again."
                        : "The name or password is incorrect." + OtherOrganizationSentence(name),
                    throttled ? 429 : 401,
                    typedName: name,

                    // In the words the ArcGIS API for Python looks for in `oAuthInfo.messages`, so it raises its own
                    // error rather than failing to find a code (Q-170).
                    said: throttled ? "Too many invalid attempts. Please try again later." : "Invalid username or password.")
                .ConfigureAwait(false);
            return;
        }

        // ADR-201: the second step, after the password and before a code is issued. The person is sent back to the form
        // with their name kept and told what is missing; the password is typed again, never carried in the page.
        LoginFailure second = (await login.SecondStepAsync(
            principal!, name, form["code"].FirstOrDefault(), CallerAddress.Of(context), cancellation,
            AuthEndpoints.SecondFactorIssuer(context)).ConfigureAwait(false)).Failure;

        if (second != LoginFailure.None)
        {
            await RecordAsync(context, audit, principal!.Id, name, "oauth.signin", app.ClientId, succeeded: false, cancellation)
                .ConfigureAwait(false);

            bool slowed = second is LoginFailure.AddressThrottled or LoginFailure.AccountThrottled;
            await SignInPageAsync(
                    context, app, request,
                    slowed ? "Too many failed sign-in attempts. Wait and try again."
                        : second == LoginFailure.SecondFactorRequired
                            ? "This account also asks for a code from its authenticator app, or a recovery code. Type your password again with the code."
                            // ADR-201 condition 2: a secret is set up where it can be shown, not in an application's window.
                            : second == LoginFailure.SecondFactorSetupRequired
                                ? "Your organisation requires a second factor, and this account has none yet. Sign in to Graticula in a browser once to set one up, then sign in here again."
                                : "The code is incorrect or has been used. Type your password again with the code your app shows now.",
                    slowed ? 429 : 401,
                    typedName: name,
                    said: slowed ? "Too many invalid attempts. Please try again later." : "A verification code is required.")
                .ConfigureAwait(false);
            return;
        }

        await IssueAsync(context, store, audit, app, request, principal!, cancellation).ConfigureAwait(false);
    }

    /// <summary>A code for the app, recorded, and the browser sent back to it — whichever way the person signed in.</summary>
    private static async Task IssueAsync(
        HttpContext context, IOAuthStore store, IAuditLog audit, OAuthApp app, Request request, Principal principal, CancellationToken cancellation)
    {
        string code = SessionToken.Generate();
        byte[] hash = SessionToken.HashOf(code);

        await store.IssueCodeAsync(
                hash, app.ClientId, principal.Id, request.RedirectUri, request.Challenge, request.ChallengeMethod,
                DateTimeOffset.UtcNow + OAuthRules.CodeLifetime, cancellation, request.Resource)
            .ConfigureAwait(false);

        await RecordAsync(context, audit, principal.Id, principal.Name, "oauth.signin", app.ClientId, succeeded: true, cancellation)
            .ConfigureAwait(false);

        context.Response.Cookies.Delete(FormCookie, new CookieOptions { Path = context.Request.PathBase.Add(CookiePath) });

        if (string.Equals(request.RedirectUri, OAuthRules.OutOfBand, StringComparison.Ordinal))
        {
            context.Response.Redirect($"{context.Request.PathBase}{Root}/approval?code={Uri.EscapeDataString(code)}");
            return;
        }

        Redirect(context, request, ("code", code));
    }

    /// <summary>
    /// The out-of-band page: the code in the title and in the text, for an app that reads either.
    /// </summary>
    /// <remarks>
    /// <b>What a native SDK reads from it is not verified here</b> — ADR-076 condition 4 is a device.
    /// The code is in both places so a person can also copy it by hand.
    /// </remarks>
    private static async Task Approval(HttpContext context)
    {
        string code = context.Request.Query["code"].FirstOrDefault() ?? string.Empty;

        context.Response.Headers.CacheControl = "no-store";

        // The title is text and the renderer escapes it once. It was escaped here as well until 2026-10-31, so a code
        // carrying `&` reached the title as `&amp;amp;`; a code this server issues is base64url and never did.
        await HtmlAsync(context, 200, $"SUCCESS code={code}",
            Html.OfReferenced($"<h1>Signed in</h1><p>Return to the app. If it asks for a code, it is:</p><p class=\"code\">{code}</p>")
            + OAuthInfo(new Dictionary<string, object?>()),
            formTarget: null).ConfigureAwait(false);
    }

    /// <summary>
    /// The registered app, when the client id is registered and the redirect is one of its own; otherwise
    /// an error page, and never a redirect.
    /// </summary>
    /// <remarks>
    /// <b>Shown rather than redirected</b>, because sending a browser to an address the app has not
    /// registered is the open redirect OAuth 2.0 §4.1.2.1 forbids — and it is how a code would be
    /// delivered to somebody who merely typed a URL.
    /// </remarks>
    private static async Task<OAuthApp?> VerifiedAppAsync(
        HttpContext context, IOAuthStore store, Request request, CancellationToken cancellation)
    {
        (OAuthApp? app, string? why) = await McpResolveClientAsync(context, store, request.ClientId, cancellation).ConfigureAwait(false);

        if (app is null)
        {
            await ErrorPageAsync(context, 400,
                why ?? $"No app is registered here as '{request.ClientId}'. An administrator of this server registers the apps that may sign people in.")
                .ConfigureAwait(false);
            return null;
        }

        // ADR-342 §5.3: a client that was not registered by an administrator may only ever ask for the MCP endpoint, whatever
        // else the form says — it is never given an ArcGIS-scoped token by registering itself.
        if (app.Kind != OAuthClientKind.Registered && request.Resource is null)
        {
            await ErrorPageAsync(context, 400,
                $"'{app.Title}' registered itself here and may only sign in to the MCP endpoint: its request names no resource.")
                .ConfigureAwait(false);
            return null;
        }

        // MCP authorization 2025-11-25 §Open Redirection: "MUST validate exact redirect URIs against pre-registered values".
        // An ArcGIS sign-in keeps the tolerances ADR-076 and ADR-321 gave the apps that need them; one that asks for the MCP
        // endpoint, or that registered itself, gets the exact match (and RFC 8252's any-port for a loopback address).
        bool exact = request.Resource is not null || app.Kind != OAuthClientKind.Registered;

        // A desktop app that shipped registered gets RFC 8252's any-port too (ADR-391): it takes whatever port is free.
        if (!app.RedirectUris.Any(registered =>
                ((exact || app.Builtin) && OAuthRules.RedirectMatchesExactly(registered, request.RedirectUri))
                || (!exact && SameRedirect(registered, request.RedirectUri))))
        {
            await ErrorPageAsync(context, 400,
                $"'{app.Title}' is not registered to receive sign-ins at '{request.RedirectUri}', so this server will not send one there.")
                .ConfigureAwait(false);
            return null;
        }

        return app;
    }

    /// <summary>
    /// A registered redirect and a requested one are the same address: allowing one trailing slash, and
    /// the requested one's own query when the registered one has none.
    /// </summary>
    /// <remarks>
    /// <para>
    /// <b>The query, because the Maps SDK sends the page it is on.</b> Measured 2026-09-16: an app at
    /// <c>http://localhost:8767/app.html?portal=…</c> sent that whole URL as <c>redirect_uri</c>, and an
    /// app cannot be expected to register every query string its page is ever opened with. The query is
    /// the app's own business at an address the app registered; the scheme, host, port and path still
    /// have to match exactly.
    /// </para>
    /// <para>
    /// <b>The slash, and nothing looser.</b> Esri's field apps are registered as
    /// <c>arcgis-fieldmaps://auth/</c> and a client building the URL itself may drop the slash; a path
    /// prefix match would let <c>https://app.example/cb/../elsewhere</c> through.
    /// </para>
    /// </remarks>
    private static bool SameRedirect(string registered, string requested)
    {
        if (requested.Length == 0)
        {
            return false;
        }

        if (string.Equals(registered, requested, StringComparison.Ordinal)
            || string.Equals(registered.TrimEnd('/'), requested.TrimEnd('/'), StringComparison.Ordinal))
        {
            return true;
        }

        int query = requested.IndexOf('?', StringComparison.Ordinal);

        return (query > 0
                && !registered.Contains('?', StringComparison.Ordinal)
                && !requested.Contains('#', StringComparison.Ordinal)
                && string.Equals(registered.TrimEnd('/'), requested[..query].TrimEnd('/'), StringComparison.Ordinal))
            || BelowRegistered(registered, requested);
    }

    /// <summary>
    /// A requested redirect below a registered web address that ends in <c>/</c> — ADR-321 §5.1.
    /// </summary>
    /// <remarks>
    /// <para>
    /// <b>Because Esri's own guide registers the folder and the client sends a page in it.</b> Experience Builder
    /// Developer Edition's install guide has the customer register <c>https://localhost:3001/</c>, and the builder then
    /// sends <c>https://localhost:3001/jimu-core/oauth-callback.html?…</c> (measured 2026-11-24 on 1.17); a published
    /// experience sends its own page. A portal that refused that refused everyone who followed the guide.
    /// </para>
    /// <para>
    /// <b>Narrower than a prefix.</b> Only an <c>https</c> (or loopback <c>http</c>) registration whose path ends in
    /// <c>/</c>, so <c>https://app.example/cb</c> still matches only itself and its query; the same scheme, host and port;
    /// and no path that could climb out of the folder once a browser or a server normalises it — a <c>.</c> or <c>..</c>
    /// segment, an encoded dot, slash or backslash, or a backslash. No fragment, as everywhere here.
    /// </para>
    /// </remarks>
    internal static bool BelowRegistered(string registered, string requested)
    {
        if (!registered.EndsWith('/')
            || registered.Contains('?', StringComparison.Ordinal)
            || requested.Contains('#', StringComparison.Ordinal)
            || requested.Contains('\\', StringComparison.Ordinal)
            || !Uri.TryCreate(registered, UriKind.Absolute, out Uri? folder)
            || !(folder.Scheme == Uri.UriSchemeHttps || (folder.Scheme == Uri.UriSchemeHttp && folder.IsLoopback)))
        {
            return false;
        }

        int query = requested.IndexOf('?', StringComparison.Ordinal);
        string path = query < 0 ? requested : requested[..query];

        if (!path.StartsWith(registered, StringComparison.Ordinal) || path.Length == registered.Length)
        {
            return false;
        }

        string below = path[registered.Length..];

        if (below.Contains("%2e", StringComparison.OrdinalIgnoreCase)
            || below.Contains("%2f", StringComparison.OrdinalIgnoreCase)
            || below.Contains("%5c", StringComparison.OrdinalIgnoreCase)
            || below.Split('/').Any(segment => segment is "." or ".."))
        {
            return false;
        }

        // The scheme, host and port are the registered one's because the text starts with it; parsing confirms the
        // whole is still one absolute URL of that origin, which a userinfo trick in the remainder could not survive.
        return Uri.TryCreate(requested, UriKind.Absolute, out Uri? asked)
            && string.Equals(asked.Scheme, folder.Scheme, StringComparison.Ordinal)
            && string.Equals(asked.Host, folder.Host, StringComparison.OrdinalIgnoreCase)
            && asked.Port == folder.Port;
    }

    private static void Redirect(HttpContext context, Request request, params (string Key, string Value)[] values)
    {
        StringBuilder target = new(request.RedirectUri);
        char joiner = request.RedirectUri.Contains('?', StringComparison.Ordinal) ? '&' : '?';

        foreach ((string key, string value) in values.Append(("state", request.State ?? string.Empty)))
        {
            if (key == "state" && request.State is null)
            {
                continue;
            }

            target.Append(joiner).Append(key).Append('=').Append(Uri.EscapeDataString(value));
            joiner = '&';
        }

        context.Response.Headers.CacheControl = "no-store";
        context.Response.Redirect(target.ToString());
    }

    // ---------------------------------------------------------------- token and revoke

    private static async Task TokenAsync(
        HttpContext context, IOAuthStore store, LoginService login, HostSettings settings, IApiKeyStore keys, IAuditLog audit,
        CancellationToken cancellation)
    {
        context.Response.Headers.CacheControl = "no-store";

        if (!context.Request.HasFormContentType)
        {
            await TokenErrorAsync(context, "invalid_request", "Send the parameters as a form, in the body of a POST.").ConfigureAwait(false);
            return;
        }

        IFormCollection form = await context.Request.ReadFormAsync(cancellation).ConfigureAwait(false);
        string clientId = form["client_id"].FirstOrDefault() ?? string.Empty;
        string grant = form["grant_type"].FirstOrDefault() ?? string.Empty;

        // ADR-200 condition 2: a service account's app credentials. Its client id is the account's name, not a registered
        // app's, so this is decided before the registered apps are looked in.
        if (grant == "client_credentials")
        {
            await ClientCredentialsAsync(context, form, clientId, login, keys, audit, cancellation).ConfigureAwait(false);
            return;
        }

        // An MCP client (it names the resource it wants the token for, RFC 8707) is answered in RFC 6749 §5.2's own shape.
        string? resource = NullIfEmpty(form["resource"].FirstOrDefault());

        if (resource is not null)
        {
            context.Items[StandardErrors] = true;
        }

        if (clientId.Length == 0 || await store.FindAppAsync(clientId, cancellation).ConfigureAwait(false) is not { } app
            || !await McpTokenAllowedAsync(context, app, cancellation).ConfigureAwait(false))
        {
            await TokenErrorAsync(context, "invalid_client", "client_id is not an app registered here.", status: resource is null ? 400 : 401)
                .ConfigureAwait(false);
            return;
        }

        if (app.Kind != OAuthClientKind.Registered)
        {
            context.Items[StandardErrors] = true;
        }

        TimeSpan? lifetime = int.TryParse(form["expiration"].FirstOrDefault(), NumberStyles.None, CultureInfo.InvariantCulture, out int minutes)
            && minutes > 0
                ? TimeSpan.FromMinutes(minutes)
                : OAuthRules.DefaultAccessLifetime;

        DateTimeOffset now = DateTimeOffset.UtcNow;

        switch (grant)
        {
            case "authorization_code":
            {
                string code = form["code"].FirstOrDefault() ?? string.Empty;
                byte[] codeHash = SessionToken.HashOf(code);

                (CodeRedemption outcome, OAuthCode? redeemed) = code.Length == 0
                    ? (CodeRedemption.Unknown, null)
                    : await store.RedeemCodeAsync(codeHash, now, cancellation).ConfigureAwait(false);

                if (outcome == CodeRedemption.Replayed)
                {
                    await TokenErrorAsync(context, "invalid_grant",
                        "This code was already exchanged. A code is used once; the refresh token its first use issued has been revoked, because a code held twice has leaked.")
                        .ConfigureAwait(false);
                    return;
                }

                if (outcome != CodeRedemption.Redeemed
                    || redeemed!.Principal is not { } principal
                    || !string.Equals(redeemed.ClientId, app.ClientId, StringComparison.Ordinal)
                    || !string.Equals(redeemed.RedirectUri, form["redirect_uri"].FirstOrDefault(), StringComparison.Ordinal))
                {
                    await TokenErrorAsync(context, "invalid_grant",
                        "The code is unknown, expired, issued to another app or another redirect_uri, or its account is disabled.")
                        .ConfigureAwait(false);
                    return;
                }

                if (!OAuthRules.Verifies(redeemed.Challenge, redeemed.ChallengeMethod, form["code_verifier"].FirstOrDefault()))
                {
                    await TokenErrorAsync(context, "invalid_grant",
                        "code_verifier does not answer the code_challenge this code was issued with.")
                        .ConfigureAwait(false);
                    return;
                }

                // ADR-342: a code asked for the MCP endpoint is redeemed for a token for that endpoint — the `resource` the
                // exchange repeats (RFC 8707 §2.2, MCP authorization §Resource Parameter Implementation: "MUST be included in
                // both authorization requests and token requests") must be that one, and the token is scoped to it.
                if (redeemed.Resource is { } audience)
                {
                    context.Items[StandardErrors] = true;

                    if (!McpResourceAgrees(context, resource, audience))
                    {
                        await TokenErrorAsync(context, "invalid_target", "resource is not the endpoint this code was issued for.")
                            .ConfigureAwait(false);
                        return;
                    }

                    await IssueMcpAsync(context, store, login, audit, app, principal, audience, "authorization_code", codeHash, null, now, cancellation)
                        .ConfigureAwait(false);
                    return;
                }

                if (app.Kind != OAuthClientKind.Registered)
                {
                    await TokenErrorAsync(context, "invalid_grant", "This client may only be given a token for the MCP endpoint.").ConfigureAwait(false);
                    return;
                }

                await IssueAsync(context, store, login, settings, app, principal, lifetime, now, withRefresh: true, codeHash, cancellation)
                    .ConfigureAwait(false);
                return;
            }

            case "refresh_token":
            case "exchange_refresh_token":
            {
                string refresh = form["refresh_token"].FirstOrDefault() ?? string.Empty;
                byte[] refreshHash = SessionToken.HashOf(refresh);

                bool exchange = grant == "exchange_refresh_token";

                (string ClientId, Principal Principal, DateTimeOffset ExpiresAt, string? Resource)? live = refresh.Length == 0
                    ? null
                    : await store.FindRefreshAsync(refreshHash, now, cancellation).ConfigureAwait(false);

                if (live is not { } found || !string.Equals(found.ClientId, app.ClientId, StringComparison.Ordinal))
                {
                    // A refresh token of the MCP flow that was already rotated, presented again: it was copied, or it was
                    // kept after the client had moved on. Whoever holds the descendant is not known, so none is trusted — the
                    // sign-in's whole chain is revoked, except for a few seconds in which a retry after a lost response is
                    // taken for what it most likely is (OAuth 2.1 §4.3.1, MCP authorization §Token Theft).
                    if (refresh.Length > 0
                        && await store.RevokeRefreshFamilyOnReuseAsync(refreshHash, now, McpAuth.RotationGrace, cancellation).ConfigureAwait(false))
                    {
                        context.Items[StandardErrors] = true;
                        await RecordAsync(context, audit, Guid.Empty, "(client)", "oauth.refresh.reuse", app.ClientId, succeeded: false, cancellation)
                            .ConfigureAwait(false);
                    }

                    await TokenErrorAsync(context, "invalid_grant",
                        "The refresh token is unknown, expired, revoked, issued to another app, or its account is disabled.")
                        .ConfigureAwait(false);
                    return;
                }

                // ADR-342: a refresh token issued for the MCP endpoint gives a token for it again — and is rotated, as MCP
                // authorization §Token Theft requires of a public client ("MUST rotate refresh tokens", OAuth 2.1 §4.3.1): the
                // one presented is spent by the exchange, so a copy somebody kept is worth nothing once the owner has refreshed.
                if (found.Resource is { } held)
                {
                    context.Items[StandardErrors] = true;

                    if (exchange || !McpResourceAgrees(context, resource, held))
                    {
                        await TokenErrorAsync(context, exchange ? "unsupported_grant_type" : "invalid_target",
                            exchange ? "exchange_refresh_token is for ArcGIS apps." : "resource is not the endpoint this refresh token was issued for.")
                            .ConfigureAwait(false);
                        return;
                    }

                    await IssueMcpAsync(context, store, login, audit, app, found.Principal, held, "refresh_token", null, refreshHash, now, cancellation, found.ExpiresAt)
                        .ConfigureAwait(false);
                    return;
                }

                if (app.Kind != OAuthClientKind.Registered)
                {
                    await TokenErrorAsync(context, "invalid_grant", "This client may only be given a token for the MCP endpoint.").ConfigureAwait(false);
                    return;
                }

                if (exchange && !app.RedirectUris.Any(r => SameRedirect(r, form["redirect_uri"].FirstOrDefault() ?? string.Empty)))
                {
                    await TokenErrorAsync(context, "invalid_grant", "redirect_uri is not one registered for this app.").ConfigureAwait(false);
                    return;
                }

                if (exchange)
                {
                    await store.RevokeRefreshAsync(refreshHash, cancellation).ConfigureAwait(false);
                }

                await IssueAsync(context, store, login, settings, app, found.Principal, lifetime, now, withRefresh: exchange, fromCode: null, cancellation)
                    .ConfigureAwait(false);
                return;
            }

            default:
                await TokenErrorAsync(context, "unsupported_grant_type",
                    "grant_type must be authorization_code, refresh_token, exchange_refresh_token or client_credentials.")
                    .ConfigureAwait(false);
                return;
        }
    }

    /// <summary>The lifetime of an app token when <c>expiration</c> is not sent — ArcGIS's two hours.</summary>
    internal static readonly TimeSpan AppTokenLifetime = TimeSpan.FromHours(2);

    /// <summary>
    /// <c>client_credentials</c> — ADR-200 condition 2, owner decision 2026-10-31 (*"Kur"*): ArcGIS's app credentials on a
    /// service account. <c>client_id</c> is the account's name and <c>client_secret</c> one of its secrets.
    /// </summary>
    /// <remarks>
    /// <para>
    /// <b>The token is the account's, with everything a key's carries</b>: it opens the ArcGIS faces and not the native
    /// administration API (scope <c>arcgis</c>), and the request resolving it takes the administrator role and every
    /// owning privilege away (<c>ForAMachine</c>), because the principal is a machine whichever way it signed in.
    /// </para>
    /// <para>
    /// <b>No refresh token</b>, as ArcGIS issues none for this grant: the secret is the refresh. The lifetime is what
    /// <c>expiration</c> asks, in minutes, two hours when absent, never past the deployment's session lifetime nor past
    /// the secret's own expiry; and revoking the secret ends every token it bought.
    /// </para>
    /// </remarks>
    private static async Task ClientCredentialsAsync(
        HttpContext context, IFormCollection form, string clientId, LoginService login, IApiKeyStore keys, IAuditLog audit,
        CancellationToken cancellation)
    {
        string secret = form["client_secret"].FirstOrDefault() ?? string.Empty;

        if (clientId.Length == 0 || secret.Length == 0)
        {
            await TokenErrorAsync(context, "invalid_request", "client_credentials needs client_id and client_secret.")
                .ConfigureAwait(false);
            return;
        }

        (LoginFailure failure, Principal? principal, Guid secretId, DateTimeOffset? secretExpires) = await login
            .VerifyClientSecretAsync(clientId, secret, CallerAddress.Of(context), keys, cancellation)
            .ConfigureAwait(false);

        if (failure != LoginFailure.None)
        {
            await RecordAsync(context, audit, Guid.Empty, clientId, "oauth.clientcredentials", clientId, succeeded: false, cancellation)
                .ConfigureAwait(false);

            if (failure is LoginFailure.AddressThrottled or LoginFailure.AccountThrottled)
            {
                await TokenErrorAsync(context, "invalid_client", "Too many invalid attempts. Please try again later.", 429)
                    .ConfigureAwait(false);
                return;
            }

            // One sentence for every reason, as the key lookup and the sign-in give.
            await TokenErrorAsync(context, "invalid_client",
                "Invalid client_id or client_secret: the service account is unknown or disabled, or the secret is wrong, "
                + "revoked or expired.").ConfigureAwait(false);
            return;
        }

        DateTimeOffset now = DateTimeOffset.UtcNow;
        TimeSpan lifetime = int.TryParse(form["expiration"].FirstOrDefault(), NumberStyles.None, CultureInfo.InvariantCulture, out int minutes)
            && minutes > 0
                ? TimeSpan.FromMinutes(minutes)
                : AppTokenLifetime;

        if (secretExpires is { } ends && ends - now < lifetime)
        {
            lifetime = ends - now;
        }

        (string token, AuthenticatedSession session) = await login
            .IssueAsync(principal!, CallerAddress.Of(context), cancellation, lifetime, boundTo: null, scope: SessionScopes.ArcGis)
            .ConfigureAwait(false);

        await keys.LinkSessionAsync(session.SessionId, secretId, cancellation).ConfigureAwait(false);

        await RecordAsync(context, audit, principal!.Id, principal.Name, "oauth.clientcredentials", clientId, succeeded: true, cancellation)
            .ConfigureAwait(false);

        await Results.Json(new Dictionary<string, object>
        {
            ["access_token"] = token,
            ["expires_in"] = (long)Math.Max(0, (session.ExpiresAt - now).TotalSeconds),
        }).ExecuteAsync(context).ConfigureAwait(false);
    }

    private static async Task IssueAsync(
        HttpContext context,
        IOAuthStore store,
        LoginService login,
        HostSettings settings,
        OAuthApp app,
        Principal principal,
        TimeSpan? lifetime,
        DateTimeOffset now,
        bool withRefresh,
        byte[]? fromCode,
        CancellationToken cancellation)
    {
        (string token, AuthenticatedSession session) = await login
            .IssueAsync(principal, CallerAddress.Of(context), cancellation, lifetime, boundTo: null, scope: SessionScopes.ArcGis)
            .ConfigureAwait(false);

        Dictionary<string, object> answer = new()
        {
            ["access_token"] = token,
            ["expires_in"] = (long)Math.Max(0, (session.ExpiresAt - now).TotalSeconds),
            ["username"] = principal.Name,
            ["ssl"] = settings.RequireHttps,
        };

        if (withRefresh)
        {
            string refresh = SessionToken.Generate();
            DateTimeOffset refreshExpires = now + OAuthRules.DefaultRefreshLifetime;

            await store.IssueRefreshAsync(SessionToken.HashOf(refresh), app.ClientId, principal.Id, refreshExpires, fromCode, cancellation)
                .ConfigureAwait(false);

            answer["refresh_token"] = refresh;
            answer["refresh_token_expires_in"] = (long)OAuthRules.DefaultRefreshLifetime.TotalSeconds;
        }

        await Results.Json(answer).ExecuteAsync(context).ConfigureAwait(false);
    }

    private static async Task RevokeAsync(HttpContext context, IOAuthStore store, IIdentityStore identities, CancellationToken cancellation)
    {
        // <b>The same answer whatever was sent</b>, so this endpoint is not a way to learn whether a
        // token exists.
        if (context.Request.HasFormContentType)
        {
            IFormCollection form = await context.Request.ReadFormAsync(cancellation).ConfigureAwait(false);
            string token = form["auth_token"].FirstOrDefault() ?? form["token"].FirstOrDefault() ?? string.Empty;

            if (token.Length > 0)
            {
                byte[] hash = SessionToken.HashOf(token);

                await store.RevokeRefreshAsync(hash, cancellation).ConfigureAwait(false);

                if (await identities.FindSessionAsync(hash, DateTimeOffset.UtcNow, cancellation).ConfigureAwait(false) is { } session
                    && string.Equals(session.Scope, SessionScopes.ArcGis, StringComparison.Ordinal))
                {
                    await identities.RevokeSessionAsync(session.SessionId, cancellation).ConfigureAwait(false);
                }
            }
        }

        await Results.Json(new { success = true }).ExecuteAsync(context).ConfigureAwait(false);
    }

    private static Task TokenErrorAsync(HttpContext context, string error, string description, int status = 400) =>
        context.Items.ContainsKey(StandardErrors)
            ? Results.Json(new { error, error_description = description }, statusCode: status).ExecuteAsync(context)
            : Results.Json(
            new
            {
                error = new
                {
                    code = status,
                    error,
                    error_description = description,
                    message = description,
                    details = Array.Empty<string>(),
                },
            },
            statusCode: status).ExecuteAsync(context);

    // ---------------------------------------------------------------- registered apps

    /// <summary>A registration, as the admin API takes it.</summary>
    /// <param name="ClientId">The client id, or null to have one made.</param>
    /// <param name="Title">What the sign-in page shows.</param>
    /// <param name="RedirectUris">Where codes may be sent.</param>
    internal sealed record AppRequest(string? ClientId, string? Title, string[]? RedirectUris);

    private static async Task ListAppsAsync(HttpContext context, IOAuthStore store, CancellationToken cancellation)
    {
        if (!await Authorize.RequireAsync(context, Privilege.AdminManageSecurity).ConfigureAwait(false))
        {
            return;
        }

        IReadOnlyList<OAuthApp> apps = await store.ListAppsAsync(cancellation).ConfigureAwait(false);

        await Results.Json(new { apps = apps.Select(Wire) }).ExecuteAsync(context).ConfigureAwait(false);
    }

    private static async Task CreateAppAsync(
        HttpContext context, AppRequest request, IOAuthStore store, IAuditLog audit, CancellationToken cancellation)
    {
        if (!await Authorize.RequireAsync(context, Privilege.AdminManageSecurity).ConfigureAwait(false))
        {
            return;
        }

        string title = request.Title?.Trim() ?? string.Empty;

        if (title.Length is 0 or > 200)
        {
            await AdminErrorAsync(context, 400, "'title' is required, and is what a person sees on the sign-in page — at most 200 characters.").ConfigureAwait(false);
            return;
        }

        string[] redirects = request.RedirectUris ?? [];

        if (redirects.Length is 0 or > 20)
        {
            await AdminErrorAsync(context, 400, "'redirectUris' needs between one and twenty addresses: a code is only ever sent to one of them.").ConfigureAwait(false);
            return;
        }

        foreach (string redirect in redirects)
        {
            if (!OAuthRules.IsAcceptableRedirect(redirect, out string? why))
            {
                await AdminErrorAsync(context, 400, why!).ConfigureAwait(false);
                return;
            }
        }

        string clientId = string.IsNullOrWhiteSpace(request.ClientId)
            ? Convert.ToHexString(RandomNumberGenerator.GetBytes(8)).ToLowerInvariant()
            : request.ClientId.Trim();

        if (!System.Text.RegularExpressions.Regex.IsMatch(clientId, "^[A-Za-z0-9._-]{1,128}$"))
        {
            await AdminErrorAsync(context, 400, "'clientId' may use letters, digits, '.', '_' and '-', up to 128 characters.").ConfigureAwait(false);
            return;
        }

        RequestPrincipal current = context.Features.Get<RequestPrincipal>()!;

        if (!await store.CreateAppAsync(clientId, title, redirects, current.Principal.Id, cancellation).ConfigureAwait(false))
        {
            await AdminErrorAsync(context, 409, $"An app is already registered as '{clientId}'.").ConfigureAwait(false);
            return;
        }

        await RecordAsync(context, audit, current.Principal.Id, current.Principal.Name, "oauth.app.create", clientId, succeeded: true, cancellation)
            .ConfigureAwait(false);

        OAuthApp created = (await store.FindAppAsync(clientId, cancellation).ConfigureAwait(false))!;

        await Results.Json(Wire(created), statusCode: StatusCodes.Status201Created).ExecuteAsync(context).ConfigureAwait(false);
    }

    private static async Task DeleteAppAsync(
        HttpContext context, string clientId, IOAuthStore store, IAuditLog audit, CancellationToken cancellation)
    {
        if (!await Authorize.RequireAsync(context, Privilege.AdminManageSecurity).ConfigureAwait(false))
        {
            return;
        }

        if (!await store.DeleteAppAsync(clientId, cancellation).ConfigureAwait(false))
        {
            await AdminErrorAsync(context, 404, $"No app is registered as '{clientId}'.").ConfigureAwait(false);
            return;
        }

        RequestPrincipal current = context.Features.Get<RequestPrincipal>()!;

        await RecordAsync(context, audit, current.Principal.Id, current.Principal.Name, "oauth.app.delete", clientId, succeeded: true, cancellation)
            .ConfigureAwait(false);

        await Results.Json(new
        {
            clientId,
            removed = true,
            note = "Its codes and refresh tokens are gone. Access tokens it already issued last out their own lifetime — thirty minutes unless the app asked for less.",
        }).ExecuteAsync(context).ConfigureAwait(false);
    }

    private static object Wire(OAuthApp app) => new
    {
        clientId = app.ClientId,
        title = app.Title,
        redirectUris = app.RedirectUris,
        builtin = app.Builtin,
        createdAt = app.CreatedAt,
        kind = app.Kind.ToString().ToLowerInvariant(),
        fetchedAt = app.FetchedAt,
    };

    private static Task AdminErrorAsync(HttpContext context, int status, string message) =>
        Results.Json(new { error = new { code = status, message, details = Array.Empty<string>() } }, statusCode: status).ExecuteAsync(context);

    private static Task RecordAsync(
        HttpContext context, IAuditLog audit, Guid principal, string name, string action, string resource, bool succeeded, CancellationToken cancellation) =>
        audit.RecordAsync(
            new AuditEvent(principal, name, CallerAddress.Of(context)?.ToString(), action, resource, "{}", succeeded),
            cancellation);

    // ---------------------------------------------------------------- pages

    /// <summary>
    /// What a refused sign-in adds for a member of another organization who typed their name alone — ADR-204 §5e
    /// item 16 — or nothing.
    /// </summary>
    /// <remarks>
    /// <b>It depends on nothing an account decides.</b> The server holding several organizations is what
    /// <c>/rest/whoami</c> already says to anybody, and the typed name is the caller's own; so the sentence is the same
    /// whether or not that name is an account anywhere, and is no oracle.
    /// </remarks>
    private static string OtherOrganizationSentence(string? typedName) =>
        Graticula.Platform.Tenancy.TenantScope.MultiTenant && !(typedName ?? string.Empty).Contains('\\', StringComparison.Ordinal)
            ? " If your account is in another organization, sign in as organization\\name."
            : string.Empty;

    /// <summary>
    /// How a member of another organization signs in here, under the name field, on a server of several organizations
    /// — ADR-204 §5e item 16 — or nothing.
    /// </summary>
    private const string OtherOrganizationHint =
        "<p class=\"hint\" id=\"signinOther\">From another organization? Sign in as “organization\\name”, "
        + "with your organization's key before the backslash.</p>";

    private static async Task SignInPageAsync(
        HttpContext context, OAuthApp app, Request request, string? message, int status, string? typedName = null,
        string? said = null)
    {
        string formToken = SessionToken.Generate();
        SecretProtector protector = context.RequestServices.GetRequiredService<SecretProtector>();
        string oauthState = WebEncoders.Base64UrlEncode(protector.Protect(JsonSerializer.Serialize(new SealedState(
            request.ClientId, request.ResponseType, request.RedirectUri, request.State, request.Challenge,
            request.ChallengeMethod, formToken, DateTimeOffset.UtcNow.ToUnixTimeSeconds(), request.Resource, request.Scope))));
        IReadOnlyList<IdentityProvider> offered = await context.RequestServices.GetRequiredService<IIdentityProviderStore>()
            .ListAsync(context.RequestAborted).ConfigureAwait(false);

        context.Response.Cookies.Append(FormCookie, formToken, new CookieOptions
        {
            HttpOnly = true,
            Secure = context.Request.IsHttps,
            SameSite = SameSiteMode.Strict,

            // Both sign-in addresses — `/sharing/rest/oauth2/signin` and the Python API's `/sharing/oauth2/signin` (Q-170) —
            // under the portal's path base: at `/studio`, the address Pro must be given (ADR-191), a cookie for `/sharing`
            // was never sent back to `/studio/sharing/oauth2/signin`, and `GIS("https://host/studio", user, password)`
            // was refused *Sign-in could not start* (found 2026-10-31, ADR-204 condition 3).
            Path = context.Request.PathBase.Add(CookiePath),
            MaxAge = TimeSpan.FromMinutes(15),
        });

        static Html Hidden(string name, string? value) =>
            value is null ? Html.Empty : Html.OfReferenced($"<input type=\"hidden\" name=\"{name}\" value=\"{value}\">");

        bool outOfBand = string.Equals(request.RedirectUri, OAuthRules.OutOfBand, StringComparison.Ordinal);
        string where = outOfBand ? "the app on this device" : request.RedirectUri;

        List<IdentityProvider> buttons = [.. offered.Where(p => Graticula.Host.Oidc.OidcEndpoints.IsButton(context, p))];
        List<string> directories = [.. offered.Where(p => p.Settings is { Enabled: true, Kind: "ldap" }).Select(p => p.Settings.Name)];
        bool providers = buttons.Count > 0;
        string server = context.Request.Host.Value ?? "this server";

        // <b>Every address this page sends the browser to is under the path base it was opened at.</b> The form's cookie
        // is kept for `{path base}/sharing`, so a form posted from `/studio` to `/sharing/rest/oauth2/signin` went without
        // it and was refused *This sign-in form has expired* — every browser sign-in at the /studio portal address, which
        // is the one Pro must be given (ADR-191), from 2026-10-31 until Field Maps found it on 2026-11-08.
        string root = context.Request.PathBase.Add(Root).ToString();

        // <b>Design review 2026-09-25.</b> With a provider offered it is the way in drawn first and filled, and the
        // password form is the other way, said as such: the review found the filled button beneath pulling the eye
        // to the form. No autofocus then — it jumped past the provider for a keyboard or a screen reader — unless a
        // failed password brought the person back to the form.
        Html whose = directories.Count == 0
            ? Html.Markup("For accounts made on this server.")
            : Html.OfReferenced(
                $"For {Html.Join(Html.Markup(" and "), directories.Select(Html.Referenced))} accounts and accounts made on this server.");

        bool several = Graticula.Platform.Tenancy.TenantScope.MultiTenant;
        Html invalid = message is null ? Html.Empty : Html.Markup(" aria-invalid=\"true\" aria-describedby=\"signinError\"");

        // ADR-204 §5e item 16: the name field is described by the hint under it too; the password field is not.
        Html nameInvalid = several
            ? Html.Markup((message is null ? string.Empty : " aria-invalid=\"true\"")
              + $" aria-describedby=\"{(message is null ? string.Empty : "signinError ")}signinOther\"")
            : invalid;
        bool focus = !providers || message is not null;

        // A refused sign-in keeps the name and asks for the password again, so that is where typing begins (Pro, 2026-12-31).
        bool retype = message is not null && typedName is { Length: > 0 };

        Html body =
            Html.Markup("<h1>Sign in</h1>")
            + (request.Resource is not null
                ? await McpConsentAsync(context, app, request, server).ConfigureAwait(false)
                : Html.OfReferenced($"<p class=\"who\"><b>{app.Title}</b> wants to sign in to <b>{server}</b> as you.</p>"))
            + (providers ? ProvidersOffered(buttons, request, formToken, root) + Html.Markup("<p class=\"or\"><span>or</span></p>") : Html.Empty)
            + (providers || directories.Count > 0
                ? Html.OfReferenced($"<p class=\"lead\">{(providers ? "Sign in with a name and password" : "Your name and password")}</p><p class=\"where\">{whose}</p>")
                : Html.Empty)
            + Html.OfReferenced($"<form method=\"post\" action=\"{root}/signin\">")
            + (message is null ? Html.Empty
                : Html.OfReferenced($"<p class=\"bad\" id=\"signinError\">{message}")
                  + (providers
                      ? Html.OfReferenced($" {Html.Join(Html.Markup(" or "), buttons.Select(b => Html.Referenced(b.Settings.Name)))} can use the button above instead.")
                      : Html.Empty)
                  + Html.Markup("</p>"))
            + Hidden("form_token", formToken)
            + Hidden("client_id", request.ClientId)
            + Hidden("response_type", request.ResponseType)
            + Hidden("redirect_uri", request.RedirectUri)
            + Hidden("state", request.State)
            + Hidden("code_challenge", request.Challenge)
            + Hidden("code_challenge_method", request.ChallengeMethod)
            + Hidden("resource", request.Resource)
            + Hidden("scope", request.Scope)
            + Html.Markup("<label for=\"username\">User name</label><input id=\"username\" name=\"username\" autocomplete=\"username\" required")
            + (typedName is { Length: > 0 } typed ? Html.OfReferenced($" value=\"{typed}\"") : Html.Empty)
            + nameInvalid
            + (focus && !retype ? Html.Markup(" autofocus") : Html.Empty)
            + Html.Markup(">")
            + (several ? Html.Markup(OtherOrganizationHint) : Html.Empty)
            + Html.OfReferenced($"<label for=\"password\">Password</label><input id=\"password\" name=\"password\" type=\"password\" autocomplete=\"current-password\" required{invalid}{(retype ? Html.Markup(" autofocus") : Html.Empty)}>")
            // ADR-201: the second step, for an account that has one.
            + Html.Markup("<label for=\"code\">Code <span class=\"small\">(only if your account asks for one)</span></label><input id=\"code\" name=\"code\" inputmode=\"numeric\" autocomplete=\"one-time-code\">")
            // UX review 2026-12-10, W1 (INFERRED, ADR-316): the password form's Sign in is the page's one primary action,
            // as on Studio's sign-in page; a provider above it is an outlined secondary button.
            + Html.Markup("<button type=\"submit\">Sign in</button></form>")
            // W4: <code> only for an address; the out-of-band redirect is said in words.
            + (outOfBand
                ? Html.Markup("<p class=\"where small\">You will be returned to the app on this device.</p>")
                : Html.OfReferenced($"<p class=\"where small\">You will be returned to <code>{where}</code>.</p>"))
            + OAuthInfo(new Dictionary<string, object?>
            {
                ["oauth_state"] = oauthState,
                ["appTitle"] = app.Title,
                ["messages"] = said is null ? Array.Empty<string>() : new[] { said },
            });

        await HtmlAsync(
                context, status, $"{(message is null ? string.Empty : "Error: ")}Sign in to {app.Title} – {server}", body,
                FormTarget(request.RedirectUri))
            .ConfigureAwait(false);
    }

    /// <summary>
    /// The providers a person may sign in through instead of a password — ADR-088 condition 2: Field Maps and a web
    /// app send people to this page, and an organisation that configured its own sign-in expects its people to use it.
    /// </summary>
    /// <remarks>
    /// <b>Links, not buttons in a form.</b> A browser applies the page's <c>form-action</c> to every redirect after a
    /// form is posted, and the provider's address is not one this page may name. A link carries the form token, and
    /// <see cref="ExternalAsync"/> accepts it only beside this page's <c>SameSite=Strict</c> cookie, which a link
    /// from anywhere else does not bring.
    /// </remarks>
    private static Html ProvidersOffered(IReadOnlyList<IdentityProvider> buttons, Request request, string formToken, string root)
    {
        string Query(Guid provider) => string.Join("&",
            new (string Key, string? Value)[]
            {
                ("provider", provider.ToString()), ("form_token", formToken), ("client_id", request.ClientId),
                ("response_type", request.ResponseType), ("redirect_uri", request.RedirectUri), ("state", request.State),
                ("code_challenge", request.Challenge), ("code_challenge_method", request.ChallengeMethod),
                ("resource", request.Resource), ("scope", request.Scope),
            }
            .Where(p => p.Value is not null)
            .Select(p => $"{p.Key}={Uri.EscapeDataString(p.Value!)}"));

        return Html.Markup("<ul class=\"providers\">")
            + Html.Concat(buttons.Select(p =>
                Html.OfReferenced($"<li><a href=\"{root}/external?{Query(p.Id)}\">Sign in with {p.Settings.Name}</a></li>")))
            + Html.Markup("</ul>");
    }

    /// <summary>
    /// From this page to a provider's sign-in, carrying the app's request — ADR-088 condition 2.
    /// </summary>
    /// <remarks>
    /// <para>
    /// <b>The code is issued where the sign-in ends, not here and not from a session.</b> The server's session cookie
    /// is <c>SameSite=Strict</c>, and a sign-in that comes back from a provider's site does not carry it on the way
    /// back to this page. So the request rides with the provider sign-in, sealed with the server's key, and
    /// <see cref="CompleteExternalAsync"/> issues the code the password form would have.
    /// </para>
    /// <para>
    /// <b>Bound to this browser twice.</b> The form token proves the link came from this page, and a random value in
    /// <see cref="HandoffCookie"/>, sealed into the request too, proves the sign-in coming back is the one this
    /// browser left for — so a link somebody else prepared cannot have a code issued to an app in a stranger's name.
    /// </para>
    /// </remarks>
    private static async Task ExternalAsync(
        HttpContext context, IOAuthStore store, IIdentityProviderStore providers, SecretProtector protector, CancellationToken cancellation)
    {
        string? posted = context.Request.Query["form_token"].FirstOrDefault();
        string? kept = context.Request.Cookies[FormCookie];

        if (string.IsNullOrEmpty(posted) || string.IsNullOrEmpty(kept)
            || !CryptographicOperations.FixedTimeEquals(Encoding.ASCII.GetBytes(posted), Encoding.ASCII.GetBytes(kept)))
        {
            await ErrorPageAsync(context, 400,
                "This sign-in link has expired, or did not come from this server's sign-in page. Go back to the app and start signing in again.")
                .ConfigureAwait(false);
            return;
        }

        Request request = Read(name => context.Request.Query[name].FirstOrDefault());

        if (await VerifiedAppAsync(context, store, request, cancellation).ConfigureAwait(false) is null)
        {
            return;
        }

        if (!Guid.TryParse(context.Request.Query["provider"].FirstOrDefault(), out Guid id)
            || await providers.FindAsync(id, cancellation).ConfigureAwait(false) is not { } provider
            || !Graticula.Host.Oidc.OidcEndpoints.IsButton(context, provider))
        {
            await ErrorPageAsync(context, 404, "This server offers no sign-in by that name.").ConfigureAwait(false);
            return;
        }

        string nonce = SessionToken.Generate();

        context.Response.Cookies.Append(HandoffCookie, nonce, new CookieOptions
        {
            HttpOnly = true,
            Secure = true,
            SameSite = SameSiteMode.None,
            Path = HandoffPath,
            MaxAge = HandoffLifetime,
        });

        Handoff handoff = new(
            request.ClientId, request.RedirectUri, request.State, request.Challenge, request.ChallengeMethod,
            nonce, DateTimeOffset.UtcNow.ToUnixTimeSeconds(), request.Resource, request.Scope);

        string sealedHandoff = WebEncoders.Base64UrlEncode(protector.Protect(JsonSerializer.Serialize(handoff)));

        context.Response.Headers.CacheControl = "no-store";
        context.Response.Redirect($"{Graticula.Host.Oidc.OidcEndpoints.StartPath(provider)}?oauth={Uri.EscapeDataString(sealedHandoff)}");
    }

    /// <summary>Whether a sealed handoff is one this server made, for a start endpoint to carry it — or null.</summary>
    internal static string? Carried(HttpContext context, SecretProtector protector)
    {
        ArgumentNullException.ThrowIfNull(context);

        string? carried = context.Request.Query["oauth"].FirstOrDefault();
        return carried is { Length: > 0 } && Unseal(carried, protector) is not null ? carried : null;
    }

    private static Handoff? Unseal(string carried, SecretProtector protector)
    {
        try
        {
            return JsonSerializer.Deserialize<Handoff>(
                protector.Unprotect(WebEncoders.Base64UrlDecode(carried), protector.KeyVersion));
        }
        catch (Exception e) when (e is FormatException or CryptographicException or JsonException or ArgumentException)
        {
            return null;
        }
    }

    /// <summary>
    /// Ends a provider sign-in started from this page: the code the password form would have issued, sent to the app
    /// — ADR-088 condition 2. Writes the answer, whatever it is.
    /// </summary>
    internal static async Task CompleteExternalAsync(HttpContext context, string carried, Principal principal, CancellationToken cancellation)
    {
        ArgumentNullException.ThrowIfNull(context);
        ArgumentNullException.ThrowIfNull(principal);

        SecretProtector protector = context.RequestServices.GetRequiredService<SecretProtector>();
        IOAuthStore store = context.RequestServices.GetRequiredService<IOAuthStore>();
        IAuditLog audit = context.RequestServices.GetRequiredService<IAuditLog>();

        Handoff? handoff = Unseal(carried, protector);
        string? nonce = context.Request.Cookies[HandoffCookie];
        context.Response.Cookies.Delete(HandoffCookie, new CookieOptions { Path = HandoffPath, Secure = true, HttpOnly = true, SameSite = SameSiteMode.None });

        if (handoff is null
            || DateTimeOffset.UtcNow.ToUnixTimeSeconds() - handoff.At > HandoffLifetime.TotalSeconds
            || string.IsNullOrEmpty(nonce)
            || !CryptographicOperations.FixedTimeEquals(Encoding.ASCII.GetBytes(nonce), Encoding.ASCII.GetBytes(handoff.Nonce)))
        {
            await ErrorPageAsync(context, 400,
                "This sign-in was not started from this browser in the last ten minutes. Go back to the app and start signing in again.")
                .ConfigureAwait(false);
            return;
        }

        Request request = new(
            handoff.ClientId, "code", handoff.RedirectUri, handoff.State, handoff.Challenge, handoff.ChallengeMethod,
            handoff.Resource, handoff.Scope);

        if (await VerifiedAppAsync(context, store, request, cancellation).ConfigureAwait(false) is not { } app)
        {
            return;
        }

        await IssueAsync(context, store, audit, app, request, principal, cancellation).ConfigureAwait(false);
    }

    /// <summary>
    /// The CSP source the sign-in form's redirect will reach, because browsers apply <c>form-action</c> to
    /// the redirect that follows a form post (ADR-076 §4).
    /// </summary>
    private static string? FormTarget(string redirectUri)
    {
        if (string.Equals(redirectUri, OAuthRules.OutOfBand, StringComparison.Ordinal)
            || !Uri.TryCreate(redirectUri, UriKind.Absolute, out Uri? uri))
        {
            return null;
        }

        return uri.Scheme is "http" or "https"
            ? $"{uri.Scheme}://{uri.Authority}"
            : $"{uri.Scheme}:";
    }

    private static Task ErrorPageAsync(HttpContext context, int status, string message) =>
        HtmlAsync(context, status, "Sign-in could not start", Html.OfReferenced($"<h1>Sign-in could not start</h1><p>{message}</p>"), formTarget: null);

    /// <summary>
    /// Writes a sign-in page: its title is text, escaped here once, and its body is <see cref="Html"/> — ADR-023
    /// condition 3. Every value on these pages is escaped by <see cref="Html.Referenced"/>, the encoder they have always
    /// used, so moving them onto the type changed no byte (crawled before and after, 2026-10-31).
    /// </summary>
    private static async Task HtmlAsync(HttpContext context, int status, string title, Html body, string? formTarget)
    {
        context.Response.StatusCode = status;
        context.Response.ContentType = "text/html; charset=utf-8";
        context.Response.Headers.CacheControl = "no-store";
        context.Response.Headers["Content-Security-Policy"] =
            "default-src 'none'; style-src 'unsafe-inline'; img-src 'self' data:; "
            + $"form-action 'self'{(formTarget is null ? string.Empty : " " + formTarget)}; "
            + "frame-ancestors 'none'; base-uri 'none'";

        // <b>The oAuthInfo element goes first, on a line of its own</b> — found 2026-10-31 by running arcgis 2.4.3
        // against a second organisation (ADR-204 condition 3), which failed at the main one too. The API does not look
        // for the assignment: it takes the first `{` in the page to the last `}` on the same line
        // (`re.search(r"\{.*\}", page, re.MULTILINE)`) and parses that as JSON. With the page on one line that was
        // `:root{…` through the end of the element, and every password sign-in failed with *Could not login*.
        (body, Html? info) = TakeOAuthInfo(body);

        string page =
            "<!doctype html><html lang=\"en\"><head><meta charset=\"utf-8\">"
            + "<meta name=\"viewport\" content=\"width=device-width, initial-scale=1\">"
            + $"<title>{Html.Referenced(title)}</title>"
            + (info is null ? string.Empty : "\n" + info.Value.ToString() + "\n")
            + "<style>"
            // Studio's tokens (console.css --paper, --surface, --ink, --muted, --rule, --control-edge, --accent, --alert,
            // --surface-2) and Studio's dark-mode rule: light unless the reader chose dark in Studio, which this page has no
            // script to read, so it is light, as Studio is for a reader who never chose (UX review 2026-12-10, W1).
            + ":root{--ground:#f4f6f9;--card:#fff;--ink:#101826;--muted:#566275;--line:#e3e8ef;--field:#7e889a;--accent:#1565d8;--bad:#a5342a;--hover:#f1f4f8}"
            + "*{box-sizing:border-box}body{margin:0;background:var(--ground);color:var(--ink);font:16px/1.5 system-ui,-apple-system,'Segoe UI',sans-serif;padding:32px 16px}"
            + "main{max-width:380px;margin:0 auto;background:var(--card);border:1px solid var(--line);border-radius:8px;padding:24px}"
            + ".providers{list-style:none;padding:0;margin:0 0 12px}.providers li{margin:0 0 8px}"
            + ".providers a{display:flex;align-items:center;justify-content:center;box-sizing:border-box;min-height:44px;padding:0 12px;border:1px solid var(--field);border-radius:6px;background:var(--card);color:var(--ink);"
            + "text-decoration:none;text-align:center;font-weight:600}.providers a:hover{background:var(--hover)}"
            + ".providers a:focus-visible{outline:2px solid var(--accent);outline-offset:2px}"
            + ".or{display:flex;align-items:center;gap:10px;color:var(--muted);margin:16px 0}.or::before,.or::after{content:'';flex:1;border-top:1px solid var(--line)}"
            + ".lead{font-weight:600;margin:0 0 2px}.hint{font-size:.85rem;color:var(--muted);margin:4px 0 0}.small{font-size:.85rem;margin:16px 0 0}"
            + "h1{font-size:1.4rem;margin:0 0 12px}p{margin:0 0 12px}.where,.code{color:var(--muted);overflow-wrap:anywhere}"
            + "code{font-size:.9em}.bad{color:var(--bad);font-weight:600}"
            + "label{display:block;font-weight:600;margin:14px 0 4px}input{width:100%;font:inherit;padding:10px 12px;border:1px solid var(--field);border-radius:6px;background:var(--card);color:var(--ink)}"
            + "input:focus-visible,button:focus-visible{outline:2px solid var(--accent);outline-offset:2px}"
            + "button{margin-top:20px;width:100%;font:inherit;font-weight:600;padding:10px;border:0;border-radius:6px;background:var(--accent);color:var(--card);cursor:pointer}button:hover{filter:brightness(.88)}"
            + "</style></head><body><main>"
            + body.ToString()
            + "</main></body></html>";

        await context.Response.WriteAsync(page).ConfigureAwait(false);
    }

    private static string? NullIfEmpty(string? value) => string.IsNullOrEmpty(value) ? null : value;

    /// <summary>
    /// <c>var oAuthInfo = {…};</c> in a script element the browser does not run — Q-170.
    /// </summary>
    /// <remarks>
    /// <b>The shape of a Portal's own sign-in page, which the ArcGIS API for Python reads</b>: it looks through the
    /// page's script elements for that assignment, takes <c>oauth_state</c> from it, and on the page that answers the
    /// sign-in reads <c>messages</c> for a refusal. Typed <c>application/json</c> so it is data rather than code, and
    /// the page's <c>default-src 'none'</c> holds. Serialised with the default encoder, which escapes <c>&lt;</c>, so
    /// nothing in it closes the element.
    /// </remarks>
    /// <remarks>
    /// <b><see cref="Html.Markup"/> because the serializer is the escape here</b>: its default encoder writes
    /// <c>&lt;</c>, <c>&gt;</c>, <c>&amp;</c> and quotes inside strings as <c>\u</c> escapes, so no value can close the
    /// script element, and an HTML escape would corrupt the JSON a client reads.
    /// </remarks>
    private static Html OAuthInfo(Dictionary<string, object?> info) =>
        Html.Markup($"{OAuthInfoOpen}var oAuthInfo = {JsonSerializer.Serialize(info)};</script>");

    private const string OAuthInfoOpen = "<script type=\"application/json\" id=\"oAuthInfo\">";

    /// <summary>Takes the <c>oAuthInfo</c> element out of a page's body, for <c>HtmlAsync</c> to put first.</summary>
    /// <param name="body">The body as the caller built it.</param>
    /// <returns>The body without the element, and the element, or null when there was none.</returns>
    internal static (Html Body, Html? Info) TakeOAuthInfo(Html body)
    {
        string text = body.ToString();
        int start = text.IndexOf(OAuthInfoOpen, StringComparison.Ordinal);
        if (start < 0)
        {
            return (body, null);
        }

        int end = text.IndexOf("</script>", start, StringComparison.Ordinal) + "</script>".Length;
        return (Html.Markup(text.Remove(start, end - start)), Html.Markup(text[start..end]));
    }

    private static SealedState? UnsealState(string carried, SecretProtector protector)
    {
        try
        {
            SealedState? state = JsonSerializer.Deserialize<SealedState>(
                protector.Unprotect(WebEncoders.Base64UrlDecode(carried), protector.KeyVersion));

            // As long as the form cookie lives, and no longer.
            return state is not null && DateTimeOffset.UtcNow.ToUnixTimeSeconds() - state.At <= 15 * 60 ? state : null;
        }
        catch (Exception e) when (e is FormatException or CryptographicException or JsonException or ArgumentException)
        {
            return null;
        }
    }
}
