using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using Graticula.Api.ArcGis;
using Graticula.Geocoding.Locators;
using Graticula.Platform.Admin;
using Graticula.Platform.Catalog;
using Graticula.Platform.Identity;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;
using Microsoft.Extensions.DependencyInjection;

namespace Graticula.Host.Geocoding;

/// <summary>
/// The point-address locators' GeocodeServers — ADR-326 §5.2: the same handlers as ADR-258's service, each locator's
/// own index behind them, at <c>/rest/services/locators/{id}/GeocodeServer</c>.
/// </summary>
internal static partial class GeocodeServerEndpoints
{
    /// <summary>Where a locator's service is, below the server's path base.</summary>
    internal const string LocatorRoot = "/rest/services/locators/{id}/GeocodeServer";

    /// <summary>The name the portal's locator order gives ADR-258's Photon service.</summary>
    internal const string PhotonEntry = "photon";

    /// <summary>The setting the portal's locator order is kept under (ADR-326 §5.7).</summary>
    internal const string LocatorOrderSetting = "locator_order";

    /// <summary>Maps every locator's service. Always mapped: locators are items, made at run time.</summary>
    /// <param name="app">The application.</param>
    public static void MapLocators(WebApplication app)
    {
        ArgumentNullException.ThrowIfNull(app);

        // Under /rest/services, governed by each locator item's own sharing, checked in the filter before every
        // resource (ADR-018 condition 5), as a 3D object layer's FeatureServer is.
        RouteGroupBuilder group = app
            .MapGroup(LocatorRoot)
            .AddEndpointFilter(LocatorFilter)
            .Governed(SharingGovernedExtensions.ByService);

        MapResources(group);
    }

    /// <summary>The address a locator's service answers at.</summary>
    /// <param name="origin">The server's origin with its path base.</param>
    /// <param name="id">The locator's id.</param>
    /// <returns>The absolute <c>…/GeocodeServer</c> address.</returns>
    internal static string LocatorAddress(string origin, string id) => $"{origin}/rest/services/locators/{id}/GeocodeServer";

    /// <summary>The locator item an id names, when this caller may read it; null otherwise.</summary>
    internal static async Task<Document?> ReadableLocatorAsync(
        HttpContext context, IDocumentStore documents, string? id, CancellationToken cancellation)
    {
        string lower = (id ?? string.Empty).ToLowerInvariant();
        Document? document = WebMaps.IsId(lower) ? await documents.FindAsync(lower, cancellation).ConfigureAwait(false) : null;
        RequestPrincipal current = context.Features.Get<RequestPrincipal>()!;

        return document is not null && Documents.IsLocator(document.Kind)
            && LayerAccess.Evaluate(document.Sharing, document.Owner, current.Principal, current.Authorization, document.SharedWith).IsAllowed()
                ? document
                : null;
    }

    private static async ValueTask<object?> LocatorFilter(EndpointFilterInvocationContext invocation, EndpointFilterDelegate next)
    {
        HttpContext context = invocation.HttpContext;
        CancellationToken cancellation = context.RequestAborted;
        IDocumentStore documents = context.RequestServices.GetRequiredService<IDocumentStore>();
        LocatorIndexes indexes = context.RequestServices.GetRequiredService<LocatorIndexes>();
        string? id = context.Request.RouteValues["id"]?.ToString();

        if (await ReadableLocatorAsync(context, documents, id, cancellation).ConfigureAwait(false) is not { } document)
        {
            // The same answer for a locator that is private and one that does not exist.
            return TokenRequired.Applies(context)
                ? TokenRequired.Result(context)
                : Results.Json(
                    new { error = new { code = 404, message = "Service not found.", details = Array.Empty<string>() } },
                    statusCode: StatusCodes.Status404NotFound);
        }

        LocatorDefinition? definition = LocatorDefinition.Read(
            await documents.ContentAsync(document.Id, cancellation).ConfigureAwait(false), out string? unreadable);

        if (definition is null)
        {
            return Failure(500, unreadable!);
        }

        (IndexGeocoder? index, int status, string? why) =
            await indexes.GetAsync(document, definition, force: false, cancellation).ConfigureAwait(false);

        if (index is null)
        {
            return Failure(status, why ?? "The locator's index could not be built.");
        }

        context.Items[EngineItem] = new GeocodeEngine(
            index,
            document.Title,
            document.Title,
            Described(document.Title, index.Index),
            string.Empty,
            indexes.Settings.MaxBatchSize,
            indexes.Settings.SuggestedBatchSize,
            Strict: true,
            Streets: index.Index.SegmentCount > 0);

        return await next(invocation).ConfigureAwait(false);
    }

