using System;
using System.Collections.Generic;
using System.Security.Cryptography;
using System.Text;
using System.Threading;
using System.Threading.Tasks;

namespace Graticula.Platform.Identity;

/// <summary>
/// An app registered to sign its users in through OAuth — ADR-076 §5.
/// </summary>
/// <param name="ClientId">What the app sends as <c>client_id</c>.</param>
/// <param name="Title">What the sign-in page shows a person, so they can tell who is asking.</param>
/// <param name="RedirectUris">The only addresses a code is ever sent to.</param>
/// <param name="Builtin">Whether it shipped registered (Field Maps) rather than being added here.</param>
/// <param name="CreatedAt">When it was registered.</param>
/// <param name="Kind">Who registered it — an administrator, the client itself, or a metadata document the client hosts (ADR-342).</param>
/// <param name="FetchedAt">When a <see cref="OAuthClientKind.Metadata"/> client's document was last read, or null.</param>
public sealed record OAuthApp(
    string ClientId,
    string Title,
    IReadOnlyList<string> RedirectUris,
    bool Builtin,
    DateTimeOffset CreatedAt,
    OAuthClientKind Kind = OAuthClientKind.Registered,
    DateTimeOffset? FetchedAt = null);

/// <summary>Who made a client's registration — ADR-342 §5.3.</summary>
public enum OAuthClientKind
{
    /// <summary>An administrator typed it in (or it shipped): ADR-076's registered apps.</summary>
    Registered,

    /// <summary>The client registered itself, RFC 7591 — only while an administrator allows it.</summary>
    Dynamic,

    /// <summary>The client is a URL whose document this server read, Client ID Metadata Documents — only while an administrator allows it.</summary>
    Metadata,
}

/// <summary>A code as it was issued, returned when it is redeemed.</summary>
/// <param name="ClientId">The app it was issued to.</param>
/// <param name="Principal">Whose it is — null when the account is gone or disabled since.</param>
/// <param name="RedirectUri">The redirect it was issued for, which the exchange must repeat.</param>
/// <param name="Challenge">The PKCE challenge, or null.</param>
/// <param name="ChallengeMethod">`S256` or `plain`, or null.</param>
/// <param name="Resource">The RFC 8707 resource the code was asked for — the MCP endpoint — or null for an ArcGIS sign-in (ADR-342).</param>
public sealed record OAuthCode(
    string ClientId, Principal? Principal, string RedirectUri, string? Challenge, string? ChallengeMethod, string? Resource = null);

/// <summary>What happened to a code presented for exchange.</summary>
public enum CodeRedemption
{
    /// <summary>Redeemed now, for the first and only time.</summary>
    Redeemed,

    /// <summary>No such code, or it expired.</summary>
    Unknown,

    /// <summary>Redeemed before — the refresh token that first use issued has been revoked.</summary>
    Replayed,
}

/// <summary>The rules of ADR-076 that need no database.</summary>
public static class OAuthRules
{
    /// <summary>How long a code lives: five minutes, one use.</summary>
    public static readonly TimeSpan CodeLifetime = TimeSpan.FromMinutes(5);

    /// <summary>An access token's lifetime when the request names none — Esri's documented default for this grant.</summary>
    public static readonly TimeSpan DefaultAccessLifetime = TimeSpan.FromMinutes(30);

    /// <summary>A refresh token's lifetime — two weeks, Esri's documented default; the authorize request's `expiration` is not read (ADR-076 §3.4).</summary>
    public static readonly TimeSpan DefaultRefreshLifetime = TimeSpan.FromDays(14);

    /// <summary>The out-of-band redirect the native SDKs use.</summary>
    public const string OutOfBand = "urn:ietf:wg:oauth:2.0:oob";

