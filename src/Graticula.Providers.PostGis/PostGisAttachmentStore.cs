using System;
using System.Collections.Generic;
using System.Data;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Graticula.Catalog;
using Graticula.Features;
using Npgsql;
using NpgsqlTypes;

namespace Graticula.Providers.PostGis;

/// <summary>
/// Attachments in a companion table beside the features, streamed both ways.
/// </summary>
/// <remarks>
/// <para>
/// <b>A companion table, which is Esri's model and the owner's decision</b>
/// (ADR-013 §4). Bytes live in the datastore with the features: transactional
/// with the edit, backed up by whatever backs up the datastore, and
/// byte-compatible with a migrated <c>__ATTACH</c> table — which is what makes
/// somebody's existing photographs come across rather than be lost.
/// </para>
/// <para>
/// <b>Nothing here materialises an attachment</b>, and getting that true on the
/// write path forced the storage shape.
/// </para>
/// <para>
/// <b>A single <c>bytea</c> parameter cannot stream.</b> The obvious
/// implementation — hand Npgsql the request stream as a parameter value — was
/// written, and it buffers the whole attachment inside the driver:
/// <c>StreamByteaConverter.GetSize</c> calls <c>CopyTo</c>, because PostgreSQL's
/// binary protocol needs a parameter's length before its bytes. A first probe
/// missed this by testing with a <c>MemoryStream</c>, which is seekable and so
/// answers <c>Length</c> without being read. A request body is neither.
/// </para>
/// <para>
/// <b>So the bytes are chunked</b>: metadata in one row, the content in fixed
/// blocks in a companion table, written and read a block at a time through a
/// pooled buffer. Total memory is one buffer regardless of attachment size,
/// which is what ADR-013 §4a asks for. What it costs is that our storage is no
/// longer one <c>bytea</c> column — and that turns out not to matter, because
/// §4c's migration case is <em>reading somebody else's</em> <c>__ATTACH</c>
/// table, which is a different query however we store ours.
/// </para>
/// </remarks>
public sealed partial class PostGisAttachmentStore : IAttachmentStore, IAttachmentTables, IAttachmentSync
{
    /// <summary>
    /// The suffix Esri uses, so a migrated table is found where it already is.
    /// </summary>
    /// <remarks>
    /// Lower case because PostgreSQL folds unquoted identifiers that way and
    /// every table this server creates is lower case. A migrated table named
    /// <c>THING__ATTACH</c> is a case-sensitivity problem for Q-16 to solve when
    /// it reads one, not a reason to name ours differently.
    /// </remarks>
    public const string Suffix = "__attach";

    /// <summary>
    /// What follows <see cref="Suffix"/> in the name of the table that holds an attachment's bytes.
    /// </summary>
    /// <remarks>
    /// Public so that <see cref="PostGisImporter.DropAsync"/> removes the same table this store
    /// creates, rather than a second spelling of the name.
    /// </remarks>
    public const string ChunkSuffix = "_chunk";

    /// <summary>
    /// How many bytes go in one chunk.
    /// </summary>
    /// <remarks>
    /// <b>Under the 85 KB large-object-heap threshold, on purpose.</b> The
    /// buffer is pooled so it is allocated once either way, but a rented array
    /// above the threshold would come from the LOH and stay there — and the
    /// whole reason ADR-013 §4a exists is A-037's measured GC ceiling. 64 KB
    /// also keeps a 128 MB attachment to two thousand rows, which PostgreSQL
    /// does not notice.
    /// </remarks>
    public const int ChunkBytes = 64 * 1024;

    private readonly NpgsqlDataSource _dataSource;
    private readonly LayerDefinition _layer;
    private readonly long _quota;
    private readonly string _schema;
    private readonly string _table;
    private readonly Func<long, CancellationToken, Task<bool>>? _featureExists;

    /// <summary>Creates a store over one layer's companion table.</summary>
    /// <param name="dataSource">
    /// The attachment pool — separate and bounded, per ADR-013 §4b, because a
    /// slow reader holds a connection for as long as it takes to receive the
    /// bytes.
    /// </param>
    /// <param name="layer">The layer.</param>
    /// <param name="quotaBytes">How much this layer may store.</param>
    public PostGisAttachmentStore(NpgsqlDataSource dataSource, LayerDefinition layer, long quotaBytes)
    {
        ArgumentNullException.ThrowIfNull(dataSource);
        ArgumentNullException.ThrowIfNull(layer);

        _dataSource = dataSource;
        _layer = layer;
        _quota = quotaBytes;
        _schema = layer.SchemaName;
        _table = layer.TableName + Suffix;
    }

