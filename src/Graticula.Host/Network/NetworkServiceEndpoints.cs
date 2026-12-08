using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;
using Graticula.Features;
using Graticula.Geometries;
using Graticula.Platform.Admin;
using Graticula.Platform.Catalog;
using Graticula.Platform.Identity;
using Graticula.Platform.Postgres;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.DependencyInjection;

namespace Graticula.Host.Network;

/// <summary>
/// Publishing and managing network analysis services — ADR-322 §5.3 — and the organisation's choice of the one
/// <c>portals/self</c> names (§5.8).
/// </summary>
/// <remarks>
/// <b>Publishing builds the network once and answers what it found</b> — edges, junctions, connected parts, rows skipped
/// — so a layer that will not route is known before anybody asks it a question; a layer that cannot be built is refused
/// and nothing is stored.
/// </remarks>
internal static partial class NetworkServiceEndpoints
{
    /// <summary>The setting's name in the organisation's store — ADR-322 §5.8.</summary>
    internal const string Setting = "network_service";

    /// <summary>Maps the routes.</summary>
    public static void Map(WebApplication app)
    {
        ArgumentNullException.ThrowIfNull(app);
        app.MapPost("/content/network-services", PublishAsync);
        app.MapGet("/content/network-services", ListAsync);
        app.MapGet("/content/network-services/layers", LayersAsync);
        app.MapGet("/content/network-services/layers/{id}", LayerFieldsAsync);
        app.MapPut("/content/network-services/{name}/sharing", ShareAsync);
        app.MapPost("/content/network-services/{name}/rebuild", RebuildAsync);
        app.MapDelete("/content/network-services/{name}", DeleteAsync);
        app.MapGet("/admin/settings/network-service", ChosenAsync);
        app.MapPut("/admin/settings/network-service", ChooseAsync);
    }

    /// <summary>
    /// The entries <c>portals/self</c> adds to <c>helperServices</c> — <c>route</c>, <c>closestFacility</c>,
    /// <c>serviceArea</c> — for the chosen network service, or none when none is chosen or this caller may not read it.
    /// </summary>
    internal static async Task<IReadOnlyList<(string Key, object Entry)>> PortalEntriesAsync(
        HttpContext context, RequestPrincipal current, string origin, CancellationToken cancellation)
    {
        try
        {
            IServerSettingStore settings = context.RequestServices.GetRequiredService<IServerSettingStore>();

            if ((await settings.ReadAsync(Setting, cancellation).ConfigureAwait(false))?.Value is not { Length: > 0 } chosen)
            {
                return [];
            }

            // ADR-323: the operator's Valhalla, named by the same setting.
            if (chosen == Routing.RoutingSettings.SettingValue)
            {
                return context.RequestServices.GetService<Routing.RoutingSettings>() is { } routing
                    && Routing.RoutingNaServerEndpoints.Allowed(routing, current)
                    ? Routing.RoutingNaServerEndpoints.PortalEntries(origin)
                    : [];
            }

            if (context.RequestServices.GetService<INetworkServiceStore>() is not { } store
                || await store.FindByNameAsync(chosen, cancellation).ConfigureAwait(false) is not { } service
                || !NaServerEndpoints.MayRead(service, current))
            {
                return [];
            }

            return
            [
                ("route", new { url = NaServerEndpoints.Url(origin, service.Name, NaServerEndpoints.RouteLayer) }),
                ("closestFacility", new { url = NaServerEndpoints.Url(origin, service.Name, NaServerEndpoints.ClosestFacilityLayer) }),
                ("serviceArea", new { url = NaServerEndpoints.Url(origin, service.Name, NaServerEndpoints.ServiceAreaLayer) }),
            ];
        }
        catch (System.Data.Common.DbException)
        {
            // The store unreachable: no routing entries, as before one was chosen.
            return [];
        }
    }

