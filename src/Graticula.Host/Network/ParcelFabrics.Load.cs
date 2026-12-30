using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text.Json.Nodes;
using System.Threading;
using System.Threading.Tasks;
using Graticula.Features;
using Graticula.Geometries;
using Graticula.Parcels;
using Graticula.Platform.Catalog;
using Microsoft.Extensions.Logging;

namespace Graticula.Host.Network;

/// <summary>Polygons that are being made parcels of a fabric.</summary>
/// <param name="polygonLayerId">The kind of parcel, by the layer of its polygons.</param>
/// <param name="record">What the record that makes them is called.</param>
internal sealed class ParcelLoad(int polygonLayerId, string record)
{
    private volatile bool _stopped;

    /// <summary>The kind of parcel, by the layer of its polygons.</summary>
    public int PolygonLayerId => polygonLayerId;

    /// <summary>What the record that makes them is called.</summary>
    public string Record => record;

    /// <summary>The layer they are copied from; null for the polygons of the kind that no record made.</summary>
    public PublishedLayer? From { get; init; }

    /// <summary>The field with their names.</summary>
    public string? NameField { get; init; }

    /// <summary>The field with their stated areas.</summary>
    public string? AreaField { get; init; }

    /// <summary>The unit of those.</summary>
    public int? AreaUnit { get; init; }

    /// <summary>The id of the record.</summary>
    public Guid RecordId { get; } = Guid.NewGuid();

    /// <summary><c>copying</c>, <c>building</c>, <c>done</c>, <c>stopped</c> or <c>failed</c>.</summary>
    public string Status { get; set; } = "copying";

    /// <summary>How many parcels there are, once that is known.</summary>
    public long Total { get; set; }

    /// <summary>How many the present step has done.</summary>
    public long Done { get; set; }

    /// <summary>How many of the features had no shape to make a parcel of.</summary>
    public long Skipped { get; set; }

    /// <summary>Why it failed.</summary>
    public string? Message { get; set; }

    /// <summary>When it ended, or null while it goes on.</summary>
    public DateTimeOffset? EndedAt { get; set; }

    /// <summary>Whether it goes on.</summary>
    public bool Running => Status is "copying" or "building" or "undoing";

    /// <summary>Asked to stop.</summary>
    public bool Stopping => _stopped;

    /// <summary>Asks it to stop; what it did is taken back.</summary>
    public void Stop() => _stopped = true;

    /// <summary>Between two steps: goes on, or does not.</summary>
    public void Heed()
    {
        if (_stopped)
        {
            throw new OperationCanceledException("The load was stopped.");
        }
    }

    /// <summary>How far it is.</summary>
    /// <returns>The JSON.</returns>
    public JsonObject Say() => new()
    {
        ["status"] = Status, ["polygonLayerId"] = PolygonLayerId, ["record"] = Record, ["recordId"] = RecordId.ToString("D", CultureInfo.InvariantCulture),
        ["total"] = Total, ["done"] = Done, ["skipped"] = Skipped, ["message"] = Message, ["endedAt"] = EndedAt?.ToUnixTimeMilliseconds(),
    };
}

internal sealed partial class ParcelFabrics
{
    /// <summary>The most parcels whose lines and corners are made in one transaction of a load.</summary>
    private const int BuiltAtOnce = 400;

    private const int CopiedAtOnce = 1_000;

    private readonly ConcurrentDictionary<Guid, ParcelLoad> _loads = new();

    /// <summary>The load of a service that goes on, or the last.</summary>
    /// <param name="serviceId">The service.</param>
    /// <returns>It, or null.</returns>
    public ParcelLoad? LoadOf(Guid serviceId) => _loads.GetValueOrDefault(serviceId);

    /// <summary>Forgets a service's last load, unless it goes on.</summary>
    /// <param name="serviceId">The service.</param>
    public void ForgetLoad(Guid serviceId)
    {
        if (_loads.TryGetValue(serviceId, out ParcelLoad? last) && !last.Running)
        {
            _loads.TryRemove(new KeyValuePair<Guid, ParcelLoad>(serviceId, last));
        }
    }