    private PostGisAttachmentStore(
        NpgsqlDataSource dataSource,
        LayerDefinition layer,
        long quotaBytes,
        string schema,
        string table,
        Func<long, CancellationToken, Task<bool>> featureExists)
        : this(dataSource, layer, quotaBytes)
    {
        _schema = schema;
        _table = table;
        _featureExists = featureExists;
    }

    /// <summary>
    /// A registered layer's attachments kept in the datastore — ADR-207 — in tables named for the layer's id in the
    /// hosted schema rather than beside a table this database does not hold.
    /// </summary>
    /// <param name="datastore">The datastore's attachment pool.</param>
    /// <param name="layerId">The layer's catalogue id, which names the tables.</param>
    /// <param name="layer">The layer.</param>
    /// <param name="quotaBytes">How much it may store.</param>
    /// <param name="featureExists">
    /// Whether the layer has a feature of this object id, asked before an upload: <b>no foreign key can</b>, since the
    /// feature is in another database.
    /// </param>
    /// <returns>The store.</returns>
    public static PostGisAttachmentStore InDatastore(
        NpgsqlDataSource datastore,
        Guid layerId,
        LayerDefinition layer,
        long quotaBytes,
        Func<long, CancellationToken, Task<bool>> featureExists)
    {
        ArgumentNullException.ThrowIfNull(featureExists);

        return new PostGisAttachmentStore(
            datastore, layer, quotaBytes, PostGisImporter.HostedSchema, DatastoreTableOf(layerId), featureExists);
    }

    /// <summary>The name of a registered layer's attachment table in the datastore.</summary>
    /// <param name="layerId">The layer's catalogue id.</param>
    /// <returns>The table's name; its chunks are in the same name with <see cref="ChunkSuffix"/>.</returns>
    public static string DatastoreTableOf(Guid layerId) => "layer_" + layerId.ToString("N", CultureInfo.InvariantCulture) + Suffix;

    /// <summary>The companion table's name, derived from the layer's.</summary>
    public string TableName => _table;

    private string Qualified =>
        $"{LayerDefinition.Quote(_schema)}.{LayerDefinition.Quote(TableName)}";

    private string QualifiedChunks =>
        $"{LayerDefinition.Quote(_schema)}.{LayerDefinition.Quote(TableName + ChunkSuffix)}";

