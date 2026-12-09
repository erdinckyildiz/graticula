using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using Graticula.Features;
using Graticula.Geocoding.Locators;
using Graticula.Geometries;
using Graticula.Host.Geocoding;
using Graticula.Platform.Admin;
using Graticula.Platform.Catalog;
using Graticula.Platform.Identity;
using Graticula.Platform.Postgres;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.DependencyInjection;

namespace Graticula.Host;

/// <summary>What making a point-address locator asks for — ADR-326 §5.1.</summary>
/// <param name="Title">Its name.</param>
/// <param name="Folder">The source service's folder, or null for the root.</param>
/// <param name="Service">The source service.</param>
/// <param name="Layer">The source layer's index.</param>
/// <param name="Fields">Each role to the layer field that fills it.</param>
internal sealed record LocatorRequest(string? Title, string? Folder, string? Service, int? Layer, Dictionary<string, string>? Fields);

/// <summary>The portal's locator order — ADR-326 §5.7: <c>photon</c> and locator ids, first first.</summary>
/// <param name="Order">The entries; empty for none.</param>
internal sealed record LocatorOrderRequest(IReadOnlyList<string>? Order);

/// <summary>
/// ADR-326 §5.1 and §5.7: making, reading and rebuilding a point-address locator, and the order the portal names the
/// organisation's locators in.
/// </summary>
internal static partial class AdminEndpoints
{
    private static void MapLocators(WebApplication app)
    {
        app.MapGet("/content/locators", ListLocatorsAsync);
        app.MapPost("/content/locators", CreateLocatorAsync);
        app.MapGet("/content/locators/{id}", GetLocatorAsync);
        // D-528: its definition changed in place, keeping its id and URL.
        app.MapPost("/content/locators/{id}", UpdateLocatorAsync);
        app.MapPost("/content/locators/{id}/rebuild", RebuildLocatorAsync);
        app.MapGet("/admin/settings/locators", LocatorOrderAsync);
        app.MapPut("/admin/settings/locators", SetLocatorOrderAsync);
    }

    /// <summary>The locators this caller may use, newest change first, with their index state on this node.</summary>
    private static async Task<IResult> ListLocatorsAsync(
        HttpContext context, IDocumentStore documents, LocatorIndexes indexes, CancellationToken cancellation)
    {
        RequestPrincipal current = context.Features.Get<RequestPrincipal>()!;

        if (current.Principal.IsAnonymous)
        {
            return Refuse(401, "This lists the locators you can use, so it needs to know who you are. Sign in at /rest/auth/login.");
        }

        List<object> found = [];

        // `?source=folder/service` narrows to the locators built from that service's layers, with their sources: what a
        // layer's own page lists as *Used by* (D-529, the design review of 2026-12-09). Only then is each definition read.
        string? source = context.Request.Query["source"].FirstOrDefault();

        foreach (Document document in await documents.ListAsync(cancellation).ConfigureAwait(false))
        {
            if (Documents.IsLocator(document.Kind)
                && LayerAccess.Evaluate(document.Sharing, document.Owner, current.Principal, current.Authorization, document.SharedWith).IsAllowed())
            {
                if (string.IsNullOrEmpty(source))
                {
                    found.Add(LocatorSummary(context, document, null, indexes.StateOf(document.Id)));
                    continue;
                }

                LocatorDefinition? definition = LocatorDefinition.Read(
                    await documents.ContentAsync(document.Id, cancellation).ConfigureAwait(false), out _);
                string? built = definition is null ? null
                    : string.IsNullOrEmpty(definition.Folder) ? definition.Service : $"{definition.Folder}/{definition.Service}";

                if (string.Equals(built, source, StringComparison.OrdinalIgnoreCase))
                {
                    found.Add(LocatorSummary(context, document, definition, indexes.StateOf(document.Id)));
                }
            }
        }

        return Results.Json(new { locators = found });
    }

    private static object LocatorSummary(
        HttpContext context, Document document, LocatorDefinition? definition, LocatorIndexState state, object? sourceSharing = null)
    {
        RequestPrincipal current = context.Features.Get<RequestPrincipal>()!;

        return new
        {
            id = document.Id,
            title = document.Title,
            owner = document.OwnerName,
            sharing = LocatorAccess(document.Sharing),
            mayManage = LayerAccess.MayManage(document.Owner, current.Principal, current.Authorization),
            url = GeocodeServerEndpoints.LocatorAddress(
                $"{context.Request.Scheme}://{context.Request.Host}{context.Request.PathBase}", document.Id),
            source = definition is null ? null : new { folder = definition.Folder, service = definition.Service, layer = definition.Layer },
            fields = definition?.Fields,
            index = state,
            modified = document.Modified,
            // D-529: who the source layer is shared with, on GET /content/locators/{id} to whoever manages the locator.
            sourceSharing,
        };
    }

