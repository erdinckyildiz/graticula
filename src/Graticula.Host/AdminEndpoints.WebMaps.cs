using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using Graticula.Platform.Admin;
using Graticula.Platform.Catalog;
using Graticula.Platform.Identity;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.DependencyInjection;

namespace Graticula.Host;

/// <summary>
/// Saved web maps — ADR-079 §5.3.
/// </summary>
/// <remarks>
/// <para>
/// <b>Under <c>/content</c>, beside <c>/content/items</c> and <c>/content/layers</c></b>, which is
/// where Studio's own content API already is (ADR-034 §5f): answered for whoever is signed in rather
/// than behind an <c>admin:</c> privilege. ADR-079 first named <c>/rest/webmaps</c>; <c>/rest</c> is the
/// ArcGIS face, and a Graticula-shaped document route there would be the one thing under that prefix
/// no ArcGIS client knows. ArcGIS clients reach a map through the portal instead.
/// </para>
/// <para>
/// <b>Reading follows the map's own scope through <see cref="LayerAccess.Evaluate"/>, and a map the
/// caller may not read is a 404</b> — the same answer as a map that does not exist, which is the rule
/// every other surface here keeps. Changing and deleting are <see cref="LayerAccess.MayManage"/>: the
/// owner, or <c>admin:manageAllContent</c>.
/// </para>
/// </remarks>
internal static partial class AdminEndpoints
{
    /// <summary>The largest request body accepted: the document's bound and room for the fields around it.</summary>
    private const int MaximumWebMapBody = WebMaps.MaximumDocumentBytes + (64 * 1024);

    private static void MapWebMaps(WebApplication app)
    {
        app.MapGet("/content/webmaps", ListWebMapsAsync);
        app.MapPost("/content/webmaps", CreateWebMapAsync);
        app.MapGet("/content/webmaps/{id}", GetWebMapAsync);
        app.MapPut("/content/webmaps/{id}", UpdateWebMapAsync);
        app.MapDelete("/content/webmaps/{id}", DeleteWebMapAsync);

        // An item's delete protection, for a map too (2026-10-01, the ArcGIS review's second pass).
        app.MapPut("/content/webmaps/{id}/protection", SetWebMapProtectionAsync);

        // ADR-119: what it is about at length, and its picture.
        app.MapPut("/content/webmaps/{id}/description", SetWebMapDescriptionAsync);
        app.MapPut("/content/webmaps/{id}/thumbnail", SetWebMapThumbnailAsync);
        app.MapGet("/content/webmaps/{id}/thumbnail", WebMapThumbnailAsync);

        // ADR-286: ArcGIS Field Maps tasks.
        MapWebMapTasks(app);

        // ADR-288 §11a: preplanned map areas.
        MapMapAreas(app);
    }

    /// <summary>The maps this caller may open: their own first, then what is shared with them.</summary>
    private static async Task ListWebMapsAsync(
        HttpContext context, IWebMapStore maps, CancellationToken cancellation)
    {
        RequestPrincipal current = context.Features.Get<RequestPrincipal>()!;

        if (current.Principal.IsAnonymous)
        {
            await Refuse(context, 401,
                "This lists the maps you can open, so it needs to know who you are. Sign in at "
                + "/rest/auth/login. A public map opens without signing in, from its own link.").ConfigureAwait(false);
            return;
        }

        IReadOnlyList<WebMap> all = await maps.ListAsync(cancellation).ConfigureAwait(false);
        WebMap[] shown = [.. all.Where(map => Readable(current, map))];

        // ADR-360: a map saved without a picture - by Pro, by the assistant, through the portal - shows its first layer
        // of this server's instead, as Portal shows a generated picture rather than an empty slot.
        WebMap[] bare = [.. shown.Where(map => !map.HasThumbnail)];
        IReadOnlyDictionary<string, IReadOnlyList<string>> layers = bare.Length == 0
            ? new Dictionary<string, IReadOnlyList<string>>()
            : await maps.FeatureServiceUrlsAsync([.. bare.Select(m => m.Id)], cancellation).ConfigureAwait(false);

        object[] readable =
        [
            .. shown
                .OrderByDescending(map => map.Owner == current.Principal.Id)
                .ThenByDescending(map => map.Modified)
                .Select(map => Describe(current, map,
                    map.HasThumbnail || !layers.TryGetValue(map.Id, out IReadOnlyList<string>? urls) ? null : CoverOf(urls))),
        ];

        await Results.Json(new
        {
            webMaps = readable,
            mayCreate = current.Authorization.Allows(Privilege.ContentCreate),
        }).ExecuteAsync(context).ConfigureAwait(false);
    }

