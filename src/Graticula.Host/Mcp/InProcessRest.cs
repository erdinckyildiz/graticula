using System;
using System.Collections.Generic;
using System.IO;
using System.IO.Pipelines;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Http.Features;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Primitives;

namespace Graticula.Host.Mcp;

/// <summary>
/// The server's whole request pipeline, captured once at start-up so an MCP tool's request runs through exactly what a
/// request from the listener runs through — ADR-341 §2 C.
/// </summary>
/// <remarks>
/// <b>Captured as the first middleware's <c>next</c></b>: when ASP.NET Core composes the pipeline, the delegate a
/// middleware factory receives is everything registered after it, endpoints included. <c>Program</c> registers the
/// capture before any other middleware, so the delegate held here is the pipeline the listener runs, minus nothing.
/// </remarks>
internal sealed class McpPipeline
{
    /// <summary>
    /// The key in an inner request's <c>HttpContext.Items</c> that says a tool is running it for an <c>/mcp</c> caller —
    /// what lets a token issued for the MCP endpoint (<see cref="Graticula.Platform.Identity.SessionScopes.McpAudience"/>) be
    /// honoured inside, and nowhere else (ADR-342 §5.5). Items are server-side state; no header sets it.
    /// </summary>
    public const string InnerKey = "graticula.mcp.inner";

    /// <summary>
    /// Whether a tool's request under <c>/admin</c> is one of the edit tier's, and so is open to a connector that signed in.
    /// </summary>
    /// <remarks>
    /// <b>Four requests, named one by one — ADR-342 §5.5.</b> A connector has the edit tier and never administers, and a
    /// form's routes sit under <c>/admin</c> by history rather than because making one is administration: <c>create_form</c>
    /// and <c>update_form</c> are edit tools, were offered to a connector and refused by the address (seen with ChatGPT's
    /// desktop app, 2026-12-27). Everything else under <c>/admin</c> — sharing a form, its inbox and reports included — stays
    /// closed, and the caller's own privileges are checked by the route as for anybody.
    /// </remarks>
    /// <param name="method">The inner request's method.</param>
    /// <param name="path">Its path.</param>
    /// <returns>Whether it is one of them.</returns>
    public static bool IsAnEditToolsRequest(string method, string? path)
    {
        const string Forms = "/admin/forms";

        if (path is null || !path.StartsWith(Forms, StringComparison.Ordinal))
        {
            return false;
        }

        if (path.Length == Forms.Length)
        {
            return method == "POST";
        }

        string[] parts = path[Forms.Length..].Split('/');

        return parts is ["", { Length: 32 } id, ..] && id.All(char.IsAsciiHexDigit)
            && (parts, method) is ([_, _], "GET") or ([_, _, "model"], "PUT") or ([_, _, "publish"], "POST");
    }

    private RequestDelegate? _pipeline;

    /// <summary>Holds the pipeline; called once, while the server composes it.</summary>
    /// <param name="next">The rest of the pipeline.</param>
    /// <returns><paramref name="next"/>, unchanged, so the capture adds nothing to a request's path.</returns>
    public RequestDelegate Capture(RequestDelegate next)
    {
        _pipeline = next;

        return next;
    }

    /// <summary>The pipeline, or null before the server has composed it.</summary>
    public RequestDelegate? Pipeline => _pipeline;
}

/// <summary>
/// Sends an MCP tool's request through <see cref="McpPipeline"/> as the caller of the <c>/mcp</c> request that asked —
/// the same <c>Authorization</c> header, client address, <c>Host</c>, scheme and TLS connection — in process.
/// </summary>
/// <remarks>
/// <para>
/// <b>Authority by construction.</b> The inner request is authenticated, tenant-routed, admitted, governed and answered
/// by the same middleware and the same endpoint as any other request, so a tool cannot do what its REST call could not
/// (ADR-341 §5.4). Nothing about the caller is passed in other than what a request carries.
/// </para>
/// <para>
/// <b>Not forwarded:</b> cookies (a browser session is not a credential for an AI client — §5.3), <c>Origin</c>,
/// <c>Referer</c>, <c>X-Forwarded-*</c> (the client address is given resolved), and <c>Accept-Encoding</c>.
/// </para>
/// </remarks>
internal sealed class InProcessRest : IRestDispatcher
{
    private readonly HttpContext _outer;
    private readonly RequestDelegate _pipeline;
    private readonly TimeSpan _timeout;
    private readonly int _ceiling;
    private readonly RequestPrincipal? _actingAs;
    private readonly string _agent;
    private readonly bool _synchronising;

    /// <summary>Most bytes of one answer kept — ADR-341 §5.3.</summary>
    public const int AnswerCeiling = 4 * 1024 * 1024;

    /// <summary>How long one inner request may take — ADR-341 §5.3.</summary>
    public static readonly TimeSpan CallTimeout = TimeSpan.FromSeconds(60);

