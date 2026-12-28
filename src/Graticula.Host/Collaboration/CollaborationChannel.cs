using System;
using System.Collections.Concurrent;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Net.Http;
using System.Net.Security;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.Extensions.Configuration;

namespace Graticula.Host.Collaboration;

/// <summary>
/// The key two deployments share and what they sign with it — ADR-372 §5.3.
/// </summary>
/// <remarks>
/// <b>The invitation and response files carry only public halves.</b> Each side makes a P-256 key, the files exchange the
/// public ones, and both derive the same key from them (ECDH, then HKDF with the invitation's nonce as salt). Somebody who
/// reads both files on their way cannot derive it. The response is proved with that key, so one made without the
/// invitation is refused.
/// </remarks>
internal static class CollaborationKeys
{
    public static (string Private, string Public) New()
    {
        using ECDiffieHellman pair = ECDiffieHellman.Create(ECCurve.NamedCurves.nistP256);
        return (Convert.ToBase64String(pair.ExportPkcs8PrivateKey()), Convert.ToBase64String(pair.ExportSubjectPublicKeyInfo()));
    }

    public static string Agree(string mine, string theirs, string nonce, Guid collaboration, string guestPortal)
    {
        try
        {
            using ECDiffieHellman pair = ECDiffieHellman.Create();
            pair.ImportPkcs8PrivateKey(Convert.FromBase64String(mine), out _);
            using ECDiffieHellman other = ECDiffieHellman.Create();
            other.ImportSubjectPublicKeyInfo(Convert.FromBase64String(theirs), out _);
            byte[] shared = pair.DeriveRawSecretAgreement(other.PublicKey);

            return Convert.ToBase64String(HKDF.DeriveKey(
                HashAlgorithmName.SHA256, shared, 32, Convert.FromBase64String(nonce),
                Encoding.UTF8.GetBytes($"graticula-collaboration-v1|{collaboration:N}|{guestPortal}")));
        }
        catch (Exception e) when (e is CryptographicException or FormatException or ArgumentException or PlatformNotSupportedException)
        {
            throw new CollaborationException("The file's key cannot be read, so it is not an invitation or a response this server can use.");
        }
    }

    public static string Prove(string key, string text) =>
        Convert.ToBase64String(HMACSHA256.HashData(Convert.FromBase64String(key), Encoding.UTF8.GetBytes(text)));

    public static bool Proved(string key, string text, string? proof)
    {
        try
        {
            return proof is not null
                && CryptographicOperations.FixedTimeEquals(Convert.FromBase64String(proof), Convert.FromBase64String(Prove(key, text)));
        }
        catch (FormatException)
        {
            return false;
        }
    }
}

/// <summary>The signature every request of the channel carries, and the refusal of one seen before — ADR-372 §5.4.</summary>
internal sealed class CollaborationSignatures(TimeProvider clock)
{
    public const string Header = "X-Graticula-Collaboration";

    /// <summary>How far apart the two clocks may be.</summary>
    public static readonly TimeSpan Drift = TimeSpan.FromMinutes(5);

    private const int MostNonces = 100_000;
    private readonly ConcurrentDictionary<string, DateTimeOffset> _seen = new(StringComparer.Ordinal);

    private static string Said(string method, string path, string at, string nonce, string bodyHash) =>
        string.Join('\n', "v1", method.ToUpperInvariant(), path, at, nonce, bodyHash);

    public string Sign(string key, string portal, string method, string path, string bodyHash)
    {
        string at = clock.GetUtcNow().ToUnixTimeSeconds().ToString(CultureInfo.InvariantCulture);
        string nonce = Convert.ToHexString(RandomNumberGenerator.GetBytes(16));

        return $"v1;portal={portal};at={at};nonce={nonce};body={bodyHash};proof={CollaborationKeys.Prove(key, Said(method, path, at, nonce, bodyHash))}";
    }

    /// <summary>The deployment a header says sent the request, or null when it is no header of ours.</summary>
    public static string? PortalOf(string? header) => Part(header, "portal");