    /// <summary>One map with its document, if this caller may read it.</summary>
    private static async Task GetWebMapAsync(
        HttpContext context, string id, IWebMapStore maps, CancellationToken cancellation)
    {
        RequestPrincipal current = context.Features.Get<RequestPrincipal>()!;

        if (await maps.FindAsync(id, cancellation).ConfigureAwait(false) is not { } map
            || !Readable(current, map))
        {
            await Refuse(context, 404, NoMap(id)).ConfigureAwait(false);
            return;
        }

        await WriteMapAsync(context, current, map, StatusCodes.Status200OK).ConfigureAwait(false);
    }

    /// <summary>Saves a new map, owned by whoever saves it.</summary>
    private static async Task CreateWebMapAsync(
        HttpContext context, IWebMapStore maps, IAuditLog audit, CancellationToken cancellation)
    {
        if (!await Authorize.RequireAsync(context, Privilege.ContentCreate).ConfigureAwait(false))
        {
            return;
        }

        RequestPrincipal current = context.Features.Get<RequestPrincipal>()!;

        if (await ReadWebMapRequestAsync(context, cancellation).ConfigureAwait(false) is not { } request)
        {
            return;
        }

        if (!await MayShareAsync(context, request.Sharing, SharingScope.Private).ConfigureAwait(false))
        {
            return;
        }

        WebMap made = await maps.CreateAsync(
            request.Title, request.Snippet, current.Principal.Id, request.Sharing, request.Document, cancellation)
            .ConfigureAwait(false);

        await AuditAsync(
            context, audit, "webmap.create", made.Id,
            Detail(new { title = made.Title, sharing = PostgresSharing(made.Sharing), bytes = request.Bytes }),
            succeeded: true, cancellation).ConfigureAwait(false);

        context.Response.Headers.Location = $"/content/webmaps/{made.Id}";
        await WriteMapAsync(context, current, made, StatusCodes.Status201Created).ConfigureAwait(false);
    }

    /// <summary>Replaces a map's title, snippet, scope and document.</summary>
    private static async Task UpdateWebMapAsync(
        HttpContext context, string id, IWebMapStore maps, IAuditLog audit, CancellationToken cancellation)
    {
        RequestPrincipal current = context.Features.Get<RequestPrincipal>()!;

        if (await ManagedMapAsync(context, current, id, "change", maps, audit, cancellation).ConfigureAwait(false)
            is not { } before)
        {
            return;
        }

        if (await ReadWebMapRequestAsync(context, cancellation).ConfigureAwait(false) is not { } request)
        {
            return;
        }

        if (!await MayShareAsync(context, request.Sharing, before.Sharing).ConfigureAwait(false))
        {
            return;
        }

        if (await maps.UpdateAsync(id, request.Title, request.Snippet, request.Sharing, request.Document, cancellation)
                .ConfigureAwait(false) is not { } after)
        {
            // Deleted between the read above and this write.
            await Refuse(context, 404, NoMap(id)).ConfigureAwait(false);
            return;
        }

        await AuditAsync(
            context, audit, "webmap.update", id,
            Detail(new
            {
                title = after.Title,
                sharing = PostgresSharing(after.Sharing),
                sharingBefore = PostgresSharing(before.Sharing),
                bytes = request.Bytes,
                owner = before.OwnerName,
            }),
            succeeded: true, cancellation).ConfigureAwait(false);

        await WriteMapAsync(context, current, after, StatusCodes.Status200OK).ConfigureAwait(false);
    }