    /// <summary>Creates a dispatcher for one <c>/mcp</c> request.</summary>
    /// <param name="outer">The <c>/mcp</c> request.</param>
    /// <param name="pipeline">The server's pipeline.</param>
    /// <param name="timeout">How long each inner request may take, or null for <see cref="CallTimeout"/>.</param>
    /// <param name="ceiling">Most bytes kept of an answer, or null for <see cref="AnswerCeiling"/>.</param>
    public InProcessRest(HttpContext outer, RequestDelegate pipeline, TimeSpan? timeout = null, int? ceiling = null)
        : this(outer, pipeline, timeout, ceiling, null, "Graticula-MCP")
    {
    }

    /// <summary>
    /// Creates a dispatcher for work this server does by itself as one of its members, a collaboration's synchronisation
    /// (ADR-372 §5.6): the same pipeline, with the member the work was set up by in place of a token.
    /// </summary>
    /// <param name="outer">A context with the services and the server's address.</param>
    /// <param name="pipeline">The server's pipeline.</param>
    /// <param name="timeout">How long each request may take, or null for <see cref="CallTimeout"/>.</param>
    /// <param name="ceiling">Most bytes kept of an answer, or null for <see cref="AnswerCeiling"/>.</param>
    /// <param name="actingAs">Whose rights every request has; null for the outer request's own token.</param>
    /// <param name="agent">What the requests call themselves in the log.</param>
    /// <param name="synchronising">Whether the work is a collaboration's, which may write what only its synchronisation writes.</param>
    public InProcessRest(
        HttpContext outer, RequestDelegate pipeline, TimeSpan? timeout, int? ceiling, RequestPrincipal? actingAs, string agent,
        bool synchronising = true)
    {
        ArgumentNullException.ThrowIfNull(outer);
        ArgumentNullException.ThrowIfNull(pipeline);

        _outer = outer;
        _pipeline = pipeline;
        _timeout = timeout ?? CallTimeout;
        _ceiling = ceiling ?? AnswerCeiling;
        _actingAs = actingAs;
        _agent = agent;
        _synchronising = synchronising;
    }

