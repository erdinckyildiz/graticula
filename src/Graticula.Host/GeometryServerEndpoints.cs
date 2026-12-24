using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using Graticula.Api.ArcGis;
using Graticula.Geometries;
using Graticula.Platform.Catalog;
using Graticula.Platform.Identity;
using Graticula.Platform.Postgres;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;
using Microsoft.Extensions.DependencyInjection;

namespace Graticula.Host;

/// <summary>
/// The ArcGIS GeometryServer surface — the half of it that is safe to expose.
/// </summary>
/// <remarks>
/// <para>
/// <b>Half, and the split is the point.</b>
/// <see href="../../benchmarks/geometry-overlay/RESULTS.md">Measurement</see>
/// invalidated A-042: a 6,408-vertex adversarial input costs 153 seconds and
/// 16.7 GB where a real 72,919-vertex national outline costs 312 ms and 17 MB.
/// The run that produced it took the host down. So <c>intersect</c>,
/// <c>difference</c>, <c>union</c> and <c>cut</c> are refused pending
/// <see href="../../docs/open-questions.md">Q-97</see>, and everything here is
/// linear in the vertex count.
/// </para>
/// <para>
/// <b>A vertex cap is the right control for these and was the wrong one for
/// those.</b> That distinction is A-042's actual error: it applied one mechanism
/// to two kinds of work. For a single pass over coordinates, input size bounds
/// the work exactly. For general overlay it bounds nothing.
/// </para>
/// <para>
/// <b>Refused, not absent.</b> A missing route answers 404, which a client reads
/// as *this server has no GeometryServer*. A route that explains itself tells
/// somebody what happened and where the reasoning is.
/// </para>
/// </remarks>
internal static partial class GeometryServerEndpoints
{
    /// <summary>
    /// The most vertices a single request may carry.
    /// </summary>
    /// <remarks>
    /// <para>
    /// <b>Sound here for a reason that does not generalise.</b> Everything on
    /// this surface is one pass over the coordinates, so 500,000 vertices is
    /// 500,000 units of work and the cap is exactly a bound. The measured
    /// counter-example — 6,408 vertices costing 153 seconds — was general
    /// overlay, whose cost is set by how the geometries interact rather than by
    /// how large they are. None of that machinery is reachable from here.
    /// </para>
    /// <para>
    /// ~~Half a million is roughly seven copies of the largest polygon in the test corpus, and
    /// about 12 MB of JSON. Generous on purpose: the cap exists so a request cannot be
    /// unbounded, not to ration ordinary work.~~
    /// </para>
    /// <para>
    /// <b>130,000 since 2026-08-27 — [D-188](../../docs/architecture-debt.md), and generosity
    /// was the defect.</b> Measured: inside the ten-second deadline `simplify` manages about
    /// 250,000 vertices and `buffer` about **130,000**. So half a million advertised more than
    /// twice what any operation could deliver, and nearly four times what the slowest could —
    /// a client sizing a batch against `maximumVertices` was being invited to build a request
    /// this server would spend four seconds refusing.
    /// </para>
    /// <para>
    /// <b>The slowest operation sets it, not the fastest.</b> The cap is advertised once per
    /// service and the caller chooses the operation afterwards, so a number only `simplify`
    /// can meet is the same defect one level down. One honest number beats a generous one.
    /// </para>
    /// </remarks>
    public const int MaximumVertices = 130_000;

    /// <summary>
    /// The largest body this surface will read, matched to the vertex cap.
    /// </summary>
    /// <remarks>
    /// <para>
    /// <b>[D-188](../../docs/architecture-debt.md): a request large enough to be refused cost
    /// four seconds to refuse.</b> The whole body was read and its JSON materialised before
    /// any geometry was looked at, so refusing on the first malformed shape cost exactly what
    /// refusing on the last did — and none of this server's other bounds applied: the
    /// ten-second deadline bounds the *work*, and admission control bounds the *database*.
    /// Parsing is neither.
    /// </para>
    /// <para>
    /// <b>Eight megabytes, from the measurement.</b> 500,000 vertices urlencoded was 22.9 MB,
    /// so a vertex costs about 48 bytes on the wire; 130,000 of them is 6.2 MB, and eight
    /// leaves 28% for attributes, spatial references and the form's own overhead. A body past
    /// this is refused on `Content-Length` before a byte is read.
    /// </para>
    /// </remarks>
    public const long MaximumRequestBytes = 8L * 1024 * 1024;

    /// <summary>What this surface offers, all of it linear in the input.</summary>
    private static readonly string[] Supported =
        ["project", "areasAndLengths", "lengths", "labelPoints",
         "convexHull", "densify",
         "toGeoCoordinateString", "fromGeoCoordinateString", "findTransformations"];

    /// <summary>
    /// What runs in a worker process that can be killed.
    /// </summary>
    /// <remarks>
    /// <para>
    /// <b>Three of these were refused until Q-97 was answered, and six more until
    /// 2026-08-15.</b> The answer is not a cap — measurement showed no property
    /// of the input predicts the cost — it is a process with a deadline and a
    /// heap ceiling. See <see cref="GeometryWorkerPool"/>.
    /// </para>
    /// <para>
    /// <b>The owner removed the rule that kept the other six out.</b> They were
    /// refused because they <em>could</em> be expensive, and the instruction was
    /// that this is not the server's judgement to make: if a caller wants to do
    /// something absurd, let them, and put a timeout on it. The bound was already
    /// built — the same deadline and heap limit hold for a buffer as for an
    /// intersection — so the only thing standing between the caller and these
    /// operations was a policy nobody had asked for.
    /// </para>
    /// </remarks>
    private static readonly string[] Engine =
        ["intersect", "difference", "union",
         "cut", "buffer", "offset", "simplify", "relation", "distance", "generalize",
         "autoComplete", "reshape", "trimExtend"];

    /// <summary>
    /// Operations not implemented, each with the reason it is not.
    /// </summary>
    /// <remarks>
    /// <para>
    /// <b>One reason each, because they do not share one.</b> Every refusal used
    /// to say <em>"it needs general polygon overlay"</em>, which is true of
    /// <c>cut</c> and false of <c>distance</c> — <c>ST_Distance</c> does no
    /// overlay at all. The owner noticed by comparing this service against a
    /// real ArcGIS one: 22 operations there, 7 here, and a refusal that blamed
    /// the same cause for all of them. Telling a caller something untrue about
    /// why they cannot have a thing is worse than the missing thing.
    /// </para>
    /// <para>
    /// <b>The list went from twelve to three on 2026-08-15.</b> <c>convexHull</c>,
    /// <c>densify</c> and <c>generalize</c> moved to <see cref="Supported"/>,
    /// computed in process — they had been refused on an argument about
    /// asymptotics that ADR-022 condition 2 already called the kind of reasoning
    /// measurement overturns. <c>cut</c>, <c>buffer</c>, <c>offset</c>,
    /// <c>simplify</c>, <c>relation</c> and <c>distance</c> moved to
    /// <see cref="Engine"/> when the owner ruled that the server bounds cost and
    /// does not decide usefulness.
    /// </para>
    /// <para>
    /// ~~<b>What is left is not refused on cost at all.</b> All three are editing
    /// operations over existing features rather than calculations on the geometry
    /// sent, and the open question is whether they belong on this service or on
    /// FeatureServer. That is a design question, and it has not been answered.~~
    /// </para>
    /// <para>
    /// <b>Corrected 2026-09-09 — that was false, and it was false about the
    /// specification rather than about us ([Q-99](../../docs/open-questions.md)).</b>
    /// The ArcGIS REST specification defines <c>autoComplete</c> over
    /// <c>polygons</c> + <c>polylines</c>, <c>reshape</c> over <c>target</c> +
    /// <c>reshaper</c>, and <c>trimExtend</c> over <c>polylines</c> +
    /// <c>trimExtendTo</c>: every geometry arrives in the request, none names a
    /// layer, and each returns geometry. They are calculators exactly like the
    /// eighteen already here, so the *where do they belong* question has one answer
    /// and it is this service — which is also where ADR-022 §4b's own rule puts
    /// them, the caller having brought the geometry.
    /// </para>
    /// <para>
    /// <b>So what is left is not a design question, it is unwritten code</b>, and
    /// saying otherwise told a caller something untrue about why they could not
    /// have it — the exact failure ADR-022 §2b was written to end.
    /// </para>
    /// <para>
    /// <b>Written 2026-10-03 — ADR-150.</b> The three moved to <see cref="Engine"/>, computed in the
    /// overlay worker; <c>findTransformations</c> is the one left.
    /// </para>
    /// <para>
    /// <b>Answered 2026-10-03 — ADR-160.</b> <c>findTransformations</c> reads a register generated from PROJ's
    /// at build time, and <c>project</c> applies the one named; the list is empty and kept for the next refusal.
    /// </para>
    /// </remarks>
    private static readonly Dictionary<string, string> Blocked = new(StringComparer.Ordinal)
    {
        // ADR-160: findTransformations is answered from the register generated from PROJ's; none is refused.
    };

    /// <summary>Maps the surface.</summary>
    /// <param name="app">The application.</param>
    public static void Map(WebApplication app)
    {
        ArgumentNullException.ThrowIfNull(app);

        // <b>A group, so the sharing check cannot be forgotten on one route.</b>
        // Owner correction 2026-08-15: "geometry server is also a service. we
        // might make all services public, private or organization." Until this
        // group existed the geometry service was reachable anonymously — not
        // because anyone decided it should be, but because sharing lived on
        // layers and this service has none. Five handlers each remembering to
        // call a guard is five chances to forget; the filter is one.
        RouteGroupBuilder geometry = app
            .MapGroup("/rest/services/Utilities/Geometry/GeometryServer")
            .AddEndpointFilter(SharingFilter)
            .AddEndpointFilter(FormFilter)
            .Governed(SharingGovernedExtensions.BySystemService);

        geometry.MapMethods("", GetOrPost, Describe);

        // <b>GET as well as POST, on every operation.</b> Two reasons, and both
        // are decisions rather than convenience. Each of these is a pure
        // function — nothing is stored and running one twice differs from
        // running it once only in the electricity — so GET is the honest verb.
        // And GET is the only verb the browsing cookie authenticates
        // (Authentication.CookieToken), so it is the only verb a form page can
        // use. POST stays for clients with a bearer token and a body too large
        // for a URL, which is what ArcGIS clients send.
        geometry.MapMethods("/project", GetOrPost, ProjectAsync);
        geometry.MapMethods("/findTransformations", GetOrPost, FindTransformationsAsync);
        geometry.MapMethods("/areasAndLengths", GetOrPost, AreasAndLengths);
        geometry.MapMethods("/lengths", GetOrPost, Lengths);
        geometry.MapMethods("/labelPoints", GetOrPost, LabelPoints);

        // <b>In process, on flat arrays.</b> The geometry arrives in the request,
        // so there is nothing to push down to — sending it to the datastore
        // would create the round trip that four benchmark rounds identified as
        // this system's ceiling, to avoid writing a monotone chain. See
        // GeometryOperations.
        geometry.MapMethods("/convexHull", GetOrPost, ConvexHull);
        geometry.MapMethods("/densify", GetOrPost, Densify);

        // <b>`generalize` is not here since 2026-09-11: it runs in the worker, with the
        // operations below — [D-236](../../docs/architecture-debt.md).</b> It was plain
        // Douglas–Peucker in this process, a different engine from the one a query's
        // `maxAllowableOffset` uses, and the owner decided both faces must preserve topology
        // and give the same answer. Moving it also puts it under the worker's deadline and
        // heap ceiling, which replace the comparison budget Q-115 gave the in-process loop.

        // <b>These two were not on any list until 2026-08-15</b> — neither
        // supported nor refused, so a caller asking for them got 404, which says
        // the operation does not exist rather than that nobody had written it.
        // The owner found them by comparing this service with a real one.
        geometry.MapMethods("/toGeoCoordinateString", GetOrPost, (
            HttpContext context, IProjector projector, CancellationToken cancellation) =>
            ToGeoCoordinateStringAsync(context, projector, cancellation));

        geometry.MapMethods("/fromGeoCoordinateString", GetOrPost, (
            HttpContext context, IProjector projector, CancellationToken cancellation) =>
            FromGeoCoordinateStringAsync(context, projector, cancellation));

        foreach (string operation in Engine)
        {
            string name = operation;
            geometry.MapMethods($"/{name}", GetOrPost, (
                HttpContext context, IGeometryEngine engine, CancellationToken cancellation) =>
                EngineAsync(context, engine, name, cancellation));
        }

        foreach (string operation in Blocked.Keys)
        {
            string name = operation;
            geometry.MapMethods($"/{name}", GetOrPost, (HttpContext context) =>
                Refuse(context, name));
        }

        // <b>A reference's area of use, to whoever may project into it — ADR-361 §5.35, 2026-12-24.</b>
        // A Coordinates widget showing a system this service projects asked it for every point and
        // wrote what came back, so a point on another continent was given a national grid's metres,
        // which mean nothing there; UTM, worked out in the page, was already held to its zone. The
        // bound is the reference's own area of use (IProjector.DomainOfAsync, as the publish screen
        // and the tiling schemes read it). Not an ArcGIS operation, so it is not under the service's
        // address and not in its description; it is behind the same sharing filter, because a page
        // that may not project into a reference has no use for where that reference is valid.
        app.MapGroup("/rest/references")
            .AddEndpointFilter(SharingFilter)
            .Governed(SharingGovernedExtensions.BySystemService)
            .MapGet("/{srid:int}", ReferenceDomainAsync);
    }

