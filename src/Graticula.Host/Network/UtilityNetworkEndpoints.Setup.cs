using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Threading;
using System.Threading.Tasks;
using Graticula.Api.ArcGis;
using Graticula.Cartography;
using Graticula.Features;
using Graticula.Geometries;
using Graticula.Network.Utility;
using Graticula.Platform.Admin;
using Graticula.Platform.Catalog;
using Graticula.Platform.Identity;
using Graticula.Platform.Postgres;
using Graticula.Providers.PostGis;
using Graticula.Tiles;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.DependencyInjection;
using Npgsql;

namespace Graticula.Host.Network;

/// <summary>What a set-up sends: a description of ours, or an ArcGIS data element with its rules.</summary>
/// <param name="Definition">Ours.</param>
/// <param name="DataElement">The <c>dataElement</c> of an ArcGIS utility network layer.</param>
/// <param name="Rules">The rows of its rules table.</param>
/// <param name="Layers">Which layer here one of its layer ids is; the same number when it is not named.</param>
/// <param name="Tolerance">How near two ends are one place, for a data element, which does not say.</param>
internal sealed record NetworkSetupRequest(
    JsonElement? Definition, JsonElement? DataElement, IReadOnlyList<JsonElement>? Rules, IReadOnlyDictionary<string, int>? Layers, double? Tolerance);

internal static partial class UtilityNetworkEndpoints
{
    private static readonly (NetworkAttributeUsage Usage, string Name, bool Whole)[] SystemAttributes =
    [
        (NetworkAttributeUsage.SourceId, "Source ID", true), (NetworkAttributeUsage.TerminalId, "Terminal ID", true),
        (NetworkAttributeUsage.AssetGroup, "Asset group", true), (NetworkAttributeUsage.AssetType, "Asset type", true),
        (NetworkAttributeUsage.IsSubnetworkController, "Is subnetwork controller", true), (NetworkAttributeUsage.TierRank, "Tier rank", true),
        (NetworkAttributeUsage.TierName, "Tier name", true), (NetworkAttributeUsage.ShapeLength, "Shape length", false),
        (NetworkAttributeUsage.PositionFrom, "Position from", false), (NetworkAttributeUsage.PositionTo, "Position to", false),
        (NetworkAttributeUsage.FlowDirection, "Flow direction", true),
    ];

    private static readonly (string Name, string Type, int Length)[] AssociationFields =
    [
        ("fromnetworksourceid", "Integer", 0), ("fromglobalid", "GUID", 0), ("fromterminalid", "Integer", 0), ("tonetworksourceid", "Integer", 0),
        ("toglobalid", "GUID", 0), ("toterminalid", "Integer", 0), ("associationtype", "Integer", 0), ("iscontentvisible", "SmallInteger", 0),
        ("percentalong", "Double", 0), ("status", "Integer", 0), ("errorcode", "Integer", 0), ("errormessage", "String", 512), ("creationdate", "Date", 0),
        ("creator", "String", 255), ("lastupdate", "Date", 0), ("updatedby", "String", 255),
    ];

    private static readonly (string Name, string Type, int Length)[] SubnetworkFields =
    [
        ("subnetworkcontrollername", "String", 64), ("tierrank", "Integer", 0), ("tiername", "String", 64), ("tiertopologytype", "SmallInteger", 0),
        ("featureglobalid", "GUID", 0), ("featureassetgroup", "String", 128), ("featureassettype", "String", 128), ("featuresourceid", "Integer", 0),
        ("featureterminalid", "Integer", 0), ("lastupdatesubnetwork", "Date", 0), ("lastackexportsubnetwork", "Date", 0), ("domainnetworkname", "String", 128),
        ("isdirty", "SmallInteger", 0), ("isdeleted", "SmallInteger", 0), ("subnetlineglobalid", "GUID", 0), ("description", "String", 512),
        ("notes", "String", 512), ("subnetworkname", "String", 64), ("creationdate", "Date", 0),
    ];

