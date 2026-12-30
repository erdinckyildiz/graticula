using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using Graticula.Api.ArcGis;
using Graticula.Geocoding;
using Graticula.Geocoding.Locators;
using Graticula.Geometries;
using Graticula.Platform.Identity;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;

namespace Graticula.Host.Geocoding;

/// <summary>
/// ArcGIS's GeocodeServer over the configured <see cref="IGeocoder"/> — ADR-258.
/// </summary>
/// <remarks>
/// <para>
/// <b>Five resources, and only when a geocoder is configured</b>: the service, <c>findAddressCandidates</c>,
/// <c>suggest</c>, <c>reverseGeocode</c> and <c>geocodeAddresses</c>, under <see cref="GeocoderSettings.Path"/>. A deployment that never
/// set <c>Graticula:Geocoding:PhotonUrl</c> has no route here and no entry in the directory — absent, not a
/// service that answers 503 for ever (Q-226, owner decision 2026-11-02).
/// </para>
/// <para>
/// <b>WGS 84 at the engine, any reference at the door.</b> A <c>location</c> or <c>searchExtent</c> in another
/// reference is projected to 4326 before the engine is asked, and the answers are projected to <c>outSR</c>
/// after, through the same <see cref="IProjector"/> every other face uses.
/// </para>
/// <para>
/// <b>An engine that does not answer is a 503 with a sentence</b>, not a 500 and not a stack trace — the
/// service exists, and what is missing is the thing behind it.
/// </para>
/// </remarks>
internal static partial class GeocodeServerEndpoints
{
    private static readonly string[] GetOrPost = ["GET", "POST"];

    private const int Wgs84 = 4326;

    /// <summary>Maps the service, when one is configured.</summary>
    /// <param name="app">The application.</param>
    /// <param name="settings">The geocoder's settings, or null when none is configured — and then nothing is mapped.</param>
    public static void Map(WebApplication app, GeocoderSettings? settings)
    {
        ArgumentNullException.ThrowIfNull(app);

        if (settings is null)
        {
            return;
        }

        RouteGroupBuilder group = app
            .MapGroup(GeocoderSettings.Path)
            .AddEndpointFilter(SharingFilter)
            .Governed(SharingGovernedExtensions.ByConfiguration);

        MapResources(group);
    }

    /// <summary>
    /// The five resources of a GeocodeServer, under a group whose filter has chosen the engine (<see cref="EngineItem"/>) —
    /// ADR-326 §5.2: one surface for ADR-258's service and every locator.
    /// </summary>
    /// <param name="group">The group, with its sharing filter.</param>
    internal static void MapResources(RouteGroupBuilder group)
    {
        ArgumentNullException.ThrowIfNull(group);
        group.MapMethods("", GetOrPost, Describe);
        group.MapMethods("/findAddressCandidates", GetOrPost, FindAddressCandidatesAsync);
        group.MapMethods("/suggest", GetOrPost, SuggestAsync);
        group.MapMethods("/reverseGeocode", GetOrPost, ReverseGeocodeAsync);
        group.MapMethods("/geocodeAddresses", GetOrPost, GeocodeAddressesAsync);
    }

    /// <summary>
    /// The entry <c>portals/self</c> names in <c>helperServices.geocode</c> — the organisation's locator — or null when
    /// there is none or this caller may not use it (ADR-258 §5.8).
    /// </summary>
    /// <param name="settings">The geocoder's settings, or null.</param>
    /// <param name="current">Who is asking.</param>
    /// <param name="origin">The address this server is reached at, with its path base.</param>
    /// <returns>The entry, or null.</returns>
    /// <remarks>
    /// <b>The shape a portal gives its locators</b> — read from ArcGIS Online's own <c>portals/self</c>, which is a
    /// public document: the service's <c>url</c>, the four candidate attributes that hold a match's extent
    /// (<c>northLat</c> <c>Ymax</c> and so on, which this service writes), a <c>name</c>, and what it does —
    /// <c>placefinding</c>, <c>suggest</c>, <c>batch</c>. <b><c>singleLineFieldName</c> is not in that document and is
    /// not optional</b>: the Maps SDK's Search widget (4.30) makes a source of each entry, and for any locator but Esri's
    /// World one it made none until the entry named its single-line field — measured 2026-11-03 against a portal
    /// document varied one field at a time (ADR-258 §6). <c>zoomScale</c> is the scale a client zooms to on a match
    /// without an extent; every match here has one, and 10000 is the value Enterprise's documentation shows (INFERRED).
    /// <b>Named only to a caller it would answer</b>, by the rule the service applies to itself, as the geometry
    /// service is: a link that leads to a 404 is worse than no link.
    /// </remarks>
    internal static Dictionary<string, object?>? PortalLocator(GeocoderSettings? settings, RequestPrincipal current, string origin) =>
        settings is null || !Allowed(settings, current)
            ? null
            : new Dictionary<string, object?>(StringComparer.Ordinal)
            {
                ["url"] = origin + GeocoderSettings.Path,
                ["northLat"] = "Ymax",
                ["southLat"] = "Ymin",
                ["eastLon"] = "Xmax",
                ["westLon"] = "Xmin",
                ["name"] = "Photon geocoder (OpenStreetMap)",
                ["singleLineFieldName"] = GeocodeServerWriter.SingleLineField,
                ["suggest"] = true,
                ["zoomScale"] = 10000,
                ["placefinding"] = true,
                ["batch"] = true,
            };

    /// <summary>Whether the services directory lists the geocode service in <paramref name="folder"/> to this caller.</summary>
    /// <param name="settings">The geocoder's settings, or null.</param>
    /// <param name="folder">The folder being listed, or null for the root.</param>
    /// <param name="current">Who is asking.</param>
    /// <returns>Whether it is listed.</returns>
    internal static bool DirectoryLists(GeocoderSettings? settings, string? folder, RequestPrincipal current) =>
        settings is not null
        && string.Equals(folder, GeocoderSettings.Folder, StringComparison.OrdinalIgnoreCase)
        && Allowed(settings, current);

    internal static bool Allowed(GeocoderSettings settings, RequestPrincipal current) =>
        LayerAccess.Evaluate(settings.Sharing, null, current.Principal, current.Authorization).IsAllowed();

    private const string RefusalMessage =
        "No service 'Utilities/Geocode/GeocodeServer' is visible to you. It may not exist, or it may not be "
        + "shared with you — this response is deliberately the same for both.";

