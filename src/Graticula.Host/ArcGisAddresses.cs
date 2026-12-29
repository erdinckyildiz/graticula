using System;
using Microsoft.AspNetCore.Http;

namespace Graticula.Host;

/// <summary>
/// The addresses an ArcGIS shop already has written down, answered by this server's own routes.
/// </summary>
/// <remarks>
/// <para>
/// <b>Neither name is this product's choice.</b> The server's own address is the root — <c>/rest/services</c> — and
/// stays so. <c>/arcgis</c> is where a stand-alone ArcGIS Server has answered since 9.x, and so what every Pro
/// connection, ArcPy script, web map and bookmark of one says; <c>/server</c> is ArcGIS Enterprise's default Web Adaptor
/// name for its hosting server. Answering both turns a migration into changing a host name (owner, 2026-10-17:
/// <i>"arcgis yerine server yazsak olmuyor mu?"</i> — the answer was both, since the names are the clients').
/// </para>
/// <para>
/// <b>Always on.</b> Until 2026-10-17 the <c>/arcgis</c> rewrite sat inside the switch for publishing from Pro, which
/// needed it first, so turning publishing off would have broken every old address silently. Only
/// <c>/arcgis/admin</c> — Pro's view of a hosting server's admin API, which is not this server's <c>/admin</c> —
/// stays with publishing; without it, that address is a 404 rather than this server's own admin API under a name
/// that promises another.
/// </para>
/// <para>
/// <b>Under <c>/server</c>, only <c>/server/rest</c>.</b> <c>/server/</c> and its pages are this product's Server
/// screens, and they stay.
/// </para>
/// </remarks>
internal static class ArcGisAddresses
{
    /// <summary>
    /// The folder a hosted service is also answered in, for ArcGIS Pro and its versions — ADR-369 §5.11.
    /// </summary>
    /// <remarks>
    /// Pro never looks for versions on a service whose folder is <c>hosted</c>, in any letter case: no hosted service of
    /// ArcGIS has them. In any other folder it does (measured with Pro 3.7, 2026-12-28).
    /// </remarks>
    internal const string VersionedFolder = "hosted-versioned";

    /// <summary>Where a request keeps the path it was asked at, when it is answered at another.</summary>
    private const string AskedKey = "gis-asked-path";

    /// <summary>The path the client asked, for an answer that names another address beside it.</summary>
    /// <param name="context">The request.</param>
    /// <returns>It.</returns>
    internal static string Asked(HttpContext context) =>
        context.Items.TryGetValue(AskedKey, out object? asked) && asked is string path ? path : context.Request.Path.Value ?? string.Empty;

    /// <summary>Keeps the path a request was asked at.</summary>
    /// <param name="context">The request, before its path is rewritten.</param>
    internal static void Keep(HttpContext context) => context.Items[AskedKey] = context.Request.Path.Value;

    /// <summary>
    /// The services directory's address for the REST root's. ArcGIS answers its directory at both, and ArcGIS Pro's utility
    /// network tools ask the root whether the portal's server is alive: a 404 there reached the user as "Unable to find any
    /// federated servers associated with the active portal" (2026-12-30).
    /// </summary>
    /// <param name="path">A path after <see cref="Map"/>.</param>
    /// <returns><c>/rest/services</c> for <c>/rest</c> and <c>/rest/</c>; anything else unchanged.</returns>
    internal static string Root(string path) =>
        path.Equals("/rest", StringComparison.OrdinalIgnoreCase) || path.Equals("/rest/", StringComparison.OrdinalIgnoreCase)
            ? "/rest/services"
            : path;

    /// <summary>
    /// A server extension asked for under the map service it belongs to. ArcGIS Server answers its extensions at
    /// <c>…/MapServer/exts/&lt;name&gt;</c> as well as at <c>…/&lt;name&gt;</c>, and ArcGIS Pro's Validate Parcel Fabric asks there
    /// (2026-12-30). <c>LRServer</c> has its routes there already.
    /// </summary>
    /// <param name="path">A path.</param>
    /// <returns>The extension's own address, or the path unchanged.</returns>
    internal static string Extension(string path)
    {
        const string Under = "/MapServer/exts/";
        int at = path.IndexOf(Under, StringComparison.OrdinalIgnoreCase);

        if (at < 0 || !path.StartsWith(Services, StringComparison.OrdinalIgnoreCase))
        {
            return path;
        }

        string rest = path[(at + Under.Length)..];
        string name = rest.Split('/')[0];
        return Array.Exists(Extensions, e => e.Equals(name, StringComparison.OrdinalIgnoreCase)) ? $"{path[..at]}/{rest}" : path;
    }

    private static readonly string[] Extensions =
        ["ParcelFabricServer", "ValidationServer", "VersionManagementServer", "UtilityNetworkServer", "TraceNetworkServer"];

    private const string Services = "/rest/services/";

    /// <summary>An address on this server by the folder the service is in: <see cref="VersionedFolder"/> read as <c>hosted</c>.</summary>
    /// <param name="address">A path or a URL.</param>
    /// <returns>It, unchanged when it does not name that folder.</returns>
    internal static string Hosted(string address)
    {
        const string Versioned = Services + VersionedFolder + "/";
        int at = address.IndexOf(Versioned, StringComparison.OrdinalIgnoreCase);
        return at < 0 ? address
            : address[..at] + Services + Graticula.Api.ArcGis.FeatureServerMetadataWriter.HostedFolder + "/" + address[(at + Versioned.Length)..];
    }

    internal enum Outcome
    {
        /// <summary>Not one of these addresses; the path goes on as it came.</summary>
        Unchanged,

        /// <summary>Answered by this server's route at <see cref="Mapping.Path"/>.</summary>
        Rewritten,

        /// <summary>The server's own base — <c>/arcgis</c> — which an ArcGIS Server answers with a page.</summary>
        ServerPage,

        /// <summary>An address that exists only while publishing from Pro is on.</summary>
        NotFound,
    }

    internal readonly record struct Mapping(Outcome Outcome, PathString Path);

    internal static Mapping Map(PathString path, bool publishing)
    {
        // Its admin URL is the hosting server's admin API Pro reads before it publishes, which is not this server's own
        // /admin: the token exchange goes to /admin/generateToken, the rest to the recorder.
        if (path.StartsWithSegments("/arcgis/admin", out PathString admin))
        {
            return !publishing
                ? new Mapping(Outcome.NotFound, path)
                : new Mapping(Outcome.Rewritten, admin.StartsWithSegments("/generateToken")
                    ? "/admin/generateToken"
                    : new PathString("/pro-admin").Add(admin.HasValue ? admin : "/"));
        }

        if (path.StartsWithSegments("/arcgis", out PathString rest))
        {
            // <b>The server's own address answers 200</b>: Pro asked it dozens of times, unauthenticated, between the
            // token exchange and the reads it never made, and met a 302 each time (traced 2026-10-17); an ArcGIS
            // Server's base answers a page. This one is a page of its own, naming the directory.
            return !rest.HasValue || rest == "/"
                ? new Mapping(Outcome.ServerPage, path)
                : new Mapping(Outcome.Rewritten, rest);
        }

        if (path.StartsWithSegments("/server/rest", out PathString serverRest))
        {
            return new Mapping(Outcome.Rewritten, new PathString("/rest").Add(serverRest));
        }

        return new Mapping(Outcome.Unchanged, path);
    }
}
