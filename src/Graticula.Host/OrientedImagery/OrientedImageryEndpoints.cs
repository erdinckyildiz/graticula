using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Net.Http.Headers;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Threading;
using System.Threading.Tasks;
using Graticula.Api.ArcGis;
using Graticula.Cartography;
using Graticula.Catalog;
using Graticula.Coverages;
using Graticula.Features;
using Graticula.Geometries;
using Graticula.Platform.Admin;
using Graticula.Platform.Catalog;
using Graticula.Platform.Identity;
using Graticula.Platform.Postgres;
using Graticula.Providers.DuckDb;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;
using Microsoft.Extensions.Primitives;

namespace Graticula.Host.OrientedImagery;

/// <summary>
/// Oriented imagery — ADR-374: a layer whose points are cameras says what its images are, and brings an image, a video or a
/// depth picture to whoever may read the feature it belongs to.
/// </summary>
internal static class OrientedImageryEndpoints
{
    /// <summary>The longest side a TIFF photograph is given at, and that of a depth picture.</summary>
    private const int MostPixels = 6000;
    private const int MostDepthPixels = 1024;

    /// <summary>The largest TIFF that is brought here to be read.</summary>
    private const long MostTiffBytes = 1L << 30;

    /// <summary>The sides a small picture may be asked at, and the largest file one is made of.</summary>
    private const int LeastSmall = 32;
    private const int MostSmall = 1024;
    private const long MostShrunkBytes = 64L << 20;

    private static readonly SemaphoreSlim Converting = new(2, 2);

    /// <summary>Maps the images' routes under one service prefix.</summary>
    /// <param name="app">The application.</param>
    /// <param name="prefix">The prefix the feature face is mapped under.</param>
    /// <param name="queryLayer">Runs a layer's own query against a request built for it.</param>
    public static void Map(WebApplication app, string prefix, Func<HttpContext, string, int, CancellationToken, Task> queryLayer)
    {
        ArgumentNullException.ThrowIfNull(app);

        foreach (string what in (string[])["image", "video", "depth"])
        {
            app.MapGet(
                $"{prefix}/{{serviceName}}/FeatureServer/{{layerId:int}}/{{objectId:long}}/{what}",
                (HttpContext context, string serviceName, int layerId, long objectId, CatalogFallback catalog, IAdminCatalog admin,
                 ImageStores stores, CancellationToken cancellation) =>
                    ImageAsync(context, serviceName, layerId, objectId, null, LayerPath(context), what, catalog, admin, stores, queryLayer, cancellation))
                .Governed(SharingGovernedExtensions.ByService);
        }

        // The same pictures by the path a feature gives, for clients that put a prefix before it (§5.9).
        foreach (string what in (string[])["image", "video", "depth"])
        {
            app.MapGet(
                $"{prefix}/{{serviceName}}/FeatureServer/{{layerId:int}}/{what}s/{{ticket}}/{{**path}}",
                (HttpContext context, string serviceName, int layerId, string ticket, string path, CatalogFallback catalog, IAdminCatalog admin,
                 ImageStores stores, CancellationToken cancellation) =>
                    TicketedAsync(context, serviceName, layerId, ticket, path, what, catalog, admin, stores, queryLayer, cancellation))
                .Governed(SharingGovernedExtensions.ByService);
        }
    }

    /// <summary>Maps Studio's admin routes.</summary>
    /// <param name="app">The application.</param>
    public static void MapAdmin(WebApplication app)
    {
        ArgumentNullException.ThrowIfNull(app);

        app.MapGet("/admin/layers/{name}/oriented-imagery", GetAdminAsync);
        app.MapPut("/admin/layers/{name}/oriented-imagery", SetAdminAsync);
    }