    /// <summary>
    /// Creates the companion table if it is not there.
    /// </summary>
    /// <param name="cancellationToken">Cancellation.</param>
    /// <returns>Whether it was created now.</returns>
    /// <remarks>
    /// <para>
    /// <b>Lazily, on the first upload.</b> Creating one beside every layer at
    /// publish time would put an empty table next to a thousand services that
    /// will never have an attachment, and would need DDL rights on a registered
    /// database at the moment somebody is only trying to publish a view.
    /// </para>
    /// <para>
    /// <b>The foreign key is deliberate and it cascades.</b> An attachment whose
    /// feature has been deleted is unreachable through every interface and
    /// counts against the quota forever. Esri's <c>__ATTACH</c> tables famously
    /// do not have it, and orphan cleanup is a job somebody has to remember to
    /// run.
    /// </para>
    /// </remarks>
    public async Task<bool> EnsureTableAsync(CancellationToken cancellationToken)
    {
        string sql = string.Create(
            CultureInfo.InvariantCulture,
            $"""
             create table if not exists {Qualified} (
               attachmentid   integer generated always as identity primary key,
               rel_objectid   bigint      not null{References},
               att_name       text        not null,
               content_type   text        not null,
               declared_type  text,
               data_size      bigint      not null,
               uploaded_at    timestamptz not null default now(),
               globalid       uuid,
               keywords       text        not null default ''
             )
             """);

        string chunkSql = string.Create(
            CultureInfo.InvariantCulture,
            $"""
             create table if not exists {QualifiedChunks} (
               attachmentid integer not null
                 references {Qualified} (attachmentid) on delete cascade,
               seq          integer not null,
               data         bytea   not null,
               primary key (attachmentid, seq)
             )
             """);

        await using NpgsqlConnection connection =
            await _dataSource.OpenReaderConnectionAsync(cancellationToken).ConfigureAwait(false);

        // Whether the table was there before this call decides what the change record may vouch for (ADR-290 §5).
        (bool existed, bool whole) = await ThereAsync(null).ConfigureAwait(false);

        if (!whole)
        {
            // <b>Two first uploads at once both create it, and `if not exists` does not save the second</b>: it looks, the
            // other commits, and the catalogue refuses the duplicate — the second file was answered 409. One waits.
            await using NpgsqlTransaction making = await connection.BeginTransactionAsync(cancellationToken).ConfigureAwait(false);

            await using (NpgsqlCommand gate = new("select pg_advisory_xact_lock(hashtextextended(@name, 374))", connection, making))
            {
                gate.Parameters.AddWithValue("name", Qualified);
                await gate.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
            }

            (existed, _) = await ThereAsync(making).ConfigureAwait(false);

            // The index because every read is by feature or by id, and without it the first is a sequential scan over a
            // table of binaries.
            foreach (string statement in (string[])[sql, chunkSql,
                $"create index if not exists {LayerDefinition.Quote(TableName + "_rel")} on {Qualified} (rel_objectid)"])
            {
                await using NpgsqlCommand create = new(statement, connection, making);
                await create.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
            }

            await making.CommitAsync(cancellationToken).ConfigureAwait(false);
        }

        async Task<(bool Rows, bool Whole)> ThereAsync(NpgsqlTransaction? transaction)
        {
            await using NpgsqlCommand there = new(
                "select to_regclass(@name) is not null, to_regclass(@chunks) is not null", connection, transaction);
            there.Parameters.AddWithValue("name", Qualified);
            there.Parameters.AddWithValue("chunks", QualifiedChunks);
            await using NpgsqlDataReader reader = await there.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);
            await reader.ReadAsync(cancellationToken).ConfigureAwait(false);
            return (reader.GetBoolean(0), reader.GetBoolean(0) && reader.GetBoolean(1));
        }

        // <b>A table of that name already there may be somebody else's</b> — an Esri geodatabase's keys by
        // rel_globalid — and `if not exists` would keep it. Reading one is ADR-013 §4c's migration, not this.
        await using NpgsqlCommand shape = new(
            "select count(*) from information_schema.columns where table_schema = @schema and table_name = @table "
            + "and column_name in ('rel_objectid', 'data_size')",
            connection);
        shape.Parameters.AddWithValue("schema", _schema);
        shape.Parameters.AddWithValue("table", TableName);

        if (Convert.ToInt32(await shape.ExecuteScalarAsync(cancellationToken).ConfigureAwait(false), CultureInfo.InvariantCulture) != 2)
        {
            throw new InvalidOperationException(
                $"{_schema}.{TableName} is already there and is not a table this server made. Reading one is not built "
                + "(ADR-013 §4c); keep this layer's attachments in the datastore instead, or rename that table.");
        }

        // ADR-290: the GlobalID column and the change record, added to a table made before them and a no-op once there.
        await EvolveAsync(connection, existed, cancellationToken).ConfigureAwait(false);

        // <b>ADR-287 §5.2: an attachment says which question it answers.</b> A table made before 2026-11-09 has no
        // keywords column, and it is added the first time the table is written to. Asked first, because ADD COLUMN takes
        // an exclusive lock on the table even when the column is there, and this runs on every upload.
        string keywordsSql = string.Create(
            CultureInfo.InvariantCulture,
            $"""
             do $$ begin
               if not exists (select 1 from pg_attribute
                              where attrelid = '{Qualified.Replace("'", "''", StringComparison.Ordinal)}'::regclass
                                and attname = 'keywords' and not attisdropped) then
                 alter table {Qualified} add column keywords text not null default '';
               end if;
             end $$
             """);

        await using (NpgsqlCommand keywordsColumn = new(keywordsSql, connection))
        {
            await keywordsColumn.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
        }