    private static readonly (string Name, string Type, int Length)[] DirtyFields =
    [
        ("isretired", "SmallInteger", 0), ("status", "Integer", 0), ("sourceid", "Integer", 0), ("guid", "GUID", 0), ("creationdate", "Date", 0),
        ("errorcode", "Integer", 0), ("errormessage", "String", 512),
    ];

    private static readonly (string Name, string Type, int Length)[] RuleFields =
    [
        ("ruletype", "Integer", 0),
        .. ((string[])["from", "to", "via"]).SelectMany(s => ((string[])["networksourceid", "assetgroup", "assettype", "terminalid"])
            .Select(f => (s + f, "Integer", 0))),
    ];

    private static readonly (string Name, string Type, int Length)[] SubnetLineFields =
    [
        ("subnetworkname", "String", 64), ("tiername", "Integer", 0), ("tierrank", "Integer", 0), ("lastupdatesubnetwork", "Date", 0),
        ("isdirty", "SmallInteger", 0),
    ];

    /// <summary>Maps the owner's set-up: <c>/admin/services/{name}/network</c>.</summary>
    /// <param name="app">The application.</param>
    public static void MapAdmin(WebApplication app)
    {
        ArgumentNullException.ThrowIfNull(app);
        app.MapGet("/admin/services/{name}/network", ReadSetupAsync);
        app.MapPost("/admin/services/{name}/network", SetUpAsync);
        app.MapDelete("/admin/services/{name}/network", TakeDownAsync);
    }

    private static Task SayAsync(HttpContext context, int status, string message) =>
        Results.Json(new { error = new { code = status, message, details = Array.Empty<string>() } }, statusCode: status).ExecuteAsync(context);

    private static async Task<PublishedService?> OwnedAsync(
        HttpContext context, string name, string? folder, string does, PostgresLayerCatalog layers, CancellationToken cancellation)
    {
        string? at = string.IsNullOrWhiteSpace(folder) ? null : folder.Trim();
        return await Authorize.RequireAsync(context, Privilege.ContentPublishFeatures).ConfigureAwait(false)
            && await AdminEndpoints.ManagesServiceAsync(context, layers, at, name, does, cancellation).ConfigureAwait(false)
                ? await layers.FindServiceAsync(at, name, cancellation).ConfigureAwait(false) : null;
    }

    private static async Task ReadSetupAsync(
        HttpContext context, string name, string? folder, PostgresLayerCatalog layers, UtilityNetworks networks, CancellationToken cancellation)
    {
        if (await OwnedAsync(context, name, folder, "see the network of", layers, cancellation).ConfigureAwait(false) is not { } service)
        {
            return;
        }

        (UtilityDefinition Definition, DateTimeOffset ChangedAt)? found = await networks.FindAsync(service.Id, cancellation).ConfigureAwait(false);
        SpatialUnit unit = await UnitAsync(context, service, cancellation).ConfigureAwait(false);
        await Results.Json(new JsonObject
        {
            ["name"] = service.Name, ["folder"] = service.Folder, ["refusal"] = found is null ? Refusal(service) : null,
            ["definition"] = found is { } f ? JsonNode.Parse(f.Definition.Write()) : null,
            ["changedAt"] = found?.ChangedAt.ToUnixTimeMilliseconds(),
            ["unit"] = new JsonObject { ["name"] = unit.Name, ["metres"] = unit.Metres, ["tolerance"] = unit.Millimetre },
        }).ExecuteAsync(context).ConfigureAwait(false);
    }

    /// <summary>The unit of the layers' coordinate system.</summary>
    private static Task<SpatialUnit> UnitAsync(HttpContext context, PublishedService service, CancellationToken cancellation) =>
        SpatialUnits.OfAsync(context.RequestServices.GetRequiredKeyedService<NpgsqlDataSource>(Program.DatastorePool),
            service.LayersAndTables.FirstOrDefault(l => !l.IsTable)?.Definition.Srid ?? 0, cancellation);

