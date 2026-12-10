using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Net.Http;
using System.Text.Json;
using System.Threading.Tasks;
using Xunit;
using Xunit.Abstractions;

namespace Graticula.Host.Tests;

/// <summary>
/// ADR-319: the platform store's primary and standby, with real PostgreSQL clusters and real <c>Graticula.Host</c>
/// processes — conditions 1–4.
/// </summary>
/// <remarks>
/// <para>
/// <b>Every test makes its own two clusters</b> (<see cref="StandbyStore"/>), because a failover changes them for good:
/// the standby is a primary afterwards and the old primary is fenced or rewound.
/// </para>
/// <para>
/// <b>Writes are groups</b> (<c>POST /admin/groups</c>): a row in the store per request, named so the test can count, on
/// each cluster directly, which landed where.
/// </para>
/// <para>
/// <c>Needs=StandbyStore</c>: CI has PostgreSQL's client and no server binaries to make clusters from, so it runs none
/// of these and says so.
/// </para>
/// </remarks>
[Trait("Needs", "StandbyStore")]
public sealed class TheStoreFailsOverTests(ITestOutputHelper output)
{
    private static readonly Dictionary<string, string> TwoNodes = new() { ["Graticula__Nodes"] = "2" };

    /// <summary>
    /// Conditions 1, 2 and 4 on a site of one node — the case with no majority (§5.4): the primary is killed, the node
    /// and the standby agree, the standby is promoted, writes resume on it; the old primary comes back read-write on the
    /// old timeline, first in the connection string, and nothing is written to it; rewound, it streams from the new one.
    /// </summary>
    [Fact]
    public async Task A_killed_primary_is_replaced_by_its_standby_and_never_written_to_again()
    {
        await using StandbyStore store = await StandbyStore.StartAsync();
        TwoNodeSite site = new(build: null, migrate: true, database: store.Hosts());

        try
        {
            await site.InitializeAsync();
            TwoNodeSite.Node node = await site.StartAsync("ha-one");
            string token = await node.SignInAsync();
            string schema = site.Schema;

            for (int i = 0; i < 5; i++)
            {
                await WriteAsync(node, token, "before", i);
            }

            await StreamedAsync(store, schema, "before", 5);
            JsonElement before = await StoreReportAsync(node, token);
            Assert.Equal("primary", RoleOf(before, store.PrimaryPort));
            Assert.Equal("standby", RoleOf(before, store.StandbyPort));

            // Condition 1: kill the primary and time the first write the server accepts.
            Stopwatch clock = Stopwatch.StartNew();
            await store.KillAsync(store.PrimaryData);
            int attempt = 0;
            TimeSpan firstWrite = TimeSpan.Zero;

            while (clock.Elapsed < TimeSpan.FromSeconds(90))
            {
                if (await TryWriteAsync(node, token, "after", attempt++))
                {
                    firstWrite = clock.Elapsed;
                    break;
                }

                await Task.Delay(100);
            }

            Assert.True(firstWrite > TimeSpan.Zero, $"No write succeeded within 90 s of the kill.\n{node.Log}");
            output.WriteLine(string.Create(CultureInfo.InvariantCulture,
                $"Killed primary to first accepted write: {firstWrite.TotalSeconds:0.00} s ({attempt} attempts)."));

            Assert.False(await StandbyStore.ScalarAsync<bool>(store.StandbyPort, "select pg_is_in_recovery()", "postgres"),
                "The standby was not promoted.");
            JsonElement after = await StoreReportAsync(node, token);
            Assert.Equal("primary", RoleOf(after, store.StandbyPort));
            JsonElement last = after.GetProperty("lastFailover");
            Assert.Equal("automatic", last.GetProperty("how").GetString());
            Assert.Equal("ha-one", last.GetProperty("decidedBy").GetString());
            Assert.Equal(2, last.GetProperty("timeline").GetInt32());
            Assert.Equal(1L, await StandbyStore.ScalarAsync<long>(store.StandbyPort, $"select count(*) from {schema}.store_failover"));

            // Condition 2: the old primary returns as it was -- read-write, timeline 1, first in the connection string.
            await store.StartAsync(store.PrimaryData);
            Assert.False(await StandbyStore.ScalarAsync<bool>(store.PrimaryPort, "select pg_is_in_recovery()", "postgres"));
            long onOldBefore = await CountAsync(store, store.PrimaryPort, schema, "ha-%");

            for (int i = 0; i < 20; i++)
            {
                await WriteAsync(node, token, "returned", i);
            }

            Assert.Equal(onOldBefore, await CountAsync(store, store.PrimaryPort, schema, "ha-%"));
            Assert.Equal(20L, await CountAsync(store, store.StandbyPort, schema, "ha-returned-%"));
            await TwoNodeSite.Node.UntilAsync(
                () => StandbyStore.ScalarAsync<string>(store.PrimaryPort, "show default_transaction_read_only", "postgres"),
                fenced => fenced == "on", TimeSpan.FromSeconds(10), "The old primary being fenced");
            Assert.Equal("fenced", RoleOf(await StoreReportAsync(node, token), store.PrimaryPort));
            Assert.Contains("came back as a primary on timeline 1", node.Log, StringComparison.Ordinal);

            // Condition 4: rewound against the new primary, it is its standby and streams; writes keep going.
            await store.StopAsync(store.PrimaryData);
            StandbyStore.Relay back = store.RelayTo(store.StandbyPort);
            await store.RejoinAsync(store.PrimaryData, store.PrimaryPort, store.StandbyPort, back);
            await StandbyStore.UntilStreamingAsync(store.PrimaryPort, TimeSpan.FromSeconds(30));
            Assert.True(await StandbyStore.ScalarAsync<bool>(store.PrimaryPort, "select pg_is_in_recovery()", "postgres"));

            for (int i = 0; i < 5; i++)
            {
                await WriteAsync(node, token, "rejoined", i);
            }

            await TwoNodeSite.Node.UntilAsync(
                () => CountAsync(store, store.PrimaryPort, schema, "ha-rejoined-%"),
                n => n == 5, TimeSpan.FromSeconds(10), "The rejoined standby receiving the writes");
            Assert.Equal(20L, await CountAsync(store, store.PrimaryPort, schema, "ha-returned-%"));
            await TwoNodeSite.Node.UntilAsync(
                async () => RoleOf(await StoreReportAsync(node, token), store.PrimaryPort),
                role => role == "standby", TimeSpan.FromSeconds(10), "The report naming the rejoined host a standby");

            // On the timeline it receives, the new primary's, not its last checkpoint's (found on Docker, condition 7).
            await TwoNodeSite.Node.UntilAsync(
                async () => TimelineOf(await StoreReportAsync(node, token), store.PrimaryPort),
                timeline => timeline == 2, TimeSpan.FromSeconds(10), "The report giving the rejoined standby timeline 2");
        }
        finally
        {
            await DisposeQuietlyAsync(site);
        }
    }

