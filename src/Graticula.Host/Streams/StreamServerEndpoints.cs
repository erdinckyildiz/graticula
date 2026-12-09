using System;
using System.Buffers;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Net.WebSockets;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Threading;
using System.Threading.Tasks;
using Graticula.Geometries;
using Graticula.Platform.Admin;
using Graticula.Platform.Catalog;
using Graticula.Platform.Identity;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;

namespace Graticula.Host.Streams;

/// <summary>
/// A stream service: made, described, fed over HTTP and subscribed to over a WebSocket — ADR-324.
/// </summary>
/// <remarks>
/// <para>
/// <b>At <c>/rest/services/hosted/{item id}/StreamServer</c></b>, as a scene layer package's SceneServer is: the stream is a
/// document of kind <c>streamservice</c>, so its owner, sharing, groups and recycle bin are a document's. Its subscribers
/// connect at <c>/ws/services/hosted/{id}/StreamServer/subscribe</c> — Esri's <c>/ws/services</c> shape, and outside
/// <c>/rest/services</c>, whose store gate would hold a permit for the life of a socket (ADR-324 §5.5).
/// </para>
/// <para>
/// <b>Every handler checks the item's own sharing</b>, as a 3D object layer's FeatureServer does; the routes under
/// <c>/rest/services</c> and <c>/ws/services</c> say so with <see cref="SharingGovernedExtensions.ByService"/>.
/// </para>
/// </remarks>
internal static partial class StreamServerEndpoints
{
    private const string Root = "/rest/services/hosted/{id}/StreamServer";
    private const string SocketRoot = "/ws/services/hosted/{id}/StreamServer";

    /// <summary>How often an open socket checks that its stream is still there and still shared with it.</summary>
    internal static TimeSpan RecheckEvery { get; set; } = TimeSpan.FromSeconds(30);

    /// <summary>How long one send may take before a subscriber that reads nothing is let go.</summary>
    internal static readonly TimeSpan SendTimeout = TimeSpan.FromSeconds(30);

    private static readonly string[] GetOrPost = ["GET", "POST"];

    // A WebSocket over HTTP/2 opens with an extended CONNECT (RFC 8441) rather than a GET, and a browser on the same origin
    // reuses the page's HTTP/2 connection for it: Studio's live-feed page was answered 405 until CONNECT was mapped.
    private static readonly string[] GetOrConnect = ["GET", "CONNECT"];

    /// <summary>Maps the routes.</summary>
    /// <param name="app">The application.</param>
    public static void Map(WebApplication app)
    {
        ArgumentNullException.ThrowIfNull(app);

        app.MapPost("/content/streams", CreateAsync);
        app.MapMethods(Root, GetOrPost, ServiceAsync).DisableAntiforgery().Governed(SharingGovernedExtensions.ByService);
        app.MapPost(Root + "/broadcast", BroadcastAsync).DisableAntiforgery().Governed(SharingGovernedExtensions.ByService);
        app.MapGet(Root + "/broadcast", (HttpContext context) => Error(405,
            "Observations are sent to a stream with a POST to this address: a JSON body of Esri JSON features or GeoJSON "
            + "(ADR-324 §5.4)."))
            .Governed(SharingGovernedExtensions.ByService);
        app.MapGet(Root + "/subscribe", (HttpContext context) => Error(400,
            "A stream is subscribed to over a WebSocket, at the address the service's streamUrls name, followed by "
            + "/subscribe."))
            .Governed(SharingGovernedExtensions.ByService);
        app.MapMethods(SocketRoot + "/subscribe", GetOrConnect, SubscribeAsync).Governed(SharingGovernedExtensions.ByService);
    }

    /// <summary>The address a stream answers at, on this request's host.</summary>
    /// <param name="request">The request.</param>
    /// <param name="id">The document's id.</param>
    /// <returns>The absolute <c>…/StreamServer</c> address.</returns>
    public static string AddressOf(HttpRequest request, string id) =>
        $"{request.Scheme}://{request.Host}{request.PathBase}/rest/services/hosted/{id}/StreamServer";

    /// <summary>The WebSocket address a stream's subscribers add <c>/subscribe</c> to.</summary>
    /// <param name="request">The request.</param>
    /// <param name="id">The document's id.</param>
    /// <returns>The <c>ws(s)://…/StreamServer</c> address.</returns>
    public static string SocketAddressOf(HttpRequest request, string id) =>
        $"{(request.IsHttps ? "wss" : "ws")}://{request.Host}{request.PathBase}/ws/services/hosted/{id}/StreamServer";