    private static string LocatorAccess(SharingScope scope) => scope switch
    {
        SharingScope.Public => "public",
        SharingScope.Organization => "org",
        SharingScope.AllOrganizations => "org",
        SharingScope.Group => "shared",
        _ => "private",
    };

    /// <summary>
    /// Makes a locator from a point layer and a field map, private to its maker, builds its index and adds it to the end
    /// of the portal's locator order (ADR-326 §5.1, §5.7).
    /// </summary>
    private static async Task<IResult> CreateLocatorAsync(
        HttpContext context, LocatorRequest request, CatalogFallback catalog, ServiceContexts contexts, IDocumentStore documents,
        LocatorIndexes indexes, IServerSettingStore settings, IAuditLog audit, CancellationToken cancellation)
    {
        ArgumentNullException.ThrowIfNull(request);

        if (!await Authorize.RequireAsync(context, Privilege.ContentCreate).ConfigureAwait(false))
        {
            return Results.Empty;
        }

        (LocatorDefinition? made, string layerName, string serviceName, IResult? refused) =
            await LocatorDefinitionOfAsync(context, request, catalog, contexts, cancellation).ConfigureAwait(false);

        if (refused is not null || made is null)
        {
            return refused ?? Results.Empty;
        }

        LocatorDefinition definition = made;
        string title = string.IsNullOrWhiteSpace(request.Title) ? $"{layerName} locator" : request.Title.Trim();
        RequestPrincipal current = context.Features.Get<RequestPrincipal>()!;

        Document document = await documents.CreateAsync(
            title, "A point-address locator built from a layer of this organization's addresses.", current.Principal.Id,
            SharingScope.Private, SafeFileName(title) + ".json", Documents.LocatorKind, definition.ToJson(), cancellation).ConfigureAwait(false);

        // ADR-326 §5.7, INFERRED: a new locator joins the end of the portal's order; an administrator moves or removes it.
        List<string> order = await GeocodeServerEndpoints.LocatorOrderAsync(settings, cancellation).ConfigureAwait(false)
            ?? [GeocodeServerEndpoints.PhotonEntry];
        order.Add(document.Id);
        await settings.WriteAsync(GeocodeServerEndpoints.LocatorOrderSetting, JsonSerializer.Serialize(order), current.Principal.Id, cancellation)
            .ConfigureAwait(false);

        // Built now, so the maker learns at once what the layer gave — or why it could not.
        (IndexGeocoder? index, int status, string? why) = await indexes.GetAsync(document, definition, force: true, cancellation).ConfigureAwait(false);

        await AuditAsync(context, audit, "document.create", document.Id,
            Detail(new { title, kind = "locator", service = serviceName, layer = definition.Layer, points = index?.Index.Count }),
            succeeded: true, cancellation).ConfigureAwait(false);

        return Results.Json(new
        {
            locator = LocatorSummary(context, document, definition, indexes.StateOf(document.Id)),
            warning = index is null ? why : null,
            status = index is null ? status : 200,
        }, statusCode: StatusCodes.Status201Created);
    }