    /// <summary>
    /// Condition 1 and §5.4 on a site of two nodes: both lose the primary, ask each other, agree, and one promotes;
    /// both write to the new primary.
    /// </summary>
    [Fact]
    public async Task Two_nodes_that_both_lose_the_primary_agree_and_promote_the_standby()
    {
        await using StandbyStore store = await StandbyStore.StartAsync();
        TwoNodeSite site = new(build: null, migrate: true, database: store.Hosts());

        try
        {
            await site.InitializeAsync();
            TwoNodeSite.Node a = await site.StartAsync("ha-a", TwoNodes);
            TwoNodeSite.Node b = await site.StartAsync("ha-b", TwoNodes);
            string ta = await a.SignInAsync();
            string tb = await b.SignInAsync();

            // Each must have read the other as a peer from the store before the primary goes.
            await Task.Delay(TimeSpan.FromSeconds(12));

            Stopwatch clock = Stopwatch.StartNew();
            await store.KillAsync(store.PrimaryData);
            TimeSpan firstWrite = TimeSpan.Zero;
            int attempt = 0;

            while (clock.Elapsed < TimeSpan.FromSeconds(90))
            {
                if (await TryWriteAsync(a, ta, "two", attempt++))
                {
                    firstWrite = clock.Elapsed;
                    break;
                }

                await Task.Delay(100);
            }

            Assert.True(firstWrite > TimeSpan.Zero, $"No write succeeded within 90 s.\nA:\n{a.Log}\nB:\n{b.Log}");
            output.WriteLine(string.Create(CultureInfo.InvariantCulture,
                $"Two nodes: killed primary to first accepted write: {firstWrite.TotalSeconds:0.00} s."));

            await TwoNodeSite.Node.UntilAsync(() => TryWriteAsync(b, tb, "two-b", 0), done => done, TimeSpan.FromSeconds(20),
                "A write through the second node");
            Assert.Equal(1L, await StandbyStore.ScalarAsync<long>(store.StandbyPort, $"select count(*) from {site.Schema}.store_failover"));
        }
        finally
        {
            await DisposeQuietlyAsync(site);
        }
    }

