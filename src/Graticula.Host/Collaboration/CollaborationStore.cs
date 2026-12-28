using System;
using System.Collections.Generic;
using System.Text.Json.Nodes;
using System.Threading;
using System.Threading.Tasks;
using Graticula.Platform.Postgres;
using Npgsql;
using NpgsqlTypes;

namespace Graticula.Host.Collaboration;

/// <summary>Collaborations in the platform store — ADR-372, migration 162. Row-level security keeps each organisation's own.</summary>
internal sealed class CollaborationStore(NpgsqlDataSource root)
{
    private const string CollabColumns =
        "id, name, description, hosting, state, host_portal, host_url, host_name, config::text, created_by, created_at, changed_at";

    private const string ParticipantColumns =
        "collaboration_id, portal, hosting, status, url, name, config::text, secret, key_version, seen_at, created_at, changed_at";

    private const string WorkspaceColumns = "id, collaboration_id, name, description, config::text, asked_at, created_at, changed_at";

    private const string LinkColumns = "workspace_id, portal, access, group_id, linked, config::text, acts_as, origin, ran_at";

    private const string InvitationColumns =
        "id, collaboration_id, guest_url, guest_portal, status, body::text, secret, key_version, created_at, changed_at, expires_at";

    private const string ItemColumns =
        "workspace_id, peer, local_item, peer_item, received, form, two_way, title, kind, source_portal, source_name, state::text, synced_at";

    private const string SyncColumns = "id, workspace_id, peer, kind, status, started_at, ended_at, detail::text";

    private static JsonObject Json(NpgsqlDataReader reader, int at) => JsonNode.Parse(reader.GetString(at)) as JsonObject ?? new JsonObject();

    private static DateTimeOffset? When(NpgsqlDataReader reader, int at) =>
        reader.IsDBNull(at) ? null : reader.GetFieldValue<DateTimeOffset>(at);

    private static string? Words(NpgsqlDataReader reader, int at) => reader.IsDBNull(at) ? null : reader.GetString(at);

    private NpgsqlCommand Command(string sql, params (string Name, object? Value)[] values)
    {
        NpgsqlCommand command = TenantDataSources.Route(root).CreateCommand(sql);

        foreach ((string name, object? value) in values)
        {
            NpgsqlParameter parameter = value switch
            {
                JsonObject json => new NpgsqlParameter(name, NpgsqlDbType.Jsonb) { Value = json.ToJsonString() },
                byte[] bytes => new NpgsqlParameter(name, NpgsqlDbType.Bytea) { Value = bytes },
                Guid id => new NpgsqlParameter(name, NpgsqlDbType.Uuid) { Value = id },
                bool flag => new NpgsqlParameter(name, NpgsqlDbType.Boolean) { Value = flag },
                int number => new NpgsqlParameter(name, NpgsqlDbType.Integer) { Value = number },
                DateTimeOffset at => new NpgsqlParameter(name, NpgsqlDbType.TimestampTz) { Value = at },
                string text => new NpgsqlParameter(name, NpgsqlDbType.Text) { Value = text },
                null => new NpgsqlParameter(name, DBNull.Value),
                _ => throw new ArgumentException($"No type for '{name}'."),
            };
            command.Parameters.Add(parameter);
        }

        return command;
    }

    private async Task<List<T>> ReadAsync<T>(
        string sql, Func<NpgsqlDataReader, T> read, CancellationToken cancellation, params (string Name, object? Value)[] values)
    {
        await using NpgsqlCommand command = Command(sql, values);
        await using NpgsqlDataReader reader = await command.ExecuteReaderAsync(cancellation).ConfigureAwait(false);
        List<T> rows = [];

        while (await reader.ReadAsync(cancellation).ConfigureAwait(false))
        {
            rows.Add(read(reader));
        }

        return rows;
    }

    private async Task<int> RunAsync(string sql, CancellationToken cancellation, params (string Name, object? Value)[] values)
    {
        await using NpgsqlCommand command = Command(sql, values);
        return await command.ExecuteNonQueryAsync(cancellation).ConfigureAwait(false);
    }

    // ---------------------------------------------------------------------------------------------- collaborations

