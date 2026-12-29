using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Graticula.Features;
using Graticula.Geometries;
using Graticula.Linear;
using Graticula.Platform.Catalog;
using Graticula.Platform.Identity;
using Graticula.Platform.Postgres;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.DependencyInjection;

namespace Graticula.Host.Network;

/// <content>
/// What a client may do to the system's layers as ordinary layers, through a feature service or an OGC interface — ADR-378 §5.8. What
/// says where a route or an event is goes through the operations, because there the rest of the system follows it.
/// </content>
internal static partial class LinearReferencingEndpoints
{
    private static readonly string[] RouteFields =
        [LrsField.RouteId, LrsField.RouteName, LrsField.FromDate, LrsField.ToDate, LrsField.LineId, LrsField.LineName, LrsField.LineOrder];

    private static readonly string[] PlaceFields =
    [
        LrsField.EventId, LrsField.RouteId, LrsField.RouteName, LrsField.ToRouteId, LrsField.ToRouteName, LrsField.Measure, LrsField.FromMeasure, LrsField.ToMeasure,
        LrsField.FromDate, LrsField.ToDate, LrsField.LocError, LrsField.FromReferentMethod, LrsField.FromReferentLocation, LrsField.FromReferentOffset,
        LrsField.ToReferentMethod, LrsField.ToReferentLocation, LrsField.ToReferentOffset, LrsField.Station, LrsField.BackStation, LrsField.StationDirection,
        LrsField.DerivedRouteId, LrsField.DerivedRouteName, LrsField.DerivedFromMeasure, LrsField.DerivedToMeasure,
    ];

    private static readonly string[] MeetingFields =
        [LrsField.IntersectionId, LrsField.IntersectionName, LrsField.RouteId, LrsField.FeatureId, LrsField.FeatureClassName, LrsField.FromDate, LrsField.ToDate, LrsField.Measure];

