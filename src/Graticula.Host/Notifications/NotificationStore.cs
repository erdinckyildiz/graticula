using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Threading;
using System.Threading.Tasks;
using Graticula.Platform.Postgres;
using Npgsql;
using NpgsqlTypes;

namespace Graticula.Host.Notifications;

/// <summary>The kinds of notification, in the order the settings list them — ADR-400 §5.3.</summary>
internal static class NotificationKinds
{
    /// <summary>A step of a job waits on the member.</summary>
    public const string Task = "task";

    /// <summary>The server could not do a step of a job the member has.</summary>
    public const string Failed = "failed";

    /// <summary>A stream the member follows raised an alert.</summary>
    public const string Alert = "alert";

    /// <summary>A layer or form the member follows has new records.</summary>
    public const string Records = "records";

    /// <summary>Somebody commented on an item that is the member's, or that they follow.</summary>
    public const string Comment = "comment";

    /// <summary>A report that is sent to the member was made; or one of their own could not be.</summary>
    public const string Report = "report";

    /// <summary>All of them.</summary>
    public static readonly string[] All = [Task, Failed, Alert, Records, Comment, Report];
}

/// <summary>A notification as its member reads it.</summary>
internal sealed record Notification(
    Guid Id, string Kind, string Link, int Count, JsonObject Data, DateTimeOffset Created, DateTimeOffset Updated, bool Read);

/// <summary>What a member chose about being told.</summary>
/// <param name="Mail">Whether it is mailed too.</param>
/// <param name="Quiet">The kinds they are not told of at all.</param>
internal sealed record NotificationChoice(bool Mail, string[] Quiet);

/// <summary>A member whose notifications are due to be mailed.</summary>
internal sealed record MailDue(Guid Member, Guid Tenant, string Name, string Email, IReadOnlyList<Notification> What);

/// <summary>The notifications, the follows and the choices — ADR-400 §5.3, migration 180. Row-level security keeps each organisation's own.</summary>
internal sealed class NotificationStore(NpgsqlDataSource root)
{
    /// <summary>How long a notification is kept.</summary>
    public static readonly TimeSpan Keep = TimeSpan.FromDays(60);

    /// <summary>The most one member has.</summary>
    public const int Most = 500;

    private const string Columns = "n.id, n.kind, n.link, n.count, n.data::text, n.created_at, n.updated_at, n.read_at is not null";

    /// <summary>
    /// Whether the member <c>p</c> may open the item <c>i</c> now. A notification names what an item holds, so it is asked when one is
    /// raised and not when the follow was made.
    /// </summary>
    internal const string MayOpen =
        """
        (i.owner_principal_id = p.id or i.sharing in ('public', 'allorganizations') or (i.sharing = 'organization' and i.tenant_id = p.tenant_id)
         or exists (select 1 from item_group ig join sharing_group_member gm on gm.group_id = ig.group_id where ig.item_id = i.id and gm.principal_id = p.id)
         or exists (select 1 from principal_role pr where pr.principal_id = p.id and pr.role_name = 'administrator' and i.tenant_id = p.tenant_id))
        """;

    /// <summary>What is mailed here: a report that was made is a mail of its own, with the report in it (ADR-404 §5.5).</summary>
    private const string ByDigest = "(n.kind <> 'report' or n.data ? 'failed')";

    private NpgsqlCommand Command(string sql, params (string Name, object Value)[] values)
    {
        NpgsqlCommand command = TenantDataSources.Route(root).CreateCommand(sql);

        foreach ((string name, object value) in values)
        {
            command.Parameters.Add(value is JsonNode json
                ? new NpgsqlParameter(name, NpgsqlDbType.Jsonb) { Value = json.ToJsonString() }
                : new NpgsqlParameter(name, value));
        }

        return command;
    }

    private static Notification Read(NpgsqlDataReader r, int at = 0) => new(
        r.GetGuid(at), r.GetString(at + 1), r.GetString(at + 2), r.GetInt32(at + 3), JsonNode.Parse(r.GetString(at + 4)) as JsonObject ?? [],
        r.GetFieldValue<DateTimeOffset>(at + 5), r.GetFieldValue<DateTimeOffset>(at + 6), r.GetBoolean(at + 7));