    /// <summary>Whether the services directory has the Network folder: when the organisation holds a network service.</summary>
    internal static async Task<IReadOnlyList<NetworkService>> VisibleAsync(HttpContext context, RequestPrincipal current, CancellationToken cancellation)
    {
        if (context.RequestServices.GetService<INetworkServiceStore>() is not { } store)
        {
            return [];
        }

        try
        {
            return [.. (await store.ListAsync(cancellation).ConfigureAwait(false)).Where(s => NaServerEndpoints.MayRead(s, current))];
        }
        catch (System.Data.Common.DbException)
        {
            return [];
        }
    }

    // ------------------------------------------------------------------ publishing

    private static async Task PublishAsync(
        HttpContext context, INetworkServiceStore store, PostgresLayerCatalog catalog, ServiceContexts contexts, NetworkGraphs graphs,
        IAuditLog audit, CancellationToken cancellation)
    {
        if (!await Authorize.RequireAsync(context, Privilege.ContentPublishFeatures).ConfigureAwait(false))
        {
            return;
        }

        RequestPrincipal current = context.Features.Get<RequestPrincipal>()!;
        JsonObject? sent;

        try
        {
            sent = await JsonNode.ParseAsync(context.Request.Body, cancellationToken: cancellation).ConfigureAwait(false) as JsonObject;
        }
        catch (System.Text.Json.JsonException)
        {
            sent = null;
        }

        if (sent is null)
        {
            await Refuse(context, 400, "Send a JSON object: name, title, layer (its id or its FeatureServer layer address) and mapping.").ConfigureAwait(false);
            return;
        }

        string name = Text(sent["name"]) ?? string.Empty;

        if (!ServiceName().IsMatch(name))
        {
            await Refuse(context, 400, $"'{name}' cannot name a network service: letters, digits, _ and -, up to 40, starting with a letter or digit.").ConfigureAwait(false);
            return;
        }

        if (await store.FindByNameAsync(name, cancellation).ConfigureAwait(false) is not null)
        {
            await Refuse(context, 409, $"A network service named '{name}' already exists. Choose another name.").ConfigureAwait(false);
            return;
        }

        if (await LayerOfAsync(Text(sent["layer"]), catalog, cancellation).ConfigureAwait(false) is not { } layer || !MayReadLayer(layer, current))
        {
            await Refuse(context, 400, $"'{Text(sent["layer"])}' is not a line layer you can read. Name it by its id or its FeatureServer layer address.").ConfigureAwait(false);
            return;
        }

        if (layer.GeometryType is not (GeometryKind.LineString or GeometryKind.MultiLineString))
        {
            await Refuse(context, 400, $"'{layer.ServiceName}' layer {layer.LayerIndex} is not a line layer; a network is built from lines.").ConfigureAwait(false);
            return;
        }

        (_, LayerDescription described) = await contexts.GetAsync(layer, cancellation).ConfigureAwait(false);

        if (NetworkMapping.TryParse(sent["mapping"] as JsonObject, Fields(described), out NetworkMapping? mapping) is { } bad)
        {
            await Refuse(context, 400, bad).ConfigureAwait(false);
            return;
        }

        string title = Text(sent["title"]) ?? name;
        NetworkService draft = new(Guid.NewGuid().ToString("N"), name, title, current.Principal.Id, current.QualifiedName,
            SharingScope.Private, layer.Id, mapping!.ToJson(), DateTimeOffset.UtcNow);
        BuiltNetwork built;

        try
        {
            built = await graphs.BuildAsync(draft, layer, cancellation).ConfigureAwait(false);
        }
        catch (NetworkBuildException e)
        {
            await Refuse(context, 400, e.Message).ConfigureAwait(false);
            return;
        }

        if (built.Network.EdgeCount == 0)
        {
            await Refuse(context, 400, "The layer has no lines to build a network from.").ConfigureAwait(false);
            return;
        }

        NetworkService made = await store.CreateAsync(name, title, current.Principal.Id, layer.Id, draft.Mapping, cancellation).ConfigureAwait(false);
        graphs.Seed(made.Id, built);

        await AdminEndpoints.AuditAsync(context, audit, "network.publish", name,
            AdminEndpoints.Detail(new { id = made.Id, layer = layer.Id, edges = built.Network.EdgeCount }), succeeded: true, cancellation)
            .ConfigureAwait(false);

        JsonObject answer = Describe(context, made, layer, current);
        answer["report"] = Report(built);
        await Results.Json(answer, statusCode: StatusCodes.Status201Created).ExecuteAsync(context).ConfigureAwait(false);
    }

