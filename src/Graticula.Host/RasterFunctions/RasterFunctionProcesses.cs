using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Threading;
using System.Threading.Tasks;

namespace Graticula.Host.RasterFunctions;

/// <summary>What runs: a function's files at one revision, for one organization.</summary>
/// <param name="Key">What tells it from every other: two that share a process share its key.</param>
/// <param name="Name">The function's name, for a message.</param>
/// <param name="Module">Its Python file, without <c>.py</c>.</param>
/// <param name="Files">Reads its files, or answers null where it is no longer there.</param>
internal sealed record RasterFunctionProgram(string Key, string Name, string Module, Func<IReadOnlyList<(string Name, byte[] Bytes)>?> Files);

/// <summary>What a function's process answered.</summary>
/// <param name="Said">Its answer.</param>
/// <param name="Values">The values after it, or null.</param>
internal sealed record RasterFunctionAnswer(JsonObject Said, double[]? Values);

/// <summary>
/// The processes registered raster functions run in — ADR-395 §5.3: a few at once, each one function's, kept for the next window and
/// let go when nothing has asked for a minute.
/// </summary>
/// <remarks>
/// <para>
/// <b>A tool's process and a tool's fence</b> (<see cref="ToolSandbox.StartInfo"/>), except that it stays: starting Python and importing
/// numpy takes longer than a window does, and a map asks for a dozen windows. Two organizations never share one, nor two revisions.
/// </para>
/// <para>
/// <b>Threads of its own</b>, one for each process, that write and read its pipes where they stand. The parsers of a
/// <c>renderingRule</c> cannot await and wait for an answer blocked; were the answer made on the pool's threads, enough of them
/// waiting would leave none to answer them.
/// </para>
/// </remarks>
internal sealed class RasterFunctionProcesses : IDisposable
{
    /// <summary>How many run at once.</summary>
    internal const int Most = 4;

    /// <summary>How long one answer may take, the process's start included.</summary>
    internal static readonly TimeSpan Longest = TimeSpan.FromSeconds(60);

    private const int MostWaiting = 256;
    private const int LargestSaid = 1024 * 1024;

    private static readonly TimeSpan Idle = TimeSpan.FromMinutes(1);
    private static readonly TimeSpan Fair = TimeSpan.FromSeconds(2);

    private readonly object _gate = new();
    private readonly LinkedList<Ask> _waiting = [];
    private readonly List<Worker> _workers = [];
    private readonly ToolSettings _settings;
    private readonly string _folder;
    private bool _stopped;

    /// <summary>Over a server's settings.</summary>
    /// <param name="settings">How tools run here.</param>
    /// <param name="host">Where the server keeps its files.</param>
    public RasterFunctionProcesses(ToolSettings settings, HostSettings host)
        : this(settings, Path.Combine((host ?? throw new ArgumentNullException(nameof(host))).StatePath, "raster-functions"))
    {
    }

    /// <summary>Over a folder of its own.</summary>
    /// <param name="settings">How tools run here.</param>
    /// <param name="folder">Where each process gets a directory.</param>
    internal RasterFunctionProcesses(ToolSettings settings, string folder)
    {
        _settings = settings;
        _folder = folder;
        Sweep(folder);
    }

    /// <summary>Asks a function, and waits.</summary>
    /// <param name="program">The function.</param>
    /// <param name="message">The question.</param>
    /// <returns>The answer.</returns>
    public RasterFunctionAnswer Say(RasterFunctionProgram program, JsonObject message) =>
        Queue(program, message, [], 0, CancellationToken.None).GetAwaiter().GetResult();

    /// <summary>Asks a function for values.</summary>
    /// <param name="program">The function.</param>
    /// <param name="message">The question.</param>
    /// <param name="arrays">The values it is asked over.</param>
    /// <param name="cells">How many cells it is to answer.</param>
    /// <param name="cancellation">Stops the waiting, and a question nobody has begun to answer.</param>
    /// <returns>The answer.</returns>
    public Task<RasterFunctionAnswer> AskAsync(
        RasterFunctionProgram program, JsonObject message, IReadOnlyList<double[]> arrays, int cells, CancellationToken cancellation) =>
        Queue(program, message, arrays, cells, cancellation);

