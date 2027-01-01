using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Sockets;
using System.Net.WebSockets;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using System.Text.Json.Nodes;
using System.Threading;
using System.Threading.Channels;
using System.Threading.Tasks;
using Graticula.Host.Notebooks;
using Graticula.Host.Notebooks.Remote;
using Xunit;

namespace Graticula.Host.Tests;

/// <summary>A machine for notebooks is given the server's address and a code, and holds processes for it over one connection — ADR-397.</summary>
public sealed class AMachineJoinsByTheServersAddressTests
{
    private static readonly TimeSpan Soon = TimeSpan.FromSeconds(20);

    [Theory]
    [InlineData("https://maps.example.org", "https://maps.example.org/")]
    [InlineData(" https://maps.example.org:8443/gis/ ", "https://maps.example.org:8443/gis/")]
    [InlineData("http://127.0.0.1:8080", "http://127.0.0.1:8080/")]
    [InlineData("http://maps.example.org", null)]
    [InlineData("maps.example.org", null)]
    [InlineData("ftp://maps.example.org", null)]
    [InlineData("https://maps.example.org/?a=b", null)]
    public void An_address_over_which_the_key_could_be_read_is_refused(string given, string? address) =>
        Assert.Equal(address, NotebookAgent.AddressOf(given)?.AbsoluteUri);

    [Fact]
    public void A_code_carries_the_fingerprint_of_the_servers_certificate()
    {
        using ECDsa key = ECDsa.Create(ECCurve.NamedCurves.nistP256);
        using X509Certificate2 own = new CertificateRequest("CN=server", key, HashAlgorithmName.SHA256)
            .CreateSelfSigned(DateTimeOffset.UtcNow.AddDays(-1), DateTimeOffset.UtcNow.AddDays(1));
        string[] code = NotebookLinkEndpoints.Coded("secret", own).Split('.');

        Assert.Equal("secret", code[0]);
        Assert.Equal(own.GetCertHashString(HashAlgorithmName.SHA256).ToLowerInvariant(), NotebookAgent.PinOf(code[1]));
        Assert.Equal(code[1], NotebookAgent.PinOf(string.Join(':', code[1].ToUpperInvariant().Chunk(2).Select(two => new string(two)))));
        Assert.Equal("secret", NotebookLinkEndpoints.Coded("secret", null));
        Assert.Null(NotebookAgent.PinOf("abc"));
        Assert.Null(NotebookAgent.PinOf(null));
    }

    [Theory]
    [InlineData("notebooks-1", true)]
    [InlineData("gpu.box_2", true)]
    [InlineData("", false)]
    [InlineData("a b", false)]
    [InlineData("a/b", false)]
    [InlineData("çok", false)]
    public void A_name_is_one_that_needs_no_quoting(string name, bool good) => Assert.Equal(good, NotebookLinkEndpoints.IsName(name));

    [Fact]
    public async Task Lines_and_files_go_to_the_process_and_come_back()
    {
        await using Pair pair = await Pair.OpenAsync();
        Guid session = Guid.NewGuid();
        await using INotebookKernel kernel = await pair.Link.StartAsync(session, CancellationToken.None);
        await kernel.SendAsync(new JsonObject { ["say"] = "çğ" }, CancellationToken.None);
        Assert.Equal("çğ", (await NextAsync(kernel))?["say"]?.GetValue<string>());

        // Three pieces and a bit: what is put is whole when the line after it is read, and what is taken is what was put.
        byte[] big = RandomNumberGenerator.GetBytes((3 * NotebookWire.Piece) + 17);
        await kernel.PutAsync("in.bin", big, CancellationToken.None);
        await kernel.SendAsync(new JsonObject { ["size"] = "in.bin" }, CancellationToken.None);
        Assert.Equal(big.Length, (await NextAsync(kernel))?["size"]?.GetValue<long>());

        (byte[]? bytes, long length) = await kernel.TakeAsync("in.bin", big.Length, CancellationToken.None).WaitAsync(Soon);
        Assert.Equal(big.Length, length);
        Assert.Equal(big, bytes);

        (bytes, length) = await kernel.TakeAsync("in.bin", big.Length - 1, CancellationToken.None).WaitAsync(Soon);
        Assert.Null(bytes);
        Assert.Equal(big.Length, length);

        (bytes, length) = await kernel.TakeAsync("none", 10, CancellationToken.None).WaitAsync(Soon);
        Assert.Null(bytes);
        Assert.True(length < 0);
    }