    private static async Task ListAsync(
        HttpContext context, INetworkServiceStore store, PostgresLayerCatalog catalog, IServerSettingStore settings, CancellationToken cancellation)
    {
        RequestPrincipal current = context.Features.Get<RequestPrincipal>()!;
        IReadOnlyList<NetworkService> all = await store.ListAsync(cancellation).ConfigureAwait(false);
        JsonArray services = [];

        foreach (NetworkService service in all.Where(s => NaServerEndpoints.MayRead(s, current)))
        {
            services.Add(Describe(context, service, await catalog.FindByIdAsync(service.LayerId, cancellation).ConfigureAwait(false), current));
        }

        string? chosen = (await settings.ReadAsync(Setting, cancellation).ConfigureAwait(false))?.Value;

        await Results.Json(new JsonObject
        {
            ["services"] = services,
            ["mayPublish"] = current.Authorization.Allows(Privilege.ContentPublishFeatures),
            ["mayChoose"] = current.Authorization.Allows(Privilege.AdminManageServer),
            ["chosen"] = chosen,

            // ADR-323: the operator's Valhalla, when configured and this caller may use it, choosable by the same setting.
            ["routing"] = context.RequestServices.GetService<Routing.RoutingSettings>() is { } routing
                && Routing.RoutingNaServerEndpoints.Allowed(routing, current)
                ? new JsonObject
                {
                    ["name"] = Routing.RoutingSettings.SettingValue,
                    ["title"] = $"Valhalla routing ({routing.Costing})",
                    ["sharing"] = routing.Sharing.ToString().ToLowerInvariant(),
                    ["url"] = $"{TileFaces.Origin(context)}{Routing.RoutingSettings.Path}",
                }
                : null,
        }).ExecuteAsync(context).ConfigureAwait(false);
    }

    private static async Task LayersAsync(HttpContext context, PostgresLayerCatalog catalog, CancellationToken cancellation)
    {
        RequestPrincipal current = context.Features.Get<RequestPrincipal>()!;
        IReadOnlyList<PublishedLayer> all = await catalog.ListAsync(cancellation).ConfigureAwait(false);
        string origin = TileFaces.Origin(context);

        await Results.Json(new
        {
            layers = all
                .Where(l => l.GeometryType is GeometryKind.LineString or GeometryKind.MultiLineString && MayReadLayer(l, current))
                .OrderBy(l => l.ServiceName, StringComparer.OrdinalIgnoreCase).ThenBy(l => l.LayerIndex)
                .Select(l => new
                {
                    id = l.Id.ToString("N"),
                    title = l.Title ?? l.Definition.Name,
                    service = l.ServiceName,
                    folder = l.Folder,
                    index = l.LayerIndex,
                    hosted = l.Definition.IsHosted,
                    url = LayerUrl(origin, l),
                }),
        }).ExecuteAsync(context).ConfigureAwait(false);
    }

    private static async Task LayerFieldsAsync(
        HttpContext context, string id, PostgresLayerCatalog catalog, ServiceContexts contexts, CancellationToken cancellation)
    {
        RequestPrincipal current = context.Features.Get<RequestPrincipal>()!;

        if (await LayerOfAsync(id, catalog, cancellation).ConfigureAwait(false) is not { } layer || !MayReadLayer(layer, current))
        {
            await Refuse(context, 404, "No such line layer is visible to you.").ConfigureAwait(false);
            return;
        }

        (_, LayerDescription described) = await contexts.GetAsync(layer, cancellation).ConfigureAwait(false);

        await Results.Json(new
        {
            id = layer.Id.ToString("N"),
            fields = described.Fields.Select(f => new { name = f.Name, alias = f.Label, type = f.Type.ToString(), numeric = Numeric(f.Type) }),
        }).ExecuteAsync(context).ConfigureAwait(false);
    }

