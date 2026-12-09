using System;
using System.Collections.Generic;
using System.Net.Http;
using System.Net.WebSockets;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using Xunit;
using Xunit.Abstractions;

namespace Graticula.Host.Tests;

/// <summary>
/// D-518: observations another node relayed while this node's <c>LISTEN</c> session was gone reach this node's
/// subscribers once the session is back — sent again by the node that took them, from the minute it keeps — in order,
/// and none twice.
/// </summary>
/// <remarks>
/// <b>The session is ended from outside</b>, by <c>pg_terminate_backend</c> on node B's site connections (found by the
/// process id their <c>application_name</c> ends with), as a store restart or a network cut would end it. The control is
/// the same test with <c>site.Reconnected</c> not set in Program: B's subscriber receives nothing in the twenty seconds
/// it waits for observation 1, and the test fails there (run by hand, 2026-12-10).
/// </remarks>
[Trait("Needs", "TwoNodes")]
public sealed class AStreamIsReplayedToANodeWhoseListenerCameBackTests(ITestOutputHelper output) : IAsyncLifetime
{
    private readonly TwoNodeSite _site = new();
    private TwoNodeSite.Node _a = null!;
    private TwoNodeSite.Node _b = null!;

    /// <inheritdoc/>
    public async Task InitializeAsync()
    {
        Dictionary<string, string> settings = new() { ["Graticula__Nodes"] = "2" };
        await _site.InitializeAsync();
        _a = await _site.StartAsync("replay-a", settings);
        _b = await _site.StartAsync("replay-b", settings);
    }

    /// <inheritdoc/>
    public Task DisposeAsync() => _site.DisposeAsync();

    private static async Task<ClientWebSocket> SubscribeAsync(TwoNodeSite.Node node, string stream, string token)
    {
        ClientWebSocket socket = new();
        using HttpMessageInvoker invoker = new(new HttpClientHandler
        {
            ServerCertificateCustomValidationCallback = HttpClientHandler.DangerousAcceptAnyServerCertificateValidator,
        });
        await socket.ConnectAsync(
            new Uri($"wss://127.0.0.1:{node.Port}/ws/services/hosted/{stream}/StreamServer/subscribe?token={Uri.EscapeDataString(token)}"),
            invoker, CancellationToken.None);
        return socket;
    }

    private static async Task<int> NextSeqAsync(ClientWebSocket socket, TimeSpan within)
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
                return JsonDocument.Parse(message.ToArray()).RootElement.GetProperty("attributes").GetProperty("seq").GetInt32();
            }
        }
    }

    private async Task PostAsync(string stream, string token, int seq)
    {
        (int status, string said) = await _a.SendAsync(HttpMethod.Post, $"/rest/services/hosted/{stream}/StreamServer/broadcast", token,
            new { geometry = new { x = 29.0 + (seq * 0.001), y = 41.0 }, attributes = new { track_id = "bus-1", seq } });
        Assert.True(status == 200, $"POST {seq} answered {status}: {said}");
    }

    [Fact]
    public async Task What_was_relayed_while_a_nodes_listener_was_gone_reaches_its_subscribers_when_it_is_back()
    {
        string token = await _a.SignInAsync();
        (int status, string body) = await _a.SendAsync(HttpMethod.Post, "/content/streams", token, new
        {
            title = "Replayed vehicles",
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

        using ClientWebSocket onB = await SubscribeAsync(_b, stream, token);
        await Task.Delay(500);

        await PostAsync(stream, token, 0);
        Assert.Equal(0, await NextSeqAsync(onB, TimeSpan.FromSeconds(10)));

        // B's site sessions end, as a store restart would end them; B retries every five seconds.
        long ended = (long)(await _site.ScalarAsync(
            $"select count(pg_terminate_backend(pid)) from pg_stat_activity where application_name like 'graticula-site:%/{_b.ProcessId}'"))!;
        Assert.True(ended >= 1, "B had no site session to end.");
        await TwoNodeSite.Node.UntilAsync(() => Task.FromResult(_b.Log), log => log.Contains("Not hearing the site's announcements", StringComparison.Ordinal),
            TimeSpan.FromSeconds(10), "B noticing its listener is gone");
        Assert.DoesNotContain("Hearing the site's announcements again", _b.Log, StringComparison.Ordinal);

        for (int seq = 1; seq <= 3; seq++)
        {
            await PostAsync(stream, token, seq);
        }

        Assert.DoesNotContain("Hearing the site's announcements again", _b.Log, StringComparison.Ordinal);
        output.WriteLine("Observations 1–3 were POSTed to A while B was not listening.");

        // Sent again once B listens: in order, the one B already had not among them.
        Assert.Equal(1, await NextSeqAsync(onB, TimeSpan.FromSeconds(20)));
        Assert.Equal(2, await NextSeqAsync(onB, TimeSpan.FromSeconds(5)));
        Assert.Equal(3, await NextSeqAsync(onB, TimeSpan.FromSeconds(5)));

        await PostAsync(stream, token, 4);
        Assert.Equal(4, await NextSeqAsync(onB, TimeSpan.FromSeconds(10)));
        Assert.Contains("Hearing the site's announcements again", _b.Log, StringComparison.Ordinal);
    }
}
