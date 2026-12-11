using System;
using System.Collections.Generic;
using System.Linq;
using System.Net;
using System.Security.Cryptography;
using System.Threading;
using System.Threading.Tasks;

namespace Graticula.Platform.Identity;

/// <summary>Why a login did not succeed.</summary>
public enum LoginFailure
{
    /// <summary>It did succeed.</summary>
    None,

    /// <summary>Wrong name, wrong password, or a disabled account.</summary>
    /// <remarks>
    /// One value for all three, deliberately. Distinguishing them tells an
    /// attacker which names exist, and account enumeration is the step before
    /// every credential-stuffing run.
    /// </remarks>
    InvalidCredentials,

    /// <summary>Too many recent failures against this account.</summary>
    /// <remarks>
    /// Reachable only with a <em>wrong</em> password — see
    /// <see cref="LoginThrottle"/>.
    /// </remarks>
    AccountThrottled,

    /// <summary>Too many recent failures from this address.</summary>
    AddressThrottled,

    /// <summary>
    /// The password was right and the account asks for a second step, which was not given — ADR-201. Said only after the
    /// password is proven, so it tells nobody without it that the account exists.
    /// </summary>
    SecondFactorRequired,

    /// <summary>The password was right and the second step was wrong, spent, or not this account's — ADR-201.</summary>
    SecondFactorInvalid,

    /// <summary>
    /// The password was right, the organisation requires a second factor of this member and they have none — ADR-201
    /// condition 2. The result carries the secret to set one up with; the same request with a code from it signs in.
    /// </summary>
    SecondFactorSetupRequired,
}

/// <summary>A second factor being set up at sign-in: the secret, as text to type and as an <c>otpauth://</c> address.</summary>
/// <param name="Secret">The secret, base32.</param>
/// <param name="Address">The <c>otpauth://</c> address an authenticator app reads from a QR code.</param>
public sealed record SecondFactorSetup(string Secret, string Address);

/// <summary>The second step's outcome — ADR-201.</summary>
/// <param name="Failure">Why it failed, or <see cref="LoginFailure.None"/>.</param>
/// <param name="Setup">The secret to set one up with, when the organisation requires one and there is none yet.</param>
/// <param name="RecoveryCodes">The recovery codes, once, when this sign-in completed setting one up.</param>
public sealed record SecondStep(
    LoginFailure Failure, SecondFactorSetup? Setup = null, IReadOnlyList<string>? RecoveryCodes = null);

/// <summary>The outcome of a login attempt.</summary>
/// <param name="Failure">Why it failed, or <see cref="LoginFailure.None"/>.</param>
/// <param name="Token">The session token, on success. Returned once and never retrievable again.</param>
/// <param name="Session">The session, on success.</param>
/// <param name="Setup">The secret to set a second factor up with — <see cref="LoginFailure.SecondFactorSetupRequired"/>.</param>
/// <param name="RecoveryCodes">The recovery codes, once, when this sign-in set a second factor up.</param>
public readonly record struct LoginResult(
    LoginFailure Failure, string? Token, AuthenticatedSession? Session,
    SecondFactorSetup? Setup = null, IReadOnlyList<string>? RecoveryCodes = null)
{
    /// <summary>Whether it worked.</summary>
    public bool Succeeded => Failure == LoginFailure.None;
}

/// <summary>
/// Authenticates a local password and issues a session.
/// </summary>
/// <remarks>
/// Tier 1, and free of any database or HTTP type, so the sequence below can be
/// tested exhaustively against an in-memory store. That was the point of
/// splitting <see cref="IIdentityStore"/> out: the ordering in
/// <see cref="AuthenticateAsync"/> is a security property, and a security
/// property that needs a container to test is one that gets tested once.
/// </remarks>
public sealed class LoginService
{
    private readonly IIdentityStore _store;
    private readonly IPasswordHasher _hasher;
    private readonly LoginThrottle _throttle;
    private readonly TimeSpan _sessionLifetime;
    private readonly TimeProvider _time;