    /// <inheritdoc/>
    public async Task<RestAnswer> SendAsync(RestRequest request, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(request);

        (byte[] body, string? contentType) = Body(request);

        IHeaderDictionary headers = new HeaderDictionary()
        {
            ["Host"] = _outer.Request.Host.Value ?? "localhost",
            ["Accept"] = "application/json",
            ["User-Agent"] = _agent,
            ["Content-Length"] = body.Length.ToString(System.Globalization.CultureInfo.InvariantCulture),
        };

        if (contentType is not null)
        {
            headers.ContentType = contentType;
        }

        if (_outer.Request.Headers.Authorization.ToString() is { Length: > 0 } authorization
            && authorization.StartsWith("Bearer ", StringComparison.Ordinal))
        {
            headers.Authorization = authorization;
        }

        HttpRequestFeature requestFeature = new()
        {
            Protocol = "HTTP/1.1",
            Method = request.Method,
            Scheme = _outer.Request.Scheme,
            PathBase = string.Empty,
            // Kestrel hands the pipeline the decoded path and keeps the raw one in RawTarget; a task or service whose name has a
            // space reaches here escaped segment by segment, and left escaped it would be looked for with a literal "%20".
            // Decoded per segment, and an escaped slash stays "%2F" as Kestrel leaves it, so a segment never becomes two.
            Path = Decoded(request.Path),
            QueryString = Query(request.Query).Value ?? string.Empty,
            RawTarget = request.Path + Query(request.Query).Value,
            Headers = headers,
            Body = new MemoryStream(body, writable: false),
        };

        using CancellationTokenSource deadline = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        deadline.CancelAfter(_timeout);

        using CapturedResponse response = new(_ceiling);
        FeatureCollection features = new();
        features.Set<IHttpRequestFeature>(requestFeature);

        // Without it a minimal API endpoint reads every body as empty and refuses a required one 400 — found by the first
        // create_member, whose JSON body arrived as nothing while applyEdits' form arrived whole.
        features.Set<IHttpRequestBodyDetectionFeature>(new BodyDetection(body.Length > 0));
        features.Set<IHttpResponseFeature>(response);
        features.Set<IHttpResponseBodyFeature>(response);
        features.Set<IHttpRequestLifetimeFeature>(new HttpRequestLifetimeFeature { RequestAborted = deadline.Token });
        features.Set<IHttpRequestIdentifierFeature>(new HttpRequestIdentifierFeature());
        features.Set<IHttpConnectionFeature>(new HttpConnectionFeature
        {
            ConnectionId = _outer.Connection.Id + ":mcp",
            RemoteIpAddress = CallerAddress.Of(_outer) ?? _outer.Connection.RemoteIpAddress ?? IPAddress.Loopback,
            RemotePort = _outer.Connection.RemotePort,
            LocalIpAddress = _outer.Connection.LocalIpAddress,
            LocalPort = _outer.Connection.LocalPort,
        });

        if (_outer.Features.Get<ITlsConnectionFeature>() is { } tls)
        {
            features.Set(tls);
        }

        await using AsyncServiceScope scope = _outer.RequestServices.GetRequiredService<IServiceScopeFactory>().CreateAsyncScope();
        DefaultHttpContext inner = new(features) { RequestServices = scope.ServiceProvider };

        if (_actingAs is null)
        {
            inner.Items[McpPipeline.InnerKey] = true;
        }
        else
        {
            inner.Items[Authentication.ActingKey] = _actingAs;

            if (_synchronising)
            {
                inner.Items[Authentication.SynchronisingKey] = true;
            }
        }

        try
        {
            await _pipeline(inner).ConfigureAwait(false);
            await response.CompleteAsync().ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (deadline.IsCancellationRequested && !cancellationToken.IsCancellationRequested)
        {
            return Refusal(504, $"The server did not answer {request.Method} {request.Path} within {_timeout.TotalSeconds:0} seconds.");
        }
        catch (Exception failed) when (failed is not OperationCanceledException)
        {
            // The exception handler is inside the pipeline and answers almost everything; what reaches here failed in front
            // of it. Its text is not sent: it may name internals, and the server's own log has it.
            return Refusal(500, $"The server failed answering {request.Method} {request.Path}; its log has the reason.");
        }
        finally
        {
            await response.FireCompletedAsync().ConfigureAwait(false);
        }

        return new RestAnswer(response.StatusCode, response.Headers.ContentType.ToString() is { Length: > 0 } type ? type : null,
            response.Captured, response.Truncated);
    }

    private static RestAnswer Refusal(int status, string message) =>
        new(status, "application/json", Encoding.UTF8.GetBytes(System.Text.Json.JsonSerializer.Serialize(
            new { error = new { code = status, message, details = Array.Empty<string>() } })));

    /// <summary>A path decoded the way Kestrel decodes a request line: every escape but the slash's.</summary>
    /// <param name="path">The path as the tool escaped it.</param>
    /// <returns>The decoded path.</returns>
    internal static string Decoded(string path) =>
        string.Join('/', path.Split('/').Select(segment => Uri.UnescapeDataString(segment).Replace("/", "%2F", StringComparison.Ordinal)));

    private static QueryString Query(IReadOnlyDictionary<string, string>? query) =>
        query is null || query.Count == 0
            ? QueryString.Empty
            : QueryString.Create(query.Select(p => new KeyValuePair<string, string?>(p.Key, p.Value)));

    private static (byte[] Body, string? ContentType) Body(RestRequest request)
    {
        if (request.Json is { } json)
        {
            return (Encoding.UTF8.GetBytes(json), "application/json; charset=utf-8");
        }

        if (request.File is { } file)
        {
            using MultipartFormDataContent multipart = new("graticula-mcp-" + Guid.NewGuid().ToString("N"));

            foreach (KeyValuePair<string, string> field in request.Form ?? new Dictionary<string, string>())
            {
                multipart.Add(new StringContent(field.Value, Encoding.UTF8), field.Key);
            }

            ByteArrayContent part = new(file.Bytes);
            part.Headers.ContentType = System.Net.Http.Headers.MediaTypeHeaderValue.Parse(file.ContentType);
            multipart.Add(part, file.Field, file.FileName);

            using MemoryStream buffer = new();
            multipart.CopyTo(buffer, null, CancellationToken.None);

            return (buffer.ToArray(), multipart.Headers.ContentType!.ToString());
        }

        if (request.Form is { } form)
        {
            string encoded = string.Join('&', form.Select(p => Uri.EscapeDataString(p.Key) + "=" + Uri.EscapeDataString(p.Value)));

            return (Encoding.UTF8.GetBytes(encoded), "application/x-www-form-urlencoded");
        }

        return ([], null);
    }

    /// <summary>Whether the request has a body, as the listener says it.</summary>
    private sealed class BodyDetection(bool canHaveBody) : IHttpRequestBodyDetectionFeature
    {
        public bool CanHaveBody { get; } = canHaveBody;
    }

    /// <summary>
    /// A response held in memory, as the listener would hold one: <c>OnStarting</c> runs before the first byte,
    /// <c>OnCompleted</c> after the last, and the body is kept up to a ceiling and cut after it.
    /// </summary>
    private sealed class CapturedResponse : IHttpResponseFeature, IHttpResponseBodyFeature, IDisposable
    {
        private readonly List<(Func<object, Task> Callback, object State)> _starting = [];
        private readonly List<(Func<object, Task> Callback, object State)> _completed = [];
        private readonly CeilingStream _body;
        private PipeWriter? _writer;

        public CapturedResponse(int ceiling) => _body = new CeilingStream(this, ceiling);

        public int StatusCode { get; set; } = StatusCodes.Status200OK;

        public string? ReasonPhrase { get; set; }

        public IHeaderDictionary Headers { get; set; } = new HeaderDictionary();

        [Obsolete("Use IHttpResponseBodyFeature.Stream.")]
        public Stream Body
        {
            get => _body;
            set => throw new NotSupportedException("An MCP call's response body cannot be replaced.");
        }

        public bool HasStarted { get; private set; }

        public Stream Stream => _body;

        public PipeWriter Writer => _writer ??= PipeWriter.Create(_body, new StreamPipeWriterOptions(leaveOpen: true));

        public byte[] Captured => _body.Captured;

        public void Dispose() => _body.Dispose();

        public bool Truncated => _body.Truncated;

        public void OnStarting(Func<object, Task> callback, object state)
        {
            if (HasStarted)
            {
                throw new InvalidOperationException("The response has already started.");
            }

            _starting.Add((callback, state));
        }

        public void OnCompleted(Func<object, Task> callback, object state) => _completed.Add((callback, state));

        public void DisableBuffering()
        {
        }

        public Task StartAsync(CancellationToken cancellationToken = default) => StartedAsync();

        public Task SendFileAsync(string path, long offset, long? count, CancellationToken cancellationToken = default) =>
            SendFileFallback.SendFileAsync(_body, path, offset, count, cancellationToken);

        public async Task CompleteAsync()
        {
            if (_writer is not null)
            {
                await _writer.FlushAsync().ConfigureAwait(false);
            }

            await StartedAsync().ConfigureAwait(false);
        }

        public async Task StartedAsync()
        {
            if (HasStarted)
            {
                return;
            }

            // Last registered runs first, as the listener runs them.
            for (int i = _starting.Count - 1; i >= 0; i--)
            {
                await _starting[i].Callback(_starting[i].State).ConfigureAwait(false);
            }

            HasStarted = true;
        }

        public async Task FireCompletedAsync()
        {
            for (int i = _completed.Count - 1; i >= 0; i--)
            {
                try
                {
                    await _completed[i].Callback(_completed[i].State).ConfigureAwait(false);
                }
                catch (Exception failed) when (failed is not OutOfMemoryException)
                {
                    // A completion callback's failure is the listener's to swallow too: the answer has been given.
                }
            }

            _completed.Clear();
        }
    }

    /// <summary>A write-only stream that starts the response on its first write and keeps at most a ceiling of bytes.</summary>
    private sealed class CeilingStream(CapturedResponse owner, int ceiling) : Stream
    {
        private readonly MemoryStream _kept = new();

        public byte[] Captured => _kept.ToArray();

        public bool Truncated { get; private set; }

        public override bool CanRead => false;

        public override bool CanSeek => false;

        public override bool CanWrite => true;

        public override long Length => _kept.Length;

        public override long Position
        {
            get => _kept.Length;
            set => throw new NotSupportedException();
        }

        public override void Flush()
        {
        }

        public override Task FlushAsync(CancellationToken cancellationToken) =>
            owner.HasStarted ? Task.CompletedTask : owner.StartedAsync();

        public override int Read(byte[] buffer, int offset, int count) => throw new NotSupportedException();

        public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();

        public override void SetLength(long value) => throw new NotSupportedException();

        public override void Write(byte[] buffer, int offset, int count)
        {
            if (!owner.HasStarted)
            {
                owner.StartedAsync().GetAwaiter().GetResult();
            }

            Keep(buffer.AsSpan(offset, count));
        }

        public override async ValueTask WriteAsync(ReadOnlyMemory<byte> buffer, CancellationToken cancellationToken = default)
        {
            if (!owner.HasStarted)
            {
                await owner.StartedAsync().ConfigureAwait(false);
            }

            Keep(buffer.Span);
        }

        public override Task WriteAsync(byte[] buffer, int offset, int count, CancellationToken cancellationToken) =>
            WriteAsync(buffer.AsMemory(offset, count), cancellationToken).AsTask();

        private void Keep(ReadOnlySpan<byte> bytes)
        {
            long room = ceiling - _kept.Length;

            if (bytes.Length > room)
            {
                Truncated = true;
                bytes = bytes[..(int)Math.Max(0, room)];
            }

            _kept.Write(bytes);
        }

        protected override void Dispose(bool disposing)
        {
            // The bytes stay readable for Captured after the pipeline disposes what it wrote with: a MemoryStream's
            // ToArray works after disposal.
            if (disposing)
            {
                _kept.Dispose();
            }

            base.Dispose(disposing);
        }
    }
}
