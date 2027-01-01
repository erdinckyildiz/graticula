using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Graticula.Platform.Postgres;
using Npgsql;
using NpgsqlTypes;

namespace Graticula.Host.Field;

/// <summary>A position a phone gave.</summary>
internal sealed record FieldFix(
    DateTimeOffset At, double X, double Y, float? Accuracy, float? Altitude, float? Speed, float? Heading, short? Battery);

/// <summary>A person as somebody who may see them does.</summary>
/// <param name="Id">The member.</param>
/// <param name="Name">The user name.</param>
/// <param name="FullName">The name they go by, where they gave one.</param>
/// <param name="Sharing">Whether they are sharing now.</param>
/// <param name="Since">Since when they are, or stopped.</param>
/// <param name="Heard">When their phone was last heard.</param>
/// <param name="Last">Their newest position that is kept.</param>
/// <param name="Views">The reader's views that show them.</param>
internal sealed record FieldPerson(
    Guid Id, string Name, string? FullName, bool Sharing, DateTimeOffset? Since, DateTimeOffset? Heard, FieldFix? Last, IReadOnlyList<Guid> Views);

/// <summary>A member named in a view.</summary>
internal sealed record FieldMember(Guid Id, string Name, string? FullName);

/// <summary>A view: whose location it shows, and to whom.</summary>
internal sealed record FieldView(Guid Id, string Name, IReadOnlyList<FieldMember> Shown, IReadOnlyList<FieldMember> Viewers);

/// <summary>
/// Where people are, and who may see it — ADR-398 §5, migration 179. Row-level security keeps each organisation's own.
/// </summary>
/// <remarks>
/// <b>Every read of a position names its reader</b>: nothing here gives one without asking whether a view lets them, so an endpoint
/// that forgets to ask has nothing to call.
/// </remarks>
internal sealed class FieldStore(NpgsqlDataSource root)
{
    /// <summary>The most positions a track is answered with.</summary>
    public const int MostTrack = 10_000;

    private const string Here = "coalesce(graticula_tenant(), '10000000-0000-0000-0000-000000000001')";

    /// <summary>Whether <c>@me</c> may see the member <c>p</c>: themselves, or through a view that shows them and that <c>@me</c> is a viewer of.</summary>
    private const string MaySee =
        """
        (p.id = @me or exists (
            select 1 from location_view_member s join location_view_member w on w.view_id = s.view_id
             where s.principal_id = p.id and s.role = 'shown' and w.principal_id = @me and w.role = 'viewer'))
        """;

    private NpgsqlCommand Command(string sql, params (string Name, object Value)[] values)
    {
        NpgsqlCommand command = TenantDataSources.Route(root).CreateCommand(sql);

        foreach ((string name, object value) in values)
        {
            command.Parameters.AddWithValue(name, value);
        }

        return command;
    }

    private static T? At<T>(NpgsqlDataReader r, int column)
        where T : struct => r.IsDBNull(column) ? null : r.GetFieldValue<T>(column);

    private static FieldFix Fix(NpgsqlDataReader r, int from) => new(
        r.GetFieldValue<DateTimeOffset>(from), r.GetDouble(from + 1), r.GetDouble(from + 2), At<float>(r, from + 3), At<float>(r, from + 4),
        At<float>(r, from + 5), At<float>(r, from + 6), At<short>(r, from + 7));

    private const string FixColumns = "f.at, f.lon, f.lat, f.accuracy, f.altitude, f.speed, f.heading, f.battery";

    /// <summary>Whether a view shows this member, and who sees them through one.</summary>
    public async Task<(bool Shown, IReadOnlyList<FieldMember> Viewers)> SeenByAsync(Guid me, CancellationToken cancellation)
    {
        await using NpgsqlCommand command = Command(
            """
            select distinct p.id, p.name, p.display_name
              from location_view_member s
              left join location_view_member w on w.view_id = s.view_id and w.role = 'viewer' and w.principal_id <> @me
              left join principal p on p.id = w.principal_id
             where s.principal_id = @me and s.role = 'shown'
             order by p.name
            """,
            ("me", me));
        await using NpgsqlDataReader r = await command.ExecuteReaderAsync(cancellation).ConfigureAwait(false);
        List<FieldMember> viewers = [];
        bool shown = false;

        while (await r.ReadAsync(cancellation).ConfigureAwait(false))
        {
            shown = true;

            if (!r.IsDBNull(0))
            {
                viewers.Add(new FieldMember(r.GetGuid(0), r.GetString(1), r.IsDBNull(2) ? null : r.GetString(2)));
            }
        }

        return (shown, viewers);
    }