    /// <summary>A hash of a password nobody knows, to verify against when the name is unknown.</summary>
    /// <remarks>
    /// <para>
    /// <b>Built once, here, at the parameters this process hashes with.</b>
    /// [D-13](../../../docs/architecture-debt.md) said closing the timing gap properly needed a
    /// fixed decoy of the same parameters as the real ones, and called that impossible because
    /// the parameters are stored per credential and are not known before the account is found.
    /// The premise is true and the conclusion does not follow: a credential is rehashed at the
    /// current cost on the way through every successful login, so *the current parameters* are
    /// what an account in use has. A decoy built from the same hasher matches it.
    /// </para>
    /// <para>
    /// <b>Perfect equality was never the target, because real accounts do not have it.</b> An
    /// account that has not logged in since the cost was raised verifies at the old cost, and
    /// that difference exists between two real accounts. What has to be true is that an unknown
    /// name is indistinguishable from a known one at the current parameters, and that is what a
    /// fixed decoy gives.
    /// </para>
    /// <para>
    /// <b>Eager rather than lazy, and it costs one hash at construction.</b> Lazily building it
    /// would put a lock on the unknown-name path, and lock contention is itself a timing signal
    /// — the one this field exists to remove. This service is a singleton; the cost is paid once
    /// per process, before it serves anything.
    /// </para>
    /// </remarks>
    private readonly PasswordHash _decoy;

    /// <summary>The directories a name with no password here is tried against — ADR-089 — or null.</summary>
    private readonly IDirectorySignIn? _directory;

    /// <summary>The second step at sign-in — ADR-201; null where the store has none.</summary>
    private readonly SecondFactors? _secondFactors;

    /// <summary>Whom the organisation requires a second factor of — ADR-201 condition 2; null for nobody.</summary>
    private readonly SecondFactorPolicy? _secondFactorPolicy;

    /// <summary>Creates the service.</summary>
    /// <param name="store">Where identity lives.</param>
    /// <param name="hasher">The password hasher.</param>
    /// <param name="throttle">The rate limit policy.</param>
    /// <param name="sessionLifetime">How long an issued session lasts.</param>
    /// <param name="time">The clock. Injected so expiry is testable without waiting.</param>
    /// <param name="directory">The directories to ask for a name with no password here — ADR-089 — or null.</param>
    /// <param name="secondFactors">The second step at sign-in — ADR-201. Optional: without it nobody is asked for one.</param>
    /// <param name="secondFactorPolicy">Whom the organisation requires one of — ADR-201 condition 2. Optional: nobody.</param>
    public LoginService(
        IIdentityStore store,
        IPasswordHasher hasher,
        LoginThrottle throttle,
        TimeSpan sessionLifetime,
        TimeProvider time,
        IDirectorySignIn? directory = null,
        SecondFactors? secondFactors = null,
        SecondFactorPolicy? secondFactorPolicy = null)
    {
        ArgumentNullException.ThrowIfNull(store);
        ArgumentNullException.ThrowIfNull(hasher);
        ArgumentNullException.ThrowIfNull(throttle);
        ArgumentNullException.ThrowIfNull(time);
        ArgumentOutOfRangeException.ThrowIfLessThanOrEqual(sessionLifetime, TimeSpan.Zero);

        _store = store;
        _hasher = hasher;
        _throttle = throttle;
        _sessionLifetime = sessionLifetime;
        _time = time;
        _directory = directory;
        _secondFactors = secondFactors;
        _secondFactorPolicy = secondFactorPolicy;

        // <b>A password nobody has and nobody can guess</b>, so the decoy can never accidentally
        // be the one somebody typed. Thirty-two random bytes; what matters is only that the
        // hash exists and was made by this hasher.
        _decoy = hasher.Hash(Convert.ToHexString(RandomNumberGenerator.GetBytes(32)));
    }