    [Fact]
    public async Task Two_notebooks_on_one_connection_hear_only_their_own()
    {
        await using Pair pair = await Pair.OpenAsync();
        await using INotebookKernel one = await pair.Link.StartAsync(Guid.NewGuid(), CancellationToken.None);
        await using INotebookKernel two = await pair.Link.StartAsync(Guid.NewGuid(), CancellationToken.None);
        await Task.WhenAll(Enumerable.Range(0, 50).SelectMany(i => new[]
        {
            one.SendAsync(new JsonObject { ["say"] = "one" }, CancellationToken.None),
            two.SendAsync(new JsonObject { ["say"] = "two" }, CancellationToken.None),
        }));

        for (int i = 0; i < 50; i++)
        {
            Assert.Equal("one", (await NextAsync(one))?["say"]?.GetValue<string>());
            Assert.Equal("two", (await NextAsync(two))?["say"]?.GetValue<string>());
        }
    }

    [Fact]
    public async Task A_process_that_ends_says_why_and_is_not_lost()
    {
        await using Pair pair = await Pair.OpenAsync();
        await using INotebookKernel kernel = await pair.Link.StartAsync(Guid.NewGuid(), CancellationToken.None);
        await kernel.SendAsync(new JsonObject { ["die"] = "out of memory" }, CancellationToken.None);

        Assert.Null(await NextAsync(kernel));
        Assert.Equal("out of memory", kernel.Errors);
        Assert.Null(kernel.Lost);
    }

    [Fact]
    public async Task A_connection_that_breaks_ends_the_notebooks_on_both_sides()
    {
        await using Pair pair = await Pair.OpenAsync();
        await using INotebookKernel kernel = await pair.Link.StartAsync(Guid.NewGuid(), CancellationToken.None);
        await kernel.SendAsync(new JsonObject { ["say"] = "up" }, CancellationToken.None);
        await NextAsync(kernel);
        Task<(byte[]? Bytes, long Length)> waiting = kernel.TakeAsync("hang", 10, CancellationToken.None);
        pair.Break();

        Assert.Null((await waiting.WaitAsync(Soon)).Bytes);
        Assert.Null(await NextAsync(kernel));
        Assert.NotNull(kernel.Lost);
        await pair.Working.WaitAsync(Soon);
        Assert.All(pair.Started, process => Assert.True(process.Disposed));
        Assert.False(pair.Link.TryHold());

        // One asked for after it broke is lost at once, not waited for.
        await using INotebookKernel late = await pair.Link.StartAsync(Guid.NewGuid(), CancellationToken.None);
        Assert.NotNull(late.Lost);
    }

    [Fact]
    public async Task A_notebook_that_is_closed_ends_its_process_and_no_other()
    {
        await using Pair pair = await Pair.OpenAsync();
        await using INotebookKernel stays = await pair.Link.StartAsync(Guid.NewGuid(), CancellationToken.None);
        INotebookKernel goes = await pair.Link.StartAsync(Guid.NewGuid(), CancellationToken.None);
        await goes.SendAsync(new JsonObject { ["say"] = "up" }, CancellationToken.None);
        await NextAsync(goes);
        await goes.DisposeAsync();
        using CancellationTokenSource soon = new(Soon);

        while (pair.Started.Count(process => process.Disposed) != 1)
        {
            await Task.Delay(10, soon.Token);
        }

        await stays.SendAsync(new JsonObject { ["say"] = "still" }, CancellationToken.None);
        Assert.Equal("still", (await NextAsync(stays))?["say"]?.GetValue<string>());
    }

    [Fact]
    public async Task A_machine_is_given_no_more_than_it_offers_and_nothing_under_maintenance()
    {
        await using Pair pair = await Pair.OpenAsync();
        Assert.True(pair.Link.TryHold());
        Assert.True(pair.Link.TryHold());
        Assert.False(pair.Link.TryHold());
        pair.Link.Release();
        pair.Link.State = "maintenance";
        Assert.False(pair.Link.TryHold());
        pair.Link.State = "started";
        Assert.True(pair.Link.TryHold());
    }

    /// <summary>What a process says and nobody reads is kept up to a size, and the other notebooks go on.</summary>
    [Fact]
    public async Task A_notebook_that_writes_without_end_is_ended_alone()
    {
        await using Pair pair = await Pair.OpenAsync();
        await using INotebookKernel loud = await pair.Link.StartAsync(Guid.NewGuid(), CancellationToken.None);
        await using INotebookKernel quiet = await pair.Link.StartAsync(Guid.NewGuid(), CancellationToken.None);
        await loud.SendAsync(new JsonObject { ["flood"] = 160 }, CancellationToken.None);
        using CancellationTokenSource soon = new(TimeSpan.FromSeconds(60));

        while (loud.Lost is null)
        {
            await Task.Delay(20, soon.Token);
        }

        await quiet.SendAsync(new JsonObject { ["say"] = "here" }, CancellationToken.None);
        Assert.Equal("here", (await NextAsync(quiet))?["say"]?.GetValue<string>());
        Assert.Null(quiet.Lost);
    }

    private static async Task<JsonObject?> NextAsync(INotebookKernel kernel) =>
        await kernel.WaitAsync(CancellationToken.None).AsTask().WaitAsync(Soon) && kernel.TryRead(out JsonObject? said) ? said : null;