    /// <summary>A layer document as an oriented imagery layer's, or the document unchanged.</summary>
    /// <param name="context">The request, for the response's serializer options.</param>
    /// <param name="document">The document.</param>
    /// <param name="layer">The layer.</param>
    /// <remarks>
    /// <b>Every property is said, with a default where the layer says nothing</b>, as ArcGIS's documents have them: ArcGIS Pro
    /// finds no picture at all for a layer that leaves some out (measured 2026-12-30). <c>assumed</c> names the ones that are
    /// defaults, so that this product's viewer goes on taking each camera's own.
    /// </remarks>
    /// <returns>The document to write.</returns>
    public static object ApplyToLayer(HttpContext context, object document, PublishedLayer layer)
    {
        ArgumentNullException.ThrowIfNull(context);
        ArgumentNullException.ThrowIfNull(layer);

        if (Held(layer) is not { } properties)
        {
            return document;
        }

        JsonObject? written = document as JsonObject;

        if (written is null)
        {
            JsonSerializerOptions options =
                context.RequestServices?.GetService<IOptions<Microsoft.AspNetCore.Http.Json.JsonOptions>>()?.Value.SerializerOptions
                ?? JsonSerializerOptions.Web;
            written = JsonSerializer.SerializeToNode(document, document.GetType(), options) as JsonObject;
        }

        if (written is null)
        {
            return document;
        }

        written["type"] = FeatureServerMetadataWriter.OrientedImageryLayerType;
        JsonArray assumed = [.. OrientedImageryProperties.Complete(properties).Select(n => (JsonNode)n)];

        if (layer.ImageStore is not null && context.RequestServices?.GetService<HostSettings>() is { } settings)
        {
            RequestPrincipal? reader = context.Features.Get<RequestPrincipal>();
            string folder = layer.Folder is { Length: > 0 } f ? f + "/" : string.Empty;
            string at = $"/rest/services/{folder}{layer.ServiceName}/FeatureServer/{layer.LayerIndex}";
            string ticket = ImageTickets.Make(
                settings.SecretKeyBase64, at, reader?.Principal is { Kind: not PrincipalKind.Anonymous } known ? known.Name : null, TimeProvider.System.GetUtcNow());

            foreach ((string property, string what) in (ReadOnlySpan<(string, string)>)
                     [("imagePathPrefix", "images"), ("videoPathPrefix", "videos"), ("depthImagePathPrefix", "depths")])
            {
                string own = (string?)properties[property] ?? string.Empty;

                if (!own.Contains("://", StringComparison.Ordinal))
                {
                    properties[property] =
                        $"{TileFaces.Origin(context)}{at}/{what}/{ticket}/{own}";
                    if (!assumed.Any(n => (string?)n == property))
                    {
                        assumed.Add(property);
                    }
                }
            }
        }

        written["orientedImageryInfo"] = new JsonObject
        {
            ["imagePathField"] = FieldNamed(written, "imagepath"),
            ["assumed"] = assumed,
            ["orientedImageryProperties"] = properties,

            // This server's own word: its images are asked for at {objectId}/image, whatever ImagePath says (ADR-374 §5).
            ["imagesFromService"] = true,
        };

        return written;
    }

    private static string? FieldNamed(JsonObject document, string name) =>
        (document["fields"] as JsonArray)?.Select(f => (string?)f?["name"])
            .FirstOrDefault(f => f?.Replace("_", string.Empty, StringComparison.Ordinal).Equals(name, StringComparison.OrdinalIgnoreCase) == true);

    private static JsonObject? Held(PublishedLayer layer) =>
        layer.OrientedImagery is { } json ? JsonNode.Parse(json) as JsonObject : null;