    /// <summary>
    /// Verifies a password and issues a session token.
    /// </summary>
    /// <param name="name">The principal name offered.</param>
    /// <param name="password">The password offered.</param>
    /// <param name="address">The source address, or null if it cannot be determined.</param>
    /// <param name="cancellationToken">Cancellation.</param>
    /// <param name="lifetime">
    /// How long the caller asks the session to last — ArcGIS's <c>expiration</c>. Granted up to the
    /// deployment's own lifetime and no further, and never under a minute; null is the deployment's.
    /// </param>
    /// <param name="scope">
    /// <param name="code">The second step — a code from the app or a recovery code — for an account that has one (ADR-201).</param>
    /// <param name="issuer">How an authenticator app names this server, when a second factor is set up at sign-in.</param>
    /// What the session may be used for — <see cref="SessionScopes"/> — or null for every surface.
    /// </param>
    /// <param name="boundTo">
    /// What the token is bound to — ArcGIS's <c>client</c>, read by <see cref="TokenBinding.TryRead"/> —
    /// or null for a token usable from anywhere.
    /// </param>
    /// <remarks>
    /// <para>
    /// <b>The order of the four steps is the security design</b>, not an
    /// implementation detail, and each one is placed where it is for a stated
    /// reason:
    /// </para>
    /// <list type="number">
    /// <item><description>
    /// The <b>address</b> limit is checked first, before any expensive work, so
    /// the endpoint cannot be used to burn CPU on Argon2id.
    /// </description></item>
    /// <item><description>
    /// The password is <b>always verified</b> when the address limit permits,
    /// regardless of how many failures the account has. This is what stops the
    /// account limit becoming a lockout weapon.
    /// </description></item>
    /// <item><description>
    /// The <b>account</b> limit is consulted only after verification has already
    /// failed, so it slows guessing and never blocks someone who knows the
    /// password.
    /// </description></item>
    /// <item><description>
    /// A hash is computed even when the name does not exist, so the response
    /// time does not reveal which names are real.
    /// </description></item>
    /// </list>
    /// </remarks>
    public async Task<LoginResult> AuthenticateAsync(
        string name,
        string password,
        IPAddress? address,
        CancellationToken cancellationToken,
        TimeSpan? lifetime = null,
        string? boundTo = null,
        string? scope = null,
        string? code = null,
        string? issuer = null)
    {
        (LoginFailure failure, Principal? principal) =
            await VerifyAsync(name, password, address, cancellationToken).ConfigureAwait(false);

        if (failure != LoginFailure.None)
        {
            return new LoginResult(failure, null, null);
        }

        // ADR-201: the second step, after the password and before anything is issued.
        SecondStep second = await SecondStepAsync(principal!, name, code, address, cancellationToken, issuer).ConfigureAwait(false);

        if (second.Failure != LoginFailure.None)
        {
            return new LoginResult(second.Failure, null, null, second.Setup);
        }

        (string token, AuthenticatedSession session) = await IssueAsync(
            principal!, address, cancellationToken, lifetime, boundTo, scope).ConfigureAwait(false);

        return new LoginResult(LoginFailure.None, token, session, RecoveryCodes: second.RecoveryCodes);
    }

    /// <summary>
    /// The second step for a principal whose password was just proven — ADR-201: none when it has no second factor and
    /// the organisation requires none of it; <see cref="LoginFailure.SecondFactorRequired"/> when it has one and no code
    /// was given; <see cref="LoginFailure.SecondFactorSetupRequired"/>, with the secret, when the organisation requires one
    /// it has not set up — and a code from that secret sets it up and signs in. A wrong code is recorded as a failed
    /// attempt either way, so the account and address limits that slow password guessing slow code guessing too.
    /// </summary>
    /// <param name="principal">Who proved the password.</param>
    /// <param name="name">The name signed in with, under which attempts are counted.</param>
    /// <param name="code">The code, or null.</param>
    /// <param name="address">Where from.</param>
    /// <param name="cancellationToken">Cancellation.</param>
    /// <param name="issuer">How an authenticator app names this server, when one is set up here.</param>
    /// <returns>The outcome.</returns>
    public async Task<SecondStep> SecondStepAsync(
        Principal principal, string name, string? code, IPAddress? address, CancellationToken cancellationToken,
        string? issuer = null)
    {
        ArgumentNullException.ThrowIfNull(principal);

        if (_secondFactors is null)
        {
            return new SecondStep(LoginFailure.None);
        }

        bool has = await _secondFactors.RequiredAsync(principal.Id, cancellationToken).ConfigureAwait(false);

        if (!has && !await MustSetUpAsync(principal, name, cancellationToken).ConfigureAwait(false))
        {
            return new SecondStep(LoginFailure.None);
        }

        SecondFactorSetup? setup = null;

        if (!has
            && await _secondFactors.PendingOrBeginAsync(principal, issuer ?? "Graticula", cancellationToken).ConfigureAwait(false)
                is { } pending)
        {
            setup = new SecondFactorSetup(pending.Secret, pending.Address);
        }

        if (string.IsNullOrWhiteSpace(code))
        {
            return has
                ? new SecondStep(LoginFailure.SecondFactorRequired)
                : new SecondStep(LoginFailure.SecondFactorSetupRequired, setup);
        }

        DateTimeOffset now = _time.GetUtcNow();
        FailureCounts counts = await _store
            .CountRecentFailuresAsync(name, address, now - _throttle.Window, cancellationToken)
            .ConfigureAwait(false);

        if (_throttle.RefuseBeforeVerifying(counts))
        {
            return new SecondStep(LoginFailure.AddressThrottled, setup);
        }

        if (has)
        {
            if (await _secondFactors.VerifyAsync(principal.Id, code, cancellationToken).ConfigureAwait(false))
            {
                return new SecondStep(LoginFailure.None);
            }
        }
        else if (await _secondFactors.ConfirmAsync(principal.Id, code, cancellationToken).ConfigureAwait(false) is { } recovery)
        {
            return new SecondStep(LoginFailure.None, RecoveryCodes: recovery);
        }

        await _store.RecordAttemptAsync(name, address, succeeded: false, cancellationToken).ConfigureAwait(false);

        return _throttle.ThrottleAfterFailure(counts)
            ? new SecondStep(LoginFailure.AccountThrottled)
            : new SecondStep(LoginFailure.SecondFactorInvalid, setup);
    }