    private static IResult Error(int code, string message, IEnumerable<string>? details = null) =>
        Results.Json(new { error = new { code, message, details = (details ?? []).ToArray() } }, statusCode: code);

    // ------------------------------------------------------------------------------------------------- access

    private enum Access
    {
        Allowed,
        Missing,
        NeedsToken,
    }

    /// <summary>The stream and its definition, and whether this caller may read it.</summary>
    private static async Task<(Document? Document, StreamDefinition? Definition, Access Access)> ReadableAsync(
        HttpContext context, string id, CancellationToken cancellation)
    {
        IDocumentStore documents = context.RequestServices.GetRequiredService<IDocumentStore>();
        string lower = (id ?? string.Empty).ToLowerInvariant();
        Document? document = WebMaps.IsId(lower) ? await documents.FindAsync(lower, cancellation).ConfigureAwait(false) : null;
        RequestPrincipal current = context.Features.Get<RequestPrincipal>()!;

        if (document is null || !Documents.IsStreamService(document.Kind))
        {
            return (null, null, current.Principal.IsAnonymous ? Access.NeedsToken : Access.Missing);
        }

        if (!LayerAccess.Evaluate(document.Sharing, document.Owner, current.Principal, current.Authorization, document.SharedWith).IsAllowed())
        {
            // The same answer for a stream that is private and one that does not exist.
            return (null, null, current.Principal.IsAnonymous ? Access.NeedsToken : Access.Missing);
        }

        byte[]? content = await documents.ContentAsync(document.Id, cancellation).ConfigureAwait(false);
        StreamDefinition? definition = content is null ? null : StreamDefinition.FromUtf8(content);
        return definition is null ? (null, null, Access.Missing) : (document, definition, Access.Allowed);
    }

    private static IResult Refusal(HttpContext context, Access access) =>
        access == Access.NeedsToken && TokenRequired.Applies(context)
            ? TokenRequired.Result(context)
            : Error(404, "Service not found.");

    /// <summary>
    /// Whether a caller may POST observations — ADR-324 §5.4 (INFERRED): whoever may manage the item, whoever may edit it
    /// through a shared-update group, or a signed-in caller who reads it and holds <c>features:edit</c>. Never anonymous.
    /// </summary>
    internal static bool MayIngest(Document document, RequestPrincipal current) =>
        !current.Principal.IsAnonymous
        && (LayerAccess.MayManage(document.Owner, current.Principal, current.Authorization)
            || LayerAccess.MayEdit(document.Owner, document.Sharing, document.SharedWith, current.Principal, current.Authorization) != LayerAccess.EditRight.None
            || (current.Authorization.Allows(Privilege.FeaturesEdit)
                && LayerAccess.Evaluate(document.Sharing, document.Owner, current.Principal, current.Authorization, document.SharedWith).IsAllowed()));

    /// <summary>The token this request was made with, as an ArcGIS client sends one, or null.</summary>
    private static string? TokenOf(HttpRequest request)
    {
        string? bearer = request.Headers.Authorization.ToString();
        if (bearer.StartsWith("Bearer ", StringComparison.OrdinalIgnoreCase))
        {
            return bearer[7..].Trim();
        }

        string esri = request.Headers["X-Esri-Authorization"].ToString();
        if (esri.StartsWith("Bearer ", StringComparison.OrdinalIgnoreCase))
        {
            return esri[7..].Trim();
        }

        string query = request.Query["token"].ToString();
        return query.Length > 0 ? query : null;
    }

    // ---------------------------------------------------------------------------------------------- making one

    /// <summary>What making a stream asks for (ADR-324 §5.2).</summary>
    internal sealed record CreateStreamRequest(
        string? Title,
        string? Snippet,
        string? GeometryType,
        int? Wkid,
        IReadOnlyList<StreamField>? Fields,
        string? TrackIdField,
        string? StartTimeField,
        StreamLatest? Latest);

