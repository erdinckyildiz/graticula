using System;
using System.Text.Json;
using Xunit;

namespace Graticula.Host.Tests;

/// <summary>
/// ADR-352: when a server tells graticula.com that it is running, and what it sends. Pure: <see cref="InstallationReport"/>
/// decides all three without a network.
/// </summary>
public sealed class AnInstallationReportSendsOnlyWhatItSaysTests
{
    [Theory]
    [InlineData(null, null, true)]
    [InlineData("on", null, true)]
    [InlineData("off", null, false)]
    [InlineData("OFF", null, false)]
    [InlineData("false", null, false)]
    [InlineData("0", null, false)]
    [InlineData(" no ", null, false)]
    [InlineData(null, "true", false)]
    [InlineData(null, "1", false)]
    [InlineData(null, "false", true)]
    [InlineData("on", "true", false)]
    public void It_is_on_unless_turned_off_or_run_by_a_CI_system(string? setting, string? ci, bool on)
    {
        Assert.Equal(on, InstallationReport.IsOn(setting, ci));
    }

    [Fact]
    public void A_report_is_due_the_first_time_and_then_a_week_after_the_last()
    {
        DateTimeOffset now = new(2026, 12, 14, 12, 0, 0, TimeSpan.Zero);
        Assert.True(InstallationReport.Due(null, now));
        Assert.False(InstallationReport.Due(now.AddDays(-6.9), now));
        Assert.True(InstallationReport.Due(now.AddDays(-7), now));
    }

    [Fact]
    public void The_body_is_the_id_the_version_and_the_event_and_nothing_else()
    {
        using JsonDocument first = JsonDocument.Parse(JsonSerializer.Serialize(InstallationReport.Body("abc", "2.0.12", first: true)));
        string[] names = [.. System.Linq.Enumerable.Select(first.RootElement.EnumerateObject(), p => p.Name)];
        Assert.Equal(["id", "version", "event"], names);
        Assert.Equal("install", first.RootElement.GetProperty("event").GetString());

        using JsonDocument later = JsonDocument.Parse(JsonSerializer.Serialize(InstallationReport.Body("abc", "2.0.12", first: false)));
        Assert.Equal("running", later.RootElement.GetProperty("event").GetString());
    }

    [Fact]
    public void A_server_waits_ten_minutes_before_its_first_report_so_a_start_and_stop_is_not_counted()
    {
        Assert.Equal(TimeSpan.FromMinutes(10), InstallationReport.FirstAfter);
        Assert.Equal(TimeSpan.FromDays(7), InstallationReport.Every);
    }
}