    /// <summary>What the service says of itself: what it holds, and how a number is found in it.</summary>
    private static string Described(string title, AddressIndex index)
    {
        string holds = string.Join(" and ", new[]
        {
            index.Count > 0 || index.SegmentCount == 0 ? $"{index.Count} address points" : null,
            index.SegmentCount > 0 ? $"{index.SegmentCount} street lines" : null,
        }.OfType<string>());
        return $"Finds addresses in '{title}': {holds} of this organization's own layers, matched by a locator this server builds (ADR-326, ADR-380). "
            + "Turkish and English addresses, misspellings and abbreviations are matched. "
            + (index.SegmentCount == 0 ? "House numbers are found where the layer has them."
                : "A house number without a point of its own is put along its street, between the ends of the street's address range, and two street names find where they meet.");
    }

    private static IResult Failure(int status, string message) =>
        Results.Json(new { error = new { code = status, message, details = Array.Empty<string>() } }, statusCode: status);

    // ---------- what a locator does not implement (ADR-326 §5.6) ----------

    /// <summary>A parameter this engine does not implement, and the value it accepts as meaning nothing, if any.</summary>
    private readonly record struct NotServed(string Name, string? Harmless, string Why);

    private const string OneCountry = "this locator's addresses are one organization's own and carry no country to filter by";
    private const string OneLocation = "each address here has one point, so there is no street-side location to choose";
    private const string OneLabel = "this locator writes one label for each address";
    private const string NotBuilt = "this locator does not implement it";

    private static readonly NotServed[] FindUnimplemented =
    [
        new("sourceCountry", null, OneCountry),
        new("countryCode", null, OneCountry),
        new("postalExt", null, "this locator matches postal codes whole"),
        // matchOutOfRange and locationType are not here, and no list below has them. locationType chooses between an
        // address's rooftop and street-side points, and each address here has one point, answered for either value.
        // The ArcGIS API for Python sends both locationType=street and matchOutOfRange on every geocode (observed
        // 2026-12-08), so refusing either refused that client outright. matchOutOfRange is read since ADR-380.
        new("preferredLabelValues", null, OneLabel),
        new("searchWithin", null, NotBuilt),
        new("start", null, NotBuilt),
        new("num", null, NotBuilt),
        new("matchID", null, NotBuilt),
        new("matchIDFormat", null, NotBuilt),
        new("returnMatchNarrative", "false", NotBuilt),
        new("comprehensiveZoneMatch", "false", NotBuilt),
        new("returnPrimaryMatchID", "false", NotBuilt),
        // The one type there is to leave out is `virtual`, streets that nearly meet, and an intersection here is where lines do meet.
        new("excludeIntersectionType", "virtual", "the only type of intersection that can be left out is 'virtual'"),
    ];

    private static readonly NotServed[] SuggestUnimplemented =
    [
        new("sourceCountry", null, OneCountry),
        new("countryCode", null, OneCountry),
        new("preferredLabelValues", null, OneLabel),
    ];

    private static readonly NotServed[] ReverseUnimplemented =
    [
        new("preferredLabelValues", null, OneLabel),
    ];

