using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using Graticula.Catalog;
using Graticula.Features;
using Graticula.Formats;
using Graticula.Geometries;
using Npgsql;
using NpgsqlTypes;

namespace Graticula.Providers.PostGis;

/// <summary>Where an imported dataset ended up.</summary>
/// <param name="SchemaName">The schema.</param>
/// <param name="TableName">The table.</param>
/// <param name="Rows">How many rows were written.</param>
/// <param name="SourceSrid">What the file was in.</param>
/// <param name="StoredSrid">What it is stored in.</param>
/// <param name="ProjEngine">Which PROJ transformed it, when it was transformed.</param>
/// <param name="Stored">The Z and M the table's geometry column declares — ADR-080.</param>
/// <param name="Flattened">
/// How many features carried an ordinate the column could not hold, because not every feature carried it.
/// </param>
public sealed record ImportResult(
    string SchemaName,
    string TableName,
    int Rows,
    int SourceSrid,
    int StoredSrid,
    string? ProjEngine,
    GeometryOrdinates Stored = GeometryOrdinates.None,
    int Flattened = 0);

/// <summary>What an append or an overwrite wrote — ADR-103.</summary>
/// <param name="Rows">How many features went in.</param>
/// <param name="Matched">The file's columns that found a column of the layer's.</param>
/// <param name="Ignored">The file's columns the layer does not have, which were not written.</param>
/// <param name="Transformed">Whether the geometry was transformed into the layer's reference.</param>
/// <param name="Updated">How many features an upsert changed in place — ADR-116.</param>
public sealed record AppendResult(
    int Rows, IReadOnlyList<string> Matched, IReadOnlyList<string> Ignored, bool Transformed, int Updated = 0);

/// <summary>
/// An append that updates the features it matches and adds the rest — ArcGIS's <c>upsert</c>, ADR-116.
/// </summary>
/// <param name="MatchOn">The layer column a file row is matched on.</param>
/// <param name="SkipUpdates">Add only the rows that match nothing, and change nothing that does.</param>
/// <param name="SkipInserts">Update the rows that match, and add nothing.</param>
/// <param name="UpdateGeometry">Whether a matched feature takes the file's geometry, or keeps its own.</param>
public sealed record Upsert(string MatchOn, bool SkipUpdates = false, bool SkipInserts = false, bool UpdateGeometry = true);

/// <summary>An append or overwrite refused before anything was written, with the sentence to say.</summary>
public sealed class AppendRefusedException : Exception
{
    /// <summary>Creates one.</summary>
    public AppendRefusedException() { }

    /// <summary>Creates one with the sentence to say.</summary>
    public AppendRefusedException(string message) : base(message) { }

    /// <summary>Creates one with the sentence to say and its cause.</summary>
    public AppendRefusedException(string message, Exception inner) : base(message, inner) { }
}

/// <summary>
/// Creates a table in the datastore and loads a parsed dataset into it.
/// </summary>
/// <remarks>
/// <para>
/// <b>Stored in Web Mercator, transformed once on the way in.</b> GeoJSON is
/// 4326 by specification and vector tiles are served on the 3857 grid, so
/// hosted data would otherwise arrive un-tileable. Reprojecting at ingest
/// answers that once, at a moment when the cost is paid a single time and the
/// result can be inspected — rather than on every tile request, which is
/// [Q-96](../../../docs/open-questions.md) and still open for registered data.
/// It is also what ArcGIS Online does with hosted feature layers.
/// </para>
/// <para>
/// <b>The source SRID is recorded rather than discarded.</b> 4326 to 3857 is a
/// closed formula with no datum shift, so nothing is lost here — but the same
/// path will be asked to accept a national grid one day, and a stored dataset
/// that cannot say what it was is a dataset nobody can check.
/// </para>
/// <para>
/// <b>Identifiers are generated, never taken from the caller.</b>
/// <see href="../../../docs/security.md">security.md</see>: filenames are data,
/// never paths — and a table name is the same problem in a different dialect.
/// The layer's display name is whatever the caller asked for; the table it lives
/// in is derived and sanitised here.
/// </para>
/// </remarks>
public sealed partial class PostGisImporter
{
    /// <summary>The schema hosted data lives in.</summary>
    /// <remarks>
    /// <b>Separate from <c>public</c> on purpose.</b> Hosted tables are ours to
    /// create and drop; a registered database's tables are the customer's. Mixing
    /// them in one schema means an unpublish that deletes a table has to be very
    /// sure which kind it is looking at, and being very sure is a worse position
    /// than not being able to reach the wrong one.
    /// </remarks>
    public const string HostedSchema = "hosted";

    /// <summary>What tiles are served on, and therefore what hosted data is stored in.</summary>
    /// <remarks>
    /// The default for a designed layer, which may name another since 2026-09-15; an imported
    /// layer keeps its own, as the remarks below record.
    /// </remarks>
    public const int StoredSrid = 3857;

    /// <summary>The longest length a designed text column may declare.</summary>
    /// <remarks>PostgreSQL's own ceiling for <c>varchar(n)</c>.</remarks>
    public const int LongestText = 10_485_760;

    /// <summary>Whether the datastore knows a spatial reference by this code.</summary>
    /// <param name="srid">The code.</param>
    /// <param name="cancellationToken">Cancellation.</param>
    /// <returns>Whether <c>spatial_ref_sys</c> has it.</returns>
    /// <remarks>
    /// <b>Asked before the table is made</b>, because a geometry column typed with a code PostGIS
    /// does not know is refused as a database error, and the caller should hear which value was
    /// wrong.
    /// </remarks>
    public async Task<bool> KnowsSridAsync(int srid, CancellationToken cancellationToken)
    {
        await using NpgsqlConnection connection = await OpenAsync(cancellationToken).ConfigureAwait(false);
        await using NpgsqlCommand command = new(
            "select exists (select 1 from spatial_ref_sys where srid = @srid)", connection);
        command.Parameters.AddWithValue("srid", srid);

        return (bool)(await command.ExecuteScalarAsync(cancellationToken).ConfigureAwait(false))!;
    }

    /// <summary>
    /// Whether an imported layer keeps the reference it arrived in.
    /// </summary>
    /// <remarks>
    /// <para>
    /// <b>Owner correction, 2026-08-15: "the imported shapefiles need to stay in
    /// their own projection. If we use a 3857 basemap, it shall be projected on
    /// the fly."</b> Until then every import was transformed to Web Mercator on
    /// the way in, and the original coordinates were gone.
    /// </para>
    /// <para>
    /// <b>That was lossy in a way the response actively denied.</b> A layer
    /// imported as EPSG:5254 came back saying <em>"EPSG:4326 to EPSG:3857 is a
    /// closed formula with no datum shift, so nothing was lost"</em> — a
    /// sentence about 4326 printed over a national-grid import where it is
    /// false. TUREF to WGS 84 is a datum transformation, and survey data does
    /// not survive one unremarked.
    /// </para>
    /// <para>
    /// <b>The reason it was done is real and is answered elsewhere.</b> Tiles
    /// are cut on a Web Mercator grid, so something must transform. Doing it
    /// once at import is cheaper per tile and destroys the source; doing it per
    /// tile costs 3.5× on a cache miss (Q-96) and keeps it. The cache pays that
    /// once per tile, and the data is the thing that cannot be recreated.
    /// </para>
    /// </remarks>
    public const bool KeepsNativeReference = true;

    private readonly NpgsqlDataSource _dataSource;
    private readonly Action? _refuseIfOutOfService;
    private readonly Func<CancellationToken, ValueTask<IDisposable>>? _admit;

    /// <summary>Creates an importer over the datastore.</summary>
    /// <param name="dataSource">The datastore pool. Must be able to see PostGIS.</param>
    /// <param name="refuseIfOutOfService">
    /// Throws when an operator has taken the datastore out of service, or null when nothing
    /// can. See <see cref="OpenAsync"/> for why this is a constructor argument rather than a
    /// check at each call site.
    /// </param>
    /// <param name="admit">
    /// Takes a permit from the datastore's share of the connection budget and answers what gives it
    /// back, or null when nothing bounds this importer. Held for as long as the connection is open.
    /// </param>
    public PostGisImporter(
        NpgsqlDataSource dataSource,
        Action? refuseIfOutOfService = null,
        Func<CancellationToken, ValueTask<IDisposable>>? admit = null)
    {
        ArgumentNullException.ThrowIfNull(dataSource);
        _dataSource = dataSource;
        _refuseIfOutOfService = refuseIfOutOfService;
        _admit = admit;
    }

    /// <summary>
    /// A connection to the datastore, unless an operator has taken it out of service.
    /// </summary>
    /// <param name="cancellationToken">Cancellation.</param>
    /// <returns>The open connection.</returns>
    /// <remarks>
    /// <para>
    /// <b>Written 2026-09-09, after measuring that a quiesce did not stop this class —
    /// [ADR-059](../../docs/adr/ADR-059-quiescing-a-data-source.md) §5g.</b> The gate built that
    /// day lives in <c>LayerConnections.PoolFor</c>, and its own comment says <i>one place,
    /// because there are four callers and a fifth will be written</i>. The fifth already existed:
    /// this class holds a <b>different pool</b> — the keyed <c>datastore</c> data source — which
    /// that gate never sees. With the datastore quiesced, <c>POST /admin/hosted/define</c>
    /// created a table, <c>POST /admin/hosted/import</c> created one and filled it, and
    /// <c>DELETE /admin/featureservices/{name}?drop=true</c> <b>dropped one</b>, all measured
    /// against a running server on 2026-09-08.
    /// </para>
    /// <para>
    /// <b>So the gate is here rather than at the five call sites</b>, for the reason that comment
    /// gives: a check repeated at each hand-out is a check the next hand-out forgets, and this
    /// class is exactly where that happened. Every method that touches the datastore has to come
    /// through here to get a connection, including ones written later.
    /// </para>
    /// <para>
    /// <b>A delegate rather than the type itself, because of the layering.</b> `SourceQuiesce` is
    /// the host's and this project is a provider; a provider that referenced the host would be
    /// the dependency running backwards. What this class needs to know is only <i>am I allowed to
    /// open a connection</i>, which is one call and no types.
    /// </para>
    /// <para>
    /// <b>And the permit is taken here, for the same reason — ADR-011 §3.6, 2026-10-12.</b> Every read
    /// path draws from the connection budget, because <c>LayerConnections.SourceFor</c> is the only
    /// place a read gets a source; this class writes to the same database from its own pool and drew
    /// nothing, so an import and a hundred requests did not compete for one database as §3.6 says
    /// they must. The permit is held while the connection is open and given back when it closes,
    /// which is every caller's <c>await using</c> — so a long COPY holds one permit for as long as
    /// it holds the connection, and no longer.
    /// </para>
    /// </remarks>
    private async Task<NpgsqlConnection> OpenAsync(CancellationToken cancellationToken)
    {
        _refuseIfOutOfService?.Invoke();

        IDisposable? permit = _admit is null
            ? null
            : await _admit(cancellationToken).ConfigureAwait(false);

        try
        {
            NpgsqlConnection connection =
                await _dataSource.OpenReaderConnectionAsync(cancellationToken).ConfigureAwait(false);

            if (permit is not null)
            {
                ReleaseOnClose(connection, permit);
            }

            return connection;
        }
        catch
        {
            permit?.Dispose();
            throw;
        }
    }

    /// <summary>Gives the permit back the first time the connection reports it has closed.</summary>
    private static void ReleaseOnClose(NpgsqlConnection connection, IDisposable permit)
    {
        int released = 0;

        void Closed(object? sender, System.Data.StateChangeEventArgs change)
        {
            if (change.CurrentState == System.Data.ConnectionState.Closed
                && Interlocked.Exchange(ref released, 1) == 0)
            {
                connection.StateChange -= Closed;
                permit.Dispose();
            }
        }

        connection.StateChange += Closed;
    }