    private static Collab ReadCollab(NpgsqlDataReader r) => new(
        r.GetGuid(0), r.GetString(1), r.GetString(2), r.GetBoolean(3), r.GetString(4), r.GetString(5), r.GetString(6), r.GetString(7),
        Json(r, 8), r.GetString(9), r.GetFieldValue<DateTimeOffset>(10), r.GetFieldValue<DateTimeOffset>(11));

    public Task<List<Collab>> CollaborationsAsync(CancellationToken cancellation) =>
        ReadAsync($"select {CollabColumns} from collaboration order by created_at, name", ReadCollab, cancellation);

    public async Task<Collab?> FindAsync(Guid id, CancellationToken cancellation) =>
        await ReadAsync($"select {CollabColumns} from collaboration where id = @id", ReadCollab, cancellation, ("id", id)).ConfigureAwait(false)
            is [{ } one, ..] ? one : null;

    public Task SaveAsync(Collab c, CancellationToken cancellation) => RunAsync(
        """
        insert into collaboration (id, name, description, hosting, state, host_portal, host_url, host_name, config, created_by)
        values (@id, @name, @description, @hosting, @state, @portal, @url, @host, @config, @by)
        on conflict (id) do update set name = excluded.name, description = excluded.description, state = excluded.state,
            host_url = excluded.host_url, host_name = excluded.host_name, config = excluded.config, changed_at = now()
        """, cancellation, ("id", c.Id), ("name", c.Name), ("description", c.Description), ("hosting", c.Hosting), ("state", c.State),
        ("portal", c.HostPortal), ("url", c.HostUrl), ("host", c.HostName), ("config", c.Config), ("by", c.CreatedBy));

    public Task DeleteAsync(Guid id, CancellationToken cancellation) =>
        RunAsync("delete from collaboration where id = @id", cancellation, ("id", id));

    // ------------------------------------------------------------------------------------------------ participants

    private static CollabParticipant ReadParticipant(NpgsqlDataReader r) => new(
        r.GetGuid(0), r.GetString(1), r.GetBoolean(2), r.GetString(3), r.GetString(4), r.GetString(5), Json(r, 6),
        r.IsDBNull(7) ? null : r.GetFieldValue<byte[]>(7), r.IsDBNull(8) ? null : r.GetInt32(8), When(r, 9),
        r.GetFieldValue<DateTimeOffset>(10), r.GetFieldValue<DateTimeOffset>(11));

    public Task<List<CollabParticipant>> ParticipantsAsync(Guid collaboration, CancellationToken cancellation) => ReadAsync(
        $"select {ParticipantColumns} from collaboration_participant where collaboration_id = @id order by hosting desc, created_at",
        ReadParticipant, cancellation, ("id", collaboration));

    public Task SaveAsync(CollabParticipant p, CancellationToken cancellation) => RunAsync(
        """
        insert into collaboration_participant (collaboration_id, portal, hosting, status, url, name, config, secret, key_version, seen_at)
        values (@id, @portal, @hosting, @status, @url, @name, @config, @secret::bytea, @version::integer, @seen::timestamptz)
        on conflict (collaboration_id, portal) do update set status = excluded.status, url = excluded.url, name = excluded.name,
            config = excluded.config, secret = coalesce(excluded.secret, collaboration_participant.secret),
            key_version = coalesce(excluded.key_version, collaboration_participant.key_version),
            seen_at = coalesce(excluded.seen_at, collaboration_participant.seen_at), changed_at = now()
        """, cancellation, ("id", p.Collaboration), ("portal", p.Portal), ("hosting", p.Hosting), ("status", p.Status), ("url", p.Url),
        ("name", p.Name), ("config", p.Config), ("secret", p.Secret), ("version", p.KeyVersion), ("seen", p.Seen));

    public Task SeenAsync(Guid collaboration, string portal, CancellationToken cancellation) => RunAsync(
        "update collaboration_participant set seen_at = now() where collaboration_id = @id and portal = @portal", cancellation,
        ("id", collaboration), ("portal", portal));

    public Task DeleteParticipantAsync(Guid collaboration, string portal, CancellationToken cancellation) => RunAsync(
        "delete from collaboration_participant where collaboration_id = @id and portal = @portal", cancellation,
        ("id", collaboration), ("portal", portal));

    // -------------------------------------------------------------------------------------------------- workspaces