    /// <summary>A reference's area of use in degrees, west, south, east, north; null when this server cannot say.</summary>
    /// <param name="context">The request.</param>
    /// <param name="srid">The reference's code.</param>
    /// <param name="projector">The deployment's projection authority.</param>
    /// <param name="cancellation">Cancellation.</param>
    /// <returns>A task.</returns>
    private static async Task ReferenceDomainAsync(
        HttpContext context, int srid, IProjector projector, CancellationToken cancellation)
    {
        Envelope? domain = srid > 0 && await projector.KnowsAsync(srid, cancellation).ConfigureAwait(false)
            ? await projector.DomainOfAsync(srid, cancellation).ConfigureAwait(false)
            : null;

        await Results.Json(new
        {
            wkid = srid,
            domain = domain is { } d ? new[] { d.MinX, d.MinY, d.MaxX, d.MaxY } : null,
        }).ExecuteAsync(context).ConfigureAwait(false);
    }

    private static readonly string[] GetOrPost = ["GET", "POST"];

    /// <summary>The name this service carries in <c>system_service</c>.</summary>
    public const string ServiceName = "Geometry";

    /// <summary>
    /// What a caller who may not use this service gets.
    /// </summary>
    /// <remarks>
    /// <b>404, matching every other unshared resource.</b> A 403 would confirm
    /// the service exists, and a service made private stops answering strangers
    /// entirely — including about itself.
    /// </remarks>
    /// <summary>Where the sharing filter leaves the service row for the handlers.</summary>
    private const string ServiceItem = "graticula.geometry.service";

    /// <summary>
    /// This service's own bounds, or the engine's when it has none of its own.
    /// </summary>
    /// <remarks>
    /// <b>Resolved here, once, rather than in each handler.</b> The stored value is null until an
    /// administrator sets one — the three-way rule — so *what is in force* is a small piece of
    /// arithmetic, and the one place it is done is the place the request path reads. The admin
    /// endpoint that reports it does the same arithmetic and says so, which is the only way the
    /// screen and the server can agree.
    /// </remarks>
    private static (TimeSpan? Deadline, long? Preflight, TimeSpan? Wait) BoundsOf(
        HttpContext context)
    {
        if (context.Items.TryGetValue(ServiceItem, out object? held)
            && held is SystemService service)
        {
            return (
                service.DeadlineSeconds is { } seconds ? TimeSpan.FromSeconds(seconds) : null,
                service.PreflightPairs,
                service.WaitSeconds is { } waiting ? TimeSpan.FromSeconds(waiting) : null);
        }

        return (null, null, null);
    }

    /// <summary>
    /// Tells the pool how long an unused worker may be kept, from what the store says.
    /// </summary>
    /// <remarks>
    /// <b>Pushed from here because the pool cannot pull.</b> Reclaiming an idle worker is not a
    /// property of a request — it happens while nothing is happening — so it cannot ride on one the
    /// way the deadline does. The pool has no route to the platform store and should not grow one
    /// for a number, so the request path, which has just read the row anyway, hands the value over.
    /// The reaper reads it on its next sweep, which is why a change needs no restart.
    /// </remarks>
    private static void TellPoolTheIdleBudget(HttpContext context, IGeometryEngine engine)
    {
        if (engine is GeometryWorkerPool pool
            && context.Items.TryGetValue(ServiceItem, out object? held)
            && held is SystemService { IdleSeconds: { } idle })
        {
            pool.IdleBudget = TimeSpan.FromSeconds(idle);
        }
    }

    private const string RefusalMessage =
        "No service 'Utilities/Geometry/GeometryServer' is visible to you. It may not "
        + "exist, or it may not be shared with you — this response is deliberately the "
        + "same for both. An administrator can change its sharing with "
        + "PUT /admin/services/Geometry/sharing.";

    private static readonly IResult Refusal = Results.Json(
        new { error = new { code = 404, message = RefusalMessage, details = Array.Empty<string>() } },
        statusCode: StatusCodes.Status404NotFound);

    /// <summary>The refusal, as a page for a browser in the directory and as JSON otherwise.</summary>
    private static IResult RefusalFor(HttpContext context) =>
        // D-347: a caller with no token is challenged rather than told 404 (TokenRequired).
        TokenRequired.Applies(context) ? TokenRequired.Result(context)
        : RestDirectory.RefusesAsPage(context.Request)
            ? Results.Content(
                RestDirectory.Refusal(context.Request.Path, "Not found", RefusalMessage),
                "text/html; charset=utf-8",
                statusCode: StatusCodes.Status404NotFound)
            : Refusal;

    /// <summary>
    /// What a stopped service answers.
    /// </summary>
    /// <remarks>
    /// <b>503 and not 404, and the difference is what an operator needs.</b> A stopped service
    /// exists and has been turned off; *no such service* is a different fact, and a client's log
    /// full of 404s sends somebody to check the URL. This is the same answer a stopped
    /// FeatureServer gives, so one status means one thing across the surface.
    /// </remarks>
    private static readonly IResult Stopped = Results.Json(
        new
        {
            error = new
            {
                code = 503,
                message =
                    "The geometry service is stopped. It exists and is shared as before; an "
                    + "administrator turned it off and can turn it on again with "
                    + "POST /admin/services/Geometry/start.",
                details = Array.Empty<string>(),
            },
        },
        statusCode: StatusCodes.Status503ServiceUnavailable);

    /// <summary>
    /// Refuses the request unless this service's sharing admits the caller, and it is running.
    /// </summary>
    /// <remarks>
    /// <para>
    /// <b>404 for sharing, matching <see cref="Authorize.RefuseReadAsync"/>.</b> A private
    /// geometry service that answered 403 would confirm it exists; the whole
    /// point of making it private is that it does not answer strangers at all.
    /// </para>
    /// <para>
    /// <b>Sharing is checked before status, and the order is deliberate.</b> Telling a caller
    /// who may not see this service that it is *stopped* tells them it exists. So somebody
    /// outside the audience gets the same 404 whether it is running or not, and only a caller
    /// who is allowed to use it learns that it is off.
    /// </para>
    /// </remarks>
    private static async ValueTask<object?> SharingFilter(
        EndpointFilterInvocationContext invocation, EndpointFilterDelegate next)
    {
        HttpContext context = invocation.HttpContext;

        PostgresSystemServices services =
            context.RequestServices.GetRequiredService<PostgresSystemServices>();

        SystemService? service = await services
            .FindAsync(ServiceName, context.RequestAborted)
            .ConfigureAwait(false);

        RequestPrincipal current = context.Features.Get<RequestPrincipal>()
            ?? throw new InvalidOperationException(
                "No principal was resolved for this request. The authentication middleware must "
                + "run before any endpoint, including for anonymous callers.");

        // Absent from the table means absent from the server. A row that was
        // deleted is a service that was removed, not one that defaults to open.
        bool allowed = service is { } found
            && LayerAccess
                .Evaluate(found.Sharing, null, current.Principal, current.Authorization)
                .IsAllowed();

        if (allowed)
        {
            if (service is { Status: ServiceStatus.Stopped })
            {
                return Stopped;
            }

            // <b>Kept for the handler, because it has already been read.</b> Every operation needs
            // this service's deadline and this filter runs before every operation, so a second
            // catalogue read per request would be one nobody had to make. `Items` rather than a
            // field: the filter is static and the value is per request.
            context.Items[ServiceItem] = service;

            return await next(invocation).ConfigureAwait(false);
        }

        // <b>Returned, not executed here.</b> Writing the response from inside
        // the filter left the POST body unread, and Kestrel reset the connection
        // rather than sending the 404 — the client saw "the response ended
        // prematurely", which is a worse answer than any status code. Handing
        // the result back lets the framework finish the request properly.
        return RefusalFor(context);
    }

    /// <summary>
    /// Shows the operation's form instead of running it, when that is what was
    /// asked for.
    /// </summary>
    /// <remarks>
    /// <b>A filter, so no handler can forget.</b> Eight handlers each checking
    /// is eight chances to ship one that queries the moment its link is clicked
    /// — which is exactly the correction the layer query page needed, and there
    /// the check lived in the handler.
    /// </remarks>
    private static ValueTask<object?> FormFilter(
        EndpointFilterInvocationContext invocation, EndpointFilterDelegate next)
    {
        HttpContext context = invocation.HttpContext;

        if (HttpMethods.IsGet(context.Request.Method)
            && RestDirectory.WantsHtml(context.Request.Query["f"], context.Request.Headers.Accept)
            && GeometryPage.WantsForm(context.Request)
            && OperationOf(context) is { } operation)
        {
            return ValueTask.FromResult<object?>(Html(
                GeometryPage.Form(context.Request.Path, operation, context.Request.Query)));
        }

        return next(invocation);
    }

    /// <summary>The operation this path names, or null if this surface has no page for it.</summary>
    private static GeometryPage.Operation? OperationOf(HttpContext context)
    {
        string path = context.Request.Path.Value ?? string.Empty;
        int slash = path.LastIndexOf('/');

        return slash < 0 ? null : GeometryPage.Find(path[(slash + 1)..]);
    }

    private static IResult Html(string page) => Results.Content(page, "text/html; charset=utf-8");

    /// <summary>The service document.</summary>
    /// <remarks>
    /// <b>The bounds are read off the pool, not off its constants.</b> Both became settings on
    /// 2026-08-17, and a document that kept printing the compiled defaults would state a number
    /// the server does not enforce — the same fault as a control showing a figure it did not
    /// read, which cost two defects the same day. The pool exposes what it enforces for exactly
    /// this.
    /// </remarks>
    private static IResult Describe(HttpContext context)
    {
        GeometryWorkerPool pool =
            context.RequestServices.GetRequiredService<GeometryWorkerPool>();

        // This service's own bounds where it has them, so the document states what a caller will
        // actually be held to rather than what the configuration file says.
        (TimeSpan? deadline, long? preflight, TimeSpan? wait) = BoundsOf(context);

        var document = new
        {
        currentVersion = FeatureServerMetadataWriter.CurrentVersion,
        serviceDescription =
            "Geometry operations. Those linear in their input run in process; those that need a "
            + "topology engine run in a worker process with a deadline.",

        // <b>What is here, said as a list.</b> ArcGIS clients probe by calling;
        // saying so up front turns a series of 501s into one document.
        supportedOperations = Supported.Concat(Engine).ToArray(),
        unsupportedOperations = Blocked.Keys,
        maximumVertices = MaximumVertices,

        // <b>The other ceiling, and the one a large batch meets first.</b> D-148: a caller
        // sizing a request against maximumVertices alone can build a body this server will not
        // read, and the refusal used to be a closed connection. Null when the deployment has
        // not set one.
        maximumRequestBytes = MaximumRequestBytes,

        maximumCandidatePairs = preflight ?? pool.EnforcedPreflightPairs,
        deadlineSeconds = (deadline ?? pool.EnforcedDeadline).TotalSeconds,

        // <b>Advertised because a client that can be made to queue should be able to see for how
        // long.</b> The two are separate budgets and a caller told only the work's deadline would
        // size its own timeout wrongly by exactly this much.
        queueWaitSeconds = (wait ?? pool.EnforcedWait).TotalSeconds,

        // <b>One plain sentence about the limits — UX sweep 2026-10-19.</b> This named a benchmark
        // directory and a question number, which are this repository's and not the reader's. The
        // measurement behind it stands: benchmarks/geometry-overlay found a 6,408-vertex input
        // costing 153 seconds and 16.7 GB where a real 72,919-vertex polygon cost 312 ms, so the
        // bound is the worker's deadline and heap and not anything about the input; and the
        // pre-flight was measured under-predicting by fourteen times, which is why it is optional
        // and off by default (Q-97).
        note = $"{string.Join(", ", Engine)} run in a separate worker process with a "
             + $"{(deadline ?? pool.EnforcedDeadline).TotalSeconds:0}-second deadline and a "
             + "1 GB memory ceiling; those, not the vertex count, decide what completes. "
             + "maximumCandidatePairs is an optional pre-flight check, and zero turns it off.",
        };

        if (RestDirectory.WantsHtml(context.Request.Query["f"], context.Request.Headers.Accept))
        {
            // <b>Each operation is a link to a page you can run it from.</b> The
            // owner asked why the capabilities were not listed under Utilities;
            // they were, as a bulleted list of words. A name you cannot click is
            // documentation, and this is a services directory.
            string root = context.Request.Path.Value!.TrimEnd('/');

            var links = GeometryPage.Operations
                .Select(o => (Label: o.Name, Href: $"{root}/{o.Name}"))
                .ToArray();

            return Results.Content(
                RestDirectory.Document(
                    context.Request.Path,
                    "Geometry (GeometryServer)",
                    document,
                    links,
                    "Supported operations",

                    // The operations are the links above; the table would list them a second time.
                    omit: ["supportedOperations"]),
                "text/html; charset=utf-8");
        }

        return Pretty(context) ? Results.Json(document, Indented) : Results.Ok(document);
    }

