using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Graticula.Features;
using Graticula.Platform.Catalog;
using Graticula.Platform.Identity;
using Graticula.Platform.Postgres;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Npgsql;

namespace Graticula.Host.Streams;

/// <summary>
/// Writes the latest observation of each track to the hosted layer a stream names — ADR-324 §5.7.
/// </summary>
/// <remarks>
/// <para>
/// <b>Through the layer's own writer</b>, as every face's edit goes, so editor tracking, the tiles an edit empties and the
/// layer's webhooks behave as for any edit. The row with the observation's track id is updated; when there is none, one
/// is inserted. Only the stream's fields the layer also has are written.
/// </para>
/// <para>
/// <b>A failure does not refuse the POST</b> (ADR-324 §5.7, INFERRED): the observations have already gone to the
/// subscribers. It is logged.
/// </para>
/// <para>
/// <b>One writer per stream at a time on a site</b>, so two POSTs for one track cannot both find no row and both insert:
/// a semaphore per stream on this node, and under it a transaction-scoped advisory lock in the platform store every node
/// shares, keyed by the store's schema and the stream, held from the lookup to the write's end (D-515, repaid
/// 2026-12-10). The layer is the customer's table and gets no unique constraint; the store's lock costs one pooled
/// connection for the length of a write and no migration. A store that cannot be reached fails the write as it would
/// have failed reading the stream, and it is logged.
/// </para>
/// </remarks>
internal sealed partial class StreamLatestWriter(ILogger<StreamLatestWriter> log)
{
    private readonly System.Collections.Concurrent.ConcurrentDictionary<string, SemaphoreSlim> _locks = new(StringComparer.Ordinal);

    /// <summary>The address of the layer a stream keeps its latest observations in.</summary>
    /// <param name="request">The request.</param>
    /// <param name="latest">The layer.</param>
    /// <returns>Its <c>FeatureServer/{id}</c> address.</returns>
    public static string AddressOf(HttpRequest request, StreamLatest latest) =>
        $"{request.Scheme}://{request.Host}{request.PathBase}/rest/services/{latest.Service.Trim('/')}/FeatureServer/{latest.Layer}";

    /// <summary>The layer, when the catalogue has it.</summary>
    private static async Task<PublishedLayer?> LayerAsync(IServiceProvider services, StreamLatest latest, CancellationToken cancellation)
    {
        CatalogFallback catalog = services.GetRequiredService<CatalogFallback>();
        string[] parts = latest.Service.Trim('/').Split('/', 2);
        (string? folder, string name) = parts.Length == 2 ? (parts[0], parts[1]) : (null, parts[0]);
        CatalogAnswer answer = await catalog.FindServiceAsync(folder, name, cancellation).ConfigureAwait(false);
        return answer.Service?.Layers.FirstOrDefault(l => l.LayerIndex == latest.Layer);
    }

    /// <summary>
    /// Why a stream may not name this layer, or null: it must exist, be a hosted layer with an integer identity that the
    /// caller may edit, and have the stream's track id field.
    /// </summary>
    public static async Task<string?> RefusalAsync(
        HttpContext context, StreamDefinition definition, StreamLatest latest, CancellationToken cancellation)
    {
        PublishedLayer? layer = await LayerAsync(context.RequestServices, latest, cancellation).ConfigureAwait(false);
        RequestPrincipal current = context.Features.Get<RequestPrincipal>()!;
        if (layer is null
            || !LayerAccess.Evaluate(layer.Sharing, layer.Owner, current.Principal, current.Authorization, layer.SharedWith).IsAllowed())
        {
            return $"There is no layer {latest.Layer} in a service '{latest.Service}' visible to you.";
        }

        if (!layer.Definition.IsHosted || !layer.Definition.HasIntegerIdentity)
        {
            return $"'{latest.Service}' layer {latest.Layer} is not a hosted layer with an object id; the latest observations are kept in one.";
        }

        if (LayerAccess.MayEdit(layer.Owner, layer.Sharing, layer.SharedWith, current.Principal, current.Authorization) == LayerAccess.EditRight.None)
        {
            return $"You may not edit '{latest.Service}' layer {latest.Layer}, so a stream of yours cannot write to it.";
        }

        ServiceContexts contexts = context.RequestServices.GetRequiredService<ServiceContexts>();
        (_, LayerDescription described) = await contexts.GetAsync(layer, cancellation).ConfigureAwait(false);
        string track = definition.Field(definition.TrackIdField)!.Name;
        return described.Fields.Any(f => string.Equals(f.Name, track, StringComparison.OrdinalIgnoreCase))
            ? null
            : $"'{latest.Service}' layer {latest.Layer} has no field '{track}', the stream's track id.";
    }