    private static async Task GetAdminAsync(
        HttpContext context, string name, PostgresLayerCatalog layers, ServiceContexts contexts, IAdminCatalog catalog,
        CancellationToken cancellation)
    {
        if (!await Authorize.RequireAsync(context, Privilege.ContentPublishFeatures).ConfigureAwait(false)
            || await AdminEndpoints.ManagedLayerAsync(context, layers, name, "read the oriented imagery of", cancellation)
                .ConfigureAwait(false) is not { } layer)
        {
            return;
        }

        (_, LayerDescription described) = await contexts.GetAsync(layer, cancellation).ConfigureAwait(false);

        await Results.Json(new
        {
            name = layer.Definition.Name,
            properties = Held(layer),
            imageStore = layer.ImageStore,
            suits = WhyNot(layer) is null,
            why = WhyNot(layer),
            fields = described.Fields.Select(f => new
            {
                name = f.Name,
                alias = f.Label,
                type = FeatureServerMetadataWriter.FieldTypeOf(layer.Definition, described, f),
            }).ToArray(),

            // Only for whoever may name one below; the names of the stores are the organization's own business.
            stores = MayNameStores(context) ? await StoresAsync(catalog, cancellation).ConfigureAwait(false) : null,
        }).ExecuteAsync(context).ConfigureAwait(false);
    }

    private static async Task SetAdminAsync(
        HttpContext context, string name, PostgresLayerCatalog layers, ServiceContexts contexts, IAdminCatalog catalog,
        IAuditLog audit, CancellationToken cancellation)
    {
        if (!await Authorize.RequireAsync(context, Privilege.ContentPublishFeatures).ConfigureAwait(false)
            || await AdminEndpoints.ManagedLayerAsync(context, layers, name, "change the oriented imagery of", cancellation)
                .ConfigureAwait(false) is not { } layer)
        {
            return;
        }

        JsonObject? body;

        try
        {
            body = await JsonNode.ParseAsync(context.Request.Body, cancellationToken: cancellation).ConfigureAwait(false) as JsonObject;
        }
        catch (JsonException e)
        {
            await RefuseAsync(context, 400, $"The body is not valid JSON: {e.Message}").ConfigureAwait(false);
            return;
        }

        if (body is null || !body.ContainsKey("properties"))
        {
            await RefuseAsync(context, 400, "Send {\"properties\": {…}}, or {\"properties\": null} to make the layer an ordinary one.").ConfigureAwait(false);
            return;
        }

        Guid? store = layer.ImageStore;

        if (body.ContainsKey("imageStore"))
        {
            Guid? wanted = body["imageStore"] is JsonValue sent && sent.TryGetValue(out string? id) && Guid.TryParse(id, out Guid parsed) ? parsed : null;

            // <b>Naming a store opens every file in it to the layer's readers</b>, one path at a time, so it is for whoever may
            // register one; a store already named may stay.
            if (wanted is not null && wanted != layer.ImageStore)
            {
                if (!await Authorize.RequireAsync(context, Privilege.ContentRegisterDataStore).ConfigureAwait(false))
                {
                    return;
                }

                if ((await StoresAsync(catalog, cancellation).ConfigureAwait(false)).All(s => s.Id != wanted))
                {
                    await RefuseAsync(context, 400, "There is no such data store that holds files.").ConfigureAwait(false);
                    return;
                }
            }

            store = wanted;
        }

        await StoreAsync(context, layer, body["properties"], store, contexts, catalog, audit, () => Results.Json(new
        {
            name = layer.Definition.Name,
            saved = true,
        }), cancellation).ConfigureAwait(false);
    }

    /// <summary>A layer's <c>updateDefinition</c> or <c>addToDefinition</c> that carries <c>orientedImageryInfo</c>.</summary>
    /// <param name="context">The request.</param>
    /// <param name="layer">The layer, which the caller may manage.</param>
    /// <param name="info">The <c>orientedImageryInfo</c>, or null to take it away.</param>
    /// <param name="contexts">The served shapes.</param>
    /// <param name="catalog">The catalogue.</param>
    /// <param name="audit">The audit log.</param>
    /// <param name="cancellation">Cancellation.</param>
    /// <returns>Whether it was kept; when not, the refusal has been answered.</returns>
    public static Task<bool> UpdateDefinitionAsync(
        HttpContext context, PublishedLayer layer, JsonNode? info, ServiceContexts contexts, IAdminCatalog catalog, IAuditLog audit,
        CancellationToken cancellation) =>
        StoreAsync(context, layer, OrientedImageryProperties.Said(info), layer.ImageStore, contexts, catalog, audit,
            () => Results.Json(new { success = true }), cancellation);

