using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Text;
using System.Text.Json.Nodes;
using System.Threading;
using System.Threading.Channels;
using System.Threading.Tasks;

namespace Graticula.Host.Notebooks.Remote;

/// <summary>
/// The joined machine's end of the connection — ADR-397 §5.3: starts a process when the server asks for one, and carries lines and files
/// between the two. When the connection goes, every process goes with it.
/// </summary>
/// <param name="wire">The connection.</param>
/// <param name="root">Where each process's folder is made.</param>
/// <param name="start">Starts a process over a folder.</param>
internal sealed class NotebookWorker(NotebookWire wire, string root, Func<string, CancellationToken, Task<ILocalKernel>> start)
{
    private readonly NotebookWire _wire = wire;
    private readonly string _root = root;
    private readonly Func<string, CancellationToken, Task<ILocalKernel>> _start = start;
    private readonly Dictionary<Guid, Session> _sessions = [];

    /// <summary>Serves the connection until it is closed.</summary>
    public async Task ServeAsync(CancellationToken cancellation)
    {
        using CancellationTokenSource all = CancellationTokenSource.CreateLinkedTokenSource(cancellation);

        try
        {
            while (await _wire.ReceiveAsync().ConfigureAwait(false) is var (kind, id, payload))
            {
                if (kind == NotebookFrame.Start && !_sessions.ContainsKey(id))
                {
                    Forget();
                    _sessions[id] = new Session(this, id, all.Token);
                }
                else if (_sessions.TryGetValue(id, out Session? session))
                {
                    session.Take(kind, payload);
                }
            }
        }
        finally
        {
            await all.CancelAsync().ConfigureAwait(false);

            foreach (Session session in _sessions.Values)
            {
                await session.Running.ConfigureAwait(false);
            }
        }
    }

    private void Forget()
    {
        foreach ((Guid id, Session session) in _sessions)
        {
            if (session.Running.IsCompleted)
            {
                _sessions.Remove(id);
            }
        }
    }

    private sealed class Session
    {
        private readonly NotebookWorker _worker;
        private readonly Guid _id;
        private readonly CancellationTokenSource _ending;

        // Never full: what the server sends is its own, and the connection is read for the other processes too.
        private readonly Channel<(NotebookFrame Kind, byte[] Payload)> _came = Channel.CreateUnbounded<(NotebookFrame, byte[])>();

        public Session(NotebookWorker worker, Guid id, CancellationToken cancellation)
        {
            (_worker, _id) = (worker, id);
            _ending = CancellationTokenSource.CreateLinkedTokenSource(cancellation);
            Running = Task.Run(RunAsync, CancellationToken.None);
        }

        public Task Running { get; }

        public void Take(NotebookFrame kind, byte[] payload)
        {
            if (kind == NotebookFrame.Kill)
            {
                try
                {
                    _ending.Cancel();
                }
                catch (ObjectDisposedException)
                {
                    // It has ended.
                }

                return;
            }

            _came.Writer.TryWrite((kind, payload));
        }

        private async Task RunAsync()
        {
            string directory = Path.Combine(_worker._root, _id.ToString("N"));
            string errors = string.Empty;

            try
            {
                await using ILocalKernel kernel = await _worker._start(directory, _ending.Token).ConfigureAwait(false);
                Task feeding = FeedAsync(kernel);

                try
                {
                    while (await kernel.WaitAsync(_ending.Token).ConfigureAwait(false))
                    {
                        while (kernel.TryRead(out JsonObject? said))
                        {
                            await _worker._wire.SendAsync(NotebookFrame.Line, _id, said!.ToJsonString(), _ending.Token).ConfigureAwait(false);
                        }
                    }
                }
                finally
                {
                    errors = kernel.Errors;
                    await _ending.CancelAsync().ConfigureAwait(false);
                    await feeding.ConfigureAwait(false);
                }
            }
            catch (Exception ended) when (NotebookWire.IsGone(ended) || ended is System.ComponentModel.Win32Exception or UnauthorizedAccessException)
            {
                // It was ended, the connection went, or Python could not be started, which is said.
                errors = ended is OperationCanceledException || errors.Length > 0 ? errors : ended.Message;
            }
            finally
            {
                ToolboxEndpoints.TryDelete(directory);

                try
                {
                    await _worker._wire.SendAsync(NotebookFrame.Ended, _id, errors, CancellationToken.None).ConfigureAwait(false);
                }
                catch (Exception gone) when (NotebookWire.IsGone(gone))
                {
                    // The server has ended the session already.
                }

                _ending.Dispose();
            }
        }

        /// <summary>What the server sends, in the order it was sent: a file is whole before the line that names it.</summary>
        private async Task FeedAsync(ILocalKernel kernel)
        {
            Stream? putting = null;

            try
            {
                await foreach ((NotebookFrame kind, byte[] payload) in _came.Reader.ReadAllAsync(_ending.Token).ConfigureAwait(false))
                {
                    switch (kind)
                    {
                        case NotebookFrame.Line when NotebookWire.Json(payload) is { } message:
                            await kernel.SendAsync(message, _ending.Token).ConfigureAwait(false);
                            break;

                        case NotebookFrame.Put:
                            putting = kernel.Create(Encoding.UTF8.GetString(payload));
                            break;

                        case NotebookFrame.Data when putting is not null:
                            await putting.WriteAsync(payload, _ending.Token).ConfigureAwait(false);
                            break;

                        case NotebookFrame.End when putting is not null:
                            await putting.DisposeAsync().ConfigureAwait(false);
                            putting = null;
                            break;

                        case NotebookFrame.Take when NotebookWire.Json(payload) is { } asked:
                            await using (Stream? file = kernel.Open(asked["name"]?.GetValue<string>() ?? string.Empty))
                            {
                                long length = file?.Length ?? -1;
                                await _worker._wire.SendAsync(NotebookFrame.Length, _id, length.ToString(CultureInfo.InvariantCulture), _ending.Token).ConfigureAwait(false);

                                if (file is not null && length <= (asked["most"]?.GetValue<long>() ?? 0))
                                {
                                    await _worker._wire.SendFileAsync(_id, file, _ending.Token).ConfigureAwait(false);
                                }
                            }

                            break;
                    }
                }
            }
            catch (Exception ended) when (NotebookWire.IsGone(ended) || ended is UnauthorizedAccessException)
            {
                // The process is ending, or its folder is full: without what it was sent it cannot go on.
                await CancelAsync().ConfigureAwait(false);
            }
            finally
            {
                if (putting is not null)
                {
                    await putting.DisposeAsync().ConfigureAwait(false);
                }
            }
        }

        private async Task CancelAsync()
        {
            try
            {
                await _ending.CancelAsync().ConfigureAwait(false);
            }
            catch (ObjectDisposedException)
            {
                // It has ended.
            }
        }
    }
}