    private static async Task ShareAsync(
        HttpContext context, string name, INetworkServiceStore store, IAuditLog audit, CancellationToken cancellation)
    {
        if (await ManagedAsync(context, name, store, cancellation).ConfigureAwait(false) is not { } service)
        {
            return;
        }

        JsonObject? sent = await JsonNode.ParseAsync(context.Request.Body, cancellationToken: cancellation).ConfigureAwait(false) as JsonObject;
        SharingScope? sharing = Text(sent?["sharing"])?.ToLowerInvariant() switch
        {
            "private" => SharingScope.Private,
            "group" or "shared" => SharingScope.Group,
            "organization" or "org" => SharingScope.Organization,
            "allorganizations" => SharingScope.AllOrganizations,
            "public" => SharingScope.Public,
            _ => null,
        };

        if (sharing is null)
        {
            await Refuse(context, 400, "sharing is private, group, organization, allorganizations or public.").ConfigureAwait(false);
            return;
        }

        RequestPrincipal current = context.Features.Get<RequestPrincipal>()!;
        Privilege? needed = sharing switch
        {
            SharingScope.Organization => Privilege.SharingShareToOrganization,
            SharingScope.AllOrganizations => Privilege.SharingShareToAllOrganizations,
            SharingScope.Public => Privilege.SharingShareToPublic,
            _ => null,
        };

        if (needed is { } privilege && !current.Authorization.Allows(privilege))
        {
            await Refuse(context, 403, $"Your role may not share this widely ({Roles.NameOf(privilege)}).").ConfigureAwait(false);
            return;
        }

        await store.ShareAsync(service.Id, sharing.Value, cancellation).ConfigureAwait(false);
        await AdminEndpoints.AuditAsync(context, audit, "network.share", name, AdminEndpoints.Detail(new { sharing = Text(sent?["sharing"]) }),
            succeeded: true, cancellation).ConfigureAwait(false);
        await Results.Json(new { name, sharing = Text(sent?["sharing"])!.ToLowerInvariant() }).ExecuteAsync(context).ConfigureAwait(false);
    }

    private static async Task RebuildAsync(
        HttpContext context, string name, INetworkServiceStore store, PostgresLayerCatalog catalog, NetworkGraphs graphs, CancellationToken cancellation)
    {
        if (await ManagedAsync(context, name, store, cancellation).ConfigureAwait(false) is not { } service)
        {
            return;
        }

        if (await catalog.FindByIdAsync(service.LayerId, cancellation).ConfigureAwait(false) is not { } layer)
        {
            await Refuse(context, 404, "The layer this network service was built from is gone.").ConfigureAwait(false);
            return;
        }

        try
        {
            BuiltNetwork built = await graphs.GetAsync(service, layer, force: true, cancellation).ConfigureAwait(false);
            await Results.Json(new JsonObject { ["name"] = service.Name, ["report"] = Report(built) }).ExecuteAsync(context).ConfigureAwait(false);
        }
        catch (NetworkBuildException e)
        {
            await Refuse(context, 409, e.Message).ConfigureAwait(false);
        }
    }

    private static async Task DeleteAsync(
        HttpContext context, string name, INetworkServiceStore store, NetworkGraphs graphs, IAuditLog audit, RecycleBinService recycle,
        CancellationToken cancellation)
    {
        if (await ManagedAsync(context, name, store, cancellation).ConfigureAwait(false) is not { } service)
        {
            return;
        }

        RequestPrincipal current = context.Features.Get<RequestPrincipal>()!;
        Guid id = Guid.Parse(service.Id);
        (Guid? entry, string? refused) = await recycle.RecycleRowsAsync(
            "item", id, id, "network service", service.Title, service.Owner, current.Principal.Id, cancellation).ConfigureAwait(false);
        bool gone = entry is not null;

        await AdminEndpoints.AuditAsync(context, audit, "network.delete", name,
            AdminEndpoints.Detail(new { id = service.Id, recycled = entry }), succeeded: gone, cancellation).ConfigureAwait(false);

        if (!gone)
        {
            await Refuse(context, 409, refused ?? "It could not be set aside, and nothing was deleted.").ConfigureAwait(false);
            return;
        }

        graphs.Forget(service.Id);
        await Results.Json(new { name, deleted = true, recycled = entry, until = DateTimeOffset.UtcNow + recycle.Retention })
            .ExecuteAsync(context).ConfigureAwait(false);
    }