    private static async ValueTask<object?> SharingFilter(
        EndpointFilterInvocationContext invocation, EndpointFilterDelegate next)
    {
        HttpContext context = invocation.HttpContext;
        GeocoderSettings settings = context.RequestServices.GetRequiredService<GeocoderSettings>();

        RequestPrincipal current = context.Features.Get<RequestPrincipal>()
            ?? throw new InvalidOperationException(
                "No principal was resolved for this request. The authentication middleware must run before any "
                + "endpoint, including for anonymous callers.");

        if (Allowed(settings, current))
        {
            context.Items[EngineItem] = new GeocodeEngine(
                context.RequestServices.GetRequiredService<IGeocoder>(), "Photon", "Photon", Description: null,
                GeocodeServerWriter.Attribution, settings.MaxBatchSize, settings.SuggestedBatchSize, Strict: false);
            return await next(invocation).ConfigureAwait(false);
        }

        // 404 rather than 403, as every unshared service answers; a caller with no token is challenged instead.
        return TokenRequired.Applies(context)
            ? TokenRequired.Result(context)
            : Results.Json(
                new { error = new { code = 404, message = RefusalMessage, details = Array.Empty<string>() } },
                statusCode: StatusCodes.Status404NotFound);
    }

    // ---------- the engine ----------

    /// <summary>The key the engine a request is answered by is left under in <see cref="HttpContext.Items"/>.</summary>
    internal const string EngineItem = "graticula.geocode-engine";

    /// <summary>
    /// What answers a GeocodeServer request — ADR-326 §5.2: one surface, two engines. Each service's filter decides it
    /// and leaves it on the request; every parameter is read and every answer written by the same handlers.
    /// </summary>
    /// <param name="Geocoder">The engine.</param>
    /// <param name="Engine">What it is called in the service's description — <c>Photon</c>, or a locator's title.</param>
    /// <param name="LocName">What candidates carry as <c>Loc_name</c>.</param>
    /// <param name="Description">The service's <c>serviceDescription</c>, or null for Photon's own sentence.</param>
    /// <param name="Copyright">The service's <c>copyrightText</c>.</param>
    /// <param name="MaxBatchSize">The most records one <c>geocodeAddresses</c> request geocodes.</param>
    /// <param name="SuggestedBatchSize">The batch size a client is advised to send.</param>
    /// <param name="Strict">
    /// Whether the parameters this engine does not implement are refused by name (ADR-326 §5.6) — a locator's; Photon's
    /// service keeps ADR-258's acceptance as it was.
    /// </param>
    /// <param name="Streets">Whether it has streets of its own, with house numbers along them and places where they meet (ADR-380).</param>
    internal sealed record GeocodeEngine(
        IGeocoder Geocoder,
        string Engine,
        string LocName,
        string? Description,
        string Copyright,
        int MaxBatchSize,
        int SuggestedBatchSize,
        bool Strict,
        bool Streets = false);

    /// <summary>The engine this request's service filter chose.</summary>
    private static GeocodeEngine EngineOf(HttpContext context) =>
        context.Items[EngineItem] as GeocodeEngine
        ?? throw new InvalidOperationException("A GeocodeServer handler ran without its service's filter choosing an engine.");

    // ---------- the service ----------

    private static IResult Describe(HttpContext context)
    {
        GeocodeEngine engine = EngineOf(context);
        Dictionary<string, object?> document = GeocodeServerWriter.ServiceDocument(
            FeatureServerMetadataWriter.CurrentVersion, engine.Engine, engine.MaxBatchSize, engine.SuggestedBatchSize,
            engine.Description, engine.Copyright, engine.Streets ? string.Join(' ', AddressIndex.Connectors) : null);

        if (RestDirectory.WantsHtml(context.Request.Query["f"], context.Request.Headers.Accept))
        {
            string root = context.Request.Path.Value!.TrimEnd('/');

            return Results.Content(
                RestDirectory.Document(
                    context.Request.Path,
                    $"{(engine.Strict ? engine.Engine : "Geocode")} (GeocodeServer)",
                    document,
                    [
                        ("findAddressCandidates", $"{root}/findAddressCandidates"),
                        ("suggest", $"{root}/suggest"),
                        ("reverseGeocode", $"{root}/reverseGeocode"),
                        ("geocodeAddresses", $"{root}/geocodeAddresses"),
                    ],
                    "Supported operations"),
                "text/html; charset=utf-8");
        }

        return Results.Json(document);
    }

    // ---------- findAddressCandidates ----------