    /// <summary>
    /// The hash of the body the header was signed over. The header is judged before a byte of the body is read, so that only
    /// a participant's body is written to this server's disk; the body is held against this after.
    /// </summary>
    public static string BodyOf(string? header) => Part(header, "body") ?? string.Empty;

    private static string? Part(string? header, string name) =>
        header is { Length: > 0 and < 1000 } && header.StartsWith("v1;", StringComparison.Ordinal)
            ? header.Split(';').FirstOrDefault(p => p.StartsWith(name + "=", StringComparison.Ordinal))?[(name.Length + 1)..]
            : null;

    /// <summary>Why the request is not honoured, or null when it is.</summary>
    public string? Refusal(string key, string? header, string method, string path)
    {
        string bodyHash = BodyOf(header);

        if (Part(header, "at") is not { } at || Part(header, "nonce") is not { Length: 32 } nonce || Part(header, "proof") is not { } proof
            || !long.TryParse(at, NumberStyles.None, CultureInfo.InvariantCulture, out long seconds))
        {
            return "The request carries no collaboration signature this server reads.";
        }

        DateTimeOffset now = clock.GetUtcNow();

        if (!CollaborationKeys.Proved(key, Said(method, path, at, nonce, bodyHash), proof))
        {
            return "The request's signature does not match this collaboration's key.";
        }

        if (Math.Abs(now.ToUnixTimeSeconds() - seconds) > Drift.TotalSeconds)
        {
            return $"The two servers' clocks are more than {Drift.TotalMinutes:0} minutes apart, so the request cannot be told from an old one. "
                + "Set the clocks from the same time source.";
        }

        if (_seen.Count > MostNonces / 2)
        {
            foreach ((string old, DateTimeOffset until) in _seen)
            {
                if (until < now)
                {
                    _seen.TryRemove(old, out _);
                }
            }
        }

        // Past the ceiling nothing is forgotten to make room, because what is forgotten could be replayed.
        return _seen.Count >= MostNonces ? "Too many requests arrived in the last ten minutes. Try again shortly."
            : _seen.TryAdd(nonce, now + Drift + Drift) ? null
            : "The request was already received.";
    }
}

/// <summary>The guest's side of the channel: every request goes from the guest to the host — ADR-372 §5.4.</summary>
internal sealed class CollaborationClient : IDisposable
{
    private static readonly OutboundRule Rule = new(
        "A collaboration connects", "Graticula:CollaborationAllowPrivate", "the two servers sign their requests instead.");

    private readonly HttpClient _http;
    private readonly CollaborationSignatures _signatures;
    private readonly string? _misconfigured;

    public CollaborationClient(IConfiguration configuration, CollaborationSignatures signatures)
    {
        _signatures = signatures;
        AllowPrivate = configuration.GetValue("Graticula:CollaborationAllowPrivate", false);
        SocketsHttpHandler handler = WebhookTargets.Handler(AllowPrivate, Rule);

        if (configuration["Graticula:CollaborationCertificateAuthority"] is { Length: > 0 } file)
        {
            X509Certificate2Collection own = [];

            try
            {
                own.ImportFromPemFile(file);
            }
            catch (Exception e) when (e is IOException or CryptographicException or UnauthorizedAccessException)
            {
                // Said where it matters, at the first request: a setting of one feature does not stop the server.
                _misconfigured = $"The file in Graticula:CollaborationCertificateAuthority cannot be read as a PEM certificate: {e.Message}";
            }

            handler.SslOptions.RemoteCertificateValidationCallback = (_, certificate, _, errors) => Trusted(certificate, errors, own);
        }

        // An item may be large and a link slow; the request's own token ends it.
        _http = new HttpClient(handler, disposeHandler: true) { Timeout = Timeout.InfiniteTimeSpan };
    }

    /// <summary>Whether an address on the deployment's own network may be collaborated with.</summary>
    public bool AllowPrivate { get; }

    public void Dispose() => _http.Dispose();

