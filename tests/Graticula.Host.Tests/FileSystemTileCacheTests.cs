using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using Graticula.Tiles;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Time.Testing;
using Xunit;

namespace Graticula.Host.Tests;

/// <summary>
/// The tile cache: what it holds, what it forgets, and what it refuses to break.
/// </summary>
/// <remarks>
/// <para>
/// Against a real temporary directory rather than an abstraction. Most of what
/// can go wrong here is filesystem behaviour — a half-written file, a directory
/// that will not delete, a budget counted from zero after a restart — and none
/// of it appears against an in-memory fake.
/// </para>
/// <para>
/// The tests that matter most are the ones about failing soft. A cache is an
/// optimisation, and ADR-010 §3's rule is that an optimisation which can fail a
/// request is a liability.
/// </para>
/// </remarks>
public sealed class FileSystemTileCacheTests : IDisposable
{
    private readonly string _root = Path.Combine(
        Path.GetTempPath(), "gis-tilecache-" + Guid.NewGuid().ToString("N"));

    private readonly FakeTimeProvider _clock = new();
    private bool _disposed;

    private static readonly Guid Layer = Guid.NewGuid();
    private static readonly Guid Other = Guid.NewGuid();

    private static readonly TimeSpan Lifetime = TimeSpan.FromMinutes(60);

    private FileSystemTileCache Build(long budget = 1_000_000, long perLayer = 1_000_000) =>
        new(_root, budget, perLayer, Lifetime, _clock, NullLoggerFactory.Instance);

    private static TileCacheKey Key(int z = 5, int x = 1, int y = 2, Guid? layer = null) =>
        new(layer ?? Layer, "abcd1234", new TileAddress(z, x, y));

    private static byte[] Tile(int size = 64) => Encoding.UTF8.GetBytes(new string('t', size));

    // ---------- the basics ----------

    [Fact]
    public async Task A_stored_tile_comes_back_byte_for_byte()
    {
        using FileSystemTileCache cache = Build();
        byte[] tile = Tile();

        await cache.WriteAsync(Key(), tile, CancellationToken.None);
        CachedTile found = await cache.ReadAsync(Key(), Lifetime, CancellationToken.None);

        Assert.Equal(TileCacheOutcome.Hit, found.Outcome);
        Assert.Equal(tile, found.Bytes);
    }

    /// <remarks>
    /// <b>ADR-010 §6b's read-back counts what a request would be served</b>: inside the rectangle, of
    /// this layer and fingerprint, and fresh by the same test a read applies. ADR-093.
    /// </remarks>
    [Fact]
    public async Task Fresh_tiles_are_counted_inside_a_rectangle_and_nowhere_else()
    {
        using FileSystemTileCache cache = Build();

        await cache.WriteAsync(Key(z: 3, x: 1, y: 1), Tile(), CancellationToken.None);
        await cache.WriteAsync(Key(z: 3, x: 2, y: 1), [], CancellationToken.None);
        await cache.WriteAsync(Key(z: 3, x: 5, y: 5), Tile(), CancellationToken.None);   // outside
        await cache.WriteAsync(Key(z: 4, x: 1, y: 1), Tile(), CancellationToken.None);   // another level
        await cache.WriteAsync(Key(z: 3, x: 1, y: 2, layer: Other), Tile(), CancellationToken.None);

        TileRange range = new(3, 0, 0, 3, 3);

        Assert.Equal([(1L << 32) + 1, (2L << 32) + 1], cache.FreshIn(Key(z: 3), range, Lifetime).Order());

        // An hour and a second later, every one of them has expired.
        _clock.Advance(Lifetime + TimeSpan.FromSeconds(1));
        Assert.Empty(cache.FreshIn(Key(z: 3), range, Lifetime));
    }

    [Fact]
    public async Task Nothing_stored_is_a_miss()
    {
        using FileSystemTileCache cache = Build();

        Assert.Equal(
            TileCacheOutcome.Miss,
            (await cache.ReadAsync(Key(), Lifetime, CancellationToken.None)).Outcome);
    }

    [Fact]
    public async Task An_empty_tile_is_remembered_as_empty_rather_than_as_nothing()
    {
        // ADR-010 §2's negative caching, and it is not a nicety: most of a
        // sparse layer's pyramid is emptiness, so collapsing Empty into Miss
        // makes the cache useless for the tiles it holds most of.
        using FileSystemTileCache cache = Build();

        await cache.WriteAsync(Key(), [], CancellationToken.None);
        CachedTile found = await cache.ReadAsync(Key(), Lifetime, CancellationToken.None);

        Assert.Equal(TileCacheOutcome.Empty, found.Outcome);
        Assert.True(found.Answered, "an empty tile is an answer, so the caller must not rebuild it");
    }

    [Fact]
    public async Task Two_tiles_of_the_same_layer_do_not_collide()
    {
        using FileSystemTileCache cache = Build();

        await cache.WriteAsync(Key(x: 1), Tile(10), CancellationToken.None);
        await cache.WriteAsync(Key(x: 2), Tile(20), CancellationToken.None);

        Assert.Equal(10, (await cache.ReadAsync(Key(x: 1), Lifetime, CancellationToken.None)).Bytes.Length);
        Assert.Equal(20, (await cache.ReadAsync(Key(x: 2), Lifetime, CancellationToken.None)).Bytes.Length);
    }

    // ---------- expiry ----------

    [Fact]
    public async Task An_entry_past_its_lifetime_is_a_miss()
    {
        using FileSystemTileCache cache = Build();

        await cache.WriteAsync(Key(), Tile(), CancellationToken.None);
        _clock.Advance(Lifetime + TimeSpan.FromSeconds(1));

        Assert.Equal(
            TileCacheOutcome.Miss,
            (await cache.ReadAsync(Key(), Lifetime, CancellationToken.None)).Outcome);
    }

    [Fact]
    public async Task An_entry_one_tick_before_its_lifetime_is_still_a_hit()
    {
        using FileSystemTileCache cache = Build();

        await cache.WriteAsync(Key(), Tile(), CancellationToken.None);
        _clock.Advance(Lifetime - TimeSpan.FromSeconds(1));

        Assert.Equal(
            TileCacheOutcome.Hit,
            (await cache.ReadAsync(Key(), Lifetime, CancellationToken.None)).Outcome);
    }

    // ---------- the fingerprint ----------

