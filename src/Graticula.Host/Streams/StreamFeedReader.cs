using System;
using System.Buffers;
using System.Collections.Generic;
using System.IO;
using System.Net.Http;
using System.Net.WebSockets;
using System.Text;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using Graticula.Platform.Secrets;

namespace Graticula.Host.Streams;

/// <summary>What a stream's rules keep secret, sealed as one.</summary>
/// <param name="Feed">What the feed's address wants, sent in a header or in place of <c>{secret}</c>.</param>
/// <param name="Webhook">What the alerts' deliveries are signed with.</param>
internal sealed record StreamSecrets(string? Feed = null, string? Webhook = null)
{
    /// <summary>Whether there is neither.</summary>
    [System.Text.Json.Serialization.JsonIgnore]
    public bool Empty => Feed is null && Webhook is null;

    /// <summary>The secrets, sealed; null when there are none.</summary>
    public byte[]? Seal(SecretProtector protector) => Empty ? null : protector.Protect(JsonSerializer.Serialize(this, StreamRules.Options));

    /// <summary>Opens a row's secrets.</summary>
    public static StreamSecrets Of(StreamRulesRow? row, SecretProtector protector) => row is not { Secret: { } sealed_, KeyVersion: { } key }
        ? new StreamSecrets() : JsonSerializer.Deserialize<StreamSecrets>(protector.Unprotect(sealed_, key), StreamRules.Options) ?? new StreamSecrets();
}

/// <summary>An address that could not be read, in a sentence for the stream's page.</summary>
internal sealed class StreamFeedException : Exception
{
    /// <summary>Creates the exception.</summary>
    /// <param name="message">Why.</param>
    /// <param name="field">Which of the feed's fields it is about, or null.</param>
    public StreamFeedException(string message, string? field = null)
        : base(message) => Field = field;

    /// <summary>Which of the feed's fields it is about: <c>url</c>, <c>secret</c>, or null.</summary>
    public string? Field { get; }
}

/// <summary>
/// Reads a feed's address: a page fetched, or a socket listened to — ADR-381 §5.2.
/// </summary>
/// <remarks>
/// <b>The address is the word of whoever owns the stream</b>, and what it answers is shown to them, so it is held to the rule a
/// webhook is (<see cref="WebhookTargets"/>), at every connection: HTTPS, no private address, no redirect. The setting that
/// allows a private one is <c>Graticula:FeedsAllowPrivate</c>, and not the webhooks', which never show an answer.
/// </remarks>
internal sealed class StreamFeedReader : IDisposable
{
    /// <summary>The largest answer read.</summary>
    public const int MaximumBytes = 10 * 1024 * 1024;

    /// <summary>The largest message a socket may send.</summary>
    public const int MaximumMessageBytes = 1024 * 1024;

    private static readonly TimeSpan Patience = TimeSpan.FromSeconds(30);

    private readonly HttpClient _http;

    /// <summary>Creates the reader.</summary>
    /// <param name="settings">Whether a private address may be read.</param>
    public StreamFeedReader(HostSettings settings)
    {
        ArgumentNullException.ThrowIfNull(settings);
        SocketsHttpHandler handler = WebhookTargets.Handler(settings.FeedsAllowPrivate, OutboundRule.Feed);
        handler.AutomaticDecompression = System.Net.DecompressionMethods.All;
        _http = new HttpClient(handler, disposeHandler: true) { Timeout = Timeout.InfiniteTimeSpan };
        _http.DefaultRequestHeaders.UserAgent.ParseAdd("Graticula-Feed/1");
    }

    /// <inheritdoc/>
    public void Dispose() => _http.Dispose();

    /// <summary>The address with the secret in its place, or why it may not be read.</summary>
    /// <param name="feed">The feed.</param>
    /// <param name="secret">Its secret, or null.</param>
    /// <param name="allowPrivate">Whether a private address may be read.</param>
    /// <param name="url">The address.</param>
    /// <returns>The refusal, or null.</returns>
    public static string? Check(StreamFeed feed, string? secret, bool allowPrivate, out Uri? url)
    {
        url = null;
        bool wants = feed.HeaderName is not null || Marked(feed.Url) || Marked(feed.Message);

        if (wants && string.IsNullOrEmpty(secret))
        {
            return "Enter the feed's secret: its header, or {secret} in its address or message, has nothing to send.";
        }

        if (secret is { } value && feed.HeaderName is not null && value.AsSpan().IndexOfAnyInRange('\0', '\u001f') >= 0)
        {
            return "The feed's secret has a line break or a control character, which a header cannot carry.";
        }

        string text = feed.Url.Replace(StreamFeed.SecretMark, Uri.EscapeDataString(secret ?? string.Empty), StringComparison.Ordinal);

        // The rule is written for http and https; a socket's two are the same two.
        string asked = text.StartsWith("wss://", StringComparison.OrdinalIgnoreCase) ? "https://" + text[6..]
            : text.StartsWith("ws://", StringComparison.OrdinalIgnoreCase) ? "http://" + text[5..] : text;

        if (!WebhookTargets.TryCheck(asked, allowPrivate, out _, out string? refused, rule: OutboundRule.Feed))
        {
            return refused;
        }

        url = new Uri(text);
        return null;
    }