    /// <summary>Writes each track's latest observation from a POST: the last one of each track in it.</summary>
    /// <param name="services">The services.</param>
    /// <param name="editor">Who the rows are written by: whoever sent the observations, or the stream's owner for a feed.</param>
    /// <param name="stream">The stream.</param>
    /// <param name="definition">Its definition, which names the layer.</param>
    /// <param name="features">The observations accepted, in the stream's reference.</param>
    /// <param name="cancellation">Cancellation.</param>
    /// <returns>How many rows were inserted and updated; (0, 0) when the write failed, which is logged.</returns>
    public async Task<(int Inserted, int Updated)> WriteAsync(
        IServiceProvider services, string editor, Document stream, StreamDefinition definition, IReadOnlyList<StreamFeature> features,
        CancellationToken cancellation)
    {
        if (definition.Latest is not { } latest || features.Count == 0)
        {
            return (0, 0);
        }

        SemaphoreSlim gate = _locks.GetOrAdd(stream.Id, _ => new SemaphoreSlim(1, 1));
        await gate.WaitAsync(cancellation).ConfigureAwait(false);
        IAsyncDisposable? siteLock = null;
        try
        {
            // D-515: the site's lock on this stream, released when the transaction ends with the connection's return.
            if (services.GetService<NpgsqlDataSource>() is { } store)
            {
                siteLock = await LockAsync(store, stream.Id, cancellation).ConfigureAwait(false);
            }

            PublishedLayer? layer = await LayerAsync(services, latest, cancellation).ConfigureAwait(false);
            if (layer is null || !layer.Definition.HasIntegerIdentity)
            {
                NotWritten(log, stream.Id, $"the layer {latest.Service}/{latest.Layer} is not there");
                return (0, 0);
            }

            ServiceContexts contexts = services.GetRequiredService<ServiceContexts>();
            LayerConnections connections = services.GetRequiredService<LayerConnections>();
            (IFeatureSource source, LayerDescription described) = await contexts.GetAsync(layer, cancellation).ConfigureAwait(false);

            string trackField = definition.Field(definition.TrackIdField)!.Name;
            FieldDescription trackColumn = described.Fields.First(f => string.Equals(f.Name, trackField, StringComparison.OrdinalIgnoreCase));

            // The last observation of each track in this POST is the one that stays.
            Dictionary<string, StreamFeature> last = new(StringComparer.Ordinal);
            foreach (StreamFeature feature in features)
            {
                if (feature.Attributes.TryGetValue(trackField, out object? id) && id is not null)
                {
                    last[Convert.ToString(id, CultureInfo.InvariantCulture)!] = feature;
                }
            }

            List<FeatureAdd> adds = [];
            List<FeatureUpdate> updates = [];
            foreach ((string track, StreamFeature feature) in last)
            {
                Dictionary<string, object?> values = Columns(feature, described);
                if (await RowOfAsync(source, described, trackColumn, track, cancellation).ConfigureAwait(false) is { } row)
                {
                    updates.Add(new FeatureUpdate(row, values, feature.Geometry, definition.Wkid));
                }
                else
                {
                    adds.Add(new FeatureAdd(values, feature.Geometry, definition.Wkid));
                }
            }

            IFeatureWriter writer = connections.WriterFor(layer, described.Fields, described.Tracking, described.Subtypes);
            EditOutcome outcome = await writer.ApplyAsync(
                new EditBatch(adds, updates, [], RollbackOnFailure: false,
                    Editor: editor), cancellation).ConfigureAwait(false);

            int inserted = outcome.Adds.Count(r => r.Succeeded);
            int updated = outcome.Updates.Count(r => r.Succeeded);
            if (outcome.Adds.Concat(outcome.Updates).FirstOrDefault(r => !r.Succeeded) is { Error: { } error })
            {
                NotWritten(log, stream.Id, error);
            }

            return (inserted, updated);
        }
#pragma warning disable CA1031
        catch (Exception failure) when (failure is not OperationCanceledException)
#pragma warning restore CA1031
        {
            NotWritten(log, stream.Id, failure.Message);
            return (0, 0);
        }
        finally
        {
            if (siteLock is not null)
            {
                await siteLock.DisposeAsync().ConfigureAwait(false);
            }

            gate.Release();
        }
    }

