using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Graticula.Features;
using Graticula.Geometries;
using Graticula.Parcels;
using Graticula.Platform.Catalog;
using Microsoft.Extensions.Logging;

namespace Graticula.Host.Network;

/// <summary>What validating came to.</summary>
/// <param name="Moment">When.</param>
/// <param name="Rows">How many features were asked about.</param>
/// <param name="Seconds">How long it took.</param>
/// <param name="Errors">How many errors they have, those that were marked as exceptions not counted.</param>
/// <param name="Cleaned">How many errors are gone.</param>
/// <param name="Left">How many edited features are not validated yet.</param>
/// <param name="Area">The box of what was validated, or null when nothing was.</param>
internal sealed record ParcelValidation(DateTimeOffset Moment, int Rows, double Seconds, int Errors, int Cleaned, int Left, Envelope? Area);

/// <content>What was edited since it was validated, and validating it.</content>
internal sealed partial class ParcelFabrics
{
    /// <summary>The most errors one validation writes.</summary>
    public const int MostErrors = 100_000;

    /// <summary>The most dirty areas shown each by itself.</summary>
    public const int MostDirtyShown = 1_000;

    private const int MostHeld = 4;

    /// <summary>How many edited features are validated together.</summary>
    private const int Together = 4_000;

    /// <summary>An edit's stamp may be written a moment before its rows; a reading younger than this is read again.</summary>
    private static readonly TimeSpan Settled = TimeSpan.FromSeconds(3);

    private readonly ConcurrentDictionary<(Guid Service, Guid Version), (Guid Stamp, ParcelSnapshot Snapshot, long Used)> _held = new();
    private readonly ConcurrentDictionary<(Guid Service, Guid Version), (string Stamp, DateTimeOffset ReadAt, ParcelSnapshot Snapshot, long Used)> _present = new();
    private readonly ConcurrentDictionary<(Guid Service, Guid Version), string> _shown = new();
    private readonly ConcurrentDictionary<Guid, SemaphoreSlim> _drawing = new();
    private long _uses;

    private static (double XMin, double YMin, double XMax, double YMax)[] BoxesOf(ParcelDirty d) =>
        (d.Before, d.After) switch
        {
            ({ } before, { } after) => [before, after],
            ({ } before, null) => [before],
            (null, { } after) => [after],
            _ => [],
        };

    // ------------------------------------------------------------------------------------------------ what was validated, and what is there

    private async Task<(Guid Stamp, ParcelSnapshot Snapshot)?> HeldAsync(Guid service, Guid version, CancellationToken cancellation)
    {
        (Guid, Guid) key = (service, version);

        if (await store.StampAsync(service, version, cancellation).ConfigureAwait(false) is not { } stamp)
        {
            _held.TryRemove(key, out _);
            return null;
        }

        if (!_held.TryGetValue(key, out (Guid Stamp, ParcelSnapshot Snapshot, long Used) held) || held.Stamp != stamp)
        {
            if (await store.TopologyAsync(service, version, cancellation).ConfigureAwait(false) is not { } record)
            {
                return null;
            }

            held = (record.Stamp, ParcelSnapshot.Read(record.Body), 0);
        }

        Hold(key, held.Stamp, held.Snapshot);
        return (held.Stamp, held.Snapshot);
    }

    private void Hold((Guid, Guid) key, Guid stamp, ParcelSnapshot snapshot)
    {
        _held[key] = (stamp, snapshot, Interlocked.Increment(ref _uses));

        foreach ((Guid, Guid) old in _held.OrderByDescending(h => h.Value.Used).Skip(MostHeld).Select(h => h.Key).ToArray())
        {
            _held.TryRemove(old, out _);
        }
    }