    /// <summary>How many parcels of a kind there are, and how many of them no record made.</summary>
    /// <param name="fabric">The fabric.</param>
    /// <param name="layerId">The layer of the kind's polygons.</param>
    /// <param name="cancellation">Cancellation.</param>
    /// <returns>Both.</returns>
    public async Task<(long All, long Loose)> CountAsync(FabricInVersion fabric, int layerId, CancellationToken cancellation)
    {
        (IFeatureSource source, LayerDescription described) = await contexts.GetAsync(fabric.Layer(layerId), cancellation).ConfigureAwait(false);
        long all = await source.CountAsync(new FeatureQuery(1), cancellation).ConfigureAwait(false);
        return (all, all == 0 ? 0 : await source.CountAsync(new FeatureQuery(1, where: UtilityNetworks.Where(described, Loose)), cancellation).ConfigureAwait(false));
    }

    private const string Loose = $"{ParcelField.CreatedByRecord} IS NULL";

    /// <summary>Begins to make parcels, unless the fabric has a load that goes on.</summary>
    /// <param name="fabric">The fabric, in the default version.</param>
    /// <param name="load">What is loaded.</param>
    /// <returns>Whether it began.</returns>
    /// <remarks>
    /// <b>It goes on after the request that asked for it</b>: a county is minutes of work, and nobody holds a page open for that.
    /// The parcels are copied under one new record, and their lines and corners are made part by part, each part in a
    /// transaction of its own. A load that fails or is stopped takes back everything of its record.
    /// </remarks>
    public bool StartLoad(FabricInVersion fabric, ParcelLoad load)
    {
        ArgumentNullException.ThrowIfNull(fabric);
        ArgumentNullException.ThrowIfNull(load);
        Guid service = fabric.Service.Id;

        if (_loads.TryGetValue(service, out ParcelLoad? last) ? last.Running || !_loads.TryUpdate(service, load, last) : !_loads.TryAdd(service, load))
        {
            return false;
        }

        _ = Task.Run(() => LoadAsync(fabric, load));
        return true;
    }

    private async Task LoadAsync(FabricInVersion fabric, ParcelLoad load)
    {
        try
        {
            await CopyAsync(fabric, load, CancellationToken.None).ConfigureAwait(false);
            load.EndedAt = clock.GetUtcNow();
            load.Status = "done";
        }
#pragma warning disable CA1031 // whatever stops a load, what it did is taken back and the reason is said
        catch (Exception e)
#pragma warning restore CA1031
        {
            bool stopped = e is OperationCanceledException && load.Stopping;

            if (!stopped)
            {
                LoadFailed(logger, e, fabric.Service.QualifiedName);
            }

            load.Status = "undoing";
            string? left = null;

            try
            {
                await UndoAsync(fabric, load).ConfigureAwait(false);
            }
#pragma warning disable CA1031
            catch (Exception again)
#pragma warning restore CA1031
            {
                LoadFailed(logger, again, fabric.Service.QualifiedName);
                left = $" Some of its parcels are still there, under the record '{load.Record}'.";
            }

            load.Message = (stopped ? null : e is UtilityRefusedException or ParcelException ? e.Message : "The server could not finish it. The reason is in its log.") + left;
            load.Message = load.Message.Length == 0 ? null : load.Message;
            load.EndedAt = clock.GetUtcNow();
            load.Status = stopped ? "stopped" : "failed";
        }
    }