    /// <summary>
    /// Adds a row for each of these to a hosted layer — a stream's history, and its alerts (ADR-381 §5.6). The values the layer has
    /// a column for are written, and a failure is logged and told, not thrown: the observations have already gone on.
    /// </summary>
    /// <returns>What went wrong, or null.</returns>
    public async Task<string?> AppendAsync(
        IServiceProvider services, RequestPrincipal owner, Document stream, StreamLatest named, int wkid, IReadOnlyList<StreamFeature> rows,
        CancellationToken cancellation)
    {
        if (rows.Count == 0)
        {
            return null;
        }

        string? wrong;

        try
        {
            (PublishedLayer? layer, wrong) = await StreamLayers.FindAsync(services, owner, named, edit: true, cancellation).ConfigureAwait(false);

            if (layer is not null)
            {
                (_, LayerDescription described) = await services.GetRequiredService<ServiceContexts>().GetAsync(layer, cancellation).ConfigureAwait(false);
                IFeatureWriter writer = services.GetRequiredService<LayerConnections>().WriterFor(layer, described.Fields, described.Tracking, described.Subtypes);
                EditOutcome outcome = await writer.ApplyAsync(new EditBatch(
                    [.. rows.Select(r => new FeatureAdd(Columns(r, described), layer.GeometryType is null ? null : r.Geometry, wkid))], [], [],
                    RollbackOnFailure: false, Editor: owner.QualifiedName), cancellation).ConfigureAwait(false);
                wrong = outcome.Adds.Where(a => !a.Succeeded).Select(a => a.Error?.ToString()).FirstOrDefault();
            }
        }
#pragma warning disable CA1031
        catch (Exception failure) when (failure is not OperationCanceledException)
#pragma warning restore CA1031
        {
            wrong = failure.Message;
        }

        if (wrong is not null)
        {
            NotWritten(log, stream.Id, wrong);
        }

        return wrong;
    }

    /// <summary>Deletes a history's rows older than so many days, by the stream's time field; some thousands at a time.</summary>
    public static async Task<string?> ForgetAsync(
        IServiceProvider services, RequestPrincipal owner, StreamLatest named, string timeField, DateTimeOffset before, CancellationToken cancellation)
    {
        (PublishedLayer? layer, string? refused) = await StreamLayers.FindAsync(services, owner, named, edit: true, cancellation).ConfigureAwait(false);

        if (layer is null)
        {
            return refused;
        }

        (IFeatureSource source, LayerDescription described) = await services.GetRequiredService<ServiceContexts>().GetAsync(layer, cancellation).ConfigureAwait(false);

        if (!described.Fields.Any(f => string.Equals(f.Name, timeField, StringComparison.OrdinalIgnoreCase) && f.Type == FieldType.Date))
        {
            return $"'{named.Service}' layer {named.Layer} has no date field '{timeField}', so its rows have no age.";
        }

        Dictionary<string, FieldType> types = described.Fields.ToDictionary(f => f.Name, f => f.Type, StringComparer.Ordinal);

        if (!WhereClause.TryParse($"{timeField} < {before.ToUnixTimeMilliseconds()}", types.Keys.ToList(), Graticula.Catalog.LayerDefinition.Quote,
                out ParsedWhere where, out string? unread, types))
        {
            return unread;
        }

        const int Some = 5000;
        IFeatureWriter writer = services.GetRequiredService<LayerConnections>().WriterFor(layer, described.Fields, described.Tracking, described.Subtypes);

        while (true)
        {
            List<long> old = [];

            await foreach (Feature row in source.ReadAsync(new FeatureQuery(Some, includeGeometry: false, where: where), cancellation).ConfigureAwait(false))
            {
                if (long.TryParse(row.Id, NumberStyles.Integer, CultureInfo.InvariantCulture, out long id))
                {
                    old.Add(id);
                }
            }

            if (old.Count > 0)
            {
                EditOutcome outcome = await writer.ApplyAsync(new EditBatch([], [], old, RollbackOnFailure: false, Editor: owner.QualifiedName), cancellation).ConfigureAwait(false);

                if (outcome.Deletes.FirstOrDefault(d => !d.Succeeded) is { Error: { } error })
                {
                    return error;
                }
            }

            if (old.Count < Some)
            {
                return null;
            }
        }
    }

    /// <summary>The advisory lock a site's nodes take before writing a stream's latest rows (D-515).</summary>
    internal const string LockSql = "select pg_advisory_xact_lock(hashtext(current_schema()), hashtext(@key))";