    /// <summary>
    /// The machine's trust, and beside it the authorities the deployment names — what ArcGIS's <i>import certificate</i> is
    /// for. A certificate for another name is refused either way.
    /// </summary>
    private static bool Trusted(X509Certificate? certificate, SslPolicyErrors errors, X509Certificate2Collection own)
    {
        if (errors == SslPolicyErrors.None)
        {
            return true;
        }

        if (errors != SslPolicyErrors.RemoteCertificateChainErrors || certificate is null)
        {
            return false;
        }

        using X509Chain chain = new();
        chain.ChainPolicy.TrustMode = X509ChainTrustMode.CustomRootTrust;
        chain.ChainPolicy.CustomTrustStore.AddRange(own);
        chain.ChainPolicy.RevocationMode = X509RevocationMode.NoCheck;
        using X509Certificate2 leaf = new(certificate);
        return chain.Build(leaf);
    }

    /// <summary>The address as it is kept — https, without a trailing slash — or a refusal in words.</summary>
    public string Address(string? text)
    {
        if (!WebhookTargets.TryCheck(text, AllowPrivate, out Uri? url, out string? error, rule: Rule))
        {
            throw new CollaborationException(error!.Replace("'url'", "The address", StringComparison.Ordinal));
        }

        if (url!.Scheme != Uri.UriSchemeHttps)
        {
            throw new CollaborationException("A collaboration is between HTTPS addresses; the address must start with https://.");
        }

        return url.GetLeftPart(UriPartial.Path).TrimEnd('/');
    }

    /// <summary>
    /// The address an invitation is for. <b>It is not looked up</b>: this server sends nothing there — a person carries the
    /// file, and the guest is the one that asks — so a guest inside a network of its own is invited by the name it has there.
    /// </summary>
    public static string AddressOfGuest(string? text)
    {
        if (!Uri.TryCreate(text?.Trim(), UriKind.Absolute, out Uri? url) || url.Host.Length == 0 || url.UserInfo.Length > 0)
        {
            throw new CollaborationException("Give the address as https and a host name, such as https://maps.example.com.");
        }

        return url.Scheme == Uri.UriSchemeHttps ? url.GetLeftPart(UriPartial.Path).TrimEnd('/')
            : throw new CollaborationException("A collaboration is between HTTPS addresses; the address must start with https://.");
    }

    private static string PathOf(Guid collaboration, string operation) => $"/sharing/rest/collaborations/{collaboration:N}/channel/{operation}";

    private HttpRequestMessage Request(
        string address, Guid collaboration, string portal, string key, string operation, HttpContent content, string bodyHash)
    {
        string path = PathOf(collaboration, operation);
        HttpRequestMessage request = new(HttpMethod.Post, address.TrimEnd('/') + path) { Content = content };
        request.Headers.TryAddWithoutValidation(CollaborationSignatures.Header, _signatures.Sign(key, portal, "POST", path, bodyHash));
        request.Headers.TryAddWithoutValidation("User-Agent", "Graticula-Collaboration");
        return request;
    }

    /// <summary>Asks the host something small and reads its answer.</summary>
    public async Task<JsonObject> AskAsync(
        string address, Guid collaboration, string portal, string key, string operation, JsonObject body, CancellationToken cancellation)
    {
        byte[] bytes = Encoding.UTF8.GetBytes(body.ToJsonString());
        using ByteArrayContent content = new(bytes);
        content.Headers.TryAddWithoutValidation("Content-Type", "application/json");
        using HttpRequestMessage request = Request(address, collaboration, portal, key, operation, content, Convert.ToHexString(SHA256.HashData(bytes)));
        using HttpResponseMessage response = await SendAsync(request, cancellation).ConfigureAwait(false);
        return await JsonAsync(response, cancellation).ConfigureAwait(false);
    }

