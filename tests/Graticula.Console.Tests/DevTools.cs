using System;
using System.Diagnostics;
using System.IO;
using System.Net.Http;
using System.Net.WebSockets;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;

namespace Graticula.Console.Tests;

/// <summary>
/// A headless Chrome, and the three things this suite asks of one.
/// </summary>
/// <remarks>
/// <para>
/// <b>Launch, navigate, evaluate.</b> That is the whole surface, and it is why
/// there is no package here: Chrome exposes the DevTools Protocol over a plain
/// WebSocket, request and response are JSON with a matching <c>id</c>, and
/// <see cref="ClientWebSocket"/> ships with the framework. What a browser
/// automation library adds on top — selector engines, auto-waiting, a second and
/// third browser — this suite does not use.
/// </para>
/// <para>
/// <b>One browser per test, deliberately.</b> Launching costs a few hundred
/// milliseconds and buys a clean <c>sessionStorage</c> and no cookies, which two
/// of these tests are entirely about: the difference between a token session and
/// a cookie-only one is invisible if a previous test left either behind.
/// </para>
/// <para>
/// <b>The port is chosen by Chrome, not by us.</b> <c>--remote-debugging-port=0</c>
/// makes it pick a free one and write it to <c>DevToolsActivePort</c> in the
/// profile directory. A fixed port is a suite that fails when a developer has a
/// debugger open, which is a failure about the machine.
/// </para>
/// </remarks>
public sealed class DevTools : IAsyncDisposable
{
    /// <summary>Where Chrome is, when it is not somewhere this class guesses.</summary>
    public const string ChromeVariable = "GRATICULA_TEST_CHROME";

    private readonly Process _chrome;
    private readonly ClientWebSocket _socket;
    private readonly string _profile;
    private readonly byte[] _buffer = new byte[1 << 20];
    private int _nextId;
    private bool _closed;
    private readonly Stopwatch _age;

    private DevTools(Process chrome, ClientWebSocket socket, string profile, Stopwatch age)
    {
        _chrome = chrome;
        _socket = socket;
        _profile = profile;
        _age = age;
    }

    /// <summary>How long ago this browser's process was started.</summary>
    /// <remarks>
    /// Read by the warm-up, which waits out the window in which Chrome rebuilds its certificate
    /// verifier and discards whatever is in flight — [D-173](../../docs/architecture-debt.md).
    /// </remarks>
    public TimeSpan Age => _age.Elapsed;

    /// <summary>
    /// Finds Chrome, or explains what to set.
    /// </summary>
    /// <returns>An executable path.</returns>
    /// <remarks>
    /// <b>This throws rather than returning null, and the suite fails rather than
    /// skipping</b> — the same rule <c>PostgresFixture</c> states for a database.
    /// A console suite that goes green because no browser was found reports that
    /// the console behaves, which is the one thing it exists to check.
    /// </remarks>
    public static string FindChrome()
    {
        if (Environment.GetEnvironmentVariable(ChromeVariable) is { Length: > 0 } named)
        {
            if (!File.Exists(named))
            {
                throw new FileNotFoundException(
                    $"{ChromeVariable} is set to '{named}' and there is nothing there.", named);
            }

            return named;
        }

        string[] candidates = RuntimeInformation.IsOSPlatform(OSPlatform.Windows)
            ? new[]
            {
                @"C:\Program Files\Google\Chrome\Application\chrome.exe",
                @"C:\Program Files (x86)\Google\Chrome\Application\chrome.exe",
                Path.Combine(
                    Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
                    @"Google\Chrome\Application\chrome.exe"),
                @"C:\Program Files (x86)\Microsoft\Edge\Application\msedge.exe",
            }
            : RuntimeInformation.IsOSPlatform(OSPlatform.OSX)
                ? new[] { "/Applications/Google Chrome.app/Contents/MacOS/Google Chrome" }
                : new[]
                {
                    "/usr/bin/google-chrome",
                    "/usr/bin/google-chrome-stable",
                    "/usr/bin/chromium-browser",
                    "/usr/bin/chromium",
                };

        foreach (string candidate in candidates)
        {
            if (File.Exists(candidate))
            {
                return candidate;
            }
        }

        throw new FileNotFoundException(
            "No Chrome or Chromium was found, so these tests FAIL rather than skip. Install one, "
            + $"or set {ChromeVariable} to its executable. They drive the operator console in a "
            + "real browser; passing them without one would assert that the console behaves.");
    }