    /// <summary>
    /// Whether a redirect URI may be registered, and why not.
    /// </summary>
    /// <remarks>
    /// <b>HTTPS anywhere, plain HTTP only to this machine, any custom scheme, or out-of-band.</b> A
    /// code sent over plain HTTP to another host is readable on the way, and with PKCE optional (as
    /// Esri documents it) the code alone is enough. A custom scheme is how a phone app receives it;
    /// <c>javascript:</c>, <c>data:</c> and <c>file:</c> are refused because a browser would run or
    /// open them rather than hand them to an app.
    /// </remarks>
    /// <param name="uri">The candidate.</param>
    /// <param name="error">Why not, when it may not.</param>
    /// <returns>Whether it may be registered.</returns>
    public static bool IsAcceptableRedirect(string? uri, out string? error)
    {
        error = null;

        if (string.IsNullOrWhiteSpace(uri) || uri != uri.Trim())
        {
            error = "A redirect URI is required and may not start or end with spaces.";
            return false;
        }

        if (string.Equals(uri, OutOfBand, StringComparison.Ordinal))
        {
            return true;
        }

        // <b>A scheme is required before the parser is asked</b>, because .NET on Linux reads
        // `/relative/path` as `file:///relative/path` — an absolute URI there and not on Windows —
        // so the same input was refused for two different reasons on the two machines. Found by CI.
        if (uri.IndexOf(':', StringComparison.Ordinal) <= 0
            || !Uri.TryCreate(uri, UriKind.Absolute, out Uri? parsed))
        {
            error = $"'{uri}' is not an absolute URI.";
            return false;
        }

        if (parsed.Fragment.Length > 0)
        {
            error = $"'{uri}' has a fragment; a code is delivered in the query and a fragment would be dropped.";
            return false;
        }

        switch (parsed.Scheme)
        {
            case "https":
                return true;

            case "http" when parsed.IsLoopback:
                return true;

            case "http":
                error = $"'{uri}' is plain HTTP to another machine, where the code can be read on the way. Use https.";
                return false;

            case "javascript" or "data" or "file" or "vbscript" or "about" or "blob":
                error = $"'{parsed.Scheme}:' is run or opened by a browser rather than handed to an app.";
                return false;

            default:
                return true;
        }
    }

    /// <summary>
    /// Whether a client that registered itself, or that a metadata document names, may receive a code at this address —
    /// ADR-342 §5.4. <b>Narrower than <see cref="IsAcceptableRedirect"/></b>: HTTPS, or plain HTTP to this machine
    /// (RFC 8252 §7.3), and nothing else — no custom scheme and no out-of-band, because nobody vetted the client.
    /// </summary>
    /// <remarks>
    /// MCP authorization 2025-11-25, <i>Communication Security</i>: "All redirect URIs MUST be either <c>localhost</c> or use
    /// HTTPS." No user name or password in the address, and no fragment (a code travels in the query).
    /// </remarks>
    /// <param name="uri">The candidate.</param>
    /// <param name="error">Why not, when it may not.</param>
    /// <returns>Whether a self-registered client may name it.</returns>
    public static bool IsAcceptableSelfRegisteredRedirect(string? uri, out string? error)
    {
        error = null;

        if (string.IsNullOrWhiteSpace(uri) || uri != uri.Trim() || uri.Length > 2048
            || !uri.StartsWith("http", StringComparison.OrdinalIgnoreCase)
            || !Uri.TryCreate(uri, UriKind.Absolute, out Uri? parsed))
        {
            error = "A redirect URI must be an absolute https:// address, or http:// to this machine (127.0.0.1, [::1] or localhost).";
            return false;
        }

        if (parsed.Fragment.Length > 0 || parsed.UserInfo.Length > 0 || uri.Contains('\\', StringComparison.Ordinal))
        {
            error = "A redirect URI may carry no fragment, no user name and no backslash.";
            return false;
        }

        if (parsed.Scheme == Uri.UriSchemeHttps || (parsed.Scheme == Uri.UriSchemeHttp && IsLoopbackHost(parsed.Host)))
        {
            return true;
        }

        error = "A redirect URI must be https://, or http:// to this machine (127.0.0.1, [::1] or localhost).";
        return false;
    }

    /// <summary>Whether a host names this machine — an IP literal in 127.0.0.0/8 or <c>::1</c>, or <c>localhost</c>.</summary>
    /// <param name="host">A URI's host.</param>
    /// <returns>Whether it is loopback.</returns>
    public static bool IsLoopbackHost(string host) =>
        string.Equals(host, "localhost", StringComparison.OrdinalIgnoreCase)
        || (System.Net.IPAddress.TryParse(host.Trim('[', ']'), out System.Net.IPAddress? ip) && System.Net.IPAddress.IsLoopback(ip));

