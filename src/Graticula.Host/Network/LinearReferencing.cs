using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Graticula.Features;
using Graticula.Geometries;
using Graticula.Linear;
using Graticula.Platform.Catalog;
using Graticula.Platform.Postgres;

namespace Graticula.Host.Network;

/// <summary>A linear referencing system in one version of its service.</summary>
/// <param name="Service">The service, its layers read in the version.</param>
/// <param name="VersionId">The version, or the service's own id for the default.</param>
/// <param name="Definition">Which layer is what.</param>
/// <param name="ChangedAt">When the description was written.</param>
internal sealed record LrsInVersion(PublishedService Service, Guid VersionId, LrsDefinition Definition, DateTimeOffset ChangedAt)
{
    /// <summary>Whether it is the default version.</summary>
    public bool IsDefault => VersionId == Service.Id;

    /// <summary>What the layers' shapes are kept in, one for all of them.</summary>
    public int Srid => Layer(Definition.CenterlineLayerId).Definition.Srid;

    /// <summary>A layer, in the version.</summary>
    /// <param name="id">Its number.</param>
    /// <returns>It.</returns>
    public PublishedLayer Layer(int id) => Service.LayerOrTable(id)
        ?? throw new UtilityRefusedException(409, $"The linear referencing system names layer {id}, which the service no longer has. Set the system up again.");
}