    /// <summary>Looks at edits of one of the system's layers that come to it as to any layer.</summary>
    /// <param name="context">The request.</param>
    /// <param name="layer">The layer, in the version that is edited.</param>
    /// <param name="batch">The edits.</param>
    /// <param name="cancellation">Cancellation.</param>
    /// <returns>Why they are refused; or the edits without what they send back as it is.</returns>
    internal static async Task<(string? Refused, EditBatch Batch)> ComingAsync(HttpContext context, PublishedLayer layer, EditBatch batch, CancellationToken cancellation)
    {
        LinearReferencing systems = context.RequestServices.GetRequiredService<LinearReferencing>();

        if (batch.Count == 0 || await systems.FindAsync(layer.ServiceId, cancellation).ConfigureAwait(false) is not { } found || !found.Definition.Layers.Contains(layer.LayerIndex))
        {
            return (null, batch);
        }

        LrsDefinition it = found.Definition;
        string name = layer.DisplayName;
        int id = layer.LayerIndex;

        if (id == it.SequenceTableId || id == it.RedlineLayerId || id == it.EditLogTableId)
        {
            return ($"'{name}' is written by the linear referencing system as its routes are edited.", batch);
        }

        if (id == it.CalibrationLayerId)
        {
            return ($"'{name}' says what the routes measure, and they follow it. Edit it with {Face}/applyEdits: addCalibrationPoints, updateCalibrationPoints and "
                + "deleteCalibrationPoints.", batch);
        }

        if (id == it.CenterlineLayerId)
        {
            return batch.Updates.Any(u => u.Attributes.Keys.Any(k => k.Equals(LrsField.CenterlineId, StringComparison.OrdinalIgnoreCase)))
                    || batch.Deletes.Count > 0 || batch.Updates.Any(u => u.Geometry is not null)
                ? await LinesComingAsync(context, systems, layer, batch, cancellation).ConfigureAwait(false) : (null, batch);
        }

        string[] kept;
        string how;

        if (it.NetworkOf(id) is { } network)
        {
            kept = [.. RouteFields, .. network.RouteIdFields.Select(f => f.Name)];
            how = $"Routes of '{name}' are made, moved and renamed with {Face}/applyEdits, or loaded with {Face}/networkLayers/{id}/appendRoutes; here their other fields are edited.";

            if (batch.Adds.Count + batch.Deletes.Count > 0)
            {
                return (how, batch);
            }
        }
        else if (it.EventsOf(id) is not null)
        {
            kept = PlaceFields;
            how = $"Where the events of '{name}' are is edited with {Face}/applyEdits, or loaded with {Face}/eventLayers/{id}/appendEvents; here their other fields are edited, and events deleted.";

            if (batch.Adds.Count > 0)
            {
                return (how, batch);
            }
        }
        else
        {
            kept = MeetingFields;
            how = $"The intersections of '{name}' are made by {Face}/intersectionLayers/{id}/generateIntersections; here their other fields are edited, and intersections deleted.";

            if (batch.Adds.Count > 0)
            {
                return (how, batch);
            }
        }

        // Clients send a record back as they read it, with all of its fields; only what is different is an edit.
        FeatureUpdate[] telling = [.. batch.Updates.Where(u => u.Geometry is not null || u.Attributes.Keys.Any(k => kept.Contains(k, StringComparer.OrdinalIgnoreCase)))];

        if (telling.Length == 0)
        {
            return (null, batch);
        }

        if (await BoundAsync(context, systems, layer, cancellation).ConfigureAwait(false) is not { } lrs)
        {
            return ("A saved moment of the service is not edited.", batch);
        }

        Dictionary<long, SheetRow> now = (await systems.Open(lrs).Sheet.ReadAsync(new LrsAsk(id, ObjectIds: [.. telling.Select(u => u.Identity).Distinct()]), cancellation).ConfigureAwait(false))
            .ToDictionary(r => r.ObjectId);
        Geometry?[] shapes = await OwnAsync(context, lrs, telling, cancellation).ConfigureAwait(false);

        for (int i = 0; i < telling.Length; i++)
        {
            // A feature that is not there is answered as one by whoever writes.
            if (!now.TryGetValue(telling[i].Identity, out SheetRow? row))
            {
                continue;
            }

            if (shapes[i] is { } shape && !SamePlace(row.Shape, shape, Math.Max(it.Tolerance * 2, 1e-6)))
            {
                return (how, batch);
            }

            foreach ((string field, object? value) in telling[i].Attributes)
            {
                if (kept.Contains(field, StringComparer.OrdinalIgnoreCase) && !SameValue(row, field, value))
                {
                    return ($"'{field}' of feature {telling[i].Identity} cannot be changed so. {how}", batch);
                }
            }
        }

        return (null, batch with
        {
            Updates = [.. batch.Updates.Select(u => u with
            {
                Geometry = null, Attributes = u.Attributes.Where(a => !kept.Contains(a.Key, StringComparer.OrdinalIgnoreCase)).ToDictionary(a => a.Key, a => a.Value),
            })],
        });
    }