    /// <summary>
    /// Creates the table and loads the data, or leaves nothing behind.
    /// </summary>
    /// <param name="dataset">What to load.</param>
    /// <param name="requestedName">The name the caller asked for.</param>
    /// <param name="cancellationToken">Cancellation.</param>
    /// <returns>Where it went.</returns>
    /// <remarks>
    /// <b>One transaction.</b> A partial import leaves a table containing some of
    /// somebody's data with nothing to say which part — and the caller, seeing a
    /// failure, would reasonably upload it again. Either the whole dataset is
    /// there or the schema is untouched.
    /// </remarks>
    public async Task<ImportResult> ImportAsync(
        ImportedDataset dataset, string requestedName, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(dataset);
        ArgumentException.ThrowIfNullOrWhiteSpace(requestedName);

        // <b>The column keeps what every feature carries — ADR-080.</b> Until then a hosted table was always
        // two-dimensional and every elevation was read, counted and discarded (D-107). A typed column holds one
        // dimensionality, so a layer whose features all carry Z keeps it; one where some do and some do not
        // keeps what they share and counts the rest as flattened, because padding the others would invent
        // heights nobody measured.
        GeometryOrdinates stored = Ordinates.Common(dataset.Features.Select(feature => feature.Geometry));

        return await ImportAsync(dataset, stored, Asynchronously(dataset.Features), requestedName, cancellationToken)
            .ConfigureAwait(false);
    }

    /// <summary>
    /// Creates the table and loads rows as they arrive, or leaves nothing behind — ADR-038 condition 1, D-108.
    /// </summary>
    /// <param name="schema">
    /// The columns, the geometry type and the reference, learned from every row by a pass that kept none of them.
    /// Its <see cref="ImportedDataset.Features"/> is not read.
    /// </param>
    /// <param name="stored">Which of Z and M every row's geometry carries — what that pass found in common.</param>
    /// <param name="features">The rows, read again, each written into the copy as it comes and then let go.</param>
    /// <param name="requestedName">The name the caller asked for.</param>
    /// <param name="cancellationToken">Cancellation.</param>
    /// <returns>Where it went.</returns>
    /// <remarks>
    /// <para>
    /// <b>Two passes over the source rather than one held in memory</b>, because what the table is created as —
    /// every column's type, and the dimensionality of the geometry column — is a fact about all the rows, and the
    /// table has to exist before the first one is copied. The caller reads the source once to learn those facts and
    /// again to load it, so a layer this server imports is bounded by the datastore rather than by this process's
    /// memory. The cost is reading the source twice, which ADR-038 condition 1's measurement weighs.
    /// </para>
    /// <para>
    /// <b>The same transaction and the same refusals as the held form</b>, which is now a caller of this one: a row
    /// that does not fit what the first pass inferred fails the copy, and the copy failing leaves the schema as it
    /// was.
    /// </para>
    /// </remarks>
    public async Task<ImportResult> ImportAsync(
        ImportedDataset schema,
        GeometryOrdinates stored,
        IAsyncEnumerable<ImportedFeature> features,
        string requestedName,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(schema);
        ArgumentNullException.ThrowIfNull(features);
        ArgumentException.ThrowIfNullOrWhiteSpace(requestedName);

        ImportedDataset dataset = schema;
        string table = TableNameFor(requestedName);

        await using NpgsqlConnection connection =
            await OpenAsync(cancellationToken).ConfigureAwait(false);

        await EnsureHostedSchemaAsync(connection, cancellationToken).ConfigureAwait(false);

        await using NpgsqlTransaction transaction =
            await connection.BeginTransactionAsync(cancellationToken).ConfigureAwait(false);

        await ExecuteAsync(
            connection, transaction, CreateTable(table, dataset, stored), cancellationToken)
            .ConfigureAwait(false);

        (int rows, int flattened) = await InsertAsync(connection, transaction, table, dataset, stored, features, cancellationToken)
            .ConfigureAwait(false);

        // The index and the statistics, inside the same transaction. Without the
        // index every tile request is a sequential scan; without ANALYZE,
        // ST_EstimatedExtent returns nothing and the service publishes with a
        // whole-world extent, which looks like a broken layer.
        if (dataset.GeometryType is not null)
        {
            await ExecuteAsync(
                connection, transaction,
                $"create index on {Qualified(table)} using gist (geom)",
                cancellationToken).ConfigureAwait(false);
        }

        // After the rows, like the spatial index: one build is cheaper than keeping it through the copy.
        await IndexGlobalIdsAsync(connection, transaction, table, dataset.Columns.Select(c => c.Name), cancellationToken)
            .ConfigureAwait(false);

        await transaction.CommitAsync(cancellationToken).ConfigureAwait(false);

        // ANALYZE cannot run inside a transaction block that is still open, and
        // it is not worth failing an otherwise complete import over.
        await ExecuteAsync(connection, null, $"analyze {Qualified(table)}", cancellationToken)
            .ConfigureAwait(false);

        // Nothing was transformed, so there is no engine to name and no
        // provenance to report. The reference in and the reference stored are
        // the same one.
        return new ImportResult(HostedSchema, table, rows, dataset.Srid, dataset.Srid, null, stored, flattened);
    }

    /// <summary>
    /// The object id of the row in a hosted table this importer wrote whose GlobalID is the one given, or null — the
    /// feature a geodatabase attachment names by <c>REL_GLOBALID</c> (ADR-213 condition 2).
    /// </summary>
    /// <param name="schemaName">The table's schema.</param>
    /// <param name="tableName">The table.</param>
    /// <param name="globalId">The GlobalID as the archive wrote it, braces or not.</param>
    /// <param name="cancellationToken">Cancellation.</param>
    /// <returns>The object id, or null when no row carries it.</returns>
    /// <remarks>
    /// <b>Compared as text without braces and case</b>: the importer carries an archive's GlobalID column over as the
    /// text OGR reads — <c>{92750EB0-…}</c> — and the attachment table writes the same value the same way, but a column
    /// this server made is a <c>uuid</c>, which prints without them.
    /// </remarks>
    public async Task<long?> FeatureByGlobalIdAsync(
        string schemaName, string tableName, string globalId, CancellationToken cancellationToken)
    {
        RefuseOutsideHosted(schemaName, tableName, "find a feature by its GlobalID in");
        ArgumentException.ThrowIfNullOrWhiteSpace(globalId);

        await using NpgsqlConnection connection = await OpenAsync(cancellationToken).ConfigureAwait(false);
        await using NpgsqlCommand command = new(
            $"select objectid from {Qualified(tableName)} "
            + $"where lower(btrim({LayerDefinition.Quote(Graticula.Features.GlobalIds.Column)}::text, '{{}}')) = lower(btrim(@id, '{{}}')) "
            + "limit 1",
            connection);
        command.Parameters.AddWithValue("id", globalId);

        try
        {
            return await command.ExecuteScalarAsync(cancellationToken).ConfigureAwait(false) is { } found and not DBNull
                ? Convert.ToInt64(found, CultureInfo.InvariantCulture)
                : null;
        }
        catch (PostgresException e) when (e.SqlState == PostgresErrorCodes.UndefinedColumn)
        {
            // A table with no GlobalID column has no feature an attachment can name this way.
            return null;
        }
    }

    /// <summary>
    /// Attaches a file to a row of a hosted table this importer wrote, as an attachment the layer serves — ADR-213
    /// condition 2, a geodatabase's attachments carried over as attachments.
    /// </summary>
    /// <param name="schemaName">The table's schema.</param>
    /// <param name="tableName">The table.</param>
    /// <param name="featureId">The row's object id.</param>
    /// <param name="name">The file's name.</param>
    /// <param name="contentType">Its media type.</param>
    /// <param name="content">Its bytes.</param>
    /// <param name="quotaBytes">The layer's attachment quota.</param>
    /// <param name="cancellationToken">Cancellation.</param>
    /// <returns>The attachment's id.</returns>
    /// <remarks>
    /// <b>Through the attachment store the layer itself is served from</b>, so the table, its chunks, its foreign key to
    /// the row and the quota are the ones an <c>addAttachment</c> would have made.
    /// </remarks>
    public Task<int> AttachAsync(
        string schemaName,
        string tableName,
        long featureId,
        string name,
        string contentType,
        Stream content,
        long quotaBytes,
        CancellationToken cancellationToken)
    {
        RefuseOutsideHosted(schemaName, tableName, "attach a file to");

        LayerDefinition table = new(tableName, schemaName, tableName, null, LayerDefinition.TableSrid, "objectid", "objectid", true);

        return new PostGisAttachmentStore(_dataSource, table, quotaBytes)
            .AddAsync(featureId, name, contentType, null, content, cancellationToken);
    }

    /// <summary>
    /// Asks PostGIS what it makes of a table this importer wrote.
    /// </summary>
    /// <remarks>
    /// <b>Here rather than on the endpoint, because the connection belongs here.</b>
    /// Handing a caller the data source so it can run one query is how a port stops being
    /// one — and the thing that wrote the table is the honest place to ask what got
    /// written. D-53 is the reason it is asked at all.
    /// </remarks>
    /// <param name="schema">The schema.</param>
    /// <param name="table">The table.</param>
    /// <param name="cancellationToken">Cancellation.</param>
    /// <returns>The counts and the reasons.</returns>
    /// <remarks>
    /// <b>The gate is invoked rather than the connection taken</b>, because this is the one
    /// method that hands the pool to somebody else. <see cref="OpenAsync"/> says why the gate
    /// exists; the shape here is the exception it has to allow for, and it is written out so
    /// that a reader does not take the missing <c>OpenAsync</c> for an oversight.
    /// </remarks>
    public async Task<GeometryValidity> ValidityOfAsync(
        string schema, string table, CancellationToken cancellationToken)
    {
        _refuseIfOutOfService?.Invoke();

        // The permit as OpenAsync takes it, held around the hand-off rather than tied to a connection
        // this class never sees.
        using IDisposable? permit = _admit is null
            ? null
            : await _admit(cancellationToken).ConfigureAwait(false);

        return await GeometryValidity.MeasureAsync(_dataSource, schema, table, "geom", cancellationToken)
            .ConfigureAwait(false);
    }

    /// <summary>
    /// Creates an empty feature class from a schema somebody designed.
    /// </summary>
    /// <param name="fields">The columns, already validated.</param>
    /// <param name="geometryType">What the layer will hold.</param>
    /// <param name="srid">The spatial reference to store in.</param>
    /// <param name="requestedName">The name the caller asked for.</param>
    /// <param name="cancellationToken">Cancellation.</param>
    /// <returns>Where it went.</returns>
    /// <remarks>
    /// <para>
    /// <b>Hosted means the datastore holds it, not that a file produced it.</b>
    /// Importing a file is one way to fill a hosted feature class and designing
    /// its schema is another — a survey layer, an incident log, anything
    /// collected rather than converted starts empty and is filled through
    /// <c>applyEdits</c>. Both end in the same place, which is why they share
    /// this file rather than being two subsystems that happen to make tables.
    /// </para>
    /// <para>
    /// <b>Empty is a complete layer, not a half-finished one.</b> Its extent is
    /// unknown until it has a feature, which the metadata handles by falling
    /// back to the world — so a client can add it, draw nothing, and start
    /// editing.
    /// </para>
    /// </remarks>
    public Task<ImportResult> DefineAsync(
        IReadOnlyList<FieldDescription> fields,
        GeometryKind? geometryType,
        int srid,
        string requestedName,
        CancellationToken cancellationToken) =>
        DefineAsync(fields, geometryType, srid, requestedName, GeometryOrdinates.None, cancellationToken);