    // ------------------------------------------------------------------ the organisation's choice

    private static async Task ChosenAsync(HttpContext context, IServerSettingStore settings, CancellationToken cancellation)
    {
        if (!await Authorize.RequireAsync(context, Privilege.AdminManageServer).ConfigureAwait(false))
        {
            return;
        }

        StoredSetting? stored = await settings.ReadAsync(Setting, cancellation).ConfigureAwait(false);
        await Results.Json(new { name = stored?.Value, changedAt = stored?.ChangedAt }).ExecuteAsync(context).ConfigureAwait(false);
    }

    private static async Task ChooseAsync(
        HttpContext context, IServerSettingStore settings, INetworkServiceStore store, IAuditLog audit, CancellationToken cancellation)
    {
        if (!await Authorize.RequireAsync(context, Privilege.AdminManageServer).ConfigureAwait(false))
        {
            return;
        }

        JsonObject? sent = await JsonNode.ParseAsync(context.Request.Body, cancellationToken: cancellation).ConfigureAwait(false) as JsonObject;
        string? name = Text(sent?["name"]);

        bool valhalla = name == Routing.RoutingSettings.SettingValue && context.RequestServices.GetService<Routing.RoutingSettings>() is not null;

        if (name is not null && !valhalla && await store.FindByNameAsync(name, cancellation).ConfigureAwait(false) is not { } found)
        {
            await Refuse(context, 400, $"No network service named '{name}'.").ConfigureAwait(false);
            return;
        }

        RequestPrincipal current = context.Features.Get<RequestPrincipal>()!;
        StoredSetting? before = await settings.WriteAsync(Setting, name, current.Principal.Id, cancellation).ConfigureAwait(false);
        await AdminEndpoints.AuditAsync(context, audit, "server.settings", Setting,
            AdminEndpoints.Detail(new { from = before?.Value, to = name }), succeeded: true, cancellation).ConfigureAwait(false);
        await Results.Json(new
        {
            name,
            note = name is null
                ? "The portal names no routing service."
                : $"The portal names '{name}' to its clients for routes, service areas and closest facilities, to whoever may read it.",
        }).ExecuteAsync(context).ConfigureAwait(false);
    }

    // ------------------------------------------------------------------ helpers

    private static async Task<NetworkService?> ManagedAsync(HttpContext context, string name, INetworkServiceStore store, CancellationToken cancellation)
    {
        RequestPrincipal current = context.Features.Get<RequestPrincipal>()!;
        NetworkService? service = await store.FindByNameAsync(name, cancellation).ConfigureAwait(false);

        if (service is null || !NaServerEndpoints.MayRead(service, current))
        {
            await Refuse(context, 404, $"No network service '{name}' is visible to you.").ConfigureAwait(false);
            return null;
        }

        if (service.Owner != current.Principal.Id && !current.Authorization.Allows(Privilege.AdminManageAllContent))
        {
            await Refuse(context, 403, $"'{name}' is not yours to change.").ConfigureAwait(false);
            return null;
        }

        return service;
    }

    private static JsonObject Describe(HttpContext context, NetworkService service, PublishedLayer? layer, RequestPrincipal current)
    {
        string origin = TileFaces.Origin(context);

        return new JsonObject
        {
            ["id"] = service.Id,
            ["name"] = service.Name,
            ["title"] = service.Title,
            ["owner"] = service.OwnerName,
            ["sharing"] = service.Sharing.ToString().ToLowerInvariant(),
            ["mine"] = service.Owner == current.Principal.Id,
            ["mayChange"] = service.Owner == current.Principal.Id || current.Authorization.Allows(Privilege.AdminManageAllContent),
            ["url"] = $"{origin}/rest/services/{NaServerEndpoints.Folder}/{service.Name}/NAServer",
            ["layer"] = layer is null ? null : new JsonObject
            {
                ["id"] = layer.Id.ToString("N"),
                ["title"] = layer.Title ?? layer.Definition.Name,
                ["url"] = LayerUrl(origin, layer),
            },
            ["mapping"] = NetworkMapping.Read(service.Mapping).ToNode(),
            ["created"] = service.Created.ToUnixTimeMilliseconds(),
        };
    }