    /// <summary>Keeps a person's positions, each once, and that their phone was heard.</summary>
    /// <returns>How many were new.</returns>
    public async Task<int> KeepAsync(Guid me, IReadOnlyList<FieldFix> fixes, bool sharing, DateTimeOffset since, CancellationToken cancellation)
    {
        await using NpgsqlCommand command = Command(
            """
            with heard as (
                insert into location_sharing as s (principal_id, sharing, since, heard_at) values (@me, @sharing, @since, now())
                on conflict (principal_id) do update
                   set since = case when s.sharing = excluded.sharing then s.since else excluded.since end,
                       sharing = excluded.sharing, heard_at = excluded.heard_at
            ), kept as (
                insert into location_fix (principal_id, at, lon, lat, accuracy, altitude, speed, heading, battery)
                select @me, * from unnest(@at, @lon, @lat, @accuracy, @altitude, @speed, @heading, @battery)
                on conflict (principal_id, at) do nothing
                returning 1
            )
            select count(*)::int from kept
            """,
            ("me", me), ("sharing", sharing), ("since", since), ("at", fixes.Select(f => f.At.ToUniversalTime()).ToArray()),
            ("lon", fixes.Select(f => f.X).ToArray()), ("lat", fixes.Select(f => f.Y).ToArray()));

        void Many(string name, NpgsqlDbType type, object values) => command.Parameters.Add(new NpgsqlParameter(name, NpgsqlDbType.Array | type) { Value = values });
        Many("accuracy", NpgsqlDbType.Real, fixes.Select(f => f.Accuracy).ToArray());
        Many("altitude", NpgsqlDbType.Real, fixes.Select(f => f.Altitude).ToArray());
        Many("speed", NpgsqlDbType.Real, fixes.Select(f => f.Speed).ToArray());
        Many("heading", NpgsqlDbType.Real, fixes.Select(f => f.Heading).ToArray());
        Many("battery", NpgsqlDbType.Smallint, fixes.Select(f => f.Battery).ToArray());

        return (int)(await command.ExecuteScalarAsync(cancellation).ConfigureAwait(false))!;
    }

    /// <summary>The people <paramref name="me"/> may see, each at their newest position; themselves among them once they have shared.</summary>
    public async Task<List<FieldPerson>> PeopleAsync(Guid me, CancellationToken cancellation)
    {
        await using NpgsqlCommand command = Command(
            $"""
            select p.id, p.name, p.display_name, coalesce(s.sharing, false), s.since, s.heard_at,
                   array(select x.view_id from location_view_member x join location_view_member w on w.view_id = x.view_id
                          where x.principal_id = p.id and x.role = 'shown' and w.principal_id = @me and w.role = 'viewer'),
                   {FixColumns}
              from principal p
              left join location_sharing s on s.principal_id = p.id
              left join lateral (select * from location_fix l where l.principal_id = p.id order by l.at desc limit 1) f on true
             where {MaySee} and (p.id <> @me or s.principal_id is not null or exists (
                       select 1 from location_view_member m where m.principal_id = @me and m.role = 'shown'))
             order by lower(coalesce(p.display_name, p.name)), p.name
            """,
            ("me", me));
        await using NpgsqlDataReader r = await command.ExecuteReaderAsync(cancellation).ConfigureAwait(false);
        List<FieldPerson> people = [];

        while (await r.ReadAsync(cancellation).ConfigureAwait(false))
        {
            people.Add(new FieldPerson(
                r.GetGuid(0), r.GetString(1), r.IsDBNull(2) ? null : r.GetString(2), r.GetBoolean(3), At<DateTimeOffset>(r, 4), At<DateTimeOffset>(r, 5),
                r.IsDBNull(7) ? null : Fix(r, 7), r.GetFieldValue<Guid[]>(6)));
        }

        return people;
    }

