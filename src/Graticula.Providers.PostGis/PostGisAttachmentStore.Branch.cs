using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Graticula.Catalog;
using Graticula.Features;
using Npgsql;

namespace Graticula.Providers.PostGis;

/// <summary>A layer's attachments as a version has them — ADR-369 §5.7.</summary>
/// <remarks>
/// <b>The default version's, with the version's own changes over them</b>, as its features are kept. An attachment the
/// version added, replaced or removed has a row in <c>{table}__batt</c> under the id the default would give it, drawn from
/// the default's own sequence, so it keeps its id when the version is posted. Everything else is read from the default.
/// </remarks>
public sealed partial class PostGisAttachmentStore
{
    /// <summary>What the versions' changed attachments are kept in, after the layer's table name.</summary>
    public const string BranchSuffix = "__batt";

    private const string Told = "att_name, content_type, declared_type, data_size, uploaded_at, globalid, keywords";

    /// <summary>These attachments as a version has them.</summary>
    /// <param name="version">The version.</param>
    /// <returns>A store that reads and writes the version.</returns>
    public IAttachmentStore InVersion(Guid version) => new Branch(this, version);

    private static string Beside(LayerDefinition t, string suffix) =>
        $"{LayerDefinition.Quote(t.SchemaName)}.{LayerDefinition.Quote(t.TableName + suffix)}";

    private static async Task<object?> AskAsync(
        NpgsqlConnection connection, NpgsqlTransaction? transaction, string sql, CancellationToken cancellation, params (string Name, object Value)[] values)
    {
        await using NpgsqlCommand command = new(sql, connection, transaction);

        foreach ((string name, object value) in values)
        {
            command.Parameters.AddWithValue(name, value);
        }

        return await command.ExecuteScalarAsync(cancellation).ConfigureAwait(false);
    }

    private static async Task<bool> BranchesKeptAsync(
        NpgsqlConnection connection, NpgsqlTransaction? transaction, LayerDefinition t, CancellationToken cancellation) =>
        await AskAsync(connection, transaction, "select to_regclass(@t) is not null", cancellation, ("t", Beside(t, BranchSuffix)))
            .ConfigureAwait(false) is true;

    /// <summary>Takes out what a version's edits replaced, once there is nothing left to undo them to.</summary>
    internal static async Task ForgetReplacedAsync(
        NpgsqlConnection connection, NpgsqlTransaction transaction, LayerDefinition t, Guid version, CancellationToken cancellation)
    {
        if (await BranchesKeptAsync(connection, transaction, t, cancellation).ConfigureAwait(false))
        {
            await AskAsync(connection, transaction,
                $"delete from {Beside(t, BranchSuffix)} b where b.version = @v and (not b.live or (b.gone and not exists "
                + $"(select 1 from {Beside(t, Suffix)} a where a.attachmentid = b.attachmentid)))", cancellation, ("v", version))
                .ConfigureAwait(false);
        }
    }

    /// <summary>Undoes a session's attachment edits after a moment, never past the session's start.</summary>
    internal static async Task UndoAsync(
        NpgsqlConnection connection, NpgsqlTransaction transaction, LayerDefinition t, Guid version, DateTimeOffset? after, CancellationToken cancellation)
    {
        if (!await BranchesKeptAsync(connection, transaction, t, cancellation).ConfigureAwait(false))
        {
            return;
        }

        string rows = Beside(t, BranchSuffix);
        await AskAsync(connection, transaction,
            $"delete from {rows} b using {Beside(t, PostGisBranchVersions.Suffix)} h where h.version = @v and h.kind = 'head' "
            + "and h.session_at is not null and b.version = h.version and b.at > greatest(@after, h.session_at)",
            cancellation, ("v", version), ("after", (after ?? DateTimeOffset.UnixEpoch).ToUniversalTime())).ConfigureAwait(false);
        await AskAsync(connection, transaction,
            $"update {rows} b set live = true where b.version = @v and not b.live and not exists "
            + $"(select 1 from {rows} n where n.version = b.version and n.attachmentid = b.attachmentid and n.id > b.id)",
            cancellation, ("v", version)).ConfigureAwait(false);
    }