    private static string? Refusal(PublishedService service) =>
        service.ViewOf is not null ? "A view has no network of its own. Set it up on the service the view shows."
        : service.LayersAndTables.Any(l => !l.Definition.IsHosted) ? "A network is kept in a hosted feature service. This one shows registered data."
        : service.LayersAndTables.Count == 0 ? "The service has no layers yet. Add the lines and devices first."
        : service.BranchVersionedAt is not null ? "The network's own layers are added to the service, which its versions do not allow. Turn versions off, set up the network, and turn them on again."
        : null;

    private static async Task TakeDownAsync(
        HttpContext context, string name, string? folder, PostgresLayerCatalog layers, UtilityNetworks networks, IAuditLog audit,
        CancellationToken cancellation)
    {
        if (await OwnedAsync(context, name, folder, "remove the network of", layers, cancellation).ConfigureAwait(false) is not { } service)
        {
            return;
        }

        bool there = await networks.FindAsync(service.Id, cancellation).ConfigureAwait(false) is not null;
        await networks.DeleteAsync(service.Id, cancellation).ConfigureAwait(false);
        await AdminEndpoints.AuditAsync(context, audit, "service.network.delete", service.Name,
            AdminEndpoints.Detail(new { folder = service.Folder, there }), succeeded: true, cancellation).ConfigureAwait(false);
        await Results.Json(new { name = service.Name, removed = there }).ExecuteAsync(context).ConfigureAwait(false);
    }

    private static async Task SetUpAsync(
        HttpContext context, string name, string? folder, NetworkSetupRequest request, PostgresLayerCatalog layers, UtilityNetworks networks,
        ServiceContexts contexts, IAuditLog audit, CancellationToken cancellation)
    {
        if (await OwnedAsync(context, name, folder, "set up a network in", layers, cancellation).ConfigureAwait(false) is not { } service)
        {
            return;
        }

        UtilityDefinition definition;

        try
        {
            definition = Read(request, service);

            // A description that says no distance gets a millimetre in the layers' own unit.
            if (request.Tolerance is null && (request.Definition is not { ValueKind: JsonValueKind.Object } said || !said.TryGetProperty("tolerance", out _)))
            {
                definition = definition with { Tolerance = (await UnitAsync(context, service, cancellation).ConfigureAwait(false)).Millimetre };
            }
        }
        catch (Exception e) when (e is JsonException or NotSupportedException or InvalidOperationException or FormatException)
        {
            await SayAsync(context, 400, $"The description of the network could not be read: {e.Message}").ConfigureAwait(false);
            return;
        }

        if (request.Definition is null)
        {
            definition = await PrunedAsync(service, definition, contexts, cancellation).ConfigureAwait(false);
        }

        UtilityDefinition? before = (await networks.FindAsync(service.Id, cancellation).ConfigureAwait(false))?.Definition;
        definition = Completed(definition, before);

        // What the server makes itself is made once; a changed description needs none of it again.
        bool makes = Wanted(service, definition).Any(w => w.LayerId is null);

        if (before is null && await Service<ParcelFabrics>(context).FindAsync(service.Id, cancellation).ConfigureAwait(false) is not null)
        {
            await SayAsync(context, 409, "This service has a parcel fabric. A network is set up in a service of its own.").ConfigureAwait(false);
            return;
        }

        if (before is null && await LinearReferencingEndpoints.HasAsync(context, service.Id, cancellation).ConfigureAwait(false))
        {
            await SayAsync(context, 409, "This service has a linear referencing system. A network is set up in a service of its own.").ConfigureAwait(false);
            return;
        }

        if ((before is null || makes ? Refusal(service) : null) is { } refusal)
        {
            await SayAsync(context, 409, refusal).ConfigureAwait(false);
            return;
        }

        if (await WrongAsync(service, definition, contexts, cancellation).ConfigureAwait(false) is { } wrong)
        {
            await SayAsync(context, 400, wrong).ConfigureAwait(false);
            return;
        }

        if (await PrepareLayersAsync(context, service, definition, contexts, cancellation).ConfigureAwait(false) is { } failed)
        {
            await SayAsync(context, failed.Status, failed.Message).ConfigureAwait(false);
            return;
        }

        (UtilityDefinition made, (int Status, string Message)? stopped) =
            await MakeAsync(context, service, definition, layers, cancellation).ConfigureAwait(false);

        if (stopped is { } why)
        {
            await SayAsync(context, why.Status, why.Message).ConfigureAwait(false);
            return;
        }

        await networks.SaveAsync(service.Id, made, cancellation).ConfigureAwait(false);
        PublishedService now = await layers.FindServiceAsync(service.Folder, service.Name, cancellation).ConfigureAwait(false) ?? service;
        await networks.WriteRulesAsync(new NetworkInVersion(now, now.Id, made, DateTimeOffset.UtcNow), cancellation).ConfigureAwait(false);
        await networks.Store.NoteAsync(service.Id, service.Id, new UtilityMoment("definitionModification", DateTimeOffset.UtcNow, 0), cancellation)
            .ConfigureAwait(false);
        await AdminEndpoints.AuditAsync(context, audit, "service.network", service.Name,
            AdminEndpoints.Detail(new { folder = service.Folder, made.Trace, sources = made.Sources.Count, changed = before is not null }),
            succeeded: true, cancellation).ConfigureAwait(false);
        await Results.Json(new JsonObject { ["name"] = service.Name, ["folder"] = service.Folder, ["definition"] = JsonNode.Parse(made.Write()) })
            .ExecuteAsync(context).ConfigureAwait(false);
    }