    /// <summary>
    /// Whether the organisation requires a second factor of this member — ADR-201 condition 2: a member with a password
    /// here, when the requirement covers everyone, or covers administrators and they hold the role.
    /// </summary>
    private async Task<bool> MustSetUpAsync(Principal principal, string name, CancellationToken cancellationToken)
    {
        if (_secondFactorPolicy is null || principal.Kind != PrincipalKind.User)
        {
            return false;
        }

        SecondFactorRequirement requirement = await _secondFactorPolicy.ReadAsync(cancellationToken).ConfigureAwait(false);

        if (requirement == SecondFactorRequirement.Off
            || await _store.FindForLoginAsync(name, cancellationToken).ConfigureAwait(false) is not { Credential: not null })
        {
            return false;
        }

        return SecondFactorPolicy.Covers(requirement,
            requirement == SecondFactorRequirement.Administrators
            && (await _store.RolesOfAsync(principal.Id, cancellationToken).ConfigureAwait(false))
                .Contains(Roles.Administrator, StringComparer.Ordinal));
    }

    /// <summary>
    /// Verifies a password without issuing anything — ADR-076's sign-in page.
    /// </summary>
    /// <remarks>
    /// <b>The four steps of <see cref="AuthenticateAsync"/>, all of them, and the attempt recorded
    /// either way.</b> Split out because an OAuth sign-in proves the password now and issues its
    /// access token later, at the code exchange; issuing a session here would leave one behind for
    /// every sign-in, usable by nobody and revoked by nothing. The throttle, the timing equalisation
    /// and the audit trail are this method's, so the new door cannot drift from the old one.
    /// </remarks>
    /// <param name="name">The principal name offered.</param>
    /// <param name="password">The password offered.</param>
    /// <param name="address">The source address, or null.</param>
    /// <param name="cancellationToken">Cancellation.</param>
    /// <returns>The failure, or <see cref="LoginFailure.None"/> and the principal.</returns>
    public async Task<(LoginFailure Failure, Principal? Principal)> VerifyAsync(
        string name,
        string password,
        IPAddress? address,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(name);
        ArgumentNullException.ThrowIfNull(password);

        if (password.Length == 0)
        {
            // No credential can ever have been created from an empty password,
            // so this can never succeed. Handled before the hasher because
            // hashing one is refused, and a request must not become a 500 by
            // taking a path the endpoint happens to guard today.
            await _store.RecordAttemptAsync(name, address, succeeded: false, cancellationToken)
                .ConfigureAwait(false);

            return (LoginFailure.InvalidCredentials, null);
        }

        DateTimeOffset now = _time.GetUtcNow();
        FailureCounts counts = await _store
            .CountRecentFailuresAsync(name, address, now - _throttle.Window, cancellationToken)
            .ConfigureAwait(false);

        if (_throttle.RefuseBeforeVerifying(counts))
        {
            // Not recorded as an attempt. Recording it would let a blocked
            // address extend its own block indefinitely, and worse, would let it
            // keep inflating the count for any account name it names.
            return (LoginFailure.AddressThrottled, null);
        }

        (Principal Principal, PasswordHash? Credential)? found = await _store
            .FindForLoginAsync(name, cancellationToken)
            .ConfigureAwait(false);

        // <b>Verified before disabled is consulted, and the order is the point.</b> Written the
        // other way round, a disabled account skipped the verification entirely and answered in
        // a fraction of the time an enabled one took — while `LoginFailure.InvalidCredentials`
        // exists precisely so that *wrong name*, *wrong password* and *disabled* are one answer.
        // The enum said so and the timing did not. [D-13](../../../docs/architecture-debt.md).
        bool matches = found is { Credential: { } credential }
            && _hasher.Verify(password, credential);

        bool verified = matches && !found!.Value.Principal.IsDisabled;

        // <b>ADR-089: a name with no password here is asked of the directories</b> — after the address limit, so
        // the directory cannot be used to hammer somebody else's server, and never for an account with a password
        // here, which is its own. A directory's bind is itself the comparable work the decoy below stands in for.
        if (!verified && found is not { Credential: not null } && _directory is not null
            && await _directory.SignInAsync(name, password, cancellationToken).ConfigureAwait(false)
                is { IsDisabled: false } fromDirectory)
        {
            await _store.RecordAttemptAsync(name, address, succeeded: true, cancellationToken)
                .ConfigureAwait(false);

            return (LoginFailure.None, fromDirectory);
        }

        if (!verified)
        {
            if (found is not { Credential: not null })
            {
                // No stored hash to compare against, so verification cost was
                // never paid. Pay something similar anyway: without this, an
                // unknown name returns measurably faster than a known one and
                // the endpoint becomes an account-enumeration oracle.
                SpendComparableTime(password);
            }

            await _store.RecordAttemptAsync(name, address, succeeded: false, cancellationToken)
                .ConfigureAwait(false);

            return (
                _throttle.ThrottleAfterFailure(counts)
                    ? LoginFailure.AccountThrottled
                    : LoginFailure.InvalidCredentials,
                null);
        }

        Principal principal = found!.Value.Principal;

        // Re-hash on the way through, at the current cost. This is the whole
        // reason the parameters are stored per credential: raising the cost then
        // costs one login per user rather than a password reset per user.
        if (_hasher.NeedsRehash(found.Value.Credential!.Value))
        {
            await _store.SetPasswordAsync(principal.Id, _hasher.Hash(password), cancellationToken)
                .ConfigureAwait(false);
        }

        await _store.RecordAttemptAsync(name, address, succeeded: true, cancellationToken)
            .ConfigureAwait(false);

        return (LoginFailure.None, principal);
    }