    /// <summary>Refuses an operation that needs overlay, and says why.</summary>
    /// <remarks>
    /// <b>Rendered as a page for a browser.</b> These are reachable by clicking:
    /// the service document lists them under unsupportedOperations, and somebody
    /// following that name deserves the reason rather than a JSON blob.
    /// </remarks>
    private static Task Refuse(HttpContext context, string operation)
    {
        object document = new
        {
            error = new
            {
                code = 501,
                    message =
                        $"'{operation}' is not implemented. "
                    + (Blocked.TryGetValue(operation, out string? why)
                        ? why
                        : "No reason is recorded, which is itself a defect.")
                    + " Available: " + string.Join(", ", Supported.Concat(Engine)) + ".",
                details = Array.Empty<string>(),
            },
        };

        if (RestDirectory.WantsHtml(context.Request.Query["f"], context.Request.Headers.Accept))
        {
            context.Response.StatusCode = StatusCodes.Status501NotImplemented;

            return Html(RestDirectory.Document(
                context.Request.Path, $"{operation} (not implemented)", document))
                .ExecuteAsync(context);
        }

        return Results.Json(document, statusCode: StatusCodes.Status501NotImplemented)
            .ExecuteAsync(context);
    }

    // ---------- grid and sexagesimal strings ----------

    /// <summary>
    /// The notations this server writes, by their ArcGIS names.
    /// </summary>
    /// <remarks>
    /// <b>GARS and GEOREF since ADR-146</b>, the last two of ArcGIS's eight: both are angular cell schemes and need no
    /// projection.
    /// </remarks>
    private static readonly Dictionary<string, GeoCoordinateNotation> Notations =
        new(StringComparer.OrdinalIgnoreCase)
        {
            ["DD"] = GeoCoordinateNotation.DecimalDegrees,
            ["DDM"] = GeoCoordinateNotation.DegreesDecimalMinutes,
            ["DMS"] = GeoCoordinateNotation.DegreesMinutesSeconds,
            ["UTM"] = GeoCoordinateNotation.Utm,
            ["MGRS"] = GeoCoordinateNotation.Mgrs,
            ["USNG"] = GeoCoordinateNotation.Usng,
            ["GARS"] = GeoCoordinateNotation.Gars,
            ["GeoRef"] = GeoCoordinateNotation.Georef,
        };

    /// <summary>Writes coordinates as grid or sexagesimal strings.</summary>
    /// <remarks>
    /// <para>
    /// <b>Projection first, conversion in process.</b> The conversion is
    /// arithmetic on two doubles and belongs here (ADR-022 §4b). Getting the
    /// caller's coordinates into geographic degrees is a datum question, and
    /// that is the datastore's PROJ — the same exception <c>project</c> is.
    /// </para>
    /// <para>
    /// <b>A caller already in 4326 pays no round trip.</b> Checked rather than
    /// assumed: converting a batch of WGS84 points is the common case and would
    /// otherwise cost a database call to change nothing.
    /// </para>
    /// </remarks>
    /// <summary>
    /// Where each coordinate falls on the UTM grid, or nulls for an angular notation.
    /// </summary>
    /// <remarks>
    /// <para>
    /// <b>Grouped by zone, because a zone is an EPSG code and a projection is per code.</b>
    /// Points in one place share a zone and cost one round trip; a batch spread across Europe
    /// costs one per zone it touches, which is the least a single engine can do.
    /// </para>
    /// <para>
    /// <b>A coordinate off the grid gets a null and the writer refuses it by name.</b> The
    /// polar regions are outside UTM entirely, and answering with a nearby zone would be
    /// silently wrong in the way ADR-022 §4 is about.
    /// </para>
    /// </remarks>
    private static async Task<IReadOnlyList<GeoCoordinateString.GridPosition?>> GridAsync(
        IProjector projector,
        IReadOnlyList<Geometry> geographic,
        GeoCoordinateNotation notation,
        CancellationToken cancellation)
    {
        GeoCoordinateString.GridPosition?[] grid =
            new GeoCoordinateString.GridPosition?[geographic.Count];

        if (notation is not (GeoCoordinateNotation.Utm or GeoCoordinateNotation.Mgrs
            or GeoCoordinateNotation.Usng))
        {
            return grid;
        }

        Dictionary<int, List<int>> byCode = [];

        for (int i = 0; i < geographic.Count; i++)
        {
            Point point = (Point)geographic[i];

            if (!GeoCoordinateString.TryZone(point.X, point.Y, out int zone, out bool north, out _))
            {
                continue;
            }

            int code = GeoCoordinateString.EpsgFor(zone, north);

            if (!byCode.TryGetValue(code, out List<int>? which))
            {
                which = [];
                byCode[code] = which;
            }

            which.Add(i);
        }

        foreach ((int code, List<int> which) in byCode)
        {
            List<Geometry> batch = [.. which.Select(i => geographic[i])];

            (IReadOnlyList<Geometry> projected, _) = await projector
                .ProjectAsync(batch, 4326, code, cancellation)
                .ConfigureAwait(false);

            for (int j = 0; j < which.Count; j++)
            {
                Point placed = (Point)projected[j];

                grid[which[j]] = new GeoCoordinateString.GridPosition(
                    code % 100, code < 32_700, placed.X, placed.Y);
            }
        }

        return grid;
    }

    /// <summary>
    /// Turns grid positions back into geographic points, or null when the datastore will not.
    /// </summary>
    /// <remarks>
    /// <b>Grouped by zone for the same reason as <see cref="GridAsync"/></b>, and it returns
    /// null rather than throwing because the caller has a sentence to write about why this
    /// operation needs the datastore where <c>areasAndLengths</c> does not — A-060, and the
    /// consequence ADR-022 §4 accepted when it chose one engine.
    /// </remarks>
    private static async Task<IReadOnlyList<Geometry>?> UnprojectAsync(
        IProjector projector,
        List<GeoCoordinateString.GridPosition> grid,
        CancellationToken cancellation)
    {
        Geometry[] answer = new Geometry[grid.Count];
        Dictionary<int, List<int>> byCode = [];

        for (int i = 0; i < grid.Count; i++)
        {
            int code = GeoCoordinateString.EpsgFor(grid[i].Zone, grid[i].North);

            if (!byCode.TryGetValue(code, out List<int>? which))
            {
                which = [];
                byCode[code] = which;
            }

            which.Add(i);
        }

        try
        {
            foreach ((int code, List<int> which) in byCode)
            {
                List<Geometry> batch =
                    [.. which.Select(i => (Geometry)new Point(grid[i].Easting, grid[i].Northing))];

                (IReadOnlyList<Geometry> projected, _) = await projector
                    .ProjectAsync(batch, code, 4326, cancellation)
                    .ConfigureAwait(false);

                for (int j = 0; j < which.Count; j++)
                {
                    answer[which[j]] = projected[j];
                }
            }
        }
        catch (Npgsql.NpgsqlException)
        {
            return null;
        }

        return answer;
    }

    private static async Task ToGeoCoordinateStringAsync(
        HttpContext context, IProjector projector, CancellationToken cancellation)
    {
        if (!TryForm(context, out IFormCollection form, out string? formError))
        {
            await Fail(context, formError!).ConfigureAwait(false);
            return;
        }

        if (!TrySrid(form, "sr", out int srid, out string? sridError))
        {
            await Fail(context, sridError!).ConfigureAwait(false);
            return;
        }

        if (!TryNotation(form, out GeoCoordinateNotation notation, out string? error)
            || !TryCoordinates(form, srid, out List<Geometry> points, out error))
        {
            await Fail(context, error!).ConfigureAwait(false);
            return;
        }

        IReadOnlyList<Geometry> geographic = points;
        ProjectionProvenance provenance = new("none \u2014 already geographic", null);

        if (srid != 4326)
        {
            (geographic, provenance) = await projector
                .ProjectAsync(points, srid, 4326, cancellation)
                .ConfigureAwait(false);
        }

        int digits = FieldInt(form, "numOfDigits", notation switch
        {
            GeoCoordinateNotation.Mgrs or GeoCoordinateNotation.Usng => 5,
            GeoCoordinateNotation.Utm => 0,
            _ => 4,
        });

        bool spaces = !string.Equals(Field(form, "addSpaces"), "false",
            StringComparison.OrdinalIgnoreCase);

        /*
          <b>The grid positions come from PROJ, which is [D-114](../../docs/architecture-debt.md).</b>
          `GeoCoordinateString` used to project these itself with a transverse Mercator series —
          the second coordinate engine ADR-022 §4 refuses by name, on the grounds that two
          engines differ by metres on exactly the survey work where metres are legally
          significant, and differ silently because both answer. There is one engine now.

          <b>One round trip per zone, not one per point.</b> A batch of coordinates in one place
          shares a zone, and a batch spread across several is grouped rather than projected
          point by point — the alternative is a database call per coordinate, which is what
          `MaximumStrings` exists to bound in the other direction.
        */
        IReadOnlyList<GeoCoordinateString.GridPosition?> grid =
            await GridAsync(projector, geographic, notation, cancellation).ConfigureAwait(false);

        List<string> strings = [];

        for (int i = 0; i < geographic.Count; i++)
        {
            Point point = (Point)geographic[i];

            if (!GeoCoordinateString.TryWrite(
                    point.X, point.Y, notation, digits, spaces, out string text, out error,
                    grid[i]))
            {
                // <b>Named by index.</b> A caller sending two hundred coordinates
                // and getting "outside the UTM grid" back has no way to find
                // which one without bisecting their own request.
                await Fail(context, $"Coordinate {i}: {error}").ConfigureAwait(false);
                return;
            }

            strings.Add(text);
        }

        await Respond(context, "toGeoCoordinateString", new
        {
            strings,
            transformation = provenance.Engine,
            note = notation is GeoCoordinateNotation.Mgrs or GeoCoordinateNotation.Usng
                ? "MGRS and USNG name a square rather than a point, and the digits are "
                  + "truncated rather than rounded \u2014 rounding 99,999 up would name the "
                  + "square next door. Five digits per axis is one metre."
                : "Written on a WGS84-shaped ellipsoid. Coordinates in another reference are "
                  + "projected to 4326 by the datastore's PROJ first, and 'transformation' "
                  + "says what did it.",
        }).ConfigureAwait(false);
    }

    /// <summary>Reads grid or sexagesimal strings back into coordinates.</summary>
    private static async Task FromGeoCoordinateStringAsync(
        HttpContext context, IProjector projector, CancellationToken cancellation)
    {
        if (!TryForm(context, out IFormCollection form, out string? formError))
        {
            await Fail(context, formError!).ConfigureAwait(false);
            return;
        }

        if (!TrySrid(form, "sr", out int srid, out string? sridError))
        {
            await Fail(context, sridError!).ConfigureAwait(false);
            return;
        }

        if (!TryNotation(form, out GeoCoordinateNotation notation, out string? error))
        {
            await Fail(context, error!).ConfigureAwait(false);
            return;
        }

        string raw = Field(form, "strings") ?? string.Empty;

        if (raw.Length == 0)
        {
            error = "'strings' is required: a JSON array of coordinate strings.";
            await Fail(context, error).ConfigureAwait(false);
            return;
        }

        List<string> inputs = [];

        try
        {
            using JsonDocument document = JsonDocument.Parse(raw);

            if (document.RootElement.ValueKind != JsonValueKind.Array)
            {
                await Fail(context, "'strings' must be a JSON array.").ConfigureAwait(false);
                return;
            }

            foreach (JsonElement element in document.RootElement.EnumerateArray())
            {
                inputs.Add(element.GetString() ?? string.Empty);
            }
        }
        catch (JsonException e)
        {
            await Fail(context, $"'strings' is not valid JSON: {e.Message}")
                .ConfigureAwait(false);
            return;
        }

        if (inputs.Count > MaximumStrings)
        {
            await Fail(
                context,
                $"{inputs.Count} strings were sent and the limit is {MaximumStrings}. Each one "
                + "is parsed independently, so send them in batches.")
                .ConfigureAwait(false);
            return;
        }

        List<Geometry> points = [];
        List<GeoCoordinateString.GridPosition> onGrid = [];
        List<int> gridAt = [];

        for (int i = 0; i < inputs.Count; i++)
        {
            if (!GeoCoordinateString.TryRead(
                    inputs[i], notation, out double longitude, out double latitude,
                    out GeoCoordinateString.GridPosition? position, out error))
            {
                await Fail(context, $"String {i}: {error}").ConfigureAwait(false);
                return;
            }

            if (position is { } where)
            {
                // <b>Placed, then filled in.</b> The answer has to come back in the order the
                // caller sent, and the grid strings are unprojected in one batch.
                gridAt.Add(points.Count);
                onGrid.Add(where);
                points.Add(new Point(0, 0));
            }
            else
            {
                points.Add(new Point(longitude, latitude));
            }
        }

        if (onGrid.Count > 0
            && await UnprojectAsync(projector, onGrid, cancellation).ConfigureAwait(false)
                is { } geographicGrid)
        {
            for (int i = 0; i < gridAt.Count; i++)
            {
                points[gridAt[i]] = geographicGrid[i];
            }
        }
        else if (onGrid.Count > 0)
        {
            await Fail(
                context,
                "These strings name positions on the UTM grid, and this server could not ask "
                + "the datastore to place them. The projection is PROJ's (ADR-022 §4), so this "
                + "operation needs the datastore reachable.")
                .ConfigureAwait(false);

            return;
        }

        IReadOnlyList<Geometry> result = points;
        ProjectionProvenance provenance = new("none \u2014 already geographic", null);

        if (srid != 4326)
        {
            (result, provenance) = await projector
                .ProjectAsync(points, 4326, srid, cancellation)
                .ConfigureAwait(false);
        }

        await Respond(context, "fromGeoCoordinateString", new
        {
            coordinates = result
                .Select(g => new[] { ((Point)g).X, ((Point)g).Y }).ToArray(),
            transformation = provenance.Engine,
            note = "A grid reference names a square, so a reference shorter than ten digits "
                 + "reads back to the centre of the square it names rather than its "
                 + "south-west corner \u2014 a two-digit reference is a ten-kilometre square, "
                 + "and returning its corner would be five kilometres of avoidable error.",
        }).ConfigureAwait(false);
    }

