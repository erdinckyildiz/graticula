using System;
using System.IO;
using Graticula.Geocoding.Locators;
using Graticula.Host.Geocoding;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Time.Testing;
using Xunit;

namespace Graticula.Host.Tests;

/// <summary>
/// D-525: a built index is kept on the node's disk and read back by the next start when it is still its layer's — the
/// same stamp, and for a registered table the same version or, with none, younger than the age limit; it goes with its
/// locator, and with a day unasked.
/// </summary>
public sealed class ALocatorIndexIsKeptAcrossARestartTests : IDisposable
{
    private readonly string _directory = Path.Combine(Path.GetTempPath(), "graticula-kept-" + Guid.NewGuid().ToString("N"));

    private static readonly AddressIndex Built = AddressIndex.Build(
    [
        new AddressPoint(1, 32.8540, 39.9200) { Street = "Atatürk Bulvarı", HouseNumber = "12", District = "Çankaya", City = "Ankara" },
        new AddressPoint(2, 32.8541, 39.9202) { Street = "Atatürk Bulvarı", HouseNumber = "14", District = "Çankaya", City = "Ankara" },
    ]);

    private LocatorIndexes Node(FakeTimeProvider clock, bool persist = true) =>
        // The catalogue and the layer contexts are not reached: keeping and reading a kept index reads neither.
        new(null!, null!, LocatorSettings.Default with { Persist = persist, IndexDirectory = _directory, Idle = TimeSpan.FromMinutes(30) },
            clock, NullLogger<LocatorIndexes>.Instance);

    public void Dispose()
    {
        if (Directory.Exists(_directory))
        {
            Directory.Delete(_directory, recursive: true);
        }
    }

    [Fact]
    public void A_hosted_layers_index_is_read_back_by_the_next_start_while_its_stamp_holds()
    {
        FakeTimeProvider clock = new(new DateTimeOffset(2026, 12, 10, 1, 0, 0, TimeSpan.Zero));
        Node(clock).Keep("abc123", Built, "10|20|30", null, clock.GetUtcNow(), 1234);
        Assert.True(File.Exists(Path.Combine(_directory, "abc123.index")));

        // Another process, the same directory: what a restart sees.
        LocatorIndexes restarted = Node(clock);
        (AddressIndex index, DateTimeOffset builtAt, long ms) = restarted.Kept("abc123", "10|20|30", null)!.Value;
        Assert.Equal(2, index.Count);
        Assert.Equal("P2", index.Search(new Graticula.Geocoding.GeocodeSearch("Atatürk Bulvarı 14 Çankaya", 1))[0].Key);
        Assert.Equal((clock.GetUtcNow(), 1234L), (builtAt, ms));

        // Edited since: the stamp moved, so it is built again.
        Assert.Null(restarted.Kept("abc123", "11|20|30", null));
    }

    [Fact]
    public void A_registered_tables_index_is_read_back_only_at_its_version_or_within_the_age_limit()
    {
        FakeTimeProvider clock = new(new DateTimeOffset(2026, 12, 10, 1, 0, 0, TimeSpan.Zero));
        LocatorIndexes node = Node(clock);
        node.Keep("withversion", Built, "registered|5", "v7", clock.GetUtcNow(), 10);
        node.Keep("noversion", Built, "registered|5", null, clock.GetUtcNow(), 10);

        Assert.NotNull(node.Kept("withversion", "registered|5", "v7"));
        Assert.Null(node.Kept("withversion", "registered|5", "v8"));

        Assert.NotNull(node.Kept("noversion", "registered|5", null));
        clock.Advance(LocatorSettings.Default.RegisteredMaxAge + TimeSpan.FromMinutes(1));
        Assert.Null(node.Kept("noversion", "registered|5", null));
    }

    [Fact]
    public void A_kept_index_goes_with_its_locator_and_with_a_day_unasked_and_nothing_is_kept_when_turned_off()
    {
        FakeTimeProvider clock = new(new DateTimeOffset(2026, 12, 10, 1, 0, 0, TimeSpan.Zero));
        LocatorIndexes node = Node(clock);
        node.Keep("deleted", Built, "1|2|3", null, clock.GetUtcNow(), 1);
        node.Forget("deleted");
        Assert.False(File.Exists(Path.Combine(_directory, "deleted.index")));

        // Kept by a run before this one and never asked for since (its locator deleted while the server was down): the
        // sweep removes it once it is older than the idle limit, and leaves one an entry holds.
        node.Keep("orphan", Built, "1|2|3", null, clock.GetUtcNow(), 1);
        node.Keep("held", Built, "1|2|3", null, clock.GetUtcNow(), 1);
        File.SetLastWriteTimeUtc(Path.Combine(_directory, "orphan.index"), clock.GetUtcNow().UtcDateTime);
        File.SetLastWriteTimeUtc(Path.Combine(_directory, "held.index"), clock.GetUtcNow().UtcDateTime);
        clock.Advance(TimeSpan.FromMinutes(31));
        node.Asked("held");
        Assert.False(File.Exists(Path.Combine(_directory, "orphan.index")));
        Assert.True(File.Exists(Path.Combine(_directory, "held.index")));

        LocatorIndexes off = Node(clock, persist: false);
        off.Keep("off", Built, "1|2|3", null, clock.GetUtcNow(), 1);
        Assert.False(File.Exists(Path.Combine(_directory, "off.index")));
        Assert.Null(off.Kept("held", "1|2|3", null));
    }

    [Fact]
    public void Keeping_is_a_setting_on_by_default_that_refuses_a_bad_value()
    {
        Assert.True(LocatorSettings.Read(new ConfigurationBuilder().Build()).Persist);
        IConfiguration off = new ConfigurationBuilder()
            .AddInMemoryCollection(new System.Collections.Generic.Dictionary<string, string?> { ["Graticula:Locators:PersistIndexes"] = "false" })
            .Build();
        Assert.False(LocatorSettings.Read(off).Persist);
        IConfiguration bad = new ConfigurationBuilder()
            .AddInMemoryCollection(new System.Collections.Generic.Dictionary<string, string?> { ["Graticula:Locators:PersistIndexes"] = "sometimes" })
            .Build();
        Assert.Contains("PersistIndexes", Assert.Throws<InvalidOperationException>(() => LocatorSettings.Read(bad)).Message, StringComparison.Ordinal);
    }
}