    private static UtilityDefinition Read(NetworkSetupRequest request, PublishedService service)
    {
        if (request.Definition is { ValueKind: JsonValueKind.Object } ours)
        {
            return UtilityDefinition.Read(ours.GetRawText());
        }

        if (request.DataElement is not { ValueKind: JsonValueKind.Object } element)
        {
            throw new JsonException("send 'definition', or an ArcGIS network's 'dataElement'.");
        }

        // The whole answer of queryDataElements is taken as well as the element inside it.
        if (element.TryGetProperty("layerDataElements", out JsonElement all) && all.ValueKind == JsonValueKind.Array)
        {
            element = all.EnumerateArray().Select(e => e.GetProperty("dataElement")).FirstOrDefault(e => e.TryGetProperty("domainNetworks", out _));
        }

        UtilityDefinition read = ArcGisDataElement.Read(
            element,
            id => request.Layers is { Count: > 0 } map ? map.TryGetValue(id.ToString(System.Globalization.CultureInfo.InvariantCulture), out int to) ? to : null
                : service.LayerOrTable(id) is null ? null : id,
            request.Rules);
        return read with { Tolerance = request.Tolerance ?? read.Tolerance };
    }

    /// <summary>
    /// A data element says which fields its attributes come from and not whether a layer has the terminal and path fields that
    /// ArcGIS's network classes have; the ones that are not here are not asked for.
    /// </summary>
    private static async Task<UtilityDefinition> PrunedAsync(
        PublishedService service, UtilityDefinition it, ServiceContexts contexts, CancellationToken cancellation)
    {
        List<NetworkSource> sources = [];

        foreach (NetworkSource source in it.Sources)
        {
            if (service.LayerOrTable(source.LayerId) is not { } layer)
            {
                sources.Add(source);
                continue;
            }

            (_, LayerDescription described) = await contexts.TableAsync(layer, cancellation).ConfigureAwait(false);
            string? There(string? field) => field is not null && described.Find(field) is { } found ? found.Name : null;
            sources.Add(source with
            {
                PathField = There(source.PathField), FromTerminalField = There(source.FromTerminalField), ToTerminalField = There(source.ToTerminalField),
            });
        }

        return it with { Sources = sources };
    }