    /// <summary>
    /// Condition 3: a node that loses the primary while the standby still streams from it promotes nothing — the
    /// standby's vote says the primary is alive — and writes resume on the same primary once the path mends.
    /// </summary>
    [Fact]
    public async Task A_node_cut_from_a_live_primary_holds_while_the_standby_still_streams()
    {
        await using StandbyStore store = await StandbyStore.StartAsync();
        StandbyStore.Relay path = store.RelayTo(store.PrimaryPort);
        TwoNodeSite site = new(build: null, migrate: true, database: store.Hosts(primaryVia: path.Port));

        try
        {
            await site.InitializeAsync();
            TwoNodeSite.Node node = await site.StartAsync("ha-cut");
            string token = await node.SignInAsync();
            await WriteAsync(node, token, "held", 0);

            path.Cut();
            (int status, string body) = await TwoNodeSite.Node.UntilAsync(
                () => node.SendAsync(HttpMethod.Get, "/healthz/ready", null),
                r => r.Status == 503 && r.Body.Contains("still streams", StringComparison.Ordinal),
                TimeSpan.FromSeconds(20), "Readiness naming the held failover");
            Assert.Contains("\"state\":\"store-failover\"", body, StringComparison.Ordinal);
            Assert.Equal(503, status);

            await Task.Delay(TimeSpan.FromSeconds(5));
            Assert.True(await StandbyStore.ScalarAsync<bool>(store.StandbyPort, "select pg_is_in_recovery()", "postgres"),
                "The standby was promoted beside a live primary.");

            path.Mend();

            // The vote holds the primary out for its 30 s (§5.4); then writes go back to it.
            await TwoNodeSite.Node.UntilAsync(() => TryWriteAsync(node, token, "mended", 0), done => done,
                TimeSpan.FromSeconds(60), "A write once the path mended");
            Assert.Equal(1L, await CountAsync(store, store.PrimaryPort, site.Schema, "ha-mended-%"));
        }
        finally
        {
            await DisposeQuietlyAsync(site);
        }
    }

    /// <summary>
    /// Condition 3 on two nodes: the standby has lost the primary too, but the other node still reaches it — so the
    /// node cut off holds, naming the node that disagrees, and nothing is promoted.
    /// </summary>
    [Fact]
    public async Task A_node_that_still_reaches_the_primary_stops_the_other_from_promoting()
    {
        await using StandbyStore store = await StandbyStore.StartAsync();
        StandbyStore.Relay path = store.RelayTo(store.PrimaryPort);

        // Node A reaches the primary through the relay; node B directly. Both read the same store.
        Func<string> logs = () => "";
        TwoNodeSite site = new(build: null, migrate: true, database: store.Hosts());

        try
        {
            await site.InitializeAsync();
            TwoNodeSite.Node a = await site.StartAsync("ha-cut-a", new Dictionary<string, string>(TwoNodes)
            {
                ["Graticula__PlatformStore"] = new Npgsql.NpgsqlConnectionStringBuilder(store.Hosts(primaryVia: path.Port))
                {
                    SearchPath = site.Schema,
                }.ConnectionString,
            });
            TwoNodeSite.Node b = await site.StartAsync("ha-live-b", TwoNodes);
            logs = () => "A:" + Environment.NewLine + a.Log + Environment.NewLine + "B:" + Environment.NewLine + b.Log;
            await Task.Delay(TimeSpan.FromSeconds(12));

            path.Cut();
            store.StandbyLink.Cut();

            await TwoNodeSite.Node.UntilAsync(
                () => a.SendAsync(HttpMethod.Get, "/healthz/ready", null),
                r => r.Status == 503 && r.Body.Contains("node 'ha-live-b' still reaches the primary", StringComparison.Ordinal),
                TimeSpan.FromSeconds(30), "Node A holding the failover because node B disagrees");
            Assert.Contains("still reaches the primary", a.Log, StringComparison.Ordinal);
            Assert.True(await StandbyStore.ScalarAsync<bool>(store.StandbyPort, "select pg_is_in_recovery()", "postgres"),
                "The standby was promoted while a node still wrote to the primary.");

            string tb = await b.SignInAsync();
            Assert.True(await TryWriteAsync(b, tb, "live", 0), "Node B, which reaches the primary, could not write.");
        }
        catch
        {
            output.WriteLine(logs());
            throw;
        }
        finally
        {
            store.StandbyLink.Mend();
            await DisposeQuietlyAsync(site);
        }
    }

