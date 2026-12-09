using System;
using System.Collections.Generic;
using System.Linq;
using System.Net.Http;
using System.Text.Json;
using System.Threading.Tasks;
using Xunit;
using Xunit.Abstractions;

namespace Graticula.Host.Tests;

/// <summary>
/// D-515: a track's first observations POSTed to two nodes of a site in the same moment leave one row in the stream's
/// latest-per-track layer, not one per node — the site-wide advisory lock <c>StreamLatestWriter</c> takes in the store.
/// </summary>
/// <remarks>
/// <b>The control is the same test with the lock taken out</b>: with <c>LockAsync</c> not called, the per-node semaphore
/// alone left 28 of 30 tracks with two rows (run by hand, 2026-12-10).
/// </remarks>
[Trait("Needs", "TwoNodes")]
public sealed class AStreamKeepsOneLatestRowPerTrackOnEveryNodeTests(ITestOutputHelper output) : IAsyncLifetime
{
    private readonly TwoNodeSite _site = new();
    private TwoNodeSite.Node _a = null!;
    private TwoNodeSite.Node _b = null!;

    /// <inheritdoc/>
    public async Task InitializeAsync()
    {
        Dictionary<string, string> settings = new() { ["Graticula__Nodes"] = "2" };
        await _site.InitializeAsync();
        _a = await _site.StartAsync("latest-a", settings);
        _b = await _site.StartAsync("latest-b", settings);
    }

    /// <inheritdoc/>
    public Task DisposeAsync() => _site.DisposeAsync();

    [Fact]
    public async Task A_new_tracks_first_observations_on_both_nodes_at_once_leave_one_row()
    {
        string token = await _a.SignInAsync();
        string tokenB = await _b.SignInAsync();
        string name = "zz_latest_" + Guid.NewGuid().ToString("N")[..8];

        (int defined, string design) = await _a.SendAsync(HttpMethod.Post, "/admin/hosted/define", token, new
        {
            name,
            geometryType = "Point",
            srid = 4326,
            fields = new object[] { new { name = "track_id", type = "text", nullable = true } },
            sharing = "private",
        });
        Assert.True(defined is 200 or 201, $"defining {name} answered {defined}: {design}");
        string feature = JsonDocument.Parse(design).RootElement.GetProperty("services").GetProperty("feature").GetString()!;
        string[] parts = feature.Split('/', StringSplitOptions.RemoveEmptyEntries);

        (int made, string body) = await _a.SendAsync(HttpMethod.Post, "/content/streams", token, new
        {
            title = "Latest on two nodes",
            geometryType = "esriGeometryPoint",
            wkid = 4326,
            trackIdField = "track_id",
            fields = new object[]
            {
                new { name = "track_id", type = "esriFieldTypeString", nullable = false },
                new { name = "seq", type = "esriFieldTypeInteger", nullable = true },
            },
            latest = new { service = parts[2] + "/" + parts[3], layer = 0 },
        });
        Assert.True(made == 201, $"making the stream answered {made}: {body}");
        string stream = JsonDocument.Parse(body).RootElement.GetProperty("id").GetString()!;
        string broadcast = $"/rest/services/hosted/{stream}/StreamServer/broadcast";

        // Each new track's first observation goes to both nodes at once, twice over on each, so both nodes' writers
        // look the track up while no row for it exists.
        const int Tracks = 30;
        for (int t = 0; t < Tracks; t++)
        {
            List<Task<(int Status, string Body)>> posts = [];
            for (int copy = 0; copy < 2; copy++)
            {
                posts.Add(_a.SendAsync(HttpMethod.Post, broadcast, token,
                    new { geometry = new { x = 29.0 + (t * 0.001), y = 41.0 }, attributes = new { track_id = "t-" + t, seq = copy } }));
                posts.Add(_b.SendAsync(HttpMethod.Post, broadcast, tokenB,
                    new { geometry = new { x = 29.0 + (t * 0.001), y = 41.1 }, attributes = new { track_id = "t-" + t, seq = 10 + copy } }));
            }

            foreach ((int status, string said) in await Task.WhenAll(posts))
            {
                Assert.True(status == 200, $"a POST answered {status}: {said}");
            }
        }

        (int read, string rows) = await _a.SendAsync(HttpMethod.Get,
            $"{feature}/query?where=1%3D1&outFields=track_id&resultRecordCount=1000&f=json", token);
        Assert.True(read == 200, $"the query answered {read}: {rows}");
        Dictionary<string, int> perTrack = JsonDocument.Parse(rows).RootElement.GetProperty("features").EnumerateArray()
            .GroupBy(f => f.GetProperty("attributes").GetProperty("track_id").GetString()!)
            .ToDictionary(g => g.Key, g => g.Count());

        output.WriteLine($"{perTrack.Count} tracks, {perTrack.Values.Sum()} rows; doubled: {perTrack.Count(p => p.Value > 1)}.");
        Assert.Equal(Tracks, perTrack.Count);
        Assert.All(perTrack, p => Assert.True(p.Value == 1, $"track {p.Key} has {p.Value} rows (D-515)."));
    }
}