    private static async Task<IResult> FindAddressCandidatesAsync(
        HttpContext context, IProjector projector, CancellationToken cancellation)
    {
        Func<string, string?> p = await ArcGisParameters.LookupAsync(context, cancellation).ConfigureAwait(false);
        GeocodeEngine engine = EngineOf(context);
        IGeocoder geocoder = engine.Geocoder;

        if (engine.Strict && Unimplemented(p, FindUnimplemented) is { } unimplemented)
        {
            return unimplemented;
        }

        // `SingleLine` is matched without regard to case, so `singleLine` — what the Maps SDK sends — is the same name.
        string? line = p(GeocodeServerWriter.SingleLineField);

        if (string.IsNullOrWhiteSpace(line))
        {
            line = string.Join(", ", GeocodeServerWriter.AddressFields
                .Select(p)
                .Where(v => !string.IsNullOrWhiteSpace(v))
                .Select(v => v!.Trim()));
        }

        if (string.IsNullOrWhiteSpace(line))
        {
            return BadRequest(
                "SingleLine, or at least one of the address fields, is required.",
                $"Address fields: {string.Join(", ", GeocodeServerWriter.AddressFields)}.");
        }

        if (!TryCount(p("maxLocations"), GeocodeServerWriter.DefaultLocations, GeocodeServerWriter.MaximumLocations,
                "maxLocations", out int max, out IResult? refusal)
            || !TryReference(p("outSR"), Wgs84, "outSR", out int outWkid, out refusal))
        {
            return refusal!;
        }

        (bool locationOk, (double, double)? near, refusal) =
            await LocationAsync(p("location"), projector, required: false, cancellation).ConfigureAwait(false);

        if (!locationOk)
        {
            return refusal!;
        }

        (bool extentOk, GeocodeBox? within, refusal) =
            await SearchExtentAsync(p("searchExtent"), projector, cancellation).ConfigureAwait(false);

        if (!extentOk)
        {
            return refusal!;
        }

        if (!TryFilters(p, engine, out IReadOnlySet<GeocodePlaceKind>? kinds, out IReadOnlySet<string>? countries, out refusal)
            || !TrySwitch(p, "matchOutOfRange", true, out bool outOfRange, out refusal)
            || !TrySwitch(p, "interpolatePointAddress", false, out bool betweenPoints, out refusal)
            || !TryDistance(p("distance"), near is not null, out double? radius, out refusal))
        {
            return refusal!;
        }

        string? magicKey = p("magicKey") is { Length: > 0 } key ? key.Trim() : null;

        // <b>A suggestion's key is found again by searching its text</b>: Photon has no lookup by OpenStreetMap id,
        // and the Maps SDK sends the suggestion's text with its key. Asked for a few more than one so the suggested
        // place is among them even when the text is shared by several — and more when `distance` will reorder them,
        // so the near ones Photon ranked lower are there to be lifted.
        int asked = magicKey is not null ? Math.Max(max, 10)
            : radius is not null ? Math.Min(GeocodeServerWriter.MaximumLocations, Math.Max(max * 2, 20))
            : max;

        IReadOnlyList<GeocodePlace> places;

        try
        {
            places = await geocoder.SearchAsync(
                    new GeocodeSearch(line.Trim(), asked, near, within, p("langCode"), With(kinds, betweenPoints), countries)
                    {
                        OutOfRange = outOfRange, BetweenPoints = betweenPoints,
                    },
                    cancellation)
                .ConfigureAwait(false);
        }
        catch (GeocoderUnavailableException e)
        {
            return Unavailable(context, e);
        }

        List<(GeocodePlace Place, double Score)> scored;

        if (magicKey is not null
            && places.FirstOrDefault(place => string.Equals(place.Key, magicKey, StringComparison.Ordinal)) is { } chosen)
        {
            // The caller picked this one from a suggestion: it is the match, wholly.
            scored = [(chosen, 100.0)];
        }
        else
        {
            // Stable, so Photon's own ranking — which knows importance — orders places that score alike.
            // <b>`distance` boosts, it does not filter</b> — the reference: the radius around `location` within which
            // candidates are boosted so the closest are returned first. So the places inside it come first, each
            // group in score order, and the places outside it are still answered (ADR-258 §5.8, INFERRED).
            scored =
            [
                .. places
                    .Select(place => (Place: place, Score: place.Score ?? GeocodeServerWriter.Score(line, place)))
                    .OrderBy(c => radius is { } r && near is { } at
                        && GeocodeServerWriter.DistanceMeters(at.Item1, at.Item2, c.Place.Longitude, c.Place.Latitude) > r
                            ? 1
                            : 0)
                    .ThenByDescending(c => c.Score)
                    .Take(max),
            ];
        }

        // One projection call for every point and extent corner, rather than one per candidate.
        List<double> lonLat = [];

        foreach ((GeocodePlace place, _) in scored)
        {
            GeocodeBox box = GeocodeServerWriter.ExtentOf(place);
            lonLat.AddRange([place.Longitude, place.Latitude, box.West, box.South, box.East, box.North]);
        }

        (bool projectedOk, double[] xy, refusal) =
            await FromWgs84Async(lonLat, outWkid, projector, cancellation).ConfigureAwait(false);

        if (!projectedOk)
        {
            return refusal!;
        }

        string? outFields = p("outFields");
        List<object> candidates = [];

        for (int i = 0; i < scored.Count; i++)
        {
            (GeocodePlace place, double score) = scored[i];
            int at = i * 6;

            double? distance = near is { } from
                ? GeocodeServerWriter.DistanceMeters(from.Item1, from.Item2, place.Longitude, place.Latitude)
                : null;

            GeocodeBox extent = new(
                Math.Min(xy[at + 2], xy[at + 4]), Math.Min(xy[at + 3], xy[at + 5]),
                Math.Max(xy[at + 2], xy[at + 4]), Math.Max(xy[at + 3], xy[at + 5]));

            Dictionary<string, object?> attributes =
                GeocodeServerWriter.Attributes(place, score, xy[at], xy[at + 1], extent, distance, engine.LocName, place.Status);

            candidates.Add(new Dictionary<string, object?>(StringComparer.Ordinal)
            {
                ["address"] = attributes["Match_addr"],
                ["location"] = new { x = xy[at], y = xy[at + 1] },
                ["score"] = score,
                ["attributes"] = GeocodeServerWriter.Choose(attributes, outFields),
                ["extent"] = new { xmin = extent.West, ymin = extent.South, xmax = extent.East, ymax = extent.North },
            });
        }

        return Answer(context, "findAddressCandidates", new Dictionary<string, object?>(StringComparer.Ordinal)
        {
            ["spatialReference"] = GeocodeServerWriter.SpatialReference(outWkid),
            ["candidates"] = candidates,
        });
    }

    // ---------- suggest ----------

    private static async Task<IResult> SuggestAsync(
        HttpContext context, IProjector projector, CancellationToken cancellation)
    {
        Func<string, string?> p = await ArcGisParameters.LookupAsync(context, cancellation).ConfigureAwait(false);
        GeocodeEngine engine = EngineOf(context);
        IGeocoder geocoder = engine.Geocoder;

        if (engine.Strict && Unimplemented(p, SuggestUnimplemented) is { } unimplemented)
        {
            return unimplemented;
        }

        if (p("text") is not { } text || string.IsNullOrWhiteSpace(text))
        {
            return BadRequest("'text' is required: the characters typed so far.");
        }

        if (!TryCount(p("maxSuggestions"), GeocodeServerWriter.DefaultSuggestions,
                GeocodeServerWriter.MaximumSuggestions, "maxSuggestions", out int max, out IResult? refusal))
        {
            return refusal!;
        }

        (bool locationOk, (double, double)? near, refusal) =
            await LocationAsync(p("location"), projector, required: false, cancellation).ConfigureAwait(false);

        if (!locationOk)
        {
            return refusal!;
        }

        (bool extentOk, GeocodeBox? within, refusal) =
            await SearchExtentAsync(p("searchExtent"), projector, cancellation).ConfigureAwait(false);

        if (!extentOk)
        {
            return refusal!;
        }

        if (!TryFilters(p, engine, out IReadOnlySet<GeocodePlaceKind>? kinds, out IReadOnlySet<string>? countries, out refusal))
        {
            return refusal!;
        }

        IReadOnlyList<GeocodePlace> places;

        try
        {
            places = await geocoder.SearchAsync(
                    new GeocodeSearch(text.Trim(), max, near, within, p("langCode"), kinds, countries), cancellation)
                .ConfigureAwait(false);
        }
        catch (GeocoderUnavailableException e)
        {
            return Unavailable(context, e);
        }

        return Answer(context, "suggest", new Dictionary<string, object?>(StringComparer.Ordinal)
        {
            ["suggestions"] = places
                .Take(max)
                .Select(place => new Dictionary<string, object?>(StringComparer.Ordinal)
                {
                    ["text"] = GeocodeServerWriter.Labels(place).Long,
                    ["magicKey"] = GeocodeServerWriter.MagicKey(place) ?? string.Empty,
                    ["isCollection"] = false,
                })
                .ToArray(),
        });
    }