    /// <summary>
    /// D-496: a node that has never run, started while the old primary is back read-write and the new one is unreachable,
    /// with no other node running to fence it. It reads the site's newest timeline from the shared server directories,
    /// so it refuses and fences the old primary instead of writing to it; and it serves once the new primary returns.
    /// Without the site's file it knew no timeline, took the old primary for the primary and served on it.
    /// </summary>
    [Fact]
    public async Task A_node_that_never_ran_reads_the_sites_timeline_and_never_writes_to_a_returned_old_primary()
    {
        await using StandbyStore store = await StandbyStore.StartAsync();
        TwoNodeSite site = new(build: null, migrate: true, database: store.Hosts());
        string shared = Path.Combine(Path.GetTempPath(), site.Schema, "shared");
        Directory.CreateDirectory(shared);
        Dictionary<string, string> sharing = new() { ["Graticula__ServerDirectories"] = shared };

        try
        {
            await site.InitializeAsync();
            TwoNodeSite.Node first = await site.StartAsync("ha-first", sharing);
            string token = await first.SignInAsync();
            await WriteAsync(first, token, "first", 0);
            await StreamedAsync(store, site.Schema, "first", 1);

            await store.KillAsync(store.PrimaryData);
            await TwoNodeSite.Node.UntilAsync(() => TryWriteAsync(first, token, "promoted", 0), done => done,
                TimeSpan.FromSeconds(90), "A write after the failover");
            string remembered = await File.ReadAllTextAsync(Path.Combine(shared, "store-epoch.json"));
            Assert.Contains(":2", remembered, StringComparison.Ordinal);

            // Everything that knows timeline 2 goes: the node, and the new primary. The old primary returns as it was.
            first.Kill();
            await store.StopAsync(store.StandbyData);
            await store.StartAsync(store.PrimaryData);
            Assert.False(await StandbyStore.ScalarAsync<bool>(store.PrimaryPort, "select pg_is_in_recovery()", "postgres"));

            TwoNodeSite.Node fresh = site.Launched("ha-fresh", sharing);
            string? refused = await fresh.WaitRefusingAsync(TimeSpan.FromSeconds(90));
            Assert.True(refused == "store-unreachable", $"The new node answered '{refused}' rather than refusing.\n{fresh.Log}");
            await TwoNodeSite.Node.UntilAsync(
                () => StandbyStore.ScalarAsync<string>(store.PrimaryPort, "show default_transaction_read_only", "postgres"),
                fenced => fenced == "on", TimeSpan.FromSeconds(10), "The new node fencing the old primary");
            Assert.Equal(0L, await StandbyStore.ScalarAsync<long>(
                store.PrimaryPort, $"select count(*) from {site.Schema}.site_node where name = 'ha-fresh'"));

            // The new primary returns, and the node that never ran serves on it.
            await store.StartAsync(store.StandbyData);
            await TwoNodeSite.Node.UntilAsync(
                () => fresh.SendAsync(HttpMethod.Get, "/healthz/ready", null), r => r.Status == 200,
                TimeSpan.FromSeconds(60), "The new node serving once the new primary is back");
            string freshToken = await fresh.SignInAsync();
            await WriteAsync(fresh, freshToken, "fresh", 0);
            Assert.Equal(1L, await CountAsync(store, store.StandbyPort, site.Schema, "ha-fresh-%"));
            Assert.Equal(0L, await CountAsync(store, store.PrimaryPort, site.Schema, "ha-fresh-%"));
        }
        finally
        {
            await DisposeQuietlyAsync(site);
        }
    }