    [Fact]
    public async Task A_changed_shape_makes_the_old_entries_unreachable_with_no_sweep()
    {
        // ADR-010 §4's structural invalidation, and the reason the fingerprint
        // is in the key rather than tracked somewhere. Nothing has to remember
        // to invalidate: the old bytes simply become garbage.
        using FileSystemTileCache cache = Build();

        TileCacheKey before = new(Layer, "aaaa1111", new TileAddress(5, 1, 2));
        TileCacheKey after = new(Layer, "bbbb2222", new TileAddress(5, 1, 2));

        await cache.WriteAsync(before, Tile(), CancellationToken.None);

        Assert.Equal(
            TileCacheOutcome.Miss,
            (await cache.ReadAsync(after, Lifetime, CancellationToken.None)).Outcome);
    }

    [Fact]
    public void A_fingerprint_changes_when_anything_that_changes_the_bytes_changes()
    {
        string baseline = TileCacheKey.FingerprintOf(3857, "geom", ["a", "b"], 4096, 64);

        Assert.NotEqual(baseline, TileCacheKey.FingerprintOf(4326, "geom", ["a", "b"], 4096, 64));
        Assert.NotEqual(baseline, TileCacheKey.FingerprintOf(3857, "way", ["a", "b"], 4096, 64));
        Assert.NotEqual(baseline, TileCacheKey.FingerprintOf(3857, "geom", ["a"], 4096, 64));
        Assert.NotEqual(baseline, TileCacheKey.FingerprintOf(3857, "geom", ["a", "b"], 512, 64));
        Assert.NotEqual(baseline, TileCacheKey.FingerprintOf(3857, "geom", ["a", "b"], 4096, 8));

        // Order matters: the columns reach ST_AsMVT in this order and a
        // different order can produce a different tag table.
        Assert.NotEqual(baseline, TileCacheKey.FingerprintOf(3857, "geom", ["b", "a"], 4096, 64));
    }

    [Fact]
    public void A_files_own_version_moves_the_fingerprint_so_a_replaced_file_invalidates_its_tiles()
    {
        // GeoParquetTable.Version, not stated here as such — it is whatever string the caller
        // hands in, changed by a replacement and by nothing else.
        string v1 = TileCacheKey.FingerprintOf(3857, "geom", ["a", "b"], 4096, 64, "len=100;mtime=1");
        string v2 = TileCacheKey.FingerprintOf(3857, "geom", ["a", "b"], 4096, 64, "len=140;mtime=2");

        Assert.NotEqual(v1, v2);

        // Every existing caller passes no version, and its fingerprint is unchanged by this
        // parameter existing — a hosted layer's cache is not invalidated by a change nothing
        // about it made.
        Assert.Equal(
            TileCacheKey.FingerprintOf(3857, "geom", ["a", "b"], 4096, 64),
            TileCacheKey.FingerprintOf(3857, "geom", ["a", "b"], 4096, 64, version: null));
    }

    [Fact]
    public void The_same_shape_produces_the_same_fingerprint_every_time()
    {
        // Otherwise every restart invalidates the whole cache, which would look
        // like the cache simply not working.
        Assert.Equal(
            TileCacheKey.FingerprintOf(3857, "geom", ["a", "b"], 4096, 64),
            TileCacheKey.FingerprintOf(3857, "geom", ["a", "b"], 4096, 64));
    }

    // ---------- purging ----------

    [Fact]
    public async Task Purging_a_layer_removes_its_tiles_and_leaves_the_others()
    {
        using FileSystemTileCache cache = Build();

        await cache.WriteAsync(Key(x: 1), Tile(), CancellationToken.None);
        await cache.WriteAsync(Key(x: 2), Tile(), CancellationToken.None);
        await cache.WriteAsync(Key(layer: Other), Tile(), CancellationToken.None);

        Assert.Equal(2, cache.Purge(Layer));

        Assert.Equal(
            TileCacheOutcome.Miss,
            (await cache.ReadAsync(Key(x: 1), Lifetime, CancellationToken.None)).Outcome);
        Assert.Equal(
            TileCacheOutcome.Hit,
            (await cache.ReadAsync(Key(layer: Other), Lifetime, CancellationToken.None)).Outcome);
    }

    /// <remarks>
    /// <b>ADR-186: a purge by address drops what the test says and keeps the rest</b> — of every fingerprint the layer
    /// has, and of no other layer.
    /// </remarks>
    [Fact]
    public async Task Purging_by_address_drops_only_the_addresses_it_names()
    {
        using FileSystemTileCache cache = Build();
        TileCacheKey otherFingerprint = new(Layer, "ffff0000", new TileAddress(5, 1, 2));
        await cache.WriteAsync(Key(x: 1), Tile(), CancellationToken.None);
        await cache.WriteAsync(Key(x: 2), Tile(), CancellationToken.None);
        await cache.WriteAsync(otherFingerprint, Tile(), CancellationToken.None);
        await cache.WriteAsync(Key(x: 1, layer: Other), Tile(), CancellationToken.None);

        Assert.Equal(2, cache.Purge(Layer, address => address.X == 1));

        Assert.Equal(
            TileCacheOutcome.Miss,
            (await cache.ReadAsync(Key(x: 1), Lifetime, CancellationToken.None)).Outcome);
        Assert.Equal(
            TileCacheOutcome.Miss,
            (await cache.ReadAsync(otherFingerprint, Lifetime, CancellationToken.None)).Outcome);
        Assert.Equal(
            TileCacheOutcome.Hit,
            (await cache.ReadAsync(Key(x: 2), Lifetime, CancellationToken.None)).Outcome);
        Assert.Equal(
            TileCacheOutcome.Hit,
            (await cache.ReadAsync(Key(x: 1, layer: Other), Lifetime, CancellationToken.None)).Outcome);
        Assert.Equal(64, cache.Report(Layer).Bytes);
    }

    [Fact]
    public async Task Purging_frees_the_budget_it_was_using()
    {
        using FileSystemTileCache cache = Build();

        await cache.WriteAsync(Key(), Tile(500), CancellationToken.None);
        Assert.Equal(500, cache.Report(Layer).Bytes);

        cache.Purge(Layer);

        Assert.Equal((0, 0L), cache.Report(Layer));
        Assert.Equal((0, 0L), cache.Report(null));
    }