    private static async Task<IResult> CreateAsync(
        HttpContext context, CreateStreamRequest request, IDocumentStore documents, IAuditLog audit, CancellationToken cancellation)
    {
        if (!await Authorize.RequireAsync(context, Privilege.ContentCreate).ConfigureAwait(false))
        {
            return Results.Empty;
        }

        if (request is null || string.IsNullOrWhiteSpace(request.Title))
        {
            return Error(400, "A stream needs a title.");
        }

        StreamDefinition definition = new(
            (request.Fields ?? []).Select(f => f with
            {
                Name = f.Name?.Trim() ?? string.Empty,
                Alias = string.IsNullOrWhiteSpace(f.Alias) ? f.Name?.Trim() ?? string.Empty : f.Alias.Trim(),
            }).ToList(),
            request.GeometryType ?? "esriGeometryPoint",
            request.Wkid ?? 4326,
            request.TrackIdField?.Trim() ?? string.Empty,
            string.IsNullOrWhiteSpace(request.StartTimeField) ? null : request.StartTimeField.Trim(),
            request.Latest);

        if (StreamDefinition.Validate(definition) is { } refused)
        {
            return Error(400, refused);
        }

        if (definition.Latest is { } latest
            && await StreamLatestWriter.RefusalAsync(context, definition, latest, cancellation).ConfigureAwait(false) is { } latestRefused)
        {
            return Error(400, latestRefused);
        }

        // The reference must be one the projector knows, or no subscriber asking for another could be served.
        IProjector projector = context.RequestServices.GetRequiredService<IProjector>();
        if (!await projector.KnowsAsync(definition.Wkid, cancellation).ConfigureAwait(false))
        {
            return Error(400, $"{definition.Wkid} is not a spatial reference this server knows.");
        }

        RequestPrincipal current = context.Features.Get<RequestPrincipal>()!;
        string title = request.Title.Trim();
        Document stream = await documents.CreateAsync(
            title, string.IsNullOrWhiteSpace(request.Snippet) ? "A stream of observations, fed over HTTP." : request.Snippet.Trim(),
            current.Principal.Id, SharingScope.Private, FileName(title) + ".json", Documents.StreamServiceKind, definition.ToUtf8(),
            cancellation).ConfigureAwait(false);

        await AdminEndpoints.AuditAsync(context, audit, "document.create", stream.Id,
            AdminEndpoints.Detail(new { title, kind = "streamservice" }), succeeded: true, cancellation).ConfigureAwait(false);

        return Results.Json(new
        {
            id = stream.Id,
            title,
            url = AddressOf(context.Request, stream.Id),
            ingestUrl = AddressOf(context.Request, stream.Id) + "/broadcast",
            streamUrl = SocketAddressOf(context.Request, stream.Id),
        }, statusCode: StatusCodes.Status201Created);
    }

    private static string FileName(string title)
    {
        string name = new([.. title.Select(c => char.IsLetterOrDigit(c) || c is '-' or '_' ? c : '_')]);
        return name.Length == 0 ? "stream" : name[..Math.Min(name.Length, 80)];
    }

    // ----------------------------------------------------------------------------------------- the document

    private static async Task<IResult> ServiceAsync(HttpContext context, string id, CancellationToken cancellation)
    {
        (Document? document, StreamDefinition? definition, Access access) = await ReadableAsync(context, id, cancellation).ConfigureAwait(false);
        if (access != Access.Allowed)
        {
            return Refusal(context, access);
        }

        return Results.Text(Describe(context, document!, definition!).ToJsonString(Relaxed), "application/json; charset=utf-8");
    }

    /// <summary>The service document, in the keys Esri's <c>Stream Service</c> reference lists (ADR-324 §5.3).</summary>
    internal static JsonObject Describe(HttpContext context, Document document, StreamDefinition definition)
    {
        JsonObject stream = new()
        {
            ["transport"] = "ws",
            ["urls"] = new JsonArray(SocketAddressOf(context.Request, document.Id)),
        };

        if (TokenOf(context.Request) is { } token)
        {
            // INFERRED (ADR-324 §5.3): the caller's own token, which it already holds, rather than a five-minute one.
            stream["token"] = token;
        }

        JsonObject service = new()
        {
            ["currentVersion"] = Graticula.Api.ArcGis.FeatureServerMetadataWriter.CurrentVersion,
            ["serviceItemId"] = document.Id,
            ["name"] = document.Title,
            ["description"] = document.Description ?? document.Snippet ?? string.Empty,
            ["objectIdField"] = StreamDefinition.ObjectIdField,
            ["displayField"] = definition.Field(definition.TrackIdField)!.Name,
            ["timeInfo"] = new JsonObject
            {
                ["trackIdField"] = definition.Field(definition.TrackIdField)!.Name,
                ["startTimeField"] = definition.StartTimeField is { } start ? definition.Field(start)!.Name : null,
                ["endTimeField"] = null,
            },
            ["geometryType"] = definition.GeometryType,
            ["geometryField"] = "Shape",
            ["spatialReference"] = new JsonObject { ["wkid"] = definition.Wkid, ["latestWkid"] = definition.Wkid },
            ["drawingInfo"] = definition.DrawingInfoJson(),
            ["fields"] = definition.FieldsJson(),
            ["streamUrls"] = new JsonArray(stream),
            ["capabilities"] = "broadcast,subscribe",
        };

        if (definition.Latest is { } latest)
        {
            service["keepLatestArchive"] = new JsonObject
            {
                ["featuresUrl"] = StreamLatestWriter.AddressOf(context.Request, latest),
                ["updateInterval"] = 0,
                ["maximumFeatureAge"] = 0,
                ["datastore"] = null,
            };
        }

        return service;
    }