    /// <summary>Removes a map.</summary>
    internal static async Task DeleteWebMapAsync(
        HttpContext context, string id, IWebMapStore maps, IAuditLog audit, RecycleBinService recycle, CancellationToken cancellation)
    {
        RequestPrincipal current = context.Features.Get<RequestPrincipal>()!;

        if (await ManagedMapAsync(context, current, id, "delete", maps, audit, cancellation).ConfigureAwait(false)
            is not { } before)
        {
            return;
        }

        // Protected, and the owner has not turned it off: refused, as a service's delete is (ADR-102 condition 2).
        if (before.DeleteProtected)
        {
            await Refuse(context, 409,
                $"'{before.Title}' is protected from deletion. Its owner or an administrator turns that off on the map's page first.")
                .ConfigureAwait(false);
            return;
        }

        // ADR-288 §11a: the areas of the map and their packages go with it by cascade; read before, so that what they stood
        // for - a registered replica and a file each - can be put away after.
        IReadOnlyList<MapAreaPackage> packages = context.RequestServices.GetService<IMapAreaStore>() is { } areaStore
            ? await areaStore.PackagesOfMapAsync(id, cancellation).ConfigureAwait(false)
            : [];

        // ADR-203: into the recycle bin, with its id, until it expires.
        (Guid? entry, string? refused) = await recycle.RecycleRowsAsync(
            "web_map", id, Guid.Parse(id), "web map", before.Title, before.Owner, current.Principal.Id, cancellation)
            .ConfigureAwait(false);
        bool gone = entry is not null;

        // The replicas are unregistered and the files removed. A map brought back from the recycle bin comes back with its
        // areas as rows and without their files: refreshing an area writes them again (D-407).
        if (gone && packages.Count > 0)
        {
            await MapAreaPackaging.DiscardAsync(context.RequestServices, packages, cancellation).ConfigureAwait(false);
        }

        await AuditAsync(
            context, audit, "webmap.delete", id,
            Detail(new { title = before.Title, owner = before.OwnerName, recycled = entry }),
            succeeded: gone, cancellation).ConfigureAwait(false);

        if (!gone)
        {
            await Refuse(context, refused is null ? 404 : 409, refused ?? NoMap(id)).ConfigureAwait(false);
            return;
        }

        await Results.Json(new { deleted = id, title = before.Title, recycled = entry, until = DateTimeOffset.UtcNow + recycle.Retention })
            .ExecuteAsync(context).ConfigureAwait(false);
    }

    /// <summary>Turns a map's delete protection on or off — whoever may change the map.</summary>
    internal static async Task SetWebMapProtectionAsync(
        HttpContext context, string id, ProtectionRequest request, IWebMapStore maps, IAuditLog audit, CancellationToken cancellation)
    {
        ArgumentNullException.ThrowIfNull(request);
        RequestPrincipal current = context.Features.Get<RequestPrincipal>()!;

        if (await ManagedMapAsync(context, current, id, "protect", maps, audit, cancellation).ConfigureAwait(false) is null)
        {
            return;
        }

        await maps.SetDeleteProtectedAsync(id, request.Protected, cancellation).ConfigureAwait(false);

        await AuditAsync(context, audit, "webmap.protection", id, Detail(new { @protected = request.Protected }),
            succeeded: true, cancellation).ConfigureAwait(false);

        await Results.Json(new { id, deleteProtected = request.Protected }).ExecuteAsync(context).ConfigureAwait(false);
    }