    /// <summary>The same for a layer just added, answering only when it is refused: the adding has an answer of its own.</summary>
    /// <param name="context">The request.</param>
    /// <param name="layer">The layer.</param>
    /// <param name="properties">Its <c>orientedImageryProperties</c>.</param>
    /// <param name="cancellation">Cancellation.</param>
    /// <returns>Whether it was kept; when not, the refusal has been answered.</returns>
    public static Task<bool> KeepAsync(HttpContext context, PublishedLayer layer, JsonNode properties, CancellationToken cancellation) =>
        StoreAsync(context, layer, properties, null,
            context.RequestServices.GetRequiredService<ServiceContexts>(), context.RequestServices.GetRequiredService<IAdminCatalog>(),
            context.RequestServices.GetRequiredService<IAuditLog>(), null, cancellation);

    private static async Task<bool> StoreAsync(
        HttpContext context, PublishedLayer layer, JsonNode? sent, Guid? store, ServiceContexts contexts, IAdminCatalog catalog,
        IAuditLog audit, Func<IResult>? answer, CancellationToken cancellation)
    {
        JsonObject? properties = null;

        if (sent is not null)
        {
            if (WhyNot(layer) is { } unsuited)
            {
                await RefuseAsync(context, 409, unsuited).ConfigureAwait(false);
                return false;
            }

            (_, LayerDescription described) = await contexts.GetAsync(layer, cancellation).ConfigureAwait(false);
            properties = OrientedImageryProperties.Read(
                sent, field => described.Fields.Any(f => string.Equals(f.Name, field, StringComparison.OrdinalIgnoreCase)), out string? refusal);

            if (properties is null)
            {
                await RefuseAsync(context, 400, refusal!).ConfigureAwait(false);
                return false;
            }
        }

        if (!await catalog.SetOrientedImageryAsync(layer.Id, properties?.ToJsonString(), store, cancellation).ConfigureAwait(false))
        {
            await RefuseAsync(context, 404, $"No layer '{layer.Definition.Name}'.").ConfigureAwait(false);
            return false;
        }

        contexts.Forget(layer);

        await AdminEndpoints.RaiseLayerDefinitionChangedAsync(context, layer, cancellation, "orientedImageryInfo").ConfigureAwait(false);
        await AdminEndpoints.AuditAsync(
            context, audit, "layer.orientedImagery", layer.Definition.Name,
            AdminEndpoints.Detail(new { on = properties is not null, type = (string?)properties?["orientedImageryType"], imageStore = store }),
            succeeded: true, cancellation).ConfigureAwait(false);

        if (answer is not null)
        {
            await answer().ExecuteAsync(context).ConfigureAwait(false);
        }

        return true;
    }

    private static string? WhyNot(PublishedLayer layer) =>
        layer.GeometryType is not GeometryKind.Point
            ? "An oriented imagery layer is a layer of points: each point is where a camera stood."
            : layer.Definition.IntegerIdentityColumn is null
                ? "An oriented imagery layer needs an object id, by which its images are asked for."
                : null;

    private static bool MayNameStores(HttpContext context) =>
        context.Features.Get<RequestPrincipal>()?.Authorization.Allows(Privilege.ContentRegisterDataStore) == true;

    private static async Task<IReadOnlyList<(Guid Id, string Name)>> HoldingFilesAsync(IAdminCatalog catalog, CancellationToken cancellation)
    {
        List<(Guid, string)> found = [];

        foreach (RegisteredDataSource source in await catalog.ListDataSourcesAsync(cancellation).ConfigureAwait(false))
        {
            if (source.Kind is DataSourceKinds.GeoParquet or DataSourceKinds.GeoParquetRemote
                && await catalog.ConnectionStringOfAsync(source.Id, cancellation).ConfigureAwait(false) is { } locator
                && !GeoParquetLocator.IsAttached(locator)
                && (!GeoParquetLocator.IsRemote(locator) || RemoteGeoParquetLocations.Parse(locator).Location.StartsWith("s3://", StringComparison.OrdinalIgnoreCase)))
            {
                found.Add((source.Id, source.Name));
            }
        }

        return found;
    }