    /// <remarks>
    /// <b>The read path does not consult the index (N2), so a purge is only as good as what it leaves on disk.</b>
    /// The purge used to drop index entries and then delete best-effort, on the claim that a file left behind was
    /// unreachable; a read does one File.Exists and served it. A file held open is how a delete fails: on Windows it
    /// stops the directory's rename and delete, and the stamp is what refuses it; elsewhere the rename succeeds.
    /// Either way the answer after a purge is a miss.
    /// </remarks>
    [Fact]
    public async Task A_tile_that_could_not_be_deleted_is_not_served_after_a_purge()
    {
        using FileSystemTileCache cache = Build();

        await cache.WriteAsync(Key(x: 1), Tile(), CancellationToken.None);
        await cache.WriteAsync(Key(x: 2), Tile(), CancellationToken.None);

        using (FileStream held = new(
            Path.Combine(_root, Key(x: 1).Path()), FileMode.Open, FileAccess.Read, FileShare.Read))
        {
            cache.Purge(Layer);

            Assert.Equal(
                TileCacheOutcome.Miss,
                (await cache.ReadAsync(Key(x: 1), Lifetime, CancellationToken.None)).Outcome);
            Assert.Equal(
                TileCacheOutcome.Miss,
                (await cache.ReadExpiredAsync(Key(x: 2), Lifetime, Lifetime, CancellationToken.None)).Outcome);
        }

        _clock.Advance(TimeSpan.FromSeconds(1));
        await cache.WriteAsync(Key(x: 1), Tile(), CancellationToken.None);

        Assert.Equal(
            TileCacheOutcome.Hit,
            (await cache.ReadAsync(Key(x: 1), Lifetime, CancellationToken.None)).Outcome);
    }

    /// <remarks>
    /// <b>What a purge moved aside is a purged layer's tiles</b>, so a restart deletes it instead of adopting it —
    /// adopting it would count its bytes against the budget, and nothing would ever read them.
    /// </remarks>
    [Fact]
    public async Task A_restart_deletes_what_a_purge_moved_aside_and_does_not_adopt_it()
    {
        string aside = Path.Combine(_root, FileSystemTileCache.PurgedDirectory, "left-behind", "3", "1");
        Directory.CreateDirectory(aside);
        await File.WriteAllBytesAsync(Path.Combine(aside, "1.mvt"), Tile(500));

        using FileSystemTileCache cache = Build();

        Assert.Equal((0, 0L), cache.Report(null));
        Assert.False(Directory.Exists(Path.Combine(_root, FileSystemTileCache.PurgedDirectory)));
    }

    [Fact]
    public void Purging_a_layer_that_has_nothing_cached_is_not_an_error()
    {
        using FileSystemTileCache cache = Build();

        Assert.Equal(0, cache.Purge(Guid.NewGuid()));
    }

    // ---------- the budget ----------

    [Fact]
    public async Task The_cache_evicts_rather_than_growing_past_its_budget()
    {
        // failure-scenarios N6. Without this the cache fills any disk given
        // time, and "the GIS server filled the disk" is a memorable first
        // incident.
        using FileSystemTileCache cache = Build(budget: 1000, perLayer: 1000);

        for (int i = 0; i < 40; i++)
        {
            await cache.WriteAsync(Key(x: i), Tile(100), CancellationToken.None);
        }

        Assert.True(
            cache.Report(null).Bytes <= 1000,
            $"the cache holds {cache.Report(null).Bytes} bytes against a 1000-byte budget");
    }

    [Fact]
    public async Task Eviction_takes_the_least_recently_used_and_keeps_what_is_being_read()
    {
        using FileSystemTileCache cache = Build(budget: 500, perLayer: 500);

        await cache.WriteAsync(Key(x: 1), Tile(100), CancellationToken.None);
        await cache.WriteAsync(Key(x: 2), Tile(100), CancellationToken.None);

        // Keep reading the first one, so it is the most recently used and the
        // second is the coldest thing in the cache.
        for (int i = 0; i < 6; i++)
        {
            _clock.Advance(TimeSpan.FromSeconds(1));
            await cache.ReadAsync(Key(x: 1), Lifetime, CancellationToken.None);
            await cache.WriteAsync(Key(x: 10 + i), Tile(100), CancellationToken.None);
        }

        Assert.Equal(
            TileCacheOutcome.Hit,
            (await cache.ReadAsync(Key(x: 1), Lifetime, CancellationToken.None)).Outcome);
    }

    /// <remarks>
    /// <b>A seed larger than the budget keeps its low levels</b> — ADR-093 §3, owner decision
    /// 2026-09-29. A seed writes lowest level first, so under plain least-recently-used its low levels
    /// were the oldest thing in the cache and the first to go; now the highest level goes first, however
    /// old the low levels are.
    /// </remarks>
    [Fact]
    public async Task A_seed_larger_than_the_budget_loses_its_highest_level_and_keeps_its_lowest()
    {
        using FileSystemTileCache cache = Build(budget: 1000, perLayer: 1000);

        // What a seed does: level 3 first, long before anything else, then levels 4 and 5.
        await cache.WriteAsync(Key(z: 3, x: 0), Tile(100), CancellationToken.None);
        await cache.WriteAsync(Key(z: 3, x: 1), Tile(100), CancellationToken.None);
        _clock.Advance(TimeSpan.FromHours(2));

        for (int x = 0; x < 4; x++)
        {
            await cache.WriteAsync(Key(z: 4, x: x), Tile(100), CancellationToken.None);
            _clock.Advance(TimeSpan.FromSeconds(1));
        }

        for (int x = 0; x < 6; x++)
        {
            await cache.WriteAsync(Key(z: 5, x: x), Tile(100), CancellationToken.None);
            _clock.Advance(TimeSpan.FromSeconds(1));
        }

        Assert.True(cache.Report(null).Bytes <= 1000, $"the cache holds {cache.Report(null).Bytes} bytes");

        foreach (int x in new[] { 0, 1 })
        {
            Assert.Equal(
                TileCacheOutcome.Hit,
                (await cache.ReadAsync(Key(z: 3, x: x), TimeSpan.FromDays(1), CancellationToken.None)).Outcome);
        }

        for (int x = 0; x < 4; x++)
        {
            Assert.Equal(
                TileCacheOutcome.Hit,
                (await cache.ReadAsync(Key(z: 4, x: x), TimeSpan.FromDays(1), CancellationToken.None)).Outcome);
        }
    }

