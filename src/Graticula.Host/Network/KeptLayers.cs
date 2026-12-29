using System;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Graticula.Features;
using Graticula.Linear;
using Graticula.Platform.Catalog;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.DependencyInjection;

namespace Graticula.Host.Network;

/// <summary>
/// The one place where every way to write a layer asks whether a network (ADR-370), a parcel fabric (ADR-371) or a linear referencing
/// system (ADR-378) keeps it. The service's <c>applyEdits</c> is one of those ways; WFS transactions, OGC API Features and <c>append</c> are others.
/// </summary>
internal static class KeptLayers
{
    /// <summary>Whether some edits may be written, from an interface that is not ArcGIS's own.</summary>
    /// <param name="context">The request.</param>
    /// <param name="layer">The layer.</param>
    /// <param name="batch">The edits.</param>
    /// <param name="cancellation">Cancellation.</param>
    /// <returns>Why not; or the edits to write.</returns>
    public static async Task<(string? Refused, EditBatch Batch)> ComingAsync(HttpContext context, PublishedLayer layer, EditBatch batch, CancellationToken cancellation)
    {
        if (await context.RequestServices.GetRequiredService<UtilityNetworks>().EditRefusalAsync(layer, cancellation).ConfigureAwait(false) is { } network)
        {
            return (network, batch);
        }

        ParcelFabrics fabrics = context.RequestServices.GetRequiredService<ParcelFabrics>();

        if ((await fabrics.KeptAsync(layer, cancellation).ConfigureAwait(false)).Ours)
        {
            return ($"'{layer.DisplayName}' is written by the parcel fabric as it is validated.", batch);
        }

        if (fabrics.LoadOf(layer.ServiceId) is { Running: true })
        {
            return ("Parcels are being loaded into this fabric. It is edited again when that is done.", batch);
        }

        (string? refused, batch) = await LinearReferencingEndpoints.ComingAsync(context, layer, batch, cancellation).ConfigureAwait(false);

        // The routes follow a line that is drawn again before the line is written; both are the same edit to the one who made it.
        return refused is not null ? (refused, batch)
            : ((await LinearReferencingEndpoints.FollowAsync(context, layer, batch, cancellation).ConfigureAwait(false))?.Message, batch);
    }

    /// <summary>Why a file may not be loaded into a layer as into any other, or null.</summary>
    /// <param name="context">The request.</param>
    /// <param name="layer">The layer.</param>
    /// <param name="replaces">Whether what is there goes first.</param>
    /// <param name="cancellation">Cancellation.</param>
    /// <returns>It.</returns>
    public static async Task<string?> LoadRefusalAsync(HttpContext context, PublishedLayer layer, bool replaces, CancellationToken cancellation)
    {
        IServiceProvider services = context.RequestServices;

        if (await services.GetRequiredService<UtilityNetworks>().EditRefusalAsync(layer, cancellation).ConfigureAwait(false) is { } network)
        {
            return network;
        }

        if ((await services.GetRequiredService<ParcelFabrics>().KeptAsync(layer, cancellation).ConfigureAwait(false)).Ours)
        {
            return $"'{layer.DisplayName}' is written by the parcel fabric as it is validated.";
        }

        if (await services.GetRequiredService<LinearReferencing>().FindAsync(layer.ServiceId, cancellation).ConfigureAwait(false) is not { } found
            || !found.Definition.Layers.Contains(layer.LayerIndex))
        {
            return null;
        }

        LrsDefinition it = found.Definition;
        const string Face = LinearReferencingEndpoints.Face;
        return it.NetworkOf(layer.LayerIndex) is not null ? $"Routes are loaded with {Face}/networkLayers/{layer.LayerIndex}/appendRoutes, which gives them their measures."
            : it.EventsOf(layer.LayerIndex) is not null ? $"Events are loaded with {Face}/eventLayers/{layer.LayerIndex}/appendEvents, which puts them on their routes."
            : layer.LayerIndex == it.CalibrationLayerId ? $"Calibration points are loaded with {Face}/calibrationPointLayers/{layer.LayerIndex}/appendCalibrationPoints."
            : layer.LayerIndex == it.CenterlineLayerId ? replaces ? "The routes are made of these lines, so they are added to and not replaced." : null
            : $"'{layer.DisplayName}' is written by the linear referencing system.";
    }

    /// <summary>Why a layer may not be emptied, or null.</summary>
    /// <param name="context">The request.</param>
    /// <param name="layer">The layer.</param>
    /// <param name="cancellation">Cancellation.</param>
    /// <returns>It.</returns>
    public static async Task<string?> EmptyRefusalAsync(HttpContext context, PublishedLayer layer, CancellationToken cancellation)
    {
        IServiceProvider services = context.RequestServices;
        return await services.GetRequiredService<UtilityNetworks>().EditRefusalAsync(layer, cancellation).ConfigureAwait(false)
            ?? ((await services.GetRequiredService<ParcelFabrics>().KeptAsync(layer, cancellation).ConfigureAwait(false)).Ours
                ? $"'{layer.DisplayName}' is written by the parcel fabric as it is validated."
            : await services.GetRequiredService<LinearReferencing>().FindAsync(layer.ServiceId, cancellation).ConfigureAwait(false) is { } found
                && found.Definition.Layers.Contains(layer.LayerIndex)
                ? $"'{layer.DisplayName}' is part of the linear referencing system of its service. Delete its routes with {LinearReferencingEndpoints.Face}/applyEdits, or remove the system first."
            : null);
    }
}
