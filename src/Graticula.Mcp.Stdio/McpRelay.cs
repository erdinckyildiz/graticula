using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Text;
using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Threading;
using System.Threading.Tasks;

namespace Graticula.Mcp.Stdio;

/// <summary>
/// Relays MCP's stdio transport to a Graticula server's Streamable HTTP endpoint — ADR-341 §5.1.
/// </summary>
/// <remarks>
/// <para>
/// One JSON-RPC message per line in; each is POSTed to <c>/mcp</c> with <c>Authorization: Bearer</c>; each answer goes out
/// as one line. A notification's 202 writes nothing. A refusal the server answers at the HTTP level (401, 403, 404 when MCP
/// is off) is written as a JSON-RPC error carrying the request's id, so the client can match it to what it asked.
/// </para>
/// <para>
/// <b>Nothing but MCP on stdout</b>, as the transport requires; what a person needs to read goes to stderr. <b>The token
/// is never written anywhere.</b>
/// </para>
/// </remarks>
public sealed class McpRelay : IDisposable
{
    /// <summary>Requests in flight at once; a client that sends more waits for one to finish.</summary>
    public const int MostInFlight = 8;

    private static readonly JsonSerializerOptions Wire = new() { Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping };

    private readonly HttpMessageInvoker _http;
    private readonly Uri _endpoint;
    private readonly string? _token;
    private readonly TextWriter _log;
    private readonly SemaphoreSlim _write = new(1, 1);
    private readonly SemaphoreSlim _flight = new(MostInFlight, MostInFlight);
    private string? _revision;

    /// <summary>Where a message of 2026-07-28 or later, which has no session, names its revision.</summary>
    private const string RevisionKey = "io.modelcontextprotocol/protocolVersion";

    /// <summary>Creates a relay.</summary>
    /// <param name="http">What sends the requests.</param>
    /// <param name="endpoint">The server's <c>/mcp</c>.</param>
    /// <param name="token">The bearer token, or null to be anonymous.</param>
    /// <param name="log">Where a person's messages go — stderr.</param>
    public McpRelay(HttpMessageInvoker http, Uri endpoint, string? token, TextWriter log)
    {
        ArgumentNullException.ThrowIfNull(http);
        ArgumentNullException.ThrowIfNull(endpoint);
        ArgumentNullException.ThrowIfNull(log);

        _http = http;
        _endpoint = endpoint;
        _token = string.IsNullOrWhiteSpace(token) ? null : token.Trim();
        _log = log;
    }

    /// <inheritdoc/>
    public void Dispose()
    {
        _write.Dispose();
        _flight.Dispose();
    }

    /// <summary>Relays until the input ends, then waits for every answer in flight.</summary>
    /// <param name="input">stdin.</param>
    /// <param name="output">stdout.</param>
    /// <param name="cancellationToken">Cancellation.</param>
    /// <returns>The task.</returns>
    public async Task RunAsync(TextReader input, TextWriter output, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(input);
        ArgumentNullException.ThrowIfNull(output);

        List<Task> inFlight = [];

        while (await input.ReadLineAsync(cancellationToken).ConfigureAwait(false) is { } line)
        {
            if (string.IsNullOrWhiteSpace(line))
            {
                continue;
            }

            JsonNode? message;

            try
            {
                message = JsonNode.Parse(line);
            }
            catch (JsonException)
            {
                await WriteAsync(output, Error(null, -32700, "The line is not JSON."), cancellationToken).ConfigureAwait(false);
                continue;
            }

            // initialize is answered before anything else is sent, so the revision it settles is known to what follows.
            if (message is JsonObject { } o && o["method"]?.ToString() == "initialize")
            {
                await RelayAsync(line, message, output, cancellationToken).ConfigureAwait(false);
                continue;
            }

            await _flight.WaitAsync(cancellationToken).ConfigureAwait(false);
            inFlight.RemoveAll(t => t.IsCompleted);
            inFlight.Add(Task.Run(async () =>
            {
                try
                {
                    await RelayAsync(line, message, output, cancellationToken).ConfigureAwait(false);
                }
                finally
                {
                    _flight.Release();
                }
            }, cancellationToken));
        }

        await Task.WhenAll(inFlight).ConfigureAwait(false);
    }

    private async Task RelayAsync(string line, JsonNode? message, TextWriter output, CancellationToken cancellationToken)
    {
        JsonNode? id = message is JsonObject o && o.ContainsKey("id") ? o["id"]?.DeepClone() : null;
        bool expectsAnswer = message is JsonObject r && r.ContainsKey("id") && r.ContainsKey("method");

        using HttpRequestMessage request = new(HttpMethod.Post, _endpoint)
        {
            Content = new StringContent(line, Encoding.UTF8, "application/json"),
        };

        request.Headers.Accept.Add(new MediaTypeWithQualityHeaderValue("application/json"));
        request.Headers.Accept.Add(new MediaTypeWithQualityHeaderValue("text/event-stream"));

        if (_token is not null)
        {
            request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", _token);
        }

        Describe(request.Headers, message);

        HttpResponseMessage response;

        try
        {
            response = await _http.SendAsync(request, cancellationToken).ConfigureAwait(false);
        }
        catch (HttpRequestException unreachable)
        {
            await _log.WriteLineAsync($"graticula-mcp: {_endpoint} could not be reached: {unreachable.Message}").ConfigureAwait(false);

            if (expectsAnswer)
            {
                await WriteAsync(output, Error(id, -32603, $"The Graticula server at {_endpoint.GetLeftPart(UriPartial.Authority)} could not be reached."),
                    cancellationToken).ConfigureAwait(false);
            }

            return;
        }

        using (response)
        {
            if (response.StatusCode == HttpStatusCode.Accepted)
            {
                return;
            }

            string body = await response.Content.ReadAsStringAsync(cancellationToken).ConfigureAwait(false);
            string? type = response.Content.Headers.ContentType?.MediaType;

            if (type == "text/event-stream")
            {
                foreach (string data in Events(body))
                {
                    await AnswerAsync(data, id, expectsAnswer, response.StatusCode, output, cancellationToken).ConfigureAwait(false);
                }

                return;
            }

            await AnswerAsync(body, id, expectsAnswer, response.StatusCode, output, cancellationToken).ConfigureAwait(false);
        }
    }

