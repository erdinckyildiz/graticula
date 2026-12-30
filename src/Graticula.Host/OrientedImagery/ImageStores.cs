using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Security.Cryptography;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using Graticula.Platform.Admin;
using Graticula.Providers.DuckDb;

namespace Graticula.Host.OrientedImagery;

/// <summary>An image a layer's feature names could not be brought: a sentence for the person looking at the map.</summary>
/// <param name="status">The HTTP status it is answered with.</param>
/// <param name="message">Why.</param>
internal sealed class ImageUnavailableException(int status, string message) : Exception(message)
{
    /// <summary>The HTTP status it is answered with.</summary>
    public int Status { get; } = status;
}

/// <summary>
/// Brings the images of an oriented imagery layer from where they are — ADR-374: an https:// address, or a registered data
/// store (a folder of this server, or a bucket with its key), whose credentials never reach the browser.
/// </summary>
internal sealed class ImageStores : IDisposable
{
    private static readonly OutboundRule Rule = new(
        "An image is read", "Graticula:WebhooksAllowPrivate", "register the store as a data store with its key instead.");

    private readonly HttpClient _http;
    private readonly GeoParquetSources _sources;
    private readonly HostSettings _settings;

    /// <summary>Creates the stores.</summary>
    /// <param name="settings">The deployment's settings.</param>
    /// <param name="sources">The registered folders, which know the root a folder must be inside.</param>
    public ImageStores(HostSettings settings, GeoParquetSources sources)
    {
        ArgumentNullException.ThrowIfNull(settings);
        _settings = settings;
        _sources = sources;
        _http = new HttpClient(WebhookTargets.Handler(settings.WebhooksAllowPrivate, Rule, connections: 16), disposeHandler: true)
        {
            Timeout = Timeout.InfiniteTimeSpan,
        };
    }

    /// <summary>Opens an image, with the part of it that was asked for when it comes from an address.</summary>
    /// <param name="path">What the feature and the layer say, prefix and suffix included.</param>
    /// <param name="locator">The registered data store's stored location, or null for an address.</param>
    /// <param name="range">The part asked for, or null for all.</param>
    /// <param name="cancellation">Cancellation.</param>
    /// <returns>The image; the caller disposes it.</returns>
    public async Task<OpenedImage> OpenAsync(
        string path, string? locator, RangeHeaderValue? range, CancellationToken cancellation)
    {
        if (locator is null)
        {
            return await FetchAsync(Address(path), null, range, cancellation).ConfigureAwait(false);
        }

        if (GeoParquetLocator.IsRemote(locator))
        {
            RemoteGeoParquet remote = RemoteGeoParquetLocations.Parse(locator);

            if (!remote.Location.StartsWith("s3://", StringComparison.OrdinalIgnoreCase))
            {
                throw new ImageUnavailableException(409, "The layer's data store is one file and not a place that holds images.");
            }

            if (RemoteGeoParquetLocations.Unreachable(remote, _settings.RemoteDataAllowPrivate) is { } unreachable)
            {
                throw new ImageUnavailableException(502, unreachable);
            }

            return await FetchAsync(S3Address.Of(remote, Inside(path)), remote, range, cancellation).ConfigureAwait(false);
        }

        if (GeoParquetLocator.IsAttached(locator))
        {
            throw new ImageUnavailableException(409, "The layer's data store is a database and not a place that holds images.");
        }

        // The folder is checked as a folder of data is, and then the file against the folder, after its links are followed.
        string folder = Path.GetFullPath(_sources.FolderFor(locator).Folder);
        string full = Path.GetFullPath(Path.Combine(folder, Inside(path).Replace('/', Path.DirectorySeparatorChar)));
        FileInfo file = new(full);

        if (!full.StartsWith(folder.TrimEnd(Path.DirectorySeparatorChar) + Path.DirectorySeparatorChar, StringComparison.Ordinal)
            || !file.Exists || LinksOut(file, folder))
        {
            throw new ImageUnavailableException(404, "The image is not in the layer's data store.");
        }

        return new OpenedImage(file.OpenRead(), TypeOf(full), file.Length, null, null) { File = full };
    }

    private static bool LinksOut(FileInfo file, string folder)
    {
        for (FileSystemInfo? at = file; at is not null; at = (at as FileInfo)?.Directory ?? (at as DirectoryInfo)?.Parent)
        {
            if (string.Equals(at.FullName.TrimEnd(Path.DirectorySeparatorChar), folder.TrimEnd(Path.DirectorySeparatorChar), StringComparison.Ordinal))
            {
                return false;
            }

            if (at.LinkTarget is not null)
            {
                return true;
            }
        }

        return true;
    }