    /// <summary>
    /// Whether a requested redirect is one of the client's own, exactly — and, for a loopback address, whatever the port,
    /// as RFC 8252 §7.3 has it — ADR-342 §5.4.
    /// </summary>
    /// <remarks>
    /// <b>Exact</b>: scheme, host, path and query all equal, byte for byte after the scheme and host are lower-cased. The
    /// loopback exception is the one RFC 8252 makes for a native app, whose port is chosen when it starts and cannot be
    /// registered; the host still has to be the registered one (<c>localhost</c> does not match <c>127.0.0.1</c>), and
    /// only a registered <c>http</c> loopback address gets it. The older tolerance for a trailing slash and an added query,
    /// which ADR-076's apps have, is <i>not</i> applied here.
    /// </remarks>
    /// <param name="registered">An address the client registered.</param>
    /// <param name="requested">The <c>redirect_uri</c> of the request.</param>
    /// <returns>Whether the code may be sent there.</returns>
    public static bool RedirectMatchesExactly(string registered, string requested)
    {
        if (string.Equals(registered, requested, StringComparison.Ordinal))
        {
            return true;
        }

        if (!Uri.TryCreate(registered, UriKind.Absolute, out Uri? have) || !Uri.TryCreate(requested, UriKind.Absolute, out Uri? want)
            || have.Scheme != Uri.UriSchemeHttp || want.Scheme != Uri.UriSchemeHttp
            || !IsLoopbackHost(have.Host) || !IsLoopbackHost(want.Host)
            || requested.Contains('#', StringComparison.Ordinal) || requested.Contains('\\', StringComparison.Ordinal))
        {
            return false;
        }

        return string.Equals(have.Host, want.Host, StringComparison.OrdinalIgnoreCase)
            && string.Equals(have.PathAndQuery, want.PathAndQuery, StringComparison.Ordinal);
    }

    /// <summary>
    /// Whether a verifier answers a challenge — RFC 7636 §4.6.
    /// </summary>
    /// <remarks>
    /// <b>Constant time, and a challenge that was sent makes the verifier required.</b> An exchange
    /// without one is refused rather than treated as a client that did not use PKCE, because the
    /// code was issued under a promise that only the holder of the verifier could redeem it.
    /// </remarks>
    /// <param name="challenge">The challenge sent to authorize, or null.</param>
    /// <param name="method">`S256`, `plain`, or null for `plain`.</param>
    /// <param name="verifier">The verifier sent to the token endpoint, or null.</param>
    /// <returns>Whether the exchange may proceed.</returns>
    public static bool Verifies(string? challenge, string? method, string? verifier)
    {
        if (challenge is null)
        {
            return true;
        }

        if (string.IsNullOrEmpty(verifier) || verifier.Length is < 43 or > 128)
        {
            return false;
        }

        string expected = string.Equals(method, "S256", StringComparison.Ordinal)
            ? Base64Url(SHA256.HashData(Encoding.ASCII.GetBytes(verifier)))
            : verifier;

        return CryptographicOperations.FixedTimeEquals(
            Encoding.ASCII.GetBytes(expected), Encoding.ASCII.GetBytes(challenge));
    }

    /// <summary>Whether a challenge method is one this server reads.</summary>
    /// <param name="method">The method, or null for the default.</param>
    /// <returns>Whether it is <c>S256</c>, <c>plain</c> or absent.</returns>
    public static bool IsKnownMethod(string? method) => method is null or "S256" or "plain";

    private static string Base64Url(byte[] bytes) =>
        Convert.ToBase64String(bytes).TrimEnd('=').Replace('+', '-').Replace('/', '_');
}

/// <summary>
/// Where registered apps, codes and refresh tokens are kept — ADR-076.
/// </summary>
/// <remarks>
/// <b>Hashes, never the values.</b> A code and a refresh token are bearer secrets; the store holds
/// their SHA-256, as it does a session's token, so a copy of the catalogue signs nobody in.
/// </remarks>
public interface IOAuthStore
{
    /// <summary>Every registered app.</summary>
    Task<IReadOnlyList<OAuthApp>> ListAppsAsync(CancellationToken cancellationToken);

    /// <summary>One app, or null.</summary>
    Task<OAuthApp?> FindAppAsync(string clientId, CancellationToken cancellationToken);

    /// <summary>Registers an app; false when the client id is taken.</summary>
    Task<bool> CreateAppAsync(
        string clientId, string title, IReadOnlyList<string> redirectUris, Guid createdBy, CancellationToken cancellationToken);

