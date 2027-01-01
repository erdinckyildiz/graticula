using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Graticula.Host.Field;
using Graticula.Platform.Postgres;
using Microsoft.Extensions.Logging.Abstractions;
using Npgsql;
using Xunit;

namespace Graticula.Host.Tests;

/// <summary>ADR-398: a position is read by its person and by the viewers of a view that shows them, kept once, and deleted when it is old.</summary>
public sealed class WhereSomebodyIsIsSeenOnlyThroughAViewTests
{
    private static readonly DateTimeOffset Now = new(2027, 1, 1, 12, 0, 0, TimeSpan.Zero);

    private static readonly int[] Ages = [1, 6, 8, 29, 31];

    private static FieldFixSent Sent(DateTimeOffset at, double x = 32.85, double y = 39.92, double? heading = null) => new(at.ToUnixTimeMilliseconds(), x, y, Heading: heading);

    [Fact]
    public void A_position_that_cannot_be_kept_does_not_stop_the_others()
    {
        (List<FieldFix> kept, int old, int ahead, int wrong) = FieldEndpoints.Sorted(
            [
                Sent(Now), Sent(Now), Sent(Now.AddMinutes(4)), Sent(Now.AddMinutes(6)), Sent(Now.AddDays(-29)), Sent(Now.AddDays(-31)),
                Sent(Now, 181), Sent(Now, 0, double.NaN), null, Sent(Now.AddMinutes(-1), heading: 720),
            ],
            Now,
            days: 30);

        Assert.Equal((4, 1, 1, 3), (kept.Count, old, ahead, wrong));
        Assert.Null(kept.Single(f => f.At == Now.AddMinutes(-1)).Heading);
    }

    [Theory]
    [InlineData(null, false, 30, 30)]
    [InlineData("not json", false, 30, 30)]
    [InlineData("""{"enabled":true,"days":7,"seconds":60}""", true, 7, 60)]
    [InlineData("""{"enabled":true,"days":0,"seconds":60}""", false, 30, 30)]
    public void Sharing_is_off_unless_the_setting_says_otherwise(string? stored, bool enabled, int days, int seconds) =>
        Assert.Equal(new FieldSettings(enabled, days, seconds), FieldSettings.Parse(stored));

    [Fact]
    public async Task Only_the_person_and_a_views_viewers_read_a_position()
    {
        TwoNodeSite site = new();
        await using Dropped dropped = new(site);
        await site.InitializeAsync();
        await using NpgsqlDataSource data = NpgsqlDataSource.Create(site.Store);
        FieldStore store = new(data);
        Guid worker = await MemberAsync(data, "worker"), lead = await MemberAsync(data, "lead"), other = await MemberAsync(data, "other");
        Guid foreign = await MemberAsync(data, "foreign", new Guid("20000000-0000-0000-0000-000000000002"));
        DateTimeOffset at = DateTimeOffset.UtcNow.AddMinutes(-5);
        at = at.AddTicks(-(at.Ticks % TimeSpan.TicksPerMillisecond));
        FieldFix[] fixes = [new(at, 32, 39, 5, null, null, null, 80), new(at.AddMinutes(1), 33, 40, null, 900, 1.5f, 90, null)];
        CancellationToken none = CancellationToken.None;

        // A member of another organisation is nobody's here.
        Assert.Equal(["lead", "worker"], (await store.MembersAsync(["WORKER", "lead", "foreign"], none)).Select(m => m.Name).Order());

        Guid view = Guid.NewGuid();
        Assert.False((await store.SeenByAsync(worker, none)).Shown);
        Assert.True(await store.SaveViewAsync(view, made: true, "North", [worker], [lead], none));
        Assert.False(await store.SaveViewAsync(Guid.NewGuid(), made: true, "NORTH", [], [], none));
        Assert.Equal(["lead"], (await store.SeenByAsync(worker, none)).Viewers.Select(v => v.Name));

        // What is sent again is not kept again.
        Assert.Equal(2, await store.KeepAsync(worker, fixes, sharing: true, at, none));
        Assert.Equal(0, await store.KeepAsync(worker, fixes, sharing: true, at.AddMinutes(3), none));

        FieldPerson seen = Assert.Single(await store.PeopleAsync(lead, none));
        Assert.Equal((worker, true, at, fixes[1]), (seen.Id, seen.Sharing, seen.Since, seen.Last));
        Assert.Equal(fixes, await store.TrackAsync(lead, worker, at, at.AddHours(1), none));
        Assert.Equal(fixes, await store.TrackAsync(worker, worker, at, at.AddHours(1), none));

        foreach (Guid stranger in new[] { other, foreign })
        {
            Assert.Empty(await store.PeopleAsync(stranger, none));
            Assert.Null(await store.SeenAsync(stranger, worker, none));
            Assert.Empty(await store.TrackAsync(stranger, worker, at, at.AddHours(1), none));
        }

        // Being shown in a view is not seeing who else is in it, nor its viewers.
        Assert.True(await store.SaveViewAsync(view, made: false, "North", [worker, other], [lead], none));
        Assert.Equal([other], (await store.PeopleAsync(other, none)).Select(p => p.Id));
        Assert.Null(await store.SeenAsync(worker, lead, none));

        // Out of the view, out of sight.
        Assert.True(await store.SaveViewAsync(view, made: false, "North", [other], [lead], none));
        Assert.Equal([other], (await store.PeopleAsync(lead, none)).Select(p => p.Id));
        Assert.Empty(await store.TrackAsync(lead, worker, at, at.AddHours(1), none));

        // Deleting the member deletes the positions.
        await ExecuteAsync(data, $"delete from principal where id = '{worker}'");
        Assert.Equal(0L, await CountAsync(data, "location_fix"));
        Assert.Equal(0L, await CountAsync(data, "location_sharing"));
    }