    private sealed record Store(Guid Id, string Name);

    private static async Task<Store[]> StoresAsync(IAdminCatalog catalog, CancellationToken cancellation) =>
        [.. (await HoldingFilesAsync(catalog, cancellation).ConfigureAwait(false)).Select(s => new Store(s.Id, s.Name))];

    /// <summary>A picture by its path, on behalf of whoever the ticket names: their rights are looked up now, not when it was made.</summary>
    private static async Task TicketedAsync(
        HttpContext context, string serviceName, int layerId, string ticket, string path, string what, CatalogFallback services, IAdminCatalog admin,
        ImageStores stores, Func<HttpContext, string, int, CancellationToken, Task> queryLayer, CancellationToken cancellation)
    {
        const string Refused = "This address of a picture is not valid, or is too old. Read the layer again for a new one.";
        string address = context.Request.Path.Value ?? string.Empty;
        address = address[..address.IndexOf($"/{what}s/{ticket}", StringComparison.OrdinalIgnoreCase)];

        if (!ImageTickets.TryRead(
                context.RequestServices.GetRequiredService<HostSettings>().SecretKeyBase64, address, ticket, TimeProvider.System.GetUtcNow(), out string name))
        {
            await RefuseAsync(context, 404, Refused).ConfigureAwait(false);
            return;
        }

        if (name.Length > 0)
        {
            (Principal Principal, PasswordHash? Credential)? found =
                await context.RequestServices.GetRequiredService<IIdentityStore>().FindForLoginAsync(name, cancellation).ConfigureAwait(false);

            if (found is not { } known || known.Principal.IsDisabled)
            {
                await RefuseAsync(context, 404, Refused).ConfigureAwait(false);
                return;
            }

            context.Features.Set(await context.RequestServices.GetRequiredService<Authentication>().ForAsync(known.Principal, cancellation).ConfigureAwait(false));
        }

        await ImageAsync(context, serviceName, layerId, null, path, address, what, services, admin, stores, queryLayer, cancellation).ConfigureAwait(false);
    }