    /// <summary>
    /// The headers Streamable HTTP asks for beside the body. stdio has no headers, so the client could not send them and
    /// this relay writes them from the message.
    /// </summary>
    /// <remarks>
    /// A message that names its own revision (2026-07-28) also needs its method, and what it calls, as headers; without
    /// them the server refuses it. One that names none belongs to the session <c>initialize</c> settled.
    /// </remarks>
    private void Describe(HttpRequestHeaders headers, JsonNode? message)
    {
        JsonObject? body = message as JsonObject;
        JsonObject? parameters = body?["params"] as JsonObject;

        if (Text((parameters?["_meta"] as JsonObject)?[RevisionKey]) is not { } revision)
        {
            if (_revision is not null)
            {
                headers.TryAddWithoutValidation("MCP-Protocol-Version", _revision);
            }

            return;
        }

        string? method = Text(body!["method"]);
        string? name = method switch
        {
            "tools/call" or "prompts/get" => Text(parameters!["name"]),
            "resources/read" => Text(parameters!["uri"]),
            _ => null,
        };

        Add("MCP-Protocol-Version", revision);
        Add("Mcp-Method", method);
        Add("Mcp-Name", name);

        // A value a header cannot carry is left out, and the server's refusal says which one is missing.
        void Add(string header, string? value)
        {
            if (!string.IsNullOrEmpty(value) && value.All(c => c is >= ' ' and <= '~'))
            {
                headers.TryAddWithoutValidation(header, value);
            }
        }

        static string? Text(JsonNode? node) => node is JsonValue v && v.TryGetValue(out string? text) ? text : null;
    }

    private async Task AnswerAsync(
        string body, JsonNode? id, bool expectsAnswer, HttpStatusCode status, TextWriter output, CancellationToken cancellationToken)
    {
        JsonObject? answer = null;

        try
        {
            answer = JsonNode.Parse(body) as JsonObject;
        }
        catch (JsonException)
        {
        }

        if (answer is not null && answer["result"] is JsonObject result && result["protocolVersion"] is JsonValue revision
            && revision.TryGetValue(out string? negotiated))
        {
            _revision = negotiated;
        }

        if ((int)status >= 400)
        {
            string reason = answer?["error"]?["message"]?.ToString() ?? $"The Graticula server answered HTTP {(int)status}.";
            await _log.WriteLineAsync($"graticula-mcp: HTTP {(int)status}: {reason}").ConfigureAwait(false);

            if (!expectsAnswer)
            {
                return;
            }

            // The server's HTTP-level refusals carry no id (it could not, or would not, read one); this relay knows it.
            int code = answer?["error"]?["code"] is JsonValue c && c.TryGetValue(out int named) ? named : -32603;
            JsonObject refusal = Error(id, code, reason);

            // What the server says beside the words: for a revision it does not speak, the ones it does.
            if (answer?["error"]?["data"] is { } data)
            {
                refusal["error"]!["data"] = data.DeepClone();
            }

            await WriteAsync(output, refusal, cancellationToken).ConfigureAwait(false);

            return;
        }

        if (answer is null)
        {
            if (expectsAnswer)
            {
                await WriteAsync(output, Error(id, -32603, "The Graticula server's answer was not JSON."), cancellationToken).ConfigureAwait(false);
            }

            return;
        }

        await WriteAsync(output, answer, cancellationToken).ConfigureAwait(false);
    }

    private static IEnumerable<string> Events(string stream)
    {
        StringBuilder data = new();

        foreach (string raw in stream.Split('\n'))
        {
            string line = raw.TrimEnd('\r');

            if (line.Length == 0)
            {
                if (data.Length > 0)
                {
                    yield return data.ToString();
                    data.Clear();
                }

                continue;
            }

            if (line.StartsWith("data:", StringComparison.Ordinal))
            {
                if (data.Length > 0)
                {
                    data.Append('\n');
                }

                data.Append(line.AsSpan(5).TrimStart(' '));
            }
        }

        if (data.Length > 0)
        {
            yield return data.ToString();
        }
    }

    private async Task WriteAsync(TextWriter output, JsonNode message, CancellationToken cancellationToken)
    {
        // Compact JSON has no newline in it, which is the transport's one rule about a message's shape.
        string line = message.ToJsonString(Wire);

        await _write.WaitAsync(cancellationToken).ConfigureAwait(false);

        try
        {
            await output.WriteLineAsync(line).ConfigureAwait(false);
            await output.FlushAsync(cancellationToken).ConfigureAwait(false);
        }
        finally
        {
            _write.Release();
        }
    }

    private static JsonObject Error(JsonNode? id, int code, string message) => new()
    {
        ["jsonrpc"] = "2.0",
        ["id"] = id?.DeepClone(),
        ["error"] = new JsonObject { ["code"] = code, ["message"] = message },
    };
}