    /// <summary>Starts a browser and attaches to its first tab.</summary>
    /// <returns>The connection.</returns>
    public static async Task<DevTools> LaunchAsync()
    {
        string chrome = FindChrome();

        string profile = Path.Combine(
            Path.GetTempPath(), "graticula-console-" + Guid.NewGuid().ToString("n"));

        Directory.CreateDirectory(profile);

        ProcessStartInfo start = new(chrome)
        {
            UseShellExecute = false,
            RedirectStandardError = true,
            RedirectStandardOutput = true,
        };

        foreach (string argument in new[]
        {
            "--headless=new",
            "--disable-gpu",

            // <b>WebGL in software — ADR-269, 2026-11-05.</b> With the GPU off, Chrome gives a page WebGL only through
            // SwiftShader and, since version 125, only when asked: the scene viewer's SceneView never became ready, and
            // its tests waited on a page that could not draw. Nothing 2D uses WebGL here (OpenLayers draws on canvas).
            "--enable-unsafe-swiftshader",
            "--no-first-run",

            // A form that names no language speaks the browser's (ADR-300 §5.12, 2026-11-16); the suite's assertions are
            // in English, so the browser is English whatever the machine running it says.
            "--lang=en-US",
            "--no-default-browser-check",
            "--disable-extensions",

            // <b>No background traffic to Google — D-173, 2026-09-11.</b> A fresh profile talks
            // to half a dozen Google hosts in its first hundred milliseconds, and some of what
            // comes back makes Chrome rebuild its certificate verifier, which abandons every
            // request in flight with ERR_CERT_VERIFIER_CHANGED. Measured on this machine,
            // three launches each: the verifier was rebuilt twice at start — around 300–600 ms
            // and again at 680–1,030 ms — and with these two flags only the first wave was left,
            // never later than 639 ms. They are Puppeteer's own defaults, for the same reason.
            "--disable-background-networking",
            "--disable-component-update",

            // ADR-014 generates a self-signed certificate on start, so a browser
            // that validated the chain could never reach a development server.
            // Accepted here and nowhere else, exactly as ArcGisClient does it.
            "--ignore-certificate-errors",

            // Chrome picks the port and tells us; see the remarks.
            "--remote-debugging-port=0",
            "--user-data-dir=" + profile,

            // A fixed window, because these tests read computed styles and the
            // console's layout is responsive. A suite whose answer depends on the
            // developer's monitor is not an answer.
            "--window-size=1440,1180",
            "about:blank",
        })
        {
            start.ArgumentList.Add(argument);
        }

        /*
          <b>The browser's own account of the wire, when somebody asks for it —
          [D-173](../../docs/architecture-debt.md).</b> That row has narrowed *one test fails per
          CI run, never the same one* to a single shape: a same-origin asset fires `error`, the
          server's log records **200** for it, a re-fetch seconds later returns the full bytes, and
          the browser's timing entry reads `0B transferred / 0B decoded` with an **empty**
          `nextHopProtocol` while every sibling on the same page reads `h2`.

          <b>Empty is what a failed request reads, so the cheap explanations are finished.</b> Not
          the cache — `decodedBodySize` is zero too. Not a navigation — one document. Not the file,
          the build or the copy — the re-fetch works. Not a stream lost while its connection dies —
          Kestrel closes those connections gracefully with no reset and no minimum-data-rate.
          What is left is what happened on the wire, and nothing in this repository could see it.

          <b>Chrome can, and it costs a flag.</b> `--log-net-log` writes every socket, every
          HTTP/2 stream, every header and every error the browser saw — including the reset codes
          that would name what killed a stream. It is off unless `GRATICULA_NET_LOG` names a
          directory, because it is megabytes per browser and this suite launches one per test.

          <b>The default capture mode, not `Everything`.</b> `Everything` adds the raw bytes and
          took **4.0 MB** for a single page load here; the default is a fraction of that and still
          carries the stream events, which is what the remaining question is about. If the answer
          ever needs the bytes, it is one flag — but paying for them on every run of a suite that
          is green on this machine is paying for evidence nobody reads.

          <b>One file per browser, named after the profile</b>, because this suite launches one
          browser per test and a shared file would interleave two page loads into an account of
          neither.
        */
        if (Environment.GetEnvironmentVariable("GRATICULA_NET_LOG") is { Length: > 0 } netLog)
        {
            Directory.CreateDirectory(netLog);

            start.ArgumentList.Add(
                "--log-net-log=" + Path.Combine(netLog, Path.GetFileName(profile) + ".json"));
        }

        Stopwatch age = Stopwatch.StartNew();

        Process process = Process.Start(start)
            ?? throw new InvalidOperationException($"'{chrome}' did not start.");

        try
        {
            int port = await ReadPortAsync(profile, process);
            string page = await FirstPageTargetAsync(port);

            ClientWebSocket socket = new();
            await socket.ConnectAsync(new Uri(page), CancellationToken.None);

            DevTools tools = new(process, socket, profile, age) { _page = page };
            await tools.CallAsync("Page.enable");
            await tools.CallAsync("Runtime.enable");
            return tools;
        }
        catch
        {
            Kill(process);
            Sweep(profile);
            throw;
        }
    }