    /// <summary>
    /// D-496 where the site shares no server directories: a node that has never run starts while the new primary is
    /// unreachable and the old one has returned read-write on timeline 1, with no other node running. It remembers no
    /// timeline and has nowhere to read one from, so it writes to no primary until it has reached every host the store
    /// names — it refuses rather than take the old primary for the current one — and serves on the new primary, fencing
    /// the old, once the new one returns. Before, it took the old primary for the primary and wrote to it.
    /// </summary>
    [Fact]
    public async Task A_node_that_remembers_nothing_writes_to_no_primary_until_it_has_reached_every_host()
    {
        await using StandbyStore store = await StandbyStore.StartAsync();
        TwoNodeSite site = new(build: null, migrate: true, database: store.Hosts());

        try
        {
            await site.InitializeAsync();
            TwoNodeSite.Node first = await site.StartAsync("ha-first");
            string token = await first.SignInAsync();
            await WriteAsync(first, token, "first", 0);
            await StreamedAsync(store, site.Schema, "first", 1);

            await store.KillAsync(store.PrimaryData);
            await TwoNodeSite.Node.UntilAsync(() => TryWriteAsync(first, token, "promoted", 0), done => done,
                TimeSpan.FromSeconds(90), "A write after the failover");

            // Everything that knows timeline 2 goes: the node, and the new primary. The old primary returns as it was.
            first.Kill();
            await store.StopAsync(store.StandbyData);
            await store.StartAsync(store.PrimaryData);
            Assert.False(await StandbyStore.ScalarAsync<bool>(store.PrimaryPort, "select pg_is_in_recovery()", "postgres"));

            TwoNodeSite.Node fresh = site.Launched("ha-amnesiac");
            string? refused = await fresh.WaitRefusingAsync(TimeSpan.FromSeconds(90));
            Assert.True(refused == "store-unreachable", $"The new node answered '{refused}' rather than refusing.\n{fresh.Log}");
            Assert.Contains("remembers no timeline", fresh.Log, StringComparison.Ordinal);

            // Refusing for longer than a round of probes or a re-check, and still nothing written to the old primary.
            await Task.Delay(TimeSpan.FromSeconds(12));
            Assert.Equal(0L, await StandbyStore.ScalarAsync<long>(
                store.PrimaryPort, $"select count(*) from {site.Schema}.site_node where name = 'ha-amnesiac'"));

            // The new primary returns: the node reaches both, fences the old and serves on the new.
            await store.StartAsync(store.StandbyData);
            await TwoNodeSite.Node.UntilAsync(
                () => fresh.SendAsync(HttpMethod.Get, "/healthz/ready", null), r => r.Status == 200,
                TimeSpan.FromSeconds(60), "The new node serving once the new primary is back");
            Assert.Equal("on", await StandbyStore.ScalarAsync<string>(store.PrimaryPort, "show default_transaction_read_only", "postgres"));
            string freshToken = await fresh.SignInAsync();
            await WriteAsync(fresh, freshToken, "amnesiac", 0);
            Assert.Equal(1L, await CountAsync(store, store.StandbyPort, site.Schema, "ha-amnesiac-%"));
            Assert.Equal(0L, await CountAsync(store, store.PrimaryPort, site.Schema, "ha-amnesiac-%"));
        }
        finally
        {
            await DisposeQuietlyAsync(site);
        }
    }