    private static async Task ImageAsync(
        HttpContext context, string serviceName, int layerId, long? objectId, string? named, string address, string what, CatalogFallback services, IAdminCatalog admin,
        ImageStores stores, Func<HttpContext, string, int, CancellationToken, Task> queryLayer, CancellationToken cancellation)
    {
        if (await ServiceLookup.FeatureServiceAsync(context, services, serviceName, cancellation).ConfigureAwait(false) is not { } service)
        {
            return;
        }

        if (service.Layers.FirstOrDefault(l => l.LayerIndex == layerId) is not { } layer || Held(layer) is not { } properties)
        {
            await RefuseAsync(context, 404, $"Layer {layerId} of '{serviceName}' does not hold oriented imagery.").ConfigureAwait(false);
            return;
        }

        // The feature by the layer's own query, on the caller's behalf: who may read the point may see its image, and nobody else.
        Dictionary<string, StringValues> query = new(StringComparer.OrdinalIgnoreCase)
        {
            [objectId is null ? "where" : "objectIds"] =
                objectId?.ToString(CultureInfo.InvariantCulture) ?? await WhereAsync(context, layer, properties, what, named!, cancellation).ConfigureAwait(false),
            ["outFields"] = "*",
            ["returnGeometry"] = "false",
            ["f"] = "json",
        };

        if (context.Request.Query["token"] is { Count: > 0 } token)
        {
            query["token"] = token;
        }

        (int status, byte[] body) = await ServiceQuery
            .InnerQueryAsync(context, address + "/query", query, layerId, (inner, id) => queryLayer(inner, serviceName, id, cancellation))
            .ConfigureAwait(false);

        JsonObject? answer = status == 200 && body.Length > 0 ? JsonNode.Parse(body) as JsonObject : null;

        if (answer is null || answer["error"] is not null)
        {
            context.Response.StatusCode = status == 200 ? 400 : status;
            context.Response.ContentType = "application/json; charset=utf-8";
            await context.Response.Body.WriteAsync(body, cancellation).ConfigureAwait(false);
            return;
        }

        JsonObject? attributes = (answer["features"] as JsonArray)?.FirstOrDefault()?["attributes"] as JsonObject;

        if (attributes is null)
        {
            await RefuseAsync(context, 404, objectId is { } id
                ? $"Layer {layerId} has no feature {id}, or none this caller can see."
                : $"No feature of layer {layerId} that this caller can see names this picture.").ConfigureAwait(false);
            return;
        }

        string? image = PathOf(attributes, properties, what);

        if (image is null)
        {
            await RefuseAsync(context, 404, what == "depth"
                ? "This image has no depth picture." : "This feature names no image.").ConfigureAwait(false);
            return;
        }

        try
        {
            string? locator = null;

            if (layer.ImageStore is { } storeId && !image.StartsWith("https://", StringComparison.OrdinalIgnoreCase))
            {
                locator = await admin.ConnectionStringOfAsync(storeId, cancellation).ConfigureAwait(false)
                    ?? throw new ImageUnavailableException(409, "The data store of this layer's images is no longer registered.");
            }

            RangeHeaderValue? range = what == "video" && RangeHeaderValue.TryParse(context.Request.Headers.Range.ToString(), out RangeHeaderValue? asked)
                ? asked : null;

            await using OpenedImage opened = await stores.OpenAsync(image, locator, range, cancellation).ConfigureAwait(false);
            await SendAsync(context, opened, what, cancellation).ConfigureAwait(false);
        }
        catch (ImageUnavailableException e)
        {
            await RefuseAsync(context, e.Status, e.Message).ConfigureAwait(false);
        }
        catch (Exception e) when (e is InvalidDataException or InvalidOperationException && !context.Response.HasStarted)
        {
            await RefuseAsync(context, 415, e.Message).ConfigureAwait(false);
        }
    }

    /// <summary>A layer's own address, from the address of a feature's picture under it.</summary>
    private static string LayerPath(HttpContext context)
    {
        string path = context.Request.Path.Value ?? string.Empty;
        path = path[..path.LastIndexOf('/')];
        return path[..path.LastIndexOf('/')];
    }

    /// <summary>The clause that finds the feature whose picture is at a path: what the layer puts around a path is taken off first.</summary>
    private static async Task<string> WhereAsync(
        HttpContext context, PublishedLayer layer, JsonObject properties, string what, string named, CancellationToken cancellation)
    {
        (_, LayerDescription described) = await context.RequestServices.GetRequiredService<ServiceContexts>().GetAsync(layer, cancellation).ConfigureAwait(false);
        string? Column(params string[] names) => described.Fields.Select(f => f.Name).FirstOrDefault(
            f => names.Contains(f.Replace("_", string.Empty, StringComparison.Ordinal), StringComparer.OrdinalIgnoreCase));

        string kind = what switch { "depth" => "depthImage", "video" => "video", _ => "image" };
        string before = (string?)properties[kind + "PathPrefix"] ?? string.Empty, after = (string?)properties[kind + "PathSuffix"] ?? string.Empty;

        if (named.StartsWith(before, StringComparison.Ordinal) && named.EndsWith(after, StringComparison.Ordinal) && named.Length > before.Length + after.Length)
        {
            named = named[before.Length..^after.Length];
        }

        string? column = what switch
        {
            "depth" => Column("depthimage", "depthimagepath"),
            "video" => Column("videopath") ?? Column("imagepath"),
            _ => Column("imagepath"),
        };

        return column is null ? "1=0" : $"{column} = '{named.Replace("'", "''", StringComparison.Ordinal)}'";
    }