    private static CollabWorkspace ReadWorkspace(NpgsqlDataReader r) => new(
        r.GetGuid(0), r.GetGuid(1), r.GetString(2), r.GetString(3), Json(r, 4), When(r, 5), r.GetFieldValue<DateTimeOffset>(6),
        r.GetFieldValue<DateTimeOffset>(7));

    public Task<List<CollabWorkspace>> WorkspacesAsync(Guid collaboration, CancellationToken cancellation) => ReadAsync(
        $"select {WorkspaceColumns} from collaboration_workspace where collaboration_id = @id order by created_at, name", ReadWorkspace,
        cancellation, ("id", collaboration));

    public Task SaveAsync(CollabWorkspace w, CancellationToken cancellation) => RunAsync(
        """
        insert into collaboration_workspace (id, collaboration_id, name, description, config, asked_at)
        values (@id, @collaboration, @name, @description, @config, @asked::timestamptz)
        on conflict (id) do update set name = excluded.name, description = excluded.description, config = excluded.config,
            asked_at = excluded.asked_at,
            changed_at = case when (collaboration_workspace.name, collaboration_workspace.description, collaboration_workspace.config)
                is distinct from (excluded.name, excluded.description, excluded.config) then now() else collaboration_workspace.changed_at end
        """, cancellation, ("id", w.Id), ("collaboration", w.Collaboration), ("name", w.Name), ("description", w.Description),
        ("config", w.Config), ("asked", w.Asked));

    public Task DeleteWorkspaceAsync(Guid id, CancellationToken cancellation) =>
        RunAsync("delete from collaboration_workspace where id = @id", cancellation, ("id", id));

    // ------------------------------------------------------------------------------------------------------- links

    private static CollabLink ReadLink(NpgsqlDataReader r) => new(
        r.GetGuid(0), r.GetString(1), r.GetString(2), r.IsDBNull(3) ? null : r.GetGuid(3), r.GetBoolean(4), Json(r, 5), Words(r, 6),
        Words(r, 7), When(r, 8));

    public Task<List<CollabLink>> LinksAsync(Guid workspace, CancellationToken cancellation) => ReadAsync(
        $"select {LinkColumns} from collaboration_link where workspace_id = @id order by portal", ReadLink, cancellation, ("id", workspace));

    /// <summary>The workspace a group is linked to, or null.</summary>
    public async Task<Guid?> WorkspaceOfGroupAsync(Guid group, CancellationToken cancellation) =>
        await ReadAsync("select workspace_id from collaboration_link where group_id = @group", r => r.GetGuid(0), cancellation, ("group", group))
            .ConfigureAwait(false) is [{ } id, ..] ? id : null;

    public Task SaveAsync(CollabLink l, CancellationToken cancellation) => RunAsync(
        """
        insert into collaboration_link (workspace_id, portal, access, group_id, linked, config, acts_as, origin, ran_at)
        values (@workspace, @portal, @access, @group::uuid, @linked, @config, @as::text, @origin::text, @ran::timestamptz)
        on conflict (workspace_id, portal) do update set access = excluded.access, group_id = excluded.group_id,
            linked = excluded.linked, config = excluded.config, acts_as = excluded.acts_as, origin = excluded.origin,
            ran_at = coalesce(excluded.ran_at, collaboration_link.ran_at)
        """, cancellation, ("workspace", l.Workspace), ("portal", l.Portal), ("access", l.Access), ("group", l.Group), ("linked", l.Linked),
        ("config", l.Config), ("as", l.ActsAs), ("origin", l.Origin), ("ran", l.Ran));

    public Task RanAsync(Guid workspace, string portal, DateTimeOffset at, CancellationToken cancellation) => RunAsync(
        "update collaboration_link set ran_at = @at where workspace_id = @id and portal = @portal", cancellation,
        ("id", workspace), ("portal", portal), ("at", at));

    public Task DeleteLinksAsync(Guid collaboration, string portal, CancellationToken cancellation) => RunAsync(
        """
        delete from collaboration_link where portal = @portal
           and workspace_id in (select id from collaboration_workspace where collaboration_id = @id)
        """, cancellation, ("id", collaboration), ("portal", portal));

    // ------------------------------------------------------------------------------------------------- invitations