    /// <summary>
    /// Waits for Chrome to publish the port it chose.
    /// </summary>
    /// <remarks>
    /// <para>
    /// <b>The file appears before it is complete.</b> Chrome creates
    /// <c>DevToolsActivePort</c> and then writes two lines into it, so a reader
    /// that acts on existence alone gets an empty string — which is why this
    /// requires both lines rather than one.
    /// </para>
    /// <para>
    /// <b>Thirty seconds rather than ten, and the ten was a guess</b> —
    /// [D-173](../../docs/architecture-debt.md). A CI run on 2026-08-27 failed one test of
    /// ninety-nine with *Chrome did not publish a debugging port within ten seconds*, on a
    /// runner also carrying a .NET server, a PostgreSQL and the suite itself. Waiting longer
    /// costs a fast machine nothing — the loop leaves the moment the file has two lines —
    /// and costs a genuinely broken Chrome twenty extra seconds once per run.
    /// </para>
    /// <para>
    /// <b>And the refusal says what it saw.</b> The old message named the ten seconds and
    /// nothing else, so a browser that never started and a browser that started and stayed
    /// quiet produced the same sentence. That is [D-177](../../docs/architecture-debt.md)'s
    /// rule: every step reports now.
    /// </para>
    /// </remarks>
    private static async Task<int> ReadPortAsync(string profile, Process process)
    {
        string path = Path.Combine(profile, "DevToolsActivePort");

        const int patience = 600;   // 30 seconds at 50 ms

        for (int attempt = 0; attempt < patience; attempt++)
        {
            if (process.HasExited)
            {
                throw new InvalidOperationException(
                    $"Chrome exited with {process.ExitCode} before publishing a debugging port. "
                    + await process.StandardError.ReadToEndAsync());
            }

            if (File.Exists(path))
            {
                // Chrome holds the file open; read it shared rather than exclusively.
                string text;

                try
                {
                    using FileStream stream = new(
                        path, FileMode.Open, FileAccess.Read,
                        FileShare.ReadWrite | FileShare.Delete);

                    using StreamReader reader = new(stream);
                    text = await reader.ReadToEndAsync();
                }
                catch (IOException)
                {
                    text = string.Empty;
                }

                string[] lines = text.Split('\n', StringSplitOptions.RemoveEmptyEntries);

                if (lines.Length >= 2 && int.TryParse(lines[0].Trim(), out int port))
                {
                    return port;
                }
            }

            await Task.Delay(50);
        }

        string wrote = File.Exists(path)
            ? $"'{path}' exists and holds {new FileInfo(path).Length} bytes"
            : $"'{path}' was never created";

        string said = string.Empty;

        try
        {
            said = await process.StandardError.ReadToEndAsync();
        }
        catch (InvalidOperationException)
        {
            // The stream was already consumed or the process is gone. Nothing to add.
        }

        throw new TimeoutException(
            $"Chrome did not publish a debugging port within {patience / 20} seconds. "
            + $"The process {(process.HasExited ? $"has exited with {process.ExitCode}" : "is still running")}, "
            + $"and {wrote}. "
            + (string.IsNullOrWhiteSpace(said)
                ? "It wrote nothing to stderr."
                : $"It said: {said.Trim()[..Math.Min(400, said.Trim().Length)]}"));
    }