    [Fact]
    public async Task What_is_older_than_it_is_kept_is_deleted()
    {
        TwoNodeSite site = new();
        await using Dropped dropped = new(site);
        await site.InitializeAsync();
        await using NpgsqlDataSource data = NpgsqlDataSource.Create(site.Store);
        FieldStore store = new(data);
        Guid worker = await MemberAsync(data, "worker");
        DateTimeOffset now = DateTimeOffset.UtcNow;
        PostgresServerSettingStore settings = new(data);
        FieldRetention sweep = new(store, settings, NullLogger<FieldRetention>.Instance);

        await store.KeepAsync(worker, [.. Ages.Select(d => new FieldFix(now.AddDays(-d), 32, 39, null, null, null, null, null))], true, now, CancellationToken.None);

        await sweep.PassAsync(now, CancellationToken.None);
        Assert.Equal(4L, await CountAsync(data, "location_fix"));

        await settings.WriteAsync(FieldSettings.Name, new FieldSettings(true, 7).ToJson(), null, CancellationToken.None);
        await sweep.PassAsync(now, CancellationToken.None);
        Assert.Equal(2L, await CountAsync(data, "location_fix"));
        Assert.Equal(1L, await CountAsync(data, "location_sharing"));
    }

    private sealed class Dropped(TwoNodeSite site) : IAsyncDisposable
    {
        public async ValueTask DisposeAsync() => await ((IAsyncLifetime)site).DisposeAsync();
    }

    private static async Task<Guid> MemberAsync(NpgsqlDataSource data, string name, Guid? organisation = null)
    {
        Guid id = Guid.NewGuid();

        if (organisation is { } tenant)
        {
            await ExecuteAsync(data, $"insert into tenant (id, key, name, portal_id) values ('{tenant}', 'second', 'Second', '00000000000000AB') on conflict do nothing");
        }

        await ExecuteAsync(
            data, $"insert into principal (id, kind, name, tenant_id) values ('{id}', 'user', '{name}', '{organisation ?? new Guid("10000000-0000-0000-0000-000000000001")}')");
        return id;
    }

    private static async Task ExecuteAsync(NpgsqlDataSource data, string sql)
    {
        await using NpgsqlCommand command = data.CreateCommand(sql);
        await command.ExecuteNonQueryAsync();
    }

    private static async Task<long> CountAsync(NpgsqlDataSource data, string table)
    {
        await using NpgsqlCommand command = data.CreateCommand($"select count(*) from {table}");
        return (long)(await command.ExecuteScalarAsync())!;
    }
}