    /// <summary>
    /// A locator's definition from what was sent — the same rule for making one and for changing one (ADR-326 §5.1, D-528):
    /// a point layer the caller may read, and fields of that layer for the roles. The refusal is written when it is not.
    /// </summary>
    private static async Task<(LocatorDefinition? Definition, string LayerName, string ServiceName, IResult? Refused)> LocatorDefinitionOfAsync(
        HttpContext context, LocatorRequest request, CatalogFallback catalog, ServiceContexts contexts, CancellationToken cancellation)
    {
        if (string.IsNullOrWhiteSpace(request.Service) || request.Layer is null)
        {
            return (null, "", "", Refuse(400, "Name the layer: its service, its folder if it has one, and its layer index."));
        }

        Dictionary<string, string> fields = new(StringComparer.Ordinal);

        foreach ((string role, string field) in request.Fields ?? [])
        {
            if (!string.IsNullOrWhiteSpace(field))
            {
                fields[role] = field.Trim();
            }
        }

        if (LocatorDefinition.Refusal(fields) is { } wrong)
        {
            return (null, "", "", Refuse(400, wrong));
        }

        // The caller must be able to read the layer: ServiceLookup answers as the layer's own door would.
        string? folder = string.IsNullOrWhiteSpace(request.Folder) ? null : request.Folder.Trim();

        if (await ServiceLookup.ServiceAsync(context, catalog, request.Service.Trim(), cancellation, folder ?? string.Empty).ConfigureAwait(false)
            is not { } service)
        {
            return (null, "", "", Results.Empty);
        }

        if (service.LayerOrTable(request.Layer.Value) is not { } layer)
        {
            return (null, "", "", Refuse(404, $"'{service.QualifiedName}' has no layer {request.Layer.Value}."));
        }

        if (layer.GeometryType is not (GeometryKind.Point or GeometryKind.MultiPoint))
        {
            return (null, "", "", Refuse(400, $"'{layer.Definition.Name}' is not a point layer. A point-address locator is built from one point per address."));
        }

        (_, LayerDescription described) = await contexts.GetAsync(layer, cancellation).ConfigureAwait(false);
        Dictionary<string, string> actual = new(StringComparer.Ordinal);

        foreach ((string role, string field) in fields)
        {
            if (described.Fields.FirstOrDefault(f => f.Name.Equals(field, StringComparison.OrdinalIgnoreCase)) is not { Name: { } name })
            {
                return (null, "", "", Refuse(400, $"'{field}', mapped to {role}, is not a field of '{layer.Definition.Name}'. Its fields are "
                    + string.Join(", ", described.Fields.Select(f => f.Name)) + "."));
            }

            actual[role] = name;
        }

        return (new LocatorDefinition(service.Folder, service.Name, request.Layer.Value, actual), layer.Definition.Name, service.QualifiedName, null);
    }

    /// <summary>
    /// Changes a locator's definition — its source layer and its field mapping — and its title, keeping its id, its URL,
    /// its sharing and its place in the portal's order, and rebuilds its index now (D-528). Its owner's or an
    /// administrator's; the same rule as making one decides what is accepted.
    /// </summary>
    private static async Task<IResult> UpdateLocatorAsync(
        HttpContext context, string id, LocatorRequest request, CatalogFallback catalog, ServiceContexts contexts, IDocumentStore documents,
        LocatorIndexes indexes, IAuditLog audit, CancellationToken cancellation)
    {
        ArgumentNullException.ThrowIfNull(request);

        (Document? document, LocatorDefinition? before, IResult? missing) =
            await LocatorOfAsync(context, id, documents, cancellation).ConfigureAwait(false);

        if (missing is not null || document is null || before is null)
        {
            return missing ?? Refuse(500, "The locator could not be read.");
        }

        RequestPrincipal current = context.Features.Get<RequestPrincipal>()!;

        if (!LayerAccess.MayManage(document.Owner, current.Principal, current.Authorization))
        {
            return Refuse(403, $"Only the locator's owner, {document.OwnerName}, or an administrator can change '{document.Title}'.");
        }

        (LocatorDefinition? definition, _, string serviceName, IResult? refused) =
            await LocatorDefinitionOfAsync(context, request, catalog, contexts, cancellation).ConfigureAwait(false);

        if (refused is not null || definition is null)
        {
            return refused ?? Results.Empty;
        }

        string title = string.IsNullOrWhiteSpace(request.Title) ? document.Title : request.Title.Trim();

        // The definition is the document's content, replaced as a file is; its kind stays a locator's.
        if (!await documents.ReplaceAsync(document.Id, SafeFileName(title) + ".json", Documents.LocatorKind, definition.ToJson(), cancellation)
                .ConfigureAwait(false))
        {
            return Refuse(404, "No locator by that id is visible to you.");
        }

        if (title != document.Title)
        {
            await documents.UpdateAsync(document.Id, title, document.Snippet, document.Sharing, cancellation).ConfigureAwait(false);
        }

        Document changed = await documents.FindAsync(document.Id, cancellation).ConfigureAwait(false) ?? document;

        // Built now, as when it was made, so the owner learns at once what the new mapping gave.
        (IndexGeocoder? index, int status, string? why) = await indexes.GetAsync(changed, definition, force: true, cancellation).ConfigureAwait(false);

        await AuditAsync(context, audit, "document.update", document.Id,
            Detail(new
            {
                kind = "locator",
                from = new { service = $"{before.Folder}/{before.Service}".TrimStart('/'), layer = before.Layer, fields = before.Fields },
                to = new { service = serviceName, layer = definition.Layer, fields = definition.Fields },
                points = index?.Index.Count,
            }),
            succeeded: true, cancellation).ConfigureAwait(false);

        return Results.Json(new
        {
            locator = LocatorSummary(context, changed, definition, indexes.StateOf(changed.Id)),
            warning = index is null ? why : null,
            status = index is null ? status : 200,
        });
    }