    /// <summary>A description with what every network has: the attributes the network itself supplies, and the layers it had before.</summary>
    private static UtilityDefinition Completed(UtilityDefinition it, UtilityDefinition? before)
    {
        List<NetworkValue> values = [.. it.Attributes];

        foreach ((NetworkAttributeUsage usage, string name, bool whole) in SystemAttributes)
        {
            if (values.All(v => v.Usage != usage && !v.Name.Equals(name, StringComparison.OrdinalIgnoreCase)))
            {
                values.Add(new NetworkValue(values.Select(v => v.Id).DefaultIfEmpty(0).Max() + 1, name)
                {
                    Whole = whole, Usage = usage, Apportionable = usage == NetworkAttributeUsage.ShapeLength,
                });
            }
        }

        return it with
        {
            Name = string.IsNullOrWhiteSpace(it.Name) ? "Network" : it.Name.Trim(), Attributes = values,
            DomainNetworks = it.DomainNetworks.Count > 0 ? it.DomainNetworks : [new DomainNetwork(1, "Network")],
            AssociationsLayerId = before?.AssociationsLayerId, SubnetworksLayerId = before?.SubnetworksLayerId, DirtyAreasLayerId = before?.DirtyAreasLayerId,
            RulesLayerId = before?.RulesLayerId,
        };
    }

    // ------------------------------------------------------------------------------------------------ what is not a network

    private static async Task<string?> WrongAsync(
        PublishedService service, UtilityDefinition it, ServiceContexts contexts, CancellationToken cancellation)
    {
        static string? Twice<T>(IEnumerable<T> all) where T : notnull =>
            all.GroupBy(a => a).FirstOrDefault(g => g.Count() > 1) is { } g ? g.Key.ToString() : null;

        if (it.Tolerance is not (> 0 and < 1e6))
        {
            return "The tolerance is more than zero, in the layers' units.";
        }

        if (!it.Sources.Any(s => s.IsEdge))
        {
            return "A network has at least one layer of lines.";
        }

        if (Twice(it.Sources.Select(s => s.LayerId)) is { } layerTwice)
        {
            return $"Layer {layerTwice} is in the network twice.";
        }

        if (Twice(it.Sources.Select(s => s.SourceId)) is { } sourceTwice)
        {
            return $"Two layers have the network source number {sourceTwice}.";
        }

        if (it.Sources.FirstOrDefault(s => s.SourceId <= UtilityDefinition.SystemJunctionSource) is { } low)
        {
            return $"Network source numbers begin at 3; layer {low.LayerId} has {low.SourceId}.";
        }

        if (Twice(it.Attributes.Select(a => a.Name.ToUpperInvariant())) is { } attributeTwice)
        {
            return $"Two network attributes are called '{attributeTwice}'.";
        }

        if (Twice(it.TerminalConfigurations.SelectMany(c => c.Terminals).Select(t => t.Id).Where(i => i > 1)) is { } terminalTwice)
        {
            return $"Two terminals have the number {terminalTwice}. Every terminal has its own.";
        }

        if (it.TerminalConfigurations.FirstOrDefault(c => c.Terminals.Count == 0) is { } empty)
        {
            return $"The terminal configuration '{empty.Name}' has no terminals.";
        }

        if (Twice(it.Tiers.Select(t => t.Name.ToUpperInvariant())) is { } tierTwice)
        {
            return $"Two tiers are called '{tierTwice}'.";
        }

        if (it.Tiers.FirstOrDefault(t => string.IsNullOrWhiteSpace(t.Name) || t.Name.Length > 64 || it.DomainNetworks.All(d => d.Id != t.DomainNetworkId)) is { } tier)
        {
            return $"The tier '{tier.Name}' has a name of 1 to 64 characters and a domain network that the network has.";
        }

        int? srid = null;

        foreach (NetworkSource source in it.Sources)
        {
            if (service.LayerOrTable(source.LayerId) is not { } layer)
            {
                return $"The service has no layer {source.LayerId}.";
            }

            if (it.DomainNetworks.All(d => d.Id != source.DomainNetworkId))
            {
                return $"'{layer.DisplayName}' is in domain network {source.DomainNetworkId}, which the network does not have.";
            }

            string? shape = source.Usage switch
            {
                NetworkUsage.JunctionObject or NetworkUsage.EdgeObject or NetworkUsage.StructureJunctionObject or NetworkUsage.StructureEdgeObject => layer.IsTable ? null : "a table",
                NetworkUsage.Line or NetworkUsage.StructureLine or NetworkUsage.SubnetLine =>
                    layer.GeometryType is GeometryKind.LineString or GeometryKind.MultiLineString ? null : "a layer of lines",
                NetworkUsage.StructureBoundary => layer.GeometryType is GeometryKind.Polygon or GeometryKind.MultiPolygon ? null : "a layer of polygons",
                _ => layer.GeometryType is GeometryKind.Point ? null : "a layer of points",
            };

            if (shape is not null)
            {
                return $"'{layer.DisplayName}' cannot take the role it was given, which needs {shape}.";
            }

            if (!layer.IsTable)
            {
                if (srid is { } other && other != layer.Definition.Srid)
                {
                    return $"The layers of a network are kept in one coordinate system. '{layer.DisplayName}' is in {layer.Definition.Srid}, others are in {other}.";
                }

                srid = layer.Definition.Srid;
            }

            (_, LayerDescription described) = await contexts.TableAsync(layer, cancellation).ConfigureAwait(false);
            IEnumerable<string?> named = ((string?[])[source.GroupField, source.TypeField, source.PathField, source.FromTerminalField, source.ToTerminalField, source.FlowField])
                .Concat(it.Attributes.SelectMany(a => a.Fields).Where(f => f.SourceId == source.SourceId).Select(f => f.Field));

            if (named.FirstOrDefault(f => !string.IsNullOrWhiteSpace(f) && described.Find(f) is null) is { } missing)
            {
                return $"'{layer.DisplayName}' has no field called '{missing}'.";
            }

            if (Twice(source.Groups.Select(g => g.Code)) is { } groupTwice)
            {
                return $"'{layer.DisplayName}' has the asset group {groupTwice} twice.";
            }

            if (source.Groups.SelectMany(g => g.Types).FirstOrDefault(t => t.TerminalConfigurationId > 0
                    && it.TerminalConfigurations.All(c => c.Id != t.TerminalConfigurationId)) is { } type)
            {
                return $"The asset type '{type.Name}' has terminal configuration {type.TerminalConfigurationId}, which the network does not have.";
            }
        }

        return null;
    }