    /// <summary>
    /// D-564: a node that served on timeline 1, was stopped, and slept through a failover to timeline 2 that another node
    /// made, starts while the new primary is unreachable and the old one has come back read-write — restarted — with no
    /// other node running to fence it. It remembers timeline 1, so the timeline alone would let it write to the old
    /// primary; it finds that primary restarted since it last wrote there while a named host does not answer, refuses,
    /// writes nothing to it, and serves on the new primary once that returns. Before, it served on the old primary.
    /// </summary>
    [Fact]
    public async Task A_node_that_slept_through_a_failover_does_not_write_to_the_returned_old_primary()
    {
        await using StandbyStore store = await StandbyStore.StartAsync();
        TwoNodeSite site = new(build: null, migrate: true, database: store.Hosts());
        string stop = Path.Combine(Path.GetTempPath(), site.Schema + "-stop-ha-sleeper");
        string remembered = Path.Combine(Path.GetTempPath(), site.Schema, "ha-sleeper", "state", "store-primary.json");

        try
        {
            await site.InitializeAsync();
            TwoNodeSite.Node sleeper = await site.StartAsync(
                "ha-sleeper", new Dictionary<string, string>(TwoNodes) { ["GRATICULA_TEST_STOP_FILE"] = stop });
            TwoNodeSite.Node waker = await site.StartAsync("ha-waker", TwoNodes);
            string token = await waker.SignInAsync();
            await WriteAsync(waker, token, "before", 0);
            await StreamedAsync(store, site.Schema, "before", 1);
            await TwoNodeSite.Node.UntilAsync(() => Task.FromResult(File.Exists(remembered)), kept => kept,
                TimeSpan.FromSeconds(10), "The sleeper keeping the start of the primary it writes to");

            // The sleeper stops on purpose, so it does not hold the failover (D-497); the primary is killed; the waker and
            // the standby agree, and the standby is promoted to timeline 2 while the sleeper is down.
            await File.WriteAllTextAsync(stop, "stop");
            Assert.True(await sleeper.WaitExitAsync(TimeSpan.FromSeconds(30)), "the sleeper did not stop:\n" + sleeper.Log);
            await store.KillAsync(store.PrimaryData);
            try
            {
                await TwoNodeSite.Node.UntilAsync(() => TryWriteAsync(waker, token, "promoted", 0), done => done,
                    TimeSpan.FromSeconds(90), "A write after the failover");
            }
            catch (Exception failed) when (failed is not OutOfMemoryException)
            {
                throw new InvalidOperationException(failed.Message + "\nThe waker's log:\n" + waker.Log, failed);
            }

            Assert.Equal(2, await StandbyStore.ScalarAsync<int>(store.StandbyPort, $"select timeline from {site.Schema}.store_failover"));

            // Everything that knows timeline 2 goes: the waker, and the new primary. The old primary returns as it was.
            waker.Kill();
            await store.StopAsync(store.StandbyData);
            await store.StartAsync(store.PrimaryData);
            Assert.False(await StandbyStore.ScalarAsync<bool>(store.PrimaryPort, "select pg_is_in_recovery()", "postgres"));
            DateTime lastSeen = await LastSeenAsync(store.PrimaryPort, site.Schema, "ha-sleeper");

            TwoNodeSite.Node again = site.Launched("ha-sleeper");
            string? refused = await again.WaitRefusingAsync(TimeSpan.FromSeconds(90));
            Assert.True(refused == "store-unreachable", $"The sleeper answered '{refused}' rather than refusing.\n{again.Log}");
            Assert.Contains("has restarted since this node last wrote to it", again.Log, StringComparison.Ordinal);

            // Refusing for longer than a round of probes or a re-check, and its row on the old primary untouched.
            await Task.Delay(TimeSpan.FromSeconds(12));
            Assert.Equal(lastSeen, await LastSeenAsync(store.PrimaryPort, site.Schema, "ha-sleeper"));

            // The new primary returns: the sleeper reaches both, fences the old and serves on the new.
            await store.StartAsync(store.StandbyData);
            await TwoNodeSite.Node.UntilAsync(
                () => again.SendAsync(HttpMethod.Get, "/healthz/ready", null), r => r.Status == 200,
                TimeSpan.FromSeconds(60), "The sleeper serving once the new primary is back");
            Assert.Equal("on", await StandbyStore.ScalarAsync<string>(store.PrimaryPort, "show default_transaction_read_only", "postgres"));
            string againToken = await again.SignInAsync();
            await WriteAsync(again, againToken, "awake", 0);
            Assert.Equal(1L, await CountAsync(store, store.StandbyPort, site.Schema, "ha-awake-%"));
            Assert.Equal(0L, await CountAsync(store, store.PrimaryPort, site.Schema, "ha-awake-%"));
        }
        finally
        {
            File.Delete(stop);
            await DisposeQuietlyAsync(site);
        }
    }

    private static Task<DateTime> LastSeenAsync(int port, string schema, string node) =>
        StandbyStore.ScalarAsync<DateTime>(port, $"select last_seen from {schema}.site_node where name = '{node}'");

    /// <summary>
    /// D-497's bounded half: a node stopped on purpose shortly before the primary is lost does not hold the failover. It
    /// marks itself down and announces it as it stops, the other node reads its witnesses again within a round, and
    /// promotes with the standby's vote and its own. Before, the stopped node stayed on the list read while the primary
    /// answered — up to forty seconds — and its silence held the failover until an administrator promoted.
    /// </summary>
    [Fact]
    public async Task A_node_stopped_on_purpose_before_the_primary_is_lost_does_not_hold_the_failover()
    {
        await using StandbyStore store = await StandbyStore.StartAsync();
        TwoNodeSite site = new(build: null, migrate: true, database: store.Hosts());
        string stop = Path.Combine(Path.GetTempPath(), site.Schema + "-stop-ha-b");

        try
        {
            await site.InitializeAsync();
            TwoNodeSite.Node a = await site.StartAsync("ha-a", TwoNodes);
            TwoNodeSite.Node b = await site.StartAsync("ha-b", new Dictionary<string, string>(TwoNodes) { ["GRATICULA_TEST_STOP_FILE"] = stop });
            string ta = await a.SignInAsync();

            // Each has read the other as a witness while the primary answered.
            await Task.Delay(TimeSpan.FromSeconds(12));

            await File.WriteAllTextAsync(stop, "stop");
            Assert.True(await b.WaitExitAsync(TimeSpan.FromSeconds(30)), "node b did not stop:\n" + b.Log);

            // A second and a half later — well inside the ten seconds between two ordinary reads of the witnesses.
            await Task.Delay(TimeSpan.FromSeconds(1.5));
            await store.KillAsync(store.PrimaryData);

            await TwoNodeSite.Node.UntilAsync(() => TryWriteAsync(a, ta, "after-stop", 0), done => done,
                TimeSpan.FromSeconds(60), "A write after the failover, with node b stopped");
            Assert.DoesNotContain("node 'ha-b' did not answer", a.Log, StringComparison.Ordinal);
            Assert.Equal("automatic", await StandbyStore.ScalarAsync<string>(store.StandbyPort, $"select how from {site.Schema}.store_failover"));
        }
        finally
        {
            File.Delete(stop);
            await DisposeQuietlyAsync(site);
        }
    }