    /// <summary>Writes a version's attachments to the default version and takes them out of the version.</summary>
    /// <remarks>Called once the version's features are the default's, so an attachment of a feature it added has one to belong to.</remarks>
    internal static async Task PostAsync(
        NpgsqlConnection connection, NpgsqlTransaction transaction, LayerDefinition t, Guid version, long[]? only, CancellationToken cancellation)
    {
        if (!await BranchesKeptAsync(connection, transaction, t, cancellation).ConfigureAwait(false))
        {
            return;
        }

        string rows = Beside(t, BranchSuffix);
        string table = Beside(t, Suffix);
        string bytes = Beside(t, Suffix + ChunkSuffix);
        const string Chosen = "b.version = @v and b.live and (@every or b.rel_objectid = any(@only))";
        (string, object)[] values = [("v", version), ("every", only is null), ("only", only ?? [])];
        string feature = $"exists (select 1 from {t.QuotedTable} f where f.{LayerDefinition.Quote(t.IntegerIdentityColumn!)} = b.rel_objectid)";

        foreach (string statement in (string[])
                 [
                     $"delete from {table} a using {rows} b where a.attachmentid = b.attachmentid and b.gone and {Chosen}",
                     $"delete from {bytes} c using {rows} b where c.attachmentid = b.attachmentid and not b.gone and {Chosen}",
                     $"update {table} a set att_name = b.att_name, content_type = b.content_type, declared_type = b.declared_type, "
                     + "data_size = b.data_size, uploaded_at = b.uploaded_at, keywords = b.keywords "
                     + $"from {rows} b where a.attachmentid = b.attachmentid and not b.gone and {Chosen}",

                     // One the default removed meanwhile is written back, as a feature it removed is.
                     $"insert into {table} (attachmentid, rel_objectid, {Told}) overriding system value select b.attachmentid, b.rel_objectid, "
                     + $"{Told} from {rows} b where not b.gone and {Chosen} and {feature} "
                     + $"and not exists (select 1 from {table} a where a.attachmentid = b.attachmentid)",
                     $"insert into {bytes} (attachmentid, seq, data) select b.attachmentid, c.seq, c.data "
                     + $"from {rows} b join {Beside(t, BranchSuffix + ChunkSuffix)} c on c.attachmentid = b.id where not b.gone and {Chosen} and {feature}",
                     $"delete from {rows} b where {Chosen}",
                 ])
        {
            await AskAsync(connection, transaction, statement, cancellation, values).ConfigureAwait(false);
        }
    }

    /// <summary>The features whose attachments a version changed.</summary>
    internal static async Task<IReadOnlyList<long>> ChangedInAsync(
        NpgsqlConnection connection, LayerDefinition t, Guid version, DateTimeOffset? until, CancellationToken cancellation) =>
        await BranchesKeptAsync(connection, null, t, cancellation).ConfigureAwait(false)
            ? (long[])(await AskAsync(connection, null,
                $"select coalesce(array_agg(distinct b.rel_objectid), '{{}}') from {Beside(t, BranchSuffix)} b "
                + "where b.version = @v and b.live and (not @some or b.at <= @u)",
                cancellation, ("v", version), ("some", until is not null), ("u", (until ?? DateTimeOffset.UnixEpoch).ToUniversalTime()))
                .ConfigureAwait(false))!
            : [];

    /// <summary>Removes a version's changed attachments.</summary>
    internal static async Task DeleteVersionAsync(
        NpgsqlConnection connection, NpgsqlTransaction transaction, LayerDefinition t, Guid version, CancellationToken cancellation)
    {
        if (await BranchesKeptAsync(connection, transaction, t, cancellation).ConfigureAwait(false))
        {
            await AskAsync(connection, transaction, $"delete from {Beside(t, BranchSuffix)} where version = @v", cancellation, ("v", version))
                .ConfigureAwait(false);
        }
    }

    /// <summary>What drops every version's changed attachments of a table.</summary>
    internal static string DropBranchesSql(LayerDefinition t) =>
        $"drop table if exists {Beside(t, BranchSuffix + ChunkSuffix)}; drop table if exists {Beside(t, BranchSuffix)}";

    private sealed class Branch(PostGisAttachmentStore store, Guid version) : IAttachmentStore
    {
        private readonly LayerDefinition _t = store._layer;

        private string Rows => Beside(_t, BranchSuffix);

        private string Chunks => Beside(_t, BranchSuffix + ChunkSuffix);

        private Task<NpgsqlConnection> OpenAsync(CancellationToken cancellation) =>
            store._dataSource.OpenReaderConnectionAsync(cancellation).AsTask();