    private async Task CopyAsync(FabricInVersion fabric, ParcelLoad load, CancellationToken cancellation)
    {
        ParcelDefinition it = fabric.Definition;
        List<(Guid Id, Envelope Box)> all = [];
        Envelope extent = Envelope.Empty;

        void Note(Guid id, Geometry shape)
        {
            if (ParcelMeasures.Box(shape) is { } b)
            {
                Envelope box = new(b.XMin, b.YMin, b.XMax, b.YMax);
                all.Add((id, box));
                extent = extent.Union(box);
            }
        }

        Dictionary<string, object?> made = new(StringComparer.OrdinalIgnoreCase)
        {
            [GlobalIds.Column] = load.RecordId, [ParcelField.Name] = load.Record, ["RecordedDate"] = clock.GetUtcNow(),
        };
        await AloneAsync(fabric, async () =>
        {
            await sheets.TogetherAsync(new() { [it.RecordsLayerId] = ([new FeatureAdd(made, new MultiPolygon([]))], [], []) }, fabric.Layer, null, cancellation).ConfigureAwait(false);
            return true;
        }, cancellation).ConfigureAwait(false);

        List<FeatureAdd> adds = [];
        List<FeatureUpdate> updates = [];

        async Task FlushAsync()
        {
            load.Heed();

            if (adds.Count + updates.Count == 0)
            {
                return;
            }

            await AloneAsync(fabric, async () =>
            {
                await sheets.TogetherAsync(new() { [load.PolygonLayerId] = ([.. adds], [.. updates], []) }, fabric.Layer, null, cancellation).ConfigureAwait(false);
                return true;
            }, cancellation).ConfigureAwait(false);
            load.Done += adds.Count + updates.Count;
            adds.Clear();
            updates.Clear();
        }

        if (load.From is { } from)
        {
            (IFeatureSource source, _) = await contexts.GetAsync(from, cancellation).ConfigureAwait(false);
            load.Total = await source.CountAsync(new FeatureQuery(1), cancellation).ConfigureAwait(false);

            await foreach (Feature feature in FeaturesAsync(from, fabric.Srid, [load.NameField, load.AreaField], cancellation).ConfigureAwait(false))
            {
                if ((feature.Geometry switch { Polygon p => new MultiPolygon([p]), MultiPolygon m => m, _ => null }) is not { IsEmpty: false } shape)
                {
                    load.Skipped++;
                    continue;
                }

                Guid id = Guid.NewGuid();
                Dictionary<string, object?> values = new(StringComparer.OrdinalIgnoreCase)
                {
                    [GlobalIds.Column] = id, [ParcelField.CreatedByRecord] = load.RecordId, [ParcelField.IsSeed] = 0, [ParcelField.IsRetired] = 0,
                };
                int at = 0;

                if (load.NameField is not null)
                {
                    values[ParcelField.Name] = Convert.ToString(feature[at++], CultureInfo.InvariantCulture) is { Length: > 0 } name ? name[..Math.Min(name.Length, 255)] : null;
                }

                if (load.AreaField is not null && feature[at] is { } area)
                {
                    values[ParcelField.StatedArea] = Convert.ToDouble(area, CultureInfo.InvariantCulture);
                    values[ParcelField.StatedAreaUnit] = load.AreaUnit ?? 109404;
                }

                adds.Add(new FeatureAdd(values, shape));
                Note(id, shape);

                if (adds.Count >= CopiedAtOnce)
                {
                    await FlushAsync().ConfigureAwait(false);
                }
            }
        }
        else
        {
            load.Total = (await CountAsync(fabric, load.PolygonLayerId, cancellation).ConfigureAwait(false)).Loose;
            List<UtilityNetworks.Row> loose = [];

            await foreach (UtilityNetworks.Row row in rows.RowsAsync(fabric.Layer(load.PolygonLayerId), [], cancellation, where: Loose).ConfigureAwait(false))
            {
                loose.Add(row);
            }

            foreach (UtilityNetworks.Row row in loose)
            {
                if (row.GlobalId is not { } id || row.Geometry is not { IsEmpty: false } shape)
                {
                    load.Skipped++;
                    continue;
                }

                updates.Add(new FeatureUpdate(row.ObjectId,
                    new Dictionary<string, object?> { [ParcelField.CreatedByRecord] = load.RecordId, [ParcelField.IsSeed] = 0, [ParcelField.IsRetired] = 0 }, null));
                Note(id, shape);

                if (updates.Count >= CopiedAtOnce)
                {
                    await FlushAsync().ConfigureAwait(false);
                }
            }
        }

        await FlushAsync().ConfigureAwait(false);

        if (all.Count == 0)
        {
            throw new UtilityRefusedException(409, "There are no polygons to make parcels of.");
        }

        (load.Status, load.Total, load.Done) = ("building", all.Count, 0);

        foreach (Guid[] part in Near([.. all]))
        {
            load.Heed();
            HashSet<Guid> these = [.. part];
            await EditAsync(fabric, new ParcelReach { Features = [.. part.Select(id => new ParcelRef(load.PolygonLayerId, id))], Records = [load.RecordId], Counts = false },
                editor => Task.FromResult(editor.Build(load.RecordId, only: these)), null, cancellation).ConfigureAwait(false);
            load.Done += part.Length;
        }

        // Past the number whose shapes are joined, a record keeps the box of its parcels: it is found on the map by that.
        await EditAsync(fabric, new ParcelReach { Records = [load.RecordId] }, editor =>
        {
            editor.Recount(load.RecordId, Box(extent));
            return Task.FromResult(true);
        }, null, cancellation).ConfigureAwait(false);
    }