    /// <summary>
    /// D-497's sub-second residue: the primary is killed the moment the stopping node has said it is leaving — before the
    /// other's next round could read the store again, and so before it ever can. The announcement itself takes the
    /// stopped node off the witnesses (<c>SiteAnnouncements.Left</c>), so the failover is not held by its silence. Before,
    /// the witness list kept it, the store was gone, and the failover was held until an administrator promoted.
    /// </summary>
    [Fact]
    public async Task A_node_stopped_the_moment_before_the_primary_is_lost_does_not_hold_the_failover()
    {
        await using StandbyStore store = await StandbyStore.StartAsync();
        TwoNodeSite site = new(build: null, migrate: true, database: store.Hosts());
        string stop = Path.Combine(Path.GetTempPath(), site.Schema + "-stop-ha-d");

        try
        {
            await site.InitializeAsync();
            TwoNodeSite.Node c = await site.StartAsync("ha-c", TwoNodes);
            TwoNodeSite.Node d = await site.StartAsync("ha-d", new Dictionary<string, string>(TwoNodes) { ["GRATICULA_TEST_STOP_FILE"] = stop });
            string tc = await c.SignInAsync();

            // Each has read the other as a witness while the primary answered.
            await Task.Delay(TimeSpan.FromSeconds(12));

            await File.WriteAllTextAsync(stop, "stop");
            Stopwatch leaving = Stopwatch.StartNew();
            while (!d.Log.Contains("is stopping and has told the site so", StringComparison.Ordinal))
            {
                Assert.True(leaving.Elapsed < TimeSpan.FromSeconds(30), "node d did not say it was leaving:\n" + d.Log);
                await Task.Delay(10);
            }

            await store.KillAsync(store.PrimaryData);

            await TwoNodeSite.Node.UntilAsync(() => TryWriteAsync(c, tc, "after-leave", 0), done => done,
                TimeSpan.FromSeconds(60), "A write after the failover, with node d gone");
            Assert.DoesNotContain("node 'ha-d' did not answer", c.Log, StringComparison.Ordinal);
            Assert.Equal("automatic", await StandbyStore.ScalarAsync<string>(store.StandbyPort, $"select how from {site.Schema}.store_failover"));
        }
        finally
        {
            File.Delete(stop);
            await DisposeQuietlyAsync(site);
        }
    }