    /// <summary>
    /// The map, when this caller may change it; otherwise writes the refusal and answers null.
    /// </summary>
    /// <remarks>
    /// <b>404 when they cannot read it, 403 when they can read it and not change it.</b> The second
    /// tells them nothing they did not know — they can open the map — and saying <em>not yours</em>
    /// is the sentence that sends them to <em>Save as</em>. The refused attempt is audited, because
    /// §5d audits every mutating call including the ones that fail.
    /// </remarks>
    private static async Task<WebMap?> ManagedMapAsync(
        HttpContext context,
        RequestPrincipal current,
        string id,
        string verb,
        IWebMapStore maps,
        IAuditLog audit,
        CancellationToken cancellation)
    {
        if (await maps.FindAsync(id, cancellation).ConfigureAwait(false) is not { } map
            || !Readable(current, map))
        {
            await Refuse(context, 404, NoMap(id)).ConfigureAwait(false);
            return null;
        }

        if (!LayerAccess.MayManage(map.Owner, current.Principal, current.Authorization))
        {
            await AuditAsync(
                context, audit, $"webmap.{(verb == "delete" ? "delete" : "update")}", id,
                Detail(new { refused = "not the owner", owner = map.OwnerName }),
                succeeded: false, cancellation).ConfigureAwait(false);

            await Refuse(context, 403,
                $"Only the map's owner, {map.OwnerName}, or an administrator can {verb} '{map.Title}'. "
                + "Save it as a new map to keep your own copy.").ConfigureAwait(false);
            return null;
        }

        return map;
    }

    /// <summary>Whether the caller holds what setting this scope asks for, writing the refusal when not.</summary>
    /// <remarks>
    /// <b>Asked only when the scope changes</b>, as a service's sharing is: an owner saving a map that
    /// somebody else already made public is not re-publishing it. Private asks for nothing.
    /// </remarks>
    private static Task<bool> MayShareAsync(HttpContext context, SharingScope wanted, SharingScope current)
    {
        if (wanted == current || wanted == SharingScope.Private)
        {
            return Task.FromResult(true);
        }

        return Authorize.RequireAsync(
            context,
            SharingPrivileges.ToShareAt(wanted) is { } named && wanted != SharingScope.Group ? named : Privilege.SharingShareToOrganization);
    }

    private static bool Readable(RequestPrincipal current, WebMap map) =>
        LayerAccess.Evaluate(map.Sharing, map.Owner, current.Principal, current.Authorization, map.SharedWith).IsAllowed();

    /// <summary>The owner's account name, or null for an anonymous caller.</summary>
    /// <remarks>
    /// <b>Q-127's rule, kept on this face too.</b> A public map opens without signing in, and naming its
    /// owner there would publish account names to whoever has the link — the reason the portal says
    /// <c>graticula</c> for anybody else's item. A signed-in member already sees owners in
    /// <c>/content/items</c>, so they see them here.
    /// </remarks>
    private static string? OwnerFor(RequestPrincipal current, WebMap map) =>
        current.Principal.IsAnonymous ? null : map.OwnerName;

    private static string NoMap(string id) =>
        $"No web map '{id}' that you can open. It may have been deleted, or it is not shared with you.";

    /// <summary>
    /// The first of a map's layers that this server draws, as the path its layer picture is asked for by
    /// (<c>/rest/services/{service}/FeatureServer/{layer}</c>); null when none is. ADR-360.
    /// </summary>
    internal static string? CoverOf(IEnumerable<string> urls)
    {
        foreach (string url in urls.Select(ArcGisAddresses.Hosted))
        {
            int at = url.IndexOf("/rest/services/", StringComparison.OrdinalIgnoreCase);
            int end = url.IndexOf("/FeatureServer/", StringComparison.OrdinalIgnoreCase);

            if (at < 0 || end <= at)
            {
                continue;
            }

            string rest = url[(end + "/FeatureServer/".Length)..];
            int digits = 0;

            while (digits < rest.Length && char.IsAsciiDigit(rest[digits]))
            {
                digits++;
            }

            if (digits > 0 && (digits == rest.Length || rest[digits] is '/' or '?'))
            {
                return url[at..(end + "/FeatureServer/".Length + digits)];
            }
        }

        return null;
    }