    /// <remarks>
    /// <b>Within a level the old rule still holds</b>: what is being read stays and the coldest goes.
    /// </remarks>
    [Fact]
    public async Task Within_a_level_the_least_recently_used_goes_first()
    {
        using FileSystemTileCache cache = Build(budget: 500, perLayer: 500);

        await cache.WriteAsync(Key(z: 9, x: 1), Tile(100), CancellationToken.None);
        await cache.WriteAsync(Key(z: 9, x: 2), Tile(100), CancellationToken.None);

        for (int i = 0; i < 4; i++)
        {
            _clock.Advance(TimeSpan.FromSeconds(1));
            await cache.ReadAsync(Key(z: 9, x: 1), Lifetime, CancellationToken.None);
            await cache.WriteAsync(Key(z: 9, x: 10 + i), Tile(100), CancellationToken.None);
        }

        Assert.Equal(TileCacheOutcome.Hit, (await cache.ReadAsync(Key(z: 9, x: 1), Lifetime, CancellationToken.None)).Outcome);
        Assert.Equal(TileCacheOutcome.Miss, (await cache.ReadAsync(Key(z: 9, x: 2), Lifetime, CancellationToken.None)).Outcome);
    }

    /// <remarks>
    /// <b>Another pipeline's tiles go before any level of this one's</b>, because nothing can ask for
    /// them again (D-155): after an upgrade the old generation's low levels would otherwise outlive the
    /// new generation's high ones.
    /// </remarks>
    [Fact]
    public async Task Another_pipelines_tiles_are_evicted_before_any_of_this_ones()
    {
        string stale = Path.Combine(_root, Layer.ToString("N"), "v0", "abcd1234", "0", "0", "0.mvt");
        Directory.CreateDirectory(Path.GetDirectoryName(stale)!);
        await File.WriteAllBytesAsync(stale, Tile(300));

        using FileSystemTileCache cache = Build(budget: 1000, perLayer: 1000);

        for (int x = 0; x < 8; x++)
        {
            await cache.WriteAsync(Key(z: 14, x: x), Tile(100), CancellationToken.None);
        }

        Assert.False(File.Exists(stale), "The level-0 tile of an older pipeline outlived this pipeline's level 14.");
        Assert.Equal(
            TileCacheOutcome.Hit,
            (await cache.ReadAsync(Key(z: 14, x: 7), Lifetime, CancellationToken.None)).Outcome);
    }

    /// <remarks>
    /// <b>What a seed's estimate counts as outranking it</b> (ADR-093 §5.9): this pipeline's bytes by
    /// level, and not another pipeline's, which eviction takes before anything.
    /// </remarks>
    [Fact]
    public async Task The_bytes_by_level_count_only_this_pipelines_tiles()
    {
        string stale = Path.Combine(_root, Layer.ToString("N"), "v0", "abcd1234", "3", "0", "0.mvt");
        Directory.CreateDirectory(Path.GetDirectoryName(stale)!);
        await File.WriteAllBytesAsync(stale, Tile(300));

        using FileSystemTileCache cache = Build();

        await cache.WriteAsync(Key(z: 3, x: 1), Tile(100), CancellationToken.None);
        await cache.WriteAsync(Key(z: 3, x: 2, layer: Other), Tile(50), CancellationToken.None);
        await cache.WriteAsync(Key(z: 9, x: 1), Tile(70), CancellationToken.None);

        IReadOnlyDictionary<int, long> held = cache.CurrentBytesByLevel();

        Assert.Equal(2, held.Count);
        Assert.Equal(150, held[3]);
        Assert.Equal(70, held[9]);
    }

    [Fact]
    public void An_adopted_paths_level_and_generation_are_read_from_it()
    {
        string current = Key(z: 11, x: 3, y: 4).Path();

        Assert.Equal((11, true), FileSystemTileCache.LevelOf(current));
        Assert.Equal((2, false), FileSystemTileCache.LevelOf($"{Layer:N}/v0/abcd1234/2/1/1.mvt"));
        Assert.Equal((int.MaxValue, false), FileSystemTileCache.LevelOf("stray/file.mvt"));
    }

    /// <remarks>
    /// <b>ADR-093 §3's estimate reads what the cache holds</b>: every entry of the layer at a level is
    /// a sample of its size, whatever key wrote it; only entries under the key a seed writes, inside its
    /// rectangle, are tiles it will not add again.
    /// </remarks>
    [Fact]
    public async Task A_layers_holding_counts_samples_by_level_and_present_tiles_inside_the_rectangle()
    {
        using FileSystemTileCache cache = Build();

        await cache.WriteAsync(Key(z: 6, x: 1, y: 1), Tile(100), CancellationToken.None);
        await cache.WriteAsync(Key(z: 6, x: 2, y: 1), [], CancellationToken.None);
        await cache.WriteAsync(Key(z: 6, x: 9, y: 9), Tile(300), CancellationToken.None);          // outside
        await cache.WriteAsync(
            new TileCacheKey(Layer, "ffff0000", new TileAddress(6, 1, 1)), Tile(200), CancellationToken.None); // older shape
        await cache.WriteAsync(Key(z: 6, x: 1, y: 1, layer: Other), Tile(500), CancellationToken.None);    // another layer
        await cache.WriteAsync(Key(z: 7, x: 1, y: 1), Tile(50), CancellationToken.None);          // a level not asked

        IReadOnlyDictionary<int, TileSeedEstimate.Holding> held = cache.HoldingOf(Key(z: 0, x: 0, y: 0), [new TileRange(6, 0, 0, 3, 3)]);

        TileSeedEstimate.Holding six = Assert.Single(held).Value;
        Assert.Equal(4, six.Samples);
        Assert.Equal(600, six.SampleBytes);
        Assert.Equal(2, six.Present);
    }

    [Fact]
    public async Task A_tile_bigger_than_a_layer_may_hold_is_refused_rather_than_emptying_the_cache()
    {
        // It would evict everything else to make room and then still not fit.
        using FileSystemTileCache cache = Build(budget: 1000, perLayer: 200);

        await cache.WriteAsync(Key(x: 1), Tile(50), CancellationToken.None);
        await cache.WriteAsync(Key(x: 2), Tile(500), CancellationToken.None);

        Assert.Equal(
            TileCacheOutcome.Hit,
            (await cache.ReadAsync(Key(x: 1), Lifetime, CancellationToken.None)).Outcome);
        Assert.Equal(
            TileCacheOutcome.Miss,
            (await cache.ReadAsync(Key(x: 2), Lifetime, CancellationToken.None)).Outcome);
    }