    /// <summary>What a feature and its layer say an image's path is, or null when the feature names none.</summary>
    internal static string? PathOf(JsonObject attributes, JsonObject properties, string what)
    {
        string? Field(params string[] names) => attributes
            .Where(a => names.Contains(a.Key.Replace("_", string.Empty, StringComparison.Ordinal), StringComparer.OrdinalIgnoreCase))
            .Select(a => a.Value is JsonValue v && v.TryGetValue(out string? text) && !string.IsNullOrWhiteSpace(text) ? text.Trim() : null)
            .FirstOrDefault(text => text is not null);

        string? Property(string name) => properties[name] is JsonValue v && v.TryGetValue(out string? text) ? text : null;

        string? value = what switch
        {
            "depth" => Field("depthimage", "depthimagepath"),
            "video" => Field("videopath") ?? Field("imagepath"),
            _ => Field("imagepath"),
        };

        if (value is null)
        {
            return null;
        }

        string kind = what switch { "depth" => "depthImage", "video" => "video", _ => "image" };

        return value.Contains("://", StringComparison.Ordinal)
            ? value
            : Property(kind + "PathPrefix") + value + Property(kind + "PathSuffix");
    }

    private static async Task SendAsync(HttpContext context, OpenedImage opened, string what, CancellationToken cancellation)
    {
        HttpResponse response = context.Response;

        // The feature's own rights were checked above, so what is kept is this reader's alone.
        response.Headers.CacheControl = "private, max-age=3600";
        response.Headers.XContentTypeOptions = "nosniff";

        if (what == "depth")
        {
            DepthPicture depth = await FromFileAsync(context, opened, (reader, path) => reader.ReadDepth(path, MostDepthPixels), cancellation).ConfigureAwait(false);
            byte[] bytes = new byte[depth.Metres.Length * sizeof(float)];
            Buffer.BlockCopy(depth.Metres, 0, bytes, 0, bytes.Length);
            response.ContentType = "application/octet-stream";
            response.Headers["X-Depth-Width"] = depth.Width.ToString(CultureInfo.InvariantCulture);
            response.Headers["X-Depth-Height"] = depth.Height.ToString(CultureInfo.InvariantCulture);
            await response.Body.WriteAsync(bytes, cancellation).ConfigureAwait(false);
            return;
        }

        int small = what == "image" && int.TryParse(context.Request.Query["thumbnail"], NumberStyles.None, CultureInfo.InvariantCulture, out int side)
            ? Math.Clamp(side, LeastSmall, MostSmall) : 0;

        if (what == "image" && opened.Type == "image/tiff")
        {
            Photo photo = await FromFileAsync(context, opened, (reader, path) => reader.Read(path, small > 0 ? small : MostPixels), cancellation).ConfigureAwait(false);
            using IMapCanvas canvas = context.RequestServices.GetRequiredService<IMapCanvasFactory>().Create(photo.Width, photo.Height);
            canvas.Clear(new Rgba(255, 255, 255, 255));
            canvas.DrawImage(photo.Pixels, photo.Width, photo.Height, new PixelBox(0, 0, photo.Width, photo.Height));
            response.ContentType = "image/jpeg";
            await response.Body.WriteAsync(canvas.Encode(MapImageFormat.Jpeg, 88), cancellation).ConfigureAwait(false);
            return;
        }

        // Pictures and videos only: a page or a script behind the path is not passed on under this server's name.
        bool fits = what == "video"
            ? opened.Type.StartsWith("video/", StringComparison.Ordinal)
            : opened.Type is "image/jpeg" or "image/jpg" or "image/png" or "image/webp" or "image/avif" or "image/gif";

        if (!fits)
        {
            await RefuseAsync(context, 415, what == "video"
                ? $"What the feature names is not a video ({opened.Type})."
                : $"What the feature names is not a picture this server passes on ({opened.Type}).").ConfigureAwait(false);
            return;
        }

        if (small > 0)
        {
            byte[]? made = await ShrunkAsync(context, opened, small, cancellation).ConfigureAwait(false);

            if (made is null)
            {
                await RefuseAsync(context, 415, "A small picture could not be made of this one.").ConfigureAwait(false);
                return;
            }

            response.ContentType = "image/jpeg";
            await response.Body.WriteAsync(made, cancellation).ConfigureAwait(false);
            return;
        }

        response.ContentType = opened.Type;

        if (opened.File is { } file)
        {
            // A file of this server's answers for any part of itself.
            await Results.File(file, opened.Type, enableRangeProcessing: true).ExecuteAsync(context).ConfigureAwait(false);
            return;
        }

        response.ContentLength = opened.Length;

        if (opened.Ranges)
        {
            response.Headers.AcceptRanges = "bytes";
        }

        if (opened.ContentRange is { } part)
        {
            response.StatusCode = StatusCodes.Status206PartialContent;
            response.Headers.ContentRange = part;
        }

        await opened.Content.CopyToAsync(response.Body, cancellation).ConfigureAwait(false);
    }

