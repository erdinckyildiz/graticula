using System;
using System.IO;
using System.Net.Http;
using System.Text;
using System.Threading;
using System.Threading.Tasks;

namespace Graticula.Mcp.Stdio;

/// <summary>
/// <c>graticula-mcp</c>: an MCP stdio server that relays to a Graticula server — ADR-341, <c>docs/mcp.md</c>.
/// </summary>
/// <remarks>
/// Configured from the environment, which is how an MCP client's <c>mcpServers</c> entry passes settings:
/// <list type="bullet">
/// <item><c>GRATICULA_URL</c> — the server, e.g. <c>https://gis.example.org</c> (required; <c>--url</c> also works).</item>
/// <item><c>GRATICULA_TOKEN</c> — a token from <c>/rest/auth/login</c> or <c>generateToken</c>; or <c>GRATICULA_TOKEN_FILE</c>
/// (or <c>--token-file</c>), a file holding it. Neither: anonymous. <b>There is no <c>--token</c> argument</b>: a
/// command line is readable by every process on the machine.</item>
/// <item><c>GRATICULA_INSECURE_TLS=1</c> — accept a certificate the operating system does not trust (a test server's
/// self-signed one). Off unless set.</item>
/// </list>
/// </remarks>
public static class Program
{
    /// <summary>Runs the relay until stdin closes.</summary>
    /// <param name="args">Arguments.</param>
    /// <returns>The exit code.</returns>
    public static async Task<int> Main(string[] args)
    {
        ArgumentNullException.ThrowIfNull(args);

        string? url = Environment.GetEnvironmentVariable("GRATICULA_URL");
        string? tokenFile = Environment.GetEnvironmentVariable("GRATICULA_TOKEN_FILE");

        for (int i = 0; i < args.Length; i++)
        {
            switch (args[i])
            {
                case "--url" when i + 1 < args.Length:
                    url = args[++i];
                    break;
                case "--token-file" when i + 1 < args.Length:
                    tokenFile = args[++i];
                    break;
                case "--help" or "-h":
                    await Console.Error.WriteLineAsync(Help).ConfigureAwait(false);
                    return 0;
                default:
                    await Console.Error.WriteLineAsync($"graticula-mcp: '{args[i]}' is not an argument this program takes.\n{Help}")
                        .ConfigureAwait(false);
                    return 2;
            }
        }

        if (string.IsNullOrWhiteSpace(url) || !Uri.TryCreate(url.TrimEnd('/') + "/mcp", UriKind.Absolute, out Uri? endpoint)
            || endpoint.Scheme is not ("https" or "http"))
        {
            await Console.Error.WriteLineAsync($"graticula-mcp: set GRATICULA_URL to the server's address, e.g. https://gis.example.org.\n{Help}")
                .ConfigureAwait(false);
            return 2;
        }

        string? token = Environment.GetEnvironmentVariable("GRATICULA_TOKEN");

        if (string.IsNullOrWhiteSpace(token) && !string.IsNullOrWhiteSpace(tokenFile))
        {
            try
            {
                token = (await File.ReadAllTextAsync(tokenFile).ConfigureAwait(false)).Trim();
            }
            catch (IOException failed)
            {
                await Console.Error.WriteLineAsync($"graticula-mcp: the token file could not be read: {failed.Message}").ConfigureAwait(false);
                return 2;
            }
            catch (UnauthorizedAccessException failed)
            {
                await Console.Error.WriteLineAsync($"graticula-mcp: the token file could not be read: {failed.Message}").ConfigureAwait(false);
                return 2;
            }
        }

        if (endpoint.Scheme == "http" && !endpoint.IsLoopback && token is not null)
        {
            await Console.Error.WriteLineAsync("graticula-mcp: refusing to send a token over plain http to another machine; use https.")
                .ConfigureAwait(false);
            return 2;
        }

        bool insecure = Environment.GetEnvironmentVariable("GRATICULA_INSECURE_TLS") == "1";

        using HttpClientHandler handler = new();

        if (insecure)
        {
            handler.ServerCertificateCustomValidationCallback = HttpClientHandler.DangerousAcceptAnyServerCertificateValidator;
        }

        using HttpClient http = new(handler) { Timeout = TimeSpan.FromMinutes(5) };
        http.DefaultRequestHeaders.UserAgent.ParseAdd("graticula-mcp/1");

        await Console.Error.WriteLineAsync(
            $"graticula-mcp: relaying to {endpoint} {(token is null ? "anonymously" : "with a token")}{(insecure ? ", certificate not checked" : string.Empty)}.")
            .ConfigureAwait(false);

        using StreamReader input = new(Console.OpenStandardInput(), new UTF8Encoding(false));
        using StreamWriter output = new(Console.OpenStandardOutput(), new UTF8Encoding(false)) { AutoFlush = false, NewLine = "\n" };
        using CancellationTokenSource stop = new();
        Console.CancelKeyPress += (_, e) =>
        {
            e.Cancel = true;
            stop.Cancel();
        };

        try
        {
            using McpRelay relay = new(http, endpoint, token, Console.Error);
            await relay.RunAsync(input, output, stop.Token).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (stop.IsCancellationRequested)
        {
        }

        return 0;
    }

    private const string Help =
        "Usage: graticula-mcp [--url https://gis.example.org] [--token-file path]\n"
        + "Environment: GRATICULA_URL, GRATICULA_TOKEN or GRATICULA_TOKEN_FILE, GRATICULA_INSECURE_TLS=1 (test servers only).\n"
        + "An MCP stdio server: launched by an MCP client, it relays each JSON-RPC line to <url>/mcp.";
}
