using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Graticula.Features;
using Graticula.Geometries;
using Graticula.Parcels;
using Graticula.Platform.Catalog;
using Microsoft.Extensions.Logging;

namespace Graticula.Host.Network;

/// <summary>A parcel fabric in one version of its service.</summary>
/// <param name="Service">The service, its layers read in the version.</param>
/// <param name="VersionId">The version, or the service's own id for the default.</param>
/// <param name="Definition">Which layer is what.</param>
/// <param name="ChangedAt">When the description was written.</param>
internal sealed record FabricInVersion(PublishedService Service, Guid VersionId, ParcelDefinition Definition, DateTimeOffset ChangedAt)
{
    /// <summary>When a named version was last edited; without it the version's rows are read at each question.</summary>
    public DateTimeOffset? VersionModified { get; init; }

    /// <summary>Whether it is the default version.</summary>
    public bool IsDefault => VersionId == Service.Id;

    /// <summary>What the layers' shapes are kept in, one for all of them.</summary>
    public int Srid => Layer(Definition.PointsLayerId).Definition.Srid;

    /// <summary>A layer of the fabric, in the version.</summary>
    /// <param name="id">Its number.</param>
    /// <returns>It.</returns>
    public PublishedLayer Layer(int id) => Service.LayerOrTable(id)
        ?? throw new UtilityRefusedException(409, $"The parcel fabric names layer {id}, which the service no longer has. Set the fabric up again.");
}

/// <summary>What of a fabric an operation has to see.</summary>
internal sealed record ParcelReach
{
    /// <summary>The features it is about.</summary>
    public IReadOnlyCollection<ParcelRef> Features { get; init; } = [];

    /// <summary>The records it names.</summary>
    public IReadOnlyCollection<Guid> Records { get; init; } = [];

    /// <summary>The records whose features it is about.</summary>
    public IReadOnlyCollection<Guid> Whose { get; init; } = [];

    /// <summary>The box it is about.</summary>
    public (double XMin, double YMin, double XMax, double YMax)? Extent { get; init; }

    /// <summary>Whether it is about the whole fabric.</summary>
    public bool All { get; init; }

    /// <summary>Whether the records it touches are counted and drawn again after it.</summary>
    public bool Counts { get; init; } = true;

    /// <summary>Whether it writes a new adjustment, in place of the last.</summary>
    public bool Adjusts { get; init; }

    /// <summary>Whether it moves the fabric to the last adjustment.</summary>
    public bool Applies { get; init; }
}