    // ---------- surviving a restart ----------

    [Fact]
    public async Task A_new_instance_adopts_what_the_last_one_left()
    {
        // <b>The budget hole that the budget alone does not close.</b> Without
        // adoption the files stay, reads keep hitting them, and the byte count
        // starts from zero — so the cache grows without limit across restarts
        // while reporting itself as under control.
        using (FileSystemTileCache first = Build())
        {
            await first.WriteAsync(Key(x: 1), Tile(300), CancellationToken.None);
            await first.WriteAsync(Key(x: 2), Tile(200), CancellationToken.None);
        }

        using FileSystemTileCache second = Build();

        Assert.Equal((2, 500L), second.Report(null));
        Assert.Equal(
            TileCacheOutcome.Hit,
            (await second.ReadAsync(Key(x: 1), Lifetime, CancellationToken.None)).Outcome);
    }

    [Fact]
    public async Task An_adopted_entry_still_expires_on_its_own_age()
    {
        // Expiry is read from the file rather than from when it was adopted. If
        // adoption reset the clock, restarting the server would silently make
        // every stale tile fresh again.
        using (FileSystemTileCache first = Build())
        {
            await first.WriteAsync(Key(), Tile(), CancellationToken.None);
        }

        _clock.Advance(Lifetime + TimeSpan.FromMinutes(1));

        using FileSystemTileCache second = Build();

        Assert.Equal(
            TileCacheOutcome.Miss,
            (await second.ReadAsync(Key(), Lifetime, CancellationToken.None)).Outcome);
    }

    // ---------- failing soft ----------

    [Fact]
    public async Task A_cache_that_cannot_be_written_does_not_fail_the_caller()
    {
        // The rule that matters: a cache is an optimisation and an optimisation
        // that can fail a request is a liability. A file where a directory
        // should be makes every write throw underneath.
        string blocked = Path.Combine(_root, Layer.ToString("N"));
        Directory.CreateDirectory(_root);
        await File.WriteAllTextAsync(blocked, "not a directory");

        using FileSystemTileCache cache = Build();

        await cache.WriteAsync(Key(), Tile(), CancellationToken.None);

        Assert.Equal(
            TileCacheOutcome.Miss,
            (await cache.ReadAsync(Key(), Lifetime, CancellationToken.None)).Outcome);
    }

    [Fact]
    public async Task An_unreadable_root_leaves_a_usable_cache_that_simply_never_hits()
    {
        using FileSystemTileCache cache = new(
            Path.Combine(_root, "deep", "er"), 1000, 1000, Lifetime, _clock,
            NullLoggerFactory.Instance);

        await cache.WriteAsync(Key(), Tile(), CancellationToken.None);

        Assert.Equal(
            TileCacheOutcome.Hit,
            (await cache.ReadAsync(Key(), Lifetime, CancellationToken.None)).Outcome);
    }

    // ---------- reporting ----------

    [Fact]
    public async Task The_report_separates_one_layer_from_the_whole_cache()
    {
        // ADR-010 §6b. An operator asking "is this seeded" or "why is the disk
        // full" has no other way to find out.
        using FileSystemTileCache cache = Build();

        await cache.WriteAsync(Key(x: 1), Tile(100), CancellationToken.None);
        await cache.WriteAsync(Key(x: 2), Tile(100), CancellationToken.None);
        await cache.WriteAsync(Key(layer: Other), Tile(300), CancellationToken.None);

        Assert.Equal((2, 200L), cache.Report(Layer));
        Assert.Equal((1, 300L), cache.Report(Other));
        Assert.Equal((3, 500L), cache.Report(null));
    }

    [Fact]
    public async Task Rewriting_a_tile_does_not_double_count_it()
    {
        using FileSystemTileCache cache = Build();

        await cache.WriteAsync(Key(), Tile(100), CancellationToken.None);
        await cache.WriteAsync(Key(), Tile(250), CancellationToken.None);

        Assert.Equal((1, 250L), cache.Report(null));
    }

    // ---------- the path ----------

    [Fact]
    public void A_key_maps_to_a_path_nothing_else_needs_to_know()
    {
        // failure-scenario N2: lookup must not need an index row, or a platform
        // store outage turns every request into a miss at exactly the moment the
        // source may also be down.
        Guid layer = Guid.Parse("0f9c9f61-0f27-4a51-9e26-1e1a1b2c3d4e");
        string path = new TileCacheKey(layer, "abcd1234", new TileAddress(7, 65, 42)).Path();

        // <b>The `v1` segment is D-155, and it sits under the layer id deliberately.</b>
        // `Purge` matches index keys by the layer id as a prefix and deletes
        // `{root}/{layerId}` as a directory, so a version in front would make every
        // purge match nothing and delete nothing — silently. Written out rather than
        // interpolated, so that raising the generation fails here too and whoever raises
        // it sees what the paths become.
        // v2 since Q-157 (ADR-085): the tile generalises by zoom, so the cached tiles of v1 are left behind.
        // v3 since 2026-09-29 (ADR-085 §5.1 amended): a line is no longer left out for being under a pixel.
        // v4 since D-297: a registered numeric column is a double in the tile, so v3's cached tiles, which held its text,
        // are left behind.
        // v5 since 2026-12-28: a first-level tile of a small-area projection holds features where v4's was empty.
        Assert.Equal("0f9c9f610f274a519e261e1a1b2c3d4e/v5/abcd1234/7/65/42.mvt", path);
    }