    /// <summary>
    /// Tells members, whom the condition <c>to</c> over <c>principal p</c> and <c>item i</c> names, of something about an item. One unread notification stands for a subject: told again, it counts and comes to the top.
    /// </summary>
    private async Task<int> TellAsync(
        string to, Guid item, string kind, string subject, JsonObject data, string link, int count, string? except, (string, object)[] also, CancellationToken cancellation)
    {
        await using NpgsqlCommand command = Command(
            $"""
            insert into notification (id, tenant_id, principal_id, kind, subject, item_id, data, link, count)
            select gen_random_uuid(), p.tenant_id, p.id, @kind, @subject, i.id, @data || jsonb_build_object('item', i.title), @link, @count
              from item i join principal p on {to}
             where i.id = @item and p.kind = 'user' and p.disabled_at is null and lower(p.name) <> lower(@except) and {MayOpen}
               and not exists (select 1 from notification_setting s where s.principal_id = p.id and @kind = any(s.quiet))
            on conflict (principal_id, kind, subject) where read_at is null do update
               set count = notification.count + excluded.count, data = excluded.data, link = excluded.link, updated_at = now(), mailed_at = null
            """,
            [("item", item), ("kind", kind), ("subject", subject), ("data", data), ("link", link), ("count", count), ("except", except ?? string.Empty), .. also]);
        return await command.ExecuteNonQueryAsync(cancellation).ConfigureAwait(false);
    }

    /// <summary>Tells members by name, and everybody in some groups.</summary>
    public Task<int> TellNamedAsync(
        Guid item, string[] names, Guid[] groups, string kind, string subject, JsonObject data, string link, string? except, CancellationToken cancellation) =>
        TellAsync(
            """
            ((lower(p.name) = any(@names) and p.tenant_id = i.tenant_id)
             or exists (select 1 from sharing_group_member m where m.principal_id = p.id and m.group_id = any(@groups)))
            """, item, kind, subject, data, link, 1, except, [("names", names), ("groups", groups)], cancellation);

    /// <summary>
    /// Tells the one a task is assigned to, once: the same task edited again is no news to them. Whoever had it before has nothing left to
    /// read, and is told again should it come back to them.
    /// </summary>
    public async Task AssignedAsync(Guid item, string who, string subject, JsonObject data, string link, string? except, CancellationToken cancellation)
    {
        await using (NpgsqlCommand others = Command(
            "delete from notification n using principal p where p.id = n.principal_id and n.kind = @kind and n.subject = @subject and lower(p.name) <> lower(@who)",
            ("kind", NotificationKinds.Task), ("subject", subject), ("who", who)))
        {
            await others.ExecuteNonQueryAsync(cancellation).ConfigureAwait(false);
        }

        await TellAsync(
            """
            (lower(p.name) = lower(@who) and p.tenant_id = i.tenant_id
             and not exists (select 1 from notification t where t.principal_id = p.id and t.kind = @kind and t.subject = @subject))
            """, item, NotificationKinds.Task, subject, data, link, 1, except, [("who", who)], cancellation).ConfigureAwait(false);
    }

    /// <summary>Takes back tasks that wait on nobody any more: done, deleted or given back.</summary>
    public async Task OverAsync(string kind, string[] subjects, CancellationToken cancellation)
    {
        await using NpgsqlCommand command = Command("delete from notification where kind = @kind and subject = any(@subjects)", ("kind", kind), ("subjects", subjects));
        await command.ExecuteNonQueryAsync(cancellation).ConfigureAwait(false);
    }

    /// <summary>Tells whoever follows an item, and its owner where asked.</summary>
    public Task<int> TellFollowersAsync(
        Guid item, bool owner, string kind, string subject, JsonObject data, string link, int count, string? except, CancellationToken cancellation) =>
        TellAsync(
            """
            (exists (select 1 from notification_follow f where f.principal_id = p.id and f.item_id = i.id) or (@owner and p.id = i.owner_principal_id))
            """, item, kind, subject, data, link, count, except, [("owner", owner)], cancellation);

    /// <summary>What a member reads, newest first.</summary>
    public async Task<(IReadOnlyList<Notification> Rows, int Unread)> ListAsync(Guid me, bool unread, int most, CancellationToken cancellation)
    {
        List<Notification> rows = [];

        await using (NpgsqlCommand command = Command(
            $"select {Columns} from notification n where n.principal_id = @me and (not @unread or n.read_at is null) order by n.updated_at desc limit @most",
            ("me", me), ("unread", unread), ("most", most)))
        {
            await using NpgsqlDataReader r = await command.ExecuteReaderAsync(cancellation).ConfigureAwait(false);

            while (await r.ReadAsync(cancellation).ConfigureAwait(false))
            {
                rows.Add(Read(r));
            }
        }

        await using NpgsqlCommand count = Command("select count(*)::int from notification where principal_id = @me and read_at is null", ("me", me));
        return (rows, (int)(await count.ExecuteScalarAsync(cancellation).ConfigureAwait(false))!);
    }