    /// <summary>How many strings one request may convert.</summary>
    /// <remarks>
    /// <b>A designed limit rather than a framework one.</b> Parsing is linear and
    /// cheap, so this is about the response size and about there being a stated
    /// number at all: security.md's rule is that a framework limit is not a
    /// designed limit.
    /// </remarks>
    public const int MaximumStrings = 10_000;

    private static bool TryNotation(
        IFormCollection form, out GeoCoordinateNotation notation, out string? error)
    {
        notation = GeoCoordinateNotation.DecimalDegrees;
        error = null;

        string requested = Field(form, "conversionType") ?? string.Empty;

        if (requested.Length == 0)
        {
            error =
                "'conversionType' is required: one of " + string.Join(", ", Notations.Keys) + ".";
            return false;
        }

        if (Notations.TryGetValue(requested, out notation))
        {
            return true;
        }

        error =
            $"'{requested}' is not a notation this server writes. Available: "
            + string.Join(", ", Notations.Keys) + ": every notation ArcGIS's geometry service converts.";

        return false;
    }

    /// <summary>
    /// The coordinate list, which ArcGIS spells as bare number pairs.
    /// </summary>
    /// <remarks>
    /// <b>Points, not geometries.</b> <c>toGeoCoordinateString</c> takes
    /// <c>[[x, y], ...]</c> rather than the geometry wrapper every other
    /// operation here uses, and accepting the wrapper as well would mean two
    /// input shapes for one operation.
    /// </remarks>
    private static bool TryCoordinates(
        IFormCollection form, int srid, out List<Geometry> points, out string? error)
    {
        points = [];
        error = null;

        string raw = Field(form, "coordinates") ?? string.Empty;

        if (raw.Length == 0)
        {
            error = "'coordinates' is required: a JSON array of [x, y] pairs.";
            return false;
        }

        try
        {
            using JsonDocument document = JsonDocument.Parse(raw);

            if (document.RootElement.ValueKind != JsonValueKind.Array)
            {
                error = "'coordinates' must be a JSON array of [x, y] pairs.";
                return false;
            }

            int index = 0;

            foreach (JsonElement pair in document.RootElement.EnumerateArray())
            {
                if (pair.ValueKind != JsonValueKind.Array || pair.GetArrayLength() < 2)
                {
                    error = $"Coordinate {index} is not a pair of numbers.";
                    return false;
                }

                points.Add(new Point(pair[0].GetDouble(), pair[1].GetDouble()));
                index++;
            }
        }
        catch (Exception e) when (e is JsonException or InvalidOperationException
                                       or FormatException)
        {
            error = $"'coordinates' is not a valid array of number pairs: {e.Message}";
            return false;
        }

        if (points.Count == 0)
        {
            error = "'coordinates' is empty.";
            return false;
        }

        if (points.Count > MaximumStrings)
        {
            error =
                $"{points.Count} coordinates were sent and the limit is {MaximumStrings}.";
            return false;
        }

        return true;
    }

    private static int FieldInt(IFormCollection form, string name, int fallback) =>
        int.TryParse(Field(form, name), NumberStyles.Integer, CultureInfo.InvariantCulture,
            out int value)
            ? value
            : fallback;

    // ---------- the worker-backed operations ----------

    /// <summary>
    /// Everything that needs a topology engine, in a process with a deadline.
    /// </summary>
    /// <remarks>
    /// <para>
    /// <b>The endpoint is thin because the interesting part is elsewhere.</b>
    /// All this does is read operands and hand them to
    /// <see cref="IGeometryEngine"/>; the bound that makes these operations safe
    /// to offer is a worker process being killed, and that lives in
    /// <see cref="GeometryWorkerPool"/>.
    /// </para>
    /// <para>
    /// <b>Nine operations rather than three since 2026-08-15.</b> The bound is
    /// what makes any of them offerable, and the bound does not care which one it
    /// is. See <see cref="Engine"/> for the decision that changed.
    /// </para>
    /// <para>
    /// <b>Every refusal is its own status.</b> A pre-flight refusal is a 400 —
    /// the caller sent something too expensive and can send something smaller.
    /// A deadline or an out-of-memory is a 503 with <c>Retry-After</c> absent
    /// deliberately: retrying the same request produces the same outcome, and
    /// saying "try in 30 seconds" would be a lie.
    /// </para>
    /// </remarks>
    private static async Task EngineAsync(
        HttpContext context,
        IGeometryEngine engine,
        string operation,
        CancellationToken cancellation)
    {
        if (!TryForm(context, out IFormCollection form, out string? formError))
        {
            await Fail(context, formError!).ConfigureAwait(false);
            return;
        }

        if (!TrySrid(form, SridField(form), out int srid, out string? sridError))
        {
            await Fail(context, sridError!).ConfigureAwait(false);
            return;
        }

        if (!TryOperands(form, operation, srid, out EngineRequest request, out string? error))
        {
            await Fail(context, error!).ConfigureAwait(false);
            return;
        }

        // ADR-198: a buffer or a distance asked on the ellipsoid — geodesic, preserveShape, or metres in degrees with
        // no plane named to work in — is made by the datastore's geography.
        if (operation is "buffer" or "distance")
        {
            (Calculation calculation, string? calculationError) = CalculationOf(form);

            if (calculationError is not null)
            {
                await Fail(context, calculationError).ConfigureAwait(false);
                return;
            }

            bool ellipsoidal = calculation != Calculation.Planar
                || (operation == "buffer" && NamedReference(form, "bufferSR") is null
                    && await LinearInGeographicAsync(context, form, "unit", srid, cancellation).ConfigureAwait(false))
                || (operation == "distance"
                    && await LinearInGeographicAsync(context, form, "distanceUnit", srid, cancellation).ConfigureAwait(false));

            if (ellipsoidal && operation == "buffer")
            {
                await GeodesicBufferAsync(context, form, request.Left, request.Distance, request.UnionResults, srid, cancellation)
                    .ConfigureAwait(false);
                return;
            }

            if (ellipsoidal)
            {
                await GeodesicDistanceAsync(context, form, request.Left[0], request.Right[0], srid, cancellation)
                    .ConfigureAwait(false);
                return;
            }
        }

        // ADR-145: units the request names are applied, and what cannot be is refused by name.
        if (GeodesicAsked(form) is { } geodesic)
        {
            await Fail(context, geodesic).ConfigureAwait(false);
            return;
        }

        /*
          <b>A buffer is made in `bufferSR` and answered in `outSR`, as ArcGIS's is — 2026-10-11.</b> Both were refused
          when they differed from the request's own reference, so *buffer this lat/lon point by 100 m* had no way to be
          asked: degrees cannot be buffered in metres, and naming a reference in metres was refused too. A reviewer
          walking the showcase tried it first. The geometries go into `bufferSR`, the distance is read in its units,
          and the buffers come back in `outSR`, or in the request's own reference when that is not named. A geodesic
          buffer is still refused: that is a measure on the ellipsoid, and this service measures in a plane.
        */
        int answerSrid = srid;

        if (operation == "buffer")
        {
            int work = NamedReference(form, "bufferSR") ?? srid;
            answerSrid = NamedReference(form, "outSR") ?? srid;

            if (work != Plain(srid))
            {
                try
                {
                    (IReadOnlyList<Geometry> moved, _) = await context.RequestServices
                        .GetRequiredService<IProjector>()
                        .ProjectAsync(request.Left, srid, work, cancellation)
                        .ConfigureAwait(false);
                    request = request with { Left = moved, Srid = work };
                }
                catch (Exception e) when (e is not OperationCanceledException)
                {
                    await Fail(context, $"The geometries could not be put into EPSG:{work.ToString(CultureInfo.InvariantCulture)} "
                        + $"to be buffered there: {e.Message}").ConfigureAwait(false);
                    return;
                }
            }
        }

        if (operation switch { "buffer" => "unit", "offset" => "offsetUnit", "generalize" => "deviationUnit", _ => null } is { } unitField)
        {
            (double scale, string? unitError) = await InputScaleAsync(context, form, unitField, request.Srid, cancellation).ConfigureAwait(false);

            if (unitError is not null)
            {
                await Fail(context, unitError).ConfigureAwait(false);
                return;
            }

            request = request with { Distance = request.Distance * scale };
        }

        double answerScale = 1;

        if (operation == "distance")
        {
            (answerScale, string? unitError) = await OutputScaleAsync(context, form, "distanceUnit", srid, cancellation).ConfigureAwait(false);

            if (unitError is not null)
            {
                await Fail(context, unitError).ConfigureAwait(false);
                return;
            }
        }

        // <b>This service's deadline, if an administrator set one.</b> Null leaves the engine's
        // own bound in force, so an untouched deployment behaves exactly as before. Passed on the
        // request rather than configured into the pool because the pool applies it per operation —
        // which is why setting it needs no restart, and why the earlier claim that it did was
        // wrong.
        (TimeSpan? deadline, long? preflight, TimeSpan? wait) = BoundsOf(context);
        request = request with { Deadline = deadline, PreflightPairs = preflight, Wait = wait };
        TellPoolTheIdleBudget(context, engine);

        EngineResult result = await engine
            .ComputeAsync(request, cancellation)
            .ConfigureAwait(false);

        if (result.Refusal is not EngineRefusal.None)
        {
            int status = result.Refusal switch
            {
                EngineRefusal.TooLarge or EngineRefusal.Invalid => 400,
                _ => 503,
            };

            await Results.Json(
                new
                {
                    error = new
                    {
                        code = status,
                        message = result.Message,
                        reason = result.Refusal.ToString(),
                        candidatePairs = result.CandidatePairs,
                        details = Array.Empty<string>(),
                    },
                },
                statusCode: status).ExecuteAsync(context).ConfigureAwait(false);
            return;
        }

        // <b>Reported, because a caller cannot otherwise tell a cheap request
        // from one that nearly hit the deadline.</b> Somebody batching these
        // needs to know they are close to the edge before they cross it.
        object cost = new
        {
            candidatePairs = result.CandidatePairs,
            milliseconds = result.Milliseconds,
            // From the engine when it is the pool, which it is in every configuration this
            // server ships. Reported so a caller batching these can tell a cheap request from
            // one that nearly hit the deadline — and reported as *enforced* rather than as the
            // compiled default, since the deadline is a setting now.
            candidatePairLimit = preflight
                ?? (engine as GeometryWorkerPool)?.EnforcedPreflightPairs
                ?? GeometryWorkerPool.MaximumCandidatePairs,
            deadlineSeconds = (deadline
                ?? (engine as GeometryWorkerPool)?.EnforcedDeadline
                ?? GeometryWorkerPool.Deadline).TotalSeconds,
        };

        if (result.Scalar is double scalar)
        {
            await Respond(context, operation, new { distance = scalar * answerScale, cost, note = PlanarNote })
                .ConfigureAwait(false);
            return;
        }

        if (result.Pairs is not null)
        {
            await Respond(context, operation, new
            {
                relations = result.Pairs
                    .Select(pair => new { geometry1Index = pair[0], geometry2Index = pair[1] })
                    .ToArray(),

                // The first pair's DE-9IM, so a caller whose predicate matched
                // nothing can see what the relation actually was instead of
                // guessing at their pattern.
                firstMatrix = result.Matrix,
                cost,
            }).ConfigureAwait(false);
            return;
        }

        if (operation == "generalize")
        {
            await Respond(context, operation, new
            {
                geometries = result.Geometries.Select(g => ToJson(g, srid)).ToArray(),
                cost,
                note = "Douglas-Peucker with a topology guard: no output ring crosses itself and "
                     + "no polygon is deleted, which plain Douglas-Peucker does at larger "
                     + "tolerances. The same algorithm a query's maxAllowableOffset uses, so the "
                     + "two agree. Every surviving vertex is an original one. This is not "
                     + "ArcGIS 'simplify', which repairs a geometry that is already invalid.",
            }).ConfigureAwait(false);
            return;
        }

        if (operation is "reshape" or "union")
        {
            // ArcGIS answers reshape and union with the one geometry, not a list. Union answered
            // a list of one until 2026-12-24, which no ArcGIS client reads (ADR-361 §5.35 step 53).
            await Respond(context, operation, new
            {
                geometry = result.Geometries.Count > 0 ? ToJson(result.Geometries[0], srid) : (JsonElement?)null,
                cost,
            }).ConfigureAwait(false);
            return;
        }

        if (operation == "cut")
        {
            // ArcGIS's shape: which target each piece came from, beside the pieces — the JS SDK reads both.
            await Respond(context, operation, new
            {
                cutIndexes = result.Indexes ?? [],
                geometries = result.Geometries.Select(g => ToJson(g, srid)).ToArray(),
                cost,
            }).ConfigureAwait(false);
            return;
        }

        IReadOnlyList<Geometry> answered = result.Geometries;

        if (Plain(answerSrid) != Plain(request.Srid) && answered.Count > 0)
        {
            try
            {
                (answered, _) = await context.RequestServices
                    .GetRequiredService<IProjector>()
                    .ProjectAsync(answered, request.Srid, Plain(answerSrid), cancellation)
                    .ConfigureAwait(false);
            }
            catch (Exception e) when (e is not OperationCanceledException)
            {
                await Fail(context, $"The buffers could not be put into EPSG:{Plain(answerSrid).ToString(CultureInfo.InvariantCulture)}: "
                    + e.Message).ConfigureAwait(false);
                return;
            }
        }

        await Respond(context, operation, new
        {
            geometries = answered.Select(g => ToJson(g, Plain(answerSrid) == Plain(request.Srid) ? srid : answerSrid)).ToArray(),
            cost,
        }).ConfigureAwait(false);
    }

