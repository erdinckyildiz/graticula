using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net.Http;
using System.Text.Json;
using System.Threading.Tasks;
using Xunit;

namespace Graticula.Host.Tests;

/// <summary>
/// A node's own start and stop as the site sees them — D-547, D-548 and D-497's stop on purpose — each against real
/// processes over a schema of their own (<see cref="TwoNodeSite"/>).
/// </summary>
[Trait("Needs", "TwoNodes")]
public sealed class ANodeStartsAndStopsTests
{
    /// <summary>
    /// D-547: the warm-up's request to the node itself waits until the node listens. Before, the background service sent
    /// it before Kestrel bound, and every start logged that the warm-up did not finish.
    /// </summary>
    [Fact]
    public async Task A_nodes_warm_up_reaches_the_node_itself()
    {
        TwoNodeSite site = new();

        try
        {
            await site.InitializeAsync();
            TwoNodeSite.Node node = await site.StartAsync("warm-a");

            await TwoNodeSite.Node.UntilAsync(
                () => node.SendAsync(HttpMethod.Get, "/healthz/ready", null), r => r.Status == 200,
                TimeSpan.FromSeconds(60), "The node answering ready");

            Assert.DoesNotContain("warm-up did not finish", node.Log, StringComparison.Ordinal);
        }
        finally
        {
            await site.DisposeAsync();
        }
    }

    /// <summary>
    /// D-548: a node restarted within thirty seconds finds the row its previous run wrote, and that row is itself — it
    /// is one node, and its connection budget is compared as one node's. Before, it counted the row and itself, and said
    /// the site had two nodes.
    /// </summary>
    [Fact]
    public async Task A_node_restarted_within_thirty_seconds_counts_itself_once()
    {
        TwoNodeSite site = new();

        try
        {
            await site.InitializeAsync();
            TwoNodeSite.Node first = await site.StartAsync("solo");
            Assert.Contains("This server may hold up to", first.Log, StringComparison.Ordinal);
            first.Kill();

            TwoNodeSite.Node again = await site.StartAsync("solo");
            Assert.True(
                await site.ScalarAsync("select count(*) from site_node where name = 'solo' and last_seen > now() - interval '30 seconds'") is 1L,
                "the restarted node's row is not there");
            Assert.Contains("This server may hold up to", again.Log, StringComparison.Ordinal);
            Assert.DoesNotContain("This site's 2 nodes", again.Log, StringComparison.Ordinal);
        }
        finally
        {
            await site.DisposeAsync();
        }
    }

    /// <summary>
    /// D-497's bounded half: a node stopped on purpose says so before it exits, and the other node lists it down at once
    /// rather than thirty seconds after its last heartbeat — the same list ADR-319's failover takes its witnesses from.
    /// </summary>
    [Fact]
    public async Task A_node_stopped_on_purpose_is_down_to_the_site_at_once()
    {
        TwoNodeSite site = new();
        string stop = Path.Combine(Path.GetTempPath(), site.Schema + "-stop-b");

        try
        {
            await site.InitializeAsync();
            Dictionary<string, string> two = new() { ["Graticula__Nodes"] = "2" };
            TwoNodeSite.Node a = await site.StartAsync("stop-a", two);
            TwoNodeSite.Node b = await site.StartAsync("stop-b", new Dictionary<string, string>(two) { ["GRATICULA_TEST_STOP_FILE"] = stop });
            string token = await a.SignInAsync();
            Assert.True(await UpAsync(a, token, "stop-b"), "node b was not listed up before it stopped");

            await File.WriteAllTextAsync(stop, "stop");
            Assert.True(await b.WaitExitAsync(TimeSpan.FromSeconds(30)), "node b did not stop:\n" + b.Log);
            Assert.Contains("has told the site so", b.Log, StringComparison.Ordinal);

            // Within a heartbeat's fraction, not the thirty seconds of silence a crash is given.
            await TwoNodeSite.Node.UntilAsync(() => UpAsync(a, token, "stop-b"), up => !up, TimeSpan.FromSeconds(3),
                "node b listed down on node a");
        }
        finally
        {
            File.Delete(stop);
            await site.DisposeAsync();
        }
    }

    private static async Task<bool> UpAsync(TwoNodeSite.Node on, string token, string node)
    {
        (int status, string body) = await on.SendAsync(HttpMethod.Get, "/admin/site/machines", token);
        Assert.True(status == 200, $"/admin/site/machines answered {status}: {body}");
        JsonElement machines = JsonDocument.Parse(body).RootElement.GetProperty("machines");
        return machines.EnumerateArray().Any(m => m.GetProperty("name").GetString() == node && m.GetProperty("status").GetString() == "up");
    }
}