    /// <summary>Marks notifications read: those named, or every one up to a moment.</summary>
    public async Task ReadAsync(Guid me, Guid[]? ids, DateTimeOffset until, CancellationToken cancellation)
    {
        await using NpgsqlCommand command = Command(
            "update notification set read_at = now() where principal_id = @me and read_at is null and (id = any(@ids) or (@all and updated_at <= @until))",
            ("me", me), ("ids", ids ?? []), ("all", ids is null), ("until", until.ToUniversalTime()));
        await command.ExecuteNonQueryAsync(cancellation).ConfigureAwait(false);
    }

    /// <summary>Takes back what no longer waits: a step somebody did.</summary>
    public async Task OverAsync(string kind, string subject, string[] stillNames, Guid[] stillGroups, CancellationToken cancellation)
    {
        await using NpgsqlCommand command = Command(
            """
            update notification n set read_at = now() from principal p
             where p.id = n.principal_id and n.kind = @kind and n.subject = @subject and n.read_at is null and not (lower(p.name) = any(@names))
               and not exists (select 1 from sharing_group_member m where m.principal_id = p.id and m.group_id = any(@groups))
            """, ("kind", kind), ("subject", subject), ("names", stillNames), ("groups", stillGroups));
        await command.ExecuteNonQueryAsync(cancellation).ConfigureAwait(false);
    }

    /// <summary>What a member chose.</summary>
    public async Task<NotificationChoice> ChoiceAsync(Guid me, CancellationToken cancellation)
    {
        await using NpgsqlCommand command = Command("select mail, quiet from notification_setting where principal_id = @me", ("me", me));
        await using NpgsqlDataReader r = await command.ExecuteReaderAsync(cancellation).ConfigureAwait(false);
        return await r.ReadAsync(cancellation).ConfigureAwait(false) ? new NotificationChoice(r.GetBoolean(0), r.GetFieldValue<string[]>(1)) : new NotificationChoice(true, []);
    }

    /// <summary>Keeps what a member chose.</summary>
    public async Task ChooseAsync(Guid me, NotificationChoice choice, CancellationToken cancellation)
    {
        await using NpgsqlCommand command = Command(
            """
            insert into notification_setting (principal_id, tenant_id, mail, quiet) select id, tenant_id, @mail, @quiet from principal where id = @me
            on conflict (principal_id) do update set mail = excluded.mail, quiet = excluded.quiet
            """, ("me", me), ("mail", choice.Mail), ("quiet", choice.Quiet));
        await command.ExecuteNonQueryAsync(cancellation).ConfigureAwait(false);
    }

    /// <summary>Whether a member follows an item, or null where they may not open it.</summary>
    public async Task<bool?> FollowsAsync(Guid me, Guid item, CancellationToken cancellation)
    {
        await using NpgsqlCommand command = Command(
            $"""
            select exists (select 1 from notification_follow f where f.principal_id = p.id and f.item_id = i.id)
              from item i join principal p on p.id = @me where i.id = @item and {MayOpen}
            """, ("me", me), ("item", item));
        return await command.ExecuteScalarAsync(cancellation).ConfigureAwait(false) as bool?;
    }

    /// <summary>Follows an item, or stops.</summary>
    /// <returns>Whether the member may open it.</returns>
    public async Task<bool> FollowAsync(Guid me, Guid item, bool follow, CancellationToken cancellation)
    {
        if (!follow)
        {
            // Stopping is always allowed: an item that is out of reach may still be followed.
            await using NpgsqlCommand stop = Command("delete from notification_follow where principal_id = @me and item_id = @item", ("me", me), ("item", item));
            await stop.ExecuteNonQueryAsync(cancellation).ConfigureAwait(false);
            return true;
        }

        if (await FollowsAsync(me, item, cancellation).ConfigureAwait(false) is not { } already)
        {
            return false;
        }

        if (!already)
        {
            await using NpgsqlCommand start = Command(
                "insert into notification_follow (principal_id, item_id, tenant_id) select id, @item, tenant_id from principal where id = @me on conflict do nothing",
                ("me", me), ("item", item));
            await start.ExecuteNonQueryAsync(cancellation).ConfigureAwait(false);
        }

        return true;
    }

