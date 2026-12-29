using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Graticula.Features;
using Graticula.Geometries;
using Graticula.Platform.Catalog;

namespace Graticula.Host.Network;

/// <summary>
/// Reads and writes the rows an operation over several layers works on — a parcel fabric's (ADR-371) and a linear referencing
/// system's (ADR-378): what was done to them is written in one transaction, or not at all.
/// </summary>
internal sealed class SheetWriter(ServiceContexts contexts, LayerConnections connections)
{
    /// <summary>The fields a feature's values are in: not its ids, and not who edited it and when, which the edit writes itself.</summary>
    /// <param name="layer">The layer.</param>
    /// <param name="cancellation">Cancellation.</param>
    /// <returns>Their names.</returns>
    public async Task<string[]> FieldsAsync(PublishedLayer layer, CancellationToken cancellation)
    {
        (_, LayerDescription described) = await contexts.GetAsync(layer, cancellation).ConfigureAwait(false);
        HashSet<string?> apart = new(StringComparer.OrdinalIgnoreCase)
        {
            layer.Definition.IdentityColumn, GlobalIds.FieldOf(described.Fields), layer.Definition.GeometryColumn, described.Tracking.Creator, described.Tracking.Created,
            described.Tracking.Editor, described.Tracking.Edited,
        };
        return [.. described.Fields.Select(f => f.Name).Where(f => !apart.Contains(f))];
    }

    /// <summary>Writes what was done to some rows, all of it or nothing.</summary>
    /// <param name="rows">The rows, the unchanged ones too.</param>
    /// <param name="layerOf">A layer by its number, in the version that is edited.</param>
    /// <param name="notes">Where the changed features are noted.</param>
    /// <param name="cancellation">Cancellation.</param>
    /// <returns>The object ids the new rows got, by their global ids.</returns>
    public async Task<IReadOnlyDictionary<Guid, long>> WriteAsync(IEnumerable<SheetRow> rows, Func<int, PublishedLayer> layerOf, EditNotes? notes, CancellationToken cancellation)
    {
        Dictionary<int, (List<FeatureAdd> Adds, List<FeatureUpdate> Updates, List<long> Deletes)> edits = [];
        Dictionary<int, List<Guid>> made = [];

        foreach (SheetRow row in rows)
        {
            if (!edits.TryGetValue(row.LayerId, out var layer))
            {
                edits[row.LayerId] = layer = ([], [], []);
            }

            if (row.IsNew)
            {
                if (!row.IsGone)
                {
                    (made.TryGetValue(row.LayerId, out List<Guid>? there) ? there : made[row.LayerId] = []).Add(row.Id);
                    layer.Adds.Add(new FeatureAdd(new Dictionary<string, object?>(row.Values, StringComparer.OrdinalIgnoreCase) { [GlobalIds.Column] = row.Id }, row.Shape));
                }
            }
            else if (row.IsGone)
            {
                layer.Deletes.Add(row.ObjectId);
            }
            else if (row.Written.Count > 0 || row.Reshaped)
            {
                // An update without a shape leaves the shape as it is; a row that has none any more gets an empty one.
                layer.Updates.Add(new FeatureUpdate(row.ObjectId, row.Written.ToDictionary(f => f, f => row[f], StringComparer.OrdinalIgnoreCase),
                    row.Reshaped ? row.Shape ?? Empty(layerOf(row.LayerId)) : null));
            }
        }

        IReadOnlyDictionary<int, IReadOnlyList<long>> added = await TogetherAsync(edits, layerOf, notes, cancellation).ConfigureAwait(false);
        return made.Where(m => added.ContainsKey(m.Key)).SelectMany(m => m.Value.Zip(added[m.Key])).ToDictionary(p => p.First, p => p.Second);
    }

    /// <summary>Writes edits of several layers, all of them or nothing.</summary>
    /// <param name="edits">What to add, change and take away, by the number of the layer.</param>
    /// <param name="layerOf">A layer by its number, in the version that is edited.</param>
    /// <param name="notes">Where the changed features are noted.</param>
    /// <param name="cancellation">Cancellation.</param>
    /// <returns>The object ids of what was added, by layer and in its order.</returns>
    public async Task<IReadOnlyDictionary<int, IReadOnlyList<long>>> TogetherAsync(
        Dictionary<int, (List<FeatureAdd> Adds, List<FeatureUpdate> Updates, List<long> Deletes)> edits, Func<int, PublishedLayer> layerOf, EditNotes? notes,
        CancellationToken cancellation)
    {
        List<LayerConnections.LayerEdit> all = [];

        foreach ((int id, (List<FeatureAdd> adds, List<FeatureUpdate> updates, List<long> deletes)) in edits.OrderBy(e => e.Key)
            .Where(e => e.Value.Adds.Count + e.Value.Updates.Count + e.Value.Deletes.Count > 0))
        {
            PublishedLayer layer = layerOf(id);
            (_, LayerDescription described) = await contexts.GetAsync(layer, cancellation).ConfigureAwait(false);
            Dictionary<string, FieldDescription> has = described.Fields.ToDictionary(f => f.Name, StringComparer.OrdinalIgnoreCase);

            // A copied feature brings the values of the layer it is copied from, and this one may lack some of its fields.
            Dictionary<string, object?> Known(IReadOnlyDictionary<string, object?> values) =>
                values.Where(v => has.ContainsKey(v.Key)).ToDictionary(v => has[v.Key].Name, v => As(has[v.Key], v.Value));

            // An operation counts with heights and measures, and holds a shape as the layer does.
            Geometry? Fitted(Geometry? shape) => shape is null ? null : Ordinates.Fit(shape, described.StoredOrdinates);

            all.Add(new LayerConnections.LayerEdit(layer, described, new EditBatch(
                [.. adds.Select(a => a with { Attributes = Known(a.Attributes), Geometry = Fitted(a.Geometry) })],
                [.. updates.Select(u => u with { Attributes = Known(u.Attributes), Geometry = Fitted(u.Geometry) }).Where(u => u.Attributes.Count > 0 || u.Geometry is not null)], deletes,
                KeepsGlobalIds: adds.Count > 0, Editor: Providers.PostGis.ReaderSession.Name)));
        }

        if (all.Count == 0)
        {
            return new Dictionary<int, IReadOnlyList<long>>();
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

        return all.Select((edit, i) => (edit.Layer.LayerIndex, Added: (IReadOnlyList<long>)[.. outcomes[i].Adds.Select(a => a.Identity)])).ToDictionary(a => a.LayerIndex, a => a.Added);
    }

    /// <summary>No shape, as a layer of a kind holds it.</summary>
    private static Geometry? Empty(PublishedLayer layer) => layer.GeometryType switch
    {
        GeometryKind.Polygon or GeometryKind.MultiPolygon => new MultiPolygon([]),
        GeometryKind.LineString or GeometryKind.MultiLineString => new MultiLineString([]),
        GeometryKind.Point or GeometryKind.MultiPoint => new MultiPoint([]),
        _ => null,
    };

    /// <summary>A value as its field takes it: an operation counts in numbers that have a fraction, and keeps ids as text.</summary>
    private static object? As(FieldDescription field, object? value) => (field.Type, value) switch
    {
        (FieldType.Integer or FieldType.SmallInteger or FieldType.BigInteger, double number) => (long)Math.Round(number),
        (FieldType.Guid, string text) => Guid.TryParse(text, out Guid id) ? id : null,
        (FieldType.Text, Guid id) => id.ToString("B").ToUpperInvariant(),
        _ => value,
    };
}