    /// <summary>
    /// §5.7: with <c>Graticula:StoreFailover=manual</c> a lost primary is not replaced until an administrator promotes
    /// the standby with <c>graticula store promote</c> — refused while the primary answers, done once it is gone, and
    /// recorded as manual. <b>A command, because this test found the admin route could never work</b>: it answered 401,
    /// since with the primary gone no session can be read.
    /// </summary>
    [Fact]
    public async Task A_manual_site_waits_for_an_administrator_to_promote_the_standby()
    {
        await using StandbyStore store = await StandbyStore.StartAsync();
        TwoNodeSite site = new(build: null, migrate: true, database: store.Hosts());

        try
        {
            await site.InitializeAsync();
            TwoNodeSite.Node node = await site.StartAsync("ha-manual", new Dictionary<string, string> { ["Graticula__StoreFailover"] = "manual" });
            string token = await node.SignInAsync();

            (int refused, string said) = await site.RunAsync(["store", "promote"]);
            Assert.True(refused == 1, $"store promote beside a live primary exited {refused}: {said}");
            Assert.Contains("can still write to the primary", said, StringComparison.Ordinal);

            await store.KillAsync(store.PrimaryData);
            await TwoNodeSite.Node.UntilAsync(
                () => node.SendAsync(HttpMethod.Get, "/healthz/ready", null),
                r => r.Status == 503 && r.Body.Contains("manual", StringComparison.Ordinal),
                TimeSpan.FromSeconds(20), "Readiness saying the failover waits for an administrator");
            await Task.Delay(TimeSpan.FromSeconds(3));
            Assert.True(await StandbyStore.ScalarAsync<bool>(store.StandbyPort, "select pg_is_in_recovery()", "postgres"),
                "A manual site promoted on its own.");

            (int promoted, string body) = await site.RunAsync(["store", "promote"]);
            Assert.True(promoted == 0, $"store promote exited {promoted}: {body}");
            Assert.Contains("is the primary now, on timeline 2", body, StringComparison.Ordinal);

            await TwoNodeSite.Node.UntilAsync(() => TryWriteAsync(node, token, "manual", 0), done => done,
                TimeSpan.FromSeconds(30), "A write after the administrator promoted");
            Assert.Equal("manual", await StandbyStore.ScalarAsync<string>(store.StandbyPort, $"select how from {site.Schema}.store_failover"));
        }
        finally
        {
            await DisposeQuietlyAsync(site);
        }
    }

    private static async Task<bool> TryWriteAsync(TwoNodeSite.Node node, string token, string what, int i)
    {
        try
        {
            (int status, _) = await node.SendAsync(HttpMethod.Post, "/admin/groups", token, new
            {
                name = string.Create(CultureInfo.InvariantCulture, $"ha-{what}-{i}-{Guid.NewGuid():N}")[..40],
                title = "ADR-319 " + what,
            });
            return status is >= 200 and < 300;
        }
        catch (Exception e) when (e is HttpRequestException or TaskCanceledException)
        {
            return false;
        }
    }

    private static async Task WriteAsync(TwoNodeSite.Node node, string token, string what, int i)
    {
        string name = string.Create(CultureInfo.InvariantCulture, $"ha-{what}-{i}-{Guid.NewGuid():N}")[..40];
        (int status, string body) = await node.SendAsync(HttpMethod.Post, "/admin/groups", token, new { name, title = "ADR-319 " + what });
        Assert.True(status is >= 200 and < 300, $"Writing {name} through {node.Name} answered {status}: {body}");
    }

    private static Task<long> CountAsync(StandbyStore store, int port, string schema, string like) =>
        StandbyStore.ScalarAsync<long>(port, $"select count(*) from {schema}.sharing_group where name like '{like}'");

    private static async Task StreamedAsync(StandbyStore store, string schema, string what, long expected) =>
        await TwoNodeSite.Node.UntilAsync(() => CountAsync(store, store.StandbyPort, schema, $"ha-{what}-%"),
            n => n == expected, TimeSpan.FromSeconds(10), "The standby receiving the writes");

    private static async Task<JsonElement> StoreReportAsync(TwoNodeSite.Node node, string token)
    {
        (int status, string body) = await node.SendAsync(HttpMethod.Get, "/admin/site/store", token);
        Assert.True(status == 200, $"/admin/site/store answered {status}: {body}");
        return JsonDocument.Parse(body).RootElement.Clone();
    }

    private static string? RoleOf(JsonElement report, int port)
    {
        foreach (JsonElement host in report.GetProperty("hosts").EnumerateArray())
        {
            if (host.GetProperty("address").GetString()!.EndsWith(":" + port.ToString(CultureInfo.InvariantCulture), StringComparison.Ordinal))
            {
                return host.GetProperty("role").GetString();
            }
        }

        return null;
    }

    private static int? TimelineOf(JsonElement report, int port)
    {
        foreach (JsonElement host in report.GetProperty("hosts").EnumerateArray())
        {
            if (host.GetProperty("address").GetString()!.EndsWith(":" + port.ToString(CultureInfo.InvariantCulture), StringComparison.Ordinal))
            {
                return host.GetProperty("timeline").ValueKind == JsonValueKind.Number ? host.GetProperty("timeline").GetInt32() : null;
            }
        }

        return null;
    }

    private static async Task DisposeQuietlyAsync(TwoNodeSite site)
    {
        try
        {
            await site.DisposeAsync();
        }
        catch (Exception e) when (e is Npgsql.NpgsqlException or InvalidOperationException)
        {
            // The schema lives in clusters this test stops and deletes anyway.
        }
    }
}