    private static bool Marked(string? text) => text?.Contains(StreamFeed.SecretMark, StringComparison.Ordinal) == true;

    /// <summary>Fetches an address.</summary>
    /// <param name="url">The address, checked.</param>
    /// <param name="feed">The feed, whose header is sent.</param>
    /// <param name="secret">The header's value.</param>
    /// <param name="cancellation">Cancellation.</param>
    /// <returns>The answer.</returns>
    /// <exception cref="StreamFeedException">It could not be read.</exception>
    public async Task<byte[]> FetchAsync(Uri url, StreamFeed feed, string? secret, CancellationToken cancellation)
    {
        using CancellationTokenSource limit = CancellationTokenSource.CreateLinkedTokenSource(cancellation);
        limit.CancelAfter(Patience);

        try
        {
            using HttpRequestMessage request = new(HttpMethod.Get, url);
            request.Headers.Accept.ParseAdd("application/json, application/geo+json, text/csv, application/rss+xml, application/atom+xml, */*;q=0.5");

            if (feed.HeaderName is { } header)
            {
                request.Headers.TryAddWithoutValidation(header, secret);
            }

            using HttpResponseMessage answer = await _http.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, limit.Token).ConfigureAwait(false);

            if ((int)answer.StatusCode is >= 300 and < 400)
            {
                // Without its query, which may carry the key.
                throw new StreamFeedException(answer.Headers.Location is { } to
                    ? $"The address answered {(int)answer.StatusCode} and points to {new Uri(url, to).GetLeftPart(UriPartial.Path)}. Enter that address."
                    : $"The address answered {(int)answer.StatusCode} and points elsewhere, and does not say where.", "url");
            }

            if (!answer.IsSuccessStatusCode)
            {
                throw answer.StatusCode is System.Net.HttpStatusCode.Unauthorized or System.Net.HttpStatusCode.Forbidden
                    ? new StreamFeedException($"The address answered {(int)answer.StatusCode}: it wants a key, or does not take this one. Enter it under Key or password.", "secret")
                    : new StreamFeedException($"The address answered {(int)answer.StatusCode}.", "url");
            }

            if (answer.Content.Headers.ContentLength > MaximumBytes)
            {
                throw new StreamFeedException(TooLarge);
            }

            await using Stream body = await answer.Content.ReadAsStreamAsync(limit.Token).ConfigureAwait(false);
            byte[] bytes = await AllAsync(body, limit.Token).ConfigureAwait(false);
            return answer.Content.Headers.ContentType?.CharSet is { } charset && !charset.Trim('"').Equals("utf-8", StringComparison.OrdinalIgnoreCase)
                && Known(charset.Trim('"')) is { } encoding && bytes.Length > 0 && bytes[0] != (byte)'<'
                ? Encoding.UTF8.GetBytes(encoding.GetString(bytes)) : bytes;
        }
        catch (OperationCanceledException) when (!cancellation.IsCancellationRequested)
        {
            throw new StreamFeedException($"The address did not answer in {Patience.TotalSeconds:0} seconds.");
        }
        catch (HttpRequestException failed)
        {
            throw new StreamFeedException(Why(failed));
        }
        catch (IOException failed)
        {
            throw new StreamFeedException("The connection was lost: " + failed.Message);
        }
    }

    private static string TooLarge => $"The answer is larger than {MaximumBytes / 1048576} MB.";

    private static string Why(Exception failed) => WebhookTargets.Said(failed);

    private static Encoding? Known(string charset)
    {
        try
        {
            return Encoding.GetEncoding(charset);
        }
        catch (ArgumentException)
        {
            return null;
        }
    }

    private static async Task<byte[]> AllAsync(Stream body, CancellationToken cancellation)
    {
        using MemoryStream all = new();
        byte[] chunk = ArrayPool<byte>.Shared.Rent(65536);

        try
        {
            int read;

            while ((read = await body.ReadAsync(chunk, cancellation).ConfigureAwait(false)) > 0)
            {
                if (all.Length + read > MaximumBytes)
                {
                    throw new StreamFeedException(TooLarge);
                }

                all.Write(chunk, 0, read);
            }
        }
        finally
        {
            ArrayPool<byte>.Shared.Return(chunk);
        }

        return all.ToArray();
    }

    /// <summary>Opens a socket and sends it what it wants first.</summary>
    /// <param name="url">The address, checked.</param>
    /// <param name="feed">The feed.</param>
    /// <param name="secret">Its secret.</param>
    /// <param name="cancellation">Cancellation.</param>
    /// <returns>The open socket.</returns>
    /// <exception cref="StreamFeedException">It could not be opened.</exception>
    public async Task<ClientWebSocket> OpenAsync(Uri url, StreamFeed feed, string? secret, CancellationToken cancellation)
    {
        using CancellationTokenSource limit = CancellationTokenSource.CreateLinkedTokenSource(cancellation);
        limit.CancelAfter(Patience);
        ClientWebSocket socket = new();
        socket.Options.KeepAliveInterval = TimeSpan.FromSeconds(20);
        socket.Options.KeepAliveTimeout = TimeSpan.FromSeconds(20);

        try
        {
            if (feed.HeaderName is { } header)
            {
                socket.Options.SetRequestHeader(header, secret);
            }

            // Through the same handler, so the address connected to is held to the same rule.
            await socket.ConnectAsync(url, _http, limit.Token).ConfigureAwait(false);

            if (feed.Message is { } message)
            {
                // Within JSON the secret is a string's text, and is written as one.
                string said = message.Replace(StreamFeed.SecretMark, JsonEncodedText.Encode(secret ?? string.Empty).ToString(), StringComparison.Ordinal);
                await socket.SendAsync(Encoding.UTF8.GetBytes(said), WebSocketMessageType.Text, endOfMessage: true, limit.Token).ConfigureAwait(false);
            }

            return socket;
        }
        catch (Exception failed) when (failed is WebSocketException or HttpRequestException or IOException or OperationCanceledException && !cancellation.IsCancellationRequested)
        {
            socket.Dispose();
            throw new StreamFeedException(failed is OperationCanceledException ? $"The address did not answer in {Patience.TotalSeconds:0} seconds."
                : failed.InnerException is HttpRequestException inner ? Why(inner) : Why(failed));
        }
        catch
        {
            socket.Dispose();
            throw;
        }
    }

    /// <summary>The next message, or null when the other end closed.</summary>
    /// <param name="socket">The socket.</param>
    /// <param name="cancellation">Cancellation.</param>
    /// <returns>The message.</returns>
    public static async Task<byte[]?> NextAsync(ClientWebSocket socket, CancellationToken cancellation)
    {
        using MemoryStream message = new();
        byte[] chunk = ArrayPool<byte>.Shared.Rent(16384);

        try
        {
            while (true)
            {
                WebSocketReceiveResult got = await socket.ReceiveAsync(new ArraySegment<byte>(chunk), cancellation).ConfigureAwait(false);

                if (got.MessageType == WebSocketMessageType.Close)
                {
                    return null;
                }

                if (message.Length + got.Count > MaximumMessageBytes)
                {
                    throw new StreamFeedException("The socket sent a message larger than 1 MB.");
                }

                message.Write(chunk, 0, got.Count);

                if (got.EndOfMessage)
                {
                    return message.ToArray();
                }
            }
        }
        catch (Exception failed) when (failed is WebSocketException or IOException)
        {
            throw new StreamFeedException("The connection was lost: " + failed.Message);
        }
        finally
        {
            ArrayPool<byte>.Shared.Return(chunk);
        }
    }

    /// <summary>
    /// What an address answers once, for the page that sets it up: a page's answer, or what a socket sends in the first seconds.
    /// </summary>
    /// <param name="url">The address, checked.</param>
    /// <param name="feed">The feed.</param>
    /// <param name="secret">Its secret.</param>
    /// <param name="wkid">The reference of a geometry that names none.</param>
    /// <param name="cancellation">Cancellation.</param>
    /// <returns>The rows.</returns>
    /// <exception cref="StreamFeedException">There were none to read.</exception>
    public async Task<List<StreamFeedRow>> OnceAsync(Uri url, StreamFeed feed, string? secret, int wkid, CancellationToken cancellation)
    {
        if (!feed.IsSocket)
        {
            byte[] body = await FetchAsync(url, feed, secret, cancellation).ConfigureAwait(false);
            return StreamFeedFormat.Rows(body, feed, wkid, out List<StreamFeedRow> read) is { } unread ? throw new StreamFeedException(unread) : read;
        }

        using ClientWebSocket socket = await OpenAsync(url, feed, secret, cancellation).ConfigureAwait(false);
        using CancellationTokenSource limit = CancellationTokenSource.CreateLinkedTokenSource(cancellation);
        limit.CancelAfter(TimeSpan.FromSeconds(10));
        List<StreamFeedRow> rows = [];
        string? wrong = null;

        try
        {
            while (rows.Count < 20 && await NextAsync(socket, limit.Token).ConfigureAwait(false) is { } message)
            {
                wrong = StreamFeedFormat.Rows(message, feed, wkid, out List<StreamFeedRow> read) ?? wrong;
                rows.AddRange(read);
            }
        }
        catch (OperationCanceledException) when (!cancellation.IsCancellationRequested)
        {
            // What came in that time is what there is.
        }

        return rows.Count > 0 ? rows : throw new StreamFeedException(wrong ?? "The socket opened, and sent nothing in 10 seconds.");
    }
}