    /// <summary>Lines may be added and drawn better. One that routes are made of is not taken away, and its id is not changed.</summary>
    private static async Task<(string? Refused, EditBatch Batch)> LinesComingAsync(
        HttpContext context, LinearReferencing systems, PublishedLayer layer, EditBatch batch, CancellationToken cancellation)
    {
        if (await BoundAsync(context, systems, layer, cancellation).ConfigureAwait(false) is not { } lrs)
        {
            return ("A saved moment of the service is not edited.", batch);
        }

        LrsSheet sheet = systems.Open(lrs).Sheet;
        Dictionary<long, SheetRow> now = (await sheet.ReadAsync(new LrsAsk(layer.LayerIndex, ObjectIds: [.. batch.Updates.Select(u => u.Identity).Concat(batch.Deletes).Distinct()]), cancellation)
            .ConfigureAwait(false)).ToDictionary(r => r.ObjectId);
        string[] gone = [.. batch.Deletes.Select(d => now.GetValueOrDefault(d)?.Text(LrsField.CenterlineId)).OfType<string>()];

        if (await sheet.UsesAsync(gone, cancellation).ConfigureAwait(false) is [var use, ..])
        {
            return ($"Route '{use.Text(LrsField.RouteId)}' is made of a line that is to be deleted. Retire, realign or delete the route first, with {Face}/applyEdits.", batch);
        }

        if (batch.Updates.FirstOrDefault(u => now.TryGetValue(u.Identity, out SheetRow? row)
                && u.Attributes.FirstOrDefault(a => a.Key.Equals(LrsField.CenterlineId, StringComparison.OrdinalIgnoreCase)) is { Key: { } key, Value: var value }
                && !SameValue(row, key, value)) is { } renamed)
        {
            return ($"The id of centerline {renamed.Identity} says which routes it belongs to, and is not changed.", batch);
        }

        return batch.Updates.Any(u => u.Geometry is not null) && !MayEdit(CallOf(context, systems, lrs, cancellation))
            ? ("A line that is drawn again changes the routes and events on it, and you may not edit all of their layers.", batch) : (null, batch);
    }

    /// <summary>Lets the routes follow lines that are drawn again. Whoever wrote the edit has looked at it with <see cref="ComingAsync"/>.</summary>
    /// <param name="context">The request.</param>
    /// <param name="layer">The layer that is edited.</param>
    /// <param name="batch">The edits, about to be written.</param>
    /// <param name="cancellation">Cancellation.</param>
    /// <returns>Why nothing may be written, or null.</returns>
    internal static async Task<(int Status, string Message)?> FollowAsync(HttpContext context, PublishedLayer layer, EditBatch batch, CancellationToken cancellation)
    {
        LinearReferencing systems = context.RequestServices.GetRequiredService<LinearReferencing>();

        if (!batch.Updates.Any(u => u.Geometry is not null) || await systems.FindAsync(layer.ServiceId, cancellation).ConfigureAwait(false) is not { } found
            || found.Definition.CenterlineLayerId != layer.LayerIndex || await BoundAsync(context, systems, layer, cancellation).ConfigureAwait(false) is not { } lrs)
        {
            return null;
        }

        try
        {
            Call call = CallOf(context, systems, lrs, cancellation);
            FeatureUpdate[] drawn = [.. batch.Updates.Where(u => u.Geometry is not null)];
            Geometry?[] shapes = await OwnAsync(context, lrs, drawn, cancellation).ConfigureAwait(false);
            LrsHabits habits = await systems.Store.HabitsAsync(lrs.Service.Id, call.User, cancellation).ConfigureAwait(false) ?? Usual;
            CartoPoints points = habits.CartoRealign switch { "delete" => CartoPoints.Delete, "ignore" => CartoPoints.Ignore, _ => CartoPoints.ProportionalSnap };
            IReadOnlyList<LrsLock> used = [];

            await systems.EditAsync(lrs, call.User, async editor =>
            {
                Dictionary<long, SheetRow> rows = (await editor.Sheet.ReadAsync(new LrsAsk(layer.LayerIndex, ObjectIds: [.. drawn.Select(u => u.Identity)]), cancellation).ConfigureAwait(false))
                    .ToDictionary(r => r.ObjectId);

                // A shape that is sent back as it was read is not drawn again.
                (SheetRow, Geometry)[] moved = [.. drawn.Select((u, i) => (Row: rows.GetValueOrDefault(u.Identity), Shape: shapes[i]!))
                    .Where(d => d.Row is not null && !SamePlace(d.Row.Shape, d.Shape, 1e-6)).Select(d => (d.Row!, d.Shape))];

                if (moved.Length > 0)
                {
                    await editor.RedrawAsync(moved, points, cancellation).ConfigureAwait(false);
                    await editor.DeriveAsync(null, cancellation).ConfigureAwait(false);
                    used = await RequireLocksAsync(call, editor, bypasses: false).ConfigureAwait(false);
                }

                return true;
            }, null, cancellation).ConfigureAwait(false);

            if (used.Count > 0)
            {
                await systems.Store.MarkAsync(lrs.Service.Id, [.. used.Select(u => u.Id)], true, cancellation).ConfigureAwait(false);
            }

            return null;
        }
        catch (Exception refused) when (refused is MissingLocksException || Refusal(refused) is not null)
        {
            return (Refusal(refused)?.Status ?? 409, refused.Message);
        }
    }