    /// <summary>A person <paramref name="me"/> may see, or null: whether there is no such person is not said.</summary>
    public async Task<FieldMember?> SeenAsync(Guid me, Guid person, CancellationToken cancellation)
    {
        await using NpgsqlCommand command = Command($"select p.id, p.name, p.display_name from principal p where p.id = @person and {MaySee}", ("me", me), ("person", person));
        await using NpgsqlDataReader r = await command.ExecuteReaderAsync(cancellation).ConfigureAwait(false);
        return await r.ReadAsync(cancellation).ConfigureAwait(false) ? new FieldMember(r.GetGuid(0), r.GetString(1), r.IsDBNull(2) ? null : r.GetString(2)) : null;
    }

    /// <summary>A person's positions between two times, oldest first, one more than <see cref="MostTrack"/> where there are more; none of somebody <paramref name="me"/> may not see.</summary>
    public async Task<List<FieldFix>> TrackAsync(Guid me, Guid person, DateTimeOffset from, DateTimeOffset to, CancellationToken cancellation)
    {
        await using NpgsqlCommand command = Command(
            $"""
            select {FixColumns} from principal p join location_fix f on f.principal_id = p.id
             where p.id = @person and {MaySee} and f.at >= @from and f.at < @to order by f.at limit {MostTrack + 1}
            """,
            ("me", me), ("person", person), ("from", from.ToUniversalTime()), ("to", to.ToUniversalTime()));
        await using NpgsqlDataReader r = await command.ExecuteReaderAsync(cancellation).ConfigureAwait(false);
        List<FieldFix> track = [];

        while (await r.ReadAsync(cancellation).ConfigureAwait(false))
        {
            track.Add(Fix(r, 0));
        }

        return track;
    }

    /// <summary>The views <paramref name="me"/> is a viewer of, by name.</summary>
    public async Task<List<(Guid Id, string Name)>> ViewsOfAsync(Guid me, CancellationToken cancellation)
    {
        await using NpgsqlCommand command = Command(
            "select v.id, v.name from location_view v join location_view_member m on m.view_id = v.id where m.principal_id = @me and m.role = 'viewer' order by lower(v.name)",
            ("me", me));
        await using NpgsqlDataReader r = await command.ExecuteReaderAsync(cancellation).ConfigureAwait(false);
        List<(Guid, string)> views = [];

        while (await r.ReadAsync(cancellation).ConfigureAwait(false))
        {
            views.Add((r.GetGuid(0), r.GetString(1)));
        }

        return views;
    }

    /// <summary>Every view of the organisation, or one.</summary>
    public async Task<List<FieldView>> ViewsAsync(Guid? only, CancellationToken cancellation)
    {
        await using NpgsqlCommand command = Command(
            $"""
            select v.id, v.name, m.role, p.id, p.name, p.display_name
              from location_view v left join location_view_member m on m.view_id = v.id left join principal p on p.id = m.principal_id
             {(only is null ? string.Empty : "where v.id = @only")}
             order by lower(v.name), v.id, lower(coalesce(p.display_name, p.name))
            """,
            only is { } one ? [("only", one)] : []);
        await using NpgsqlDataReader r = await command.ExecuteReaderAsync(cancellation).ConfigureAwait(false);
        List<FieldView> views = [];
        List<FieldMember> shown = [], viewers = [];

        while (await r.ReadAsync(cancellation).ConfigureAwait(false))
        {
            if (views.Count == 0 || views[^1].Id != r.GetGuid(0))
            {
                (shown, viewers) = ([], []);
                views.Add(new FieldView(r.GetGuid(0), r.GetString(1), shown, viewers));
            }

            if (!r.IsDBNull(3))
            {
                (r.GetString(2) == "shown" ? shown : viewers).Add(new FieldMember(r.GetGuid(3), r.GetString(4), r.IsDBNull(5) ? null : r.GetString(5)));
            }
        }

        return views;
    }

    /// <summary>The organisation's own members by user name; a name that is none of them is left out.</summary>
    public async Task<List<FieldMember>> MembersAsync(IReadOnlyCollection<string> names, CancellationToken cancellation)
    {
        await using NpgsqlCommand command = Command(
            $"select id, name, display_name from principal where kind = 'user' and tenant_id = {Here} and lower(name) = any(@names)",
            ("names", names.Select(n => n.ToLowerInvariant()).ToArray()));
        await using NpgsqlDataReader r = await command.ExecuteReaderAsync(cancellation).ConfigureAwait(false);
        List<FieldMember> members = [];

        while (await r.ReadAsync(cancellation).ConfigureAwait(false))
        {
            members.Add(new FieldMember(r.GetGuid(0), r.GetString(1), r.IsDBNull(2) ? null : r.GetString(2)));
        }

        return members;
    }