    /// <summary>Esri's Web Mercator code read as EPSG's, which is how the projector names it.</summary>
    private static int Plain(int srid) => srid == 102100 ? 3857 : srid;

    /// <summary>
    /// Reads whatever operands the named operation takes.
    /// </summary>
    /// <remarks>
    /// <para>
    /// <b>Nine operations spell their operands nine ways, and this is where that
    /// lives.</b> ArcGIS names them per operation — <c>target</c> and
    /// <c>cutter</c> for cut, <c>geometry1</c> and <c>geometry2</c> for distance,
    /// <c>geometries1</c> and <c>geometries2</c> for relation — and a caller
    /// following Esri's documentation should not have to translate. The
    /// generic <c>geometries</c> is accepted everywhere as well, because it is
    /// what the form pages on this server send.
    /// </para>
    /// <para>
    /// <b>A missing distance is an error rather than a zero.</b> A zero buffer
    /// returns the input and a zero offset returns nothing, and either would look
    /// to a caller like the operation silently doing nothing.
    /// </para>
    /// </remarks>
    private static bool TryOperands(
        IFormCollection form,
        string operation,
        int srid,
        out EngineRequest request,
        out string? error)
    {
        request = default;
        error = null;

        List<Geometry> left;
        List<Geometry> right = [];
        double distance = 0;
        string? pattern = null;
        bool unionResults = false;

        switch (operation)
        {
            case "cut":
                // ArcGIS documents `target` as a list ({geometryType, geometries}); one bare geometry is read too.
                if (!(IsList(form, "target")
                        ? TryGeometries(form, srid, out left, out _, out error, "target")
                        : TryNamedGeometry(form, "target", srid, out left, out error))
                    || !TryNamedGeometry(form, "cutter", srid, out right, out error))
                {
                    return false;
                }

                break;

            // Q-99, ADR-150: the three editing calculations, each under the names the specification gives its operands.
            case "autoComplete":
                if (!TryGeometries(form, srid, out left, out _, out error, "polygons")
                    || !TryGeometries(form, srid, out right, out _, out error, "polylines"))
                {
                    return false;
                }

                break;

            case "reshape":
                if (!TryNamedGeometry(form, "target", srid, out left, out error)
                    || !TryNamedGeometry(form, "reshaper", srid, out right, out error))
                {
                    return false;
                }

                break;

            case "trimExtend":
                if (!TryGeometries(form, srid, out left, out _, out error, "polylines")
                    || !TryNamedGeometry(form, "trimExtendTo", srid, out right, out error))
                {
                    return false;
                }

                break;

            case "distance":
                if (!TryNamedGeometry(form, "geometry1", srid, out left, out error)
                    || !TryNamedGeometry(form, "geometry2", srid, out right, out error))
                {
                    return false;
                }

                break;

            case "relation":
                if (!TryGeometries(form, srid, out left, out _, out error, "geometries1")
                    || !TryGeometries(form, srid, out right, out _, out error, "geometries2"))
                {
                    return false;
                }

                if (!TryRelation(form, out pattern, out error))
                {
                    return false;
                }

                break;

            case "generalize":
                if (!TryGeometries(form, srid, out left, out _, out error)
                    || !TryDistance(form, "maxDeviation", out distance, out error))
                {
                    return false;
                }

                if (distance < 0)
                {
                    error = "'maxDeviation' cannot be negative. Zero removes only vertices that "
                          + "are exactly collinear.";
                    return false;
                }

                break;

            case "buffer":
            case "offset":
            case "simplify":
            case "union":
                if (!TryGeometries(form, srid, out left, out _, out error))
                {
                    return false;
                }

                // E3: a buffer is one answer per input unless the caller asks for them merged.
                unionResults = operation == "buffer"
                    && string.Equals(Field(form, "unionResults"), "true", StringComparison.OrdinalIgnoreCase);

                if (operation is "buffer" or "offset")
                {
                    string field = operation == "buffer" ? "distances" : "offsetDistance";

                    if (!TryDistance(form, field, out distance, out error))
                    {
                        return false;
                    }
                }

                break;

            default:
                // intersect and difference: a list against one shape, which
                // ArcGIS spells "geometry" beside "geometries".
                if (!TryGeometries(form, srid, out left, out _, out error)
                    || !TrySingleGeometry(form, srid, out right, out error))
                {
                    return false;
                }

                break;
        }

        EngineOperation kind = operation switch
        {
            "intersect" => EngineOperation.Intersect,
            "difference" => EngineOperation.Difference,
            "cut" => EngineOperation.Cut,
            "buffer" => EngineOperation.Buffer,
            "offset" => EngineOperation.Offset,
            "simplify" => EngineOperation.Simplify,
            "relation" => EngineOperation.Relate,
            "distance" => EngineOperation.Distance,
            "generalize" => EngineOperation.Generalize,
            "autoComplete" => EngineOperation.AutoComplete,
            "reshape" => EngineOperation.Reshape,
            "trimExtend" => EngineOperation.TrimExtend,
            _ => EngineOperation.Union,
        };

        request = new EngineRequest(kind, left, right, srid)
        {
            Distance = distance,
            Pattern = pattern,
            UnionResults = unionResults,
        };

        return true;
    }

    /// <summary>
    /// The Esri relation name, or the DE-9IM pattern it stands for.
    /// </summary>
    /// <remarks>
    /// <b>Four of Esri's relation names are refused rather than approximated.</b>
    /// <c>InteriorIntersection</c>, <c>LineCoincidence</c>, <c>LineTouch</c> and
    /// <c>PointTouch</c> are refinements of the standard predicates whose exact
    /// semantics are Esri's, and mapping them to the nearest DE-9IM pattern would
    /// produce answers that are right most of the time. A wrong spatial predicate
    /// is not a degraded answer — it is a caller filtering the wrong features and
    /// never finding out.
    /// </remarks>
    private static bool TryRelation(IFormCollection form, out string? pattern, out string? error)
    {
        pattern = null;
        error = null;

        string relation = Field(form, "relation") ?? string.Empty;
        string parameter = Field(form, "relationParam") ?? string.Empty;

        if (relation.Length == 0 && parameter.Length == 0)
        {
            error =
                "'relation' is required — one of esriGeometryRelationDisjoint, "
                + "esriGeometryRelationIntersection, esriGeometryRelationWithin, "
                + "esriGeometryRelationTouch, esriGeometryRelationCross, "
                + "esriGeometryRelationOverlap, or esriGeometryRelationRelation with a DE-9IM "
                + "pattern in 'relationParam'.";
            return false;
        }

        if (relation is "esriGeometryRelationRelation" or "" || parameter.Length > 0)
        {
            if (parameter.Length == 0)
            {
                error = "'relationParam' is required: it carries the DE-9IM pattern to match.";
                return false;
            }

            // E8 (ADR-146): Esri documents the parameter as its shape comparison language — RELATE(G1, G2, 'T*F**F***')
            // — and a bare pattern is read too. Anything else is refused here, in words, rather than reaching the topology
            // library and coming back as its complaint about a string it was never meant to see.
            System.Text.RegularExpressions.Match relate = System.Text.RegularExpressions.Regex.Match(
                parameter, @"^\s*RELATE\s*\(\s*G1\s*,\s*G2\s*,\s*['""]([012TFtf*]{9})['""]\s*\)\s*$",
                System.Text.RegularExpressions.RegexOptions.IgnoreCase);

            pattern = relate.Success ? relate.Groups[1].Value.ToUpperInvariant() : parameter.Trim();

            if (!IsDe9im(pattern))
            {
                error = $"'relationParam={parameter}' is neither a DE-9IM pattern — nine characters of 0, 1, 2, T, F or * — "
                    + "nor RELATE(G1, G2, '<pattern>'), the shape comparison language's one form this server reads.";
                pattern = null;
                return false;
            }

            return true;
        }

        switch (relation)
        {
            case "esriGeometryRelationInteriorIntersection":
            case "esriGeometryRelationLineCoincidence":
            case "esriGeometryRelationLineTouch":
            case "esriGeometryRelationPointTouch":
                error =
                    $"'{relation}' is not offered. It is a refinement of a standard predicate "
                    + "whose exact meaning is Esri's rather than OGC's, and approximating it "
                    + "would return answers that are wrong in the cases it exists to "
                    + "distinguish. Send esriGeometryRelationRelation with the DE-9IM pattern "
                    + "you want in 'relationParam'.";
                return false;

            case "esriGeometryRelationDisjoint":
            case "esriGeometryRelationIntersection":
            case "esriGeometryRelationIn":
            case "esriGeometryRelationWithin":
            case "esriGeometryRelationTouch":
            case "esriGeometryRelationCross":
            case "esriGeometryRelationOverlap":
                pattern = relation;
                return true;

            default:
                // <b>Checked here rather than in the engine.</b> Anything that is
                // not a name we know has to be a DE-9IM pattern, and letting a
                // misspelt relation name travel to the worker produced
                // "Should be length 9: esriGeometryRelationIntersection" — the
                // topology library's complaint about a string it was never meant
                // to see.
                if (!IsDe9im(relation))
                {
                    error =
                        $"'{relation}' is neither a relation this server knows nor a DE-9IM "
                        + "pattern. A DE-9IM pattern is nine characters of 0, 1, 2, T, F or *.";
                    return false;
                }

                pattern = relation;
                return true;
        }
    }

    /// <summary>Whether a string is shaped like a DE-9IM pattern.</summary>
    private static bool IsDe9im(string value)
    {
        if (value.Length != 9)
        {
            return false;
        }

        foreach (char c in value)
        {
            if (c is not ('0' or '1' or '2' or 'T' or 'F' or '*'))
            {
                return false;
            }
        }

        return true;
    }

    /// <summary>Reads a required distance, which may be negative.</summary>
    private static bool TryDistance(
        IFormCollection form, string field, out double distance, out string? error)
    {
        distance = 0;
        error = null;

        string raw = Field(form, field) ?? string.Empty;

        // ArcGIS's buffer takes a comma-separated list, one distance per ring.
        // We buffer at one distance and say so rather than silently using the
        // first of several a caller meant as several.
        if (raw.Contains(',', StringComparison.Ordinal))
        {
            error =
                $"'{field}' takes one distance here. ArcGIS accepts a list and returns a ring "
                + "per distance; this server buffers once, so send one value and repeat the "
                + "request for the others.";
            return false;
        }

        if (raw.Length == 0)
        {
            error = $"'{field}' is required, in the units of the spatial reference.";
            return false;
        }

        if (!double.TryParse(raw, NumberStyles.Float, CultureInfo.InvariantCulture, out distance)
            || double.IsNaN(distance) || double.IsInfinity(distance))
        {
            error = $"'{field}' must be a number.";
            return false;
        }

        return true;
    }

    /// <summary>One geometry under a name this operation chose.</summary>
    private static bool TryNamedGeometry(
        IFormCollection form, string field, int srid,
        out List<Geometry> geometries, out string? error)
    {
        geometries = [];
        error = null;

        string raw = Field(form, field) ?? string.Empty;

        if (raw.Length == 0)
        {
            error = $"'{field}' is required.";
            return false;
        }

        try
        {
            using JsonDocument document = JsonDocument.Parse(raw);

            if (!ArcGisGeometryReader.TryRead(
                    Unwrapped(document.RootElement), srid, out Geometry? geometry, out error))
            {
                return false;
            }

            geometries = [geometry!];
            return true;
        }
        catch (JsonException e)
        {
            error = $"'{field}' is not valid JSON: {e.Message}";
            return false;
        }
    }

    /// <summary>The single-geometry operand, which ArcGIS calls "geometry".</summary>
    private static bool TrySingleGeometry(
        IFormCollection form, int srid, out List<Geometry> geometries, out string? error)
    {
        geometries = [];
        error = null;

        string raw = form["geometry"].ToString();

        if (string.IsNullOrWhiteSpace(raw))
        {
            error =
                "'geometry' is required: it is the shape the list in 'geometries' is overlaid "
                + "against. Only 'union' takes a single list.";
            return false;
        }

        try
        {
            using JsonDocument document = JsonDocument.Parse(raw);

            if (!ArcGisGeometryReader.TryRead(Unwrapped(document.RootElement), srid, out Geometry? geometry,
                    out error))
            {
                return false;
            }

            geometries = [geometry!];
            return true;
        }
        catch (JsonException e)
        {
            error = $"'geometry' is not valid JSON: {e.Message}";
            return false;
        }
    }

    // ---------- project ----------