    // ---------- reverseGeocode ----------

    private static async Task<IResult> ReverseGeocodeAsync(
        HttpContext context, IProjector projector, CancellationToken cancellation)
    {
        Func<string, string?> p = await ArcGisParameters.LookupAsync(context, cancellation).ConfigureAwait(false);
        GeocodeEngine engine = EngineOf(context);
        IGeocoder geocoder = engine.Geocoder;
        bool returnInput = false;
        IReadOnlySet<GeocodePlaceKind>? wanted = null;
        bool single = false;

        if (engine.Strict)
        {
            if (Unimplemented(p, ReverseUnimplemented) is { } unimplemented)
            {
                return unimplemented;
            }

            // The kinds of feature this locator has; any other is refused by name rather than answered with a kind that
            // was not asked for (ADR-326 §5.6, ADR-380 §5.6).
            if (!TryFeatureTypes(p("featureTypes"), engine.Streets, out wanted, out single, out IResult? unknown))
            {
                return unknown!;
            }

            if (p("returnInputLocation") is { Length: > 0 } returning
                && !bool.TryParse(returning, out returnInput))
            {
                return BadRequest("'returnInputLocation' is true or false.");
            }
        }

        string? location = p("location");

        if (!TryPoint(location, out double x, out double y, out int inWkid, out IResult? refusal))
        {
            return refusal!;
        }

        // The answer is in outSR when one is named, otherwise in the reference the location came in — INFERRED,
        // ADR-258 §5: a client that sent Web Mercator expects Web Mercator back.
        if (!TryReference(p("outSR"), inWkid, "outSR", out int outWkid, out refusal))
        {
            return refusal!;
        }

        // The reference: one feature type alone is looked for within 500 metres.
        double? distance = single ? 500 : null;

        if (p("distance") is { Length: > 0 } rawDistance)
        {
            if (!double.TryParse(rawDistance, NumberStyles.Float, CultureInfo.InvariantCulture, out double d)
                || d <= 0 || double.IsInfinity(d))
            {
                return BadRequest("'distance' must be a positive number of metres.");
            }

            if (engine.Strict && d > IndexGeocoder.MaximumRadiusMeters)
            {
                return BadRequest(
                    $"'distance' is at most {IndexGeocoder.MaximumRadiusMeters:0} metres for this locator.");
            }

            distance = d;
        }

        (bool ok, double[] lonLat, refusal) =
            await ToWgs84Async([x, y], inWkid, projector, cancellation).ConfigureAwait(false);

        if (!ok)
        {
            return refusal!;
        }

        GeocodePlace? place;

        try
        {
            place = await geocoder.ReverseAsync(lonLat[0], lonLat[1], distance, p("langCode"), wanted, cancellation)
                .ConfigureAwait(false);
        }
        catch (GeocoderUnavailableException e)
        {
            return Unavailable(context, e);
        }

        if (place is null)
        {
            // The reference's own refusal for a position with nothing near it.
            return BadRequest(
                "Cannot perform query. Invalid query parameters.",
                "Unable to find address for the specified location.");
        }

        (ok, double[] xy, refusal) =
            await FromWgs84Async([place.Longitude, place.Latitude], outWkid, projector, cancellation).ConfigureAwait(false);

        if (!ok)
        {
            return refusal!;
        }

        Dictionary<string, object?> address = GeocodeServerWriter.ReverseAddress(place, engine.LocName);

        // A locator answers outFields as findAddressCandidates does; Photon's answer stays whole, as ADR-258 wrote it.
        if (engine.Strict && p("outFields") is { Length: > 0 } outFields && outFields.Trim() != "*")
        {
            address = GeocodeServerWriter.Choose(address, outFields);
        }

        Dictionary<string, object?> reversed = new(StringComparer.Ordinal)
        {
            ["address"] = address,
            ["location"] = new Dictionary<string, object?>(StringComparer.Ordinal)
            {
                ["x"] = xy[0],
                ["y"] = xy[1],
                ["spatialReference"] = GeocodeServerWriter.SpatialReference(outWkid),
            },
        };

        // The reference: returnInputLocation answers the location that was sent, as it was sent.
        if (returnInput)
        {
            reversed["inputLocation"] = new Dictionary<string, object?>(StringComparer.Ordinal)
            {
                ["x"] = x,
                ["y"] = y,
                ["spatialReference"] = GeocodeServerWriter.SpatialReference(inWkid),
            };
        }

        return Answer(context, "reverseGeocode", reversed);
    }

    // ---------- geocodeAddresses ----------