    // ------------------------------------------------------------------------------------------------ what the server adds

    private static async Task<(int Status, string Message)?> PrepareLayersAsync(
        HttpContext context, PublishedService service, UtilityDefinition it, ServiceContexts contexts, CancellationToken cancellation)
    {
        foreach (NetworkSource source in it.Sources)
        {
            PublishedLayer layer = service.LayerOrTable(source.LayerId)!;
            (_, LayerDescription described) = await contexts.TableAsync(layer, cancellation).ConfigureAwait(false);

            if (GlobalIds.FieldOf(described.Fields) is null && await GlobalIdsAsync(context, layer.Definition.Name, cancellation).ConfigureAwait(false) is { } failed)
            {
                return failed;
            }

            foreach ((string? field, string type, int? length) in ((string?, string, int?)[])
                [(source.SubnetworkField, "Text", 2000), (source.ConnectedField, "SmallInteger", null)])
            {
                if (!string.IsNullOrWhiteSpace(field) && described.Find(field) is null)
                {
                    (int status, string? message) = await PortalEndpoints.InnerStatusAsync(context, async () =>
                    {
                        if (await HostedDataEndpoints.AddFieldToAsync(
                                context, layer, new HostedDataEndpoints.FieldDesign(field, type, true, length),
                                Service<PostGisImporter>(context), contexts, Service<ITileCache>(context), Service<IAdminCatalog>(context),
                                Service<IAuditLog>(context), cancellation).ConfigureAwait(false) is not null)
                        {
                            context.Response.StatusCode = 201;
                        }
                    }).ConfigureAwait(false);

                    if (status is < 200 or >= 300)
                    {
                        return (status, message ?? $"The field '{field}' was not added to '{layer.DisplayName}'.");
                    }
                }
            }
        }

        return null;
    }