    /// <summary>What was validated in a version, its own or else the default's, and whether it is its own.</summary>
    private async Task<(Guid? Stamp, ParcelSnapshot Snapshot, bool Own)> ValidatedAsync(FabricInVersion fabric, CancellationToken cancellation) =>
        await HeldAsync(fabric.Service.Id, fabric.VersionId, cancellation).ConfigureAwait(false) is { } own ? (own.Stamp, own.Snapshot, true)
        : !fabric.IsDefault && await HeldAsync(fabric.Service.Id, fabric.Service.Id, cancellation).ConfigureAwait(false) is { } inherited ? (inherited.Stamp, inherited.Snapshot, false)
        : (null, new ParcelSnapshot(), false);

    /// <summary>Marks every current feature of the fabric, as it is now.</summary>
    private async Task<ParcelSnapshot> ReadAsync(FabricInVersion fabric, CancellationToken cancellation)
    {
        ParcelSnapshot read = new();

        foreach (int id in fabric.Definition.FeatureLayers.Distinct())
        {
            await foreach (UtilityNetworks.Row row in rows.RowsAsync(fabric.Layer(id), [ParcelField.RetiredByRecord, ParcelField.IsRetired], cancellation).ConfigureAwait(false))
            {
                if (row.GlobalId is { } global)
                {
                    read.Put(new ParcelRow(id, row.ObjectId, global, row.Geometry, [new(ParcelField.RetiredByRecord, RetiredIn(row))]));
                }
            }
        }

        return read;
    }

    /// <summary>The fabric's marks as its layers are now, from the last reading where nothing was written since.</summary>
    /// <summary>
    /// What retired a feature, for the rules: its record, or its own id in place of one where only <c>IsRetired</c> says so — an
    /// edit through the feature service sets the flag by itself, and a historic parcel is not held against the current ones.
    /// </summary>
    private static object? RetiredIn(UtilityNetworks.Row row) => row[ParcelField.RetiredByRecord]
        ?? (row[ParcelField.IsRetired] is { } flag and not DBNull && Convert.ToInt32(flag, System.Globalization.CultureInfo.InvariantCulture) == 1
            ? row.GlobalId : null);

    private async Task<ParcelSnapshot> PresentAsync(FabricInVersion fabric, bool again, CancellationToken cancellation)
    {
        (Guid, Guid) key = (fabric.Service.Id, fabric.VersionId);
        PublishedLayer[] layers = [.. fabric.Definition.FeatureLayers.Distinct().Select(fabric.Layer)];
        DateTimeOffset? changed = fabric.IsDefault ? layers.Max(l => l.DataChangedAt) ?? DateTimeOffset.UnixEpoch : fabric.VersionModified;
        string stamp = $"{fabric.ChangedAt.UtcTicks}|{fabric.VersionModified?.UtcTicks}|{(fabric.IsDefault ? string.Join('|', layers.Select(l => $"{l.LayerIndex}:{l.DataChangedAt?.UtcTicks}")) : null)}";

        if (!again && _present.TryGetValue(key, out (string Stamp, DateTimeOffset ReadAt, ParcelSnapshot Snapshot, long Used) held)
            && held.Stamp == stamp && changed is { } at && held.ReadAt - at > Settled)
        {
            _present[key] = held with { Used = Interlocked.Increment(ref _uses) };
            return held.Snapshot;
        }

        DateTimeOffset now = clock.GetUtcNow();
        ParcelSnapshot read = await ReadAsync(fabric, cancellation).ConfigureAwait(false);
        _present[key] = (stamp, now, read, Interlocked.Increment(ref _uses));

        foreach ((Guid, Guid) old in _present.OrderByDescending(h => h.Value.Used).Skip(MostHeld).Select(h => h.Key).ToArray())
        {
            _present.TryRemove(old, out _);
        }

        return read;
    }

    private async Task<bool> KeepAsync(FabricInVersion fabric, ParcelSnapshot snapshot, DateTimeOffset moment, Guid? from, CancellationToken cancellation)
    {
        Guid stamp = Guid.NewGuid();

        if (!await store.SaveTopologyAsync(fabric.Service.Id, fabric.VersionId, new ParcelTopologyRecord(snapshot.Write(), moment, stamp), from, cancellation).ConfigureAwait(false))
        {
            return false;
        }

        Hold((fabric.Service.Id, fabric.VersionId), stamp, snapshot);
        return true;
    }