    /// <summary>
    /// <c>geocodeAddresses</c>: a table of addresses, each answered with its best candidate or as unmatched —
    /// ADR-258 §5.8.
    /// </summary>
    /// <remarks>
    /// <para>
    /// <b>Written from the reference's description of the operation</b>: <c>addresses</c> is a record set whose
    /// records' <c>attributes</c> carry an <c>OBJECTID</c> and either <c>SingleLine</c> or the address fields; each
    /// answer carries the <c>OBJECTID</c> back as <c>ResultID</c>; an unmatched record has no <c>location</c>, an empty
    /// <c>address</c>, score 0 and <c>Status</c> <c>U</c>; and records past <c>MaxBatchSize</c> are not geocoded.
    /// </para>
    /// <para>
    /// <b>Bounded against the engine</b>: at most <see cref="GeocoderSettings.BatchConcurrency"/> records are asked at
    /// once, each with the configured deadline. <b>One record's failure is that record's</b> — unmatched — while the
    /// rest are answered; <b>an engine that is down is the batch's</b>: when the first records asked have all failed
    /// and none has succeeded, the remaining ones are not sent and the request is a 503 like any other operation's,
    /// rather than a table of a thousand unmatched rows after a thousand timeouts.
    /// </para>
    /// <para>
    /// The answer is in the order the records came in, as well as keyed by <c>ResultID</c>: the ArcGIS API for
    /// Python pairs answers with its input by position.
    /// </para>
    /// </remarks>
    private static async Task<IResult> GeocodeAddressesAsync(
        HttpContext context, IProjector projector, CancellationToken cancellation)
    {
        Func<string, string?> p = await ArcGisParameters.LookupAsync(context, cancellation).ConfigureAwait(false);
        GeocodeEngine engine = EngineOf(context);
        IGeocoder geocoder = engine.Geocoder;

        if (engine.Strict && Unimplemented(p, BatchUnimplemented) is { } unimplemented)
        {
            return unimplemented;
        }

        if (!TryRecords(p("addresses"), out List<(object Id, string Line)> records, out IResult? refusal)
            || !TryReference(p("outSR"), Wgs84, "outSR", out int outWkid, out refusal)
            || !TryFilters(p, engine, out IReadOnlySet<GeocodePlaceKind>? kinds, out IReadOnlySet<string>? countries, out refusal)
            || !TrySwitch(p, "matchOutOfRange", true, out bool outOfRange, out refusal)
            || !TrySwitch(p, "interpolatePointAddress", false, out bool betweenPoints, out refusal))
        {
            return refusal!;
        }

        (bool extentOk, GeocodeBox? within, refusal) =
            await SearchExtentAsync(p("searchExtent"), projector, cancellation).ConfigureAwait(false);

        if (!extentOk)
        {
            return refusal!;
        }

        // The reference: records past MaxBatchSize are not geocoded. They are not answered either, so a client that
        // split its table by the advertised size never meets this, and one that did not sees which rows came back.
        if (records.Count > engine.MaxBatchSize)
        {
            records.RemoveRange(engine.MaxBatchSize, records.Count - engine.MaxBatchSize);
        }

        string? language = p("langCode");
        (GeocodePlace Place, double Score)?[] best;

        try
        {
            best = await BestAsync(geocoder, [.. records.Select(r => r.Line)], within, language, With(kinds, betweenPoints), countries, cancellation,
                    outOfRange, betweenPoints)
                .ConfigureAwait(false);
        }
        catch (GeocoderUnavailableException e)
        {
            // Nothing the engine was asked was answered: that is the engine, not the records.
            return Unavailable(context, e);
        }

        List<double> lonLat = [];

        foreach ((GeocodePlace Place, double Score)? match in best)
        {
            if (match is { Place: var place })
            {
                GeocodeBox box = GeocodeServerWriter.ExtentOf(place);
                lonLat.AddRange([place.Longitude, place.Latitude, box.West, box.South, box.East, box.North]);
            }
        }

        (bool projectedOk, double[] xy, refusal) =
            await FromWgs84Async(lonLat, outWkid, projector, cancellation).ConfigureAwait(false);

        if (!projectedOk)
        {
            return refusal!;
        }

        string? outFields = p("outFields");
        List<object> locations = new(records.Count);
        int at = 0;

        for (int i = 0; i < records.Count; i++)
        {
            if (best[i] is not { } match)
            {
                locations.Add(new Dictionary<string, object?>(StringComparer.Ordinal)
                {
                    ["address"] = string.Empty,
                    ["score"] = 0.0,
                    ["attributes"] = GeocodeServerWriter.BatchAttributes(
                        records[i].Id, GeocodeServerWriter.UnmatchedAttributes(), outFields),
                });

                continue;
            }

            GeocodeBox extent = new(
                Math.Min(xy[at + 2], xy[at + 4]), Math.Min(xy[at + 3], xy[at + 5]),
                Math.Max(xy[at + 2], xy[at + 4]), Math.Max(xy[at + 3], xy[at + 5]));

            Dictionary<string, object?> attributes =
                GeocodeServerWriter.Attributes(match.Place, match.Score, xy[at], xy[at + 1], extent, null, engine.LocName, match.Place.Status);

            locations.Add(new Dictionary<string, object?>(StringComparer.Ordinal)
            {
                ["address"] = attributes["Match_addr"],
                ["location"] = new { x = xy[at], y = xy[at + 1] },
                ["score"] = match.Score,
                ["attributes"] = GeocodeServerWriter.BatchAttributes(records[i].Id, attributes, outFields),
            });

            at += 6;
        }

        return Answer(context, "geocodeAddresses", new Dictionary<string, object?>(StringComparer.Ordinal)
        {
            ["spatialReference"] = GeocodeServerWriter.SpatialReference(outWkid),
            ["locations"] = locations,
        });
    }