    /// <summary>
    /// Verifies a service account's OAuth client secret — ADR-200 condition 2, <c>client_credentials</c> — under the
    /// throttle a password sign-in is under.
    /// </summary>
    /// <remarks>
    /// <b>The same throttle, keyed by the client id as a password's is by the name</b>: an address that has failed too
    /// often is refused before anything is looked up, and failures against one account are answered as throttled
    /// after its budget. A secret is 256 random bits looked up by its SHA-256, as a key is, so there is no hashing cost
    /// for a decoy to equalise; unknown account, wrong secret, revoked, expired and disabled are one answer.
    /// </remarks>
    /// <param name="clientId">The service account's name, sent as <c>client_id</c>.</param>
    /// <param name="secret">The secret sent as <c>client_secret</c>.</param>
    /// <param name="address">The source address, or null.</param>
    /// <param name="keys">Where secrets are kept.</param>
    /// <param name="cancellationToken">Cancellation.</param>
    /// <returns>The failure, or <see cref="LoginFailure.None"/>, the account, the secret and when it expires.</returns>
    public async Task<(LoginFailure Failure, Principal? Principal, Guid Secret, DateTimeOffset? ExpiresAt)> VerifyClientSecretAsync(
        string clientId,
        string secret,
        IPAddress? address,
        IApiKeyStore keys,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(clientId);
        ArgumentNullException.ThrowIfNull(secret);
        ArgumentNullException.ThrowIfNull(keys);

        DateTimeOffset now = _time.GetUtcNow();
        FailureCounts counts = await _store
            .CountRecentFailuresAsync(clientId, address, now - _throttle.Window, cancellationToken)
            .ConfigureAwait(false);

        if (_throttle.RefuseBeforeVerifying(counts))
        {
            // Not recorded, for VerifyAsync's reason: a blocked address must not extend its own block.
            return (LoginFailure.AddressThrottled, null, Guid.Empty, null);
        }

        var found = secret.StartsWith(ClientSecretToken.Prefix, StringComparison.Ordinal) && clientId.Length > 0
            ? await keys.FindSecretAsync(clientId, SessionToken.HashOf(secret), now, cancellationToken).ConfigureAwait(false)
            : null;

        if (found is not { } live)
        {
            await _store.RecordAttemptAsync(clientId, address, succeeded: false, cancellationToken).ConfigureAwait(false);

            return (
                _throttle.ThrottleAfterFailure(counts) ? LoginFailure.AccountThrottled : LoginFailure.InvalidCredentials,
                null, Guid.Empty, null);
        }

        await _store.RecordAttemptAsync(clientId, address, succeeded: true, cancellationToken).ConfigureAwait(false);

        return (LoginFailure.None, live.Principal, live.Secret, live.ExpiresAt);
    }