    private static async Task<(Document? Document, LocatorDefinition? Definition, IResult? Refused)> LocatorOfAsync(
        HttpContext context, string id, IDocumentStore documents, CancellationToken cancellation)
    {
        if (await GeocodeServerEndpoints.ReadableLocatorAsync(context, documents, id, cancellation).ConfigureAwait(false) is not { } document)
        {
            return (null, null, Refuse(404, "No locator by that id is visible to you."));
        }

        LocatorDefinition? definition = LocatorDefinition.Read(
            await documents.ContentAsync(document.Id, cancellation).ConfigureAwait(false), out string? why);

        return definition is null ? (null, null, Refuse(500, why!)) : (document, definition, null);
    }

    /// <summary>A locator: its definition and its index's state on this node.</summary>
    private static async Task<IResult> GetLocatorAsync(
        HttpContext context, string id, IDocumentStore documents, LocatorIndexes indexes, IGroupDirectory groups, CancellationToken cancellation)
    {
        (Document? document, LocatorDefinition? definition, IResult? refused) =
            await LocatorOfAsync(context, id, documents, cancellation).ConfigureAwait(false);

        if (refused is not null || document is null || definition is null)
        {
            return refused ?? Refuse(500, "The locator could not be read.");
        }

        RequestPrincipal current = context.Features.Get<RequestPrincipal>()!;

        // D-529: to whoever manages the locator, who its source layer is shared with, so Studio can say who the locator
        // answers that the layer does not. ADR-326 §3: a locator answers from its own index, so a reader of the locator
        // who cannot open the layer still finds its addresses one at a time — the owner's choice, said where it is made.
        if (!LayerAccess.MayManage(document.Owner, current.Principal, current.Authorization)
            || await indexes.LayerAsync(definition!, cancellation).ConfigureAwait(false) is not { Layer: { } layer })
        {
            return Results.Json(LocatorSummary(context, document, definition, indexes.StateOf(document.Id)));
        }

        // The groups by name, as the share dialog names the locator's — only to a reader who may manage the layer too;
        // to anyone else the layer's groups are counted, not named.
        bool managesLayer = LayerAccess.MayManage(layer.Owner, current.Principal, current.Authorization);
        List<string> names = [];

        if (managesLayer && layer.SharedWith.Length > 0)
        {
            HashSet<Guid> wanted = [.. layer.SharedWith];
            names = [.. (await groups.ListAsync(current.Principal.Id, all: true, cancellation).ConfigureAwait(false))
                .Where(g => wanted.Contains(g.Id)).Select(g => g.Name)];
        }

        return Results.Json(LocatorSummary(context, document, definition, indexes.StateOf(document.Id), new
        {
            sharing = ScopeWord(layer.Sharing),
            groups = names,
            groupsUnnamed = managesLayer ? 0 : layer.SharedWith.Length,

            // Whether this reader may change the layer's sharing, so Studio offers "Share the layer…" only to them.
            mayManage = managesLayer,
        }));
    }

    /// <summary>A scope in the words a document's sharing is written in (Studio's <c>MAP_SCOPES</c>).</summary>
    internal static string ScopeWord(SharingScope scope) => scope switch
    {
        SharingScope.Public => "public",
        SharingScope.AllOrganizations => "allorganizations",
        SharingScope.Organization => "organization",
        SharingScope.Group => "group",
        _ => "private",
    };