    private Task<RasterFunctionAnswer> Queue(
        RasterFunctionProgram program, JsonObject message, IReadOnlyList<double[]> arrays, int cells, CancellationToken cancellation)
    {
        if (_settings.Refusal is { } refusal)
        {
            throw new RasterFunctionException($"The raster function '{program.Name}' cannot run on this server. {refusal}");
        }

        cancellation.ThrowIfCancellationRequested();
        Ask ask = new(program, message, arrays, cells, cancellation);

        lock (_gate)
        {
            ObjectDisposedException.ThrowIf(_stopped, this);

            if (_waiting.Count >= MostWaiting)
            {
                throw new RasterFunctionException("Too many windows are waiting for raster functions on this server. Ask again in a moment.");
            }

            _waiting.AddLast(ask);

            // Another process while there is room for one, for a question that no free process with its function and no process
            // that is still to get its first question will take.
            int unserved = _waiting.GroupBy(a => a.Program.Key, StringComparer.Ordinal)
                .Sum(g => Math.Max(0, g.Count() - _workers.Count(w => w.Free && w.Key == g.Key)));

            if (_workers.Count < Most && unserved > _workers.Count(w => !w.Begun))
            {
                Worker worker = new(this);
                _workers.Add(worker);
                worker.Start();
            }

            Monitor.PulseAll(_gate);
        }

        return ask.Answered.Task.WaitAsync(cancellation);
    }

    /// <summary>The next question for a worker, or null when it is to end.</summary>
    private Ask? Next(Worker worker)
    {
        lock (_gate)
        {
            worker.Free = true;
            long until = Environment.TickCount64 + (long)Idle.TotalMilliseconds;

            while (!_stopped)
            {
                for (LinkedListNode<Ask>? at = _waiting.First; at is not null;)
                {
                    LinkedListNode<Ask>? after = at.Next;

                    if (at.Value.Cancellation.IsCancellationRequested)
                    {
                        at.Value.Answered.TrySetCanceled(at.Value.Cancellation);
                        _waiting.Remove(at);
                    }

                    at = after;
                }

                if (_waiting.First is { } first)
                {
                    // One it can answer with the process it has; or the first, when no free worker has that one's function and there is no
                    // room for another process, or when it has waited while others were let past it.
                    bool overdue = Environment.TickCount64 - first.Value.Since > Fair.TotalMilliseconds;
                    LinkedListNode<Ask>? mine = overdue ? null : Find(worker.Key);

                    if (mine is null && (overdue || ((worker.Key is null || _workers.Count >= Most)
                        && !_workers.Any(w => w != worker && w.Free && w.Key == first.Value.Program.Key))))
                    {
                        mine = first;
                    }

                    if (mine is not null)
                    {
                        _waiting.Remove(mine);
                        worker.Free = false;
                        worker.Begun = true;
                        return mine.Value;
                    }
                }

                long left = until - Environment.TickCount64;

                if (left <= 0)
                {
                    break;
                }

                // With somebody else's question at the head, it looks again when that one is overdue.
                Monitor.Wait(_gate, TimeSpan.FromMilliseconds(_waiting.Count > 0 ? Math.Min(left, 250) : left));
            }

            _workers.Remove(worker);
            return null;
        }
    }

    private LinkedListNode<Ask>? Find(string? key)
    {
        for (LinkedListNode<Ask>? at = key is null ? null : _waiting.First; at is not null; at = at.Next)
        {
            if (at.Value.Program.Key == key)
            {
                return at;
            }
        }

        return null;
    }

    /// <inheritdoc/>
    public void Dispose()
    {
        Worker[] ending;

        lock (_gate)
        {
            if (_stopped)
            {
                return;
            }

            _stopped = true;
            ending = [.. _workers];

            foreach (Ask ask in _waiting)
            {
                ask.Answered.TrySetException(new RasterFunctionException("The server is stopping."));
            }

            _waiting.Clear();
            Monitor.PulseAll(_gate);
        }

        foreach (Worker worker in ending)
        {
            worker.Stop();
        }
    }

    /// <summary>Directories a server that did not end by itself left behind.</summary>
    private static void Sweep(string folder)
    {
        if (!Directory.Exists(folder))
        {
            return;
        }

        foreach (string left in Directory.GetDirectories(folder))
        {
            if (Directory.GetLastWriteTimeUtc(left) < DateTime.UtcNow.AddDays(-1))
            {
                ToolboxEndpoints.TryDelete(left);
            }
        }
    }