    /// <summary>
    /// Issues a session to a principal whose right to one was established another way — an OAuth
    /// code or refresh token (ADR-076).
    /// </summary>
    /// <remarks>
    /// <b>The same lifetime rule as a password sign-in</b>: shorter when asked, never longer than the
    /// deployment's, never under a minute. The caller is responsible for having checked that the
    /// principal is still enabled — the OAuth store's lookups refuse a disabled account in their
    /// <c>where</c> clause for exactly this reason.
    /// </remarks>
    /// <param name="principal">Who.</param>
    /// <param name="address">Where from, or null.</param>
    /// <param name="cancellationToken">Cancellation.</param>
    /// <param name="lifetime">The asked lifetime, or null for the deployment's.</param>
    /// <param name="boundTo">A binding, or null.</param>
    /// <param name="scope">A scope, or null for every surface.</param>
    /// <param name="audience">The resource the token is for (<see cref="SessionScopes.McpAudience"/>), or null.</param>
    /// <returns>The token and its session.</returns>
    public async Task<(string Token, AuthenticatedSession Session)> IssueAsync(
        Principal principal,
        IPAddress? address,
        CancellationToken cancellationToken,
        TimeSpan? lifetime = null,
        string? boundTo = null,
        string? scope = null,
        string? audience = null)
    {
        ArgumentNullException.ThrowIfNull(principal);

        DateTimeOffset now = _time.GetUtcNow();

        string token = SessionToken.Generate();
        // <b>Shorter when the caller asks, never longer — ADR-015 §4 mitigation 3.</b> An ArcGIS
        // client asks for a lifetime with `expiration`, and the three token doors ignored it: one
        // and 120 minutes both came back about twelve hours, measured on the showcase 2026-09-15,
        // while §4 had promised tokens that expire before a leaked one is useful. The deployment's
        // own lifetime stays the ceiling, and a minute is the floor so a zero or a negative is not
        // a token that is dead on arrival.
        TimeSpan granted = lifetime is { } asked
            ? TimeSpan.FromTicks(Math.Clamp(asked.Ticks, TimeSpan.FromMinutes(1).Ticks, _sessionLifetime.Ticks))
            : _sessionLifetime;

        DateTimeOffset expiresAt = now + granted;

        Guid sessionId = await _store
            .CreateSessionAsync(principal.Id, SessionToken.HashOf(token), expiresAt, address, cancellationToken, boundTo, scope, audience)
            .ConfigureAwait(false);

        return (token, new AuthenticatedSession(sessionId, principal, expiresAt, BoundTo: boundTo, Scope: scope, Audience: audience));
    }

    /// <summary>
    /// Does what a real verification does, for names that do not exist.
    /// </summary>
    /// <remarks>
    /// <para>
    /// <b>The same call the real path makes, against <see cref="_decoy"/>.</b> Until 2026-08-23
    /// this hashed the password and then verified against what it had just made — one hash and
    /// one verification where the real path does one verification, so an unknown name took
    /// roughly twice as long as a known one and the endpoint was an enumeration oracle in the
    /// opposite direction from the one the code was guarding against.
    /// </para>
    /// <para>
    /// <b>Still not constant-time, and the remaining difference is stated rather than claimed
    /// away.</b> Argon2 verification cost depends on the stored parameters, so an account that
    /// has not logged in since the cost was last raised verifies at the old cost and differs
    /// from this decoy. That difference is between two *real* accounts as much as between a real
    /// one and an absent one, so it does not say which names exist.
    /// </para>
    /// </remarks>
    private void SpendComparableTime(string password) => _ = _hasher.Verify(password, _decoy);

    /// <summary>Compares two token hashes without leaking length or position.</summary>
    /// <remarks>
    /// Not used by the flow above — session lookup is by indexed equality in the
    /// store — but kept beside it because any future in-process session cache
    /// will need it, and reaching for <c>SequenceEqual</c> there would be the
    /// natural mistake.
    /// </remarks>
    public static bool TokenHashesMatch(ReadOnlySpan<byte> left, ReadOnlySpan<byte> right) =>
        CryptographicOperations.FixedTimeEquals(left, right);
}