    /// <summary>A map's description without its document, as a listing carries it.</summary>
    private static object Describe(RequestPrincipal current, WebMap map, string? cover = null) => new
    {
        id = map.Id,
        title = map.Title,
        snippet = map.Snippet,
        owner = OwnerFor(current, map),
        sharing = PostgresSharing(map.Sharing),
        created = map.Created,
        modified = map.Modified,
        mine = !current.Principal.IsAnonymous && map.Owner == current.Principal.Id,
        manages = LayerAccess.MayManage(map.Owner, current.Principal, current.Authorization),
        deleteProtected = map.DeleteProtected,
        tags = map.Tags ?? [],
        contentFolder = map.ContentFolder,
        description = map.Description,
        thumbnail = map.HasThumbnail ? $"/content/webmaps/{map.Id}/thumbnail?v={map.Modified.ToUnixTimeSeconds()}" : null,
        cover,
        // The groups it is shared with (ADR-079 condition 4) — named only to whoever manages it.
        groups = LayerAccess.MayManage(map.Owner, current.Principal, current.Authorization)
            ? map.SharedWithNames ?? [] : null,
    };

    /// <summary>Writes a map with its document, which is written as the JSON it is rather than as a string.</summary>
    private static async Task WriteMapAsync(HttpContext context, RequestPrincipal current, WebMap map, int status)
    {
        using JsonDocument document = JsonDocument.Parse(map.Document ?? "{}");

        await Results.Json(
            new
            {
                id = map.Id,
                title = map.Title,
                snippet = map.Snippet,
                owner = OwnerFor(current, map),
                sharing = PostgresSharing(map.Sharing),
                created = map.Created,
                modified = map.Modified,
                mine = !current.Principal.IsAnonymous && map.Owner == current.Principal.Id,
                manages = LayerAccess.MayManage(map.Owner, current.Principal, current.Authorization),
                deleteProtected = map.DeleteProtected,
                tags = map.Tags ?? [],
                contentFolder = map.ContentFolder,
                description = map.Description,
                thumbnail = map.HasThumbnail ? $"/content/webmaps/{map.Id}/thumbnail?v={map.Modified.ToUnixTimeSeconds()}" : null,
                // As Describe says it: the groups, named only to whoever manages the map (ADR-079 condition 4).
                groups = LayerAccess.MayManage(map.Owner, current.Principal, current.Authorization)
                    ? map.SharedWithNames ?? [] : null,
                document = document.RootElement,
            },
            statusCode: status).ExecuteAsync(context).ConfigureAwait(false);
    }

    /// <summary>What a create or an update carries, once it has been checked.</summary>
    private sealed record WebMapRequest(string Title, string? Snippet, SharingScope Sharing, string Document, int Bytes);