    // ------------------------------------------------------------------------------------------------- ingest

    private static async Task<IResult> BroadcastAsync(
        HttpContext context, string id, StreamHub hub, IProjector projector, CancellationToken cancellation)
    {
        (Document? document, StreamDefinition? definition, Access access) = await ReadableAsync(context, id, cancellation).ConfigureAwait(false);
        if (access != Access.Allowed)
        {
            return Refusal(context, access);
        }

        RequestPrincipal current = context.Features.Get<RequestPrincipal>()!;
        if (!MayIngest(document!, current))
        {
            return current.Principal.IsAnonymous && TokenRequired.Applies(context)
                ? TokenRequired.Result(context)
                : Error(403, $"Sending observations to '{document!.Title}' needs features:edit and the stream shared with you, "
                    + "or the stream's ownership.");
        }

        if (!hub.Admit(document!.Id, out TimeSpan wait))
        {
            context.Response.Headers.RetryAfter = Math.Max(1, (int)Math.Ceiling(wait.TotalSeconds)).ToString(CultureInfo.InvariantCulture);
            return Error(429, $"This stream takes at most 50 POSTs a second, a burst of 100; try again in "
                + $"{Math.Max(1, (int)Math.Ceiling(wait.TotalSeconds))} s.");
        }

        // D-517: the site's other nodes pay this POST's token — told with its first batch, or alone if it goes no further.
        bool told = false;
        try
        {
            if (context.Request.ContentLength is > StreamObservations.MaximumBodyBytes)
            {
                return Error(413, $"A POST to a stream is at most {StreamObservations.MaximumBodyBytes} bytes.");
            }

            byte[]? body = await BodyAsync(context, cancellation).ConfigureAwait(false);
            if (body is null)
            {
                return Error(413, $"A POST to a stream is at most {StreamObservations.MaximumBodyBytes} bytes.");
            }

            JsonDocument parsed;
            try
            {
                parsed = JsonDocument.Parse(body);
            }
            catch (JsonException bad)
            {
                return Error(400, "The body is not JSON: " + bad.Message);
            }

            List<StreamFeature> accepted;
            using (parsed)
            {
                IReadOnlyList<string> errors = StreamObservations.Read(parsed.RootElement, definition!, out IReadOnlyList<StreamIncoming> incoming);
                if (errors.Count > 0)
                {
                    return Error(400, $"{errors.Count} of the observations cannot be accepted, so none was sent.", errors.Take(50));
                }

                accepted = await NumberAsync(hub, projector, definition!, incoming, cancellation).ConfigureAwait(false);
            }

            List<string> tooLarge = [];
            for (int i = 0; i < accepted.Count; i++)
            {
                if (StreamObservations.ToEsriJson(accepted[i], definition!.Wkid).Length > StreamObservations.MaximumFeatureBytes)
                {
                    tooLarge.Add($"Feature {i}: larger than {StreamObservations.MaximumFeatureBytes} bytes as sent; simplify its geometry.");
                }
            }

            if (tooLarge.Count > 0)
            {
                return Error(400, $"{tooLarge.Count} of the observations cannot be accepted, so none was sent.", tooLarge.Take(50));
            }

            told = true;
            await hub.PublishAsync(document!.Id, definition!, accepted, cancellation, admitted: true).ConfigureAwait(false);

            if (definition!.Latest is not null)
            {
                await context.RequestServices.GetRequiredService<StreamLatestWriter>()
                    .WriteAsync(context, document, definition, accepted, cancellation).ConfigureAwait(false);
            }

            return Results.Json(new { received = accepted.Count });
        }
        finally
        {
            if (!told)
            {
                hub.Admitted(document!.Id);
            }
        }
    }

    /// <summary>The body, read up to the limit; null when it is longer. A form's <c>features</c> field is the body too.</summary>
    private static async Task<byte[]?> BodyAsync(HttpContext context, CancellationToken cancellation)
    {
        if (context.Request.HasFormContentType)
        {
            IFormCollection form = await context.Request.ReadFormAsync(cancellation).ConfigureAwait(false);
            string text = form["features"].ToString();
            byte[] bytes = Encoding.UTF8.GetBytes(text);
            return bytes.Length > StreamObservations.MaximumBodyBytes ? null : bytes;
        }

        using MemoryStream buffer = new();
        byte[] chunk = ArrayPool<byte>.Shared.Rent(16384);
        try
        {
            int read;
            while ((read = await context.Request.Body.ReadAsync(chunk, cancellation).ConfigureAwait(false)) > 0)
            {
                if (buffer.Length + read > StreamObservations.MaximumBodyBytes)
                {
                    return null;
                }

                buffer.Write(chunk, 0, read);
            }
        }
        finally
        {
            ArrayPool<byte>.Shared.Return(chunk);
        }

        return buffer.ToArray();
    }

