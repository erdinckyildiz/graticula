using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Threading;
using System.Threading.Tasks;
using Graticula.Geometries;
using Graticula.Platform.Catalog;
using Graticula.Platform.Identity;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.DependencyInjection;

namespace Graticula.Host;

/// <summary>
/// The items of image services promised to GenerateRaster by <c>createService</c> — ADR-325 §5.12: the ArcGIS API for
/// Python reads the item it was answered before it submits the job, and again after.
/// </summary>
internal static partial class PortalEndpoints
{
    /// <summary>
    /// <c>update</c> or <c>delete</c> of an item promised to GenerateRaster and not yet written — ADR-325 §5.12: the Python
    /// API sets the title it already gave (its name), and deletes the item when the job fails. Null for any other item.
    /// </summary>
    private static async Task<IResult?> PromisedWriteAsync(HttpContext context, string id, bool delete, CancellationToken cancellation)
    {
        RequestPrincipal current = context.Features.Get<RequestPrincipal>()!;

        if (current.Principal.IsAnonymous
            || context.RequestServices.GetService<RasterOutputReservations>() is not { } reservations
            || reservations.Find(id, current.Principal.Id) is not { Made: null } held)
        {
            return null;
        }

        if (delete)
        {
            reservations.Release(id, current.Principal.Id);
            return Results.Ok(new { success = true, itemId = id });
        }

        IFormCollection form = context.Request.HasFormContentType
            ? await context.Request.ReadFormAsync(cancellation).ConfigureAwait(false)
            : FormCollection.Empty;

        // Its title is its name; its summary, description and tags are kept and given to the image service when it is
        // written. Nothing else can be changed on something that does not exist yet.
        string? snippet = null, description = null, tags = null;

        foreach (string key in form.Keys.Concat(context.Request.Query.Keys).Where(k => k is not ("f" or "token")))
        {
            string value = form.TryGetValue(key, out Microsoft.Extensions.Primitives.StringValues posted) ? posted.ToString() : context.Request.Query[key].ToString();

            switch (key)
            {
                case "title" when string.Equals(value.Trim(), held.Name, StringComparison.Ordinal):
                    break;
                case "snippet":
                    snippet = value;
                    break;
                case "description":
                    description = value;
                    break;
                case "tags":
                    tags = value;
                    break;
                default:
                    return PortalError(400, $"'{key}' cannot be changed on '{held.Name}' before GenerateRaster has written it; "
                        + "change it on the image service once the job has succeeded.");
            }
        }

        reservations.Describe(id, new ItemDetails(snippet, description, tags));
        return Results.Ok(new { success = true, id });
    }

    /// <summary>
    /// The id a write reaches for a promise GenerateRaster has written — ADR-325 §5.12: the result is answered under the
    /// promised id, as ArcGIS answers it, and an update or delete of that id is the image service's own item. Any other
    /// id, or another caller, is returned as it came.
    /// </summary>
    private static async Task<string> PromisedAsWrittenAsync(HttpContext context, string id, CancellationToken cancellation)
    {
        RequestPrincipal current = context.Features.Get<RequestPrincipal>()!;

        if (current.Principal.IsAnonymous
            || context.RequestServices.GetService<RasterOutputReservations>()?.Find(id, current.Principal.Id) is not { Made: { } made }
            || made.Split('/', 2) is not [var folder, var name]
            || await context.RequestServices.GetRequiredService<ICoverageCatalog>().FindAsync(folder, name, cancellation).ConfigureAwait(false)
                is not { } image)
        {
            return id;
        }

        return CoverageItemId(image);
    }

    /// <summary>
    /// The item a promised id stands for, to the member it was promised to: the image service the run made once it has,
    /// under the promised id; until then an image service item with nothing in it yet. Null for any other id or caller.
    /// </summary>
    private static async Task<object?> PromisedItemAsync(
        HttpContext context, string id, IReadOnlyList<PublishedCoverage> images, IProjector projector, CancellationToken cancellation)
    {
        RequestPrincipal current = context.Features.Get<RequestPrincipal>()!;

        if (current.Principal.IsAnonymous
            || context.RequestServices.GetService<RasterOutputReservations>()?.Find(id, current.Principal.Id) is not { } held)
        {
            return null;
        }

        if (held.Made is { } made && images.FirstOrDefault(c => string.Equals(c.QualifiedName, made, StringComparison.OrdinalIgnoreCase)) is { } image)
        {
            JsonObject item = JsonSerializer.SerializeToNode(
                CoverageItem(context, image, await CoverageExtentAsync(image, projector, cancellation).ConfigureAwait(false)))!.AsObject();
            item["id"] = id;
            return item;
        }

        return new
        {
            id,
            owner = current.Principal.Name,
            ownerFolder = held.Folder?.ToString("N"),
            orgId = PortalId(context),
            title = held.Name,
            name = held.Name,
            type = "Image Service",
            typeKeywords = (string[])[.. ImageServiceKeywords, "Hosted Service"],
            description = (string?)null,
            snippet = (string?)null,
            tags = Array.Empty<string>(),
            url = $"{Origin(context)}/rest/services/hosted/{Uri.EscapeDataString(held.Name)}/ImageServer",
            access = "private",
            @protected = false,
            extent = Array.Empty<double[]>(),
            size = -1,
        };
    }
}