    private static MultiPolygon Box(Envelope box) => new([new Polygon(new LinearRing(XySequence.Wrap(
        [box.MinX, box.MinY, box.MaxX, box.MinY, box.MaxX, box.MaxY, box.MinX, box.MaxY, box.MinX, box.MinY])))]);

    /// <summary>Parcels in parts of neighbours, so that a part is read with little of what is around it.</summary>
    private static IEnumerable<Guid[]> Near((Guid Id, Envelope Box)[] all)
    {
        if (all.Length <= BuiltAtOnce)
        {
            yield return [.. all.Select(a => a.Id)];
            yield break;
        }

        Envelope box = all.Aggregate(Envelope.Empty, (b, a) => b.Union(a.Box));
        (Guid Id, Envelope Box)[] sorted = box.MaxX - box.MinX > box.MaxY - box.MinY
            ? [.. all.OrderBy(a => a.Box.MinX + a.Box.MaxX)] : [.. all.OrderBy(a => a.Box.MinY + a.Box.MaxY)];

        foreach (Guid[] part in Near(sorted[..(sorted.Length / 2)]).Concat(Near(sorted[(sorted.Length / 2)..])))
        {
            yield return part;
        }
    }

    /// <summary>The features of any layer in the fabric's coordinates, whether or not the layer has GlobalIDs.</summary>
    private async IAsyncEnumerable<Feature> FeaturesAsync(
        PublishedLayer layer, int srid, string?[] fields, [System.Runtime.CompilerServices.EnumeratorCancellation] CancellationToken cancellation)
    {
        (IFeatureSource source, _) = await contexts.GetAsync(layer, cancellation).ConfigureAwait(false);
        int page = FeatureQuery.MaximumLimit;

        for (int offset = 0; ; offset += page)
        {
            int count = 0;

            await foreach (Feature feature in source.ReadAsync(new FeatureQuery(page, fields: [.. fields.OfType<string>()], offset: offset,
                orderBy: [new Graticula.Features.SortKey(layer.Definition.IdentityColumn, false)], outSrid: srid), cancellation).ConfigureAwait(false))
            {
                count++;
                yield return feature;
            }

            if (count < page)
            {
                yield break;
            }
        }
    }

    /// <summary>Takes back what a load did: everything its record made.</summary>
    private async Task UndoAsync(FabricInVersion fabric, ParcelLoad load)
    {
        ParcelDefinition it = fabric.Definition;

        foreach (int layer in it.FeatureLayers.Distinct().Append(it.RecordsLayerId))
        {
            List<long> theirs = [];

            await foreach (UtilityNetworks.Row row in rows.RowsAsync(fabric.Layer(layer), [], CancellationToken.None, shapes: false,
                where: layer == it.RecordsLayerId ? $"{GlobalIds.Column} = '{load.RecordId:D}'" : $"{ParcelField.CreatedByRecord} = '{load.RecordId:D}'").ConfigureAwait(false))
            {
                theirs.Add(row.ObjectId);
            }

            foreach (long[] some in theirs.Chunk(CopiedAtOnce))
            {
                // The polygons were there before a load that only gave them a record.
                bool stay = load.From is null && layer == load.PolygonLayerId;
                List<FeatureUpdate> loose = stay
                    ? [.. some.Select(id => new FeatureUpdate(id, new Dictionary<string, object?> { [ParcelField.CreatedByRecord] = null }, null))] : [];
                await AloneAsync(fabric, async () =>
                {
                    await sheets.TogetherAsync(new() { [layer] = ([], loose, stay ? [] : [.. some]) }, fabric.Layer, null, CancellationToken.None).ConfigureAwait(false);
                    return true;
                }, CancellationToken.None).ConfigureAwait(false);
            }
        }
    }

    [LoggerMessage(EventId = 2798, Level = LogLevel.Error, Message = "Loading parcels into '{Service}' failed.")]
    private static partial void LoadFailed(ILogger logger, Exception exception, string service);
}
