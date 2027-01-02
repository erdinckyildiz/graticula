using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using Graticula.Host.Notifications;
using Graticula.Host.Runs;
using Npgsql;

namespace Graticula.Host.Reports;

/// <summary>What is known of a run's file.</summary>
/// <param name="Pages">How many pages it has, or null where none was made.</param>
/// <param name="Size">Its size, or null when it is no longer kept.</param>
/// <param name="Sent">To how many it was sent, <see cref="ReportStore.HeldBack"/>, or null when it was not to be.</param>
internal sealed record ReportFile(int? Pages, long? Size, int? Sent);

/// <summary>Somebody a report is sent to.</summary>
/// <param name="Id">The member.</param>
/// <param name="Login">Their user name.</param>
/// <param name="Name">How they are addressed.</param>
/// <param name="Email">Their address that answered, or null where none did or they want no mail.</param>
/// <param name="Opens">Whether they may open the report itself.</param>
internal sealed record ReportReader(Guid Id, string Login, string Name, string? Email, bool Opens);

/// <summary>The runs of reports and what each made — ADR-404 §5.4, migration 182.</summary>
internal sealed class ReportStore(NpgsqlDataSource root) : ItemRunStore(root, "report_plan", "report_run")
{
    /// <summary>How many of a report's files are kept.</summary>
    public const int MostFiles = 12;

    /// <summary>How often a report is sent in a day, by hand and by the clock together.</summary>
    public const int MostSent = 10;

    /// <summary>In place of to how many a report was sent: to nobody, there having been nothing to show.</summary>
    public const int HeldBack = -1;

    /// <summary>Remembers the address a report was saved at.</summary>
    public Task ReachedAtAsync(string item, string origin, CancellationToken cancellation) =>
        DoAsync("update report_plan set origin = @origin where item_id = @item", cancellation, ("item", Guid.Parse(item)), ("origin", origin));

    /// <summary>The address a report was saved at, or null.</summary>
    public async Task<string?> ReachedAtAsync(string item, CancellationToken cancellation)
    {
        await using NpgsqlCommand command = Command("select origin from report_plan where item_id = @item", ("item", Guid.Parse(item)));
        return await command.ExecuteScalarAsync(cancellation).ConfigureAwait(false) as string;
    }

    /// <summary>Who sends a report, as its readers know them, and where an answer reaches them: their own address, once it answered.</summary>
    public async Task<(string Name, string? Answers)> SenderAsync(Guid member, CancellationToken cancellation)
    {
        await using NpgsqlCommand command = Command(
            """
            select coalesce(nullif(btrim(display_name), ''), name), case when lower(email) = lower(email_verified) then email_verified end
              from principal where id = @member
            """, ("member", member));
        await using NpgsqlDataReader r = await command.ExecuteReaderAsync(cancellation).ConfigureAwait(false);
        return await r.ReadAsync(cancellation).ConfigureAwait(false) ? (r.GetString(0), r.IsDBNull(1) ? null : r.GetString(1)) : (string.Empty, null);
    }

    /// <summary>Asks for a run by hand: made only, or sent too.</summary>
    /// <returns>The run, or null where the report was sent too often today.</returns>
    public async Task<Guid?> AskAsync(string item, string by, bool send, CancellationToken cancellation)
    {
        await using NpgsqlCommand command = Command(
            """
            with many as (select count(*) as n from report_run where item_id = @item and send and state <> 'failed' and created_at > now() - interval '1 day'),
            asked as (
                insert into report_run (id, item_id, state, asked_by, send) select @id, @item, 'queued', @by, @send where not @send or (select n from many) < @most
                on conflict (item_id) where state in ('queued', 'running') do nothing
                returning id)
            select id from asked union all select id from report_run where item_id = @item and state in ('queued', 'running') limit 1
            """,
            ("id", Guid.NewGuid()), ("item", Guid.Parse(item)), ("by", by), ("send", send), ("most", MostSent));
        return await command.ExecuteScalarAsync(cancellation).ConfigureAwait(false) as Guid?;
    }

    /// <summary>Whether a run is to be sent, and was not yet: one taken up again after its server stopped may have been.</summary>
    public async Task<bool> SendsAsync(Guid run, CancellationToken cancellation)
    {
        await using NpgsqlCommand command = Command("select send and sent is null from report_run where id = @id", ("id", run));
        return await command.ExecuteScalarAsync(cancellation).ConfigureAwait(false) is true;
    }

    /// <summary>Keeps what a run made, and lets go of the oldest files.</summary>
    public Task KeepAsync(Guid run, string item, byte[] file, int pages, CancellationToken cancellation) =>
        DoAsync(
            """
            update report_run set file = @file, pages = @pages where id = @id;
            update report_run set file = null where file is not null and item_id = @item and id in (
                select id from (select id, row_number() over (order by created_at desc) n from report_run where item_id = @item and file is not null) r where n > @most)
            """, cancellation, ("id", run), ("item", Guid.Parse(item)), ("file", file), ("pages", pages), ("most", MostFiles));