    /// <summary>
    /// The best candidate for each line, or null where the engine found none that matches — shared by
    /// <c>geocodeAddresses</c> and by a table of addresses appended or published (ADR-310).
    /// </summary>
    /// <remarks>
    /// <b>Bounded against the engine</b>: at most <see cref="GeocoderSettings.BatchConcurrency"/> lines are asked at once,
    /// each with the configured deadline. One line's failure is that line's — unmatched — while the rest are answered;
    /// <b>an engine that is down is the batch's</b>: when the first lines asked have all failed and none has succeeded the
    /// remaining ones are not sent and <see cref="GeocoderUnavailableException"/> is thrown, rather than a table of a
    /// thousand unmatched rows after a thousand timeouts. An empty line is not asked.
    /// </remarks>
    internal static async Task<(GeocodePlace Place, double Score)?[]> BestAsync(
        IGeocoder geocoder,
        IReadOnlyList<string> lines,
        GeocodeBox? within,
        string? language,
        IReadOnlySet<GeocodePlaceKind>? kinds,
        IReadOnlySet<string>? countries,
        CancellationToken cancellation,
        bool outOfRange = true,
        bool betweenPoints = false)
    {
        (GeocodePlace Place, double Score)?[] best = new (GeocodePlace, double)?[lines.Count];
        int succeeded = 0;
        int failed = 0;
        string? down = null;

        using CancellationTokenSource stop = CancellationTokenSource.CreateLinkedTokenSource(cancellation);

        try
        {
            await Parallel.ForEachAsync(
                    Enumerable.Range(0, lines.Count),
                    new ParallelOptions { MaxDegreeOfParallelism = GeocoderSettings.BatchConcurrency, CancellationToken = stop.Token },
                    async (i, token) =>
                    {
                        string line = lines[i];

                        if (line.Length == 0)
                        {
                            return;
                        }

                        try
                        {
                            IReadOnlyList<GeocodePlace> places = await geocoder.SearchAsync(
                                    new GeocodeSearch(line, BatchCandidates, null, within, language, kinds, countries) { OutOfRange = outOfRange, BetweenPoints = betweenPoints },
                                    token)
                                .ConfigureAwait(false);

                            Interlocked.Increment(ref succeeded);

                            // The first of the best, so Photon's ranking settles a tie, as findAddressCandidates does.
                            (GeocodePlace Place, double Score)? top = null;

                            foreach (GeocodePlace place in places)
                            {
                                double score = place.Score ?? GeocodeServerWriter.Score(line, place);

                                if (score > 0 && (top is null || score > top.Value.Score))
                                {
                                    top = (place, score);
                                }
                            }

                            best[i] = top;
                        }
                        catch (GeocoderUnavailableException e)
                        {
                            int failures = Interlocked.Increment(ref failed);

                            if (Volatile.Read(ref succeeded) == 0 && failures >= GeocoderSettings.BatchConcurrency)
                            {
                                Interlocked.CompareExchange(ref down, e.Message, null);
                                await stop.CancelAsync().ConfigureAwait(false);
                            }
                            else if (Volatile.Read(ref succeeded) == 0)
                            {
                                Interlocked.CompareExchange(ref down, e.Message, null);
                            }
                        }
                    })
                .ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (!cancellation.IsCancellationRequested && down is not null)
        {
            // The engine is down; thrown below.
        }

        if (succeeded == 0 && failed > 0)
        {
            throw new GeocoderUnavailableException(down ?? "The geocoder did not answer.");
        }

        return best;
    }

    /// <summary>How many places the engine is asked for per batch record; the best of them is the answer.</summary>
    private const int BatchCandidates = 5;

    /// <summary>The records of an <c>addresses</c> record set: each one's <c>OBJECTID</c> and its address as one line.</summary>
    private static bool TryRecords(string? raw, out List<(object Id, string Line)> records, out IResult? refusal)
    {
        records = [];
        refusal = null;

        const string Shape = "'addresses' must be a record set, as {\"records\":[{\"attributes\":{\"OBJECTID\":1,"
            + "\"SingleLine\":\"…\"}}]}, each record with an OBJECTID and SingleLine or the address fields.";

        if (string.IsNullOrWhiteSpace(raw))
        {
            refusal = BadRequest("'addresses' is required.", Shape);
            return false;
        }

        try
        {
            using JsonDocument json = JsonDocument.Parse(raw);

            if (json.RootElement.ValueKind != JsonValueKind.Object
                || !json.RootElement.TryGetProperty("records", out JsonElement list)
                || list.ValueKind != JsonValueKind.Array)
            {
                refusal = BadRequest(Shape);
                return false;
            }

            int index = 0;

            foreach (JsonElement record in list.EnumerateArray())
            {
                if (record.ValueKind != JsonValueKind.Object
                    || !record.TryGetProperty("attributes", out JsonElement attributes)
                    || attributes.ValueKind != JsonValueKind.Object)
                {
                    refusal = BadRequest($"Record {index} has no 'attributes' object.", Shape);
                    return false;
                }

                // Names are matched without regard to case, as the other operations' parameters are.
                Dictionary<string, JsonElement> named = new(StringComparer.OrdinalIgnoreCase);

                foreach (JsonProperty property in attributes.EnumerateObject())
                {
                    named[property.Name] = property.Value;
                }

                object? id = named.TryGetValue("OBJECTID", out JsonElement oid)
                    ? oid.ValueKind switch
                    {
                        JsonValueKind.Number when oid.TryGetInt64(out long whole) => whole,
                        JsonValueKind.String when oid.GetString() is { Length: > 0 } text => text,
                        _ => null,
                    }
                    : null;

                if (id is null)
                {
                    refusal = BadRequest(
                        $"Record {index} has no OBJECTID; each record carries one, and its answer carries it back as ResultID.",
                        Shape);
                    return false;
                }

                string? Text(string name) =>
                    named.TryGetValue(name, out JsonElement value)
                        ? value.ValueKind switch
                        {
                            JsonValueKind.String => value.GetString(),
                            JsonValueKind.Number => value.GetRawText(),
                            _ => null,
                        }
                        : null;

                string line = Text(GeocodeServerWriter.SingleLineField) is { } single && !string.IsNullOrWhiteSpace(single)
                    ? single.Trim()
                    : string.Join(", ", GeocodeServerWriter.AddressFields
                        .Select(Text)
                        .Where(v => !string.IsNullOrWhiteSpace(v))
                        .Select(v => v!.Trim()));

                records.Add((id, line));
                index++;
            }
        }
        catch (JsonException)
        {
            refusal = BadRequest("'addresses' is not JSON.", Shape);
            return false;
        }

        return true;
    }

    /// <summary><c>category</c> and <c>sourceCountry</c>, as the kinds and countries the engine is asked for.</summary>
    /// <summary>A filter that wants addresses wants the interpolated ones too, when the request asks for those.</summary>
    private static IReadOnlySet<GeocodePlaceKind>? With(IReadOnlySet<GeocodePlaceKind>? kinds, bool betweenPoints) =>
        betweenPoints && kinds?.Contains(GeocodePlaceKind.House) == true ? new HashSet<GeocodePlaceKind>(kinds) { GeocodePlaceKind.PointAddressInt } : kinds;

    private static bool TrySwitch(Func<string, string?> p, string name, bool otherwise, out bool value, out IResult? refusal)
    {
        refusal = null;
        value = otherwise;

        if (string.IsNullOrWhiteSpace(p(name)) || bool.TryParse(p(name), out value))
        {
            return true;
        }

        refusal = BadRequest($"'{name}' is true or false.");
        return false;
    }

    private static bool TryFilters(
        Func<string, string?> p,
        GeocodeEngine engine,
        out IReadOnlySet<GeocodePlaceKind>? kinds,
        out IReadOnlySet<string>? countries,
        out IResult? refusal)
    {
        refusal = null;
        countries = null;

        if (!GeocodeServerWriter.TryCategories(p("category"), out kinds, out string? sentence, engine.Streets)
            || !GeocodeServerWriter.TryCountries(p("sourceCountry"), out countries, out sentence))
        {
            refusal = BadRequest(sentence!);
            return false;
        }

        return true;
    }

    /// <summary><c>distance</c>: metres around <c>location</c> within which candidates are boosted.</summary>
    /// <summary>What a locator's <c>featureTypes</c> may name, and the kinds each means.</summary>
    private static readonly (string Name, bool OfStreets, GeocodePlaceKind[] Kinds)[] FeatureTypes =
    [
        ("PointAddress", false, [GeocodePlaceKind.House]),
        ("StreetAddress", true, [GeocodePlaceKind.StreetAddress]),
        ("StreetInt", true, [GeocodePlaceKind.StreetInt]),
        ("StreetName", true, [GeocodePlaceKind.Street]),
    ];

    private static bool TryFeatureTypes(string? raw, bool streets, out IReadOnlySet<GeocodePlaceKind>? kinds, out bool single, out IResult? refusal)
    {
        kinds = null;
        single = false;
        refusal = null;
        string[] names = [.. (raw ?? string.Empty).Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries).Distinct(StringComparer.OrdinalIgnoreCase)];

        if (names.Length == 0)
        {
            return true;
        }

        HashSet<GeocodePlaceKind> all = [];

        foreach (string name in names)
        {
            if (Array.Find(FeatureTypes, t => t.Name.Equals(name, StringComparison.OrdinalIgnoreCase) && (streets || !t.OfStreets)) is not { Kinds: { } these })
            {
                refusal = BadRequest($"'featureTypes' names '{name}', which this locator does not have. It has "
                    + $"{string.Join(", ", FeatureTypes.Where(t => streets || !t.OfStreets).Select(t => t.Name))}.");
                return false;
            }

            all.UnionWith(these);
        }

        (kinds, single) = (all, names.Length == 1);
        return true;
    }