    // ------------------------------------------------------------------------------------------------ validating

    /// <summary>Asks the rules of what was edited, and of what lies at it.</summary>
    /// <param name="fabric">The fabric.</param>
    /// <param name="area">Only what was edited in this box; null for all.</param>
    /// <param name="notes">Where the written errors are noted.</param>
    /// <param name="cancellation">Cancellation.</param>
    /// <returns>What it came to.</returns>
    public Task<ParcelValidation> ValidateAsync(FabricInVersion fabric, Envelope? area, EditNotes? notes, CancellationToken cancellation) =>
        AloneAsync(fabric, async () =>
        {
            Stopwatch took = Stopwatch.StartNew();
            (Guid? stamp, ParcelSnapshot before, bool own) = await ValidatedAsync(fabric, cancellation).ConfigureAwait(false);
            ParcelSnapshot now = await PresentAsync(fabric, again: true, cancellation).ConfigureAwait(false);
            IReadOnlyList<ParcelDirty> dirty = before.Changed(now);
            ParcelDirty[] picked = [.. dirty.Where(d => area is not { } a || BoxesOf(d).Any(b => a.Intersects(new Envelope(b.XMin, b.YMin, b.XMax, b.YMax))))];
            HashSet<(int Layer, Guid Id)> tested = [];
            Dictionary<(ParcelRule, int, Guid, int, Guid?, Envelope), ParcelFault> faults = [];

            foreach (ParcelDirty[] some in Parts(picked))
            {
                foreach (ParcelFault fault in await CheckAsync(fabric, some, tested, cancellation).ConfigureAwait(false))
                {
                    faults.TryAdd((fault.Rule, fault.Row.LayerId, fault.Row.Id, fault.Other, fault.With?.Id, fault.Shape.Envelope), fault);

                    if (faults.Count > MostErrors)
                    {
                        throw new UtilityRefusedException(409,
                            $"There are more than {MostErrors:N0} errors, and none was written. The first: {fault.Message} {(fault.Rule is ParcelRule.AreaNoOverlap
                                ? "Check whether the same parcels are there twice, or validate a smaller area." : "Build the parcels first, or validate a smaller area.")}");
                    }
                }
            }

            DateTimeOffset moment = clock.GetUtcNow();
            (int errors, int cleaned) = picked.Length == 0 ? (0, 0)
                : await WriteFaultsAsync(fabric, faults.Values, id => tested.Contains(id) || !now.Has(id.Layer, id.Id), notes, cancellation).ConfigureAwait(false);

            if (picked.Length > 0 && !await KeepAsync(fabric, before.With(now, picked), moment, own ? stamp : null, cancellation).ConfigureAwait(false))
            {
                throw new UtilityRefusedException(409, "The fabric was validated by someone else meanwhile. Try again.");
            }

            await DrawAsync(fabric, dirty.Except(picked).ToArray(), notes, cancellation).ConfigureAwait(false);
            Envelope box = Envelope.Empty;

            foreach ((double x1, double y1, double x2, double y2) in picked.SelectMany(BoxesOf))
            {
                box = box.Union(new Envelope(x1, y1, x2, y2));
            }

            Validated(logger, fabric.Service.QualifiedName, tested.Count, faults.Count, took.ElapsedMilliseconds);
            return new ParcelValidation(moment, tested.Count, took.Elapsed.TotalSeconds, errors, cleaned, dirty.Count - picked.Length, box.IsEmpty ? null : box);
        }, cancellation);

    /// <summary>The edited features in parts that lie apart, so that a whole fabric is not in hand at once.</summary>
    private static IEnumerable<ParcelDirty[]> Parts(ParcelDirty[] all)
    {
        if (all.Length <= Together)
        {
            return all.Length == 0 ? [] : [all];
        }

        (double X, double Y) Middle(ParcelDirty d)
        {
            (double x1, double y1, double x2, double y2) = BoxesOf(d)[^1];
            return ((x1 + x2) / 2, (y1 + y2) / 2);
        }

        (ParcelDirty One, double X, double Y)[] placed = [.. all.Select(d => (d, Middle(d).X, Middle(d).Y))];
        bool wide = placed.Max(p => p.X) - placed.Min(p => p.X) > placed.Max(p => p.Y) - placed.Min(p => p.Y);
        ParcelDirty[] order = [.. placed.OrderBy(p => wide ? p.X : p.Y).ThenBy(p => p.One.Id).Select(p => p.One)];
        return Parts(order[..(order.Length / 2)]).Concat(Parts(order[(order.Length / 2)..]));
    }

    private async Task<IReadOnlyList<ParcelFault>> CheckAsync(
        FabricInVersion fabric, ParcelDirty[] some, HashSet<(int Layer, Guid Id)> tested, CancellationToken cancellation)
    {
        ParcelDefinition it = fabric.Definition;
        double near = it.Tolerance * 4;
        List<ParcelFault> all = [];
        BoxGrid boxes = new([.. some.SelectMany(BoxesOf).Select(b => new Envelope(b.XMin - near, b.YMin - near, b.XMax + near, b.YMax + near))]);

        async Task<List<ParcelRow>> InAsync(int layer, Envelope box)
        {
            List<ParcelRow> found = [];

            await foreach (UtilityNetworks.Row row in rows.RowsAsync(fabric.Layer(layer), [ParcelField.RetiredByRecord, ParcelField.IsRetired, ParcelField.IsSeed], cancellation, box: box).ConfigureAwait(false))
            {
                if (row.GlobalId is { } id && row.Geometry is { IsEmpty: false })
                {
                    ParcelRow one = new(layer, row.ObjectId, id, row.Geometry,
                        [new(ParcelField.RetiredByRecord, RetiredIn(row)), new(ParcelField.IsSeed, row[ParcelField.IsSeed])]);

                    if (one.IsCurrent)
                    {
                        found.Add(one);
                    }
                }
            }

            return found;
        }

        // The points by themselves, and then each type with the points at the ends of its lines.
        ParcelSheet points = new(it with { Types = [] });
        List<ParcelRow> corners = await InAsync(it.PointsLayerId, boxes.All).ConfigureAwait(false);
        HashSet<(int, Guid)> asked = [];

        foreach (ParcelRow point in corners)
        {
            points.Put(point);

            if (boxes.Touches(point.Shape!))
            {
                asked.Add((point.LayerId, point.Id));
            }
        }

        all.AddRange(ParcelTopology.Check(points, asked));
        tested.UnionWith(asked);

        foreach (ParcelType type in it.Types)
        {
            ParcelSheet sheet = new(it with { Types = [type] });
            HashSet<(int, Guid)> mine = [];
            Envelope reach = Envelope.Empty;

            foreach (int layer in (int[])[type.PolygonLayerId, type.LineLayerId])
            {
                foreach (ParcelRow row in await InAsync(layer, boxes.All).ConfigureAwait(false))
                {
                    sheet.Put(row);

                    // A district around an edit is not at it: a rule about a parcel is about its boundary.
                    if (boxes.Touches(row.Shape!))
                    {
                        mine.Add((layer, row.Id));
                        reach = reach.Union(row.Shape!.Envelope);
                    }
                }
            }

            if (mine.Count == 0)
            {
                continue;
            }

            reach = reach.Expand(near);

            if (!boxes.All.Contains(reach))
            {
                foreach (int layer in (int[])[type.PolygonLayerId, type.LineLayerId])
                {
                    foreach (ParcelRow row in await InAsync(layer, reach).ConfigureAwait(false))
                    {
                        sheet.Put(row);
                    }
                }
            }

            BoxGrid ends = new([.. mine.Where(m => m.Item1 == type.LineLayerId).Select(m => ParcelMeasures.Run(sheet.Find(m.Item1, m.Item2)!.Shape)).OfType<XySequence>()
                .SelectMany(r => (int[])[0, r.Count - 1], (r, i) => new Envelope(r.X(i) - near, r.Y(i) - near, r.X(i) + near, r.Y(i) + near))]);

            foreach (ParcelRow point in ends.All.IsEmpty ? [] : boxes.All.Contains(ends.All) ? corners : await InAsync(it.PointsLayerId, ends.All).ConfigureAwait(false))
            {
                if (ends.Touches(point.Shape!))
                {
                    sheet.Put(point);
                }
            }

            all.AddRange(ParcelTopology.Check(sheet, mine));
            tested.UnionWith(mine);
        }

        return all;
    }

    /// <summary>Boxes found by where they are.</summary>
    private sealed class BoxGrid
    {
        private readonly Dictionary<(int, int), List<Envelope>> _cells = [];
        private readonly double _wide, _high;
        private readonly int _side;

        public BoxGrid(Envelope[] boxes)
        {
            foreach (Envelope b in boxes)
            {
                All = All.Union(b);
            }

            _side = Math.Clamp((int)Math.Sqrt(boxes.Length), 1, 64);
            (_wide, _high) = (Math.Max(All.Width / _side, 1e-12), Math.Max(All.Height / _side, 1e-12));

            foreach (Envelope b in boxes)
            {
                foreach ((int, int) cell in Cells(b))
                {
                    if (!_cells.TryGetValue(cell, out List<Envelope>? here))
                    {
                        _cells[cell] = here = [];
                    }

                    here.Add(b);
                }
            }
        }

        /// <summary>The box around them all.</summary>
        public Envelope All { get; } = Envelope.Empty;

        private IEnumerable<(int, int)> Cells(Envelope b)
        {
            int At(double v, double from, double size) => (int)Math.Clamp((v - from) / size, 0, _side - 1);

            for (int i = At(b.MinX, All.MinX, _wide); i <= At(b.MaxX, All.MinX, _wide); i++)
            {
                for (int j = At(b.MinY, All.MinY, _high); j <= At(b.MaxY, All.MinY, _high); j++)
                {
                    yield return (i, j);
                }
            }
        }

        private bool Meets(Envelope b) => b.Intersects(All) && Cells(b).Any(c => _cells.TryGetValue(c, out List<Envelope>? here) && here.Any(h => h.Intersects(b)));

        /// <summary>Whether a shape's point, line or boundary comes to one of the boxes.</summary>
        public bool Touches(Geometry shape)
        {
            if (All.IsEmpty || !shape.Envelope.Intersects(All))
            {
                return false;
            }

            if (shape is Point)
            {
                return Meets(shape.Envelope);
            }

            IEnumerable<XySequence> runs = shape is LineString or MultiLineString
                ? ParcelMeasures.Run(shape) is { } run ? [run] : [] : ParcelMeasures.Rings(shape).Select(r => r.Coordinates);

            foreach (XySequence s in runs)
            {
                for (int i = 1; i < s.Count; i++)
                {
                    if (Meets(new Envelope(Math.Min(s.X(i - 1), s.X(i)), Math.Min(s.Y(i - 1), s.Y(i)), Math.Max(s.X(i - 1), s.X(i)), Math.Max(s.Y(i - 1), s.Y(i)))))
                    {
                        return true;
                    }
                }
            }

            return false;
        }
    }

    // ------------------------------------------------------------------------------------------------ errors and dirty areas

    private static readonly string[] ErrorFields = ["originguid", "origin", "destination", "destinationobjectid", "ruletype", "isexception"];

    /// <summary>Takes away the errors that were asked about again and are not there any more, and writes the new ones.</summary>
    private async Task<(int Errors, int Cleaned)> WriteFaultsAsync(
        FabricInVersion fabric, IEnumerable<ParcelFault> faults, Func<(int Layer, Guid Id), bool> settled, EditNotes? notes, CancellationToken cancellation)
    {
        ParcelDefinition it = fabric.Definition;
        Dictionary<int, (List<FeatureAdd> Adds, List<FeatureUpdate> Updates, List<long> Deletes)> edits = [];
        ILookup<int, ParcelFault> layers = faults.ToLookup(f => f.Shape switch
        {
            Point or MultiPoint => it.PointErrorsLayerId,
            LineString or MultiLineString => it.LineErrorsLayerId,
            _ => it.PolygonErrorsLayerId,
        });
        (int errors, int cleaned) = (0, 0);
        double same = it.Tolerance;

        foreach (int id in (int[])[it.PointErrorsLayerId, it.LineErrorsLayerId, it.PolygonErrorsLayerId])
        {
            edits[id] = ([], [], []);
            Dictionary<(int, int, Guid, int, long), List<(long ObjectId, Envelope At, bool Exception)>> there = [];

            await foreach (UtilityNetworks.Row row in rows.RowsAsync(fabric.Layer(id), ErrorFields, cancellation).ConfigureAwait(false))
            {
                (int layer, Guid origin) = (UtilityNetworks.Whole(row["origin"]), UtilityNetworks.AsGuid(row["originguid"]) ?? Guid.Empty);

                if (settled((layer, origin)))
                {
                    (int, int, Guid, int, long) key = (UtilityNetworks.Whole(row["ruletype"]), layer, origin, UtilityNetworks.Whole(row["destination"]),
                        UtilityNetworks.Whole(row["destinationobjectid"]));

                    if (!there.TryGetValue(key, out List<(long, Envelope, bool)>? here))
                    {
                        there[key] = here = [];
                    }

                    here.Add((row.ObjectId, row.Geometry?.Envelope ?? Envelope.Empty, UtilityNetworks.Whole(row["isexception"]) != 0));
                }
            }

            foreach (ParcelFault fault in layers[id])
            {
                Envelope at = fault.Shape.Envelope;

                // An error that is where it was is the same one, and stays an exception if somebody made it one.
                if (there.TryGetValue(((int)fault.Rule, fault.Row.LayerId, fault.Row.Id, fault.Other, fault.With?.ObjectId ?? 0), out List<(long ObjectId, Envelope At, bool Exception)>? here)
                    && here.FindIndex(h => Math.Abs(h.At.MinX - at.MinX) <= same && Math.Abs(h.At.MinY - at.MinY) <= same
                        && Math.Abs(h.At.MaxX - at.MaxX) <= same && Math.Abs(h.At.MaxY - at.MaxY) <= same) is >= 0 and int kept)
                {
                    errors += here[kept].Exception ? 0 : 1;
                    here.RemoveAt(kept);
                    continue;
                }

                errors++;
                edits[id].Adds.Add(new FeatureAdd(new Dictionary<string, object?>(StringComparer.OrdinalIgnoreCase)
                {
                    [GlobalIds.Column] = Guid.NewGuid(), ["originobjectclassname"] = fabric.Layer(fault.Row.LayerId).DisplayName, ["originobjectid"] = fault.Row.ObjectId,
                    ["destinationobjectclassname"] = fault.With is { } with ? fabric.Layer(with.LayerId).DisplayName : fault.Other == 0 ? null : fabric.Layer(fault.Other).DisplayName,
                    ["destinationobjectid"] = fault.With?.ObjectId, ["destinationguid"] = fault.With?.Id,
                    ["ruletype"] = (int)fault.Rule, ["ruledescription"] = fault.Message, ["isexception"] = 0, ["origin"] = fault.Row.LayerId,
                    ["originguid"] = fault.Row.Id, ["destination"] = fault.Other,
                }, fault.Shape is LineString line ? new MultiLineString([line]) : fault.Shape));
            }

            long[] gone = [.. there.Values.SelectMany(h => h).Select(h => h.ObjectId)];
            edits[id].Deletes.AddRange(gone);
            cleaned += gone.Length;
        }

        await sheets.TogetherAsync(edits, fabric.Layer, notes, cancellation).ConfigureAwait(false);
        return (errors, cleaned);
    }

    /// <summary>Makes the dirty areas layer show what is not validated now.</summary>
    /// <param name="fabric">The fabric.</param>
    /// <param name="cancellation">Cancellation.</param>
    /// <returns>How many features were edited since.</returns>
    public async Task<int> ShowDirtyAsync(FabricInVersion fabric, CancellationToken cancellation)
    {
        (_, ParcelSnapshot before, _) = await ValidatedAsync(fabric, cancellation).ConfigureAwait(false);
        IReadOnlyList<ParcelDirty> dirty = before.Changed(await PresentAsync(fabric, again: false, cancellation).ConfigureAwait(false));
        await DrawAsync(fabric, dirty, null, cancellation).ConfigureAwait(false);
        return dirty.Count;
    }

    private async Task DrawAsync(FabricInVersion fabric, IReadOnlyList<ParcelDirty> dirty, EditNotes? notes, CancellationToken cancellation)
    {
        (Guid, Guid) key = (fabric.Service.Id, fabric.VersionId);
        long mark = 0;

        foreach (ParcelDirty one in dirty)
        {
            mark = unchecked(mark + one.GetHashCode());
        }

        string shown = string.Create(CultureInfo.InvariantCulture, $"{dirty.Count}|{mark}");

        if (_shown.TryGetValue(key, out string? last) && last == shown)
        {
            return;
        }

        // Two maps that ask at once would each write what is dirty.
        SemaphoreSlim gate = _drawing.GetOrAdd(fabric.Service.Id, _ => new SemaphoreSlim(1, 1));
        await gate.WaitAsync(cancellation).ConfigureAwait(false);

        try
        {
            if (_shown.TryGetValue(key, out last) && last == shown)
            {
                return;
            }

            int id = fabric.Definition.DirtyAreasLayerId;
            (List<FeatureAdd> Adds, List<FeatureUpdate> Updates, List<long> Deletes) edits = ([], [], []);

            await foreach (UtilityNetworks.Row row in rows.RowsAsync(fabric.Layer(id), [], cancellation, shapes: false).ConfigureAwait(false))
            {
                edits.Deletes.Add(row.ObjectId);
            }

            double wide = Math.Max(fabric.Definition.Tolerance * 10, 1e-9);
            DateTimeOffset now = clock.GetUtcNow();

            // One area for all when they are many: a map of a hundred thousand boxes says no more than one.
            foreach ((int Layer, Guid Id, Envelope Box) one in dirty.Count > MostDirtyShown
                ? [(0, Guid.Empty, Around(dirty))] : dirty.Select(d => (d.LayerId, d.Id, Around([d]))))
            {
                Envelope b = one.Box.Expand(wide);
                edits.Adds.Add(new FeatureAdd(new Dictionary<string, object?>(StringComparer.OrdinalIgnoreCase)
                {
                    [GlobalIds.Column] = Guid.NewGuid(), ["origin"] = one.Layer == 0 ? null : one.Layer, ["originguid"] = one.Id == Guid.Empty ? null : one.Id, ["creationdate"] = now,
                }, new MultiPolygon([new Polygon(new LinearRing(XySequence.Wrap([b.MinX, b.MinY, b.MaxX, b.MinY, b.MaxX, b.MaxY, b.MinX, b.MaxY, b.MinX, b.MinY])))])));
            }

            await sheets.TogetherAsync(new() { [id] = edits }, fabric.Layer, notes, cancellation).ConfigureAwait(false);
            _shown[key] = shown;
        }
        finally
        {
            gate.Release();
        }
    }

    private static Envelope Around(IEnumerable<ParcelDirty> some)
    {
        Envelope box = Envelope.Empty;

        foreach ((double x1, double y1, double x2, double y2) in some.SelectMany(BoxesOf))
        {
            box = box.Union(new Envelope(x1, y1, x2, y2));
        }

        return box;
    }

    // ------------------------------------------------------------------------------------------------ versions

    /// <summary>A new version begins as the fabric was validated in the default.</summary>
    /// <param name="serviceId">The service.</param>
    /// <param name="version">The version.</param>
    /// <param name="cancellation">Cancellation.</param>
    /// <returns>When it is written.</returns>
    public async Task BeginAsync(Guid serviceId, Guid version, CancellationToken cancellation)
    {
        if (await FindAsync(serviceId, cancellation).ConfigureAwait(false) is not null
            && await store.TopologyAsync(serviceId, serviceId, cancellation).ConfigureAwait(false) is { } record)
        {
            await store.SaveTopologyAsync(serviceId, version, record with { Stamp = Guid.NewGuid() }, null, cancellation).ConfigureAwait(false);
        }
    }

    /// <summary>Takes what one version has validated into another that took its rows, in a reconcile or a post.</summary>
    /// <param name="into">The fabric that took the rows.</param>
    /// <param name="from">Which version they came from.</param>
    /// <param name="cancellation">Cancellation.</param>
    /// <returns>When it is done.</returns>
    public Task AdoptAsync(FabricInVersion into, Guid from, CancellationToken cancellation) => AloneAsync(into, async () =>
    {
        ParcelSnapshot now = await PresentAsync(into, again: true, cancellation).ConfigureAwait(false);
        (Guid? stamp, ParcelSnapshot mine, bool own) = await ValidatedAsync(into, cancellation).ConfigureAwait(false);

        if (await HeldAsync(into.Service.Id, from, cancellation).ConfigureAwait(false) is { } theirs && mine.Known(now, theirs.Snapshot) is { Count: > 0 } known
            && await KeepAsync(into, mine.With(now, known), clock.GetUtcNow(), own ? stamp : null, cancellation).ConfigureAwait(false))
        {
            mine = mine.With(now, known);
        }

        // The rows of the dirty areas layer came along with the others.
        _shown.TryRemove((into.Service.Id, into.VersionId), out _);
        await DrawAsync(into, mine.Changed(now), null, cancellation).ConfigureAwait(false);
        return true;
    }, cancellation);

    /// <summary>Forgets what was validated in a version that is deleted.</summary>
    /// <param name="serviceId">The service.</param>
    /// <param name="version">The version.</param>
    /// <returns>When it is gone.</returns>
    public async Task EndAsync(Guid serviceId, Guid version)
    {
        await store.DeleteTopologyAsync(serviceId, version, CancellationToken.None).ConfigureAwait(false);
        _held.TryRemove((serviceId, version), out _);
        _present.TryRemove((serviceId, version), out _);
        _shown.TryRemove((serviceId, version), out _);
    }

    /// <summary>Whether the edits a layer is asked for are ones the fabric keeps to itself.</summary>
    /// <param name="layer">The layer.</param>
    /// <param name="cancellation">Cancellation.</param>
    /// <returns>Whether it is a layer the server alone writes, and whether it is one of errors, which may be marked as exceptions.</returns>
    public async Task<(bool Ours, bool Errors)> KeptAsync(PublishedLayer layer, CancellationToken cancellation)
    {
        ArgumentNullException.ThrowIfNull(layer);
        return await FindAsync(layer.ServiceId, cancellation).ConfigureAwait(false) is { } found && found.Definition.WrittenByServer.Contains(layer.LayerIndex)
            ? (true, layer.LayerIndex != found.Definition.DirtyAreasLayerId) : (false, false);
    }

    [LoggerMessage(EventId = 2797, Level = LogLevel.Information, Message = "Parcel fabric of {Service} validated: {Rows} features, {Errors} errors, in {Ms} ms.")]
    private static partial void Validated(ILogger logger, string service, int rows, int errors, long ms);
}
