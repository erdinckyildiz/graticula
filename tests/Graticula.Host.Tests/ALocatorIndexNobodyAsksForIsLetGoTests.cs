using System;
using Graticula.Host.Geocoding;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Time.Testing;
using Xunit;

namespace Graticula.Host.Tests;

/// <summary>
/// D-525: a locator's index nobody has asked for in <c>Graticula:Locators:IdleMinutes</c> is let go by the next request
/// for any locator, at most once a minute; one asked for since is kept. A deleted locator is never asked for again, so
/// its index goes the same way.
/// </summary>
public sealed class ALocatorIndexNobodyAsksForIsLetGoTests
{
    private static LocatorIndexes Indexes(FakeTimeProvider clock, TimeSpan idle) =>
        // The catalogue and the layer contexts are not reached: marking a locator asked reads neither.
        new(null!, null!, LocatorSettings.Default with { Idle = idle }, clock, NullLogger<LocatorIndexes>.Instance);

    [Fact]
    public void An_index_idle_past_the_limit_goes_and_one_asked_for_stays()
    {
        FakeTimeProvider clock = new(new DateTimeOffset(2026, 12, 10, 1, 0, 0, TimeSpan.Zero));
        LocatorIndexes indexes = Indexes(clock, TimeSpan.FromMinutes(30));

        indexes.Asked("forgotten");
        indexes.Asked("busy");
        Assert.Equal(2, indexes.Held);

        clock.Advance(TimeSpan.FromMinutes(20));
        indexes.Asked("busy");
        Assert.Equal(2, indexes.Held);

        // Thirty-one minutes after it was last asked for, the next request lets "forgotten" go and keeps "busy".
        clock.Advance(TimeSpan.FromMinutes(11));
        indexes.Asked("busy");
        Assert.Equal(1, indexes.Held);
        Assert.Equal("none", indexes.StateOf("forgotten").State);
    }

    [Fact]
    public void The_sweep_runs_at_most_once_a_minute()
    {
        FakeTimeProvider clock = new(new DateTimeOffset(2026, 12, 10, 1, 0, 0, TimeSpan.Zero));
        LocatorIndexes indexes = Indexes(clock, TimeSpan.FromMinutes(1));

        indexes.Asked("a");
        clock.Advance(TimeSpan.FromSeconds(70));
        indexes.Asked("b"); // sweeps: "a" is 70 s idle
        Assert.Equal(1, indexes.Held);

        indexes.Asked("c");
        clock.Advance(TimeSpan.FromSeconds(61));
        indexes.Asked("d"); // a minute and a second since the last sweep: "b" and "c" are 61 s idle
        Assert.Equal(1, indexes.Held);

        clock.Advance(TimeSpan.FromSeconds(30));
        indexes.Asked("e"); // thirty seconds since the last sweep: nothing is looked at
        Assert.Equal(2, indexes.Held);
    }

    [Fact]
    public void The_idle_limit_is_a_setting_that_refuses_a_bad_value()
    {
        Microsoft.Extensions.Configuration.IConfiguration configured = new Microsoft.Extensions.Configuration.ConfigurationBuilder()
            .AddInMemoryCollection(new System.Collections.Generic.Dictionary<string, string?> { ["Graticula:Locators:IdleMinutes"] = "90" })
            .Build();
        Assert.Equal(TimeSpan.FromMinutes(90), LocatorSettings.Read(configured).Idle);
        Assert.Equal(TimeSpan.FromHours(24), LocatorSettings.Read(new Microsoft.Extensions.Configuration.ConfigurationBuilder().Build()).Idle);

        Microsoft.Extensions.Configuration.IConfiguration bad = new Microsoft.Extensions.Configuration.ConfigurationBuilder()
            .AddInMemoryCollection(new System.Collections.Generic.Dictionary<string, string?> { ["Graticula:Locators:IdleMinutes"] = "0" })
            .Build();
        Assert.Contains("IdleMinutes", Assert.Throws<InvalidOperationException>(() => LocatorSettings.Read(bad)).Message, StringComparison.Ordinal);
    }
}
