using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;
using Graticula.Platform.Catalog;
using Graticula.Platform.Identity;
using Graticula.Platform.Postgres;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;

namespace Graticula.Host;

/// <summary>
/// A site's addresses — ADR-386 §5.5: its page by name at <c>/sites/{name}</c>, which site a name is, and its feeds.
/// </summary>
internal static partial class PortalEndpoints
{
    [GeneratedRegex("^[a-z0-9](?:[a-z0-9-]{0,62}[a-z0-9])?$", RegexOptions.IgnoreCase)]
    private static partial Regex SiteName();

    private static void MapSites(WebApplication app)
    {
        // ArcGIS Hub's own paths under the site's address, kept as links people already hold: /pages/about, /search?q=…,
        // /datasets/{id}. The page is one file, so each becomes a place in it.
        app.MapGet("/sites/{name}", (HttpContext context, string name) => OpenSite(context, name, null)).Governed(SharingGovernedExtensions.Public);
        app.MapGet("/sites/{name}/{**rest}", (HttpContext context, string name, string? rest) => OpenSite(context, name, rest)).Governed(SharingGovernedExtensions.Public);

        // Enterprise's own address of a site is /apps/sites/#/{name}: what follows the # stays with the browser, which carries
        // it over the redirect, and the page reads it.
        app.MapGet("/apps/sites", () => Results.Redirect("/studio/site.html")).Governed(SharingGovernedExtensions.Public);

        app.MapGet("/studio/sites/{name}.json", SiteOfNameAsync).Governed(SharingGovernedExtensions.ByFiltering);
        app.MapGet("/sites/{name}/api/feed/dcat-us/1.1.json", (HttpContext c, string name, CatalogFallback catalog, IWebMapStore maps, ICoverageCatalog coverages, CancellationToken stop) =>
            FeedAsync(c, name, "dcat-us", catalog, maps, coverages, stop)).Governed(SharingGovernedExtensions.ByFiltering);
        app.MapGet("/sites/{name}/api/feed/dcat-ap/2.0.1.json", (HttpContext c, string name, CatalogFallback catalog, IWebMapStore maps, ICoverageCatalog coverages, CancellationToken stop) =>
            FeedAsync(c, name, "dcat-ap", catalog, maps, coverages, stop)).Governed(SharingGovernedExtensions.ByFiltering);
        app.MapGet("/sites/{name}/api/feed/rss/2.0", (HttpContext c, string name, CatalogFallback catalog, IWebMapStore maps, ICoverageCatalog coverages, CancellationToken stop) =>
            FeedAsync(c, name, "rss", catalog, maps, coverages, stop)).Governed(SharingGovernedExtensions.ByFiltering);
    }

    private static IResult OpenSite(HttpContext context, string name, string? rest)
    {
        if (!SiteName().IsMatch(name))
        {
            return Results.NotFound();
        }

        string place = string.IsNullOrEmpty(rest) ? string.Empty
            : "#/" + string.Join('/', rest.Split('/', StringSplitOptions.RemoveEmptyEntries).Select(Uri.EscapeDataString)) + context.Request.QueryString.Value;
        return Results.Redirect($"/studio/site.html?site={Uri.EscapeDataString(name)}{place}");
    }

    /// <summary>
    /// The site of a name, among those this caller may read, or null.
    /// </summary>
    /// <remarks>
    /// <b>The oldest where two have one name</b>: a name is a keyword an item's owner writes, so a member could give their
    /// own site the name of one already in use, and the address people hold must go on opening the site it opened.
    /// </remarks>
    private static async Task<Document?> SiteOfAsync(HttpContext context, string name, CancellationToken cancellation)
    {
        if (!SiteName().IsMatch(name) || context.RequestServices.GetService(typeof(IDocumentStore)) is not IDocumentStore documents)
        {
            return null;
        }

        if (WebMaps.IsId(name.ToLowerInvariant()) && await ReadableDocumentAsync(context, name, cancellation).ConfigureAwait(false) is { } direct)
        {
            return Documents.IsSite(direct.Kind) ? direct : null;
        }

        RequestPrincipal current = context.Features.Get<RequestPrincipal>()!;
        string keyword = $"hubsubdomain|{name}";

        return (await documents.ListAsync(cancellation).ConfigureAwait(false))
            .Where(one => Documents.IsSite(one.Kind)
                && one.TypeKeywords?.Contains(keyword, StringComparer.OrdinalIgnoreCase) == true
                && LayerAccess.Evaluate(one.Sharing, one.Owner, current.Principal, current.Authorization, one.SharedWith).IsAllowed())
            .OrderBy(one => one.Created).ThenBy(one => one.Id, StringComparer.Ordinal)
            .FirstOrDefault();
    }