    /// <summary>What a member follows, by title.</summary>
    public async Task<IReadOnlyList<(Guid Id, string Title, string Kind)>> FollowingAsync(Guid me, CancellationToken cancellation)
    {
        await using NpgsqlCommand command = Command(
            "select i.id, i.title, i.kind from notification_follow f join item i on i.id = f.item_id where f.principal_id = @me order by lower(i.title), i.id limit 1000", ("me", me));
        await using NpgsqlDataReader r = await command.ExecuteReaderAsync(cancellation).ConfigureAwait(false);
        List<(Guid, string, string)> rows = [];

        while (await r.ReadAsync(cancellation).ConfigureAwait(false))
        {
            rows.Add((r.GetGuid(0), r.GetString(1), r.GetString(2)));
        }

        return rows;
    }

    /// <summary>Whoever follows one item follows another too: a form's followers, the layer its answers are kept in.</summary>
    public async Task CarryAsync(Guid from, Guid to, CancellationToken cancellation)
    {
        await using NpgsqlCommand command = Command(
            "insert into notification_follow (principal_id, item_id, tenant_id) select principal_id, @to, tenant_id from notification_follow where item_id = @from on conflict do nothing",
            ("from", from), ("to", to));
        await command.ExecuteNonQueryAsync(cancellation).ConfigureAwait(false);
    }

    /// <summary>Whether anybody follows an item: asked on every edit, so it is one index read.</summary>
    public async Task<bool> FollowedAsync(Guid item, CancellationToken cancellation)
    {
        await using NpgsqlCommand command = Command("select exists (select 1 from notification_follow where item_id = @item)", ("item", item));
        return await command.ExecuteScalarAsync(cancellation).ConfigureAwait(false) is true;
    }

    /// <summary>
    /// Members whose unread notifications are due to be mailed, each claimed by this call: what they have waited a minute, and whoever was
    /// mailed in the last quarter of an hour is left until it is over. Only to an address that answered (ADR-400 §5.2).
    /// </summary>
    public async Task<IReadOnlyList<MailDue>> DueAsync(int most, CancellationToken cancellation)
    {
        List<(Guid Member, Guid Tenant, string Name, string Email, Notification What)> rows = [];

        await using (NpgsqlCommand command = Command(
            $"""
            with due as (
                select p.id, p.tenant_id, coalesce(nullif(btrim(p.display_name), ''), p.name) as name, p.email_verified as email
                  from principal p left join notification_setting s on s.principal_id = p.id
                 where p.disabled_at is null and p.email_verified is not null and lower(p.email) = lower(p.email_verified) and coalesce(s.mail, true)
                   and coalesce(s.mailed_at, '-infinity') < now() - interval '15 minutes'
                   and exists (select 1 from notification n where n.principal_id = p.id and n.mailed_at is null and n.read_at is null and {ByDigest}
                                  and n.updated_at < now() - interval '1 minute' and n.updated_at > now() - interval '1 day')
                 order by p.id limit @most for update of p skip locked),
            held as (
                insert into notification_setting (principal_id, tenant_id, mailed_at) select id, tenant_id, now() from due
                on conflict (principal_id) do update set mailed_at = now() returning principal_id),
            said as (
                update notification n set mailed_at = now() from due where n.principal_id = due.id and n.mailed_at is null and n.read_at is null and {ByDigest}
                returning n.*)
            select due.id, due.tenant_id, due.name, due.email, {Columns} from said n join due on due.id = n.principal_id order by due.id, n.updated_at desc
            """, ("most", most)))
        {
            await using NpgsqlDataReader r = await command.ExecuteReaderAsync(cancellation).ConfigureAwait(false);

            while (await r.ReadAsync(cancellation).ConfigureAwait(false))
            {
                rows.Add((r.GetGuid(0), r.GetGuid(1), r.GetString(2), r.GetString(3), Read(r, 4)));
            }
        }

        return [.. rows.GroupBy(r => r.Member).Select(g => new MailDue(g.Key, g.First().Tenant, g.First().Name, g.First().Email, [.. g.Select(r => r.What)]))];
    }

    /// <summary>Deletes notifications past their age or their number, and links and mail that are over.</summary>
    public async Task PruneAsync(CancellationToken cancellation)
    {
        await using NpgsqlCommand command = Command(
            """
            delete from notification where updated_at < now() - @keep;
            delete from notification a using (
                select id, row_number() over (partition by principal_id order by updated_at desc) as n from notification) o where a.id = o.id and o.n > @most;
            delete from account_link where expires_at < now();
            delete from mail_outbox where finished_at < now() - interval '30 days';
            """, ("keep", Keep), ("most", Most));
        await command.ExecuteNonQueryAsync(cancellation).ConfigureAwait(false);
    }
}
