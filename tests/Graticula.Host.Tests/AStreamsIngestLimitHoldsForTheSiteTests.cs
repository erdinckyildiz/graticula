using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using System.Net.Http;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using Xunit;
using Xunit.Abstractions;

namespace Graticula.Host.Tests;

/// <summary>
/// D-517: a stream's ingest limit — 50 POSTs a second, a burst of 100 — holds for a site of two nodes, not for each node:
/// a POST one node admits takes a token from the other's bucket too, through the <c>stream-admitted</c> announcement.
/// </summary>
/// <remarks>
/// <b>The control is the same test with <c>site.OnInline(SiteAnnouncements.StreamAdmitted, …)</c> taken out of
/// Program</b>: each node admits its own burst, and all 240 POSTs were admitted in 0.89 s against a figure of 155 (run by
/// hand, 2026-12-10, sixteen at a time). With it, eight at a time, 112 of 240 in 0.28 s.
/// </remarks>
[Trait("Needs", "TwoNodes")]
public sealed class AStreamsIngestLimitHoldsForTheSiteTests(ITestOutputHelper output) : IAsyncLifetime
{
    private readonly TwoNodeSite _site = new();
    private TwoNodeSite.Node _a = null!;
    private TwoNodeSite.Node _b = null!;

    /// <inheritdoc/>
    public async Task InitializeAsync()
    {
        Dictionary<string, string> settings = new() { ["Graticula__Nodes"] = "2" };
        await _site.InitializeAsync();
        _a = await _site.StartAsync("rate-a", settings);
        _b = await _site.StartAsync("rate-b", settings);
    }

    /// <inheritdoc/>
    public Task DisposeAsync() => _site.DisposeAsync();

    [Fact]
    public async Task POSTs_spread_over_two_nodes_are_admitted_at_the_sites_figure_not_twice_it()
    {
        string token = await _a.SignInAsync();
        string tokenB = await _b.SignInAsync();
        (int status, string body) = await _a.SendAsync(HttpMethod.Post, "/content/streams", token, new
        {
            title = "Rate-limited vehicles",
            geometryType = "esriGeometryPoint",
            wkid = 4326,
            trackIdField = "track_id",
            fields = new object[] { new { name = "track_id", type = "esriFieldTypeString", nullable = false } },
        });
        Assert.True(status == 201, $"making the stream answered {status}: {body}");
        string stream = JsonDocument.Parse(body).RootElement.GetProperty("id").GetString()!;
        string broadcast = $"/rest/services/hosted/{stream}/StreamServer/broadcast";

        // 120 POSTs to each node, eight at a time on each (more met `53300` on the shared PostgreSQL): far past one burst, and the site's whole run is short.
        const int PerNode = 120;
        int admitted = 0, refused = 0;
        Stopwatch clock = Stopwatch.StartNew();

        async Task SendAllAsync(TwoNodeSite.Node node, string key)
        {
            using SemaphoreSlim parallel = new(8);
            List<Task> posts = [];
            for (int i = 0; i < PerNode; i++)
            {
                await parallel.WaitAsync();
                posts.Add(Task.Run(async () =>
                {
                    try
                    {
                        (int answered, string said) = await node.SendAsync(HttpMethod.Post, broadcast, key,
                            new { geometry = new { x = 29.0, y = 41.0 }, attributes = new { track_id = "t" } });
                        if (answered == 200)
                        {
                            Interlocked.Increment(ref admitted);
                        }
                        else if (answered == 429)
                        {
                            Interlocked.Increment(ref refused);
                        }
                        else
                        {
                            Assert.Fail($"a POST answered {answered}: {said}");
                        }
                    }
                    finally
                    {
                        parallel.Release();
                    }
                }));
            }

            await Task.WhenAll(posts);
        }

        await Task.WhenAll(SendAllAsync(_a, token), SendAllAsync(_b, tokenB));
        double seconds = clock.Elapsed.TotalSeconds;

        // The site's figure over the run: one burst and fifty a second, with ten for what two nodes admit at once.
        double allowed = 100 + (50 * seconds) + 10;
        output.WriteLine($"{2 * PerNode} POSTs over {seconds:F2} s: {admitted} admitted, {refused} refused; the site's figure allows {allowed:F0}.");
        Assert.Equal(2 * PerNode, admitted + refused);
        Assert.True(admitted <= allowed,
            $"{admitted} POSTs were admitted in {seconds:F2} s, more than the site's figure of {allowed:F0} — each node kept its own limit (D-517).");
        Assert.True(refused > 0, "Nothing was refused, so the run did not reach the limit and proves nothing.");
    }
}