    private static T Service<T>(HttpContext context) where T : notnull => context.RequestServices.GetRequiredService<T>();

    private static async Task<(int Status, string Message)?> GlobalIdsAsync(HttpContext context, string layer, CancellationToken cancellation)
    {
        (int status, string? message) = await PortalEndpoints.InnerStatusAsync(context, () => HostedDataEndpoints.AddGlobalIdsAsync(
            context, layer, Service<PostgresLayerCatalog>(context), Service<PostGisImporter>(context), Service<ServiceContexts>(context),
            Service<ITileCache>(context), Service<IAdminCatalog>(context), Service<IAuditLog>(context), cancellation)).ConfigureAwait(false);
        return status is >= 200 and < 300 ? null : (status, message ?? $"GlobalIDs were not added to '{layer}'.");
    }

    /// <summary>One layer the server writes: which it is already, or what to make.</summary>
    private sealed record SystemLayer(string Key, int? LayerId, string Name, string? Geometry, (string Name, string Type, int Length)[] Fields, int Domain = 0);

    private static IEnumerable<SystemLayer> Wanted(PublishedService service, UtilityDefinition it)
    {
        SystemLayer One(string key, int? kept, string suffix, string? geometry, (string, string, int)[] fields, int domain = 0)
        {
            string name = $"{service.Name}_{suffix}";
            return new SystemLayer(key,
                kept is { } k && service.LayerOrTable(k) is not null ? k
                    : service.LayersAndTables.FirstOrDefault(l => l.Definition.Name.Equals(name, StringComparison.OrdinalIgnoreCase))?.LayerIndex,
                name, geometry, fields, domain);
        }

        yield return One("dirty", it.DirtyAreasLayerId, "Dirty_Areas", "esriGeometryPolygon", DirtyFields);

        if (it.Trace)
        {
            yield break;
        }

        yield return One("associations", it.AssociationsLayerId, "Associations", null, AssociationFields);
        yield return One("subnetworks", it.SubnetworksLayerId, "Subnetworks", null, SubnetworkFields);
        yield return One("rules", it.RulesLayerId, "Rules", null, RuleFields);

        foreach (DomainNetwork domain in it.DomainNetworks.Where(d => it.Tiers.Any(t => t.DomainNetworkId == d.Id)
            && it.Sources.All(s => s.Usage != NetworkUsage.SubnetLine || s.DomainNetworkId != d.Id)))
        {
            yield return One("lines", null, it.DomainNetworks.Count(d => !d.Structure) > 1 ? $"Subnet_Lines_{domain.Id}" : "Subnet_Lines",
                "esriGeometryPolyline", SubnetLineFields, domain.Id);
        }
    }

    /// <summary>
    /// How the server's own layers are drawn: outlines in two colours, for what is not validated and for what is wrong, so that
    /// the features under them are seen; a subnetwork's line as a wide pale band.
    /// </summary>
    private static async Task DrawAsync(
        HttpContext context, PublishedService service, IEnumerable<(string Key, int? Id)> made, CancellationToken cancellation)
    {
        static object Area(int r, int g, int b) => new
        {
            type = "esriSFS", style = "esriSFSSolid", color = (int[])[r, g, b, 26], outline = new { type = "esriSLS", style = "esriSLSSolid", color = (int[])[r, g, b, 255], width = 1.5 },
        };

        foreach ((string key, int? id) in made)
        {
            object? renderer = key switch
            {
                "dirty" => new
                {
                    type = "uniqueValue", field1 = "errorcode", defaultSymbol = Area(179, 38, 30), defaultLabel = "Error",
                    uniqueValueInfos = (object[])[new { value = "0", label = "Not validated", symbol = Area(122, 62, 157) }],
                },
                "lines" => new { type = "simple", symbol = new { type = "esriSLS", style = "esriSLSSolid", color = (int[])[0, 122, 194, 110], width = 6 } },
                _ => null,
            };

            if (renderer is null || service.LayerOrTable(id ?? -1) is not { GeometryType: { } shape } layer)
            {
                continue;
            }

            SymbologyWrite written = SymbologyConversion.Read(JsonSerializer.Serialize(new { renderer }), shape);
            await Service<IAdminCatalog>(context).SetSymbologyAsync(layer.Id, written.Canonical, cancellation).ConfigureAwait(false);
        }
    }