    /// <summary>The WebSocket URL of the tab, past Chrome's own internal targets.</summary>
    private static async Task<string> FirstPageTargetAsync(int port)
    {
        using HttpClient http = new() { Timeout = TimeSpan.FromSeconds(10) };

        for (int attempt = 0; attempt < 100; attempt++)
        {
            string body = await http.GetStringAsync(new Uri($"http://127.0.0.1:{port}/json/list"));

            foreach (JsonElement target in JsonDocument.Parse(body).RootElement.EnumerateArray())
            {
                // <b>Filtered by type, because a browser has more targets than
                // tabs.</b> Even a fresh profile reports background pages and
                // service workers, and attaching to one of those gets a socket that
                // answers Page.navigate and paints nothing.
                if (target.TryGetProperty("type", out JsonElement type)
                    && string.Equals(type.GetString(), "page", StringComparison.Ordinal)
                    && target.TryGetProperty("webSocketDebuggerUrl", out JsonElement url)
                    && url.GetString() is { Length: > 0 } socket)
                {
                    return socket;
                }
            }

            await Task.Delay(50);
        }

        throw new TimeoutException("Chrome reported no page target within five seconds.");
    }

    /// <summary>Sends one protocol command and returns its result.</summary>
    /// <param name="method">The domain and method, e.g. <c>Page.navigate</c>.</param>
    /// <param name="parameters">The command's parameters, or null.</param>
    /// <returns>The <c>result</c> object.</returns>
    /// <remarks>
    /// <b>Events arrive on the same socket as replies, and are dropped here.</b>
    /// A reply carries the <c>id</c> that was sent; anything without one is an
    /// event this suite has not asked for. Reading until the id matches is the
    /// whole of the correlation this client needs, because no two calls are ever
    /// in flight — the tests run one at a time and each awaits its answer.
    /// </remarks>
    public async Task<JsonElement> CallAsync(string method, object? parameters = null)
    {
        int id = ++_nextId;

        string request = JsonSerializer.Serialize(new
        {
            id,
            method,
            @params = parameters ?? new { },
        });

        await _socket.SendAsync(
            Encoding.UTF8.GetBytes(request), WebSocketMessageType.Text, true,
            CancellationToken.None);

        // <b>One name for the number, because the message quotes it.</b> Two literals is
        // how a timeout gets tuned and the sentence explaining it starts lying — which is
        // the smaller cousin of the propagation shape D-201 itself was hiding behind.
        TimeSpan budget = TimeSpan.FromSeconds(30);

        using CancellationTokenSource deadline = new(budget);

        while (true)
        {
            string message;

            /*
              <b>[D-201](../../docs/architecture-debt.md): this deadline is where the
              suite's unexplained failure was coming from, and it used to arrive
              unrecognisable.</b> When thirty seconds pass, `ReceiveAsync` is cancelled
              mid-read and the socket surfaces it as
              `TaskCanceledException → IOException → SocketException: the I/O operation
              has been aborted`, with a stack that ends in this file and a test name that
              is simply whichever test was running. That is why the row recorded it as
              *fails in two runs of four, passes on its own, cause not known*, and why it
              appeared to move between tests: it is a property of the machine, not of the
              test it lands on.

              <b>So the exception is replaced by a sentence, not by a longer timeout.</b>
              Raising the number would hide the same event for longer. What a reader needs
              is which call went unanswered and what the two candidate causes are — the
              browser was too slow to answer in thirty seconds, or the page it is driving
              stopped answering. This client cannot tell those apart, and says so rather
              than implying the second.
            */
            try
            {
                message = await ReceiveAsync(deadline.Token);
            }
            catch (Exception failure)
                when (failure is OperationCanceledException or IOException
                      && deadline.IsCancellationRequested)
            {
                throw new TimeoutException(
                    $"Chrome did not answer `{method}` within {budget.TotalSeconds:0.###} seconds, "
                    + "so this test failed in "
                    + "the browser channel rather than in the console. Two things produce it and "
                    + "this client cannot tell them apart: the machine was too loaded for the "
                    + "browser to answer, or the page stopped answering. Check whether the suite "
                    + "was sharing the machine before reading it as a defect — D-201 is the row, "
                    + "and every previous occurrence was the first of the two. "
                    + await WhereItStoppedAsync(),
                    failure);
            }

            JsonElement frame = JsonDocument.Parse(message).RootElement;

            if (!frame.TryGetProperty("id", out JsonElement answered)
                || answered.GetInt32() != id)
            {
                // A dialog the page opened holds every navigation until somebody answers it, and nobody here does.
                if (frame.TryGetProperty("method", out JsonElement said)
                    && said.GetString()?.StartsWith("Page.javascriptDialog", StringComparison.Ordinal) == true)
                {
                    _dialog = message;
                }

                continue;
            }

            if (frame.TryGetProperty("error", out JsonElement error))
            {
                throw new InvalidOperationException($"{method} failed: {error}");
            }

            return frame.TryGetProperty("result", out JsonElement result)
                ? result.Clone()
                : default;
        }
    }