    private static readonly NotServed[] BatchUnimplemented =
    [
        new("sourceCountry", null, OneCountry),
        new("preferredLabelValues", null, OneLabel),
    ];

    /// <summary>The refusal of the first parameter sent that this engine does not implement, or null.</summary>
    private static IResult? Unimplemented(Func<string, string?> p, NotServed[] list)
    {
        foreach (NotServed parameter in list)
        {
            if (p(parameter.Name) is not { } value || string.IsNullOrWhiteSpace(value))
            {
                continue;
            }

            if (parameter.Harmless is { } harmless && value.Trim().Equals(harmless, StringComparison.OrdinalIgnoreCase))
            {
                continue;
            }

            return BadRequest($"'{parameter.Name}' is not served by this locator: {parameter.Why}.", "Send the request without it.");
        }

        return null;
    }

    // ---------- the portal's locators (ADR-326 §5.7) ----------

    /// <summary>The portal's locator order as stored, or null when it was never set.</summary>
    internal static async Task<List<string>?> LocatorOrderAsync(IServerSettingStore store, CancellationToken cancellation)
    {
        if (await store.ReadAsync(LocatorOrderSetting, cancellation).ConfigureAwait(false) is not { Value: { Length: > 0 } value })
        {
            return null;
        }

        try
        {
            return JsonSerializer.Deserialize<List<string>>(value) ?? [];
        }
        catch (JsonException)
        {
            return null;
        }
    }

    /// <summary>
    /// The entries of <c>portals/self</c> <c>helperServices.geocode</c> — ADR-326 §5.7: ADR-258's Photon service and the
    /// locators, in the order an administrator set, each only to a caller who may use it.
    /// </summary>
    /// <param name="context">The request.</param>
    /// <param name="current">Who is asking.</param>
    /// <param name="origin">The server's origin with its path base.</param>
    /// <param name="cancellation">Cancellation.</param>
    /// <returns>The entries; empty when there are none.</returns>
    internal static async Task<List<Dictionary<string, object?>>> PortalLocatorsAsync(
        HttpContext context, RequestPrincipal current, string origin, CancellationToken cancellation)
    {
        GeocoderSettings? photon = context.RequestServices.GetService<GeocoderSettings>();
        List<string> order;

        try
        {
            order = await LocatorOrderAsync(context.RequestServices.GetRequiredService<IServerSettingStore>(), cancellation)
                .ConfigureAwait(false) ?? [PhotonEntry];
        }
        catch (System.Data.Common.DbException)
        {
            // The store unreachable: Photon alone, as before locators existed.
            order = [PhotonEntry];
        }

        List<Dictionary<string, object?>> entries = [];
        IDocumentStore? documents = context.RequestServices.GetService<IDocumentStore>();

        foreach (string entry in order.Distinct(StringComparer.Ordinal))
        {
            if (entry == PhotonEntry)
            {
                if (PortalLocator(photon, current, origin) is { } own)
                {
                    entries.Add(own);
                }

                continue;
            }

            Document? document;

            try
            {
                document = documents is null ? null : await ReadableLocatorAsync(context, documents, entry, cancellation).ConfigureAwait(false);
            }
            catch (System.Data.Common.DbException)
            {
                document = null;
            }

            if (document is not null)
            {
                entries.Add(new Dictionary<string, object?>(StringComparer.Ordinal)
                {
                    ["url"] = LocatorAddress(origin, document.Id),
                    ["northLat"] = "Ymax",
                    ["southLat"] = "Ymin",
                    ["eastLon"] = "Xmax",
                    ["westLon"] = "Xmin",
                    ["name"] = document.Title,
                    ["singleLineFieldName"] = GeocodeServerWriter.SingleLineField,
                    ["suggest"] = true,
                    ["zoomScale"] = 2000,
                    ["placefinding"] = true,
                    ["batch"] = true,
                });
            }
        }

        return entries;
    }
}
