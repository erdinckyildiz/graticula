using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Graticula.Platform.Catalog;
using Graticula.Platform.Identity;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.DependencyInjection;

namespace Graticula.Host;

/// <summary>
/// The services that are documents — stream services (ADR-324) and locators (ADR-326) — as the services directory lists
/// them: D-516 and D-529. Each is listed to whoever may read its item, by the item's own sharing, in the folder its address
/// is under: a stream at <c>hosted/{id}</c>, a locator at <c>locators/{id}</c>, as ArcGIS's directory names a service
/// with its folder in front (<c>{name, type}</c>).
/// </summary>
internal static class DirectoryDocuments
{
    /// <summary>The folder a locator's GeocodeServer is under (ADR-326 §5.2).</summary>
    internal const string LocatorFolder = "locators";

    /// <summary>The folder a stream's StreamServer is under (ADR-324 §5.1).</summary>
    internal const string StreamFolder = "hosted";

    /// <summary>The directory entries this caller may read, in one folder; empty for a folder that holds none.</summary>
    /// <param name="documents">Every document, as the store lists them.</param>
    /// <param name="folder">The folder being listed, or null for the root (which holds none).</param>
    /// <param name="current">The caller.</param>
    /// <returns>Each entry's qualified name and service type.</returns>
    internal static IEnumerable<(string Name, string Type)> Entries(IEnumerable<Document> documents, string? folder, RequestPrincipal current)
    {
        bool streams = string.Equals(folder, StreamFolder, StringComparison.OrdinalIgnoreCase);
        bool locators = string.Equals(folder, LocatorFolder, StringComparison.OrdinalIgnoreCase);

        if (!streams && !locators)
        {
            return [];
        }

        return documents
            .Where(d => (streams ? Documents.IsStreamService(d.Kind) : Documents.IsLocator(d.Kind)) && Readable(d, current))
            .OrderBy(d => d.Id, StringComparer.Ordinal)
            .Select(d => streams ? ($"{StreamFolder}/{d.Id}", "StreamServer") : ($"{LocatorFolder}/{d.Id}", "GeocodeServer"));
    }

    /// <summary>How many locators this caller may read, which decides whether the root names their folder.</summary>
    internal static int Locators(IEnumerable<Document> documents, RequestPrincipal current) =>
        documents.Count(d => Documents.IsLocator(d.Kind) && Readable(d, current));

    /// <summary>How many stream services this caller may read, for the hosted folder's card.</summary>
    internal static int Streams(IEnumerable<Document> documents, RequestPrincipal current) =>
        documents.Count(d => Documents.IsStreamService(d.Kind) && Readable(d, current));

    /// <summary>
    /// Every document, or none when the store cannot be read — the directory says less rather than failing, as the network
    /// services' folder does (ADR-322).
    /// </summary>
    internal static async Task<IReadOnlyList<Document>> ListAsync(HttpContext context, CancellationToken cancellation)
    {
        if (context.RequestServices.GetService<IDocumentStore>() is not { } store)
        {
            return [];
        }

        try
        {
            return await store.ListAsync(cancellation).ConfigureAwait(false);
        }
        catch (System.Data.Common.DbException)
        {
            return [];
        }
    }

    private static bool Readable(Document document, RequestPrincipal current) =>
        LayerAccess.Evaluate(document.Sharing, document.Owner, current.Principal, current.Authorization, document.SharedWith).IsAllowed();
}