    /// <summary>Creates an empty hosted table whose geometry column declares Z, M or both — ADR-080.</summary>
    /// <param name="fields">The columns.</param>
    /// <param name="geometryType">The geometry kind, or null for a table with no geometry column — ADR-213.</param>
    /// <param name="srid">The reference system.</param>
    /// <param name="requestedName">The layer's name, from which the table's is made.</param>
    /// <param name="ordinates">Which of Z and M the column declares.</param>
    /// <param name="cancellationToken">Cancellation.</param>
    /// <returns>Where it was made.</returns>
    public async Task<ImportResult> DefineAsync(
        IReadOnlyList<FieldDescription> fields,
        GeometryKind? geometryType,
        int srid,
        string requestedName,
        GeometryOrdinates ordinates,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(fields);
        ArgumentException.ThrowIfNullOrWhiteSpace(requestedName);

        RefuseColliding(fields.Select(f => f.Name));

        string table = TableNameFor(requestedName);

        StringBuilder sql = new();
        sql.Append(CultureInfo.InvariantCulture, $"create table {Qualified(table)} (")
           .Append(" objectid integer generated always as identity primary key");

        // A table has no geometry column (ADR-213); everything else about it is a hosted layer's.
        if (geometryType is { } kind)
        {
            sql.Append(CultureInfo.InvariantCulture, $", geom geometry({GeometryTypeName(kind, ordinates)}, {srid})");
        }

        foreach (FieldDescription field in fields)
        {
            sql.Append(", ")
               .Append(LayerDefinition.Quote(ColumnNameFor(field.Name)))
               .Append(' ')
               .Append(field.Type == FieldType.Text && field.MaxLength is > 0 and <= LongestText
                   ? string.Create(CultureInfo.InvariantCulture, $"varchar({field.MaxLength})")
                   : SqlTypeForField(field.Type))
               .Append(field.Nullable ? string.Empty : " not null");
        }

        sql.Append(GlobalIdColumn(fields.Select(f => f.Name)));
        sql.Append(')');

        await using NpgsqlConnection connection =
            await OpenAsync(cancellationToken).ConfigureAwait(false);

        await EnsureHostedSchemaAsync(connection, cancellationToken).ConfigureAwait(false);

        await using (NpgsqlTransaction transaction =
            await connection.BeginTransactionAsync(cancellationToken).ConfigureAwait(false))
        {
            await ExecuteAsync(connection, transaction, sql.ToString(), cancellationToken)
                .ConfigureAwait(false);

            if (geometryType is not null)
            {
                await ExecuteAsync(
                    connection, transaction,
                    $"create index on {Qualified(table)} using gist (geom)",
                    cancellationToken).ConfigureAwait(false);
            }

            await IndexGlobalIdsAsync(connection, transaction, table, fields.Select(f => f.Name), cancellationToken)
                .ConfigureAwait(false);

            await transaction.CommitAsync(cancellationToken).ConfigureAwait(false);
        }

        // No ANALYZE: there is nothing to analyse, and running it on an empty
        // table would record statistics saying the layer is empty — which stay
        // recorded until autovacuum notices otherwise, so the first thousand
        // features would be queried against a plan built for none.
        return new ImportResult(HostedSchema, table, 0, srid, srid, null, ordinates);
    }

    private static string SqlTypeForField(FieldType type) => type switch
    {
        FieldType.Boolean => "boolean",
        FieldType.SmallInteger => "smallint",
        FieldType.Integer => "integer",
        FieldType.BigInteger => "bigint",
        FieldType.Single => "real",
        FieldType.Double => "double precision",
        FieldType.Date => "timestamptz",
        FieldType.Guid => "uuid",
        _ => "text",
    };

    /// <summary>Drops a hosted table, and its attachment tables with it.</summary>
    /// <param name="schemaName">Its schema.</param>
    /// <param name="tableName">Its name.</param>
    /// <param name="cancellationToken">Cancellation.</param>
    /// <remarks>
    /// <para>
    /// <b>Refuses to touch anything outside the hosted schema.</b> The caller
    /// passes a schema because the catalogue stores one, and the one thing this
    /// must never do is drop a table in a registered customer database because a
    /// row said so.
    /// </para>
    /// <para>
    /// <b>The attachment tables go first, in the same transaction.</b>
    /// <see cref="PostGisAttachmentStore"/> creates <c>{table}__attach</c> with a
    /// foreign key to the layer and <c>{table}__attach_chunk</c> with one to that,
    /// so a layer that had ever taken an attachment could not be dropped on its
    /// own: PostgreSQL refused with <c>2BP01</c>, the service delete reported
    /// <c>removed: true, dropped: false</c> with a 200, and three tables stayed in
    /// the datastore with nothing left that could name them. Found 2026-09-15 by
    /// deleting a probe service on the showcase that had taken three attachments —
    /// the case a Survey123 or Field Maps layer is in almost always.
    /// </para>
    /// <para>
    /// <b>By name, not <c>cascade</c>.</b> <c>cascade</c> would also drop whatever
    /// else happened to depend on the table — a view somebody made over it — and
    /// the error that refuses that is the one worth seeing. The two names are the
    /// only dependants this server creates.
    /// </para>
    /// </remarks>
    public async Task DropAsync(string schemaName, string tableName, CancellationToken cancellationToken)
    {
        RefuseOutsideHosted(schemaName, tableName, "drop");

        await using NpgsqlConnection connection =
            await OpenAsync(cancellationToken).ConfigureAwait(false);

        await using NpgsqlTransaction transaction =
            await connection.BeginTransactionAsync(cancellationToken).ConfigureAwait(false);

        string attachments = tableName + PostGisAttachmentStore.Suffix;

        // Its versions (ADR-369) are read through views over it, and their changes are kept beside it.
        await PostGisBranchVersions.DropViewsAsync(connection, transaction, HostedSchema, tableName, cancellationToken).ConfigureAwait(false);

        // The history (ADR-078) goes with the layer: its trigger dies with the table, and a history of
        // a layer that no longer exists is a table nothing would ever read or remove.
        foreach (string table in (string[])[
            attachments + PostGisAttachmentStore.ChunkSuffix, attachments, tableName + PostGisFeatureHistory.Suffix,
            tableName + PostGisBranchVersions.Suffix, tableName + PostGisAttachmentStore.BranchSuffix + PostGisAttachmentStore.ChunkSuffix,
            tableName + PostGisAttachmentStore.BranchSuffix, tableName])
        {
            await ExecuteAsync(
                connection, transaction, $"drop table if exists {Qualified(table)}", cancellationToken)
                .ConfigureAwait(false);
        }

        // The history's trigger function is the table's own (ADR-078) and outlives the trigger unless named.
        await ExecuteAsync(
            connection, transaction,
            $"drop function if exists {Qualified(tableName + PostGisFeatureHistory.FunctionSuffix)}()", cancellationToken)
            .ConfigureAwait(false);

        await ExecuteAsync(
            connection, transaction,
            $"drop function if exists {Qualified(tableName + PostGisBranchVersions.FunctionSuffix)}()", cancellationToken)
            .ConfigureAwait(false);

        // The attachment changes recorded for the table (ADR-290) are in the schema's one record, not in a table of its own.
        await PostGisAttachmentStore.ForgetChangesAsync(connection, transaction, HostedSchema, attachments, cancellationToken)
            .ConfigureAwait(false);

        await transaction.CommitAsync(cancellationToken).ConfigureAwait(false);
    }

    /// <summary>
    /// Empties a hosted table and its attachments, or only the attachments, in one transaction.
    /// </summary>
    /// <param name="schemaName">Its schema, which must be the hosted one.</param>
    /// <param name="tableName">The table.</param>
    /// <param name="attachmentsOnly">Whether the features stay and only the attachments go.</param>
    /// <param name="cancellationToken">Cancellation.</param>
    /// <remarks>
    /// <b>No <c>restart identity</c></b>: an object id a client has seen is never given to another
    /// feature. The attachment tables are named with the layer's and may not exist; only those that
    /// do are named, because <c>truncate</c> refuses a missing relation outright.
    /// </remarks>
    public async Task TruncateAsync(
        string schemaName, string tableName, bool attachmentsOnly, CancellationToken cancellationToken)
    {
        RefuseOutsideHosted(schemaName, tableName, "truncate");

        await using NpgsqlConnection connection =
            await OpenAsync(cancellationToken).ConfigureAwait(false);

        await using NpgsqlTransaction transaction =
            await connection.BeginTransactionAsync(cancellationToken).ConfigureAwait(false);

        await ExecuteAsync(connection, transaction, LockTimeout, cancellationToken)
            .ConfigureAwait(false);

        string attachments = tableName + PostGisAttachmentStore.Suffix;
        List<string> targets = [];

        foreach (string table in (string[])[attachments + PostGisAttachmentStore.ChunkSuffix, attachments])
        {
            await using NpgsqlCommand exists = new("select to_regclass(@name) is not null", connection, transaction);
            exists.Parameters.AddWithValue("name", Qualified(table));

            if (await exists.ExecuteScalarAsync(cancellationToken).ConfigureAwait(false) is true)
            {
                targets.Add(Qualified(table));
            }
        }

        if (!attachmentsOnly)
        {
            targets.Add(Qualified(tableName));
        }

        if (targets.Count > 0)
        {
            await ExecuteAsync(
                connection, transaction, $"truncate table {string.Join(", ", targets)}", cancellationToken)
                .ConfigureAwait(false);
        }

        await transaction.CommitAsync(cancellationToken).ConfigureAwait(false);
    }

    /// <summary>
    /// Adds a parsed dataset's features to an existing hosted table, or replaces every feature with them — ADR-103.
    /// </summary>
    /// <param name="schemaName">The table's schema, which must be the hosted one.</param>
    /// <param name="tableName">The table.</param>
    /// <param name="dataset">What was read from the file.</param>
    /// <param name="replace">Whether the table (and its attachments) is emptied first, in the same transaction.</param>
    /// <param name="cancellationToken">Cancellation.</param>
    /// <param name="mappings">
    /// A file column's name to the layer column it goes into, where they differ — ArcGIS <c>fieldMappings</c>.
    /// </param>
    /// <param name="only">The layer columns written, when not all that match — ArcGIS <c>appendFields</c>.</param>
    /// <param name="upsert">Update the features a row matches and add the rest — ADR-116 — or null to add every row.</param>
    /// <returns>How many rows went in, and which of the file's columns found a column and which did not.</returns>
    /// <remarks>
    /// <para>
    /// <b>One transaction, so a file that does not fit leaves the layer as it was.</b> Portal's overwrite that
    /// fails half-way is the case its users fear most; here the empty and the write commit together or not at all.
    /// </para>
    /// <para>
    /// <b>Through a staging table, not into the layer's own.</b> The import writes WKB into a column it adds and
    /// drops again; on a live layer that would be two <c>ALTER TABLE</c>s on the table readers are reading. The
    /// file is copied into a temporary table in the types it was read as, and one <c>INSERT … SELECT</c> casts each
    /// column to the layer's type, stamps the file's reference on the geometry and — only where the two differ —
    /// transforms it into the layer's, which keeps the reference the layer was published in (Q-96).
    /// </para>
    /// <para>
    /// <b>Columns match by the name the import would have given them.</b> A file column the layer does not have is
    /// ignored and named in the answer; a layer column the file does not have takes its default. A value that
    /// will not cast — text in an integer column — fails the statement, and the transaction with it.
    /// </para>
    /// </remarks>
    public async Task<AppendResult> AppendAsync(
        string schemaName, string tableName, ImportedDataset dataset, bool replace, CancellationToken cancellationToken,
        IReadOnlyDictionary<string, string>? mappings = null, IReadOnlyCollection<string>? only = null,
        Upsert? upsert = null)
    {
        ArgumentNullException.ThrowIfNull(dataset);

        if (upsert is not null && replace)
        {
            throw new AppendRefusedException(
                "Updating what matches and replacing everything cannot be asked at once. Nothing was written.");
        }
        RefuseOutsideHosted(schemaName, tableName, replace ? "overwrite" : "append to");

        await using NpgsqlConnection connection =
            await OpenAsync(cancellationToken).ConfigureAwait(false);

        await using NpgsqlTransaction transaction =
            await connection.BeginTransactionAsync(cancellationToken).ConfigureAwait(false);

        await ExecuteAsync(connection, transaction, LockTimeout, cancellationToken).ConfigureAwait(false);

        AppendResult result = await AppendWithinAsync(
            connection, transaction, tableName, dataset, replace, mappings, only, upsert, cancellationToken).ConfigureAwait(false);

        await transaction.CommitAsync(cancellationToken).ConfigureAwait(false);

        // The extent a service publishes comes from the statistics; they are stale the moment the rows changed.
        await ExecuteAsync(connection, null, $"analyze {Qualified(tableName)}", cancellationToken).ConfigureAwait(false);

        return result;
    }