    /// <summary>Makes a view or changes one.</summary>
    /// <returns>False when another view of the organisation has the name, or the one to change is gone.</returns>
    public async Task<bool> SaveViewAsync(
        Guid id, bool made, string name, IReadOnlyCollection<Guid> shown, IReadOnlyCollection<Guid> viewers, CancellationToken cancellation)
    {
        // One statement: a view is never seen with the members of the one before it.
        await using NpgsqlCommand command = Command(
            $"""
            with saved as (
                {(made ? "insert into location_view (id, name) values (@id, @name) returning id" : "update location_view set name = @name where id = @id returning id")}
            ), wanted as (
                select unnest(@shown) as principal_id, 'shown' as role union select unnest(@viewers), 'viewer'
            ), gone as (
                delete from location_view_member m using saved
                 where m.view_id = saved.id and not exists (select 1 from wanted w where w.principal_id = m.principal_id and w.role = m.role)
            ), added as (
                insert into location_view_member (view_id, principal_id, role) select saved.id, w.principal_id, w.role from saved, wanted w
                on conflict do nothing
            )
            select count(*)::int from saved
            """,
            ("id", id), ("name", name), ("shown", shown.ToArray()), ("viewers", viewers.ToArray()));

        try
        {
            return (int)(await command.ExecuteScalarAsync(cancellation).ConfigureAwait(false))! > 0;
        }
        catch (PostgresException taken) when (taken.SqlState == PostgresErrorCodes.UniqueViolation)
        {
            return false;
        }
    }

    public async Task<bool> DeleteViewAsync(Guid id, CancellationToken cancellation)
    {
        await using NpgsqlCommand command = Command("delete from location_view where id = @id", ("id", id));
        return await command.ExecuteNonQueryAsync(cancellation).ConfigureAwait(false) > 0;
    }

    /// <summary>Deletes what is kept of one member, or of every member of the organisation.</summary>
    /// <returns>How many positions.</returns>
    public async Task<long> ForgetAsync(Guid? person, CancellationToken cancellation)
    {
        // Who is sharing now goes on doing so, and is heard again within a minute.
        await using NpgsqlCommand command = Command(
            $"""
            with states as (delete from location_sharing where tenant_id = {Here} and not sharing{(person is null ? string.Empty : " and principal_id = @person")}),
                 gone as (delete from location_fix where tenant_id = {Here}{(person is null ? string.Empty : " and principal_id = @person")} returning 1)
            select count(*) from gone
            """,
            person is { } one ? [("person", one)] : []);
        return (long)(await command.ExecuteScalarAsync(cancellation).ConfigureAwait(false))!;
    }

    /// <summary>The organisations of this server, for the hourly deletion.</summary>
    public async Task<List<Guid>> OrganisationsAsync(CancellationToken cancellation)
    {
        await using NpgsqlCommand command = Command("select id from tenant");
        await using NpgsqlDataReader r = await command.ExecuteReaderAsync(cancellation).ConfigureAwait(false);
        List<Guid> all = [];

        while (await r.ReadAsync(cancellation).ConfigureAwait(false))
        {
            all.Add(r.GetGuid(0));
        }

        return all;
    }

    /// <summary>Deletes an organisation's positions older than it keeps them, and the state of whoever was not heard for as long.</summary>
    /// <returns>How many positions.</returns>
    public async Task<long> ExpireAsync(Guid organisation, DateTimeOffset before, CancellationToken cancellation)
    {
        await using NpgsqlCommand command = Command(
            """
            with states as (delete from location_sharing where tenant_id = @organisation and heard_at < @before),
                 gone as (delete from location_fix where tenant_id = @organisation and at < @before returning 1)
            select count(*) from gone
            """,
            ("organisation", organisation), ("before", before.ToUniversalTime()));
        command.CommandTimeout = 300;
        return (long)(await command.ExecuteScalarAsync(cancellation).ConfigureAwait(false))!;
    }
}