    /// <summary>Asks the host for an item's package and writes it to a file, up to a size.</summary>
    public async Task<long> FetchAsync(
        string address, Guid collaboration, string portal, string key, string operation, JsonObject body, string file, long most,
        CancellationToken cancellation)
    {
        byte[] bytes = Encoding.UTF8.GetBytes(body.ToJsonString());
        using ByteArrayContent content = new(bytes);
        content.Headers.TryAddWithoutValidation("Content-Type", "application/json");
        using HttpRequestMessage request = Request(address, collaboration, portal, key, operation, content, Convert.ToHexString(SHA256.HashData(bytes)));
        using HttpResponseMessage response = await SendAsync(request, cancellation).ConfigureAwait(false);

        if (response.Content.Headers.ContentType?.MediaType != "application/zip")
        {
            await JsonAsync(response, cancellation).ConfigureAwait(false);
            throw new CollaborationException("The host answered without the item's package.", 502);
        }

        long written = 0;
        await using FileStream to = File.Create(file);
        await using Stream from = await response.Content.ReadAsStreamAsync(cancellation).ConfigureAwait(false);
        byte[] buffer = new byte[128 * 1024];

        while (await from.ReadAsync(buffer, cancellation).ConfigureAwait(false) is > 0 and int read)
        {
            written += read;

            if (written > most)
            {
                throw new CollaborationException("The item is larger than this workspace sends.");
            }

            await to.WriteAsync(buffer.AsMemory(0, read), cancellation).ConfigureAwait(false);
        }

        return written;
    }

    /// <summary>Sends the host an item's package.</summary>
    public async Task<JsonObject> SendAsync(
        string address, Guid collaboration, string portal, string key, string operation, string file, CancellationToken cancellation)
    {
        string hash;

        await using (FileStream read = File.OpenRead(file))
        {
            hash = Convert.ToHexString(await SHA256.HashDataAsync(read, cancellation).ConfigureAwait(false));
        }

        await using FileStream body = File.OpenRead(file);
        using StreamContent content = new(body);
        content.Headers.TryAddWithoutValidation("Content-Type", "application/zip");
        using HttpRequestMessage request = Request(address, collaboration, portal, key, operation, content, hash);
        using HttpResponseMessage response = await SendAsync(request, cancellation).ConfigureAwait(false);
        return await JsonAsync(response, cancellation).ConfigureAwait(false);
    }

    private async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellation)
    {
        if (_misconfigured is not null)
        {
            throw new CollaborationException(_misconfigured, 500);
        }

        try
        {
            return await _http.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, cancellation).ConfigureAwait(false);
        }
        catch (HttpRequestException failed)
        {
            string why = failed.InnerException is System.Security.Authentication.AuthenticationException
                ? "this server does not trust its certificate. Install the certificate's authority on this machine, or name its file in "
                    + "Graticula:CollaborationCertificateAuthority."
                : failed.InnerException is WebhookTargetRefusedException refused ? refused.Message
                : failed.Message;
            throw new CollaborationException($"The host at {request.RequestUri!.GetLeftPart(UriPartial.Authority)} could not be reached: {why}", failed);
        }
    }

    private static async Task<JsonObject> JsonAsync(HttpResponseMessage response, CancellationToken cancellation)
    {
        const int Most = 64 * 1024 * 1024;
        await using Stream from = await response.Content.ReadAsStreamAsync(cancellation).ConfigureAwait(false);
        using MemoryStream held = new();
        byte[] buffer = new byte[64 * 1024];

        while (await from.ReadAsync(buffer, cancellation).ConfigureAwait(false) is > 0 and int read)
        {
            if (held.Length + read > Most)
            {
                throw new CollaborationException("The host's answer is longer than this server reads.", 502);
            }

            held.Write(buffer, 0, read);
        }

        JsonObject? answer = null;

        try
        {
            answer = JsonNode.Parse(held.ToArray()) as JsonObject;
        }
        catch (JsonException)
        {
            // Said below.
        }

        if (answer?["error"] is JsonObject error)
        {
            throw new CollaborationException(CollabJson.Text(error, "message") ?? "The host refused the request.", (int)response.StatusCode);
        }

        return response.IsSuccessStatusCode && answer is not null
            ? answer
            : throw new CollaborationException(
                $"The host answered {(int)response.StatusCode} without a collaboration's answer. Its address may lead to another server.", 502);
    }
}