    /// <summary>Projects each observation into the stream's reference and gives it an object id.</summary>
    internal static async Task<List<StreamFeature>> NumberAsync(
        StreamHub hub, IProjector projector, StreamDefinition definition, IReadOnlyList<StreamIncoming> incoming,
        CancellationToken cancellation)
    {
        Geometry[] geometries = incoming.Select(f => f.Geometry).ToArray();
        foreach (IGrouping<int, int> group in Enumerable.Range(0, incoming.Count).GroupBy(i => incoming[i].Srid))
        {
            if (group.Key == definition.Wkid)
            {
                continue;
            }

            int[] at = [.. group];
            (IReadOnlyList<Geometry> projected, _) = await projector
                .ProjectAsync(at.Select(i => geometries[i]).ToList(), group.Key, definition.Wkid, cancellation).ConfigureAwait(false);
            for (int k = 0; k < at.Length; k++)
            {
                geometries[at[k]] = projected[k];
            }
        }

        return [.. incoming.Select((f, i) => new StreamFeature(hub.NextObjectId(), geometries[i], f.Attributes))];
    }

    // ---------------------------------------------------------------------------------------------- subscribe

    private static async Task SubscribeAsync(HttpContext context, string id, StreamHub hub, IProjector projector, ILoggerFactory logs)
    {
        if (!context.WebSockets.IsWebSocketRequest)
        {
            await Error(400, "This address takes a WebSocket connection (ADR-324 §5.5).").ExecuteAsync(context).ConfigureAwait(false);
            return;
        }

        CancellationToken aborted = context.RequestAborted;
        (Document? document, StreamDefinition? definition, Access access) = await ReadableAsync(context, id, aborted).ConfigureAwait(false);
        using WebSocket socket = await context.WebSockets.AcceptWebSocketAsync().ConfigureAwait(false);

        // Esri's close codes, after the upgrade (ADR-324 §5.5): 4401 with no token, 4404 for a stream that is not there or
        // not shared with this caller — one answer for both, as every face here gives.
        if (access != Access.Allowed)
        {
            await RefuseAsync(socket, access == Access.NeedsToken ? 4401 : 4404,
                access == Access.NeedsToken ? "This stream needs a token." : "No such stream service.").ConfigureAwait(false);
            return;
        }

        List<string> errors = [];
        int outWkid = definition!.Wkid;
        string outSr = context.Request.Query["outSR"].ToString();
        if (outSr.Length > 0 && !TryWkid(outSr, out outWkid))
        {
            errors.Add($"outSR '{outSr}' is not a spatial reference.");
        }

        string geometryType = context.Request.Query["geometryType"].ToString();
        if (geometryType.Length > 0 && !string.Equals(geometryType, "esriGeometryEnvelope", StringComparison.OrdinalIgnoreCase))
        {
            errors.Add($"geometryType '{geometryType}' is not supported: a stream's geometry filter is an envelope.");
        }

        string spatialRel = context.Request.Query["spatialRel"].ToString();
        if (spatialRel.Length > 0 && !string.Equals(spatialRel, "esriSpatialRelIntersects", StringComparison.OrdinalIgnoreCase))
        {
            errors.Add($"spatialRel '{spatialRel}' is not supported: a stream's geometry filter is esriSpatialRelIntersects.");
        }

        StreamFilter? filter = null;
        if (errors.Count == 0)
        {
            string where = context.Request.Query["where"].ToString();
            string geometry = context.Request.Query["geometry"].ToString();
            string outFields = context.Request.Query["outFields"].ToString();
            (JsonNode? box, Envelope? envelope) = geometry.Length == 0
                ? (null, null)
                : await EnvelopeAsync(projector, geometry, null, outWkid, definition, errors, aborted).ConfigureAwait(false);
            filter = errors.Count == 0
                ? StreamFilter.All.With(definition, where.Length == 0 ? null : where, box, outFields.Length == 0 ? null : outFields, envelope, errors)
                : null;
        }

        if (filter is null || errors.Count > 0)
        {
            await RefuseAsync(socket, 4400, errors.FirstOrDefault() ?? "A parameter is not valid.").ConfigureAwait(false);
            return;
        }

        if (outWkid != definition.Wkid && !await projector.KnowsAsync(outWkid, aborted).ConfigureAwait(false))
        {
            await RefuseAsync(socket, 4400, $"outSR {outWkid} is not a spatial reference this server knows.").ConfigureAwait(false);
            return;
        }

        StreamSubscriber subscriber = new(document!.Id, outWkid, filter);
        hub.Add(subscriber, definition);
        using CancellationTokenSource ending = CancellationTokenSource.CreateLinkedTokenSource(aborted);
        SemaphoreSlim sending = new(1, 1);
        ILogger log = logs.CreateLogger("Graticula.Host.Streams.Subscriber");
        int closeCode = 0;
        string closeReason = string.Empty;

        void End(int code, string reason)
        {
            if (Interlocked.CompareExchange(ref closeCode, code, 0) == 0)
            {
                closeReason = reason;
            }

            ending.Cancel();
        }

        // A close the server starts while the client may still be reading: the frame goes out under the send lock and the
        // client's answering close ends the receive loop. Cancelling the pending receive instead aborts a server socket, and
        // the close frame — 1001, 4404, 1008 — never reaches the client, which sees 1006 (found 2026-12-08).
        async Task CloseFromServerAsync(int code, string reason)
        {
            if (Interlocked.CompareExchange(ref closeCode, code, 0) != 0)
            {
                return;
            }

            closeReason = reason;
            await sending.WaitAsync(CancellationToken.None).ConfigureAwait(false);
            try
            {
                await CloseAsync(socket, code, reason).ConfigureAwait(false);
            }
            finally
            {
                sending.Release();
            }

            try
            {
                ending.CancelAfter(TimeSpan.FromSeconds(5));
            }
            catch (ObjectDisposedException)
            {
            }
        }

        Task sender = Task.Run(async () =>
        {
            try
            {
                await foreach (byte[] message in subscriber.Reader.ReadAllAsync(ending.Token).ConfigureAwait(false))
                {
                    if (!await SendAsync(socket, sending, message, ending.Token).ConfigureAwait(false))
                    {
                        await CloseFromServerAsync(1008, "The subscriber read nothing for 30 seconds.").ConfigureAwait(false);
                        return;
                    }
                }
            }
            catch (Exception failure) when (failure is OperationCanceledException or WebSocketException)
            {
                End(1000, string.Empty);
            }
        });

        Task watcher = Task.Run(async () =>
        {
            try
            {
                while (!ending.IsCancellationRequested)
                {
                    await Task.Delay(RecheckEvery, ending.Token).ConfigureAwait(false);
                    Document? still = await context.RequestServices.GetRequiredService<IDocumentStore>()
                        .FindAsync(document.Id, ending.Token).ConfigureAwait(false);
                    RequestPrincipal current = context.Features.Get<RequestPrincipal>()!;
                    if (still is null)
                    {
                        // Esri's 1001. A restart or a proxy reload sends 1001 too; a client tells the two apart by reading the
                        // service's root, which answers 404 for a deleted stream (ADR-324 §5.5).
                        await CloseFromServerAsync(1001, "The stream service was deleted.").ConfigureAwait(false);
                        return;
                    }

                    if (!LayerAccess.Evaluate(still.Sharing, still.Owner, current.Principal, current.Authorization, still.SharedWith).IsAllowed())
                    {
                        await CloseFromServerAsync(4404, "No such stream service.").ConfigureAwait(false);
                        return;
                    }
                }
            }
            catch (OperationCanceledException)
            {
            }
#pragma warning disable CA1031
            catch (Exception failure)
#pragma warning restore CA1031
            {
                // A store that does not answer does not end the stream; the next look may.
                SubscriberRecheckFailed(log, failure.Message);
            }
        });

        try
        {
            await ReceiveAsync(socket, sending, subscriber, definition, projector, log, ending.Token).ConfigureAwait(false);
            End(1000, string.Empty);
        }
        catch (Exception failure) when (failure is OperationCanceledException or WebSocketException)
        {
            End(1000, string.Empty);
        }
        finally
        {
            hub.Remove(subscriber);
            await Task.WhenAll(sender, watcher).ConfigureAwait(false);
            if (socket.State is WebSocketState.Open or WebSocketState.CloseReceived)
            {
                await CloseAsync(socket, closeCode == 0 ? 1000 : closeCode, closeReason).ConfigureAwait(false);
            }

            sending.Dispose();
        }
    }