    [Fact]
    public async Task No_temporary_files_are_left_behind()
    {
        // A half-written tile read by somebody else decodes to fewer features
        // rather than to an error, which is a wrong map with nothing to say so.
        using FileSystemTileCache cache = Build();

        for (int i = 0; i < 10; i++)
        {
            await cache.WriteAsync(Key(x: i), Tile(), CancellationToken.None);
        }

        Assert.Empty(Directory.EnumerateFiles(_root, "*.tmp", SearchOption.AllDirectories));
    }

    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }

        _disposed = true;

        try
        {
            if (Directory.Exists(_root))
            {
                Directory.Delete(_root, recursive: true);
            }
        }
        catch (IOException)
        {
            // A leaked temp directory is not worth failing a test run over.
        }
    }

    /// <summary>
    /// Two layers with different volatility expire at different times.
    /// </summary>
    /// <remarks>
    /// <b>D-25.</b> The lifetime used to be a property of the cache, so a
    /// cadastral layer and an incident layer got the same answer — wrong in both
    /// directions at once. It is now a parameter of the read, which is what lets
    /// the administrator who knows set it (A-028).
    /// </remarks>
    [Fact]
    public async Task Each_read_expires_by_the_lifetime_it_was_given()
    {
        FileSystemTileCache cache = Build();

        await cache.WriteAsync(Key(), new byte[10], CancellationToken.None);

        _clock.Advance(TimeSpan.FromMinutes(30));

        // A layer that changes every minute: half an hour is long past stale.
        Assert.Equal(
            TileCacheOutcome.Miss,
            (await cache.ReadAsync(Key(), TimeSpan.FromMinutes(1), CancellationToken.None)).Outcome);

        // The same entry, for a layer that changes twice a year.
        Assert.Equal(
            TileCacheOutcome.Hit,
            (await cache.ReadAsync(Key(), TimeSpan.FromDays(30), CancellationToken.None)).Outcome);
    }

    [Fact]
    public async Task A_zero_lifetime_means_never_serve_from_cache()
    {
        // Distinct from "nobody has set one". An administrator asking for zero
        // on a continuously changing layer is asking for something real.
        FileSystemTileCache cache = Build();

        await cache.WriteAsync(Key(), new byte[10], CancellationToken.None);

        Assert.Equal(
            TileCacheOutcome.Miss,
            (await cache.ReadAsync(Key(), TimeSpan.Zero, CancellationToken.None)).Outcome);
    }

    [Fact]
    public void The_configured_default_is_still_available_for_layers_that_name_none()
    {
        // Removing it entirely would leave a layer nobody has configured with no
        // answer, and "forever" is the wrong one.
        Assert.Equal(Lifetime, Build().DefaultLifetime);
    }

    /// <remarks>
    /// <b>D-283: every byte counted once, however the writes and reads race.</b> The accounting lived inside
    /// <c>ConcurrentDictionary.AddOrUpdate</c>'s factories, which run again whenever another thread changed the key
    /// first; each lost race counted its delta anyway. Sixteen threads write and read the same eight tiles with
    /// changing sizes; afterwards the cache's running total, the layer's counter and the sum of the entries the
    /// index actually holds must be one number.
    /// </remarks>
    [Fact]
    public async Task Concurrent_writes_and_reads_of_the_same_tiles_count_each_byte_once()
    {
        using FileSystemTileCache cache = Build(budget: long.MaxValue / 4, perLayer: long.MaxValue / 4);

        using Barrier start = new(16);

        Task[] workers =
        [
            .. Enumerable.Range(0, 16).Select(thread => Task.Run(async () =>
            {
                start.SignalAndWait();

                for (int i = 0; i < 200; i++)
                {
                    int x = (thread + i) % 8;

                    await cache.WriteAsync(Key(x: x), Tile(10 + ((thread * 7 + i) % 50)), CancellationToken.None);
                    await cache.ReadAsync(Key(x: (x + 3) % 8), Lifetime, CancellationToken.None);
                }
            })),
        ];

        await Task.WhenAll(workers);

        (int entries, long indexed) = cache.Report(Layer);

        Assert.Equal(8, entries);
        Assert.Equal(indexed, cache.Report(null).Bytes);
        Assert.Equal(indexed, cache.HeldBy([Layer]));
    }

    // ---------- stale-while-error: ADR-010 §5.1a, owner decision 2026-09-29 ----------

    private static readonly TimeSpan Day = TimeSpan.FromHours(24);

    /// <remarks>
    /// <b>Expired is a state an entry is in, not a reason to delete it.</b> A read calls it a miss so that it is
    /// rebuilt; the file stays, counted against the budget, until a rebuild replaces it or eviction takes it —
    /// which is what lets it stand in for a refused build in the meantime.
    /// </remarks>
    [Fact]
    public async Task An_expired_entry_is_kept_on_disk_until_eviction_takes_it()
    {
        using FileSystemTileCache cache = Build(budget: 250, perLayer: 250);
        byte[] tile = Tile(100);

        await cache.WriteAsync(Key(z: 5), tile, CancellationToken.None);
        _clock.Advance(Lifetime + TimeSpan.FromMinutes(1));

        Assert.Equal(TileCacheOutcome.Miss, (await cache.ReadAsync(Key(z: 5), Lifetime, CancellationToken.None)).Outcome);
        Assert.True(File.Exists(Path.Combine(_root, Key(z: 5).Path())), "An expired tile was deleted for being old.");
        Assert.Equal((1, 100L), cache.Report(Layer));

        CachedTile stale = await cache.ReadExpiredAsync(Key(z: 5), Lifetime, Day, CancellationToken.None);

        Assert.Equal(TileCacheOutcome.Hit, stale.Outcome);
        Assert.True(stale.Expired);
        Assert.Equal(tile, stale.Bytes);

        // Two lower-level tiles push the cache over its budget; the highest level goes first, and that is the
        // expired one.
        await cache.WriteAsync(Key(z: 3, x: 0), Tile(100), CancellationToken.None);
        await cache.WriteAsync(Key(z: 3, x: 1), Tile(100), CancellationToken.None);

        Assert.False(File.Exists(Path.Combine(_root, Key(z: 5).Path())), "Eviction did not take the expired tile.");
        Assert.Equal(
            TileCacheOutcome.Miss,
            (await cache.ReadExpiredAsync(Key(z: 5), Lifetime, Day, CancellationToken.None)).Outcome);
    }

    /// <remarks>
    /// <b>§5.1's wrong class stays purged, outage or not</b>: a purge deletes the layer's directory, so there is
    /// nothing under the key for a stale read to find.
    /// </remarks>
    [Fact]
    public async Task A_purged_entry_is_gone_and_is_never_served_stale()
    {
        using FileSystemTileCache cache = Build();

        await cache.WriteAsync(Key(), Tile(), CancellationToken.None);
        _clock.Advance(Lifetime + TimeSpan.FromMinutes(1));

        Assert.Equal(1, cache.Purge(Layer));

        Assert.False(Directory.Exists(Path.Combine(_root, Layer.ToString("N"))), "The purge left the layer's tiles on disk.");
        Assert.Equal(
            TileCacheOutcome.Miss,
            (await cache.ReadExpiredAsync(Key(), Lifetime, Day, CancellationToken.None)).Outcome);
    }

    [Fact]
    public async Task An_expired_entry_is_served_up_to_its_stale_limit_and_not_a_second_past_it()
    {
        using FileSystemTileCache cache = Build();

        await cache.WriteAsync(Key(), Tile(), CancellationToken.None);

        _clock.Advance(Lifetime + Day);
        Assert.True((await cache.ReadExpiredAsync(Key(), Lifetime, Day, CancellationToken.None)).Expired);

        _clock.Advance(TimeSpan.FromSeconds(1));
        Assert.Equal(
            TileCacheOutcome.Miss,
            (await cache.ReadExpiredAsync(Key(), Lifetime, Day, CancellationToken.None)).Outcome);

        // A longer limit, which is the layer's own, still finds it — the file was never touched.
        Assert.True((await cache.ReadExpiredAsync(Key(), Lifetime, Day * 2, CancellationToken.None)).Expired);
    }

    [Fact]
    public async Task A_fresh_entry_is_found_as_fresh_and_a_zero_limit_finds_only_fresh_ones()
    {
        using FileSystemTileCache cache = Build();

        await cache.WriteAsync(Key(), Tile(), CancellationToken.None);

        CachedTile fresh = await cache.ReadExpiredAsync(Key(), Lifetime, TimeSpan.Zero, CancellationToken.None);
        Assert.Equal(TileCacheOutcome.Hit, fresh.Outcome);
        Assert.False(fresh.Expired);

        _clock.Advance(Lifetime + TimeSpan.FromSeconds(1));
        Assert.Equal(
            TileCacheOutcome.Miss,
            (await cache.ReadExpiredAsync(Key(), Lifetime, TimeSpan.Zero, CancellationToken.None)).Outcome);
    }

    /// <remarks>
    /// <b>A zero lifetime is an administrator saying <em>never from a cache</em></b>, and an outage does not change
    /// what they asked for.
    /// </remarks>
    [Fact]
    public async Task A_zero_lifetime_is_never_served_stale_either()
    {
        using FileSystemTileCache cache = Build();

        await cache.WriteAsync(Key(), Tile(), CancellationToken.None);

        Assert.Equal(
            TileCacheOutcome.Miss,
            (await cache.ReadExpiredAsync(Key(), TimeSpan.Zero, Day, CancellationToken.None)).Outcome);
    }

    [Fact]
    public async Task An_expired_empty_tile_stands_in_as_empty()
    {
        using FileSystemTileCache cache = Build();

        await cache.WriteAsync(Key(), [], CancellationToken.None);
        _clock.Advance(Lifetime + TimeSpan.FromMinutes(1));

        CachedTile stale = await cache.ReadExpiredAsync(Key(), Lifetime, Day, CancellationToken.None);

        Assert.Equal(TileCacheOutcome.Empty, stale.Outcome);
        Assert.True(stale.Expired);
    }

    [Fact]
    public void The_stale_limit_is_a_day_unless_the_server_says_otherwise()
    {
        Assert.Equal(Day, Build().DefaultStaleLimit);

        using FileSystemTileCache configured = new(
            _root, 1_000_000, 1_000_000, Lifetime, _clock, NullLoggerFactory.Instance, TimeSpan.FromHours(3));

        Assert.Equal(TimeSpan.FromHours(3), configured.DefaultStaleLimit);
    }

    // ---------- a service's quota: ADR-010 §3, owner decision 2026-09-29 ----------

    private static readonly Guid Service = Guid.NewGuid();

    private static TileCacheQuota QuotaOf(long bytes) => new(Service, [Layer], bytes);

    /// <remarks>
    /// <b>The service's own tiles go, in the budget's order, and nobody else's.</b> Another service's tiles sit at
    /// a higher level — the first thing the budget would take — and are untouched, because the cache is far inside
    /// its budget and a quota evicts only its service. Within the service the highest level goes first and the
    /// least recently used within it, down to 90% of the quota.
    /// </remarks>
    [Fact]
    public async Task A_service_over_its_quota_evicts_its_own_tiles_highest_level_first_and_nobody_elses()
    {
        using FileSystemTileCache cache = Build();

        for (int x = 0; x < 5; x++)
        {
            await cache.WriteAsync(Key(z: 12, x: x, layer: Other), Tile(100), CancellationToken.None);
        }

        TileCacheQuota quota = QuotaOf(500);

        // 100 at level 3, 200 at level 4, then level 5 three times: the sixth write is 600, over 500, and
        // eviction goes to 450 — the two oldest level-5 tiles, never the one just written.
        await cache.WriteAsync(Key(z: 3), Tile(100), quota, CancellationToken.None);

        foreach ((int z, int x) in new[] { (4, 0), (4, 1), (5, 0), (5, 1), (5, 2) })
        {
            _clock.Advance(TimeSpan.FromSeconds(1));
            await cache.WriteAsync(Key(z: z, x: x), Tile(100), quota, CancellationToken.None);
        }

        Assert.Equal(400, cache.HeldBy([Layer]));
        Assert.Equal(new FileSystemTileCache.QuotaEvictions(2, 200), cache.EvictedByQuota(Service));

        Assert.Equal(TileCacheOutcome.Miss, (await cache.ReadAsync(Key(z: 5, x: 0), Lifetime, CancellationToken.None)).Outcome);
        Assert.Equal(TileCacheOutcome.Miss, (await cache.ReadAsync(Key(z: 5, x: 1), Lifetime, CancellationToken.None)).Outcome);

        foreach ((int z, int x) in new[] { (3, 1), (4, 0), (4, 1), (5, 2) })
        {
            Assert.Equal(
                TileCacheOutcome.Hit,
                (await cache.ReadAsync(Key(z: z, x: x), Lifetime, CancellationToken.None)).Outcome);
        }

        for (int x = 0; x < 5; x++)
        {
            Assert.Equal(
                TileCacheOutcome.Hit,
                (await cache.ReadAsync(Key(z: 12, x: x, layer: Other), Lifetime, CancellationToken.None)).Outcome);
        }

        Assert.Equal(new FileSystemTileCache.QuotaEvictions(0, 0), cache.EvictedByQuota(Guid.NewGuid()));
    }

    /// <remarks>
    /// <b>Within a quota, as within the budget, a tile nothing can ask for again goes before any live one</b> —
    /// another pipeline's (D-155), even at level 0.
    /// </remarks>
    [Fact]
    public async Task Within_a_quota_another_pipelines_tiles_go_first()
    {
        string old = Path.Combine(_root, Layer.ToString("N"), "v0", "abcd1234", "0", "0", "0.mvt");
        Directory.CreateDirectory(Path.GetDirectoryName(old)!);
        await File.WriteAllBytesAsync(old, Tile(100));

        using FileSystemTileCache cache = Build();

        Assert.Equal(100, cache.HeldBy([Layer]));

        await cache.WriteAsync(Key(z: 14, x: 0), Tile(100), QuotaOf(150), CancellationToken.None);

        Assert.False(File.Exists(old), "An older pipeline's level-0 tile outlived this pipeline's level 14 inside the quota.");
        Assert.Equal(TileCacheOutcome.Hit, (await cache.ReadAsync(Key(z: 14, x: 0), Lifetime, CancellationToken.None)).Outcome);
        Assert.Equal(100, cache.HeldBy([Layer]));
    }

    /// <remarks>
    /// <b>Never refuse the write</b>: a quota smaller than one tile leaves the service that one tile, rather than
    /// evicting the tile it was just asked to keep.
    /// </remarks>
    [Fact]
    public async Task A_write_is_never_refused_for_the_quota_and_the_tile_just_written_is_kept()
    {
        using FileSystemTileCache cache = Build();

        await cache.WriteAsync(Key(x: 1), Tile(100), QuotaOf(50), CancellationToken.None);
        _clock.Advance(TimeSpan.FromSeconds(1));
        await cache.WriteAsync(Key(x: 2), Tile(100), QuotaOf(50), CancellationToken.None);

        Assert.Equal(TileCacheOutcome.Miss, (await cache.ReadAsync(Key(x: 1), Lifetime, CancellationToken.None)).Outcome);
        Assert.Equal(TileCacheOutcome.Hit, (await cache.ReadAsync(Key(x: 2), Lifetime, CancellationToken.None)).Outcome);
    }

    [Fact]
    public async Task A_service_with_no_quota_is_bounded_only_by_the_budget()
    {
        using FileSystemTileCache cache = Build();

        for (int x = 0; x < 10; x++)
        {
            await cache.WriteAsync(Key(x: x), Tile(100), null, CancellationToken.None);
        }

        Assert.Equal(1000, cache.HeldBy([Layer]));
        Assert.Equal(default, cache.EvictedByQuota(Service));
    }

    /// <remarks>
    /// <b>Adopted tiles count against their layer</b>, as they do against the budget: a restart must not reset a
    /// service's use to zero and let it fill past its quota again.
    /// </remarks>
    [Fact]
    public async Task What_a_layer_holds_survives_a_restart_and_a_purge_empties_it()
    {
        using (FileSystemTileCache first = Build())
        {
            await first.WriteAsync(Key(x: 1), Tile(100), CancellationToken.None);
            await first.WriteAsync(Key(x: 2, layer: Other), Tile(30), CancellationToken.None);
        }

        using FileSystemTileCache second = Build();

        Assert.Equal(100, second.HeldBy([Layer]));
        Assert.Equal(130, second.HeldBy([Layer, Other]));

        second.Purge(Layer);

        Assert.Equal(0, second.HeldBy([Layer]));
        Assert.Equal(30, second.HeldBy([Other]));
    }

    /// <remarks>
    /// <b>A seed is measured against its service's quota with the rule it is measured against the budget with</b>
    /// (ADR-093 §5.9), counting only the service's own tiles — another service's low levels outrank nothing
    /// inside a quota that never evicts them. Owner decision 2026-09-29.
    /// </remarks>
    [Fact]
    public async Task A_seed_larger_than_its_services_quota_is_refused_though_the_budget_has_room()
    {
        using FileSystemTileCache cache = Build(budget: 1L << 40, perLayer: 1L << 40);

        // Another service's tiles below every level of the seed: they would outrank it against the budget, and do
        // not against this service's quota.
        await cache.WriteAsync(Key(z: 0, x: 0, layer: Other), Tile(500), CancellationToken.None);

        const double Half = TileAddress.WebMercatorHalfExtent;
        TileSeedPlan plan = TileSeedPlan.For(new Graticula.Geometries.Envelope(-Half, -Half, Half, Half), 0, 2);
        TileSeedEstimate.Layer[] layers = [new(_ => true, new Dictionary<int, TileSeedEstimate.Holding>())];

        TileSeedEstimate.Result budget = TileSeedEstimate.Of(
            plan.Levels, layers, cache.Budget, cache.Report(null).Bytes, cache.CurrentBytesByLevel());

        Assert.True(budget.Fits);

        // 1 + 4 + 16 tiles at the default megabyte against a 4 MB quota: level 0 fits, levels 0 and 1 are 5 MB.
        Graticula.Platform.Catalog.PublishedService service = Service4MB();
        TileSeedEstimate.Result quota = AdminEndpoints.AgainstQuota(cache, service, plan, layers)!;

        Assert.False(quota.Fits);
        Assert.Equal(4L * 1024 * 1024, quota.Budget);
        Assert.Equal(0, quota.Used);
        Assert.Equal(0, quota.Protected);
        Assert.Equal(0, quota.HighestLevelThatFits);

        string said = AdminEndpoints.TooLargeForTheQuota(plan, quota);

        Assert.Contains("cache quota is 4 MB", said, StringComparison.Ordinal);
        Assert.Contains("Levels 0 to 0 keep every tile they build", said, StringComparison.Ordinal);
        Assert.Contains("\"force\": true", said, StringComparison.Ordinal);

        // No quota, no estimate against one.
        Assert.Null(AdminEndpoints.AgainstQuota(cache, Service4MB(quota: null), plan, layers));
    }

    private static Graticula.Platform.Catalog.PublishedService Service4MB(int? quota = 4) =>
        new(
            Service, "roads", null, "FeatureServer", null, null,
            Graticula.Platform.Identity.SharingScope.Public,
            Graticula.Platform.Catalog.ServiceStatus.Started,
            [new Graticula.Platform.Catalog.PublishedLayer(
                Layer,
                new Graticula.Catalog.LayerDefinition("roads", "public", "roads", "geom", 3857, "objectid", "objectid", isHosted: true),
                "datastore",
                "Host=db;Database=tiles",
                Graticula.Geometries.GeometryKind.Polygon,
                owner: null,
                Graticula.Platform.Identity.SharingScope.Public,
                Graticula.Platform.Catalog.ServiceStatus.Started)])
        {
            TileCacheQuotaMegabytes = quota,
        };
}