    /// <summary>Rebuilds a locator's index now and waits for it — its owner's or an administrator's (ADR-326 §5.3).</summary>
    private static async Task<IResult> RebuildLocatorAsync(
        HttpContext context, string id, IDocumentStore documents, LocatorIndexes indexes, CancellationToken cancellation)
    {
        (Document? document, LocatorDefinition? definition, IResult? refused) =
            await LocatorOfAsync(context, id, documents, cancellation).ConfigureAwait(false);

        if (refused is not null)
        {
            return refused;
        }

        RequestPrincipal current = context.Features.Get<RequestPrincipal>()!;

        if (!LayerAccess.MayManage(document!.Owner, current.Principal, current.Authorization))
        {
            return Refuse(403, $"Only the locator's owner, {document.OwnerName}, or an administrator can rebuild '{document.Title}'.");
        }

        (IndexGeocoder? index, int status, string? why) = await indexes.GetAsync(document, definition!, force: true, cancellation).ConfigureAwait(false);

        return index is null
            ? Refuse(status, why ?? "The index could not be built.")
            : Results.Json(LocatorSummary(context, document, definition, indexes.StateOf(document.Id)));
    }

    /// <summary>The portal's locator order, with what each entry is — ADR-326 §5.7.</summary>
    private static async Task LocatorOrderAsync(
        HttpContext context, IServerSettingStore settings, IDocumentStore documents, CancellationToken cancellation)
    {
        if (!await Authorize.RequireAsync(context, Privilege.AdminManageServer).ConfigureAwait(false))
        {
            return;
        }

        List<string> order = await GeocodeServerEndpoints.LocatorOrderAsync(settings, cancellation).ConfigureAwait(false)
            ?? [GeocodeServerEndpoints.PhotonEntry];
        bool photon = context.RequestServices.GetService<GeocoderSettings>() is not null;
        List<object> entries = [];

        foreach (string entry in order)
        {
            if (entry == GeocodeServerEndpoints.PhotonEntry)
            {
                entries.Add(new { id = entry, title = "Photon geocoder (OpenStreetMap)", available = photon });
            }
            else if (await documents.FindAsync(entry, cancellation).ConfigureAwait(false) is { } document && Documents.IsLocator(document.Kind))
            {
                entries.Add(new { id = entry, title = document.Title, available = true });
            }
        }

        // The locators not in the order, so an administrator can put one back.
        List<object> others = [];

        foreach (Document document in await documents.ListAsync(cancellation).ConfigureAwait(false))
        {
            if (Documents.IsLocator(document.Kind) && !order.Contains(document.Id))
            {
                others.Add(new { id = document.Id, title = document.Title, available = true });
            }
        }

        if (photon && !order.Contains(GeocodeServerEndpoints.PhotonEntry))
        {
            others.Add(new { id = GeocodeServerEndpoints.PhotonEntry, title = "Photon geocoder (OpenStreetMap)", available = true });
        }

        await Results.Json(new { order = entries, others }).ExecuteAsync(context).ConfigureAwait(false);
    }

    /// <summary>Sets the portal's locator order — ADR-326 §5.7. Every entry is <c>photon</c> or a locator's id.</summary>
    private static async Task SetLocatorOrderAsync(
        HttpContext context, LocatorOrderRequest request, IServerSettingStore settings, IDocumentStore documents, IAuditLog audit,
        CancellationToken cancellation)
    {
        ArgumentNullException.ThrowIfNull(request);

        if (!await Authorize.RequireAsync(context, Privilege.AdminManageServer).ConfigureAwait(false))
        {
            return;
        }

        List<string> order = [];

        foreach (string raw in request.Order ?? [])
        {
            string entry = raw.Trim().ToLowerInvariant();

            if (entry != GeocodeServerEndpoints.PhotonEntry
                && (!WebMaps.IsId(entry) || await documents.FindAsync(entry, cancellation).ConfigureAwait(false) is not { } document
                    || !Documents.IsLocator(document.Kind)))
            {
                await Refuse(context, 400, $"'{raw}' is neither 'photon' nor a locator's id.").ConfigureAwait(false);
                return;
            }

            if (!order.Contains(entry))
            {
                order.Add(entry);
            }
        }

        RequestPrincipal current = context.Features.Get<RequestPrincipal>()!;
        StoredSetting? before = await settings.WriteAsync(
            GeocodeServerEndpoints.LocatorOrderSetting, JsonSerializer.Serialize(order), current.Principal.Id, cancellation).ConfigureAwait(false);
        await AuditAsync(context, audit, "server.settings", GeocodeServerEndpoints.LocatorOrderSetting,
            Detail(new { from = before?.Value, to = order }), succeeded: true, cancellation).ConfigureAwait(false);
        await Results.Json(new { order }).ExecuteAsync(context).ConfigureAwait(false);
    }
}