    /// <summary>
    /// Moves geometries between coordinate reference systems.
    /// </summary>
    /// <remarks>
    /// <b>The response says which PROJ did it.</b> geometry-crs-policy §3: several
    /// transformation paths usually exist between two systems and they differ by
    /// metres, which for cadastral and survey work is legally significant. PROJ
    /// picks one, and falls back to a ballpark transformation when the grids for
    /// the accurate path are missing — without failing. A silent default is the
    /// problem; a documented one is not.
    /// </remarks>
    private static async Task ProjectAsync(
        HttpContext context, IProjector projector, CancellationToken cancellation)
    {
        if (!TryForm(context, out IFormCollection form, out string? formError))
        {
            await Fail(context, formError!).ConfigureAwait(false);
            return;
        }

        // ADR-160: a transformation named — as findTransformations listed it — is the one applied; E6 (ADR-146) refused it
        // while this server could not pin one.
        string? pinned = Field(form, "transformation");

        // E5 (ADR-146): an outSR given as WKT — a custom projection, a local grid — is projected to by its definition.
        string? outWkt = WktOf(Field(form, "outSR"));

        // ADR-361 §5.35 step 38: an inSR given as WKT too, as ArcGIS's project takes it — a shapefile's .prj, which
        // names a national grid by its definition and no code, is what a browser reading the file has to send.
        string? inWkt = WktOf(Field(form, "inSR"));
        int inSr = 0;
        string? sridError = null;

        if ((inWkt is null && !TrySrid(form, "inSR", out inSr, out sridError))
            || (outWkt is null && !TrySrid(form, "outSR", out _, out sridError)))
        {
            await Fail(context, sridError!).ConfigureAwait(false);
            return;
        }

        int outSr = 0;

        if (outWkt is null)
        {
            TrySrid(form, "outSR", out outSr, out _);
        }

        // E5: envelopes — a map's extent, the commonest thing projected — are read, and a point's z kept.
        (List<Envelope>? envelopes, List<double?> zs) = Unenveloped(form);
        List<Geometry> geometries;
        string? error;

        if (envelopes is not null)
        {
            geometries = [.. envelopes.Select(Densified)];
        }
        else if (!TryGeometries(form, inSr, out geometries, out _, out error))
        {
            await Fail(context, error!).ConfigureAwait(false);
            return;
        }

        IReadOnlyList<Geometry> projected;
        ProjectionProvenance provenance;
        TransformationPath? path = null;

        if (inWkt is not null)
        {
            if (pinned is not null)
            {
                await Fail(context, "A `transformation` is applied between two references with codes; an `inSR` written as WKT "
                    + "has none to lead from.").ConfigureAwait(false);
                return;
            }

            Npgsql.NpgsqlDataSource db = context.RequestServices.GetRequiredKeyedService<Npgsql.NpgsqlDataSource>(Program.DatastorePool);

            if (await ProjectFromDefinitionAsync(db, geometries, inWkt, outWkt, outSr, cancellation).ConfigureAwait(false) is not { } moved)
            {
                await Fail(context, "The `inSR` WKT is not a definition this server's projection engine can read.").ConfigureAwait(false);
                return;
            }

            projected = moved;
            int described = outWkt is null ? outSr : 4326;
            provenance = await projector.DescribeAsync(described, described, cancellation).ConfigureAwait(false);
        }
        else if (pinned is not null)
        {
            if (outWkt is not null)
            {
                await Fail(context, "A `transformation` is applied between two references with codes; an `outSR` written as WKT "
                    + "has none to lead to.").ConfigureAwait(false);
                return;
            }

            Npgsql.NpgsqlDataSource db = context.RequestServices.GetRequiredKeyedService<Npgsql.NpgsqlDataSource>(Program.DatastorePool);
            int? fromGeo = await GeographicOfAsync(db, inSr, cancellation).ConfigureAwait(false);
            int? toGeo = await GeographicOfAsync(db, outSr, cancellation).ConfigureAwait(false);

            if (fromGeo is null || toGeo is null)
            {
                await Fail(context, $"{(fromGeo is null ? inSr : outSr)} is not a reference this server knows.").ConfigureAwait(false);
                return;
            }

            if (!TryPinnedPath(pinned, Field(form, "transformForward"), fromGeo.Value, toGeo.Value, out path, out string? pinError))
            {
                await Fail(context, pinError!).ConfigureAwait(false);
                return;
            }

            (IReadOnlyList<Geometry>? moved, string? moveError) =
                await ProjectThroughAsync(db, geometries, inSr, fromGeo.Value, path!, outSr, cancellation).ConfigureAwait(false);

            if (moved is null)
            {
                await Fail(context, moveError!).ConfigureAwait(false);
                return;
            }

            projected = moved;
            ProjectionProvenance described = await projector.DescribeAsync(inSr, outSr, cancellation).ConfigureAwait(false);
            provenance = described with { Accuracy = path!.Accuracy, Caution = null };
        }
        else if (outWkt is not null)
        {
            if (await projector.ProjectToDefinitionAsync(geometries, inSr, outWkt, cancellation).ConfigureAwait(false) is not { } moved)
            {
                await Fail(context, "The `outSR` WKT is not a definition this server's projection engine can read.").ConfigureAwait(false);
                return;
            }

            projected = moved;
            provenance = await projector.DescribeAsync(inSr, inSr, cancellation).ConfigureAwait(false);
        }
        else
        {
            (projected, provenance) = await projector.ProjectAsync(geometries, inSr, outSr, cancellation).ConfigureAwait(false);
        }

        JsonElement Answer(Geometry g, int index)
        {
            if (envelopes is not null)
            {
                Envelope box = g.Envelope;
                return JsonSerializer.SerializeToElement(new
                {
                    xmin = box.MinX,
                    ymin = box.MinY,
                    xmax = box.MaxX,
                    ymax = box.MaxY,
                    spatialReference = outWkt is null ? (object)new { wkid = outSr } : new { wkt = outWkt },
                });
            }

            JsonElement written = ToJson(g, outSr);

            if ((index < zs.Count && zs[index] is { }) || outWkt is not null)
            {
                System.Text.Json.Nodes.JsonObject node = System.Text.Json.Nodes.JsonNode.Parse(written.GetRawText())!.AsObject();

                if (index < zs.Count && zs[index] is { } z && g is Point)
                {
                    node["z"] = z;
                }

                if (outWkt is not null)
                {
                    node["spatialReference"] = new System.Text.Json.Nodes.JsonObject { ["wkt"] = outWkt };
                }

                return JsonSerializer.SerializeToElement(node);
            }

            return written;
        }

        await Respond(context, "project", new
        {
            geometries = projected.Select(Answer).ToArray(),
            transformation = new
            {
                engine = provenance.Engine,
                fromSR = inWkt is null ? (object)inSr : "wkt",
                toSR = outWkt is null ? (object)outSr : "wkt",

                // Null rather than a number, because ST_Transform does not report
                // which pipeline it chose. Pinning a pipeline is what
                // geometry-crs-policy §3 asks for and nobody has designed it.
                accuracyMetres = provenance.Accuracy,

                // <b>What the server can find out, since it cannot find out the
                // accuracy.</b> Whether a datum was crossed is readable from the
                // two references alone, and it is the difference between a
                // transformation that is exact by construction and one that can
                // be metres out with no error and no visual signature (D-32).
                datumShift = provenance.DatumShift,
                caution = provenance.Caution,
                // ADR-160: the transformation named, when one was.
                applied = path?.Steps.Select(Step).ToArray(),
                note = path is not null
                    ? "The transformation applied is the one named; accuracyMetres is the register's for it."
                    : "The transformation path was chosen by PROJ. Where several exist they "
                     + "differ by metres; name one with `transformation`, as findTransformations "
                     + "lists them. When datumShift is true, read 'caution' before treating this as "
                     + "authoritative.",
            },
        }).ConfigureAwait(false);
    }

    /// <summary>The WKT an <c>outSR</c> gives — <c>{"wkt":"PROJCS[…]"}</c> — or null when it names a code.</summary>
    private static string? WktOf(string? field)
    {
        if (field is null || !field.TrimStart().StartsWith('{'))
        {
            return null;
        }

        try
        {
            using JsonDocument document = JsonDocument.Parse(field);
            return document.RootElement.TryGetProperty("wkid", out _) || document.RootElement.TryGetProperty("latestWkid", out _)
                ? null
                : document.RootElement.TryGetProperty("wkt", out JsonElement wkt) && wkt.ValueKind == JsonValueKind.String
                    ? wkt.GetString()
                    : null;
        }
        catch (JsonException)
        {
            return null;
        }
    }

    /// <summary>
    /// The envelopes a project request carries — <c>geometryType: esriGeometryEnvelope</c>, as the JS SDK sends an
    /// extent — or null; and each point's z, which the reader does not carry and a projection does not change.
    /// </summary>
    private static (List<Envelope>? Envelopes, List<double?> Zs) Unenveloped(IFormCollection form)
    {
        List<double?> zs = [];

        if (Field(form, "geometries") is not { } raw)
        {
            return (null, zs);
        }

        try
        {
            using JsonDocument document = JsonDocument.Parse(raw);
            JsonElement root = document.RootElement;
            JsonElement list = root.ValueKind == JsonValueKind.Array ? root
                : root.TryGetProperty("geometries", out JsonElement inner) ? inner : default;

            if (list.ValueKind != JsonValueKind.Array)
            {
                return (null, zs);
            }

            bool envelope = root.ValueKind == JsonValueKind.Object && root.TryGetProperty("geometryType", out JsonElement type)
                && type.GetString() == "esriGeometryEnvelope";

            if (!envelope && list.GetArrayLength() > 0 && list[0].TryGetProperty("xmin", out _))
            {
                envelope = true;
            }

            if (envelope)
            {
                List<Envelope> boxes = [];

                foreach (JsonElement e in list.EnumerateArray())
                {
                    boxes.Add(new Envelope(e.GetProperty("xmin").GetDouble(), e.GetProperty("ymin").GetDouble(),
                        e.GetProperty("xmax").GetDouble(), e.GetProperty("ymax").GetDouble()));
                }

                return (boxes, zs);
            }

            foreach (JsonElement e in list.EnumerateArray())
            {
                zs.Add(e.ValueKind == JsonValueKind.Object && e.TryGetProperty("z", out JsonElement z) && z.TryGetDouble(out double value)
                    ? value : null);
            }
        }
        catch (Exception e) when (e is JsonException or KeyNotFoundException or InvalidOperationException)
        {
            return (null, zs);
        }

        return (null, zs);
    }

    /// <summary>
    /// An envelope as a polygon whose edges carry 24 points each, so its projection bounds what the rectangle covers —
    /// a projected rectangle's edges curve, and its four corners alone undercount it.
    /// </summary>
    private static Polygon Densified(Envelope box)
    {
        const int Steps = 24;
        List<double> xy = [];

        void Edge(double x0, double y0, double x1, double y1)
        {
            for (int i = 0; i < Steps; i++)
            {
                xy.Add(x0 + ((x1 - x0) * i / Steps));
                xy.Add(y0 + ((y1 - y0) * i / Steps));
            }
        }

        Edge(box.MinX, box.MinY, box.MinX, box.MaxY);
        Edge(box.MinX, box.MaxY, box.MaxX, box.MaxY);
        Edge(box.MaxX, box.MaxY, box.MaxX, box.MinY);
        Edge(box.MaxX, box.MinY, box.MinX, box.MinY);
        xy.Add(box.MinX);
        xy.Add(box.MinY);

        return new Polygon(new LinearRing(XySequence.Wrap([.. xy])));
    }

    // ---------- measures ----------

    /// <summary>Planar area and perimeter of each polygon.</summary>
    private static async Task AreasAndLengths(HttpContext context, CancellationToken cancellation)
    {
        if (!TryMeasurable(context, out List<Geometry> geometries, out string? error))
        {
            await Fail(context, error!).ConfigureAwait(false);
            return;
        }

        // ADR-198: a geodesic or preserveShape calculation, or a linear unit in a geographic reference, is measured on
        // the ellipsoid; planar stays ADR-145's.
        if (await EllipsoidalAsync(context, "areasAndLengths", cancellation).ConfigureAwait(false) is { } ellipsoid)
        {
            await GeodesicMeasuresAsync(
                context, "areasAndLengths", geometries, ellipsoid.Form, ellipsoid.Srid, ellipsoid.Calculation, cancellation)
                .ConfigureAwait(false);
            return;
        }

        (double lengthScale, double areaScale, string? unitError) = await MeasureScalesAsync(context, true, cancellation)
            .ConfigureAwait(false);

        if (unitError is not null)
        {
            await Fail(context, unitError).ConfigureAwait(false);
            return;
        }

        await Respond(context, "areasAndLengths", new
        {
            areas = geometries.Select(g => GeometryMeasures.Area(g) * areaScale).ToArray(),
            lengths = geometries.Select(g => GeometryMeasures.Length(g) * lengthScale).ToArray(),
            note = PlanarNote,
        }).ConfigureAwait(false);
    }