    private static async Task<byte[]?> ShrunkAsync(HttpContext context, OpenedImage opened, int side, CancellationToken cancellation)
    {
        if (opened.Length > MostShrunkBytes)
        {
            return null;
        }

        IPictureShrinker shrinker = context.RequestServices.GetRequiredService<IPictureShrinker>();
        await Converting.WaitAsync(cancellation).ConfigureAwait(false);

        try
        {
            using MemoryStream held = new();
            byte[] buffer = new byte[64 * 1024];
            int n;

            while ((n = await opened.Content.ReadAsync(buffer, cancellation).ConfigureAwait(false)) > 0)
            {
                if (held.Length + n > MostShrunkBytes)
                {
                    return null;
                }

                held.Write(buffer, 0, n);
            }

            return await Task.Run(() => shrinker.Shrink(held.ToArray(), side), cancellation).ConfigureAwait(false);
        }
        finally
        {
            Converting.Release();
        }
    }

    private static async Task<T> FromFileAsync<T>(
        HttpContext context, OpenedImage opened, Func<IPhotoReader, string, T> read, CancellationToken cancellation)
    {
        IPhotoReader reader = context.RequestServices.GetRequiredService<IPhotoReader>();
        await Converting.WaitAsync(cancellation).ConfigureAwait(false);

        try
        {
            if (opened.File is { } here)
            {
                return await Task.Run(() => read(reader, here), cancellation).ConfigureAwait(false);
            }

            string scratch = Path.Combine(Path.GetTempPath(), $"graticula-photo-{Guid.NewGuid():N}");

            try
            {
                await using (FileStream file = new(scratch, FileMode.CreateNew, FileAccess.Write))
                {
                    byte[] buffer = new byte[128 * 1024];
                    long total = 0;
                    int n;

                    while ((n = await opened.Content.ReadAsync(buffer, cancellation).ConfigureAwait(false)) > 0)
                    {
                        if ((total += n) > MostTiffBytes)
                        {
                            throw new ImageUnavailableException(413, "The TIFF is larger than one gigabyte.");
                        }

                        await file.WriteAsync(buffer.AsMemory(0, n), cancellation).ConfigureAwait(false);
                    }
                }

                return await Task.Run(() => read(reader, scratch), cancellation).ConfigureAwait(false);
            }
            finally
            {
                File.Delete(scratch);
            }
        }
        finally
        {
            Converting.Release();
        }
    }

    private static Task RefuseAsync(HttpContext context, int status, string message)
    {
        context.Response.Headers.CacheControl = "no-store";
        return Results.Json(new { error = new { code = status, message, details = Array.Empty<string>() } }, statusCode: status)
            .ExecuteAsync(context);
    }
}
