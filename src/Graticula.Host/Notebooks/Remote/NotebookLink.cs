using System;
using System.Collections.Concurrent;
using System.Globalization;
using System.IO;
using System.Text;
using System.Text.Json.Nodes;
using System.Threading;
using System.Threading.Channels;
using System.Threading.Tasks;

namespace Graticula.Host.Notebooks.Remote;

/// <summary>
/// A machine that joined by address, while it is connected — ADR-397: the processes it holds for this server, and what it offers.
/// </summary>
/// <remarks>
/// <b>It holds processes and nothing else.</b> Who may run what, what a cell reads and where its answers are kept stay with this server;
/// the machine is sent lines for a process and sends back what the process said.
/// </remarks>
internal sealed class NotebookLink(Guid id, string name, NotebookWire wire, NotebookOffer offer, CancellationTokenSource closing)
{
    /// <summary>The most notebooks one machine is given, whatever it says.</summary>
    private const int Most = 64;

    private readonly ConcurrentDictionary<Guid, Kernel> _open = new();
    private readonly Lock _counting = new();
    private volatile NotebookOffer _offer = offer;
    private volatile string _state = "started";
    private volatile bool _gone;
    private int _held;

    public Guid Id => id;

    public string Name => name;

    public NotebookOffer Offer => _offer;

    /// <summary>started, stopped or maintenance, as an administrator set it.</summary>
    public string State { get => _state; set => _state = value; }

    public bool IsGone => _gone;

    /// <summary>How many places are taken.</summary>
    public int Held => Volatile.Read(ref _held);

    /// <summary>Takes a place on it, when it has one.</summary>
    public bool TryHold()
    {
        lock (_counting)
        {
            if (_gone || _state != "started" || _offer.Refusal is not null || _held >= Math.Clamp(_offer.Sessions, 0, Most))
            {
                return false;
            }

            _held++;
            return true;
        }
    }

    public void Release()
    {
        lock (_counting)
        {
            _held--;
        }
    }

    /// <summary>Ends the connection, and with it every notebook on the machine.</summary>
    public void Close()
    {
        _gone = true;

        try
        {
            closing.Cancel();
        }
        catch (ObjectDisposedException)
        {
            // It has ended by itself.
        }
    }

    /// <summary>Starts a process there for a session.</summary>
    public async Task<INotebookKernel> StartAsync(Guid session, CancellationToken cancellation)
    {
        NotebookOffer now = _offer;
        Kernel kernel = new(this, session, now.MemoryMegabytes * 1024 * 1024, now.CpuSeconds);
        _open[session] = kernel;

        if (_gone)
        {
            kernel.Lose();
            return kernel;
        }

        try
        {
            await wire.SendAsync(NotebookFrame.Start, session, ReadOnlyMemory<byte>.Empty, cancellation).ConfigureAwait(false);
        }
        catch (Exception broken) when (NotebookWire.IsGone(broken) && !cancellation.IsCancellationRequested)
        {
            kernel.Lose();
        }

        return kernel;
    }

    /// <summary>Reads what the machine sends until it is gone.</summary>
    /// <param name="offered">Told when what it offers has changed.</param>
    public async Task ReadAsync(Action offered)
    {
        try
        {
            while (await wire.ReceiveAsync().ConfigureAwait(false) is var (kind, session, payload))
            {
                if (kind == NotebookFrame.Offer)
                {
                    if (NotebookOffer.From(Encoding.UTF8.GetString(payload)) is { Packages: not null } fresh)
                    {
                        _offer = fresh;
                        offered();
                    }

                    continue;
                }

                // One that has ended here may still be spoken of for a moment.
                if (_open.TryGetValue(session, out Kernel? kernel))
                {
                    kernel.Take(kind, payload);
                }
            }
        }
        catch (Exception broken) when (NotebookWire.IsGone(broken) || broken is InvalidDataException)
        {
            // The machine, or the network between, is gone; or what it sends is not what one sends.
        }
        finally
        {
            _gone = true;

            foreach (Kernel kernel in _open.Values)
            {
                kernel.Lose();
            }
        }
    }

    /// <summary>A process on the machine.</summary>
    private sealed class Kernel(NotebookLink link, Guid session, long memory, int cpu) : INotebookKernel
    {
        // What it said and the runner has not read. A process here is held back by its pipe; one there shares a connection, so it is ended.
        private const long MostUnread = 128L * 1024 * 1024;

        private readonly Channel<(JsonObject Said, int Bytes)> _said = Channel.CreateUnbounded<(JsonObject, int)>();
        private readonly Lock _taking = new();
        private long _unread;
        private MemoryStream? _coming;
        private long _most;
        private TaskCompletionSource<(byte[]?, long)>? _asked;
        private volatile string? _lost;
        private volatile string _errors = string.Empty;

        public long MemoryBytes => memory;

        public int CpuSeconds => cpu;

        public string Errors => _errors;

        public string? Lost => _lost;

        public ValueTask<bool> WaitAsync(CancellationToken cancellation) => _said.Reader.WaitToReadAsync(cancellation);