        private async Task EnsureAsync(CancellationToken cancellation)
        {
            // The default's own come first: a new attachment takes its id from their sequence.
            await store.EnsureTableAsync(cancellation).ConfigureAwait(false);
            await using NpgsqlConnection connection = await OpenAsync(cancellation).ConfigureAwait(false);

            if (await BranchesKeptAsync(connection, null, _t, cancellation).ConfigureAwait(false))
            {
                return;
            }

            await using NpgsqlTransaction transaction = await connection.BeginTransactionAsync(cancellation).ConfigureAwait(false);

            // One request makes them; the others wait and find them made.
            await AskAsync(connection, transaction, "select pg_advisory_xact_lock(hashtextextended(@t, 369))", cancellation, ("t", Rows))
                .ConfigureAwait(false);
            string name = _t.TableName + BranchSuffix;
            await AskAsync(connection, transaction,
                $"""
                 create table if not exists {Rows} (
                   id            integer generated always as identity primary key,
                   version       uuid        not null,
                   attachmentid  integer     not null,
                   rel_objectid  bigint      not null,
                   att_name      text        not null,
                   content_type  text        not null,
                   declared_type text,
                   data_size     bigint      not null,
                   uploaded_at   timestamptz not null default now(),
                   globalid      uuid,
                   keywords      text        not null default '',
                   gone          boolean     not null default false,
                   live          boolean     not null default true,
                   at            timestamptz not null default clock_timestamp()
                 );
                 create table if not exists {Chunks} (
                   attachmentid integer not null references {Rows} (id) on delete cascade,
                   seq          integer not null,
                   data         bytea   not null,
                   primary key (attachmentid, seq)
                 );
                 create unique index if not exists {LayerDefinition.Quote(name + "_live")} on {Rows} (version, attachmentid) where live;
                 create index if not exists {LayerDefinition.Quote(name + "_rel")} on {Rows} (version, rel_objectid);
                 """, cancellation).ConfigureAwait(false);
            await transaction.CommitAsync(cancellation).ConfigureAwait(false);
        }

        /// <summary>The version's own live rows, by feature or by attachment; those it removed are marked.</summary>
        private async Task<List<(int Key, bool Gone, AttachmentInfo Info)>> OwnAsync(
            NpgsqlConnection connection, NpgsqlTransaction? transaction, string by, long value, CancellationToken cancellation)
        {
            List<(int, bool, AttachmentInfo)> own = [];

            if (!await BranchesKeptAsync(connection, transaction, _t, cancellation).ConfigureAwait(false))
            {
                return own;
            }

            await using NpgsqlCommand command = new(
                $"select attachmentid, rel_objectid, {Told}, id, gone from {Rows} where version = @v and live and {by} = @x", connection, transaction);
            command.Parameters.AddWithValue("v", version);
            command.Parameters.AddWithValue("x", value);
            await using NpgsqlDataReader reader = await command.ExecuteReaderAsync(cancellation).ConfigureAwait(false);

            while (await reader.ReadAsync(cancellation).ConfigureAwait(false))
            {
                own.Add((reader.GetInt32(9), reader.GetBoolean(10), InfoOf(reader)));
            }

            return own;
        }

        private async Task<bool> HasFeatureAsync(
            NpgsqlConnection connection, NpgsqlTransaction? transaction, long feature, CancellationToken cancellation) =>
            await AskAsync(connection, transaction,
                $"select exists (select 1 from {PostGisBranchVersions.In(_t, version).QuotedTable} "
                + $"where {LayerDefinition.Quote(_t.IntegerIdentityColumn!)} = @f)", cancellation, ("f", feature)).ConfigureAwait(false) is true;

        public async Task<IReadOnlyList<AttachmentInfo>> ListAsync(long featureId, CancellationToken cancellationToken)
        {
            IReadOnlyList<AttachmentInfo> before = await store.ListAsync(featureId, cancellationToken).ConfigureAwait(false);
            await using NpgsqlConnection connection = await OpenAsync(cancellationToken).ConfigureAwait(false);
            List<(int Key, bool Gone, AttachmentInfo Info)> own =
                await OwnAsync(connection, null, "rel_objectid", featureId, cancellationToken).ConfigureAwait(false);
            HashSet<int> changed = [.. own.Select(o => o.Info.Id)];
            List<AttachmentInfo> all =
            [
                .. before.Where(a => !changed.Contains(a.Id)).Concat(own.Where(o => !o.Gone).Select(o => o.Info)).OrderBy(a => a.Id),
            ];

            // A feature the version deleted has none in it, though the default still has the feature and its own.
            return all.Count > 0 && await HasFeatureAsync(connection, null, featureId, cancellationToken).ConfigureAwait(false) ? all : [];
        }