    private static bool TryDistance(string? raw, bool hasLocation, out double? radius, out IResult? refusal)
    {
        radius = null;
        refusal = null;

        if (string.IsNullOrWhiteSpace(raw))
        {
            return true;
        }

        if (!double.TryParse(raw, NumberStyles.Float, CultureInfo.InvariantCulture, out double d) || d <= 0 || !double.IsFinite(d))
        {
            refusal = BadRequest("'distance' must be a positive number of metres.");
            return false;
        }

        // The reference: distance is a radius around location, so it means nothing alone.
        if (!hasLocation)
        {
            refusal = BadRequest("'distance' needs 'location': it is the radius around that point within which candidates are preferred.");
            return false;
        }

        radius = d;
        return true;
    }

    // ---------- parameters ----------

    private static bool TryCount(string? raw, int fallback, int ceiling, string name, out int value, out IResult? refusal)
    {
        refusal = null;
        value = fallback;

        if (string.IsNullOrWhiteSpace(raw))
        {
            return true;
        }

        if (!int.TryParse(raw, NumberStyles.Integer, CultureInfo.InvariantCulture, out value) || value < 1)
        {
            refusal = BadRequest($"'{name}' must be a whole number from 1 to {ceiling}.");
            return false;
        }

        // Above the ceiling is answered with the ceiling, as the reference documents, rather than refused.
        value = Math.Min(value, ceiling);
        return true;
    }

    /// <summary>A spatial reference given as a code or as <c>{"wkid":…}</c>; the fallback when not sent.</summary>
    private static bool TryReference(string? raw, int fallback, string name, out int wkid, out IResult? refusal)
    {
        refusal = null;
        wkid = fallback;

        if (string.IsNullOrWhiteSpace(raw))
        {
            return true;
        }

        if (int.TryParse(raw, NumberStyles.Integer, CultureInfo.InvariantCulture, out wkid) && wkid > 0)
        {
            return true;
        }

        try
        {
            using JsonDocument json = JsonDocument.Parse(raw);

            if (json.RootElement.ValueKind == JsonValueKind.Object
                && (json.RootElement.TryGetProperty("wkid", out JsonElement code)
                    || json.RootElement.TryGetProperty("latestWkid", out code))
                && code.TryGetInt32(out wkid) && wkid > 0)
            {
                return true;
            }
        }
        catch (JsonException)
        {
            // Falls through to the sentence below.
        }

        refusal = BadRequest($"'{name}' must name a spatial reference by its well-known id, as 3857 or {{\"wkid\":3857}}.");
        return false;
    }

    /// <summary>A point given as <c>x,y</c> or as <c>{"x":…,"y":…,"spatialReference":…}</c>.</summary>
    private static bool TryPoint(string? raw, out double x, out double y, out int wkid, out IResult? refusal)
    {
        x = y = 0;
        wkid = Wgs84;
        refusal = null;

        const string Shape = "'location' must be a point, as x,y in longitude and latitude or as "
            + "{\"x\":…,\"y\":…,\"spatialReference\":{\"wkid\":…}}.";

        if (string.IsNullOrWhiteSpace(raw))
        {
            refusal = BadRequest(Shape);
            return false;
        }

        string text = raw.Trim();

        if (!text.StartsWith('{'))
        {
            string[] parts = text.Split(',', StringSplitOptions.TrimEntries);

            if (parts.Length == 2
                && double.TryParse(parts[0], NumberStyles.Float, CultureInfo.InvariantCulture, out x)
                && double.TryParse(parts[1], NumberStyles.Float, CultureInfo.InvariantCulture, out y)
                && double.IsFinite(x) && double.IsFinite(y))
            {
                return true;
            }

            refusal = BadRequest(Shape);
            return false;
        }

        try
        {
            using JsonDocument json = JsonDocument.Parse(text);
            JsonElement root = json.RootElement;

            if (root.ValueKind == JsonValueKind.Object
                && root.TryGetProperty("x", out JsonElement xe) && xe.TryGetDouble(out x)
                && root.TryGetProperty("y", out JsonElement ye) && ye.TryGetDouble(out y))
            {
                if (root.TryGetProperty("spatialReference", out JsonElement sr)
                    && !TryReference(sr.GetRawText(), Wgs84, "location.spatialReference", out wkid, out refusal))
                {
                    return false;
                }

                return true;
            }
        }
        catch (JsonException)
        {
            // Falls through.
        }

        refusal = BadRequest(Shape);
        return false;
    }

    private static async Task<(bool Ok, (double, double)? Near, IResult? Refusal)> LocationAsync(
        string? raw, IProjector projector, bool required, CancellationToken cancellation)
    {
        if (!required && string.IsNullOrWhiteSpace(raw))
        {
            return (true, null, null);
        }

        if (!TryPoint(raw, out double x, out double y, out int wkid, out IResult? refusal))
        {
            return (false, null, refusal);
        }

        (bool ok, double[] lonLat, refusal) = await ToWgs84Async([x, y], wkid, projector, cancellation).ConfigureAwait(false);

        return ok ? (true, (lonLat[0], lonLat[1]), null) : (false, null, refusal);
    }