    /// <summary>A path below a store, without a way out of it.</summary>
    internal static string Inside(string path)
    {
        string clean = path.Replace('\\', '/').TrimStart('/');

        return clean.Length > 0 && !clean.Contains("://", StringComparison.Ordinal) && !clean.Contains('\0', StringComparison.Ordinal)
            && !clean.Contains(':', StringComparison.Ordinal) && clean.Split('/').All(part => part is not (".." or "." or ""))
                ? clean
                : throw new ImageUnavailableException(404, "The image's path does not name a file in the layer's data store.");
    }

    private Uri Address(string path) =>
        WebhookTargets.TryCheck(path, _settings.WebhooksAllowPrivate, out Uri? url, out string? error, rule: Rule)
            ? url!
            : throw new ImageUnavailableException(502, Uri.TryCreate(path, UriKind.Absolute, out Uri? said) && said.Scheme.StartsWith("http", StringComparison.Ordinal)
                ? error!
                : "The image's path is not an https:// address, and the layer names no data store that it would be in.");

    private async Task<OpenedImage> FetchAsync(
        Uri address, RemoteGeoParquet? signing, RangeHeaderValue? range, CancellationToken cancellation)
    {
        for (int hop = 0; ; hop++)
        {
            using HttpRequestMessage request = new(HttpMethod.Get, address);
            request.Headers.TryAddWithoutValidation("User-Agent", "Graticula");
            request.Headers.Range = range;

            if (signing is not null)
            {
                S3Address.Sign(request, signing, DateTimeOffset.UtcNow);
            }

            HttpResponseMessage response;

            using (CancellationTokenSource patience = CancellationTokenSource.CreateLinkedTokenSource(cancellation))
            {
                patience.CancelAfter(TimeSpan.FromSeconds(30));

                try
                {
                    response = await _http.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, patience.Token).ConfigureAwait(false);
                }
                catch (OperationCanceledException) when (!cancellation.IsCancellationRequested)
                {
                    throw new ImageUnavailableException(504, $"'{address.IdnHost}' did not answer in 30 seconds.");
                }
                catch (Exception e) when (e is HttpRequestException or IOException)
                {
                    throw new ImageUnavailableException(502, e.InnerException is WebhookTargetRefusedException refused
                        ? refused.Message : $"'{address.IdnHost}' could not be reached.");
                }
            }

            int code = (int)response.StatusCode;

            // A redirect is followed here, through the same check, and never with a store's signature.
            if (code is 301 or 302 or 303 or 307 or 308 && response.Headers.Location is { } next && signing is null && hop < 4)
            {
                response.Dispose();
                address = Address(new Uri(address, next).AbsoluteUri);
                continue;
            }

            if (code is not (200 or 206))
            {
                response.Dispose();
                throw new ImageUnavailableException(code is 404 or 410 ? 404 : code == 416 ? 416 : 502, code switch
                {
                    404 or 410 => "The image is not where the feature says it is.",
                    401 or 403 => $"'{address.IdnHost}' does not let this server read the image.",
                    416 => "The image does not have the part that was asked for.",
                    _ => $"'{address.IdnHost}' answered {code} for the image.",
                });
            }

            string? type = response.Content.Headers.ContentType?.MediaType;

            return new OpenedImage(
                await response.Content.ReadAsStreamAsync(cancellation).ConfigureAwait(false),
                type is null or "application/octet-stream" or "binary/octet-stream" ? TypeOf(address.AbsolutePath) : type.ToLowerInvariant(),
                response.Content.Headers.ContentLength,
                code == 206 ? response.Content.Headers.ContentRange?.ToString() : null,
                response)
            {
                Ranges = response.Headers.AcceptRanges.Contains("bytes") || code == 206,
            };
        }
    }

    /// <summary>The type a file's name says it is.</summary>
    internal static string TypeOf(string path) => Path.GetExtension(path).ToLowerInvariant() switch
    {
        ".jpg" or ".jpeg" or ".jpe" => "image/jpeg",
        ".png" => "image/png",
        ".webp" => "image/webp",
        ".avif" => "image/avif",
        ".gif" => "image/gif",
        ".tif" or ".tiff" or ".cog" => "image/tiff",
        ".mp4" or ".m4v" => "video/mp4",
        ".webm" => "video/webm",
        ".mov" => "video/quicktime",
        _ => "application/octet-stream",
    };

    /// <inheritdoc/>
    public void Dispose() => _http.Dispose();
}