    private static JsonObject Report(BuiltNetwork built) => new()
    {
        ["edges"] = built.Network.Report.Edges,
        ["junctions"] = built.Network.Report.Junctions,
        ["parts"] = built.Network.Report.Parts,
        ["largestPart"] = built.Network.Report.LargestPart,
        ["skippedNoShape"] = built.Network.Report.SkippedNoShape,
        ["noTime"] = built.Network.Report.NoTime,
        ["unknownOneWay"] = built.UnknownOneWay,
        ["hasTime"] = built.Network.HasTime,
        ["milliseconds"] = built.Network.Report.Milliseconds,
    };

    private static async Task<PublishedLayer?> LayerOfAsync(string? reference, PostgresLayerCatalog catalog, CancellationToken cancellation)
    {
        if (string.IsNullOrWhiteSpace(reference))
        {
            return null;
        }

        if (Guid.TryParse(reference, out Guid id))
        {
            return await catalog.FindByIdAsync(id, cancellation).ConfigureAwait(false);
        }

        // .../rest/services/[folder/]service/FeatureServer/index
        Match match = LayerAddress().Match(reference);

        if (!match.Success)
        {
            return null;
        }

        string[] path = match.Groups["path"].Value.Split('/', StringSplitOptions.RemoveEmptyEntries);
        int index = int.Parse(match.Groups["index"].Value, System.Globalization.CultureInfo.InvariantCulture);
        string service = path[^1];
        string? folder = path.Length > 1 ? path[^2] : null;
        IReadOnlyList<PublishedLayer> all = await catalog.ListAsync(cancellation).ConfigureAwait(false);

        return all.FirstOrDefault(l => l.LayerIndex == index
            && string.Equals(l.ServiceName, service, StringComparison.OrdinalIgnoreCase)
            && string.Equals(l.Folder ?? string.Empty, folder ?? string.Empty, StringComparison.OrdinalIgnoreCase));
    }

    private static string LayerUrl(string origin, PublishedLayer layer) =>
        $"{origin}/rest/services/{(layer.Folder is { Length: > 0 } f ? f + "/" : string.Empty)}{layer.ServiceName}/FeatureServer/{layer.LayerIndex}";

    private static bool MayReadLayer(PublishedLayer layer, RequestPrincipal current) =>
        LayerAccess.Evaluate(layer.Sharing, layer.Owner, current.Principal, current.Authorization, layer.SharedWith).IsAllowed();

    private static Dictionary<string, bool> Fields(LayerDescription described) =>
        described.Fields.ToDictionary(f => f.Name, f => Numeric(f.Type), StringComparer.OrdinalIgnoreCase);

    private static bool Numeric(FieldType type) =>
        type is FieldType.SmallInteger or FieldType.Integer or FieldType.BigInteger or FieldType.Single or FieldType.Double;

    private static string? Text(JsonNode? node) =>
        node is JsonValue v && v.TryGetValue(out string? s) && !string.IsNullOrWhiteSpace(s) ? s.Trim() : null;

    private static Task Refuse(HttpContext context, int code, string message) => AnalysisEndpoints.RefuseAsync(context, code, message);

    [GeneratedRegex("^[A-Za-z0-9][A-Za-z0-9_-]{0,39}$")]
    private static partial Regex ServiceName();

    [GeneratedRegex(@"/rest/services/(?<path>.+?)/FeatureServer/(?<index>\d+)/?$", RegexOptions.IgnoreCase)]
    private static partial Regex LayerAddress();
}