        /// <summary>An attachment as the version has it, and the version's own row for it when it changed it.</summary>
        private async Task<(int? Key, AttachmentInfo Info)?> SeeAsync(
            NpgsqlConnection connection, NpgsqlTransaction? transaction, int attachmentId, CancellationToken cancellation)
        {
            List<(int Key, bool Gone, AttachmentInfo Info)> own =
                await OwnAsync(connection, transaction, "attachmentid", attachmentId, cancellation).ConfigureAwait(false);
            (int? Key, AttachmentInfo Info) found;

            if (own.Count > 0)
            {
                if (own[0].Gone)
                {
                    return null;
                }

                found = (own[0].Key, own[0].Info);
            }
            else if (await store.FindAsync(connection, attachmentId, cancellation).ConfigureAwait(false) is { } unchanged)
            {
                found = (null, unchanged);
            }
            else
            {
                return null;
            }

            return await HasFeatureAsync(connection, transaction, found.Info.FeatureId, cancellation).ConfigureAwait(false) ? found : null;
        }

        public async Task<OpenAttachment?> OpenAsync(int attachmentId, CancellationToken cancellationToken)
        {
            NpgsqlConnection connection = await OpenAsync(cancellationToken).ConfigureAwait(false);

            try
            {
                if (await SeeAsync(connection, null, attachmentId, cancellationToken).ConfigureAwait(false) is not { } seen)
                {
                    await connection.DisposeAsync().ConfigureAwait(false);
                    return null;
                }

                return new OpenAttachment(
                    seen.Info,
                    new ChunkStream(
                        connection, seen.Key is null ? store.QualifiedChunks : Chunks, seen.Key ?? attachmentId, seen.Info.Size),
                    connection.DisposeAsync);
            }
            catch
            {
                await connection.DisposeAsync().ConfigureAwait(false);
                throw;
            }
        }

        /// <summary>Keeps the version as it is until the write is done, and says whether a session is open in it.</summary>
        /// <remarks>Taken after the bytes have arrived: held over an upload, a slow client would hold off a reconcile.</remarks>
        private async Task<bool> LockAsync(NpgsqlConnection connection, NpgsqlTransaction transaction, CancellationToken cancellation) =>
            await AskAsync(connection, transaction,
                $"select session_at is not null from {Beside(_t, PostGisBranchVersions.Suffix)} where version = @v and kind = 'head' for share",
                cancellation, ("v", version)).ConfigureAwait(false) is bool open
                ? open
                : throw new BranchVersionException("The version was deleted while this was being written. Nothing was stored.");

        /// <summary>Puts a row in the place of the one that is there now, which an open session keeps to undo to.</summary>
        private async Task ReplaceAsync(
            NpgsqlConnection connection, NpgsqlTransaction transaction, int? was, int now, bool session, CancellationToken cancellation)
        {
            if (was is { } old)
            {
                await AskAsync(connection, transaction,
                    session ? $"update {Rows} set live = false where id = @i" : $"delete from {Rows} where id = @i", cancellation, ("i", old))
                    .ConfigureAwait(false);
            }

            await AskAsync(connection, transaction,
                $"update {Rows} set live = true, at = clock_timestamp() where id = @i", cancellation, ("i", now)).ConfigureAwait(false);
        }

        private async Task CheckQuotaAsync(NpgsqlConnection connection, NpgsqlTransaction transaction, CancellationToken cancellation)
        {
            long used = await store.SumAsync(connection, transaction, cancellation).ConfigureAwait(false);

            if (used > store._quota)
            {
                await transaction.RollbackAsync(cancellation).ConfigureAwait(false);
                throw new AttachmentQuotaExceededException(string.Create(CultureInfo.CurrentCulture,
                    $"This layer's attachments, its versions' included, would reach {used:N0} bytes against a quota of "
                    + $"{store._quota:N0}. Nothing was stored. Delete some attachments or raise the quota."));
            }
        }