    /// <summary>
    /// Takes the site-wide lock for a stream's latest-per-track writes: a transaction on a store connection holding
    /// <c>pg_advisory_xact_lock</c>. Disposing what is returned rolls the transaction back, which releases the lock, and
    /// returns the connection to its pool.
    /// </summary>
    /// <param name="store">The platform store's pool.</param>
    /// <param name="streamId">The stream.</param>
    /// <param name="cancellation">Cancellation.</param>
    /// <returns>What holds the lock.</returns>
    internal static async Task<IAsyncDisposable> LockAsync(NpgsqlDataSource store, string streamId, CancellationToken cancellation)
    {
        NpgsqlConnection connection = await store.OpenConnectionAsync(cancellation).ConfigureAwait(false);
        try
        {
            NpgsqlTransaction transaction = await connection.BeginTransactionAsync(cancellation).ConfigureAwait(false);
            await using NpgsqlCommand take = new(LockSql, connection, transaction);
            take.Parameters.AddWithValue("key", "stream-latest:" + streamId);
            await take.ExecuteNonQueryAsync(cancellation).ConfigureAwait(false);
            return new Held(connection, transaction);
        }
        catch
        {
            await connection.DisposeAsync().ConfigureAwait(false);
            throw;
        }
    }

    private sealed class Held(NpgsqlConnection connection, NpgsqlTransaction transaction) : IAsyncDisposable
    {
        public async ValueTask DisposeAsync()
        {
            try
            {
                await transaction.DisposeAsync().ConfigureAwait(false);
            }
            finally
            {
                await connection.DisposeAsync().ConfigureAwait(false);
            }
        }
    }

    /// <summary>The stream's values the layer has columns for, each as that column's type.</summary>
    private static Dictionary<string, object?> Columns(StreamFeature feature, LayerDescription described)
    {
        Dictionary<string, object?> values = new(StringComparer.Ordinal);
        foreach ((string name, object? value) in feature.Attributes)
        {
            FieldDescription? column = described.Fields.Where(f => string.Equals(f.Name, name, StringComparison.OrdinalIgnoreCase))
                .Select(f => (FieldDescription?)f).FirstOrDefault();
            if (column is not { } field || field.Maintained)
            {
                continue;
            }

            values[field.Name] = value is null ? null : AsColumn(value, field.Type);
        }

        return values;
    }

    private static object? AsColumn(object value, FieldType type) => type switch
    {
        FieldType.SmallInteger => System.Convert.ToInt16(value, CultureInfo.InvariantCulture),
        FieldType.Integer => System.Convert.ToInt32(value, CultureInfo.InvariantCulture),
        FieldType.BigInteger => System.Convert.ToInt64(value, CultureInfo.InvariantCulture),
        FieldType.Single => System.Convert.ToSingle(value, CultureInfo.InvariantCulture),
        FieldType.Double => System.Convert.ToDouble(value, CultureInfo.InvariantCulture),
        FieldType.Date => DateTimeOffset.FromUnixTimeMilliseconds(System.Convert.ToInt64(value, CultureInfo.InvariantCulture)).UtcDateTime,
        FieldType.Guid => Guid.Parse(System.Convert.ToString(value, CultureInfo.InvariantCulture)!.Trim('{', '}')),
        _ => System.Convert.ToString(value, CultureInfo.InvariantCulture),
    };

    /// <summary>The identity of the row whose track column holds <paramref name="track"/>, or null.</summary>
    private static async Task<long?> RowOfAsync(
        IFeatureSource source, LayerDescription described, FieldDescription trackColumn, string track, CancellationToken cancellation)
    {
        bool numeric = trackColumn.Type is FieldType.SmallInteger or FieldType.Integer or FieldType.BigInteger;
        string literal = numeric && long.TryParse(track, NumberStyles.Integer, CultureInfo.InvariantCulture, out long whole)
            ? whole.ToString(CultureInfo.InvariantCulture)
            : "'" + track.Replace("'", "''", StringComparison.Ordinal) + "'";
        Dictionary<string, FieldType> types = described.Fields.ToDictionary(f => f.Name, f => f.Type, StringComparer.Ordinal);
        if (!WhereClause.TryParse($"{trackColumn.Name} = {literal}", types.Keys.ToList(), Graticula.Catalog.LayerDefinition.Quote,
                out ParsedWhere where, out _, types))
        {
            return null;
        }

        await foreach (Feature row in source.ReadAsync(new FeatureQuery(1, includeGeometry: false, where: where), cancellation).ConfigureAwait(false))
        {
            return long.TryParse(row.Id, NumberStyles.Integer, CultureInfo.InvariantCulture, out long id) ? id : null;
        }

        return null;
    }

    [LoggerMessage(EventId = 2932, Level = LogLevel.Warning,
        Message = "Stream {Stream}'s latest observations were not written to its layer ({Reason}); its subscribers had them (ADR-324 §5.7).")]
    private static partial void NotWritten(ILogger logger, string stream, string reason);
}