    /// <summary>The page's debugging address, for a second connection when the first goes unanswered.</summary>
    private string _page = string.Empty;

    /// <summary>The last word Chrome said about a dialog the page opened, or null.</summary>
    private string? _dialog;

    /// <summary>
    /// Tells <i>the machine was slow</i> from <i>the page stopped</i>, which the message above could not: a second
    /// connection asks the page to stop where it is and says which line that was. A page that is only waiting has no
    /// line to give, and says so.
    /// </summary>
    private async Task<string> WhereItStoppedAsync()
    {
        string dialog = _dialog is null ? "It opened no dialog. " : $"Its last dialog: {Shorten(_dialog)}. ";

        try
        {
            using CancellationTokenSource patience = new(TimeSpan.FromSeconds(8));
            using ClientWebSocket second = new();
            await second.ConnectAsync(new Uri(_page), patience.Token);

            foreach (string ask in new[] { "Debugger.enable", "Debugger.pause" })
            {
                await second.SendAsync(
                    Encoding.UTF8.GetBytes($$"""{"id":{{(ask == "Debugger.enable" ? 1 : 2)}},"method":"{{ask}}"}"""),
                    WebSocketMessageType.Text, true, patience.Token);
            }

            byte[] buffer = new byte[1 << 16];
            StringBuilder text = new();

            try
            {
                while (true)
                {
                    ValueWebSocketReceiveResult got = await second.ReceiveAsync(buffer.AsMemory(), patience.Token);
                    text.Append(Encoding.UTF8.GetString(buffer, 0, got.Count));

                    if (!got.EndOfMessage)
                    {
                        continue;
                    }

                    string whole = text.ToString();
                    text.Clear();

                    if (!whole.Contains("\"Debugger.paused\"", StringComparison.Ordinal))
                    {
                        continue;
                    }

                    StringBuilder where = new();

                    foreach (JsonElement call in JsonDocument.Parse(whole).RootElement
                        .GetProperty("params").GetProperty("callFrames").EnumerateArray())
                    {
                        JsonElement at = call.GetProperty("location");
                        where.Append(' ').Append(call.GetProperty("functionName").GetString()).Append(" (")
                            .Append(call.GetProperty("url").GetString()).Append(':')
                            .Append(at.GetProperty("lineNumber").GetInt32() + 1).Append(')');
                    }

                    return dialog + "The page was running script at:" + where;
                }
            }
            catch (OperationCanceledException)
            {
                return dialog + "Asked to stop, the page named no line in eight seconds: it was running no script.";
            }
        }
        catch (Exception failure) when (failure is WebSocketException or OperationCanceledException or IOException)
        {
            return dialog + "A second debugging connection was not answered either.";
        }
    }

    /// <summary>Reads one whole protocol message, however many frames it took.</summary>
    private async Task<string> ReceiveAsync(CancellationToken cancellation)
    {
        StringBuilder message = new();

        while (true)
        {
            ValueWebSocketReceiveResult received =
                await _socket.ReceiveAsync(_buffer.AsMemory(), cancellation);

            if (received.MessageType == WebSocketMessageType.Close)
            {
                throw new InvalidOperationException("Chrome closed the debugging socket.");
            }

            message.Append(Encoding.UTF8.GetString(_buffer, 0, received.Count));

            if (received.EndOfMessage)
            {
                return message.ToString();
            }
        }
    }