        /// <summary>Writes a new row and its bytes, not yet seen by anybody.</summary>
        private async Task<int> WriteAsync(
            NpgsqlConnection connection, NpgsqlTransaction transaction, int attachmentId, long featureId, string name, string contentType,
            string? declared, Guid? globalId, string keywords, Stream content, CancellationToken cancellation)
        {
            int key = (int)(await AskAsync(connection, transaction,
                $"insert into {Rows} (version, attachmentid, rel_objectid, att_name, content_type, declared_type, data_size, globalid, keywords, live) "
                + "values (@v, @a, @f, @n, @t, nullif(@d, ''), 0, nullif(@g, '')::uuid, @k, false) returning id", cancellation,
                ("v", version), ("a", attachmentId), ("f", featureId), ("n", name), ("t", contentType), ("d", declared ?? string.Empty),
                ("g", globalId?.ToString("D") ?? string.Empty), ("k", keywords)).ConfigureAwait(false))!;
            long total = await WriteChunksAsync(connection, Chunks, key, content, cancellation).ConfigureAwait(false);
            await AskAsync(connection, transaction, $"update {Rows} set data_size = @s where id = @i", cancellation, ("s", total), ("i", key))
                .ConfigureAwait(false);
            return key;
        }

        public async Task<int> AddAsync(
            long featureId, string name, string contentType, string? declaredContentType, Stream content, CancellationToken cancellationToken,
            string? keywords = null)
        {
            ArgumentNullException.ThrowIfNull(content);
            await EnsureAsync(cancellationToken).ConfigureAwait(false);
            await using NpgsqlConnection connection = await OpenAsync(cancellationToken).ConfigureAwait(false);
            await using NpgsqlTransaction transaction = await connection.BeginTransactionAsync(cancellationToken).ConfigureAwait(false);

            async Task CheckFeatureAsync()
            {
                if (!await HasFeatureAsync(connection, transaction, featureId, cancellationToken).ConfigureAwait(false))
                {
                    throw new AttachmentFeatureMissingException(
                        $"There is no feature {featureId} in this version of the layer, so nothing was attached.");
                }
            }

            await CheckFeatureAsync().ConfigureAwait(false);
            int id = Convert.ToInt32(
                await AskAsync(connection, transaction, "select nextval(pg_get_serial_sequence(@t, 'attachmentid'))",
                    cancellationToken, ("t", store.Qualified)).ConfigureAwait(false), CultureInfo.InvariantCulture);
            int key = await WriteAsync(
                connection, transaction, id, featureId, name, contentType, declaredContentType, null, keywords ?? string.Empty, content,
                cancellationToken).ConfigureAwait(false);
            bool session = await LockAsync(connection, transaction, cancellationToken).ConfigureAwait(false);

            // Asked again: the bytes may have taken minutes, and the feature may have gone in them.
            await CheckFeatureAsync().ConfigureAwait(false);
            await ReplaceAsync(connection, transaction, null, key, session, cancellationToken).ConfigureAwait(false);
            await CheckQuotaAsync(connection, transaction, cancellationToken).ConfigureAwait(false);
            await transaction.CommitAsync(cancellationToken).ConfigureAwait(false);
            return id;
        }

        public async Task<bool> UpdateAsync(
            long featureId, int attachmentId, string name, string contentType, string? declaredContentType, Stream content,
            CancellationToken cancellationToken, string? keywords = null)
        {
            ArgumentNullException.ThrowIfNull(content);
            await EnsureAsync(cancellationToken).ConfigureAwait(false);
            await using NpgsqlConnection connection = await OpenAsync(cancellationToken).ConfigureAwait(false);
            await using NpgsqlTransaction transaction = await connection.BeginTransactionAsync(cancellationToken).ConfigureAwait(false);

            // The feature is part of the key, as it is in the default: an attachment id is a guessable integer.
            if (await SeeAsync(connection, transaction, attachmentId, cancellationToken).ConfigureAwait(false) is not { } seen
                || seen.Info.FeatureId != featureId)
            {
                return false;
            }

            int key = await WriteAsync(
                connection, transaction, attachmentId, featureId, name, contentType, declaredContentType, seen.Info.GlobalId,
                keywords ?? seen.Info.Keywords, content, cancellationToken).ConfigureAwait(false);
            bool session = await LockAsync(connection, transaction, cancellationToken).ConfigureAwait(false);

            if (await SeeAsync(connection, transaction, attachmentId, cancellationToken).ConfigureAwait(false) is not { } now)
            {
                return false;
            }

            await ReplaceAsync(connection, transaction, now.Key, key, session, cancellationToken).ConfigureAwait(false);
            await CheckQuotaAsync(connection, transaction, cancellationToken).ConfigureAwait(false);
            await transaction.CommitAsync(cancellationToken).ConfigureAwait(false);
            return true;
        }