    private static async Task<(UtilityDefinition Made, (int Status, string Message)? Failed)> MakeAsync(
        HttpContext context, PublishedService service, UtilityDefinition it, PostgresLayerCatalog layers, CancellationToken cancellation)
    {
        SystemLayer[] wanted = [.. Wanted(service, it)];
        int srid = service.LayerOrTable(it.Sources.First(s => s.HasGeometry && !service.LayerOrTable(s.LayerId)!.IsTable).LayerId)!.Definition.Srid;
        List<JsonElement> designs = [.. wanted.Where(w => w.LayerId is null).Select(w => JsonSerializer.SerializeToElement(new
        {
            name = w.Name, type = w.Geometry is null ? "Table" : "Feature Layer", geometryType = w.Geometry, spatialReference = new { wkid = srid },
            fields = w.Fields.Select(f => f.Length > 0
                ? (object)new { name = f.Name, type = "esriFieldType" + f.Type, nullable = true, length = f.Length }
                : new { name = f.Name, type = "esriFieldType" + f.Type, nullable = true }),
        }))];

        if (designs.Count > 0)
        {
            (int status, string? message, _) = await PortalEndpoints.DefineLayersAsync(context, service.Name, srid, designs, string.Empty, cancellation)
                .ConfigureAwait(false);

            if (status is < 200 or >= 300)
            {
                return (it, (status, $"The network's own layers were not made: {message}"));
            }

            foreach (SystemLayer w in wanted.Where(w => w.LayerId is null))
            {
                if (await GlobalIdsAsync(context, w.Name, cancellation).ConfigureAwait(false) is { } failed)
                {
                    return (it, failed);
                }
            }
        }

        PublishedService now = await layers.FindServiceAsync(service.Folder, service.Name, cancellation).ConfigureAwait(false) ?? service;
        int? IdOf(SystemLayer w) => w.LayerId ?? now.LayersAndTables.FirstOrDefault(l => l.Definition.Name.Equals(w.Name, StringComparison.OrdinalIgnoreCase))?.LayerIndex;
        int? Of(string key) => wanted.FirstOrDefault(w => w.Key == key) is { } w ? IdOf(w) : null;
        List<NetworkSource> sources = [.. it.Sources];

        foreach (SystemLayer w in wanted.Where(w => w.Key == "lines"))
        {
            sources.Add(new NetworkSource(sources.Max(s => s.SourceId) + 1, IdOf(w)!.Value, NetworkUsage.SubnetLine) { DomainNetworkId = w.Domain });
        }

        await DrawAsync(context, now, wanted.Where(w => w.LayerId is null).Select(w => (w.Key, IdOf(w))), cancellation).ConfigureAwait(false);

        // ADR-311 §5.1: a service that tracks its changes keeps the history of its new layers too.
        if (designs.Count > 0 && now.ChangeTracking
            && await ChangeTrackingFlags.StartHistoryAsync(context.RequestServices, now, [], cancellation).ConfigureAwait(false) is { } untracked)
        {
            return (it, (409, untracked));
        }

        return (it with
        {
            Sources = sources, DirtyAreasLayerId = Of("dirty"), AssociationsLayerId = Of("associations"), SubnetworksLayerId = Of("subnetworks"),
            RulesLayerId = Of("rules"),
        }, null);
    }
}