    private static CollabInvitation ReadInvitation(NpgsqlDataReader r) => new(
        r.GetGuid(0), r.GetGuid(1), r.GetString(2), Words(r, 3), r.GetString(4), Json(r, 5), r.GetFieldValue<byte[]>(6), r.GetInt32(7),
        r.GetFieldValue<DateTimeOffset>(8), r.GetFieldValue<DateTimeOffset>(9), r.GetFieldValue<DateTimeOffset>(10));

    public Task<List<CollabInvitation>> InvitationsAsync(Guid? collaboration, CancellationToken cancellation) => ReadAsync(
        $"select {InvitationColumns} from collaboration_invitation where @id::uuid is null or collaboration_id = @id order by created_at",
        ReadInvitation, cancellation, ("id", collaboration is { } one ? one : null));

    public Task SaveAsync(CollabInvitation i, CancellationToken cancellation) => RunAsync(
        """
        insert into collaboration_invitation (id, collaboration_id, guest_url, guest_portal, status, body, secret, key_version, expires_at)
        values (@id, @collaboration, @url, @portal::text, @status, @body, @secret, @version, @expires)
        on conflict (id) do update set guest_portal = excluded.guest_portal, status = excluded.status, body = excluded.body,
            secret = excluded.secret, key_version = excluded.key_version, expires_at = excluded.expires_at, changed_at = now()
        """, cancellation, ("id", i.Id), ("collaboration", i.Collaboration), ("url", i.GuestUrl), ("portal", i.GuestPortal),
        ("status", i.Status), ("body", i.Body), ("secret", i.Secret), ("version", i.KeyVersion), ("expires", i.Expires));

    public Task DeleteInvitationAsync(Guid id, CancellationToken cancellation) =>
        RunAsync("delete from collaboration_invitation where id = @id", cancellation, ("id", id));

    // ------------------------------------------------------------------------------------------------------- items

    private static CollabItem ReadItem(NpgsqlDataReader r) => new(
        r.GetGuid(0), r.GetString(1), r.GetGuid(2), r.GetString(3), r.GetBoolean(4), r.GetString(5), r.GetBoolean(6), r.GetString(7),
        r.GetString(8), r.GetString(9), r.GetString(10), Json(r, 11), r.GetFieldValue<DateTimeOffset>(12));

    public Task<List<CollabItem>> ItemsAsync(Guid workspace, CancellationToken cancellation) => ReadAsync(
        $"select {ItemColumns} from collaboration_item where workspace_id = @id order by title", ReadItem, cancellation, ("id", workspace));

    /// <summary>Every item that came from another deployment, for the badge Studio shows on it.</summary>
    public Task<List<(Guid Item, string Collaboration, string Source, string Form)>> ReceivedAsync(CancellationToken cancellation) => ReadAsync(
        """
        select i.local_item, c.name, i.source_name, i.form from collaboration_item i
          join collaboration_workspace w on w.id = i.workspace_id join collaboration c on c.id = w.collaboration_id
         where i.received
        """, r => (r.GetGuid(0), r.GetString(1), r.GetString(2), r.GetString(3)), cancellation);

    public Task SaveAsync(CollabItem i, CancellationToken cancellation) => RunAsync(
        """
        insert into collaboration_item
            (workspace_id, peer, local_item, peer_item, received, form, two_way, title, kind, source_portal, source_name, state, synced_at)
        values (@workspace, @peer, @local, @peerItem, @received, @form, @twoWay, @title, @kind, @sourcePortal, @sourceName, @state, @synced)
        on conflict (workspace_id, peer, local_item) do update set peer_item = excluded.peer_item, received = excluded.received,
            form = excluded.form, two_way = excluded.two_way, title = excluded.title, kind = excluded.kind,
            source_portal = excluded.source_portal, source_name = excluded.source_name, state = excluded.state,
            synced_at = excluded.synced_at
        """, cancellation, ("workspace", i.Workspace), ("peer", i.Peer), ("local", i.Local), ("peerItem", i.PeerItem),
        ("received", i.Received), ("form", i.Form), ("twoWay", i.TwoWay), ("title", i.Title), ("kind", i.Kind),
        ("sourcePortal", i.SourcePortal), ("sourceName", i.SourceName), ("state", i.State), ("synced", i.Synced));