        return true;
    }

    /// <inheritdoc/>
    public async Task<IReadOnlyList<AttachmentInfo>> ListAsync(
        long featureId, CancellationToken cancellationToken)
    {
        // <b>Every column except the bytes.</b> Selecting data here would read
        // every attachment of the feature into memory to answer a question about
        // their names.
        // <b>A table made before ADR-290 has no globalid column</b> until something that writes evolves it, and a read
        // does not run DDL: asked for the column and told it is not there (42703), it asks again without.
        foreach (bool withGlobalId in (bool[])[true, false])
        {
            string sql =
                $"""
                 select attachmentid, rel_objectid, att_name, content_type, declared_type,
                        data_size, uploaded_at, {GlobalIdColumn(withGlobalId)}, coalesce(to_jsonb(a) ->> 'keywords', '')
                 from {Qualified} a
                 where rel_objectid = @feature
                 order by attachmentid
                 """;

            List<AttachmentInfo> attachments = [];

            await using NpgsqlCommand command = _dataSource.CreateReaderCommand(sql);
            command.Parameters.AddWithValue("feature", featureId);

            try
            {
                await using NpgsqlDataReader reader =
                    await command.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);

                while (await reader.ReadAsync(cancellationToken).ConfigureAwait(false))
                {
                    attachments.Add(InfoOf(reader));
                }
            }
            catch (PostgresException e) when (e.SqlState == "42P01")
            {
                // No companion table means no attachments, which is the answer
                // rather than an error — the table is created on first upload.
                return [];
            }
            catch (PostgresException e) when (e.SqlState == "42703" && withGlobalId)
            {
                continue;
            }

            return attachments;
        }

        return [];
    }

    /// <summary>The column list's last entry: the GlobalID, or a null of its type for a table that has no such column yet.</summary>
    private static string GlobalIdColumn(bool present) => present ? "globalid" : "null::uuid";

    private static AttachmentInfo InfoOf(NpgsqlDataReader reader) =>
        new(
            reader.GetInt32(0),
            reader.GetInt64(1),
            reader.GetString(2),
            reader.GetString(3),
            reader.IsDBNull(4) ? null : reader.GetString(4),
            reader.GetInt64(5),
            reader.GetFieldValue<DateTimeOffset>(6),
            reader.IsDBNull(7) ? null : reader.GetGuid(7),
            reader.GetString(8));

    /// <inheritdoc/>
    public async Task<OpenAttachment?> OpenAsync(int attachmentId, CancellationToken cancellationToken)
    {
        NpgsqlConnection connection =
            await _dataSource.OpenReaderConnectionAsync(cancellationToken).ConfigureAwait(false);

        try
        {
            AttachmentInfo? info =
                await FindAsync(connection, attachmentId, cancellationToken).ConfigureAwait(false);

            if (info is null)
            {
                await connection.DisposeAsync().ConfigureAwait(false);
                return null;
            }

            return new OpenAttachment(
                info.Value,
                new ChunkStream(connection, QualifiedChunks, attachmentId, info.Value.Size),
                connection.DisposeAsync);
        }
        catch
        {
            await connection.DisposeAsync().ConfigureAwait(false);
            throw;
        }
    }

    /// <summary>An attachment's metadata, or null.</summary>
    private async Task<AttachmentInfo?> FindAsync(
        NpgsqlConnection connection, int attachmentId, CancellationToken cancellationToken)
    {
        foreach (bool withGlobalId in (bool[])[true, false])
        {
            await using NpgsqlCommand command = new(
                $"""
                 select attachmentid, rel_objectid, att_name, content_type, declared_type,
                        data_size, uploaded_at, {GlobalIdColumn(withGlobalId)}, coalesce(to_jsonb(a) ->> 'keywords', '')
                 from {Qualified} a
                 where attachmentid = @id
                 """,
                connection);

            command.Parameters.AddWithValue("id", attachmentId);

            try
            {
                await using NpgsqlDataReader reader =
                    await command.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);

                return await reader.ReadAsync(cancellationToken).ConfigureAwait(false) ? InfoOf(reader) : null;
            }
            catch (PostgresException e) when (e.SqlState == "42P01")
            {
                return null;
            }
            catch (PostgresException e) when (e.SqlState == "42703" && withGlobalId)
            {
                continue;
            }
        }

        return null;
    }

    /// <inheritdoc/>
    public Task<int> AddAsync(
        long featureId,
        string name,
        string contentType,
        string? declaredContentType,
        Stream content,
        CancellationToken cancellationToken,
        string? keywords = null) =>
        AddCoreAsync(featureId, name, contentType, declaredContentType, content, null, cancellationToken, keywords);

    /// <inheritdoc/>
    public Task<int> AddAsync(
        long featureId,
        string name,
        string contentType,
        string? declaredContentType,
        Stream content,
        Guid globalId,
        CancellationToken cancellationToken) =>
        AddCoreAsync(featureId, name, contentType, declaredContentType, content, globalId, cancellationToken);

    private async Task<int> AddCoreAsync(
        long featureId,
        string name,
        string contentType,
        string? declaredContentType,
        Stream content,
        Guid? globalId,
        CancellationToken cancellationToken,
        string? keywords = null)
    {
        ArgumentNullException.ThrowIfNull(content);

        // ADR-207: in the datastore no foreign key can refuse an attachment for a feature that is not there, so it is
        // asked first.
        if (_featureExists is not null && !await _featureExists(featureId, cancellationToken).ConfigureAwait(false))
        {
            throw new AttachmentFeatureMissingException($"There is no feature {featureId} in this layer, so nothing was attached.");
        }

        await EnsureTableAsync(cancellationToken).ConfigureAwait(false);

        await using NpgsqlConnection connection =
            await _dataSource.OpenReaderConnectionAsync(cancellationToken).ConfigureAwait(false);

        await using NpgsqlTransaction transaction =
            await connection.BeginTransactionAsync(cancellationToken).ConfigureAwait(false);

        int id;

        // ADR-290: the same GlobalID stored twice is one attachment — an upload whose answer never arrived is sent again.
        if (globalId is { } kept)
        {
            await using NpgsqlCommand existing = new(
                $"select attachmentid from {Qualified} where globalid = @global", connection, transaction);
            existing.Parameters.AddWithValue("global", kept);

            if (await existing.ExecuteScalarAsync(cancellationToken).ConfigureAwait(false) is int already)
            {
                await transaction.RollbackAsync(cancellationToken).ConfigureAwait(false);
                return already;
            }
        }

        await using (NpgsqlCommand insert = new(
            $"""
             insert into {Qualified}
               (rel_objectid, att_name, content_type, declared_type, data_size, globalid, keywords)
             values (@feature, @name, @type, @declared, 0, @global, @keywords)
             returning attachmentid
             """,
            connection,
            transaction))
        {
            insert.Parameters.Add(new NpgsqlParameter("global", NpgsqlDbType.Uuid) { Value = (object?)globalId ?? DBNull.Value });
            insert.Parameters.AddWithValue("feature", featureId);
            insert.Parameters.AddWithValue("name", name);
            insert.Parameters.AddWithValue("type", contentType);
            insert.Parameters.AddWithValue("keywords", keywords ?? string.Empty);
            insert.Parameters.Add(new NpgsqlParameter("declared", NpgsqlDbType.Text)
            {
                Value = (object?)declaredContentType ?? DBNull.Value,
            });

            id = (int)(await insert.ExecuteScalarAsync(cancellationToken).ConfigureAwait(false))!;
        }

        long total = await WriteChunksAsync(connection, QualifiedChunks, id, content, cancellationToken)
            .ConfigureAwait(false);

        await using (NpgsqlCommand size = new(
            $"update {Qualified} set data_size = @size where attachmentid = @id",
            connection,
            transaction))
        {
            size.Parameters.AddWithValue("size", total);
            size.Parameters.AddWithValue("id", id);
            await size.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
        }

        // <b>The quota is checked inside the transaction, after the write.</b>
        // Checking before leaves a race two concurrent uploads walk straight
        // through; checking after without a transaction leaves the bytes on
        // disk. This is the only ordering that is both exact and reversible.
        long used = await SumAsync(connection, transaction, cancellationToken).ConfigureAwait(false);

        if (used > _quota)
        {
            await transaction.RollbackAsync(cancellationToken).ConfigureAwait(false);

            throw new AttachmentQuotaExceededException(
                $"This layer's attachments would reach {used:N0} bytes against a quota of "
                + $"{_quota:N0}. Nothing was stored. Delete some attachments or raise the quota.");
        }

        await transaction.CommitAsync(cancellationToken).ConfigureAwait(false);
        return id;
    }

    /// <inheritdoc/>
    public async Task<bool> SetKeywordsAsync(
        long featureId, int attachmentId, string keywords, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(keywords);

        await EnsureTableAsync(cancellationToken).ConfigureAwait(false);

        await using NpgsqlConnection connection =
            await _dataSource.OpenReaderConnectionAsync(cancellationToken).ConfigureAwait(false);

        // The feature is part of the key, as for a replacement: an attachment id is a guessable integer.
        await using NpgsqlCommand set = new(
            $"update {Qualified} set keywords = @keywords where attachmentid = @id and rel_objectid = @feature",
            connection);
        set.Parameters.AddWithValue("keywords", keywords);
        set.Parameters.AddWithValue("id", attachmentId);
        set.Parameters.AddWithValue("feature", featureId);

        return await set.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false) == 1;
    }

    /// <inheritdoc/>
    public async Task<bool> UpdateAsync(
        long featureId,
        int attachmentId,
        string name,
        string contentType,
        string? declaredContentType,
        Stream content,
        CancellationToken cancellationToken,
        string? keywords = null)
    {
        ArgumentNullException.ThrowIfNull(content);

        await EnsureTableAsync(cancellationToken).ConfigureAwait(false);

        await using NpgsqlConnection connection =
            await _dataSource.OpenReaderConnectionAsync(cancellationToken).ConfigureAwait(false);

        await using NpgsqlTransaction transaction =
            await connection.BeginTransactionAsync(cancellationToken).ConfigureAwait(false);

        // <b>The feature is part of the key</b>, for the reason the download gives: an attachment
        // id is a guessable integer, and a replacement that ignored the feature would let one
        // caller overwrite another feature's photograph by counting.
        await using (NpgsqlCommand claim = new(
            $"""
             update {Qualified}
                set att_name = @name, content_type = @type, declared_type = @declared,
                    data_size = 0, uploaded_at = now(), keywords = coalesce(@keywords, keywords)
              where attachmentid = @id and rel_objectid = @feature
             """,
            connection,
            transaction))
        {
            claim.Parameters.AddWithValue("id", attachmentId);
            claim.Parameters.AddWithValue("feature", featureId);
            claim.Parameters.AddWithValue("name", name);
            claim.Parameters.AddWithValue("type", contentType);
            claim.Parameters.Add(new NpgsqlParameter("keywords", NpgsqlDbType.Text) { Value = (object?)keywords ?? DBNull.Value });
            claim.Parameters.Add(new NpgsqlParameter("declared", NpgsqlDbType.Text)
            {
                Value = (object?)declaredContentType ?? DBNull.Value,
            });

            if (await claim.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false) == 0)
            {
                await transaction.RollbackAsync(cancellationToken).ConfigureAwait(false);
                return false;
            }
        }

        await using (NpgsqlCommand clear = new(
            $"delete from {QualifiedChunks} where attachmentid = @id", connection, transaction))
        {
            clear.Parameters.AddWithValue("id", attachmentId);
            await clear.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
        }

        long total = await WriteChunksAsync(connection, QualifiedChunks, attachmentId, content, cancellationToken)
            .ConfigureAwait(false);

        await using (NpgsqlCommand size = new(
            $"update {Qualified} set data_size = @size where attachmentid = @id",
            connection,
            transaction))
        {
            size.Parameters.AddWithValue("size", total);
            size.Parameters.AddWithValue("id", attachmentId);
            await size.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
        }

        long used = await SumAsync(connection, transaction, cancellationToken).ConfigureAwait(false);

        if (used > _quota)
        {
            await transaction.RollbackAsync(cancellationToken).ConfigureAwait(false);

            throw new AttachmentQuotaExceededException(
                $"This layer's attachments would reach {used:N0} bytes against a quota of "
                + $"{_quota:N0}. The attachment was left as it was. Delete some attachments or raise the quota.");
        }

        await transaction.CommitAsync(cancellationToken).ConfigureAwait(false);
        return true;
    }

    /// <summary>
    /// Reads the upload a block at a time and writes each block as a row.
    /// </summary>
    /// <returns>How many bytes were written.</returns>
    /// <remarks>
    /// <para>
    /// <b>One rented buffer for the whole attachment.</b> That is the point of
    /// chunking: memory is <see cref="ChunkBytes"/> whether the upload is one
    /// kilobyte or a hundred megabytes, so an attachment cannot reproduce
    /// A-037's ceiling however large the caller makes it.
    /// </para>
    /// <para>
    /// <b>Binary COPY rather than an insert per chunk.</b> The first version
    /// issued one <c>INSERT</c> per block, which is a round trip per 64 KB —
    /// measured at 8.6 seconds for a 40 MB upload, about 4.6 MB/s, which is slow
    /// enough to matter for anything photograph-heavy. COPY is one stream and
    /// keeps the same bounded memory.
    /// </para>
    /// </remarks>
    private static async Task<long> WriteChunksAsync(
        NpgsqlConnection connection,
        string table,
        int attachmentId,
        Stream content,
        CancellationToken cancellationToken)
    {
        byte[] buffer = System.Buffers.ArrayPool<byte>.Shared.Rent(ChunkBytes);
        long total = 0;
        int seq = 0;

        try
        {
            await using NpgsqlBinaryImporter writer = await connection.BeginBinaryImportAsync(
                $"copy {table} (attachmentid, seq, data) from stdin (format binary)",
                cancellationToken).ConfigureAwait(false);

            while (true)
            {
                int read = 0;

                // Fill the block before writing it, so a stream that hands over
                // a few bytes at a time does not produce a row per packet.
                while (read < ChunkBytes)
                {
                    int got = await content
                        .ReadAsync(buffer.AsMemory(read, ChunkBytes - read), cancellationToken)
                        .ConfigureAwait(false);

                    if (got == 0)
                    {
                        break;
                    }

                    read += got;
                }

                if (read == 0)
                {
                    break;
                }

                await writer.StartRowAsync(cancellationToken).ConfigureAwait(false);
                await writer.WriteAsync(attachmentId, NpgsqlDbType.Integer, cancellationToken)
                    .ConfigureAwait(false);
                await writer.WriteAsync(seq++, NpgsqlDbType.Integer, cancellationToken)
                    .ConfigureAwait(false);

                // A slice, because the buffer is rented and usually larger than
                // asked for — writing the whole array would store the pool's
                // leftovers as part of somebody's photograph.
                await writer.WriteAsync(
                    new ReadOnlyMemory<byte>(buffer, 0, read), NpgsqlDbType.Bytea, cancellationToken)
                    .ConfigureAwait(false);

                total += read;

                if (read < ChunkBytes)
                {
                    break;
                }
            }

            await writer.CompleteAsync(cancellationToken).ConfigureAwait(false);
        }
        finally
        {
            System.Buffers.ArrayPool<byte>.Shared.Return(buffer);
        }

        return total;
    }

    /// <inheritdoc/>
    public async Task<IReadOnlyList<int>> DeleteAsync(
        IReadOnlyList<int> attachmentIds, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(attachmentIds);

        if (attachmentIds.Count == 0)
        {
            return [];
        }

        List<int> removed = [];

        await using NpgsqlCommand command = _dataSource.CreateReaderCommand(
            $"delete from {Qualified} where attachmentid = any(@ids) returning attachmentid");

        command.Parameters.Add(new NpgsqlParameter("ids", NpgsqlDbType.Array | NpgsqlDbType.Integer)
        {
            Value = attachmentIds,
        });

        try
        {
            await using NpgsqlDataReader reader =
                await command.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);

            while (await reader.ReadAsync(cancellationToken).ConfigureAwait(false))
            {
                removed.Add(reader.GetInt32(0));
            }
        }
        catch (PostgresException e) when (e.SqlState == "42P01")
        {
            return [];
        }

        return removed;
    }

    /// <inheritdoc/>
    public async Task<AttachmentUsage> UsageAsync(CancellationToken cancellationToken)
    {
        await using NpgsqlConnection connection =
            await _dataSource.OpenReaderConnectionAsync(cancellationToken).ConfigureAwait(false);

        return new AttachmentUsage(
            await SumAsync(connection, null, cancellationToken).ConfigureAwait(false), _quota);
    }

    /// <summary>
    /// The foreign key to the layer's table that cascades a feature's deletion to its attachments — beside the table,
    /// where the database can keep it; none in the datastore, where this server removes them (ADR-207).
    /// </summary>
    private string References =>
        _featureExists is not null
            ? string.Empty
            : $"\n                 references {LayerDefinition.Quote(_layer.SchemaName)}.{LayerDefinition.Quote(_layer.TableName)}"
              + $" ({LayerDefinition.Quote(_layer.IntegerIdentityColumn ?? _layer.IdentityColumn)}) on delete cascade";

    /// <inheritdoc/>
    public Task EnsureTablesAsync(CancellationToken cancellationToken) => EnsureTableAsync(cancellationToken);

    /// <summary>How many attachments there are and how many bytes they hold — what switching them off would remove.</summary>
    /// <param name="cancellationToken">Cancellation.</param>
    /// <returns>The count and the bytes; zero for a store whose tables were never made.</returns>
    public async Task<(long Count, long Bytes)> CountAsync(CancellationToken cancellationToken)
    {
        await using NpgsqlCommand command = _dataSource.CreateReaderCommand(
            $"select count(*), coalesce(sum(data_size), 0)::bigint from {Qualified}");

        try
        {
            await using NpgsqlDataReader reader = await command.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);
            await reader.ReadAsync(cancellationToken).ConfigureAwait(false);
            return (reader.GetInt64(0), reader.GetInt64(1));
        }
        catch (PostgresException e) when (e.SqlState == "42P01")
        {
            return (0, 0);
        }
    }

    /// <summary>Drops the store's tables and every attachment in them — switching attachments off (ADR-207).</summary>
    /// <param name="cancellationToken">Cancellation.</param>
    /// <returns>A task.</returns>
    public async Task DropAsync(CancellationToken cancellationToken)
    {
        await using NpgsqlCommand command = _dataSource.CreateReaderCommand(
            (_featureExists is null ? DropBranchesSql(_layer) + "; " : string.Empty)
            + $"drop table if exists {QualifiedChunks}; drop table if exists {Qualified}");
        await command.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);

        await ForgetChangesAsync(_dataSource, _schema, _table, cancellationToken).ConfigureAwait(false);
    }

    /// <summary>Removes the attachments of these features — for a store with no foreign key to cascade (ADR-207).</summary>
    /// <param name="featureIds">The features deleted.</param>
    /// <param name="cancellationToken">Cancellation.</param>
    /// <returns>How many attachments went.</returns>
    public async Task<long> DeleteOfFeaturesAsync(IReadOnlyList<long> featureIds, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(featureIds);

        if (featureIds.Count == 0)
        {
            return 0;
        }

        await using NpgsqlCommand command = _dataSource.CreateReaderCommand($"delete from {Qualified} where rel_objectid = any(@ids)");
        command.Parameters.Add(new NpgsqlParameter("ids", NpgsqlDbType.Array | NpgsqlDbType.Bigint) { Value = featureIds.ToArray() });

        try
        {
            return await command.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
        }
        catch (PostgresException e) when (e.SqlState == "42P01")
        {
            return 0;
        }
    }

    /// <summary>The features that have attachments, for a sweep that asks which of them are still there.</summary>
    /// <param name="cancellationToken">Cancellation.</param>
    /// <returns>Their object ids.</returns>
    public async Task<IReadOnlyList<long>> FeaturesAsync(CancellationToken cancellationToken)
    {
        await using NpgsqlCommand command = _dataSource.CreateReaderCommand($"select distinct rel_objectid from {Qualified}");
        List<long> features = [];

        try
        {
            await using NpgsqlDataReader reader = await command.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);

            while (await reader.ReadAsync(cancellationToken).ConfigureAwait(false))
            {
                features.Add(reader.GetInt64(0));
            }
        }
        catch (PostgresException e) when (e.SqlState == "42P01")
        {
            return [];
        }

        return features;
    }

    private async Task<long> SumAsync(
        NpgsqlConnection connection, NpgsqlTransaction? transaction, CancellationToken cancellationToken)
    {
        // <b>::bigint, and without it this throws.</b> sum() over bigint returns
        // numeric in PostgreSQL — because the sum of enough bigints does not fit
        // in one — so the value arrives as a decimal and the cast fails. The
        // first upload ever attempted died here.
        // ADR-369: what the layer's versions changed is kept in the same database for the same layer, and counts.
        string versions = _featureExists is null && await BranchesKeptAsync(connection, transaction, _layer, cancellationToken).ConfigureAwait(false)
            ? $" + (select coalesce(sum(data_size), 0)::bigint from {Beside(_layer, BranchSuffix)})"
            : string.Empty;
        await using NpgsqlCommand command = new(
            $"select (select coalesce(sum(data_size), 0)::bigint from {Qualified}){versions}", connection, transaction);

        try
        {
            return (long)(await command.ExecuteScalarAsync(cancellationToken).ConfigureAwait(false))!;
        }
        catch (PostgresException e) when (e.SqlState == "42P01")
        {
            return 0;
        }
    }

    private static async ValueTask DisposeAllAsync(
        NpgsqlDataReader? reader, NpgsqlCommand? command, NpgsqlConnection connection)
    {
        if (reader is not null)
        {
            await reader.DisposeAsync().ConfigureAwait(false);
        }

        if (command is not null)
        {
            await command.DisposeAsync().ConfigureAwait(false);
        }

        await connection.DisposeAsync().ConfigureAwait(false);
    }
}