/// <summary>An image being read.</summary>
/// <param name="Content">Its bytes.</param>
/// <param name="Type">Its media type.</param>
/// <param name="Length">How many bytes follow, when that is known.</param>
/// <param name="ContentRange">Which part this is, when only a part was asked for and given.</param>
/// <param name="Holding">What is let go of with it.</param>
internal sealed record OpenedImage(Stream Content, string Type, long? Length, string? ContentRange, IDisposable? Holding) : IAsyncDisposable
{
    /// <summary>Whether a part of it may be asked for.</summary>
    public bool Ranges { get; init; }

    /// <summary>The file, when it is one of this server's.</summary>
    public string? File { get; init; }

    /// <inheritdoc/>
    public async ValueTask DisposeAsync()
    {
        await Content.DisposeAsync().ConfigureAwait(false);
        Holding?.Dispose();
    }
}

/// <summary>An object's address in an S3 or S3-compatible store, and the signature that opens it (AWS Signature Version 4).</summary>
internal static class S3Address
{
    private const string Unsigned = "UNSIGNED-PAYLOAD";

    /// <summary>The address of an object below a registered prefix.</summary>
    public static Uri Of(RemoteGeoParquet store, string path)
    {
        string rest = store.Location["s3://".Length..].TrimEnd('/');
        int slash = rest.IndexOf('/', StringComparison.Ordinal);
        string bucket = slash < 0 ? rest : rest[..slash];
        string key = Escaped((slash < 0 ? string.Empty : rest[(slash + 1)..] + "/") + path);
        string region = store.Region ?? "us-east-1";
        string scheme = store.UseSsl ? "https" : "http";

        return new Uri(store.Endpoint is { Length: > 0 } endpoint
            ? string.Equals(store.UrlStyle, "path", StringComparison.Ordinal)
                ? $"{scheme}://{endpoint}/{bucket}/{key}"
                : $"{scheme}://{bucket}.{endpoint}/{key}"

            // A bucket with a dot in its name has no certificate as a host name.
            : bucket.Contains('.', StringComparison.Ordinal)
                ? $"https://s3.{region}.amazonaws.com/{bucket}/{key}"
                : $"https://{bucket}.s3.{region}.amazonaws.com/{key}");
    }

    /// <summary>Signs a request, or leaves it as it is for a store without a key.</summary>
    public static void Sign(HttpRequestMessage request, RemoteGeoParquet store, DateTimeOffset now)
    {
        if (store.AccessKeyId is not { Length: > 0 } id || store.SecretAccessKey is not { Length: > 0 } secret)
        {
            return;
        }

        string region = store.Region ?? "us-east-1";
        string stamp = now.UtcDateTime.ToString("yyyyMMdd'T'HHmmss'Z'", CultureInfo.InvariantCulture);
        string day = stamp[..8];
        string scope = $"{day}/{region}/s3/aws4_request";
        Uri at = request.RequestUri!;
        string host = at.IsDefaultPort ? at.IdnHost : $"{at.IdnHost}:{at.Port}";

        const string signed = "host;x-amz-content-sha256;x-amz-date";
        string canonical = string.Join('\n',
            "GET", at.AbsolutePath, string.Empty,
            $"host:{host}", $"x-amz-content-sha256:{Unsigned}", $"x-amz-date:{stamp}", string.Empty, signed, Unsigned);
        string toSign = string.Join('\n', "AWS4-HMAC-SHA256", stamp, scope, Hex(SHA256.HashData(Encoding.UTF8.GetBytes(canonical))));

        byte[] key = Hmac(Hmac(Hmac(Hmac(Encoding.UTF8.GetBytes("AWS4" + secret), day), region), "s3"), "aws4_request");

        request.Headers.TryAddWithoutValidation("x-amz-date", stamp);
        request.Headers.TryAddWithoutValidation("x-amz-content-sha256", Unsigned);
        request.Headers.TryAddWithoutValidation(
            "Authorization", $"AWS4-HMAC-SHA256 Credential={id}/{scope}, SignedHeaders={signed}, Signature={Hex(Hmac(key, toSign))}");
    }

    private static string Escaped(string key) => string.Join('/', key.Split('/').Select(Uri.EscapeDataString));

    private static byte[] Hmac(byte[] key, string text) => HMACSHA256.HashData(key, Encoding.UTF8.GetBytes(text));

    private static string Hex(byte[] bytes) => Convert.ToHexStringLower(bytes);
}