    /// <summary>One layer of a service-level append (D-464): its hosted table, its field mappings and its fields.</summary>
    /// <param name="SchemaName">The table's schema, which must be the hosted one.</param>
    /// <param name="TableName">The table.</param>
    /// <param name="Mappings">ArcGIS <c>fieldMappings</c> for this layer, or null.</param>
    /// <param name="Only">ArcGIS <c>appendFields</c> for this layer, or null.</param>
    public sealed record AppendTarget(
        string SchemaName, string TableName, IReadOnlyDictionary<string, string>? Mappings = null, IReadOnlyCollection<string>? Only = null);

    /// <summary>The key a failed layer's position is put under in an exception's <see cref="Exception.Data"/> (D-464).</summary>
    public const string FailedLayerKey = "graticula.append.layer";

    /// <summary>
    /// Appends one dataset into several hosted tables in <b>one transaction</b> — D-464: ArcGIS's service-level
    /// <c>append</c>, which wrote each layer in its own. Every table is in the hosted schema of the one datastore, so one
    /// connection holds them all; a layer that fails rolls back the layers before it, and the exception carries the
    /// failed layer's position in <see cref="Exception.Data"/> under <see cref="FailedLayerKey"/>.
    /// </summary>
    /// <param name="targets">The tables, in the order they are written.</param>
    /// <param name="dataset">What was read from the file.</param>
    /// <param name="upsert">As <see cref="AppendAsync"/>'s, for every layer, or null.</param>
    /// <param name="cancellationToken">Cancellation.</param>
    /// <returns>Each table's result, in the targets' order.</returns>
    public async Task<IReadOnlyList<AppendResult>> AppendAllAsync(
        IReadOnlyList<AppendTarget> targets, ImportedDataset dataset, Upsert? upsert, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(targets);
        ArgumentNullException.ThrowIfNull(dataset);

        foreach (AppendTarget target in targets)
        {
            RefuseOutsideHosted(target.SchemaName, target.TableName, "append to");
        }

        await using NpgsqlConnection connection = await OpenAsync(cancellationToken).ConfigureAwait(false);
        await using NpgsqlTransaction transaction = await connection.BeginTransactionAsync(cancellationToken).ConfigureAwait(false);
        await ExecuteAsync(connection, transaction, LockTimeout, cancellationToken).ConfigureAwait(false);

        List<AppendResult> results = [];

        for (int i = 0; i < targets.Count; i++)
        {
            try
            {
                results.Add(await AppendWithinAsync(
                    connection, transaction, targets[i].TableName, dataset, replace: false, targets[i].Mappings, targets[i].Only, upsert,
                    cancellationToken).ConfigureAwait(false));
            }
            catch (Exception e) when (e is AppendRefusedException or PostgresException)
            {
                // The transaction is disposed unfinished, which rolls back every layer written before this one.
                e.Data[FailedLayerKey] = i;
                throw;
            }
        }

        await transaction.CommitAsync(cancellationToken).ConfigureAwait(false);

        foreach (AppendTarget target in targets)
        {
            await ExecuteAsync(connection, null, $"analyze {Qualified(target.TableName)}", cancellationToken).ConfigureAwait(false);
        }

        return results;
    }

    /// <summary>
    /// The whole of one table's append inside a transaction its caller opened and commits — the layer's geometry and
    /// columns read, the file staged, the rows inserted or upserted — and the staging table dropped again, so a second
    /// table can be appended in the same transaction (D-464).
    /// </summary>
    private async Task<AppendResult> AppendWithinAsync(
        NpgsqlConnection connection, NpgsqlTransaction transaction, string tableName, ImportedDataset dataset, bool replace,
        IReadOnlyDictionary<string, string>? mappings, IReadOnlyCollection<string>? only, Upsert? upsert,
        CancellationToken cancellationToken)
    {
        // The layer's geometry column as PostGIS records it: its type, its reference and how many ordinates.
        string targetType;
        int targetSrid;
        int dimensions;

        await using (NpgsqlCommand geometry = new(
            """
            select upper(type), srid, coord_dimension from geometry_columns
            where f_table_schema = @schema and f_table_name = @table and f_geometry_column = 'geom'
            """, connection, transaction))
        {
            geometry.Parameters.AddWithValue("schema", HostedSchema);
            geometry.Parameters.AddWithValue("table", tableName);

            await using NpgsqlDataReader row = await geometry.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);

            if (!await row.ReadAsync(cancellationToken).ConfigureAwait(false))
            {
                throw new AppendRefusedException($"'{tableName}' has no geometry column this server made.");
            }

            targetType = row.GetString(0);
            targetSrid = row.GetInt32(1);
            dimensions = row.GetInt32(2);
        }

        // The file's shape has to be the layer's: points into a polygon layer is a mistake, not a conversion.
        string family = targetType.Replace("MULTI", string.Empty, StringComparison.Ordinal).TrimEnd('Z', 'M');
        string incoming = dataset.GeometryType switch
        {
            GeometryKind.Point or GeometryKind.MultiPoint => "POINT",
            GeometryKind.LineString or GeometryKind.MultiLineString => "LINESTRING",
            GeometryKind.Polygon or GeometryKind.MultiPolygon => "POLYGON",
            _ => "GEOMETRY",
        };

        if (family != "GEOMETRY" && incoming != "GEOMETRY" && family != incoming)
        {
            throw new AppendRefusedException(
                $"The file holds {incoming.ToLowerInvariant()}s and the layer holds {family.ToLowerInvariant()}s, "
                + "so nothing was written. A layer keeps the geometry type it was published with.");
        }

        // The layer's writable columns, with the type each is declared as.
        Dictionary<string, string> targetColumns = new(StringComparer.Ordinal);

        await using (NpgsqlCommand columns = new(
            """
            select attname, format_type(atttypid, atttypmod) from pg_attribute
            where attrelid = @relation::regclass and attnum > 0 and not attisdropped
              and attidentity = '' and attgenerated = '' and attname not in ('geom', 'objectid')
            """, connection, transaction))
        {
            columns.Parameters.AddWithValue("relation", Qualified(tableName));

            await using NpgsqlDataReader row = await columns.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);

