using System;
using System.Diagnostics;
using System.IO;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Threading;
using System.Threading.Channels;
using System.Threading.Tasks;

namespace Graticula.Host.Notebooks;

/// <summary>
/// One notebook's Python process — ADR-385 §5.3: grapy's kernel, started as a tool's runner is (<see cref="ToolSandbox"/>), behind
/// the same fence and with the same clean environment, and spoken to a line of JSON at a time.
/// </summary>
internal sealed class NotebookKernel : IAsyncDisposable
{
    // The longest line read: a cell's data is bounded in the process, and this bounds what a process that does not keep to it may send.
    private const int LongestLine = 24 * 1024 * 1024;

    private readonly Process _process;
    private readonly Channel<JsonObject> _said = Channel.CreateBounded<JsonObject>(new BoundedChannelOptions(256) { SingleReader = true, SingleWriter = true });
    private readonly SemaphoreSlim _writing = new(1, 1);
    private readonly StringBuilder _errors = new();
    private readonly Task _reading;

    private NotebookKernel(Process process)
    {
        _process = process;
        _reading = Task.Run(ReadAsync);
    }

    /// <summary>What the process says, until it ends.</summary>
    public ChannelReader<JsonObject> Said => _said.Reader;

    /// <summary>The last of what the process wrote to its error stream.</summary>
    public string Errors
    {
        get
        {
            lock (_errors)
            {
                return _errors.ToString().Trim();
            }
        }
    }

    /// <summary>Starts one over a directory made for it.</summary>
    public static async Task<NotebookKernel> StartAsync(string directory, ToolSettings tools, NotebookSettings settings, CancellationToken cancellation)
    {
        Directory.CreateDirectory(directory);
        JsonObject limits = ToolSandbox.Limits(tools);
        limits["cpu"] = settings.CpuSeconds;
        await File.WriteAllTextAsync(Path.Combine(directory, "run.json"), new JsonObject { ["limits"] = limits }.ToJsonString(), cancellation).ConfigureAwait(false);

        ProcessStartInfo start = ToolSandbox.StartInfo(directory, tools, "_kernel");
        start.RedirectStandardInput = true;
        start.StandardInputEncoding = start.StandardOutputEncoding = start.StandardErrorEncoding = new UTF8Encoding(false);
        Process process = new() { StartInfo = start };
        process.Start();

        NotebookKernel kernel = new(process);
        process.ErrorDataReceived += (_, e) =>
        {
            if (e.Data is { } line)
            {
                lock (kernel._errors)
                {
                    kernel._errors.AppendLine(line.Length > 1000 ? line[..1000] : line);

                    if (kernel._errors.Length > 4000)
                    {
                        kernel._errors.Remove(0, kernel._errors.Length - 4000);
                    }
                }
            }
        };
        process.BeginErrorReadLine();
        return kernel;
    }

    /// <summary>Sends the process a line.</summary>
    public async Task SendAsync(JsonObject message, CancellationToken cancellation)
    {
        await _writing.WaitAsync(cancellation).ConfigureAwait(false);

        try
        {
            await _process.StandardInput.WriteLineAsync(message.ToJsonString().AsMemory(), cancellation).ConfigureAwait(false);
            await _process.StandardInput.FlushAsync(cancellation).ConfigureAwait(false);
        }
        catch (IOException)
        {
            // The process has ended; whoever reads what it says is told so.
        }
        finally
        {
            _writing.Release();
        }
    }

    private async Task ReadAsync()
    {
        char[] buffer = new char[64 * 1024];
        StringBuilder line = new();

        try
        {
            int read;

            while ((read = await _process.StandardOutput.ReadAsync(buffer).ConfigureAwait(false)) > 0)
            {
                int from = 0;

                for (int i = 0; i < read; i++)
                {
                    if (buffer[i] != '\n')
                    {
                        continue;
                    }

                    line.Append(buffer, from, i - from);
                    from = i + 1;

                    if (Parsed(line.ToString()) is { } message)
                    {
                        await _said.Writer.WriteAsync(message).ConfigureAwait(false);
                    }

                    line.Clear();
                }

                line.Append(buffer, from, read - from);

                if (line.Length > LongestLine)
                {
                    break;
                }
            }
        }
        catch (Exception ended) when (ended is IOException or ObjectDisposedException or InvalidOperationException or ChannelClosedException)
        {
            // The process was ended.
        }

        _said.Writer.TryComplete();
    }

    private static JsonObject? Parsed(string line)
    {
        try
        {
            return JsonNode.Parse(line) as JsonObject;
        }
        catch (JsonException)
        {
            return null;
        }
    }

    /// <inheritdoc/>
    public async ValueTask DisposeAsync()
    {
        _said.Writer.TryComplete();

        try
        {
            _process.Kill(entireProcessTree: true);
        }
        catch (InvalidOperationException)
        {
            // It ended by itself.
        }

        await _process.WaitForExitAsync(CancellationToken.None).ConfigureAwait(false);
        await _reading.ConfigureAwait(false);
        _process.Dispose();
        _writing.Dispose();
    }
}