    private static async Task<bool> SendAsync(WebSocket socket, SemaphoreSlim sending, byte[] message, CancellationToken cancellation)
    {
        using CancellationTokenSource limit = CancellationTokenSource.CreateLinkedTokenSource(cancellation);
        limit.CancelAfter(SendTimeout);
        await sending.WaitAsync(cancellation).ConfigureAwait(false);
        try
        {
            await socket.SendAsync(message, WebSocketMessageType.Text, endOfMessage: true, limit.Token).ConfigureAwait(false);
            return true;
        }
        catch (OperationCanceledException) when (!cancellation.IsCancellationRequested)
        {
            return false;
        }
        finally
        {
            sending.Release();
        }
    }

    /// <summary>Reads the subscriber's messages: <c>{"filter":…}</c> changes its filter and is answered (ADR-324 §5.5).</summary>
    private static async Task ReceiveAsync(
        WebSocket socket, SemaphoreSlim sending, StreamSubscriber subscriber, StreamDefinition definition, IProjector projector,
        ILogger log, CancellationToken cancellation)
    {
        byte[] buffer = new byte[16384];
        using MemoryStream message = new();
        while (socket.State == WebSocketState.Open && !cancellation.IsCancellationRequested)
        {
            WebSocketReceiveResult received = await socket.ReceiveAsync(buffer, cancellation).ConfigureAwait(false);
            if (received.MessageType == WebSocketMessageType.Close)
            {
                return;
            }

            if (message.Length + received.Count > 65536)
            {
                await CloseAsync(socket, 1009, "A message to a stream is at most 64 KB.").ConfigureAwait(false);
                return;
            }

            message.Write(buffer, 0, received.Count);
            if (!received.EndOfMessage)
            {
                continue;
            }

            byte[] text = message.ToArray();
            message.SetLength(0);
            JsonObject answer = await FilterMessageAsync(text, subscriber, definition, projector, cancellation).ConfigureAwait(false);
            string answered = answer.ToJsonString(Relaxed);
            if (log.IsEnabled(LogLevel.Debug))
            {
                string sent = Encoding.UTF8.GetString(text, 0, Math.Min(text.Length, 500));
                FilterAnswered(log, subscriber.StreamId, sent, answered);
            }
            await SendAsync(socket, sending, Encoding.UTF8.GetBytes(answered), cancellation).ConfigureAwait(false);
        }
    }