    private static Call CallOf(HttpContext context, LinearReferencing systems, LrsInVersion lrs, CancellationToken cancellation) =>
        new(context, context.Features.Get<RequestPrincipal>()!, systems, lrs, cancellation);

    /// <summary>The system in the version a layer was found in, or null for a saved moment.</summary>
    private static async Task<LrsInVersion?> BoundAsync(HttpContext context, LinearReferencing systems, PublishedLayer layer, CancellationToken cancellation) =>
        await context.RequestServices.GetRequiredService<CatalogFallback>().FindServiceAsync(layer.Folder, layer.ServiceName, cancellation).ConfigureAwait(false)
                is { Blind: false, Service: { } service }
            && await BranchVersioning.WholeAsync(context, service, cancellation).ConfigureAwait(false) is { } bound
                ? await systems.OfAsync(bound, cancellation).ConfigureAwait(false) : null;

    /// <summary>The shapes of updates in the layers' own coordinates, in their order.</summary>
    private static async Task<Geometry?[]> OwnAsync(HttpContext context, LrsInVersion lrs, FeatureUpdate[] updates, CancellationToken cancellation)
    {
        Geometry?[] own = [.. updates.Select(u => u.Geometry)];

        foreach (IGrouping<int, int> same in Enumerable.Range(0, own.Length).Where(i => updates[i] is { Geometry: not null, GeometrySrid: { } sent } && sent != lrs.Srid)
            .GroupBy(i => updates[i].GeometrySrid!.Value))
        {
            int[] at = [.. same];
            IReadOnlyList<Geometry> there = (await context.RequestServices.GetRequiredService<IProjector>().ProjectAsync([.. at.Select(i => own[i]!)], same.Key, lrs.Srid, cancellation)
                .ConfigureAwait(false)).Projected;

            for (int i = 0; i < at.Length; i++)
            {
                own[at[i]] = there[i];
            }
        }

        return own;
    }

    private static bool SamePlace(Geometry? a, Geometry? b, double within)
    {
        if (a is null or { IsEmpty: true } || b is null or { IsEmpty: true })
        {
            return a is null or { IsEmpty: true } && b is null or { IsEmpty: true };
        }

        static Point? One(Geometry shape) => shape is Point p ? p : shape is MultiPoint { Parts: [var only] } ? only : null;

        if (One(a) is { } p && One(b) is { } q)
        {
            return Math.Abs(p.X - q.X) <= within && Math.Abs(p.Y - q.Y) <= within;
        }

        RouteLine was = RouteLine.Of(a), now = RouteLine.Of(b);
        return was.Parts.Count == now.Parts.Count && was.Parts.Zip(now.Parts).All(l => l.First.Count == l.Second.Count && l.First.Zip(l.Second).All(v => v.First.Flat(v.Second) <= within));
    }

    private static bool SameValue(SheetRow row, string field, object? sent)
    {
        if (row.Text(field) is not { } held)
        {
            return sent is null or "";
        }

        SheetRow other = new(row.LayerId, row.ObjectId, row.Id, null, [new(field, sent)]);
        return row.Moment(field) is { } day && row[field] is not (string or long) ? other.Moment(field) == day
            : row.IdIn(field) is { } id ? other.IdIn(field) == id
            : row[field] is not string && row.Number(field) is { } number ? other.Number(field) is { } n && Math.Abs(n - number) <= Math.Max(1e-9, Math.Abs(number) * 1e-12)
            : string.Equals(held, other.Text(field), StringComparison.Ordinal);
    }
}