            while (await row.ReadAsync(cancellationToken).ConfigureAwait(false))
            {
                targetColumns[row.GetString(0)] = row.GetString(1);
            }
        }

        List<InferredColumn> matched = [];
        List<string> ignored = [];

        string TargetOf(InferredColumn column) =>
            mappings is not null && mappings.TryGetValue(column.Name, out string? named) ? named : ColumnNameFor(column.Name);

        foreach (InferredColumn column in dataset.Columns)
        {
            string target = TargetOf(column);

            if (targetColumns.ContainsKey(target) && (only is null || only.Contains(target))) matched.Add(column);
            else ignored.Add(column.Name);
        }

        // ADR-116: the column an upsert matches on has to be one the file fills and the layer has.
        InferredColumn? key = null;

        if (upsert is not null)
        {
            if (!targetColumns.ContainsKey(upsert.MatchOn))
            {
                throw new AppendRefusedException(
                    $"'{upsert.MatchOn}' is not a column of the layer a file row can be matched on. Nothing was written.");
            }

            key = matched.FirstOrDefault(column => TargetOf(column) == upsert.MatchOn);

            if (key is null)
            {
                throw new AppendRefusedException(
                    $"No column of the file goes into '{upsert.MatchOn}', so no row can be matched. Map one to it. "
                    + "Nothing was written.");
            }
        }

        ImportedDataset staged = dataset with { Columns = matched };

        // The staging table: the file's own types, dropped with the transaction.
        StringBuilder stage = new("create temporary table graticula_append (import_wkb bytea");

        foreach (InferredColumn column in matched)
        {
            stage.Append(", ").Append(LayerDefinition.Quote(ColumnNameFor(column.Name))).Append(' ').Append(SqlTypeFor(column));
        }

        await ExecuteAsync(connection, transaction, stage.Append(") on commit drop").ToString(), cancellationToken)
            .ConfigureAwait(false);

        await CopyAsync(connection, "graticula_append", staged, cancellationToken).ConfigureAwait(false);

        if (replace)
        {
            string attachments = tableName + PostGisAttachmentStore.Suffix;
            List<string> targets = [];

            foreach (string table in (string[])[attachments + PostGisAttachmentStore.ChunkSuffix, attachments])
            {
                await using NpgsqlCommand exists = new("select to_regclass(@name) is not null", connection, transaction);
                exists.Parameters.AddWithValue("name", Qualified(table));

                if (await exists.ExecuteScalarAsync(cancellationToken).ConfigureAwait(false) is true)
                {
                    targets.Add(Qualified(table));
                }
            }

            targets.Add(Qualified(tableName));

            // No restart identity, as truncate: an object id a client has seen is never given to another feature.
            await ExecuteAsync(connection, transaction, $"truncate table {string.Join(", ", targets)}", cancellationToken)
                .ConfigureAwait(false);
        }

        string shape = $"ST_SetSRID(ST_GeomFromWKB(import_wkb), {dataset.Srid.ToString(CultureInfo.InvariantCulture)})";

        if (dataset.Srid != targetSrid && targetSrid > 0 && dataset.Srid > 0)
        {
            shape = $"ST_Transform({shape}, {targetSrid.ToString(CultureInfo.InvariantCulture)})";
        }

        if (targetType.StartsWith("MULTI", StringComparison.Ordinal))
        {
            shape = $"ST_Multi({shape})";
        }

        shape = dimensions switch
        {
            2 => $"ST_Force2D({shape})",
            3 when targetType.EndsWith('M') && !targetType.EndsWith("ZM", StringComparison.Ordinal) => $"ST_Force3DM({shape})",
            3 => $"ST_Force3DZ({shape})",
            4 => $"ST_Force4D({shape})",
            _ => shape,
        };

        StringBuilder into = new("geom");
        StringBuilder select = new($"case when import_wkb is null then null else {shape} end");

        foreach (InferredColumn column in matched)
        {
            into.Append(", ").Append(LayerDefinition.Quote(TargetOf(column)));
            select.Append(", ").Append(LayerDefinition.Quote(ColumnNameFor(column.Name)))
                .Append("::").Append(targetColumns[TargetOf(column)]);
        }

        int rows;
        int updated = 0;

        if (upsert is null)
        {
            await using NpgsqlCommand insert = new(
                $"insert into {Qualified(tableName)} ({into}) select {select} from graticula_append", connection, transaction);
            rows = await insert.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
        }
        else
        {
            (rows, updated) = await UpsertAsync(
                connection, transaction, tableName, upsert, key!, matched, targetColumns, TargetOf, shape, into.ToString(),
                select.ToString(), cancellationToken).ConfigureAwait(false);
        }

        // Dropped now rather than at commit, so the next table of a service-level append stages under the same name.
        await ExecuteAsync(connection, transaction, "drop table graticula_append", cancellationToken).ConfigureAwait(false);

        return new AppendResult(
            rows,
            [.. matched.Select(column => column.Name)],
            ignored,
            dataset.Srid != targetSrid && targetSrid > 0 && dataset.Srid > 0,
            updated);
    }

    /// <summary>
    /// The upsert's two statements, after the staging table is filled — ADR-116. A file row whose key matches a
    /// feature updates it; one whose key matches nothing, or is empty, is added.
    /// </summary>
    /// <remarks>
    /// <b>A key that matches twice is refused before anything changes</b>: two file rows with one key would update
    /// one feature twice in an order nobody chose, and one key held by two features would update both with one row.
    /// Portal asks for a unique index on the matching field for the same reason; here the data is checked instead.
    /// </remarks>
    private static async Task<(int Added, int Updated)> UpsertAsync(
        NpgsqlConnection connection,
        NpgsqlTransaction transaction,
        string tableName,
        Upsert upsert,
        InferredColumn key,
        IReadOnlyList<InferredColumn> matched,
        Dictionary<string, string> targetColumns,
        Func<InferredColumn, string> targetOf,
        string shape,
        string into,
        string select,
        CancellationToken cancellationToken)
    {
        string table = Qualified(tableName);
        string layerKey = LayerDefinition.Quote(upsert.MatchOn);
        string fileKey = $"s.{LayerDefinition.Quote(ColumnNameFor(key.Name))}::{targetColumns[upsert.MatchOn]}";

        // The repeated values are named, up to three, so the file can be found and fixed (design review 2026-10-01).
        await using (NpgsqlCommand twice = new(
            $"select count(*) over (), k::text from (select {fileKey} as k from graticula_append s where {fileKey} is not null "
            + "group by 1 having count(*) > 1) d limit 3", connection, transaction))
        {
            List<string> named = [];
            long repeated = 0;

            await using (NpgsqlDataReader row = await twice.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false))
            {
                while (await row.ReadAsync(cancellationToken).ConfigureAwait(false))
                {
                    repeated = row.GetInt64(0);
                    named.Add($"'{row.GetString(1)}'");
                }
            }

            if (repeated > 0)
            {
                throw new AppendRefusedException(
                    $"{repeated} value{(repeated == 1 ? "" : "s")} of '{upsert.MatchOn}' appear more than once in the file "
                    + $"({string.Join(", ", named)}{(repeated > named.Count ? ", …" : "")}), so which row updates the feature "
                    + "is not known. Nothing was written.");
            }
        }

        await using (NpgsqlCommand held = new(
            $"select count(*) from (select t.{layerKey} from {table} t where t.{layerKey} in "
            + $"(select {fileKey} from graticula_append s) group by 1 having count(*) > 1) d", connection, transaction))
        {
            if ((long)(await held.ExecuteScalarAsync(cancellationToken).ConfigureAwait(false))! is long shared and > 0)
            {
                throw new AppendRefusedException(
                    $"{shared} value{(shared == 1 ? "" : "s")} of '{upsert.MatchOn}' in the file belong to more than one "
                    + "feature of the layer, so a row would update several. Match on a column whose values are unique. "
                    + "Nothing was written.");
            }
        }

        int updated = 0;

        if (!upsert.SkipUpdates)
        {
            List<string> sets = [.. matched
                .Where(column => targetOf(column) != upsert.MatchOn)
                .Select(column => $"{LayerDefinition.Quote(targetOf(column))} = "
                    + $"s.{LayerDefinition.Quote(ColumnNameFor(column.Name))}::{targetColumns[targetOf(column)]}")];

            if (upsert.UpdateGeometry)
            {
                // A row without a geometry keeps the feature's, rather than erasing it.
                sets.Add($"geom = case when s.import_wkb is null then t.geom else {shape.Replace("import_wkb", "s.import_wkb", StringComparison.Ordinal)} end");
            }

            if (sets.Count > 0)
            {
                await using NpgsqlCommand change = new(
                    $"update {table} t set {string.Join(", ", sets)} from graticula_append s where t.{layerKey} = {fileKey}",
                    connection, transaction);
                updated = await change.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
            }
        }

        int added = 0;

        if (!upsert.SkipInserts)
        {
            await using NpgsqlCommand insert = new(
                $"insert into {table} ({into}) select {select} from graticula_append s "
                + $"where {fileKey} is null or not exists (select 1 from {table} t where t.{layerKey} = {fileKey})",
                connection, transaction);
            added = await insert.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
        }

        return (added, updated);
    }

    /// <summary>
    /// The columns of a hosted table a file's values may go into — every column but the geometry, the object id and
    /// what the database fills itself. What Update data's mapping step offers (2026-10-01).
    /// </summary>
    /// <param name="schemaName">The table's schema, which must be the hosted one.</param>
    /// <param name="tableName">The table.</param>
    /// <param name="cancellationToken">Cancellation.</param>
    /// <returns>The column names, in the table's order.</returns>
    public async Task<IReadOnlyList<string>> WritableColumnsAsync(
        string schemaName, string tableName, CancellationToken cancellationToken)
    {
        RefuseOutsideHosted(schemaName, tableName, "read the columns of");

        await using NpgsqlConnection connection = await OpenAsync(cancellationToken).ConfigureAwait(false);
        await using NpgsqlCommand command = new(
            """
            select attname from pg_attribute
            where attrelid = @relation::regclass and attnum > 0 and not attisdropped
              and attidentity = '' and attgenerated = '' and attname not in ('geom', 'objectid')
            order by attnum
            """, connection);
        command.Parameters.AddWithValue("relation", Qualified(tableName));

        List<string> names = [];
        await using NpgsqlDataReader row = await command.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);

        while (await row.ReadAsync(cancellationToken).ConfigureAwait(false))
        {
            names.Add(row.GetString(0));
        }

        return names;
    }

    /// <summary>Copies a dataset's geometry as WKB and its columns into a table that has them, with binary COPY.</summary>
    private static async Task CopyAsync(
        NpgsqlConnection connection, string table, ImportedDataset dataset, CancellationToken cancellationToken)
    {
        StringBuilder copyColumns = new("import_wkb");

        foreach (InferredColumn column in dataset.Columns)
        {
            copyColumns.Append(", ").Append(LayerDefinition.Quote(ColumnNameFor(column.Name)));
        }

        await using NpgsqlBinaryImporter writer = await connection.BeginBinaryImportAsync(
            $"copy {table} ({copyColumns}) from stdin (format binary)", cancellationToken).ConfigureAwait(false);

        // No client timeout on the copy either: see ExecuteAsync, and the line that says why below.
        writer.Timeout = TimeSpan.Zero;

        foreach (ImportedFeature feature in dataset.Features)
        {
            await writer.StartRowAsync(cancellationToken).ConfigureAwait(false);

            if (feature.Geometry is null)
            {
                await writer.WriteNullAsync(cancellationToken).ConfigureAwait(false);
            }
            else
            {
                await writer.WriteAsync(WkbWriter.ToArray(feature.Geometry), NpgsqlDbType.Bytea, cancellationToken)
                    .ConfigureAwait(false);
            }

            foreach (InferredColumn column in dataset.Columns)
            {
                await WriteValueAsync(writer, column, feature, cancellationToken).ConfigureAwait(false);
            }
        }

        await writer.CompleteAsync(cancellationToken).ConfigureAwait(false);
    }

    /// <summary>How long an <c>ALTER TABLE</c> here waits for its lock before refusing.</summary>
    /// <remarks>
    /// <para>
    /// <b>[ADR-058](../../docs/adr/ADR-058-the-datastore-schema-is-edited-from-the-screen.md)
    /// §5g, and the number comes from a measurement of what happens without it.</b>
    /// <c>ALTER TABLE</c> takes <c>ACCESS EXCLUSIVE</c>, and a request already reading the table
    /// holds it off — while every request arriving afterwards queues behind the *waiting* DDL,
    /// so one blocked alteration stops the whole table. [D-08](../../docs/architecture-debt.md)
    /// measured that shape: 30.30 s against 0.296 s unblocked.
    /// </para>
    /// <para>
    /// <b>Two seconds, because the operator is watching.</b> This is a person pressing a button
    /// on a screen, not a migration running overnight: a refusal they can retry beats a stall
    /// they cannot understand, and the sentence they get says the table is being read.
    /// </para>
    /// </remarks>
    private const string LockTimeout = "set local lock_timeout = '2s'";

    /// <summary>
    /// Adds a column to a hosted table.
    /// </summary>
    /// <param name="schemaName">Its schema, which must be the hosted one.</param>
    /// <param name="tableName">The table.</param>
    /// <param name="field">The field to add.</param>
    /// <param name="cancellationToken">Cancellation.</param>
    /// <returns>The column name as it was actually created.</returns>
    /// <remarks>
    /// <para>
    /// <b>Nullable, always, and that is not a parameter this takes.</b> A column added to a table
    /// that already holds rows cannot be <c>not null</c> without a default, and a default is a
    /// value this server would be inventing on the operator's behalf. Every existing row gets
    /// null, which is the honest answer to *what was this field before it existed*.
    /// </para>
    /// <para>
    /// <b>The name goes through <see cref="ColumnNameFor"/>, so what is created is what the
    /// import path would have created.</b> Two ways to name a column is two sets of rules for
    /// what a legal name is, and the one nobody tested is the one that lets a quote through.
    /// </para>
    /// </remarks>
    public async Task<string> AddFieldAsync(
        string schemaName,
        string tableName,
        FieldDescription field,
        CancellationToken cancellationToken)
    {
        RefuseOutsideHosted(schemaName, tableName, "add a column to");

        string column = ColumnNameFor(field.Name);

        await using NpgsqlConnection connection =
            await OpenAsync(cancellationToken).ConfigureAwait(false);

        await using NpgsqlTransaction transaction =
            await connection.BeginTransactionAsync(cancellationToken).ConfigureAwait(false);

        await ExecuteAsync(connection, transaction, LockTimeout, cancellationToken)
            .ConfigureAwait(false);

        await PostGisBranchVersions.DropViewsAsync(connection, transaction, HostedSchema, tableName, cancellationToken).ConfigureAwait(false);
        await ExecuteAsync(
            connection,
            transaction,
            $"alter table {Qualified(tableName)} add column "
            + $"{LayerDefinition.Quote(column)} {SqlTypeForField(field.Type)}",
            cancellationToken).ConfigureAwait(false);

        await transaction.CommitAsync(cancellationToken).ConfigureAwait(false);

        return column;
    }

    /// <summary>
    /// Gives a hosted table a GlobalID column: a <c>uuid</c> that every row has, that nothing repeats,
    /// and that a new row gets without being told.
    /// </summary>
    /// <param name="schemaName">Its schema, which must be the hosted one.</param>
    /// <param name="tableName">The table.</param>
    /// <param name="cancellationToken">Cancellation.</param>
    /// <returns>Whether the column was added now; false when it was already there.</returns>
    /// <remarks>
    /// <b>One statement fills every existing row</b>, because a column added with a volatile default
    /// is filled row by row — so the rows that were there before get GlobalIDs too, which is what
    /// ArcGIS's <i>Add GlobalIDs</i> does. The unique index goes on in the same transaction, under the
    /// same short lock wait as adding a field.
    /// </remarks>
    public async Task<bool> AddGlobalIdsAsync(string schemaName, string tableName, CancellationToken cancellationToken)
    {
        RefuseOutsideHosted(schemaName, tableName, "add GlobalIDs to");

        await using NpgsqlConnection connection = await OpenAsync(cancellationToken).ConfigureAwait(false);
        await using NpgsqlTransaction transaction =
            await connection.BeginTransactionAsync(cancellationToken).ConfigureAwait(false);

        await using (NpgsqlCommand exists = new(
            "select exists (select 1 from information_schema.columns "
            + "where table_schema = @schema and table_name = @table and column_name = @column)",
            connection, transaction))
        {
            exists.Parameters.AddWithValue("schema", HostedSchema);
            exists.Parameters.AddWithValue("table", tableName);
            exists.Parameters.AddWithValue("column", Graticula.Features.GlobalIds.Column);

            if ((bool)(await exists.ExecuteScalarAsync(cancellationToken).ConfigureAwait(false))!)
            {
                return false;
            }
        }

        await ExecuteAsync(connection, transaction, LockTimeout, cancellationToken).ConfigureAwait(false);

        await ExecuteAsync(
            connection,
            transaction,
            $"alter table {Qualified(tableName)} add column {LayerDefinition.Quote(Graticula.Features.GlobalIds.Column)} "
            + "uuid not null default gen_random_uuid()",
            cancellationToken).ConfigureAwait(false);

        await ExecuteAsync(
            connection,
            transaction,
            $"create unique index on {Qualified(tableName)} ({LayerDefinition.Quote(Graticula.Features.GlobalIds.Column)})",
            cancellationToken).ConfigureAwait(false);

        await transaction.CommitAsync(cancellationToken).ConfigureAwait(false);
        return true;
    }

    /// <summary>
    /// Drops a column from a hosted table.
    /// </summary>
    /// <param name="schemaName">Its schema, which must be the hosted one.</param>
    /// <param name="tableName">The table.</param>
    /// <param name="column">The column.</param>
    /// <param name="cancellationToken">Cancellation.</param>
    /// <returns>The work.</returns>
    /// <remarks>
    /// <b>No <c>if exists</c>, deliberately.</b> The caller has already decided this column may
    /// go — it checked the dependencies — so a column that is not there means the caller and the
    /// table disagree about what exists, and answering *done* to that is how a screen comes to
    /// report success for an act it did not perform.
    /// </remarks>
    public async Task DropFieldAsync(
        string schemaName,
        string tableName,
        string column,
        CancellationToken cancellationToken)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(column);
        RefuseOutsideHosted(schemaName, tableName, "drop a column from");

        await using NpgsqlConnection connection =
            await OpenAsync(cancellationToken).ConfigureAwait(false);

        await using NpgsqlTransaction transaction =
            await connection.BeginTransactionAsync(cancellationToken).ConfigureAwait(false);

        await ExecuteAsync(connection, transaction, LockTimeout, cancellationToken)
            .ConfigureAwait(false);

        await PostGisBranchVersions.DropViewsAsync(connection, transaction, HostedSchema, tableName, cancellationToken).ConfigureAwait(false);
        await ExecuteAsync(
            connection,
            transaction,
            $"alter table {Qualified(tableName)} drop column {LayerDefinition.Quote(column)}",
            cancellationToken).ConfigureAwait(false);

        await transaction.CommitAsync(cancellationToken).ConfigureAwait(false);
    }

    /// <summary>The guard <see cref="DropAsync"/> has always had, shared once there were three.</summary>
    /// <param name="schemaName">The schema a catalogue row named.</param>
    /// <param name="tableName">The table, for the message.</param>
    /// <param name="what">What was being attempted, for the message.</param>
    /// <remarks>
    /// <b>The one thing this class must never do is DDL in a registered customer database
    /// because a row said so.</b> That sentence was written once for <c>DropAsync</c>; ADR-058
    /// added two more ways in, and a guard copied twice is a guard that will be forgotten a
    /// third time.
    /// </remarks>
    private static void RefuseOutsideHosted(string schemaName, string tableName, string what)
    {
        if (!string.Equals(schemaName, HostedSchema, StringComparison.Ordinal))
        {
            throw new InvalidOperationException(
                $"Refusing to {what} '{schemaName}.{tableName}': only tables in the "
                + $"'{HostedSchema}' schema were created by this server, and a table we did not "
                + "create is somebody else's data.");
        }
    }

    private static string Qualified(string table) =>
        $"{LayerDefinition.Quote(HostedSchema)}.{LayerDefinition.Quote(table)}";

    /// <summary>
    /// Makes, or remakes, the PostgreSQL view a hosted view layer reads — ADR-113.
    /// </summary>
    /// <remarks>
    /// <para>
    /// <b>The filter is enforced by the database.</b> The view is <c>select *</c> over the source's table with the
    /// filter as its <c>where</c>, which PostgreSQL keeps automatically updatable: an insert through it takes the
    /// table's defaults and fires its triggers, and an update or delete cannot reach a row the filter leaves out —
    /// measured before this was written (ADR-113 §2).
    /// </para>
    /// <para>
    /// <b><c>xmin</c> is carried as a column</b>, because a view has no system columns and the writer's optimistic
    /// concurrency reads the row's. Describe leaves an <c>xid</c> out of the fields.
    /// </para>
    /// <para>
    /// <b>No literal is quoted here.</b> <paramref name="filterSql"/> is <see cref="WhereClause"/>'s output — our
    /// column names re-quoted, operators from a fixed table, every literal a <c>@wN</c> parameter — and DDL cannot
    /// bind, so each value is handed to PostgreSQL's own <c>quote_nullable</c> and its answer put in the parameter's
    /// place, highest index first so <c>@w1</c> never matches inside <c>@w10</c>.
    /// </para>
    /// <para>
    /// <b>The attachments come too, when the source has them</b>: a view over each of its attachment tables, filtered
    /// to the rows the layer's view can see, under the names the attachment store derives from the view's own — so a
    /// view layer's attachments are its source's, and only for the features it shows.
    /// </para>
    /// </remarks>
    /// <param name="sourceTable">The source layer's table in the hosted schema.</param>
    /// <param name="viewTable">The view's name in the hosted schema.</param>
    /// <param name="identityColumn">The source's integer identity, which the attachments reference.</param>
    /// <param name="filterSql">The parsed filter's SQL, or null or empty for every row.</param>
    /// <param name="parameters">Its <c>@wN</c> values, in order.</param>
    /// <param name="cancellationToken">Cancellation.</param>
    /// <param name="checkOption">
    /// Whether a row written through the view must be one the view shows — <c>WITH CASCADED CHECK OPTION</c>. Always so for a
    /// filter that names its reader (ADR-300 §5.7): a member adds and changes only rows that stay theirs; and asked for by a
    /// form's Inbox for its repeats, so a repeat row is added only under a record the reader has.
    /// </param>
    /// <param name="join">
    /// The table whose columns stand beside the source's — ADR-368 — or null for a view of one table. The joined columns
    /// are given an index when they have none, which every read of the view then uses.
    /// </param>
    public async Task CreateViewAsync(
        string sourceTable,
        string viewTable,
        string identityColumn,
        string? filterSql,
        IReadOnlyList<object?> parameters,
        CancellationToken cancellationToken,
        bool checkOption = false,
        PostGisJoin? join = null)
    {
        ArgumentNullException.ThrowIfNull(parameters);
        RefuseOutsideHosted(HostedSchema, sourceTable, "make a view of");
        RefuseOutsideHosted(HostedSchema, viewTable, "make");

        await using NpgsqlConnection connection = await OpenAsync(cancellationToken).ConfigureAwait(false);
        await using NpgsqlTransaction transaction =
            await connection.BeginTransactionAsync(cancellationToken).ConfigureAwait(false);

        string where = filterSql ?? string.Empty;

        if (where.Length > 0 && parameters.Count > 0)
        {
            string[] literals = new string[parameters.Count];

            await using (NpgsqlCommand quoting = new(
                "select " + string.Join(", ", Enumerable.Range(0, parameters.Count).Select(i => $"quote_nullable(@w{i})")),
                connection, transaction))
            {
                for (int i = 0; i < parameters.Count; i++)
                {
                    quoting.Parameters.AddWithValue($"w{i}", parameters[i] ?? DBNull.Value);
                }

                await using NpgsqlDataReader quoted =
                    await quoting.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);
                await quoted.ReadAsync(cancellationToken).ConfigureAwait(false);

                for (int i = 0; i < parameters.Count; i++)
                {
                    literals[i] = quoted.GetString(i);
                }
            }

            // <b>ADR-300 §5.2: the reader's name is the database's to fill.</b> A filter that names <c>${username}</c> was
            // parsed with the variable standing as <see cref="ReaderSession.Marker"/>; that one value becomes the setting
            // every layer statement carries, so each reader's rows are their own, and an unset name matches nothing.
            for (int i = 0; i < parameters.Count; i++)
            {
                if (parameters[i] is string value && string.Equals(value, ReaderSession.Marker, StringComparison.Ordinal))
                {
                    literals[i] = ReaderSession.Expression;
                }
            }

            for (int i = parameters.Count - 1; i >= 0; i--)
            {
                where = where.Replace($"@w{i}", literals[i], StringComparison.Ordinal);
            }
        }

        string filter = where.Length > 0 ? $" where ({where})" : string.Empty;
        bool perReader = parameters.Any(p => p is string text && string.Equals(text, ReaderSession.Marker, StringComparison.Ordinal));
        string check = filter.Length > 0 && (checkOption || perReader) ? " with cascaded check option" : string.Empty;

        if (join is not null)
        {
            RefuseOutsideHosted(HostedSchema, join.Table, "join to");

            if (join.Mode == "all")
            {
                await using NpgsqlCommand largest = new(
                    $"select greatest((select max({LayerDefinition.Quote(identityColumn)}) from {Qualified(sourceTable)})::bigint, "
                    + $"(select max({LayerDefinition.Quote(join.JoinIdentity)}) from {Qualified(join.Table)})::bigint)",
                    connection, transaction);

                if (await largest.ExecuteScalarAsync(cancellationToken).ConfigureAwait(false) is long id and > PostGisJoin.LargestPaired)
                {
                    throw new JoinTooLargeException(
                        $"An object id here is {id}, and a join with a row for each match takes ids up to {PostGisJoin.LargestPaired}: past "
                        + "that its rows' own ids are larger than a browser reads exactly. Join the first match, or figures of them.");
                }
            }

            string keys = string.Join(", ", join.On.Select(p => LayerDefinition.Quote(p.Join)));
            string index = "join_" + Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(
                Encoding.UTF8.GetBytes(join.Table + "|" + keys)))[..16].ToLowerInvariant();

            await ExecuteAsync(
                connection, transaction,
                $"create index if not exists {LayerDefinition.Quote(index)} on {Qualified(join.Table)} ({keys})",
                cancellationToken).ConfigureAwait(false);

            // The join's own query carries xmin already, so it is not named again beside the star. No check option: a
            // view over two tables takes no writes (ADR-368 §5.4).
            await ExecuteAsync(
                connection, transaction,
                $"create or replace view {Qualified(viewTable)} as select s.* from "
                + $"({join.Sql(Qualified(sourceTable), Qualified(join.Table), identityColumn)}) s{filter}",
                cancellationToken).ConfigureAwait(false);
            await transaction.CommitAsync(cancellationToken).ConfigureAwait(false);
            return;
        }

        // CREATE OR REPLACE replaces a view's options too, so a filter remade without one loses its check option.
        await ExecuteAsync(
            connection, transaction,
            $"create or replace view {Qualified(viewTable)} as select s.*, s.xmin as xmin from {Qualified(sourceTable)} s{filter}{check}",
            cancellationToken).ConfigureAwait(false);

        string attachments = sourceTable + PostGisAttachmentStore.Suffix;

        if (await ExistsAsync(connection, transaction, attachments, cancellationToken).ConfigureAwait(false))
        {
            string viewAttachments = viewTable + PostGisAttachmentStore.Suffix;

            await ExecuteAsync(
                connection, transaction,
                $"create or replace view {Qualified(viewAttachments)} as select a.* from {Qualified(attachments)} a "
                + $"where a.rel_objectid in (select v.{LayerDefinition.Quote(identityColumn)} from {Qualified(viewTable)} v)",
                cancellationToken).ConfigureAwait(false);

            await ExecuteAsync(
                connection, transaction,
                $"create or replace view {Qualified(viewAttachments + PostGisAttachmentStore.ChunkSuffix)} as select c.* "
                + $"from {Qualified(attachments + PostGisAttachmentStore.ChunkSuffix)} c "
                + $"where c.attachmentid in (select a.attachmentid from {Qualified(viewAttachments)} a)",
                cancellationToken).ConfigureAwait(false);
        }

        await transaction.CommitAsync(cancellationToken).ConfigureAwait(false);
    }

    /// <summary>
    /// Whether anything in a join meets, or null when that takes longer than its answer is worth. A join on the wrong fields
    /// makes a view whose joined fields are all empty, and nothing else about it is odd (ux review 2026-12-27).
    /// </summary>
    /// <param name="table">The view's source table.</param>
    /// <param name="join">The join.</param>
    /// <param name="cancellationToken">Cancellation.</param>
    /// <returns>Whether any row matched.</returns>
    public async Task<bool?> JoinMatchesAsync(string table, PostGisJoin join, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(join);
        await using NpgsqlConnection connection = await OpenAsync(cancellationToken).ConfigureAwait(false);
        await using NpgsqlTransaction transaction = await connection.BeginTransactionAsync(cancellationToken).ConfigureAwait(false);

        try
        {
            await ExecuteAsync(connection, transaction, "set local statement_timeout = '3s'", cancellationToken).ConfigureAwait(false);
            await using NpgsqlCommand command = new(join.MatchesSql(Qualified(table), Qualified(join.Table)), connection, transaction);
            return (bool)(await command.ExecuteScalarAsync(cancellationToken).ConfigureAwait(false))!;
        }
        catch (PostgresException)
        {
            return null;
        }
    }

    /// <summary>Drops a view layer's PostgreSQL views, and never a table — ADR-113.</summary>
    /// <param name="viewTable">The view's name in the hosted schema.</param>
    /// <param name="cancellationToken">Cancellation.</param>
    public async Task DropViewAsync(string viewTable, CancellationToken cancellationToken)
    {
        RefuseOutsideHosted(HostedSchema, viewTable, "drop");

        await using NpgsqlConnection connection = await OpenAsync(cancellationToken).ConfigureAwait(false);
        await using NpgsqlTransaction transaction =
            await connection.BeginTransactionAsync(cancellationToken).ConfigureAwait(false);

        string attachments = viewTable + PostGisAttachmentStore.Suffix;

        foreach (string view in (string[])[attachments + PostGisAttachmentStore.ChunkSuffix, attachments, viewTable])
        {
            await ExecuteAsync(connection, transaction, $"drop view if exists {Qualified(view)}", cancellationToken)
                .ConfigureAwait(false);
        }

        await transaction.CommitAsync(cancellationToken).ConfigureAwait(false);
    }

    private static async Task<bool> ExistsAsync(
        NpgsqlConnection connection, NpgsqlTransaction transaction, string table, CancellationToken cancellationToken)
    {
        await using NpgsqlCommand command = new("select to_regclass(@name) is not null", connection, transaction);
        command.Parameters.AddWithValue("name", Qualified(table));
        return (bool)(await command.ExecuteScalarAsync(cancellationToken).ConfigureAwait(false))!;
    }

    /// <summary>
    /// A table name derived from what the caller asked for, and safe by
    /// construction.
    /// </summary>
    /// <remarks>
    /// <para>
    /// Lower-cased, non-identifier characters replaced, truncated well inside
    /// PostgreSQL's 63-byte limit, and suffixed with eight random hex characters.
    /// </para>
    /// <para>
    /// <b>The suffix is not decoration.</b> Two people uploading "roads" must not
    /// collide, and a name derived only from the request means the second import
    /// either fails or — far worse — is asked whether to replace the first.
    /// </para>
    /// </remarks>
    private static string TableNameFor(string requested)
    {
        StringBuilder safe = new();

        foreach (char c in requested.ToLowerInvariant())
        {
            if (char.IsAsciiLetterOrDigit(c))
            {
                safe.Append(c);
            }
            else if (safe.Length > 0 && safe[^1] != '_')
            {
                safe.Append('_');
            }

            if (safe.Length >= 40)
            {
                break;
            }
        }

        string stem = safe.ToString().Trim('_');

        // A name that was entirely punctuation, or began with a digit, still has
        // to produce a legal identifier.
        if (stem.Length == 0 || !char.IsAsciiLetter(stem[0]))
        {
            stem = "layer_" + stem;
        }

        return $"{stem}_{Guid.NewGuid().ToString("N", CultureInfo.InvariantCulture)[..8]}";
    }

    /// <summary>
    /// The GlobalID column a new hosted table is created with, or nothing when a field of the source
    /// already takes the name — ADR-013 §2.
    /// </summary>
    /// <remarks>
    /// <para>
    /// <b>At creation since 2026-09-15</b>, as ArcGIS gives every hosted feature layer one. Until then a
    /// layer had a GlobalID only when an administrator asked for it, so a client that works offline or
    /// edits with <c>useGlobalIds=true</c> met a layer it could not use. Created with the table rather
    /// than added after, because a volatile default added to a loaded table rewrites every row.
    /// </para>
    /// <para>
    /// <b>A source field that becomes <c>globalid</c> keeps the name</b> — a geodatabase's own GlobalID,
    /// typically, read as text. That layer is created without a server GlobalID, as it was before, and
    /// <c>POST /admin/hosted/{layer}/global-ids</c> says why it cannot be given one.
    /// </para>
    /// </remarks>
    private static string GlobalIdColumn(IEnumerable<string> fieldNames) =>
        fieldNames.Any(n => string.Equals(ColumnNameFor(n), Graticula.Features.GlobalIds.Column, StringComparison.Ordinal))
            ? string.Empty
            : $", {LayerDefinition.Quote(Graticula.Features.GlobalIds.Column)} uuid not null default gen_random_uuid()";

    private static async Task IndexGlobalIdsAsync(
        NpgsqlConnection connection,
        NpgsqlTransaction transaction,
        string table,
        IEnumerable<string> fieldNames,
        CancellationToken cancellationToken)
    {
        if (GlobalIdColumn(fieldNames).Length == 0)
        {
            return;
        }

        await ExecuteAsync(
            connection, transaction,
            $"create unique index on {Qualified(table)} ({LayerDefinition.Quote(Graticula.Features.GlobalIds.Column)})",
            cancellationToken).ConfigureAwait(false);
    }

    /// <summary>The DDL, with every column type decided by the inference pass.</summary>
    private static string CreateTable(string table, ImportedDataset dataset, GeometryOrdinates ordinates)
    {
        RefuseColliding(dataset.Columns.Select(c => c.Name));

        StringBuilder sql = new();

        sql.Append(CultureInfo.InvariantCulture, $"create table {Qualified(table)} (\n")
           .Append("  objectid integer generated always as identity primary key");

        // A table has no geometry column (ADR-213).
        if (dataset.GeometryType is { } kind)
        {
            sql.Append(CultureInfo.InvariantCulture,
                $",\n  geom geometry({GeometryTypeName(kind, ordinates)}, {dataset.Srid})");
        }

        foreach (InferredColumn column in dataset.Columns)
        {
            sql.Append(",\n  ")
               .Append(LayerDefinition.Quote(ColumnNameFor(column.Name)))
               .Append(' ')
               .Append(SqlTypeFor(column));
        }

        sql.Append(GlobalIdColumn(dataset.Columns.Select(c => c.Name)));
        sql.Append("\n)");
        return sql.ToString();
    }

    /// <summary>
    /// A column name safe to quote, derived from the property name.
    /// </summary>
    /// <remarks>
    /// <para>
    /// PostgreSQL will accept almost anything inside double quotes, including a
    /// newline. It is accepted here and everywhere afterwards — every query this
    /// server writes quotes its identifiers — but a column called
    /// <c>"drop table"</c> in an error message is a support call nobody needs.
    /// </para>
    /// <para>
    /// <b>A name that had to be cut short carries a digest of the whole one, and that is D-105.</b>
    /// Cutting at sixty characters is what an identifier limit requires; cutting <em>two</em> names to
    /// the same sixty characters is how a layer is lost. Measured on the owner's archive 2026-08-19:
    /// <c>AECOM_Archeological_Assessment_Results</c> holds two fields whose first sixty characters
    /// agree, and the import died on <c>42701: column … specified more than once</c> — a whole feature
    /// class refused, with a message from PostgreSQL about an identifier the operator never wrote.
    /// </para>
    /// <para>
    /// <b>The digest is of the source name, so it does not depend on what else is in the table.</b>
    /// Four places derive a column name from a property name — the two <c>create table</c> builders and
    /// the two that name columns for the write — and they do it independently. A scheme that numbered
    /// collisions would have to agree on the order they were seen in; a hash of the name itself needs
    /// no agreement at all.
    /// </para>
    /// <para>
    /// <b>SHA-256 rather than <c>GetHashCode</c>.</b> String hashing in .NET is randomised per process,
    /// so the same import run twice would produce different column names — and a table whose schema
    /// depends on which process created it is not a table anybody can write a migration for.
    /// </para>
    /// <para>
    /// <b>Names short enough to keep are untouched</b>, byte for byte, which is what keeps this from
    /// being a change to every hosted table's schema. Only a name that was already being truncated —
    /// already unreadable, and already the one at risk — moves.
    /// </para>
    /// </remarks>
    /// <remarks>
    /// <b>Public because a second caller has to agree with it exactly</b> — ADR-063. A geodatabase
    /// import labels the columns it created with the archive's own aliases, and a label keyed by the
    /// source field's name rather than by the column this produced would be an override naming
    /// nothing: inert, reported, and the label lost. One rule in one place is the only way the two
    /// cannot drift.
    /// </remarks>
    public static string ColumnNameFor(string property)
    {
        StringBuilder safe = new();

        foreach (char c in property.ToLowerInvariant())
        {
            safe.Append(char.IsAsciiLetterOrDigit(c) ? c : '_');
        }

        string name = safe.ToString();

        if (name.Length > 60)
        {
            name = string.Concat(name.AsSpan(0, 51), "_", Digest(property));
        }

        return name.Length == 0 || !char.IsAsciiLetter(name[0]) ? "f_" + name : name;
    }

    /// <summary>
    /// Refuses a set of field names that would produce the same column twice.
    /// </summary>
    /// <param name="names">The source field names, in the order they were given.</param>
    /// <exception cref="InvalidOperationException">Two of them collide.</exception>
    /// <remarks>
    /// <para>
    /// <b>Because the naming rule is deliberately not injective, and the digest only covers half of
    /// it.</b> A truncated name carries a digest of the whole one, so two long names no longer collide
    /// (D-105). Two *short* ones still can: <c>ColumnNameFor</c> lowercases, so <c>Area</c> and
    /// <c>AREA</c> both become <c>area</c>, and so do <c>a-b</c> and <c>a_b</c>. Making the rule
    /// injective everywhere would put a digest on every name that has a capital letter in it, which
    /// is a worse table to read for a case nobody has hit.
    /// </para>
    /// <para>
    /// <b>What this buys is the message.</b> Without it the collision reaches PostgreSQL and comes back
    /// as <c>42701: column "area" specified more than once</c> — an operator is then told about an
    /// identifier they never wrote, in a table that does not exist, and nothing names the two fields
    /// that caused it. That is exactly how the geodatabase publish lost a feature class on
    /// 2026-08-19 before the digest existed.
    /// </para>
    /// </remarks>
    private static void RefuseColliding(IEnumerable<string> names)
    {
        Dictionary<string, string> taken = new(StringComparer.Ordinal);

        foreach (string name in names)
        {
            string column = ColumnNameFor(name);

            if (taken.TryGetValue(column, out string? first))
            {
                throw new InvalidOperationException(
                    $"'{first}' and '{name}' would both become the column '{column}', so this layer "
                    + "cannot be created — a column name has to name one field. Rename one of them at "
                    + "the source and import again. (A column name is lower-cased and stripped of "
                    + "anything that is not a letter, a digit or an underscore, which is what makes "
                    + "two different field names meet.)");
            }

            taken[column] = name;
        }
    }

    /// <summary>Eight hex characters that stand for the whole name.</summary>
    private static string Digest(string property) => Convert.ToHexStringLower(
        System.Security.Cryptography.SHA256.HashData(Encoding.UTF8.GetBytes(property)))[..8];

    private static string SqlTypeFor(InferredColumn column) => column.Type switch
    {
        FieldType.Boolean => "boolean",
        FieldType.Integer => "integer",
        FieldType.BigInteger => "bigint",
        FieldType.Double => "double precision",

        // Only where the source declared a date and every value read as one (DeclaredDates, 2026-11-20).
        FieldType.Date => "timestamptz",

        // <b>text, not varchar(n).</b> Sizing from the longest value in this file
        // guarantees the next import of the same data fails on a longer one, and
        // PostgreSQL stores them identically.
        _ => "text",
    };

    /// <summary>The PostGIS type name: the kind, then <c>Z</c>, <c>M</c> or <c>ZM</c> — <c>MultiPolygonZ</c>.</summary>
    private static string GeometryTypeName(GeometryKind kind, GeometryOrdinates ordinates) => (kind switch
    {
        GeometryKind.Point => "Point",
        GeometryKind.MultiPoint => "MultiPoint",
        GeometryKind.LineString => "LineString",
        GeometryKind.MultiLineString => "MultiLineString",
        GeometryKind.Polygon => "Polygon",
        GeometryKind.MultiPolygon => "MultiPolygon",
        _ => "Geometry",
    }) + ordinates switch
    {
        GeometryOrdinates.Z => "Z",
        GeometryOrdinates.M => "M",
        GeometryOrdinates.Z | GeometryOrdinates.M => "ZM",
        _ => string.Empty,
    };

    /// <summary>Writes every row with the binary COPY protocol.</summary>
    /// <remarks>
    /// <b>COPY rather than inserts.</b> A million single-row inserts is a million
    /// round trips; binary COPY is one stream. The geometry is transformed on the
    /// server with <c>ST_Transform</c> after the copy rather than during it,
    /// because COPY cannot call a function — so the column is loaded in the
    /// source SRID and moved once, in place.
    /// </remarks>
    /// <summary>A list as the stream the copy reads, so the held and the streamed import are one path.</summary>
    private static async IAsyncEnumerable<ImportedFeature> Asynchronously(IReadOnlyList<ImportedFeature> features)
    {
        foreach (ImportedFeature feature in features)
        {
            yield return feature;
        }

        await Task.CompletedTask.ConfigureAwait(false);
    }

    private static async Task<(int Rows, int Flattened)> InsertAsync(
        NpgsqlConnection connection,
        NpgsqlTransaction transaction,
        string table,
        ImportedDataset dataset,
        GeometryOrdinates stored,
        IAsyncEnumerable<ImportedFeature> features,
        CancellationToken cancellationToken)
    {
        // <b>A table's rows carry no shape — ADR-213</b>, so there is no WKB to stage and nothing to stamp a
        // reference on: the copy is the attributes alone.
        bool shaped = dataset.GeometryType is not null;

        // Loaded in the file's own SRID; the column declares the stored one, so
        // the geometry is written to a temporary column-compatible value only
        // after transformation. Simplest correct order: load into a text column
        // of WKB, then transform in one statement.
        if (shaped)
        {
            await ExecuteAsync(
                connection, transaction,
                $"alter table {Qualified(table)} add column import_wkb bytea",
                cancellationToken).ConfigureAwait(false);
        }

        List<string> copied = shaped ? ["import_wkb"] : [];
        copied.AddRange(dataset.Columns.Select(column => LayerDefinition.Quote(ColumnNameFor(column.Name))));
        string copyColumns = string.Join(", ", copied);

        int rows = 0;
        int flattened = 0;

        await using (NpgsqlBinaryImporter writer = await connection.BeginBinaryImportAsync(
            $"copy {Qualified(table)} ({copyColumns}) from stdin (format binary)",
            cancellationToken).ConfigureAwait(false))
        {
            // <b>The copy's own timeout is the command timeout too</b> — measured 2026-10-09: with the statements lifted,
            // CI's slower runner still timed out in Complete(), which waits for the server to finish taking the rows.
            // Zero is no timeout; the caller's token bounds it, as it bounds ExecuteAsync.
            writer.Timeout = TimeSpan.Zero;

            await foreach (ImportedFeature feature in features.WithCancellation(cancellationToken).ConfigureAwait(false))
            {
                await writer.StartRowAsync(cancellationToken).ConfigureAwait(false);

                // ADR-080: what the column does not declare is dropped here, a row at a time, and counted.
                Geometry? geometry = shaped ? feature.Geometry : null;

                if (geometry is { IsEmpty: false } shape && (Ordinates.Of(shape) & ~stored) != GeometryOrdinates.None)
                {
                    geometry = Ordinates.Keep(shape, stored);
                    flattened++;
                }

                if (shaped && geometry is null)
                {
                    await writer.WriteNullAsync(cancellationToken).ConfigureAwait(false);
                }
                else if (shaped)
                {
                    await writer.WriteAsync(
                        WkbWriter.ToArray(geometry!), NpgsqlDbType.Bytea, cancellationToken)
                        .ConfigureAwait(false);
                }

                foreach (InferredColumn column in dataset.Columns)
                {
                    await WriteValueAsync(writer, column, feature, cancellationToken)
                        .ConfigureAwait(false);
                }

                rows++;
            }

            await writer.CompleteAsync(cancellationToken).ConfigureAwait(false);
        }

        // One statement for the whole table: read the WKB, tag it with the
        // <b>The reference is stamped on, and the coordinates are left
        // alone.</b> Owner correction 2026-08-15: a layer keeps the projection
        // it arrived in, and the tile path transforms per request instead
        // (Q-96). Transforming here was cheaper per tile and destroyed the only
        // copy of the survey coordinates — and for a national grid it is a datum
        // change, not a formula.
        if (!shaped)
        {
            return (rows, flattened);
        }

        await ExecuteAsync(
            connection, transaction,
            $"""
             update {Qualified(table)}
             set geom = ST_SetSRID(ST_GeomFromWKB(import_wkb), {dataset.Srid})
             where import_wkb is not null
             """,
            cancellationToken).ConfigureAwait(false);

        await ExecuteAsync(
            connection, transaction,
            $"alter table {Qualified(table)} drop column import_wkb",
            cancellationToken).ConfigureAwait(false);

        return (rows, flattened);
    }

    private static async Task WriteValueAsync(
        NpgsqlBinaryImporter writer,
        InferredColumn column,
        ImportedFeature feature,
        CancellationToken cancellationToken)
    {
        if (!feature.Values.TryGetValue(column.Name, out JsonElement value)
            || value.ValueKind is JsonValueKind.Null or JsonValueKind.Undefined)
        {
            await writer.WriteNullAsync(cancellationToken).ConfigureAwait(false);
            return;
        }

        switch (column.Type)
        {
            case FieldType.Boolean:
                await writer.WriteAsync(value.GetBoolean(), NpgsqlDbType.Boolean, cancellationToken)
                    .ConfigureAwait(false);
                break;

            case FieldType.Integer:
                await writer.WriteAsync(value.GetInt32(), NpgsqlDbType.Integer, cancellationToken)
                    .ConfigureAwait(false);
                break;

            case FieldType.BigInteger:
                await writer.WriteAsync(value.GetInt64(), NpgsqlDbType.Bigint, cancellationToken)
                    .ConfigureAwait(false);
                break;

            case FieldType.Double:
                await writer.WriteAsync(value.GetDouble(), NpgsqlDbType.Double, cancellationToken)
                    .ConfigureAwait(false);
                break;

            // A date the source declared and every value read as (DeclaredDates, 2026-11-20): the instant, in UTC.
            case FieldType.Date when value.ValueKind == JsonValueKind.String
                && OgrDateText.TryParse(value.GetString(), out DateTimeOffset instant):
                await writer.WriteAsync(instant.UtcDateTime, NpgsqlDbType.TimestampTz, cancellationToken)
                    .ConfigureAwait(false);
                break;

            default:
                // A string arrives as a string; anything else — an object, an
                // array, a number in a column that turned out to be text —
                // arrives as the JSON that was uploaded. Losing it would be
                // worse than storing it verbatim.
                await writer.WriteAsync(
                    value.ValueKind == JsonValueKind.String ? value.GetString()! : value.GetRawText(),
                    NpgsqlDbType.Text,
                    cancellationToken).ConfigureAwait(false);
                break;
        }
    }

    /// <summary>Creates the hosted schema if it is not there, and does not mind a second caller doing the same.</summary>
    /// <remarks>
    /// <para>
    /// <b>Outside the import's transaction, and forgiving of the race — found by CI on 2026-09-23.</b>
    /// <c>create schema if not exists</c> is not safe against itself: two sessions that both find the schema
    /// missing both create it, and the second fails with <c>23505</c> on <c>pg_namespace_nspname_index</c>
    /// (or <c>42P06</c>). Two importer test classes running side by side on a fresh database did exactly
    /// that, and so would two first imports on a new datastore.
    /// </para>
    /// <para>
    /// <b>Not a lock inside the transaction</b>, which would have closed the race by making every import
    /// wait for the one before it to commit. Outside it, the statement commits on its own, the loser of the
    /// race finds the schema it wanted, and the imports stay concurrent.
    /// </para>
    /// </remarks>
    private static async Task EnsureHostedSchemaAsync(NpgsqlConnection connection, CancellationToken cancellationToken)
    {
        try
        {
            await ExecuteAsync(
                connection, null, $"create schema if not exists {LayerDefinition.Quote(HostedSchema)}", cancellationToken)
                .ConfigureAwait(false);
        }
        catch (PostgresException raced)
            when (raced.SqlState is PostgresErrorCodes.UniqueViolation or PostgresErrorCodes.DuplicateSchema)
        {
            // Another session created it between our look and our create; it is there, which is all we wanted.
        }
    }

    /// <remarks>
    /// <b>No client timeout — D-294, measured 2026-10-09.</b> Npgsql stops waiting after thirty seconds by default, and
    /// on the showcase's arm64 datastore the one statement that rewrites every imported row — <c>update … set geom =
    /// ST_GeomFromWKB(import_wkb)</c> — took 23 s for a million 41-vertex polygons, inside the importer's own
    /// million-feature ceiling: a more detailed layer of that size would have been written in full and then rolled back
    /// at the thirty-first second. What bounds these statements is the caller's token — the request's deadline or the
    /// import job's — which Npgsql honours by cancelling on the server; a lock is still bounded by
    /// <c>lock_timeout</c>, two seconds, where one is taken.
    /// </remarks>
    private static async Task ExecuteAsync(
        NpgsqlConnection connection,
        NpgsqlTransaction? transaction,
        string sql,
        CancellationToken cancellationToken)
    {
        await using NpgsqlCommand command = new(sql, connection, transaction) { CommandTimeout = 0 };
        await command.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
    }

    private static async Task<string?> ProjVersionAsync(
        NpgsqlConnection connection, CancellationToken cancellationToken)
    {
        await using NpgsqlCommand command = new("select postgis_proj_version()", connection);
        return await command.ExecuteScalarAsync(cancellationToken).ConfigureAwait(false) as string;
    }
}