    private sealed class Ask(
        RasterFunctionProgram program, JsonObject message, IReadOnlyList<double[]> arrays, int cells, CancellationToken cancellation)
    {
        public RasterFunctionProgram Program { get; } = program;

        public JsonObject Message { get; } = message;

        public IReadOnlyList<double[]> Arrays { get; } = arrays;

        public int Cells { get; } = cells;

        public CancellationToken Cancellation { get; } = cancellation;

        public long Since { get; } = Environment.TickCount64;

        public TaskCompletionSource<RasterFunctionAnswer> Answered { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
    }

    /// <summary>One thread, and the process it holds.</summary>
    private sealed class Worker(RasterFunctionProcesses pool)
    {
        private readonly object _held = new();
        private Running? _running;
        private bool _ended;

        /// <summary>Whether it waits for a question. Read and set under the pool's lock.</summary>
        public bool Free { get; set; }

        /// <summary>Whether it has had a question. Read and set under the pool's lock.</summary>
        public bool Begun { get; set; }

        /// <summary>The function its process has.</summary>
        public string? Key { get; private set; }

        public void Start() => new Thread(Work) { IsBackground = true, Name = "raster function" }.Start();

        public void Stop()
        {
            lock (_held)
            {
                _ended = true;
                _running?.Kill();
            }
        }

        private void Work()
        {
            while (pool.Next(this) is { } ask)
            {
                try
                {
                    ask.Answered.TrySetResult(Answer(ask));
                }
#pragma warning disable CA1031 // Whatever it is, it is the asker's to hear, and the thread goes on to the next question.
                catch (Exception e)
#pragma warning restore CA1031
                {
                    ask.Answered.TrySetException(e is RasterFunctionException ? e : e is IOException or InvalidOperationException or System.ComponentModel.Win32Exception
                        ? new RasterFunctionException($"The raster function '{ask.Program.Name}' could not be run: {e.Message}", e) : e);
                }
            }

            Let();
        }

        private RasterFunctionAnswer Answer(Ask ask)
        {
            for (int turn = 0; ; turn++)
            {
                bool used = Key == ask.Program.Key && _running is not null;

                if (!used)
                {
                    Let();
                    Running made = Running.Start(pool._settings, pool._folder, ask.Program);

                    lock (_held)
                    {
                        _running = made;

                        if (_ended)
                        {
                            made.Kill();
                        }
                    }

                    Key = ask.Program.Key;
                }

                try
                {
                    RasterFunctionAnswer answer = _running!.Ask(ask.Message, ask.Arrays, ask.Cells, ask.Program.Name);

                    if (_running.Worn)
                    {
                        Let();
                    }

                    return answer;
                }
                catch (Exception e) when (e is IOException or EndOfStreamException)
                {
                    // The process is gone. One that had answered before may have come to its limits, and gets one more turn afresh.
                    string why = _running!.WhyGone();
                    bool late = _running.Late;
                    Let();

                    if (!used || late || turn > 0)
                    {
                        throw new RasterFunctionException(late
                            ? $"The raster function '{ask.Program.Name}' took longer than {Longest.TotalSeconds:0} seconds over one window and was stopped."
                            : $"The raster function '{ask.Program.Name}' ended without an answer{why}.", e);
                    }
                }
                catch (InvalidDataException)
                {
                    // What it says is not what it was asked: nothing after this can be read either.
                    Let();
                    throw;
                }
            }
        }

        private void Let()
        {
            Running? ending;

            lock (_held)
            {
                ending = _running;
                _running = null;
            }

            Key = null;
            ending?.Dispose();
        }
    }

    /// <summary>A process with one function in it.</summary>
    private sealed class Running : IDisposable
    {
        private readonly Process _process;
        private readonly string _directory;
        private readonly int _cpuSeconds;
        private readonly Queue<string> _errors = new();
        private volatile bool _late;

        private Running(Process process, string directory, int cpuSeconds)
        {
            _process = process;
            _directory = directory;
            _cpuSeconds = cpuSeconds;
            process.ErrorDataReceived += (_, e) =>
            {
                lock (_errors)
                {
                    if (!string.IsNullOrWhiteSpace(e.Data))
                    {
                        _errors.Enqueue(e.Data);
                    }

                    while (_errors.Count > 20)
                    {
                        _errors.Dequeue();
                    }
                }
            };
        }

        /// <summary>Whether it was stopped for the time it took.</summary>
        public bool Late => _late;

        /// <summary>Whether it has used half of the processor time the fence allows a process: past all of it the system ends it.</summary>
        public bool Worn
        {
            get
            {
                try
                {
                    _process.Refresh();
                    return _process.TotalProcessorTime.TotalSeconds > _cpuSeconds / 2.0;
                }
                catch (InvalidOperationException)
                {
                    return true;
                }
            }
        }

        public static Running Start(ToolSettings settings, string folder, RasterFunctionProgram program)
        {
            IReadOnlyList<(string Name, byte[] Bytes)> files = program.Files()
                ?? throw new RasterFunctionException($"The raster function '{program.Name}' was changed or removed while it was asked. Ask again.");
            string directory = Path.Combine(folder, Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(directory);

            try
            {
                foreach ((string name, byte[] bytes) in files)
                {
                    File.WriteAllBytes(Path.Combine(directory, name), bytes);
                }

                File.WriteAllText(Path.Combine(directory, "run.json"), new JsonObject
                {
                    ["module"] = program.Module,
                    ["limits"] = ToolSandbox.Limits(settings),
                }.ToJsonString());

                ProcessStartInfo start = ToolSandbox.StartInfo(directory, settings, "_rasterfn");
                start.RedirectStandardInput = true;
                Process process = new() { StartInfo = start };
                Running running = new(process, directory, settings.CpuSeconds);

                try
                {
                    process.Start();
                    process.BeginErrorReadLine();
                    return running;
                }
                catch
                {
                    process.Dispose();
                    throw;
                }
            }
            catch
            {
                ToolboxEndpoints.TryDelete(directory);
                throw;
            }
        }

        public RasterFunctionAnswer Ask(JsonObject message, IReadOnlyList<double[]> arrays, int cells, string name)
        {
            JsonObject sent = (JsonObject)message.DeepClone();
            sent["sizes"] = new JsonArray([.. arrays.Select(a => (JsonNode)((long)a.Length * sizeof(double)))]);
            byte[] head = Encoding.UTF8.GetBytes(sent.ToJsonString());

            using Timer limit = new(_ =>
            {
                _late = true;
                Kill();
            }, null, Longest, Timeout.InfiniteTimeSpan);

            Stream to = _process.StandardInput.BaseStream, from = _process.StandardOutput.BaseStream;
            Span<byte> length = stackalloc byte[4];
            BinaryPrimitives.WriteInt32BigEndian(length, head.Length);
            to.Write(length);
            to.Write(head);

            foreach (double[] array in arrays)
            {
                to.Write(MemoryMarshal.AsBytes(array.AsSpan()));
            }

            to.Flush();
            from.ReadExactly(length);
            int size = BinaryPrimitives.ReadInt32BigEndian(length);

            if (size is <= 0 or > LargestSaid)
            {
                throw new InvalidDataException($"The raster function '{name}' wrote to the server's own line.");
            }

            byte[] said = new byte[size];
            from.ReadExactly(said);
            JsonObject answer;

            try
            {
                answer = JsonNode.Parse(said) as JsonObject ?? throw new InvalidDataException($"The raster function '{name}' answered no object.");
            }
            catch (JsonException e)
            {
                throw new InvalidDataException($"The raster function '{name}' wrote to the server's own line.", e);
            }

            if (answer["why"] is JsonValue why)
            {
                throw new RasterFunctionException($"The raster function '{name}' could not answer: {why}");
            }

            JsonObject ok = answer["ok"] as JsonObject ?? throw new InvalidDataException($"The raster function '{name}' answered nothing.");

            if (cells == 0)
            {
                return new RasterFunctionAnswer(ok, null);
            }

            // The bands are the function's to say, and what follows is what they come to and no more.
            int bands = ok["bands"] is JsonValue b && b.TryGetValue(out int counted) ? counted : 0;

            if (bands is < 1 or > 64 || answer["size"] is not JsonValue s || !s.TryGetValue(out long bytes) || bytes != (long)cells * bands * sizeof(double))
            {
                throw new InvalidDataException($"The raster function '{name}' answered another number of values than it was asked for.");
            }

            double[] values = new double[cells * bands];
            from.ReadExactly(MemoryMarshal.AsBytes(values.AsSpan()));
            return new RasterFunctionAnswer(ok, values);
        }

        /// <summary>What its last words say of its end, as the tail of a sentence.</summary>
        public string WhyGone()
        {
            try
            {
                _process.WaitForExit(2000);
            }
            catch (InvalidOperationException)
            {
                return string.Empty;
            }

            lock (_errors)
            {
                return _errors.Count > 0 ? $": {_errors.Last().Trim().TrimEnd('.')}" : ", as when it needs more memory or processor time than a tool may use here";
            }
        }

        public void Kill()
        {
            try
            {
                _process.Kill(entireProcessTree: true);
            }
            catch (Exception e) when (e is InvalidOperationException or System.ComponentModel.Win32Exception)
            {
                // It had ended.
            }
        }

        public void Dispose()
        {
            Kill();

            try
            {
                _process.WaitForExit(5000);
            }
            catch (InvalidOperationException)
            {
                // It had never begun.
            }

            _process.Dispose();
            ToolboxEndpoints.TryDelete(_directory);
        }
    }
}