    /// <summary>The two ends of a connection, over a socket of this machine, with processes that are only pretended.</summary>
    private sealed class Pair : IAsyncDisposable
    {
        private readonly string _root = Directory.CreateTempSubdirectory("nblink").FullName;
        private readonly CancellationTokenSource _closing = new();
        private readonly TcpClient _machine = new();
        private TcpClient? _server;
        private NotebookWire? _near, _far;
        private Task _reading = Task.CompletedTask;

        public NotebookLink Link { get; private set; } = null!;

        public Task Working { get; private set; } = Task.CompletedTask;

        public List<Pretend> Started { get; } = [];

        public static async Task<Pair> OpenAsync()
        {
            Pair pair = new();
            TcpListener listener = new(IPAddress.Loopback, 0);
            listener.Start();
            await pair._machine.ConnectAsync((IPEndPoint)listener.LocalEndpoint);
            pair._server = await listener.AcceptTcpClientAsync();
            listener.Stop();
            pair._near = new NotebookWire(WebSocket.CreateFromStream(pair._server.GetStream(), new WebSocketCreationOptions { IsServer = true }), pair._closing.Token);
            pair._far = new NotebookWire(WebSocket.CreateFromStream(pair._machine.GetStream(), new WebSocketCreationOptions()), pair._closing.Token);
            pair.Link = new NotebookLink(Guid.NewGuid(), "one", pair._near, new NotebookOffer(2, 30, 120, 512, "3.12", [], null, null), pair._closing);
            pair._reading = pair.Link.ReadAsync(() => { });
            pair.Working = Quietly(new NotebookWorker(pair._far, pair._root, (directory, _) =>
            {
                Directory.CreateDirectory(directory);
                Pretend process = new(directory);

                lock (pair.Started)
                {
                    pair.Started.Add(process);
                }

                return Task.FromResult<ILocalKernel>(process);
            }).ServeAsync(CancellationToken.None));
            return pair;
        }

        private static async Task Quietly(Task work)
        {
            try
            {
                await work;
            }
            catch (Exception gone) when (NotebookWire.IsGone(gone))
            {
                // As the agent takes it.
            }
        }

        public void Break() => _machine.Client.Close(0);

        public async ValueTask DisposeAsync()
        {
            await _closing.CancelAsync();
            await _reading.WaitAsync(Soon);
            await Working.WaitAsync(Soon);
            _near!.Dispose();
            _far!.Dispose();
            _machine.Dispose();
            _server!.Dispose();
            _closing.Dispose();
            Directory.Delete(_root, recursive: true);
        }
    }

    /// <summary>A process that answers what it is sent.</summary>
    private sealed class Pretend(string directory) : ILocalKernel
    {
        private readonly Channel<JsonObject> _said = Channel.CreateUnbounded<JsonObject>();

        public bool Disposed { get; private set; }

        public long MemoryBytes => 0;

        public int CpuSeconds => 0;

        public string Errors { get; private set; } = string.Empty;

        public string? Lost => null;

        public ValueTask<bool> WaitAsync(CancellationToken cancellation) => _said.Reader.WaitToReadAsync(cancellation);

        public bool TryRead(out JsonObject? said) => _said.Reader.TryRead(out said);

        public Task SendAsync(JsonObject message, CancellationToken cancellation)
        {
            if (message["die"] is { } why)
            {
                Errors = why.GetValue<string>();
                _said.Writer.TryComplete();
            }
            else if (message["flood"] is { } megabytes)
            {
                string much = new('x', 1024 * 1024);

                for (int i = 0; i < megabytes.GetValue<int>(); i++)
                {
                    _said.Writer.TryWrite(new JsonObject { ["say"] = much });
                }
            }
            else if (message["size"] is { } name)
            {
                _said.Writer.TryWrite(new JsonObject { ["size"] = new FileInfo(Path.Combine(directory, name.GetValue<string>())).Length });
            }
            else
            {
                _said.Writer.TryWrite((JsonObject)message.DeepClone());
            }

            return Task.CompletedTask;
        }

        public Stream? Open(string name)
        {
            if (name == "hang")
            {
                // Long enough that the connection breaks first.
                Thread.Sleep(500);
            }

            string path = Path.Combine(directory, name);
            return File.Exists(path) ? File.OpenRead(path) : null;
        }

        public Stream Create(string name) => new FileStream(Path.Combine(directory, name), FileMode.CreateNew);

        public Task<(byte[]? Bytes, long Length)> TakeAsync(string name, long most, CancellationToken cancellation) => throw new NotSupportedException();

        public Task PutAsync(string name, ReadOnlyMemory<byte> bytes, CancellationToken cancellation) => throw new NotSupportedException();

        public ValueTask DisposeAsync()
        {
            Disposed = true;
            _said.Writer.TryComplete();
            return ValueTask.CompletedTask;
        }
    }
}