    /// <summary>
    /// ADR-145: the factors a measure in the reference's units is multiplied by to be in the units asked —
    /// <c>lengthUnit</c>, and for areas <c>areaUnit</c> — with a geodesic measure refused by name.
    /// </summary>
    private static async Task<(double Length, double Area, string? Error)> MeasureScalesAsync(
        HttpContext context, bool areas, CancellationToken cancellation)
    {
        if (!TryForm(context, out IFormCollection form, out string? formError))
        {
            return (0, 0, formError);
        }

        if (GeodesicAsked(form) is { } geodesic)
        {
            return (0, 0, geodesic);
        }

        if (!TrySrid(form, SridField(form), out int srid, out string? sridError))
        {
            return (0, 0, sridError);
        }

        (double length, string? lengthError) = await OutputScaleAsync(context, form, "lengthUnit", srid, cancellation).ConfigureAwait(false);

        if (lengthError is not null)
        {
            return (0, 0, lengthError);
        }

        if (!areas)
        {
            return (length, 1, null);
        }

        (double area, string? areaError) = await AreaScaleAsync(context, form, srid, cancellation).ConfigureAwait(false);
        return areaError is null ? (length, area, null) : (0, 0, areaError);
    }

    /// <summary>Planar length of each geometry.</summary>
    private static async Task Lengths(HttpContext context, CancellationToken cancellation)
    {
        if (!TryMeasurable(context, out List<Geometry> geometries, out string? error))
        {
            await Fail(context, error!).ConfigureAwait(false);
            return;
        }

        // ADR-198: a geodesic or preserveShape calculation, or a linear unit in a geographic reference, is measured on
        // the ellipsoid; planar stays ADR-145's.
        if (await EllipsoidalAsync(context, "lengths", cancellation).ConfigureAwait(false) is { } ellipsoid)
        {
            await GeodesicMeasuresAsync(
                context, "lengths", geometries, ellipsoid.Form, ellipsoid.Srid, ellipsoid.Calculation, cancellation)
                .ConfigureAwait(false);
            return;
        }

        (double lengthScale, _, string? unitError) = await MeasureScalesAsync(context, false, cancellation).ConfigureAwait(false);

        if (unitError is not null)
        {
            await Fail(context, unitError).ConfigureAwait(false);
            return;
        }

        await Respond(context, "lengths", new
        {
            lengths = geometries.Select(g => GeometryMeasures.Length(g) * lengthScale).ToArray(),
            note = PlanarNote,
        }).ConfigureAwait(false);
    }

    /// <summary>A point inside each polygon, for placing a label.</summary>
    private static async Task LabelPoints(HttpContext context)
    {
        if (!TryForm(context, out IFormCollection form, out string? formError))
        {
            await Fail(context, formError!).ConfigureAwait(false);
            return;
        }

        if (!TrySrid(form, "sr", out int srid, out string? sridError))
        {
            await Fail(context, sridError!).ConfigureAwait(false);
            return;
        }

        // E1: the JS SDK sends labelPoints' polygons as `polygons`.
        if (!TryGeometries(form, srid, out List<Geometry> geometries, out _, out string? error,
                Field(form, "geometries") is null && Field(form, "polygons") is not null ? "polygons" : "geometries"))
        {
            await Fail(context, error!).ConfigureAwait(false);
            return;
        }

        await Respond(context, "labelPoints", new
        {
            labelPoints = geometries
                .Select(GeometryMeasures.LabelPoint)
                .Where(p => p is not null)
                .Select(p => ToJson(p!, srid))
                .ToArray(),
            note = "A point guaranteed to be inside the polygon, not its centroid — the centroid "
                 + "of a crescent falls outside it, which puts the label in the sea.",
        }).ConfigureAwait(false);
    }

    /// <summary>The smallest convex polygon containing every input geometry.</summary>
    /// <remarks>
    /// <b>One hull for the whole set, which is what ArcGIS returns.</b> Hulling
    /// each geometry separately would be a different and less useful operation,
    /// and a caller who wanted that can send one geometry at a time.
    /// </remarks>
    private static async Task ConvexHull(HttpContext context)
    {
        if (!TryMeasurable(context, out List<Geometry> geometries, out string? error))
        {
            await Fail(context, error!).ConfigureAwait(false);
            return;
        }

        if (!TrySrid(context, out int srid, out string? sridError))
        {
            await Fail(context, sridError!).ConfigureAwait(false);
            return;
        }

        Geometry hull = GeometryOperations.ConvexHull(geometries);

        await Respond(context, "convexHull", new
        {
            geometry = ToJson(hull, srid),
            note = "The hull of every input geometry together, which is what ArcGIS returns. "
                 + "A hull of fewer than three distinct points is a point or a line rather than "
                 + "a degenerate polygon.",
        }).ConfigureAwait(false);
    }

    /// <summary>Adds vertices so no segment exceeds a length.</summary>
    private static async Task Densify(HttpContext context, CancellationToken cancellation)
    {
        if (!TryMeasurable(context, out List<Geometry> geometries, out string? error))
        {
            await Fail(context, error!).ConfigureAwait(false);
            return;
        }

        if (!TrySrid(context, out int srid, out string? sridError))
        {
            await Fail(context, sridError!).ConfigureAwait(false);
            return;
        }

        if (!TryPositive(context, "maxSegmentLength", out double step, out string? stepError))
        {
            await Fail(context, stepError!).ConfigureAwait(false);
            return;
        }

        // ADR-198: a geodesic densify adds points along the geodesic, the step in metres or the unit asked, and the same
        // output cap holds — counted from the geodesic lengths before anything is made.
        if (await EllipsoidalAsync(context, "densify", cancellation).ConfigureAwait(false) is { } ellipsoid)
        {
            (double stepMetres, string? stepUnitError) = await GeodesicUnitAsync(
                context, ellipsoid.Form, "lengthUnit", srid, cancellation).ConfigureAwait(false);
            (List<(double Length, double Area)>? measures, string? measureError) = stepUnitError is null
                ? await MeasureOnTheEllipsoidAsync(context, geometries, srid, Calculation.Geodesic, cancellation).ConfigureAwait(false)
                : (null, stepUnitError);

            if (measureError is not null)
            {
                await Fail(context, measureError).ConfigureAwait(false);
                return;
            }

            double estimate = measures!.Sum(m => m.Length / (step * stepMetres)) + geometries.Sum(g => GeometryOperations.DensifiedVertexCount(g, double.MaxValue));

            if (estimate > MaximumVertices)
            {
                await Fail(context, $"`maxSegmentLength` of {step.ToString(CultureInfo.InvariantCulture)} would produce about "
                    + $"{estimate:N0} vertices along these geodesics, and this operation returns at most {MaximumVertices:N0}. "
                    + "Send a larger `maxSegmentLength`, or fewer geometries.").ConfigureAwait(false);
                return;
            }

            (IReadOnlyList<Geometry>? densified, string? densifyError) = await GeodesicDensifyAsync(
                context, ellipsoid.Form, geometries, step, srid, cancellation).ConfigureAwait(false);

            if (densifyError is not null)
            {
                await Fail(context, densifyError).ConfigureAwait(false);
                return;
            }

            await Respond(context, "densify", new
            {
                geometries = densified!.Select(g => ToJson(g, srid)).ToArray(),
                note = GeodesicNote,
            }).ConfigureAwait(false);
            return;
        }

        // ADR-145: a segment length in the unit asked, and a geodesic densify refused by name.
        if (TryForm(context, out IFormCollection form, out _))
        {
            if (GeodesicAsked(form) is { } geodesic)
            {
                await Fail(context, geodesic).ConfigureAwait(false);
                return;
            }

            (double scale, string? unitError) = await InputScaleAsync(context, form, "lengthUnit", srid, cancellation).ConfigureAwait(false);

            if (unitError is not null)
            {
                await Fail(context, unitError).ConfigureAwait(false);
                return;
            }

            step *= scale;
        }

        // <b>The cap on the way out, not only on the way in — [Q-115](../../docs/open-questions.md).</b>
        // Every other operation here is one pass over the coordinates, so the input cap
        // bounds the work exactly, which is ADR-022 §3's argument and is true of them.
        // Densify is the exception: its cost is its *output*, and its output is a
        // function of a number the caller chooses. Measured: a two-vertex line one
        // kilometre long at `maxSegmentLength=0.001` produces 1,000,001 vertices and
        // 47 MB, and nothing stopped the same call at 0.000001. The input cap sees two
        // vertices and waves it through.
        //
        // <b>Counted before anything is allocated, which is why this is a refusal
        // rather than a timeout.</b> A clock would abandon the response while the CPU
        // kept burning; the count is one pass over the same coordinates the operation
        // would walk, and it is exact.
        long produced = geometries.Sum(g => GeometryOperations.DensifiedVertexCount(g, step));

        if (produced > MaximumVertices)
        {
            await Fail(
                context,
                $"`maxSegmentLength` of {step.ToString(CultureInfo.InvariantCulture)} would "
                + $"produce {produced:N0} vertices from this input, and this operation returns "
                + $"at most {MaximumVertices:N0}. Densify adds vertices in proportion to segment "
                + "length divided by this value, so a small value on a long geometry grows "
                + "without bound. Send a larger `maxSegmentLength`, or fewer geometries.")
                .ConfigureAwait(false);

            return;
        }

        await Respond(context, "densify", new
        {
            geometries = geometries
                .Select(g => ToJson(GeometryOperations.Densify(g, step), srid)).ToArray(),
            note = "Every original coordinate survives at its original value; densifying only "
                 + "adds. Planar: the length is in the units of the spatial reference; "
                 + "geodesic=true densifies along geodesics instead (ADR-198).",
        }).ConfigureAwait(false);
    }

    /// <summary>Reads a spatial reference from a request already read as a form.</summary>
    private static bool TrySrid(HttpContext context, out int srid, out string? error)
    {
        srid = 0;
        error = null;

        return TryForm(context, out IFormCollection form, out error)
               && TrySrid(form, "sr", out srid, out error);
    }

    /// <summary>Reads a numeric parameter, refusing the values that make no sense.</summary>
    private static bool TryPositive(
        HttpContext context, string name, out double value, out string? error,
        bool allowZero = false)
    {
        value = 0;
        error = null;

        if (!TryForm(context, out IFormCollection form, out error))
        {
            return false;
        }

        string? raw = Field(form, name);

        if (string.IsNullOrWhiteSpace(raw))
        {
            error = $"'{name}' is required, in the units of the spatial reference.";
            return false;
        }

        if (!double.TryParse(raw, NumberStyles.Float, CultureInfo.InvariantCulture, out value)
            || double.IsNaN(value) || double.IsInfinity(value))
        {
            error = $"'{name}' must be a number.";
            return false;
        }

        // <b>Zero is a real answer for one of these and an infinite loop for the
        // other.</b> A zero deviation removes exactly the collinear vertices; a
        // zero segment length asks for infinitely many.
        if (value < 0 || (!allowZero && value == 0))
        {
            error = allowZero
                ? $"'{name}' cannot be negative."
                : $"'{name}' must be greater than zero \u2014 zero would ask for an unbounded "
                  + "number of vertices.";
            return false;
        }

        return true;
    }

    private const string PlanarNote =
        "Planar measurement, in the units of the spatial reference. These are NOT geodesic: in "
        + "Web Mercator, area is overstated by sec squared of the latitude — roughly 1.75x at "
        + "Istanbul and 4x at Helsinki. Send calculationType=geodesic, or geodesic=true, for a "
        + "measure on the ellipsoid (ADR-198).";

    // ---------- reading the request ----------

    private static bool TryMeasurable(
        HttpContext context, out List<Geometry> geometries, out string? error)
    {
        geometries = [];

        if (!TryForm(context, out IFormCollection form, out error))
        {
            return false;
        }

        if (!TrySrid(form, SridField(form), out int srid, out error))
        {
            return false;
        }

        // E1: the JS SDK names the list for what it holds — polygons for areasAndLengths and labelPoints, polylines for
        // lengths — where this server's own forms send geometries.
        string field = Field(form, "geometries") is not null ? "geometries"
            : Field(form, "polygons") is not null ? "polygons"
            : Field(form, "polylines") is not null ? "polylines"
            : "geometries";
        return TryGeometries(form, srid, out geometries, out _, out error, field);
    }

    /// <summary>Marks a refusal as being about size rather than about correctness.</summary>
    /// <remarks>
    /// <b>On the context because `TryForm` has eight callers and one of its refusals is a
    /// different status.</b> [D-148](../../docs/architecture-debt.md): a caller has to be able to
    /// tell *too large* from *wrong*, and they do different things about each. Threading a status
    /// through eight signatures to carry one boolean is how a signature grows a parameter nobody
    /// reads — the same reasoning `ServiceLookup` gives for its own marker.
    /// </remarks>
    private const string TooLargeKey = "gis-geometry-body-too-large";

    /// <summary>How large a body this server will read, or null when it does not say.</summary>
    /// <remarks>
    /// <b>Asked of the request rather than written down.</b> The limit is Kestrel's and a
    /// deployment can change it; a constant here would be right until somebody did.
    /// </remarks>
    private static long? BodyCeiling(HttpContext context) =>
        context.Features
            .Get<Microsoft.AspNetCore.Http.Features.IHttpMaxRequestBodySizeFeature>()
            ?.MaxRequestBodySize;