    /// <summary>Says to how many a run is sent, before it is: what a server that stops meanwhile did not send is not sent twice.</summary>
    public Task SentAsync(Guid run, int many, CancellationToken cancellation) =>
        DoAsync("update report_run set sent = @sent where id = @id", cancellation, ("id", run), ("sent", many));

    /// <summary>What a run made, or null when it is not kept.</summary>
    public async Task<byte[]?> FileAsync(Guid run, string? item, CancellationToken cancellation)
    {
        await using NpgsqlCommand command = Command(
            "select file from report_run where id = @id and (@item = '' or item_id::text = @item)", ("id", run), ("item", item is null ? string.Empty : Guid.Parse(item).ToString("D")));
        return await command.ExecuteScalarAsync(cancellation).ConfigureAwait(false) as byte[];
    }

    /// <summary>What is known of the files of a report's runs.</summary>
    public async Task<Dictionary<Guid, ReportFile>> FilesAsync(string item, CancellationToken cancellation)
    {
        await using NpgsqlCommand command = Command("select id, pages, octet_length(file)::bigint, sent from report_run where item_id = @item", ("item", Guid.Parse(item)));
        await using NpgsqlDataReader r = await command.ExecuteReaderAsync(cancellation).ConfigureAwait(false);
        Dictionary<Guid, ReportFile> files = [];

        while (await r.ReadAsync(cancellation).ConfigureAwait(false))
        {
            files[r.GetGuid(0)] = new ReportFile(r.IsDBNull(1) ? null : r.GetInt32(1), r.IsDBNull(2) ? null : r.GetInt64(2), r.IsDBNull(3) ? null : r.GetInt32(3));
        }

        return files;
    }

    /// <summary>
    /// The members a report is sent to: those named, and those of the groups that whoever saved it is a member of. One who may no longer sign
    /// in is not among them; one whose address never answered, or who wants no mail, is, without an address.
    /// </summary>
    public async Task<IReadOnlyList<ReportReader>> ReadersAsync(
        string item, IReadOnlyCollection<string> members, Guid[] groups, Guid author, CancellationToken cancellation)
    {
        await using NpgsqlCommand command = Command(
            $"""
            select p.id, lower(p.name), coalesce(nullif(btrim(p.display_name), ''), p.name),
                   case when lower(p.email) = lower(p.email_verified) and coalesce(s.mail, true) then p.email_verified end, {NotificationStore.MayOpen}
              from item i join principal p on p.tenant_id = i.tenant_id left join notification_setting s on s.principal_id = p.id
             where i.id = @item and p.kind = 'user' and p.disabled_at is null and not ('{NotificationKinds.Report}' = any(coalesce(s.quiet, array[]::text[])))
               and (lower(p.name) = any(@members) or exists (
                    select 1 from sharing_group_member m where m.principal_id = p.id and m.group_id = any(@groups)
                       and (exists (select 1 from sharing_group_member a where a.group_id = m.group_id and a.principal_id = @author)
                            or exists (select 1 from principal_role r where r.principal_id = @author and r.role_name = 'administrator'))))
             order by 3 limit 1000
            """, ("item", Guid.Parse(item)), ("members", (string[])[.. Lower(members)]), ("groups", groups), ("author", author));
        await using NpgsqlDataReader r = await command.ExecuteReaderAsync(cancellation).ConfigureAwait(false);
        List<ReportReader> readers = [];

        while (await r.ReadAsync(cancellation).ConfigureAwait(false))
        {
            readers.Add(new ReportReader(r.GetGuid(0), r.GetString(1), r.GetString(2), r.IsDBNull(3) ? null : r.GetString(3), r.GetBoolean(4)));
        }

        return readers;
    }

    /// <summary>What members are called, for the names a report is sent to.</summary>
    public async Task<IReadOnlyList<(string Login, string Name)>> NamesAsync(IReadOnlyCollection<string> members, CancellationToken cancellation)
    {
        await using NpgsqlCommand command = Command(
            "select name, coalesce(nullif(btrim(display_name), ''), name) from principal where kind = 'user' and lower(name) = any(@members)", ("members", (string[])[.. Lower(members)]));
        await using NpgsqlDataReader r = await command.ExecuteReaderAsync(cancellation).ConfigureAwait(false);
        List<(string, string)> names = [];

        while (await r.ReadAsync(cancellation).ConfigureAwait(false))
        {
            names.Add((r.GetString(0), r.GetString(1)));
        }

        return names;
    }

    private static IEnumerable<string> Lower(IReadOnlyCollection<string> names)
    {
        foreach (string name in names)
        {
            yield return name.ToLowerInvariant();
        }
    }
}
