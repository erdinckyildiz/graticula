using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using System.Net.Http;
using System.Net.WebSockets;
using System.Text;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using Xunit;
using Xunit.Abstractions;

namespace Graticula.Host.Tests;

/// <summary>
/// ADR-324 condition 2: an observation POSTed to one node of a site reaches a subscriber connected to the other, through
/// the <c>NOTIFY</c> the site's nodes already listen to — and the time the relay adds is measured, beside a subscriber on
/// the node that took the POST.
/// </summary>
/// <remarks>
/// <b>The control is the same test with the relay taken out</b>: with <c>site.OnInline(SiteAnnouncements.Stream, …)</c>
/// removed from Program, node B's subscriber receives nothing and the test fails on its first observation (run by hand,
/// 2026-12-08).
/// </remarks>
[Trait("Needs", "TwoNodes")]
public sealed class AStreamReachesSubscribersOnEveryNodeTests(ITestOutputHelper output) : IAsyncLifetime
{
    private readonly TwoNodeSite _site = new();
    private TwoNodeSite.Node _a = null!;
    private TwoNodeSite.Node _b = null!;

    /// <inheritdoc/>
    public async Task InitializeAsync()
    {
        Dictionary<string, string> settings = new() { ["Graticula__Nodes"] = "2" };
        await _site.InitializeAsync();
        _a = await _site.StartAsync("stream-a", settings);
        _b = await _site.StartAsync("stream-b", settings);
    }

    /// <inheritdoc/>
    public Task DisposeAsync() => _site.DisposeAsync();

    private static async Task<ClientWebSocket> SubscribeAsync(TwoNodeSite.Node node, string stream, string token)
    {
        ClientWebSocket socket = new();
        // The node's certificate is its own self-signed one, as TwoNodeSite's HttpClient accepts it.
        using HttpMessageInvoker invoker = new(new HttpClientHandler
        {
            ServerCertificateCustomValidationCallback = HttpClientHandler.DangerousAcceptAnyServerCertificateValidator,
        });
        await socket.ConnectAsync(
            new Uri($"wss://127.0.0.1:{node.Port}/ws/services/hosted/{stream}/StreamServer/subscribe?token={Uri.EscapeDataString(token)}"),
            invoker, CancellationToken.None);
        return socket;
    }

    private static async Task<JsonElement> ReceiveAsync(ClientWebSocket socket, TimeSpan within)
    {
        using CancellationTokenSource limit = new(within);
        byte[] buffer = new byte[16384];
        using System.IO.MemoryStream message = new();
        while (true)
        {
            WebSocketReceiveResult received = await socket.ReceiveAsync(buffer, limit.Token);
            Assert.NotEqual(WebSocketMessageType.Close, received.MessageType);
            message.Write(buffer, 0, received.Count);
            if (received.EndOfMessage)
            {
                return JsonDocument.Parse(message.ToArray()).RootElement.Clone();
            }
        }
    }

    [Fact]
    public async Task An_observation_POSTed_to_one_node_reaches_a_subscriber_on_the_other_and_the_relay_s_cost_is_measured()
    {
        string token = await _a.SignInAsync();
        (int status, string body) = await _a.SendAsync(HttpMethod.Post, "/content/streams", token, new
        {
            title = "Two-node vehicles",
            geometryType = "esriGeometryPoint",
            wkid = 4326,
            trackIdField = "track_id",
            fields = new object[]
            {
                new { name = "track_id", type = "esriFieldTypeString", nullable = false },
                new { name = "seq", type = "esriFieldTypeInteger", nullable = true },
            },
        });
        Assert.True(status == 201, $"making the stream answered {status}: {body}");
        string stream = JsonDocument.Parse(body).RootElement.GetProperty("id").GetString()!;

        using ClientWebSocket onA = await SubscribeAsync(_a, stream, token);
        using ClientWebSocket onB = await SubscribeAsync(_b, stream, token);
        await Task.Delay(500); // both sockets registered before the first POST

        const int Count = 40;
        List<double> local = [];
        List<double> relayed = [];
        for (int seq = 0; seq < Count; seq++)
        {
            TwoNodeSite.Node to = seq % 2 == 0 ? _a : _b;
            ClientWebSocket same = to == _a ? onA : onB;
            ClientWebSocket other = to == _a ? onB : onA;

            Stopwatch clock = Stopwatch.StartNew();
            double hereMs = 0, thereMs = 0;
            Task<JsonElement> here = ReceiveAsync(same, TimeSpan.FromSeconds(10))
                .ContinueWith(t => { hereMs = clock.Elapsed.TotalMilliseconds; return t.Result; }, TaskScheduler.Default);
            Task<JsonElement> there = ReceiveAsync(other, TimeSpan.FromSeconds(10))
                .ContinueWith(t => { thereMs = clock.Elapsed.TotalMilliseconds; return t.Result; }, TaskScheduler.Default);
            (int posted, string said) = await to.SendAsync(HttpMethod.Post, $"/rest/services/hosted/{stream}/StreamServer/broadcast", token,
                new { geometry = new { x = 29.0 + (seq * 0.001), y = 41.0 }, attributes = new { track_id = "bus-" + (seq % 3), seq } });
            Assert.True(posted == 200, $"POST {seq} to {to.Name} answered {posted}: {said}");

            JsonElement a = await here;
            JsonElement b = await there;

            Assert.Equal(seq, a.GetProperty("attributes").GetProperty("seq").GetInt32());
            Assert.Equal(seq, b.GetProperty("attributes").GetProperty("seq").GetInt32());
            Assert.Equal(a.GetProperty("attributes").GetProperty("objectid").GetInt64(), b.GetProperty("attributes").GetProperty("objectid").GetInt64());
            local.Add(hereMs);
            relayed.Add(thereMs);
        }

        static double Median(List<double> values) => values.OrderBy(v => v).ElementAt(values.Count / 2);
        static double P95(List<double> values) => values.OrderBy(v => v).ElementAt((int)Math.Ceiling(values.Count * 0.95) - 1);
        output.WriteLine(
            $"{Count} observations, alternating nodes: same node median {Median(local):F1} ms, p95 {P95(local):F1} ms; "
            + $"other node median {Median(relayed):F1} ms, p95 {P95(relayed):F1} ms (from the start of the POST).");
    }
}