    /// <summary>
    /// Records a client that registered itself or was read from its metadata document — ADR-342 §5.3. A
    /// <see cref="OAuthClientKind.Metadata"/> client already held is refreshed; a <see cref="OAuthClientKind.Dynamic"/> one is new.
    /// Clients of that kind that nobody is signed in through and that are older than an hour are removed first.
    /// </summary>
    /// <param name="clientId">The client's id.</param>
    /// <param name="title">The name the sign-in page shows.</param>
    /// <param name="redirectUris">Where a code may be sent.</param>
    /// <param name="kind">How the client came to be.</param>
    /// <param name="limit">Most clients of the kind held at once.</param>
    /// <param name="cancellationToken">Cancellation.</param>
    /// <param name="address">Who asked, kept to hold one address to <paramref name="perAddressLimit"/> live clients.</param>
    /// <param name="perAddressLimit">Most clients of the kind one address may have at once; 0 for no such limit.</param>
    /// <returns>False when a limit is reached already, or the id is another kind's.</returns>
    Task<bool> RegisterClientAsync(
        string clientId,
        string title,
        IReadOnlyList<string> redirectUris,
        OAuthClientKind kind,
        int limit,
        CancellationToken cancellationToken,
        string? address = null,
        int perAddressLimit = 0);

    /// <summary>Removes an app, its codes and its refresh tokens; false when there was none.</summary>
    Task<bool> DeleteAppAsync(string clientId, CancellationToken cancellationToken);

    /// <summary>Stores a code's hash.</summary>
    Task IssueCodeAsync(
        byte[] codeHash,
        string clientId,
        Guid principalId,
        string redirectUri,
        string? challenge,
        string? challengeMethod,
        DateTimeOffset expiresAt,
        CancellationToken cancellationToken,
        string? resource = null);

    /// <summary>
    /// Marks a code used and returns what it was issued for — once. A second call revokes the
    /// refresh tokens the first issued and answers <see cref="CodeRedemption.Replayed"/>.
    /// </summary>
    Task<(CodeRedemption Outcome, OAuthCode? Code)> RedeemCodeAsync(
        byte[] codeHash, DateTimeOffset now, CancellationToken cancellationToken);

    /// <summary>Stores a refresh token's hash, remembering the code it came from, if any.</summary>
    Task IssueRefreshAsync(
        byte[] tokenHash,
        string clientId,
        Guid principalId,
        DateTimeOffset expiresAt,
        byte[]? fromCodeHash,
        CancellationToken cancellationToken,
        string? resource = null);

    /// <summary>
    /// The live refresh token's app and principal, or null when it is unknown, expired, revoked, or
    /// its account is gone or disabled. <c>Resource</c> is the audience it was issued for, or null.
    /// </summary>
    Task<(string ClientId, Principal Principal, DateTimeOffset ExpiresAt, string? Resource)?> FindRefreshAsync(
        byte[] tokenHash, DateTimeOffset now, CancellationToken cancellationToken);

    /// <summary>
    /// Reuse detection — OAuth 2.1 §4.3.1: a refresh token of an MCP sign-in that was rotated more than <paramref name="grace"/>
    /// ago is presented again, so everything the same sign-in (<c>from_code_hash</c>) still holds is revoked.
    /// </summary>
    /// <param name="tokenHash">The hash of the refresh token presented.</param>
    /// <param name="now">The time.</param>
    /// <param name="grace">How recent a rotation is taken for a retry.</param>
    /// <param name="cancellationToken">Cancellation.</param>
    /// <returns>True when it was such a token and a live refresh or access token was revoked.</returns>
    /// <remarks>The sign-in's access tokens — sessions tied to it by <see cref="TieSessionToRefreshAsync"/> — are revoked with its
    /// refresh tokens (D-645).</remarks>
    Task<bool> RevokeRefreshFamilyOnReuseAsync(byte[] tokenHash, DateTimeOffset now, TimeSpan grace, CancellationToken cancellationToken);

    /// <summary>
    /// Ties an access token to the sign-in of the refresh token issued with it — the code that refresh token's chain began with —
    /// so that a replayed code or refresh token of that sign-in revokes the access token too (D-645). Nothing is tied when the
    /// refresh token did not come from a code.
    /// </summary>
    Task TieSessionToRefreshAsync(Guid sessionId, byte[] refreshHash, CancellationToken cancellationToken);

    /// <summary>Revokes a refresh token. Idempotent.</summary>
    Task RevokeRefreshAsync(byte[] tokenHash, CancellationToken cancellationToken);

    /// <summary>
    /// Replaces a live refresh token by a new one, in one statement — ADR-342, MCP authorization §Token Theft: a public client's
    /// refresh token is rotated. The new one keeps the app, the principal, the audience and the code the old one came from, so a
    /// code replayed later still revokes whatever the sign-in has become.
    /// </summary>
    /// <returns>False when the old one was not live — unknown, expired, revoked, or taken by a request that arrived first.</returns>
    Task<bool> RotateRefreshAsync(
        byte[] oldHash, byte[] newHash, DateTimeOffset newExpiresAt, DateTimeOffset now, CancellationToken cancellationToken);
}