    private static bool TryForm(HttpContext context, out IFormCollection form, out string? error)
    {
        error = null;

        // <b>A GET carries its parameters in the query, and means the same
        // thing.</b> Converted here rather than threading a second collection
        // through every reader, because the parse rules — the vertex cap, the
        // wkid forms, the two shapes of 'geometries' — must not have two
        // implementations that can disagree about what a request said.
        if (HttpMethods.IsGet(context.Request.Method))
        {
            form = new FormCollection(context.Request.Query.ToDictionary(
                pair => pair.Key, pair => pair.Value, StringComparer.OrdinalIgnoreCase));

            return true;
        }

        // <b>The ceiling this surface reads, set before the body is touched -- D-188.</b>
        // Measured: a 22.9 MB body took 3.7-4.8 seconds to refuse, because the whole thing
        // was read and its JSON materialised before any geometry was looked at -- so refusing
        // on the first malformed shape cost exactly what refusing on the last did. None of
        // this server's other bounds applies: the ten-second deadline bounds the work and
        // admission control bounds the database. Parsing is neither.
        //
        // <b>The setting, not a second refusal.</b> D-148 already built the refusal and its
        // words -- 413 with `MB in one body` and the vertex count -- and Kestrel already
        // checks `Content-Length` against this ceiling before reading a byte. Adding a check
        // here produced a 400 in different words that shadowed it, which is [D-46] exactly:
        // one behaviour, two implementations, and the older one silently stops being the one
        // that runs. Lowering the ceiling is the whole change.
        if (context.Features.Get<Microsoft.AspNetCore.Http.Features.IHttpMaxRequestBodySizeFeature>()
            is { IsReadOnly: false } bodyLimit)
        {
            bodyLimit.MaxRequestBodySize = MaximumRequestBytes;
        }

        if (context.Request.HasFormContentType)
        {
            /*
              <b>Measured before it is read, [D-148](../../docs/architecture-debt.md).</b> A body
              past Kestrel's ceiling used to end the connection: the client saw
              `EOF occurred in violation of protocol` after 23 milliseconds, which is a TLS error
              rather than a status code, and nothing reached the request log because no request
              was ever dispatched. Found while measuring D-31 \u2014 two 600,000-vertex operands
              encode to about 50 MB against a 30 MB default.

              <b>`Content-Length` rather than the body itself</b>, because the point is to answer
              without draining fifty megabytes. A chunked body has no length and falls through to
              the catch below, which is the same refusal arriving later.
            */
            if (context.Request.ContentLength is { } sent
                && BodyCeiling(context) is { } ceiling
                && sent > ceiling)
            {
                form = FormCollection.Empty;
                error =
                    $"This request is {sent / 1_000_000.0:0.#} MB and this server reads at most "
                    + $"{ceiling / 1_000_000.0:0.#} MB in one body. The documented bound is "
                    + $"{MaximumVertices:N0} vertices, and a batch that size can exceed the byte "
                    + "ceiling first \u2014 split it. The service document reports both, as "
                    + "maximumVertices and maximumRequestBytes.";

                context.Items[TooLargeKey] = true;

                return false;
            }

            try
            {
                form = context.Request.Form;
                return true;
            }
            catch (Microsoft.AspNetCore.Http.BadHttpRequestException e)
            {
                // <b>The same refusal for a body whose size was not declared.</b> Kestrel raises
                // this while reading past its ceiling; uncaught it is a 400 with the framework's
                // own words, which name neither bound. D-148.
                form = FormCollection.Empty;
                error =
                    "This request is larger than this server reads in one body"
                    + (BodyCeiling(context) is { } limit
                        ? $" ({limit / 1_000_000.0:0.#} MB)"
                        : string.Empty)
                    + $". The documented bound is {MaximumVertices:N0} vertices; split the batch. "
                    + $"({e.Message})";

                context.Items[TooLargeKey] = true;

                return false;
            }
            catch (System.IO.InvalidDataException e)
            {
                // <b>A body too large is the caller's problem, not a fault.</b>
                // Uncaught this reached the exception handler as a 500 saying
                // "the server failed to handle this request" — for a request
                // that was refused correctly, by a limit nobody had documented,
                // before the documented one could apply.
                form = FormCollection.Empty;
                context.Items[TooLargeKey] = true;

                error =
                    "The request body is larger than this server will read in one form. "
                    + $"The documented bound is {MaximumVertices:N0} vertices; split the batch. "
                    + $"({e.Message})";
                return false;
            }
        }

        form = FormCollection.Empty;

        // ArcGIS clients post these form-encoded. Saying so beats a parse error
        // about a field that was never going to be found.
        error = "GeometryServer operations are posted form-encoded, as ArcGIS clients send them. "
              + "Set Content-Type: application/x-www-form-urlencoded.";
        return false;
    }

    private static bool TrySrid(IFormCollection form, string name, out int srid, out string? error)
    {
        srid = 0;
        error = null;

        string? raw = Field(form, name);

        if (string.IsNullOrWhiteSpace(raw))
        {
            error = $"'{name}' is required and names the spatial reference as a well-known id.";
            return false;
        }

        // An SR can arrive as a bare number or as {"wkid":3857}, and both are
        // what real clients send.
        if (int.TryParse(raw, NumberStyles.Integer, CultureInfo.InvariantCulture, out srid))
        {
            srid = Canonical(srid);
            return true;
        }

        try
        {
            JsonElement json = JsonDocument.Parse(raw).RootElement;

            if (json.TryGetProperty("wkid", out JsonElement wkid) && wkid.TryGetInt32(out srid))
            {
                srid = Canonical(srid);
                return true;
            }
        }
        catch (JsonException)
        {
            // Falls through to the message below, which is more use than the
            // parser's.
        }

        error = $"'{name}' must be a well-known id, either as a number or as {{\"wkid\": 3857}}.";
        return false;
    }

    /// <summary>102100 and 102113 are Esri's codes for EPSG:3857.</summary>
    private static int Canonical(int wkid) => wkid switch
    {
        102100 or 102113 => 3857,
        _ => wkid,
    };

    /// <summary>
    /// Reads the <c>geometries</c> field, enforcing the vertex cap.
    /// </summary>
    /// <remarks>
    /// <b>The cap is counted while parsing, not after.</b> Counting afterwards
    /// means a 200 MB body is fully materialised before being refused, which
    /// makes the cap an accounting exercise rather than a defence.
    /// </remarks>
    private static bool TryGeometries(
        IFormCollection form,
        int srid,
        out List<Geometry> geometries,
        out GeometryKind kind,
        out string? error,
        string field = "geometries")
    {
        geometries = [];
        kind = GeometryKind.Point;
        error = null;

        // <b>The field name is a parameter because 'relation' has two lists.</b>
        // ArcGIS spells them geometries1 and geometries2, and every other
        // operation on this service spells its list 'geometries'.
        string? raw = Field(form, field);

        if (string.IsNullOrWhiteSpace(raw))
        {
            error = $"'{field}' is required: {{\"geometryType\":\"esriGeometryPolygon\","
                  + $"\"{field}\":[ ... ]}}.";
            return false;
        }

        JsonElement root;

        try
        {
            root = JsonDocument.Parse(raw).RootElement;
        }
        catch (JsonException e)
        {
            error = $"'{field}' is not valid JSON: {e.Message}";
            return false;
        }

        // Both shapes are sent: a bare array, and the documented wrapper object.
        JsonElement array = root.ValueKind == JsonValueKind.Array
            ? root
            : root.TryGetProperty(field, out JsonElement inner)
                || root.TryGetProperty("geometries", out inner) ? inner : default;

        if (array.ValueKind != JsonValueKind.Array)
        {
            error = $"'{field}' must be an array, or an object with a '{field}' array.";
            return false;
        }

        int vertices = 0;

        foreach (JsonElement element in array.EnumerateArray())
        {
            if (!ArcGisGeometryReader.TryRead(element, srid, out Geometry? geometry, out error))
            {
                return false;
            }

            vertices += geometry!.CoordinateCount;

            if (vertices > MaximumVertices)
            {
                error =
                    $"The request carries more than {MaximumVertices:N0} vertices. Every operation "
                    + "on this surface is a single pass over the coordinates, so this cap is a "
                    + "real bound on the work — unlike a vertex cap on overlay, which measurement "
                    + "showed bounds nothing (Q-97). Split the batch.";
                geometries = [];
                return false;
            }

            geometries.Add(geometry);
            kind = geometry.Kind;
        }

        return true;
    }

    /// <summary>
    /// A geometry sent as the JS SDK sends a second operand — <c>{"geometryType":…,"geometry":{…}}</c> — or bare.
    /// </summary>
    private static JsonElement Unwrapped(JsonElement element) =>
        element.ValueKind == JsonValueKind.Object
            && !element.TryGetProperty("rings", out _) && !element.TryGetProperty("paths", out _)
            && !element.TryGetProperty("points", out _) && !element.TryGetProperty("x", out _)
            && element.TryGetProperty("geometry", out JsonElement inner) && inner.ValueKind == JsonValueKind.Object
            ? inner
            : element;

    /// <summary>Whether a field holds a list of geometries — an array, or an object with a <c>geometries</c> array.</summary>
    private static bool IsList(IFormCollection form, string name)
    {
        string? raw = Field(form, name);

        if (raw is null)
        {
            return false;
        }

        try
        {
            using JsonDocument document = JsonDocument.Parse(raw);
            return document.RootElement.ValueKind == JsonValueKind.Array
                || (document.RootElement.ValueKind == JsonValueKind.Object && document.RootElement.TryGetProperty("geometries", out _));
        }
        catch (JsonException)
        {
            return false;
        }
    }

    /// <summary>
    /// The field a request names its reference in: <c>sr</c>, or <c>inSR</c> where the JS SDK's buffer parameters put it
    /// (E1, the ArcGIS reviewer's GeometryServer pass).
    /// </summary>
    private static string SridField(IFormCollection form) =>
        Field(form, "sr") is null && Field(form, "inSR") is not null ? "inSR" : "sr";

    /// <summary>JSON as ArcGIS writes it for <c>f=pjson</c>: indented (E10).</summary>
    private static readonly JsonSerializerOptions Indented = new(JsonSerializerDefaults.Web) { WriteIndented = true };

    /// <summary>Whether the request asks for <c>f=pjson</c>, in its query or its form.</summary>
    private static bool Pretty(HttpContext context) =>
        string.Equals(context.Request.Query["f"], "pjson", StringComparison.OrdinalIgnoreCase)
        || (context.Request.HasFormContentType && string.Equals(context.Request.Form["f"], "pjson", StringComparison.OrdinalIgnoreCase));

    private static string? Field(IFormCollection form, string name) =>
        form.TryGetValue(name, out Microsoft.Extensions.Primitives.StringValues value)
            && !string.IsNullOrWhiteSpace(value)
                ? value.ToString()
                : null;

    private static JsonElement ToJson(Geometry geometry, int srid)
    {
        using System.IO.MemoryStream buffer = new();

        using (Utf8JsonWriter writer = new(buffer))
        {
            ArcGisGeometryWriter.Write(writer, geometry, srid);
        }

        return JsonDocument.Parse(buffer.ToArray()).RootElement.Clone();
    }

    /// <summary>
    /// Writes the answer, as HTML when the caller is a browser.
    /// </summary>
    /// <remarks>
    /// <b>The same object either way.</b> The HTML is a rendering of the JSON
    /// document, not a second document — so what a person reads on the page and
    /// what a client parses cannot describe different results.
    /// </remarks>
    private static Task Respond(HttpContext context, string title, object document)
    {
        if (!RestDirectory.WantsHtml(context.Request.Query["f"], context.Request.Headers.Accept))
        {
            return Pretty(context) ? Results.Json(document, Indented).ExecuteAsync(context) : Results.Json(document).ExecuteAsync(context);
        }

        // A way back to the form. Without it the only route to a second attempt
        // is the browser's back button, and the answer page is a dead end.
        (string, string)[] links =
        [
            ("Change the parameters", context.Request.Path.Value!),
            ("This answer as JSON", context.Request.Path + context.Request.QueryString + "&f=json"),
        ];

        return Html(RestDirectory.Document(
            context.Request.Path, title, document, links, "Then"))
            .ExecuteAsync(context);
    }

    /// <summary>
    /// Refuses the request, and for a browser puts the reason above the form
    /// rather than in a document it cannot read.
    /// </summary>
    /// <remarks>
    /// <b>The values are kept.</b> A refusal that clears the box the caller
    /// spent five minutes pasting a polygon into is a refusal they will work
    /// around by not using the page.
    /// </remarks>
    /// <summary>Writes a refusal, at 400 unless the caller says otherwise.</summary>
    /// <remarks>
    /// <b>The status is a parameter because one refusal here is not a bad request.</b> A body
    /// past the server's ceiling is 413, and [D-148](../../docs/architecture-debt.md) is about a
    /// caller being able to tell *too large* from *wrong* — which a shared 400 cannot say.
    /// </remarks>
    private static Task Fail(
        HttpContext context, string message, int? status = null)
    {
        status ??= context.Items.ContainsKey(TooLargeKey)
            ? StatusCodes.Status413PayloadTooLarge
            : StatusCodes.Status400BadRequest;

        if (RestDirectory.WantsHtml(context.Request.Query["f"], context.Request.Headers.Accept)
            && OperationOf(context) is { } operation)
        {
            context.Response.StatusCode = status.Value;

            return Html(GeometryPage.Form(
                context.Request.Path, operation, context.Request.Query, message))
                .ExecuteAsync(context);
        }

        return Results.Json(
            new { error = new { code = status.Value, message, details = Array.Empty<string>() } },
            statusCode: status.Value)
            .ExecuteAsync(context);
    }
}