    /// <summary>Applies one message from a subscriber and gives the answer the reference shows.</summary>
    internal static async Task<JsonObject> FilterMessageAsync(
        byte[] text, StreamSubscriber subscriber, StreamDefinition definition, IProjector projector, CancellationToken cancellation)
    {
        List<string> errors = [];
        JsonNode? root;
        try
        {
            root = JsonNode.Parse(text);
        }
        catch (JsonException)
        {
            root = null;
        }

        if (root is not JsonObject asked || !asked.ContainsKey("filter"))
        {
            errors.Add("A message to a stream is {\"filter\": {…}} or {\"filter\": null}.");
        }
        else if (asked["filter"] is null)
        {
            subscriber.Filter = StreamFilter.All;
        }
        else if (asked["filter"] is JsonObject parts)
        {
            string? where = parts.ContainsKey("where") ? parts["where"]?.GetValue<string>() : StreamFilter.Keep;
            string? outFields = parts.ContainsKey("outFields") ? OutFieldsText(parts["outFields"]) : StreamFilter.Keep;
            JsonNode? geometry = StreamFilter.KeepNode;
            Envelope? envelope = null;
            if (parts.ContainsKey("geometry"))
            {
                geometry = null;
                if (parts["geometry"] is { } given)
                {
                    // The Maps SDK sends the envelope as a JSON string, Esri's reference shows an object: both are read
                    // (measured on 4.34, ADR-324 §4).
                    (string? asText, JsonNode? asNode) = given is JsonValue value && value.TryGetValue(out string? quoted)
                        ? (quoted, (JsonNode?)null)
                        : (null, given);
                    (geometry, envelope) = await EnvelopeAsync(projector, asText, asNode, subscriber.OutWkid, definition, errors, cancellation).ConfigureAwait(false);
                }
            }

            if (errors.Count == 0 && subscriber.Filter.With(definition, where, geometry, outFields, envelope, errors) is { } changed)
            {
                subscriber.Filter = changed;
            }
        }
        else
        {
            errors.Add("'filter' is an object or null.");
        }

        return new JsonObject
        {
            ["filter"] = subscriber.Filter.ToJson(),
            ["error"] = errors.Count == 0 ? null : new JsonArray([.. errors.Select(e => (JsonNode)JsonValue.Create(e)!)]),
        };
    }