        public bool TryRead(out JsonObject? said)
        {
            if (!_said.Reader.TryRead(out (JsonObject Said, int Bytes) next))
            {
                said = null;
                return false;
            }

            Interlocked.Add(ref _unread, -next.Bytes);
            said = next.Said;
            return true;
        }

        public async Task SendAsync(JsonObject message, CancellationToken cancellation)
        {
            try
            {
                await link.Wire.SendAsync(NotebookFrame.Line, session, message.ToJsonString(), cancellation).ConfigureAwait(false);
            }
            catch (Exception broken) when (NotebookWire.IsGone(broken) && !cancellation.IsCancellationRequested)
            {
                Lose();
            }
        }

        public async Task<(byte[]? Bytes, long Length)> TakeAsync(string name, long most, CancellationToken cancellation)
        {
            TaskCompletionSource<(byte[]?, long)> asked = new(TaskCreationOptions.RunContinuationsAsynchronously);

            lock (_taking)
            {
                (_asked, _coming, _most) = (asked, null, most);
            }

            try
            {
                await link.Wire.SendAsync(NotebookFrame.Take, session,
                    new JsonObject { ["name"] = name, ["most"] = most }.ToJsonString(), cancellation).ConfigureAwait(false);
            }
            catch (Exception broken) when (NotebookWire.IsGone(broken) && !cancellation.IsCancellationRequested)
            {
                Lose();
            }

            if (_lost is not null)
            {
                return (null, -1);
            }

            return await asked.Task.WaitAsync(cancellation).ConfigureAwait(false);
        }

        public async Task PutAsync(string name, ReadOnlyMemory<byte> bytes, CancellationToken cancellation)
        {
            try
            {
                await link.Wire.SendAsync(NotebookFrame.Put, session, name, cancellation).ConfigureAwait(false);

                for (int at = 0; at < bytes.Length; at += NotebookWire.Piece)
                {
                    await link.Wire.SendAsync(NotebookFrame.Data, session, bytes.Slice(at, Math.Min(NotebookWire.Piece, bytes.Length - at)), cancellation).ConfigureAwait(false);
                }

                await link.Wire.SendAsync(NotebookFrame.End, session, ReadOnlyMemory<byte>.Empty, cancellation).ConfigureAwait(false);
            }
            catch (Exception broken) when (NotebookWire.IsGone(broken) && !cancellation.IsCancellationRequested)
            {
                Lose();
            }
        }

        /// <summary>What the machine sent for this process. Never waits: the connection is read for every other one too.</summary>
        public void Take(NotebookFrame kind, byte[] payload)
        {
            switch (kind)
            {
                case NotebookFrame.Line when NotebookWire.Json(payload) is { } said:
                    if (Interlocked.Add(ref _unread, payload.Length) > MostUnread)
                    {
                        Lose("The notebook wrote more at once than the server takes, so its Python was ended.");
                        _ = KillAsync();
                        return;
                    }

                    _said.Writer.TryWrite((said, payload.Length));
                    break;

                case NotebookFrame.Length:
                    lock (_taking)
                    {
                        long length = long.TryParse(Encoding.UTF8.GetString(payload), NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture, out long given) ? given : -1;

                        if (length < 0 || length > _most)
                        {
                            Answer(null, length);
                        }
                        else if (_asked is not null)
                        {
                            _coming = new MemoryStream();
                        }
                    }

                    break;

                case NotebookFrame.Data:
                    lock (_taking)
                    {
                        // The machine said how long it is, and is not believed.
                        if (_coming is not null && _coming.Length + payload.Length <= _most)
                        {
                            _coming.Write(payload);
                        }
                        else if (_coming is not null)
                        {
                            Answer(null, _most + 1);
                        }
                    }

                    break;

                case NotebookFrame.End:
                    lock (_taking)
                    {
                        if (_coming is { } whole)
                        {
                            Answer(whole.ToArray(), whole.Length);
                        }
                    }

                    break;

                case NotebookFrame.Ended:
                    _errors = Encoding.UTF8.GetString(payload.AsSpan(0, Math.Min(payload.Length, 16 * 1024)));
                    Finish();
                    break;
            }
        }

        /// <summary>The machine is out of reach: whoever waits for the process is told so.</summary>
        public void Lose(string why = "The connection to the machine for notebooks was lost.")
        {
            _lost ??= why;
            Finish();
        }

        private void Finish()
        {
            _said.Writer.TryComplete();

            lock (_taking)
            {
                Answer(null, -1);
            }
        }

        private void Answer(byte[]? bytes, long length)
        {
            _asked?.TrySetResult((bytes, length));
            (_asked, _coming) = (null, null);
        }

        private async Task KillAsync()
        {
            try
            {
                await link.Wire.SendAsync(NotebookFrame.Kill, session, ReadOnlyMemory<byte>.Empty, CancellationToken.None).ConfigureAwait(false);
            }
            catch (Exception broken) when (NotebookWire.IsGone(broken))
            {
                // The machine ends its processes when the connection goes.
            }
        }

        public async ValueTask DisposeAsync()
        {
            link._open.TryRemove(session, out _);
            _said.Writer.TryComplete();

            if (!link._gone)
            {
                await KillAsync().ConfigureAwait(false);
            }
        }
    }

    private NotebookWire Wire => wire;
}