    /// <summary>Registers a script to run in every document before its own scripts do.</summary>
    /// <param name="source">The script.</param>
    /// <remarks>
    /// <b>This is how the session is planted, and why no file is written into
    /// <c>wwwroot</c>.</b> The console keeps its token in <c>sessionStorage</c>,
    /// which is per-origin and per-tab, so it cannot be planted from outside the
    /// tab — an earlier screenshot harness needed a bounce page served from the
    /// production directory to do it. This runs inside the tab, on the right
    /// origin, before <c>console.js</c> reads the key.
    /// </remarks>
    public Task PlantAsync(string source) =>
        CallAsync("Page.addScriptToEvaluateOnNewDocument", new { source });

    /// <summary>Goes to a URL and waits for the document to finish loading.</summary>
    /// <param name="url">Where to go.</param>
    public async Task NavigateAsync(string url)
    {
        await CallAsync("Page.navigate", new { url });

        // <b>Polled rather than waited on an event.</b> Correlating Page.loadEventFired
        // would mean buffering events this client deliberately discards, and the
        // console is a single-page application whose interesting state arrives
        // after the load event anyway — every caller has a condition of its own to
        // wait for, so this only needs the document to exist.
        for (int attempt = 0; attempt < 200; attempt++)
        {
            if (await EvaluateAsync<string>("document.readyState") == "complete")
            {
                return;
            }

            await Task.Delay(50);
        }

        throw new TimeoutException($"{url} did not finish loading within ten seconds.");
    }

    /// <summary>Evaluates an expression in the page and returns its value.</summary>
    /// <typeparam name="T">What the expression yields.</typeparam>
    /// <param name="expression">JavaScript.</param>
    /// <returns>The value.</returns>
    public async Task<T?> EvaluateAsync<T>(string expression)
    {
        JsonElement answer = await CallAsync("Runtime.evaluate", new
        {
            expression,
            returnByValue = true,
            awaitPromise = true,
        });

        if (answer.TryGetProperty("exceptionDetails", out JsonElement thrown))
        {
            throw new InvalidOperationException(
                $"The page threw evaluating '{Shorten(expression)}': "
                + (thrown.TryGetProperty("exception", out JsonElement exception)
                    && exception.TryGetProperty("description", out JsonElement description)
                        ? description.GetString()
                        : thrown.ToString()));
        }

        JsonElement value = answer.GetProperty("result");

        return value.TryGetProperty("value", out JsonElement got)
            ? got.Deserialize<T>()
            : default;
    }

    private static string Shorten(string expression) =>
        expression.Length <= 120 ? expression : expression[..120] + "…";

    /// <inheritdoc/>
    public async ValueTask DisposeAsync()
    {
        if (_closed)
        {
            return;
        }

        _closed = true;

        try
        {
            await CallAsync("Browser.close");
        }
        catch (Exception e) when (e is InvalidOperationException or WebSocketException
            or OperationCanceledException or JsonException)
        {
            // A browser that has already gone is the outcome this asked for.
        }

        _socket.Dispose();

        if (!_chrome.WaitForExit(5000))
        {
            Kill(_chrome);
        }

        _chrome.Dispose();
        Sweep(_profile);
    }

    private static void Kill(Process process)
    {
        try
        {
            process.Kill(entireProcessTree: true);
        }
        catch (Exception e) when (e is InvalidOperationException or NotSupportedException
            or System.ComponentModel.Win32Exception)
        {
            // Already gone.
        }
    }

    /// <summary>
    /// Removes the profile, and does not fail the test if it cannot.
    /// </summary>
    /// <remarks>
    /// A leaked profile directory is a few megabytes in the temporary directory; a
    /// test that fails because Chrome still held a lock on its cache is a false
    /// report about the console. The first is the cheaper mistake.
    /// </remarks>
    private static void Sweep(string profile)
    {
        try
        {
            Directory.Delete(profile, recursive: true);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            // Left behind; the temporary directory is swept by the operating system.
        }
    }
}