    private static async Task<IResult> SiteOfNameAsync(HttpContext context, string name, CancellationToken cancellation) =>
        await SiteOfAsync(context, name, cancellation).ConfigureAwait(false) is { } site
            ? Results.Json(new { id = site.Id, title = site.Title })
            : Results.NotFound();

    private static async Task<IResult> FeedAsync(
        HttpContext context, string name, string kind, CatalogFallback catalog, IWebMapStore maps, ICoverageCatalog coverages, CancellationToken cancellation)
    {
        if (await SiteOfAsync(context, name, cancellation).ConfigureAwait(false) is not { } site
            || context.RequestServices.GetService(typeof(IDocumentStore)) is not IDocumentStore documents
            || await documents.ContentAsync(site.Id, cancellation).ConfigureAwait(false) is not { } content
            || SiteFeeds.Read(content) is not { } data)
        {
            return Results.NotFound();
        }

        IReadOnlyList<string> groups = SiteFeeds.Groups(data);
        string query = string.Join(" OR ", groups.Select(group => $"group:\"{group}\""));

        IReadOnlyList<PortalListed>? listed = groups.Count == 0 ? [] : await ListAsync(context, catalog, maps, coverages, query, cancellation).ConfigureAwait(false);

        if (listed is null)
        {
            return Unavailable();
        }

        string origin = Origin(context), address = $"{origin}/sites/{Uri.EscapeDataString(name)}";
        List<SiteFeeds.Entry> entries = [];

        foreach (PortalListed one in listed)
        {
            // A dataset is data or a document, as Hub's feed holds; an app or a map is not one.
            JsonObject item = JsonSerializer.SerializeToNode(one.Item, JsonSerializerOptions.Web)!.AsObject();
            bool file = one.Document is { } document && !Documents.IsApp(document.Kind) && !Documents.IsDefinition(document.Kind);

            if (one.Map is not null || (one.Document is { } app && !file && !Documents.IsLink(app.Kind)))
            {
                continue;
            }

            string? url = item["url"]?.ToString();
            entries.Add(new SiteFeeds.Entry(
                item,
                $"{address}/content/{one.Id}",
                one.Service is { } service && one.Face == "FeatureServer" && url is { Length: > 0 }
                    ? [.. service.LayersAndTables.Select(layer => new SiteFeeds.Layer(layer.Definition.Name, $"{url.TrimEnd('/')}/{layer.LayerIndex}"))]
                    : [],
                file ? $"{origin}{Path}/content/items/{one.Id}/data" : null));
        }

        SiteFeeds.Site about = new(site.Title, address, site.Snippet ?? string.Empty, context.Features.Get<TenantFeature>()?.Tenant.Name ?? site.Title);
        JsonNode? feeds = data["feeds"];

        // Read by harvesters on other sites, whose pages ask for it from a browser as often as their servers do.
        context.Response.Headers.CacheControl = "no-cache";
        return kind switch
        {
            "rss" => Results.Text(SiteFeeds.Rss(about, entries), "application/rss+xml", Encoding.UTF8),
            "dcat-ap" => Results.Text(SiteFeeds.DcatAp(about, entries, feeds is JsonObject ap ? ap["dcatAP2XX"] ?? ap["dcatAP201"] : null).ToJsonString(FeedText), "application/ld+json", Encoding.UTF8),
            _ => Results.Text(SiteFeeds.DcatUs(about, entries, feeds is JsonObject us ? us["dcatUS11"] ?? us["dcatUS1X"] : null).ToJsonString(FeedText), "application/json", Encoding.UTF8),
        };
    }

    private static readonly JsonSerializerOptions FeedText = new() { WriteIndented = true, Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping };
}