    /// <summary>
    /// Reads and checks a create or update body; writes the refusal and answers null when it fails.
    /// </summary>
    /// <remarks>
    /// <para>
    /// <b>Read by hand rather than bound to a type</b>, because the document has to arrive as the text
    /// it was: binding it to a model would drop every field the model does not name, which is exactly
    /// what ADR-079 §5.2 forbids — a map saved by Pro and saved again here loses nothing.
    /// </para>
    /// <para>
    /// <b>Two rules about the document and no more</b>: it is a JSON object, and it is at most
    /// <see cref="WebMaps.MaximumDocumentBytes"/>. What a layer is, the viewer decides.
    /// </para>
    /// </remarks>
    private static async Task<WebMapRequest?> ReadWebMapRequestAsync(HttpContext context, CancellationToken cancellation)
    {
        if (context.Request.ContentLength is > MaximumWebMapBody)
        {
            await Refuse(context, 413, TooLarge()).ConfigureAwait(false);
            return null;
        }

        byte[] body;

        using (MemoryStream buffer = new())
        {
            byte[] chunk = new byte[64 * 1024];
            int read;

            while ((read = await context.Request.Body.ReadAsync(chunk, cancellation).ConfigureAwait(false)) > 0)
            {
                if (buffer.Length + read > MaximumWebMapBody)
                {
                    await Refuse(context, 413, TooLarge()).ConfigureAwait(false);
                    return null;
                }

                buffer.Write(chunk, 0, read);
            }

            body = buffer.ToArray();
        }

        JsonDocument parsed;

        try
        {
            parsed = JsonDocument.Parse(body);
        }
        catch (JsonException e)
        {
            await Refuse(context, 400, $"The body is not JSON: {e.Message}").ConfigureAwait(false);
            return null;
        }

        using (parsed)
        {
            JsonElement root = parsed.RootElement;

            if (root.ValueKind != JsonValueKind.Object)
            {
                await Refuse(context, 400,
                    "The body is a JSON object with title, snippet, sharing and document.").ConfigureAwait(false);
                return null;
            }

            string? title = Text(root, "title")?.Trim();

            if (string.IsNullOrEmpty(title) || title.Length > WebMaps.MaximumTitleLength)
            {
                await Refuse(context, 400,
                    $"A web map needs a title of 1 to {WebMaps.MaximumTitleLength} characters.").ConfigureAwait(false);
                return null;
            }

            string? snippet = Text(root, "snippet")?.Trim();

            if (snippet is { Length: > WebMaps.MaximumSnippetLength })
            {
                await Refuse(context, 400,
                    $"The snippet is at most {WebMaps.MaximumSnippetLength} characters.").ConfigureAwait(false);
                return null;
            }

            SharingScope sharing = SharingScope.Private;

            if (Text(root, "sharing") is { Length: > 0 } scope)
            {
                switch (scope.ToLowerInvariant())
                {
                    case "private": sharing = SharingScope.Private; break;

                    // The portal's word as well as this server's, because a client that read `access`
                    // from an item will send it back.
                    case "organization" or "org": sharing = SharingScope.Organization; break;
                    case "allorganizations": sharing = SharingScope.AllOrganizations; break;
                    case "public": sharing = SharingScope.Public; break;

                    // ADR-079 condition 4, built 2026-10-01: the members of the groups it is shared into.
                    // The portal's `shared` is the same scope under the word a client read back from an item.
                    case "group" or "shared": sharing = SharingScope.Group; break;

                    // enum-default-is-deliberate: anything else is refused, not mapped to a scope.
                    default:
                        await Refuse(context, 400,
                            "A web map's sharing is 'private', 'group', 'organization' or 'public'.").ConfigureAwait(false);
                        return null;
                }
            }

            if (!root.TryGetProperty("document", out JsonElement document)
                || document.ValueKind != JsonValueKind.Object)
            {
                await Refuse(context, 400,
                    "document must be a JSON object: an ArcGIS Web Map, with operationalLayers and baseMap.")
                    .ConfigureAwait(false);
                return null;
            }

            string raw = document.GetRawText();
            int bytes = Encoding.UTF8.GetByteCount(raw);

            if (bytes > WebMaps.MaximumDocumentBytes)
            {
                await Refuse(context, 413, TooLarge()).ConfigureAwait(false);
                return null;
            }

            return new WebMapRequest(title, string.IsNullOrEmpty(snippet) ? null : snippet, sharing, raw, bytes);
        }
    }

    private static string? Text(JsonElement root, string name) =>
        root.TryGetProperty(name, out JsonElement value) && value.ValueKind == JsonValueKind.String
            ? value.GetString()
            : null;