/// <summary>
/// The linear referencing systems of hosted services — ADR-378: their descriptions, and the operations and questions on their
/// routes and events.
/// </summary>
/// <remarks>
/// <b>An operation reads the routes it is about as it comes to them</b>, each once, and what it changed is written in one transaction
/// across the layers, or not at all.
/// </remarks>
internal sealed class LinearReferencing(ILrsStore store, UtilityNetworks rows, ServiceContexts contexts, SheetWriter sheets, IProjector projector, TimeProvider clock,
    SourceBreaker breaker)
{
    /// <summary>The most rows an operation has in hand at once.</summary>
    public const int MostRead = 500_000;

    private const int NamedAtOnce = 150;

    private static readonly TimeSpan DescriptionLife = TimeSpan.FromSeconds(5);

    private readonly ConcurrentDictionary<Guid, (DateTimeOffset At, LrsRecord? Record, LrsDefinition? Definition)> _known = new();
    private readonly ConcurrentDictionary<Guid, SemaphoreSlim> _gates = new();

    /// <summary>Who holds what, and what each person has set.</summary>
    public ILrsStore Store => store;

    /// <summary>A service's system, or null when it has none.</summary>
    /// <param name="serviceId">The service.</param>
    /// <param name="cancellation">Cancellation.</param>
    /// <returns>Its description and when it was written.</returns>
    public async Task<(LrsDefinition Definition, DateTimeOffset ChangedAt)?> FindAsync(Guid serviceId, CancellationToken cancellation)
    {
        DateTimeOffset now = clock.GetUtcNow();

        bool read = _known.TryGetValue(serviceId, out (DateTimeOffset At, LrsRecord? Record, LrsDefinition? Definition) known);

        // Not asked while the store is known to be away: each reading would wait out its own connection.
        if (!read || (now - known.At > DescriptionLife && !breaker.IsTripped(SourceBreaker.PlatformStore)))
        {
            try
            {
                LrsRecord? record = await store.FindAsync(serviceId, cancellation).ConfigureAwait(false);
                LrsDefinition? definition = record is null ? null
                    : known.Record?.Definition == record.Definition ? known.Definition : LrsDefinition.Read(record.Definition);
                known = (now, record, definition);
            }
            catch (Exception away) when (read && CatalogFallback.IsUnreachable(away))
            {
                // ADR-026: a public service is described while the store is away, by what was last read of it.
                breaker.Failed(SourceBreaker.PlatformStore, away);
                known.At = now;
            }

            _known[serviceId] = known;
        }

        return known is { Record: { } there, Definition: { } described } ? (described, there.ChangedAt) : null;
    }

    /// <summary>A service's system in the version its layers are read in.</summary>
    /// <param name="service">The service, as the request resolved it.</param>
    /// <param name="cancellation">Cancellation.</param>
    /// <returns>It, or null when the service has none.</returns>
    public async Task<LrsInVersion?> OfAsync(PublishedService service, CancellationToken cancellation)
    {
        ArgumentNullException.ThrowIfNull(service);
        return await FindAsync(service.Id, cancellation).ConfigureAwait(false) is { } found
            ? new LrsInVersion(service, service.LayersAndTables.Select(l => l.VersionId).FirstOrDefault(v => v is not null) ?? service.Id, found.Definition, found.ChangedAt)
            : null;
    }

    /// <summary>Writes a service's system.</summary>
    /// <param name="serviceId">The service.</param>
    /// <param name="definition">The description.</param>
    /// <param name="cancellation">Cancellation.</param>
    /// <returns>When it is written.</returns>
    public async Task SaveAsync(Guid serviceId, LrsDefinition definition, CancellationToken cancellation)
    {
        await store.SaveAsync(serviceId, definition.Write(), cancellation).ConfigureAwait(false);
        _known.TryRemove(serviceId, out _);
    }

    /// <summary>Forgets a service's system; its layers stay.</summary>
    /// <param name="serviceId">The service.</param>
    /// <param name="cancellation">Cancellation.</param>
    /// <returns>When it is gone.</returns>
    public async Task DeleteAsync(Guid serviceId, CancellationToken cancellation)
    {
        await store.DeleteAsync(serviceId, cancellation).ConfigureAwait(false);
        _known.TryRemove(serviceId, out _);
    }

    /// <summary>Lets go what a version's locks held it for: what was edited there is in the default version now.</summary>
    /// <param name="serviceId">The service.</param>
    /// <param name="versionId">The version.</param>
    /// <returns>When it is written.</returns>
    public async Task PostedAsync(Guid serviceId, Guid versionId)
    {
        if (await FindAsync(serviceId, CancellationToken.None).ConfigureAwait(false) is not null)
        {
            long[] held = [.. (await store.LocksAsync(serviceId, CancellationToken.None).ConfigureAwait(false)).Where(l => l.VersionId == versionId && l.Edited).Select(l => l.Id)];
            await store.MarkAsync(serviceId, held, false, CancellationToken.None).ConfigureAwait(false);
        }
    }

    /// <summary>The system's rows, read as they are asked for.</summary>
    /// <param name="lrs">The system.</param>
    /// <returns>An editor over nothing yet.</returns>
    public LrsEditor Open(LrsInVersion lrs)
    {
        int count = 0;
        return new LrsEditor(new LrsSheet(lrs.Definition, async (ask, cancellation) =>
        {
            List<SheetRow> found = [];
            PublishedLayer layer = lrs.Layer(ask.LayerId);
            (_, LayerDescription described) = await contexts.GetAsync(layer, cancellation).ConfigureAwait(false);
            string[] fields = await sheets.FieldsAsync(layer, cancellation).ConfigureAwait(false);

            // A layer the routes are only compared with may be kept in another coordinate system than theirs.
            bool elsewhere = !layer.IsTable && layer.Definition.Srid != lrs.Srid;
            Envelope? box = ask.Box is { } near && elsewhere
                ? await ImageServerEndpoints.ProjectEnvelopeAsync(near, lrs.Srid, layer.Definition.Srid, projector, cancellation).ConfigureAwait(false) : ask.Box;

            foreach (string? where in Conditions(described, ask))
            {
                await foreach (UtilityNetworks.Row row in rows.RowsAsync(layer, fields, cancellation, only: ask.ObjectIds?.ToArray(), srid: elsewhere ? lrs.Srid : null, box: box, where: where,
                    keep: GeometryOrdinates.Z | GeometryOrdinates.M).ConfigureAwait(false))
                {
                    if (row.GlobalId is not { } id || row.ObjectId == 0)
                    {
                        continue;
                    }

                    if (++count > MostRead)
                    {
                        throw new UtilityRefusedException(409,
                            $"This is about more than {MostRead:N0} features, which is the most that is worked on at once. Name fewer routes, and go part by part.");
                    }

                    found.Add(new SheetRow(ask.LayerId, row.ObjectId, id, row.Geometry is { IsEmpty: true } ? null : row.Geometry,
                        fields.Select(f => new KeyValuePair<string, object?>(f, row[f]))));
                }
            }

            return found;
        }));
    }

    /// <summary>What is asked, as conditions of the layer: one for every so many values.</summary>
    private static IEnumerable<string?> Conditions(LayerDescription described, LrsAsk ask)
    {
        List<string> all = [];

        if (ask.Network is { } network)
        {
            all.Add($"{LrsField.NetworkId} = {network.ToString(CultureInfo.InvariantCulture)}");
        }

        if (ask.Where is { } said)
        {
            all.Add($"({said})");
        }

        if (ask is not { Field: { } field, Values: { } values })
        {
            yield return all.Count == 0 ? null : string.Join(" AND ", all);
            yield break;
        }

        FieldType? type = described.Find(field)?.Type;

        if (type is null)
        {
            throw new UtilityRefusedException(409, $"A layer of the linear referencing system no longer has its field '{field}'. Set the system up again.");
        }

        foreach (string[] some in values.Chunk(NamedAtOnce))
        {
            IEnumerable<string> written = type switch
            {
                FieldType.Guid => some.Select(v => Guid.TryParse(v, out Guid id) ? $"'{id:D}'" : null).OfType<string>(),
                FieldType.Integer or FieldType.SmallInteger or FieldType.BigInteger or FieldType.Double or FieldType.Single =>
                    some.Where(v => double.TryParse(v, NumberStyles.Float, CultureInfo.InvariantCulture, out _)),
                _ => some.Select(v => "'" + v.Replace("'", "''", StringComparison.Ordinal) + "'"),
            };

            if (written.ToArray() is { Length: > 0 } list)
            {
                yield return string.Join(" AND ", [.. all, $"{field} IN ({string.Join(", ", list)})"]);
            }
        }
    }

    /// <summary>Does an operation, and writes what it changed.</summary>
    /// <typeparam name="T">What the operation answers.</typeparam>
    /// <param name="lrs">The system.</param>
    /// <param name="user">Who does it.</param>
    /// <param name="does">The operation.</param>
    /// <param name="notes">Where the changed features are noted.</param>
    /// <param name="cancellation">Cancellation.</param>
    /// <param name="writes">Whether what it changed is written; without it the operation is only tried.</param>
    /// <returns>Its answer, when it was written, and the object ids of new rows by their global ids.</returns>
    public async Task<(T Answer, DateTimeOffset Moment, IReadOnlyDictionary<Guid, long> Added)> EditAsync<T>(
        LrsInVersion lrs, string user, Func<LrsEditor, Task<T>> does, EditNotes? notes, CancellationToken cancellation, bool writes = true)
    {
        SemaphoreSlim gate = _gates.GetOrAdd(lrs.Service.Id, _ => new SemaphoreSlim(1, 1));
        await gate.WaitAsync(cancellation).ConfigureAwait(false);

        try
        {
            LrsEditor editor = Open(lrs);
            T answer = await does(editor).ConfigureAwait(false);
            IReadOnlyDictionary<Guid, long> added = new Dictionary<Guid, long>();

            if (writes)
            {
                string transaction = LrsSheet.NewId();
                DateTimeOffset now = clock.GetUtcNow();

                // Events follow what is in the log, when they are asked to. An edit that is to leave them alone is written too, and says so.
                foreach (RouteEdit edit in editor.Edits)
                {
                    editor.Sheet.Add(lrs.Definition.EditLogTableId, null, LrsEditLog.Row(edit, lrs.Definition, transaction, user, now));
                }

                added = await sheets.WriteAsync(editor.Sheet.Changed, lrs.Layer, notes, cancellation).ConfigureAwait(false);
            }

            return (answer, clock.GetUtcNow(), added);
        }
        finally
        {
            gate.Release();
        }
    }
}