    private static string? OutFieldsText(JsonNode? node) => node switch
    {
        null => null,
        JsonArray list => string.Join(",", list.Select(n => n?.GetValue<string>())),
        _ => node.GetValue<string>(),
    };

    /// <summary>An envelope filter in the stream's reference; one that names no reference is in the subscriber's.</summary>
    private static async Task<(JsonNode? Json, Envelope? Envelope)> EnvelopeAsync(
        IProjector projector, string? text, JsonNode? node, int outWkid, StreamDefinition definition, List<string> errors,
        CancellationToken cancellation)
    {
        if (!StreamFilter.TryReadEnvelope(text, node, out Envelope envelope, out int? wkid, out JsonNode? json, out string? error))
        {
            errors.Add(error!);
            return (null, null);
        }

        int from = wkid ?? outWkid;
        if (from == definition.Wkid)
        {
            return (json, envelope);
        }

        try
        {
            Polygon box = new(new LinearRing(XySequence.Wrap(
                [envelope.MinX, envelope.MinY, envelope.MaxX, envelope.MinY, envelope.MaxX, envelope.MaxY, envelope.MinX, envelope.MaxY, envelope.MinX, envelope.MinY])));
            (IReadOnlyList<Geometry> projected, _) = await projector.ProjectAsync([box], from, definition.Wkid, cancellation).ConfigureAwait(false);
            return (json, projected[0].Envelope);
        }
#pragma warning disable CA1031
        catch (Exception unknown) when (unknown is not OperationCanceledException)
#pragma warning restore CA1031
        {
            errors.Add($"The geometry filter's reference {from} cannot be projected to the stream's ({unknown.Message}).");
            return (null, null);
        }
    }

    private static bool TryWkid(string text, out int wkid)
    {
        if (int.TryParse(text, NumberStyles.Integer, CultureInfo.InvariantCulture, out wkid))
        {
            wkid = wkid == 102100 ? 3857 : wkid;
            return wkid > 0;
        }

        try
        {
            JsonNode? node = JsonNode.Parse(text);
            JsonNode? code = node?["latestWkid"] ?? node?["wkid"];
            if (code is JsonValue value && value.TryGetValue(out wkid))
            {
                wkid = wkid == 102100 ? 3857 : wkid;
                return wkid > 0;
            }
        }
        catch (JsonException)
        {
        }

        wkid = 0;
        return false;
    }

    /// <summary>
    /// A refusal before anything else is read: the close frame, then the client's answer to it. Returning straight after
    /// sending the frame let HTTP/2 reset the stream first, and a browser reported 1006 instead of the code.
    /// </summary>
    private static async Task RefuseAsync(WebSocket socket, int code, string reason)
    {
        try
        {
            using CancellationTokenSource limit = new(TimeSpan.FromSeconds(5));
            await socket.CloseAsync((WebSocketCloseStatus)code, Clip(reason), limit.Token).ConfigureAwait(false);
        }
        catch (Exception failure) when (failure is WebSocketException or OperationCanceledException or ObjectDisposedException)
        {
        }
    }

    private static string Clip(string reason)
    {
        // A close frame's reason is at most 123 bytes.
        string said = reason;
        while (Encoding.UTF8.GetByteCount(said) > 123)
        {
            said = said[..^1];
        }

        return said;
    }

    private static async Task CloseAsync(WebSocket socket, int code, string reason)
    {
        // A close frame's reason is at most 123 bytes.
        string said = reason;
        while (Encoding.UTF8.GetByteCount(said) > 123)
        {
            said = said[..^1];
        }

        try
        {
            using CancellationTokenSource limit = new(TimeSpan.FromSeconds(5));
            await socket.CloseOutputAsync((WebSocketCloseStatus)code, said, limit.Token).ConfigureAwait(false);
        }
        catch (Exception failure) when (failure is WebSocketException or OperationCanceledException or ObjectDisposedException)
        {
        }
    }

    /// <summary>JSON as ArcGIS writes it: '&gt;' as itself, not escaped for HTML.</summary>
    internal static readonly JsonSerializerOptions Relaxed = new() { Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping };

    [LoggerMessage(EventId = 2933, Level = LogLevel.Debug, Message = "A subscriber to stream {Stream} sent {Sent}; answered {Answer} (ADR-324).")]
    private static partial void FilterAnswered(ILogger logger, string stream, string sent, string answer);

    [LoggerMessage(EventId = 2931, Level = LogLevel.Information,
        Message = "A stream subscriber could not check that its stream is still there ({Reason}); it looks again in 30 seconds (ADR-324).")]
    private static partial void SubscriberRecheckFailed(ILogger logger, string reason);
}