    private static string TooLarge() =>
        $"A web map's document is at most {WebMaps.MaximumDocumentBytes / 1024 / 1024} MB. A map is a list of "
        + "layers by address, a basemap and a view; data belongs in a layer.";
    /// <summary>What <c>…/description</c> reads.</summary>
    /// <param name="Description">The description, or null to clear it.</param>
    internal sealed record WebMapDescriptionRequest(string? Description);

    /// <summary>The largest picture a map keeps — far more than a 600 × 400 PNG needs.</summary>
    private const int MaximumThumbnailBytes = 1 << 20;

    private static readonly byte[] PngSignature = [0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A];

    /// <summary>Replaces a map's description — ADR-119, whoever may change the map.</summary>
    private static async Task SetWebMapDescriptionAsync(
        HttpContext context, string id, WebMapDescriptionRequest request, IWebMapStore maps, IAuditLog audit,
        CancellationToken cancellation)
    {
        ArgumentNullException.ThrowIfNull(request);
        RequestPrincipal current = context.Features.Get<RequestPrincipal>()!;

        if (await ManagedMapAsync(context, current, id, "describe", maps, audit, cancellation).ConfigureAwait(false) is null)
        {
            return;
        }

        string? text = string.IsNullOrWhiteSpace(request.Description) ? null : request.Description.Trim();

        if (text is { Length: > 64_000 })
        {
            await Refuse(context, 400, "A description is at most 64,000 characters.").ConfigureAwait(false);
            return;
        }

        await maps.SetDescriptionAsync(id, text, cancellation).ConfigureAwait(false);
        await Results.Json(new { id, description = text }).ExecuteAsync(context).ConfigureAwait(false);
    }

    /// <summary>
    /// Replaces a map's picture — ADR-119: the PNG the Map Viewer draws of the map when it is saved. Checked for what
    /// it says it is and for size, and kept as sent.
    /// </summary>
    private static async Task SetWebMapThumbnailAsync(
        HttpContext context, string id, IWebMapStore maps, IAuditLog audit, CancellationToken cancellation)
    {
        RequestPrincipal current = context.Features.Get<RequestPrincipal>()!;

        if (await ManagedMapAsync(context, current, id, "change the picture of", maps, audit, cancellation).ConfigureAwait(false) is null)
        {
            return;
        }

        using MemoryStream body = new();
        byte[] buffer = new byte[81920];
        int read;

        while ((read = await context.Request.Body.ReadAsync(buffer, cancellation).ConfigureAwait(false)) > 0)
        {
            if (body.Length + read > MaximumThumbnailBytes)
            {
                await Refuse(context, 413, "A map's picture is at most 1 MB.").ConfigureAwait(false);
                return;
            }

            body.Write(buffer, 0, read);
        }

        byte[] png = body.ToArray();

        if (png.Length < PngSignature.Length || !png.AsSpan(0, PngSignature.Length).SequenceEqual(PngSignature))
        {
            await Refuse(context, 400, "A map's picture is a PNG.").ConfigureAwait(false);
            return;
        }

        await maps.SetThumbnailAsync(id, png, cancellation).ConfigureAwait(false);
        await Results.Json(new { id, bytes = png.Length }).ExecuteAsync(context).ConfigureAwait(false);
    }

    /// <summary>A map's picture, to whoever may open the map.</summary>
    private static async Task WebMapThumbnailAsync(
        HttpContext context, string id, IWebMapStore maps, CancellationToken cancellation)
    {
        RequestPrincipal current = context.Features.Get<RequestPrincipal>()!;

        if (await maps.FindAsync(id, cancellation).ConfigureAwait(false) is not { } map
            || !Readable(current, map)
            || await maps.ThumbnailAsync(id, cancellation).ConfigureAwait(false) is not { } png)
        {
            context.Response.StatusCode = StatusCodes.Status404NotFound;
            return;
        }

        context.Response.Headers.CacheControl = "private, max-age=300";
        await Results.Bytes(png, "image/png").ExecuteAsync(context).ConfigureAwait(false);
    }
}