    public Task DeleteItemAsync(Guid workspace, string peer, Guid local, CancellationToken cancellation) => RunAsync(
        "delete from collaboration_item where workspace_id = @id and peer = @peer and local_item = @local", cancellation,
        ("id", workspace), ("peer", peer), ("local", local));

    // ------------------------------------------------------------------------------------------------------- syncs

    private static CollabSync ReadSync(NpgsqlDataReader r) => new(
        r.GetGuid(0), r.GetGuid(1), r.GetString(2), r.GetString(3), r.GetString(4), r.GetFieldValue<DateTimeOffset>(5), When(r, 6), Json(r, 7));

    public Task<List<CollabSync>> SyncsAsync(Guid workspace, int most, CancellationToken cancellation) => ReadAsync(
        $"select {SyncColumns} from collaboration_sync where workspace_id = @id order by started_at desc limit @most", ReadSync, cancellation,
        ("id", workspace), ("most", most));

    /// <summary>Records a run, and keeps a workspace's last two hundred.</summary>
    public async Task SaveAsync(CollabSync s, CancellationToken cancellation)
    {
        await RunAsync(
            """
            insert into collaboration_sync (id, workspace_id, peer, kind, status, started_at, ended_at, detail)
            values (@id, @workspace, @peer, @kind, @status, @started, @ended::timestamptz, @detail)
            on conflict (id) do update set status = excluded.status, ended_at = excluded.ended_at, detail = excluded.detail
            """, cancellation, ("id", s.Id), ("workspace", s.Workspace), ("peer", s.Peer), ("kind", s.Kind), ("status", s.Status),
            ("started", s.Started), ("ended", s.Ended), ("detail", s.Detail)).ConfigureAwait(false);

        if (s.Ended is not null)
        {
            await RunAsync(
                """
                delete from collaboration_sync where workspace_id = @id and id not in
                    (select id from collaboration_sync where workspace_id = @id order by started_at desc limit 200)
                """, cancellation, ("id", s.Workspace)).ConfigureAwait(false);
        }
    }

    // -------------------------------------------------------------------------------------------------- references

    public Task SaveReferenceAsync(byte[] hash, Guid workspace, string peer, string service, CancellationToken cancellation) => RunAsync(
        """
        insert into collaboration_reference (key_hash, workspace_id, peer, service) values (@hash, @workspace, @peer, @service)
        on conflict (key_hash) do update set service = excluded.service
        """, cancellation, ("hash", hash), ("workspace", workspace), ("peer", peer), ("service", service));

    /// <summary>Ends the addresses a workspace gave one participant, or every one, or one of them.</summary>
    public Task DeleteReferencesAsync(Guid workspace, string? peer, byte[]? hash, CancellationToken cancellation) => RunAsync(
        """
        delete from collaboration_reference where workspace_id = @id and (@peer::text is null or peer = @peer::text)
           and (@hash::bytea is null or key_hash = @hash::bytea)
        """, cancellation, ("id", workspace), ("peer", peer), ("hash", hash));

    /// <summary>The service an address stands for and the workspace that gave it, or null.</summary>
    public async Task<(Guid Workspace, string Service)?> ReferenceAsync(byte[] hash, CancellationToken cancellation) =>
        await ReadAsync("select workspace_id, service from collaboration_reference where key_hash = @hash",
            r => ((Guid, string)?)(r.GetGuid(0), r.GetString(1)), cancellation, ("hash", hash)).ConfigureAwait(false) is [{ } one, ..] ? one : null;

    /// <summary>Forgets what ended more than a month ago, told to the other side or not.</summary>
    public async Task ForgetEndedAsync(CancellationToken cancellation)
    {
        await RunAsync("delete from collaboration where state = 'ended' and changed_at < now() - interval '30 days'", cancellation)
            .ConfigureAwait(false);
        await RunAsync("delete from collaboration_participant where status = 'removed' and changed_at < now() - interval '30 days'", cancellation)
            .ConfigureAwait(false);
    }

    /// <summary>Every collaboration's organisation with work a schedule may start — the background pass, across organisations.</summary>
    public Task<List<(Guid Tenant, Guid Collaboration)>> GuestingAsync(CancellationToken cancellation) => ReadAsync(
        "select tenant_id, id from collaboration where not hosting and not (config ? 'closed') order by created_at",
        r => (r.GetGuid(0), r.GetGuid(1)), cancellation);
}