/// <summary>
/// The parcel fabrics of hosted services — ADR-371: their descriptions, the operations on their parcels, and what of them has
/// been validated.
/// </summary>
/// <remarks>
/// <b>An operation reads the ground it is about and not the fabric</b>: the features it names, all that meets their box, and all
/// that meets those. What it changed is written in one transaction across the layers, or not at all.
/// </remarks>
internal sealed partial class ParcelFabrics(
    IParcelFabricStore store, UtilityNetworks rows, ServiceContexts contexts, LayerConnections connections, IProjector projector, TimeProvider clock,
    ILogger<ParcelFabrics> logger)
{
    /// <summary>The number the fabric's own document has: no layer can take it.</summary>
    public const int FabricLayerId = 500_000;

    /// <summary>The most features an operation has in hand at once.</summary>
    public const int MostRead = 300_000;

    private const int NamedAtOnce = 150;

    private static readonly TimeSpan DescriptionLife = TimeSpan.FromSeconds(5);

    private readonly ConcurrentDictionary<Guid, (DateTimeOffset At, ParcelFabricRecord? Record, ParcelDefinition? Definition)> _known = new();
    private readonly ConcurrentDictionary<Guid, SemaphoreSlim> _gates = new();

    // ------------------------------------------------------------------------------------------------ the description

    /// <summary>A service's fabric, or null when it has none.</summary>
    /// <param name="serviceId">The service.</param>
    /// <param name="cancellation">Cancellation.</param>
    /// <returns>Its description and when it was written.</returns>
    public async Task<(ParcelDefinition Definition, DateTimeOffset ChangedAt)?> FindAsync(Guid serviceId, CancellationToken cancellation)
    {
        DateTimeOffset now = clock.GetUtcNow();

        if (!_known.TryGetValue(serviceId, out (DateTimeOffset At, ParcelFabricRecord? Record, ParcelDefinition? Definition) known)
            || now - known.At > DescriptionLife)
        {
            ParcelFabricRecord? record = await store.FindAsync(serviceId, cancellation).ConfigureAwait(false);
            ParcelDefinition? definition = record is null ? null
                : known.Record?.Definition == record.Definition ? known.Definition : ParcelDefinition.Read(record.Definition);
            _known[serviceId] = known = (now, record, definition);
        }

        return known is { Record: { } there, Definition: { } read } ? (read, there.ChangedAt) : null;
    }

    /// <summary>A service's fabric in the version its layers are read in.</summary>
    /// <param name="service">The service, as the request resolved it.</param>
    /// <param name="cancellation">Cancellation.</param>
    /// <returns>It, or null when the service has none.</returns>
    public async Task<FabricInVersion?> OfAsync(PublishedService service, CancellationToken cancellation)
    {
        ArgumentNullException.ThrowIfNull(service);
        return await FindAsync(service.Id, cancellation).ConfigureAwait(false) is { } found
            ? new FabricInVersion(service, service.LayersAndTables.Select(l => l.VersionId).FirstOrDefault(v => v is not null) ?? service.Id, found.Definition, found.ChangedAt)
            : null;
    }

    /// <summary>Writes a service's fabric. What was validated of it stays.</summary>
    /// <param name="serviceId">The service.</param>
    /// <param name="definition">The description.</param>
    /// <param name="cancellation">Cancellation.</param>
    /// <returns>When it is written.</returns>
    public async Task SaveAsync(Guid serviceId, ParcelDefinition definition, CancellationToken cancellation)
    {
        await store.SaveAsync(serviceId, definition.Write(), cancellation).ConfigureAwait(false);
        Forget(serviceId);
    }

    /// <summary>Forgets a service's fabric; its layers stay.</summary>
    /// <param name="serviceId">The service.</param>
    /// <param name="cancellation">Cancellation.</param>
    /// <returns>When it is gone.</returns>
    public async Task DeleteAsync(Guid serviceId, CancellationToken cancellation)
    {
        await store.DeleteAsync(serviceId, cancellation).ConfigureAwait(false);
        Forget(serviceId);
    }

    private void Forget(Guid serviceId)
    {
        _known.TryRemove(serviceId, out _);

        foreach ((Guid Service, Guid Version) key in _held.Keys.Concat(_present.Keys).Concat(_shown.Keys).Where(k => k.Service == serviceId).Distinct())
        {
            _held.TryRemove(key, out _);
            _present.TryRemove(key, out _);
            _shown.TryRemove(key, out _);
        }
    }

    // ------------------------------------------------------------------------------------------------ operations

    /// <summary>Holds what is done to one fabric apart from anything else done to it by this server.</summary>
    private async Task<T> AloneAsync<T>(FabricInVersion fabric, Func<Task<T>> work, CancellationToken cancellation)
    {
        SemaphoreSlim gate = _gates.GetOrAdd(fabric.Service.Id, _ => new SemaphoreSlim(1, 1));
        await gate.WaitAsync(cancellation).ConfigureAwait(false);

        try
        {
            return await work().ConfigureAwait(false);
        }
        finally
        {
            gate.Release();
        }
    }

    /// <summary>Does an operation on the part of the fabric it is about, and writes what it changed.</summary>
    /// <typeparam name="T">What the operation answers.</typeparam>
    /// <param name="fabric">The fabric.</param>
    /// <param name="reach">What of it the operation has to see.</param>
    /// <param name="does">The operation.</param>
    /// <param name="notes">Where the changed features are noted.</param>
    /// <param name="cancellation">Cancellation.</param>
    /// <param name="writes">Whether what it changed is written; without it the operation is only tried.</param>
    /// <returns>Its answer, and when it was written.</returns>
    public Task<(T Answer, DateTimeOffset Moment)> EditAsync<T>(
        FabricInVersion fabric, ParcelReach reach, Func<ParcelEditor, Task<T>> does, EditNotes? notes, CancellationToken cancellation, bool writes = true) =>
        AloneAsync(fabric, async () =>
        {
            ParcelSheet sheet = new(fabric.Definition);
            await FillAsync(fabric, sheet, reach, cancellation).ConfigureAwait(false);
            ParcelEditor editor = new(sheet);
            T answer = await does(editor).ConfigureAwait(false);

            foreach (Guid record in reach.Counts ? editor.TouchedRecords.ToArray() : [])
            {
                await RecordAsync(fabric, sheet, record, cancellation).ConfigureAwait(false);
                editor.Refresh(record, MostJoined);
            }

            if (writes)
            {
                await WriteAsync(fabric, sheet, notes, cancellation).ConfigureAwait(false);
            }

            return (answer, clock.GetUtcNow());
        }, cancellation);

    /// <summary>The most parcels whose shapes are joined into their record's.</summary>
    internal const int MostJoined = 2_000;

    private async Task FillAsync(FabricInVersion fabric, ParcelSheet sheet, ParcelReach reach, CancellationToken cancellation)
    {
        ParcelDefinition it = fabric.Definition;

        if (reach.Adjusts || reach.Applies)
        {
            foreach (int layer in reach.Applies ? (int[])[it.AdjustmentPointsLayerId] : [it.AdjustmentPointsLayerId, it.AdjustmentLinesLayerId, it.AdjustmentVectorsLayerId])
            {
                await PutAsync(fabric, sheet, layer, null, null, cancellation, shapes: reach.Applies).ConfigureAwait(false);
            }
        }

        if (reach.Adjusts)
        {
            // Lines are measured at the height of their record.
            await PutAsync(fabric, sheet, it.RecordsLayerId, null, null, cancellation, shapes: false).ConfigureAwait(false);
        }

        await NamedAsync(fabric, sheet, it.RecordsLayerId, [.. reach.Records.Concat(reach.Whose).Distinct()], cancellation).ConfigureAwait(false);

        if (reach.All)
        {
            foreach (int layer in it.FeatureLayers.Distinct())
            {
                await PutAsync(fabric, sheet, layer, null, null, cancellation).ConfigureAwait(false);
            }

            return;
        }

        foreach (IGrouping<int, ParcelRef> layer in reach.Features.GroupBy(f => f.LayerId).Where(l => it.FeatureLayers.Contains(l.Key)))
        {
            await NamedAsync(fabric, sheet, layer.Key, [.. layer.Select(f => f.Id).Distinct()], cancellation).ConfigureAwait(false);
        }

        foreach (Guid record in reach.Whose)
        {
            foreach (int layer in it.FeatureLayers.Distinct())
            {
                await PutAsync(fabric, sheet, layer, null, OfRecord(record), cancellation).ConfigureAwait(false);
            }
        }

        double near = it.Tolerance * 4;
        HashSet<int> asked = [.. sheet.All.Select(r => r.LayerId)];
        Envelope first = Boxes(sheet.All, near).Union(reach.Extent is { } e ? new Envelope(e.XMin, e.YMin, e.XMax, e.YMax) : Envelope.Empty);

        if (reach.Applies)
        {
            // A point is moved from where it is, which is not where the adjustment has it.
            await NamedAsync(fabric, sheet, it.PointsLayerId, [.. sheet.Of(it.AdjustmentPointsLayerId).Select(r => r.IdIn("PointID")).OfType<Guid>().Distinct()], cancellation)
                .ConfigureAwait(false);
            first = Boxes(sheet.All, near);
        }

        if (first.IsEmpty)
        {
            return;
        }

        await AroundAsync(fabric, sheet, first, cancellation).ConfigureAwait(false);

        // What meets the ground of the operation reaches past it, and has corners and neighbours there; a district that lies
        // over it reaches past everything, and takes part only where it is what is asked about.
        Envelope second = Boxes(sheet.All.Where(r => asked.Contains(r.LayerId) || it.Types.All(t => !t.Administrative || (t.PolygonLayerId != r.LayerId && t.LineLayerId != r.LayerId))), near)
            .Union(first);

        if (second != first)
        {
            await AroundAsync(fabric, sheet, second, cancellation).ConfigureAwait(false);
        }
    }

    private static Envelope Boxes(IEnumerable<ParcelRow> all, double wider)
    {
        Envelope box = Envelope.Empty;

        foreach (ParcelRow row in all)
        {
            if (ParcelMeasures.Box(row.Shape) is { } b)
            {
                box = box.Union(new Envelope(b.XMin - wider, b.YMin - wider, b.XMax + wider, b.YMax + wider));
            }
        }

        return box;
    }

    private async Task AroundAsync(FabricInVersion fabric, ParcelSheet sheet, Envelope box, CancellationToken cancellation)
    {
        foreach (int layer in fabric.Definition.FeatureLayers.Distinct())
        {
            await PutAsync(fabric, sheet, layer, box, null, cancellation).ConfigureAwait(false);
        }
    }

    private static string OfRecord(Guid record) =>
        $"{ParcelField.CreatedByRecord} = '{record:D}' OR {ParcelField.RetiredByRecord} = '{record:D}'";

    /// <summary>A record with every parcel it made or retired and its connections, for its shape and its counts.</summary>
    private async Task RecordAsync(FabricInVersion fabric, ParcelSheet sheet, Guid record, CancellationToken cancellation)
    {
        ParcelDefinition it = fabric.Definition;
        await NamedAsync(fabric, sheet, it.RecordsLayerId, [record], cancellation).ConfigureAwait(false);
        Dictionary<int, List<long>> there = [];

        foreach (int layer in it.Types.Select(t => t.PolygonLayerId))
        {
            there[layer] = [];

            await foreach (UtilityNetworks.Row row in rows.RowsAsync(fabric.Layer(layer), [], cancellation, shapes: false, where: OfRecord(record)).ConfigureAwait(false))
            {
                there[layer].Add(row.ObjectId);
            }
        }

        // Where the shapes are not joined they are not read: a record of a whole county's first import has every parcel of it.
        bool shapes = there.Sum(l => l.Value.Count) <= MostJoined;

        foreach (int layer in there.Keys.Where(l => there[l].Count > 0))
        {
            await PutAsync(fabric, sheet, layer, null, OfRecord(record), cancellation, shapes, bounded: false).ConfigureAwait(false);
        }

        await PutAsync(fabric, sheet, it.ConnectionsLayerId, null, OfRecord(record), cancellation, bounded: false).ConfigureAwait(false);
    }

    private async Task NamedAsync(FabricInVersion fabric, ParcelSheet sheet, int layer, IReadOnlyList<Guid> ids, CancellationToken cancellation)
    {
        foreach (Guid[] some in ids.Where(id => sheet.Find(layer, id) is null).Chunk(NamedAtOnce))
        {
            await PutAsync(fabric, sheet, layer, null, $"{GlobalIds.Column} IN ({string.Join(", ", some.Select(id => $"'{id:D}'"))})", cancellation).ConfigureAwait(false);
        }
    }

    private async Task PutAsync(
        FabricInVersion fabric, ParcelSheet sheet, int layerId, Envelope? box, string? where, CancellationToken cancellation, bool shapes = true, bool bounded = true)
    {
        PublishedLayer layer = fabric.Layer(layerId);
        string[] fields = await FieldsAsync(layer, cancellation).ConfigureAwait(false);
        int count = sheet.All.Count();

        await foreach (UtilityNetworks.Row row in rows.RowsAsync(layer, fields, cancellation, shapes: shapes, box: box, where: where).ConfigureAwait(false))
        {
            if (row.GlobalId is not { } id || row.ObjectId == 0)
            {
                continue;
            }

            sheet.Put(new ParcelRow(layerId, row.ObjectId, id, row.Geometry is { IsEmpty: true } ? null : row.Geometry,
                fields.Select(f => new KeyValuePair<string, object?>(f, row[f]))));

            if (bounded && ++count > MostRead)
            {
                throw new UtilityRefusedException(409,
                    $"This is about more than {MostRead:N0} features, which is the most that is worked on at once. Name fewer parcels, or a smaller extent, and go part by part.");
            }
        }
    }

    /// <summary>The fields a feature's values are in: not its ids, and not who edited it and when, which the edit writes itself.</summary>
    private async Task<string[]> FieldsAsync(PublishedLayer layer, CancellationToken cancellation)
    {
        (_, LayerDescription described) = await contexts.GetAsync(layer, cancellation).ConfigureAwait(false);
        HashSet<string?> apart = new(StringComparer.OrdinalIgnoreCase)
        {
            layer.Definition.IdentityColumn, GlobalIds.FieldOf(described.Fields), layer.Definition.GeometryColumn, described.Tracking.Creator, described.Tracking.Created,
            described.Tracking.Editor, described.Tracking.Edited,
        };
        return [.. described.Fields.Select(f => f.Name).Where(f => !apart.Contains(f))];
    }

    // ------------------------------------------------------------------------------------------------ writing

    /// <summary>Writes what was done to a sheet, all of it or nothing.</summary>
    private async Task WriteAsync(FabricInVersion fabric, ParcelSheet sheet, EditNotes? notes, CancellationToken cancellation)
    {
        Dictionary<int, (List<FeatureAdd> Adds, List<FeatureUpdate> Updates, List<long> Deletes)> edits = [];

        foreach (ParcelRow row in sheet.All)
        {
            if (!edits.TryGetValue(row.LayerId, out var layer))
            {
                edits[row.LayerId] = layer = ([], [], []);
            }

            if (row.IsNew)
            {
                if (!row.IsGone)
                {
                    layer.Adds.Add(new FeatureAdd(new Dictionary<string, object?>(row.Values, StringComparer.OrdinalIgnoreCase) { [GlobalIds.Column] = row.Id }, row.Shape));
                }
            }
            else if (row.IsGone)
            {
                layer.Deletes.Add(row.ObjectId);
            }
            else if (row.Written.Count > 0 || row.Reshaped)
            {
                // An update without a shape leaves the shape as it is; a record that has no parcels any more has an empty one.
                layer.Updates.Add(new FeatureUpdate(row.ObjectId, row.Written.ToDictionary(f => f, f => row[f], StringComparer.OrdinalIgnoreCase),
                    row.Reshaped ? row.Shape ?? new MultiPolygon([]) : null));
            }
        }

        await TogetherAsync(fabric, edits, notes, cancellation).ConfigureAwait(false);
    }

    private async Task TogetherAsync(
        FabricInVersion fabric, Dictionary<int, (List<FeatureAdd> Adds, List<FeatureUpdate> Updates, List<long> Deletes)> edits, EditNotes? notes,
        CancellationToken cancellation)
    {
        List<LayerConnections.LayerEdit> all = [];

        foreach ((int id, (List<FeatureAdd> adds, List<FeatureUpdate> updates, List<long> deletes)) in edits.OrderBy(e => e.Key)
            .Where(e => e.Value.Adds.Count + e.Value.Updates.Count + e.Value.Deletes.Count > 0))
        {
            PublishedLayer layer = fabric.Layer(id);
            (_, LayerDescription described) = await contexts.GetAsync(layer, cancellation).ConfigureAwait(false);
            Dictionary<string, FieldDescription> has = described.Fields.ToDictionary(f => f.Name, StringComparer.OrdinalIgnoreCase);

            // A copied feature brings the values of the layer it is copied from, and this one may lack some of its fields.
            Dictionary<string, object?> Known(IReadOnlyDictionary<string, object?> values) =>
                values.Where(v => has.ContainsKey(v.Key)).ToDictionary(v => has[v.Key].Name, v => As(has[v.Key], v.Value));

            all.Add(new LayerConnections.LayerEdit(layer, described, new EditBatch(
                [.. adds.Select(a => a with { Attributes = Known(a.Attributes) })],
                [.. updates.Select(u => u with { Attributes = Known(u.Attributes) }).Where(u => u.Attributes.Count > 0 || u.Geometry is not null)], deletes,
                KeepsGlobalIds: adds.Count > 0)));
        }

        if (all.Count == 0)
        {
            return;
        }

        foreach (LayerConnections.LayerEdit edit in notes is null ? [] : all)
        {
            await notes!.BeforeAsync(edit.Layer, [.. edit.Batch.Updates.Select(u => u.Identity)], edit.Batch.Deletes).ConfigureAwait(false);
        }

        IReadOnlyList<EditOutcome> outcomes = await connections.ApplyTogetherAsync(all, cancellation).ConfigureAwait(false);

        for (int i = 0; i < all.Count; i++)
        {
            if (outcomes[i].Adds.Concat(outcomes[i].Updates).Concat(outcomes[i].Deletes).Where(r => !r.Succeeded).Select(r => r.Error ?? "it was refused").FirstOrDefault() is { } why)
            {
                throw new UtilityRefusedException(409, $"Nothing was changed: '{all[i].Layer.DisplayName}' could not be written. {why}");
            }
        }

        for (int i = 0; i < all.Count && notes is not null; i++)
        {
            await notes.AfterAsync(all[i].Layer, [.. outcomes[i].Adds.Select(a => a.Identity)], [.. all[i].Batch.Updates.Select(u => u.Identity)]).ConfigureAwait(false);
        }
    }

    /// <summary>A value as a field of whole numbers takes it: an operation counts in numbers that have a fraction.</summary>
    private static object? As(FieldDescription field, object? value) =>
        field.Type is FieldType.Integer or FieldType.SmallInteger or FieldType.BigInteger && value is double number ? (long)Math.Round(number) : value;

    // ------------------------------------------------------------------------------------------------ where the plane is on the earth

    /// <summary>Where each of some places is on the earth, how much longer a metre is in the plane there, and where its north points.</summary>
    /// <param name="fabric">The fabric.</param>
    /// <param name="places">The places.</param>
    /// <param name="cancellation">Cancellation.</param>
    /// <returns>For each.</returns>
    /// <remarks>
    /// The scale and the convergence are measured and not taken from a formula of each projection: a hundred metres north and
    /// east of the place are projected beside it. That says as well whether the projection keeps angles; in one that does not,
    /// a bearing measured on the ground is not one in the plane.
    /// </remarks>
    public async Task<IReadOnlyList<ParcelGround>> GroundAsync(
        FabricInVersion fabric, IReadOnlyList<(double X, double Y)> places, CancellationToken cancellation)
    {
        const double Away = 100;
        const double A = 6_378_137, E2 = 0.00669437999014;
        double step = Away / fabric.Definition.MetresPerUnit;
        Geometry[] asked = [.. places.SelectMany(p => (Geometry[])[new Point(p.X, p.Y), new Point(p.X, p.Y + step), new Point(p.X + step, p.Y)])];
        IReadOnlyList<Geometry> there = (await projector.ProjectAsync(asked, fabric.Srid, 4326, cancellation).ConfigureAwait(false)).Projected;
        ParcelGround[] ground = new ParcelGround[places.Count];

        for (int i = 0; i < ground.Length; i++)
        {
            if (there[i * 3] is not Point at || there[(i * 3) + 1] is not Point north || there[(i * 3) + 2] is not Point east)
            {
                throw new UtilityRefusedException(409, $"The point at {places[i].X:0.###}, {places[i].Y:0.###} is outside the area of the layers' coordinate system.");
            }

            double latitude = at.Y * Math.PI / 180, w = 1 - (E2 * Math.Pow(Math.Sin(latitude), 2));
            double along = A * (1 - E2) / Math.Pow(w, 1.5), across = A / Math.Sqrt(w) * Math.Cos(latitude);

            (double E, double N) To(Point p) => ((p.X - at.X) * Math.PI / 180 * across, (p.Y - at.Y) * Math.PI / 180 * along);

            (double E, double N) up = To(north), right = To(east);
            double tall = Away / Math.Sqrt((up.E * up.E) + (up.N * up.N)), wide = Away / Math.Sqrt((right.E * right.E) + (right.N * right.N));

            if (!(Math.Abs((tall / wide) - 1) < 0.0005))
            {
                throw new UtilityRefusedException(409,
                    "An adjustment needs a coordinate system that keeps angles and is made for the area, such as a national grid, a state plane or a UTM zone. "
                    + "That of these layers does not: a metre north and a metre east differ in it.");
            }

            ground[i] = new ParcelGround(at.X, at.Y, (tall + wide) / 2, Math.Atan2(up.E, up.N) * 180 / Math.PI);
        }

        return ground;
    }
}