        public async Task<bool> SetKeywordsAsync(long featureId, int attachmentId, string keywords, CancellationToken cancellationToken)
        {
            ArgumentNullException.ThrowIfNull(keywords);
            await EnsureAsync(cancellationToken).ConfigureAwait(false);
            await using NpgsqlConnection connection = await OpenAsync(cancellationToken).ConfigureAwait(false);
            await using NpgsqlTransaction transaction = await connection.BeginTransactionAsync(cancellationToken).ConfigureAwait(false);
            bool session = await LockAsync(connection, transaction, cancellationToken).ConfigureAwait(false);

            if (await SeeAsync(connection, transaction, attachmentId, cancellationToken).ConfigureAwait(false) is not { } seen
                || seen.Info.FeatureId != featureId)
            {
                return false;
            }

            if (seen.Key is { } own && !session)
            {
                await AskAsync(connection, transaction, $"update {Rows} set keywords = @k, at = clock_timestamp() where id = @i",
                    cancellationToken, ("k", keywords), ("i", own)).ConfigureAwait(false);
            }
            else
            {
                (string from, string bytes, string by, int which) = seen.Key is { } mine
                    ? (Rows, Chunks, "id", mine)
                    : (store.Qualified, store.QualifiedChunks, "attachmentid", attachmentId);
                int key = (int)(await AskAsync(connection, transaction,
                    $"insert into {Rows} (version, attachmentid, rel_objectid, {Told}, live) select @v, attachmentid, rel_objectid, "
                    + $"att_name, content_type, declared_type, data_size, uploaded_at, globalid, @k, false from {from} where {by} = @w returning id",
                    cancellationToken, ("v", version), ("k", keywords), ("w", which)).ConfigureAwait(false))!;
                await AskAsync(connection, transaction,
                    $"insert into {Chunks} (attachmentid, seq, data) select @i, seq, data from {bytes} where attachmentid = @w",
                    cancellationToken, ("i", key), ("w", which)).ConfigureAwait(false);
                await ReplaceAsync(connection, transaction, seen.Key, key, session, cancellationToken).ConfigureAwait(false);
                await CheckQuotaAsync(connection, transaction, cancellationToken).ConfigureAwait(false);
            }

            await transaction.CommitAsync(cancellationToken).ConfigureAwait(false);
            return true;
        }

        public async Task<IReadOnlyList<int>> DeleteAsync(IReadOnlyList<int> attachmentIds, CancellationToken cancellationToken)
        {
            ArgumentNullException.ThrowIfNull(attachmentIds);

            if (attachmentIds.Count == 0)
            {
                return [];
            }

            await EnsureAsync(cancellationToken).ConfigureAwait(false);
            await using NpgsqlConnection connection = await OpenAsync(cancellationToken).ConfigureAwait(false);
            await using NpgsqlTransaction transaction = await connection.BeginTransactionAsync(cancellationToken).ConfigureAwait(false);
            bool session = await LockAsync(connection, transaction, cancellationToken).ConfigureAwait(false);
            List<int> removed = [];

            foreach (int id in attachmentIds.Distinct())
            {
                if (await SeeAsync(connection, transaction, id, cancellationToken).ConfigureAwait(false) is not { } seen)
                {
                    continue;
                }

                bool inDefault = await store.FindAsync(connection, id, cancellationToken).ConfigureAwait(false) is not null;

                if (!inDefault && !session)
                {
                    // Only the version had it, and there is no session to give it back in: nothing need say it is gone.
                    await AskAsync(connection, transaction, $"delete from {Rows} where id = @i", cancellationToken, ("i", seen.Key!.Value))
                        .ConfigureAwait(false);
                }
                else
                {
                    int key = (int)(await AskAsync(connection, transaction,
                        $"insert into {Rows} (version, attachmentid, rel_objectid, att_name, content_type, data_size, gone, live) "
                        + "values (@v, @a, @f, @n, @t, 0, true, false) returning id", cancellationToken,
                        ("v", version), ("a", id), ("f", seen.Info.FeatureId), ("n", seen.Info.Name), ("t", seen.Info.ContentType))
                        .ConfigureAwait(false))!;
                    await ReplaceAsync(connection, transaction, seen.Key, key, session, cancellationToken).ConfigureAwait(false);
                }

                removed.Add(id);
            }

            await transaction.CommitAsync(cancellationToken).ConfigureAwait(false);
            return removed;
        }

        public Task<AttachmentUsage> UsageAsync(CancellationToken cancellationToken) => store.UsageAsync(cancellationToken);
    }
}
