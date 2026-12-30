using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Graticula.Platform.Catalog;
using Graticula.Platform.Identity;
using Graticula.Platform.Postgres;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.DependencyInjection;

namespace Graticula.Host;

/// <summary>
/// What the services directory lists beside the published services and the images: the system services, the geocoder, the
/// router, the print service, network services, streams, scene packages and locators — and the folders they are in.
/// </summary>
/// <remarks>
/// <b>In one place because two listings say it</b>: <c>/rest/services</c>, and the hosting server's admin listing
/// (<c>/arcgis/admin/services</c>), which is the directory's in another shape. The second had a copy that knew the system
/// services and the geocoder and none of what came after them, found on 2026-12-30.
/// </remarks>
internal static class DirectoryServices
{
    /// <summary>The documents a folder may list as services; read only where one is listed.</summary>
    internal static async Task<IReadOnlyList<Document>> DocumentsAsync(HttpContext context, string? folder, bool blind, CancellationToken cancellation)
    {
        // D-516 and D-529: stream services and locators are documents, listed in the folders their addresses are under —
        // `hosted` and `locators` — to whoever may read each. Read only where one is listed.
        return !blind
            && (folder is null
                || string.Equals(folder, DirectoryDocuments.StreamFolder, StringComparison.OrdinalIgnoreCase)
                || string.Equals(folder, DirectoryDocuments.LocatorFolder, StringComparison.OrdinalIgnoreCase))
            ? await DirectoryDocuments.ListAsync(context, cancellation).ConfigureAwait(false)
            : [];
    }

    /// <summary>The folders the root names to this caller.</summary>
    internal static async Task<string[]> FoldersAsync(
        HttpContext context, PostgresLayerCatalog catalog, PostgresSystemServices system, IReadOnlyList<PublishedService> services,
        IReadOnlyList<Document> documents, RequestPrincipal current, bool blind, CancellationToken cancellation)
    {
        string[] folders = await Program.FoldersAsync(catalog, system, services, blind, cancellation).ConfigureAwait(false);

        // ADR-322: the Network folder, when this caller may read a network service in it.
        if (!blind
            && !folders.Contains(Network.NaServerEndpoints.Folder, StringComparer.OrdinalIgnoreCase)
            && (await Network.NetworkServiceEndpoints.VisibleAsync(context, current, cancellation).ConfigureAwait(false)).Count > 0)
        {
            folders = [.. folders, Network.NaServerEndpoints.Folder];
        }

        if (!folders.Contains(DirectoryDocuments.LocatorFolder, StringComparer.OrdinalIgnoreCase)
            && DirectoryDocuments.Locators(documents, current) > 0)
        {
            folders = [.. folders, DirectoryDocuments.LocatorFolder];
        }

        return folders;
    }

    /// <summary>The services of one folder, or of the root, that are neither published layers nor images: each one's qualified name and type.</summary>
    internal static async Task<List<(string Name, string Type)>> BesideAsync(
        HttpContext context, PostgresSystemServices system, IReadOnlyList<Document> documents, string? folder, RequestPrincipal current,
        bool blind, CancellationToken cancellation)
    {
        // <b>System services are services.</b> Owner correction 2026-08-15: the
        // geometry service belongs in the directory beside the layers, governed
        // by the same sharing, or an administrator browsing the server cannot
        // see half of what it offers.
        // <b>Empty while blind, and it is the same argument the folder register makes.</b> The
        // system services live in their own table with no memory in front of it, so asking for
        // them during an outage buys a four-second wait and an exception. A directory missing
        // Utilities is smaller than the truth; one that takes four seconds to say so is worse
        // for every client that browses it. [D-127](../../docs/architecture-debt.md).
        List<(string Name, string Type)> systemServices = blind
        ?
        []
        :
        [
            .. (await system.ListAsync(cancellation).ConfigureAwait(false))
                .Where(s => Program.DirectoryLists(s, folder, current))
                .Select(s => (
                    Name: folder is null ? s.Name : $"{folder}/{s.Name}",
                    Type: s.Kind)),
        ];

        // <b>The geocode service, ADR-258</b> — from configuration rather than the store, so it is listed while
        // blind too: nothing has to be read to know it is there.
        if (Geocoding.GeocodeServerEndpoints.DirectoryLists(
                context.RequestServices.GetService<Geocoding.GeocoderSettings>(), folder, current))
        {
            systemServices.Add(($"{folder}/{Geocoding.GeocoderSettings.Name}", "GeocodeServer"));
        }

        // ADR-323: the routing service, from configuration, listed by the geocoder's rule.
        if (Routing.RoutingNaServerEndpoints.DirectoryLists(
                context.RequestServices.GetService<Routing.RoutingSettings>(), folder, current))
        {
            systemServices.Add(($"{folder}/{Routing.RoutingSettings.Name}", "NAServer"));
        }

        // <b>The print service, ADR-265</b> — always there and open to every caller, so listed while blind too.
        if (string.Equals(folder, "Utilities", StringComparison.OrdinalIgnoreCase))
        {
            systemServices.Add(("Utilities/PrintingTools", "GPServer"));
            systemServices.Add(("Utilities/OfflinePackaging", "GPServer"));
        }

        // <b>Network analysis services, ADR-322</b> — items in the platform store, listed in the Network folder to whoever
        // may read each; not while blind, as nothing about them is remembered.
        if (!blind && string.Equals(folder, Network.NaServerEndpoints.Folder, StringComparison.OrdinalIgnoreCase))
        {
            foreach (NetworkService network in
                await Network.NetworkServiceEndpoints.VisibleAsync(context, current, cancellation).ConfigureAwait(false))
            {
                systemServices.Add(($"{Network.NaServerEndpoints.Folder}/{network.Name}", "NAServer"));
            }
        }

        // D-516 and D-529: the stream services in hosted and the locators in locators, each by its item's sharing.
        systemServices.AddRange(DirectoryDocuments.Entries(documents, folder, current));

        return systemServices;
    }
}