    /// <summary>A <c>searchExtent</c> given as <c>xmin,ymin,xmax,ymax</c> or as an envelope object.</summary>
    private static async Task<(bool Ok, GeocodeBox? Within, IResult? Refusal)> SearchExtentAsync(
        string? raw, IProjector projector, CancellationToken cancellation)
    {
        if (string.IsNullOrWhiteSpace(raw))
        {
            return (true, null, null);
        }

        const string Shape = "'searchExtent' must be an envelope, as xmin,ymin,xmax,ymax in longitude and latitude or "
            + "as {\"xmin\":…,\"ymin\":…,\"xmax\":…,\"ymax\":…,\"spatialReference\":{\"wkid\":…}}.";

        double[] v = new double[4];
        int wkid = Wgs84;
        string text = raw.Trim();
        bool read = false;

        if (!text.StartsWith('{'))
        {
            string[] parts = text.Split(',', StringSplitOptions.TrimEntries);

            read = parts.Length == 4
                && parts.Select((part, i) => double.TryParse(part, NumberStyles.Float, CultureInfo.InvariantCulture, out v[i]))
                    .All(parsed => parsed);
        }
        else
        {
            try
            {
                using JsonDocument json = JsonDocument.Parse(text);
                JsonElement root = json.RootElement;
                string[] names = ["xmin", "ymin", "xmax", "ymax"];

                read = root.ValueKind == JsonValueKind.Object
                    && names.Select((name, i) => root.TryGetProperty(name, out JsonElement e) && e.TryGetDouble(out v[i]))
                        .All(parsed => parsed);

                if (read && root.TryGetProperty("spatialReference", out JsonElement sr)
                    && !TryReference(sr.GetRawText(), Wgs84, "searchExtent.spatialReference", out wkid, out IResult? bad))
                {
                    return (false, null, bad);
                }
            }
            catch (JsonException)
            {
                read = false;
            }
        }

        if (!read || v.Any(n => !double.IsFinite(n)))
        {
            return (false, null, BadRequest(Shape));
        }

        (bool ok, double[] lonLat, IResult? refusal) =
            await ToWgs84Async([v[0], v[1], v[2], v[3]], wkid, projector, cancellation).ConfigureAwait(false);

        if (!ok)
        {
            return (false, null, refusal);
        }

        return (true, new GeocodeBox(
            Math.Min(lonLat[0], lonLat[2]), Math.Min(lonLat[1], lonLat[3]),
            Math.Max(lonLat[0], lonLat[2]), Math.Max(lonLat[1], lonLat[3])), null);
    }

    // ---------- projection ----------

    private static bool IsWgs84(int wkid) => wkid == Wgs84;

    private static int Canonical(int wkid) => wkid is 102100 or 102113 ? 3857 : wkid;

    private static Task<(bool Ok, double[] Values, IResult? Refusal)> ToWgs84Async(
        IReadOnlyList<double> xy, int wkid, IProjector projector, CancellationToken cancellation) =>
        ProjectAsync(xy, Canonical(wkid), Wgs84, projector, cancellation);

    private static Task<(bool Ok, double[] Values, IResult? Refusal)> FromWgs84Async(
        IReadOnlyList<double> lonLat, int wkid, IProjector projector, CancellationToken cancellation) =>
        ProjectAsync(lonLat, Wgs84, Canonical(wkid), projector, cancellation);

    /// <summary>Projects pairs of numbers as points, in one call.</summary>
    private static async Task<(bool Ok, double[] Values, IResult? Refusal)> ProjectAsync(
        IReadOnlyList<double> xy, int from, int to, IProjector projector, CancellationToken cancellation)
    {
        if (from == to || xy.Count == 0)
        {
            return (true, [.. xy], null);
        }

        List<Geometry> points = [];

        for (int i = 0; i + 1 < xy.Count; i += 2)
        {
            points.Add(new Point(xy[i], xy[i + 1]));
        }

        IReadOnlyList<Geometry> projected;

        try
        {
            (projected, _) = await projector.ProjectAsync(points, from, to, cancellation).ConfigureAwait(false);
        }
        catch (Exception e) when (e is not OperationCanceledException)
        {
            return (false, [], BadRequest(
                $"Coordinates in {from} could not be projected to {to}.",
                $"Name a spatial reference this server's projection engine knows; {Wgs84} always works."));
        }

        double[] values = new double[xy.Count];

        for (int i = 0; i < projected.Count; i++)
        {
            if (projected[i] is not Point { IsEmpty: false } point)
            {
                return (false, [], BadRequest($"A coordinate has no position in {to}."));
            }

            values[2 * i] = point.X;
            values[(2 * i) + 1] = point.Y;
        }

        return (true, values, null);
    }

    // ---------- answers ----------

    private static IResult Answer(HttpContext context, string operation, Dictionary<string, object?> document) =>
        RestDirectory.WantsHtml(context.Request.Query["f"], context.Request.Headers.Accept)
            ? Results.Content(
                RestDirectory.Document(context.Request.Path, $"{operation} (GeocodeServer)", document),
                "text/html; charset=utf-8")
            : Results.Json(document);

    private static IResult BadRequest(string message, params string[] details) =>
        Results.Json(
            new { error = new { code = 400, message, details } },
            statusCode: StatusCodes.Status400BadRequest);

    private static IResult Unavailable(HttpContext context, GeocoderUnavailableException e)
    {
        ILogger logger = context.RequestServices.GetRequiredService<ILoggerFactory>().CreateLogger("Graticula.Geocoding");
        GeocoderDidNotAnswer(logger, e.Message);

        return Results.Json(
            new
            {
                error = new
                {
                    code = 503,
                    message = "The geocoder this service is answered by is not answering.",
                    details = new[] { e.Message, "The service exists; retry shortly, or ask the operator to check the geocoder." },
                },
            },
            statusCode: StatusCodes.Status503ServiceUnavailable);
    }

    [LoggerMessage(
        EventId = 2581,
        Level = LogLevel.Warning,
        Message = "The GeocodeServer's engine did not answer: {Reason} The request was answered 503. ADR-258.")]
    private static partial void GeocoderDidNotAnswer(ILogger logger, string reason);
}
