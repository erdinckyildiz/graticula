using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Threading;
using System.Threading.Tasks;
using Graticula.Features;
using Graticula.Network.Utility;
using Graticula.Platform.Catalog;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;

namespace Graticula.Host.Network;

/// <summary>
/// How a service that has a network says so: its own layer, the numbers of its system layers, its data element, and what a
/// client sends to its associations — ADR-370 §5.6.
/// </summary>
internal static class UtilityNetworkFace
{
    private static readonly Dictionary<string, AssociationKind> Kinds = new(StringComparer.OrdinalIgnoreCase)
    {
        ["connectivity"] = AssociationKind.JunctionJunctionConnectivity,
        ["junctionJunctionConnectivity"] = AssociationKind.JunctionJunctionConnectivity,
        ["containment"] = AssociationKind.Containment, ["attachment"] = AssociationKind.Attachment,
        ["junctionEdgeFromConnectivity"] = AssociationKind.JunctionEdgeFromConnectivity,
        ["junctionMidspanConnectivity"] = AssociationKind.JunctionMidspanConnectivity,
        ["junctionEdgeMidspanConnectivity"] = AssociationKind.JunctionMidspanConnectivity,
        ["junctionEdgeToConnectivity"] = AssociationKind.JunctionEdgeToConnectivity,
    };

    private static Task<(UtilityDefinition Definition, DateTimeOffset ChangedAt)?> FindAsync(HttpContext context, Guid service) =>
        context.RequestServices.GetRequiredService<UtilityNetworks>().FindAsync(service, context.RequestAborted);

    internal static JsonObject? Node(HttpContext context, object document) => document as JsonObject
        ?? JsonSerializer.SerializeToNode(document, document.GetType(),
            context.RequestServices.GetRequiredService<IOptions<Microsoft.AspNetCore.Http.Json.JsonOptions>>().Value.SerializerOptions) as JsonObject;

    /// <summary>A service document that says the service has a network, or the document unchanged.</summary>
    /// <param name="context">The request.</param>
    /// <param name="document">The document.</param>
    /// <param name="service">The service.</param>
    /// <returns>The document to write.</returns>
    public static async Task<object> ApplyToServiceAsync(HttpContext context, object document, PublishedService service)
    {
        if (await FindAsync(context, service.Id).ConfigureAwait(false) is not { } network || Node(context, document) is not { } written)
        {
            return document;
        }

        UtilityDefinition it = network.Definition;
        written["controllerDatasetLayers"] = new JsonObject
        {
            [it.Trace ? "traceNetworkLayerId" : "utilityNetworkLayerId"] = UtilityNetworks.NetworkLayerId,
        };
        written["supportsQueryDataElements"] = true;

        if (written.ContainsKey("supportedExtensions"))
        {
            string there = written["supportedExtensions"]?.GetValue<string>() ?? string.Empty;
            string face = it.Trace ? UtilityNetworkEndpoints.Trace : UtilityNetworkEndpoints.Utility;
            written["supportedExtensions"] = there.Length == 0 ? face : there + "," + face;
        }

        if (written["layers"] is JsonArray layers)
        {
            foreach (JsonObject layer in layers.OfType<JsonObject>())
            {
                int? id = layer["id"]?.GetValue<int>();

                if (id == it.DirtyAreasLayerId)
                {
                    layer["parentLayerId"] = UtilityNetworks.NetworkLayerId;
                }

                // What the server writes over the layers it is about: a map that is opened shows the features, and these when they are asked for.
                if (id == it.DirtyAreasLayerId || it.Sources.Any(s => s.LayerId == id && s.Usage == NetworkUsage.SubnetLine))
                {
                    layer["defaultVisibility"] = false;
                }
            }

            layers.Add((JsonNode)new JsonObject
            {
                ["id"] = UtilityNetworks.NetworkLayerId, ["name"] = NameOf(it), ["parentLayerId"] = -1, ["defaultVisibility"] = true,
                ["subLayerIds"] = Below(it), ["minScale"] = 0, ["maxScale"] = 0, ["type"] = TypeOf(it),
            });
        }

        return written;
    }

    private static string TypeOf(UtilityDefinition it) => it.Trace ? "Trace Network Layer" : "Utility Network Layer";

    private static string NameOf(UtilityDefinition it) => $"{it.Name} {(it.Trace ? "Trace" : "Utility")} Network";

    private static JsonArray Below(UtilityDefinition it) => it.DirtyAreasLayerId is { } dirty ? [dirty] : [];

    /// <summary>The network's own layer, which holds no features and says where the system layers are.</summary>
    /// <param name="context">The request.</param>
    /// <param name="service">The service.</param>
    /// <param name="serviceDocument">The service's document, for its extent; read when a network is there.</param>
    /// <returns>It, or null when the service has no network.</returns>
    public static async Task<JsonObject?> LayerAsync(HttpContext context, PublishedService service, Func<Task<object>> serviceDocument)
    {
        if (await FindAsync(context, service.Id).ConfigureAwait(false) is not { } network)
        {
            return null;
        }

        UtilityDefinition it = network.Definition;
        JsonObject? said = Node(context, await serviceDocument().ConfigureAwait(false));
        JsonObject system = [];

        void Put(string name, int? id)
        {
            if (id is { } at)
            {
                system[name] = at;
            }
        }

        Put("dirtyAreasLayerId", it.DirtyAreasLayerId);
        Put("associationsTableId", it.AssociationsLayerId);
        Put("subnetworksTableId", it.SubnetworksLayerId);
        Put("rulesTableId", it.RulesLayerId);

        return new JsonObject
        {
            ["currentVersion"] = said?["currentVersion"]?.DeepClone(), ["id"] = UtilityNetworks.NetworkLayerId, ["name"] = NameOf(it), ["type"] = TypeOf(it),
            ["description"] = string.Empty, ["geometryType"] = null, ["copyrightText"] = string.Empty, ["parentLayer"] = null,
            ["subLayers"] = new JsonArray([.. Below(it).Select(id => (JsonNode)new JsonObject
            {
                ["id"] = id!.GetValue<int>(), ["name"] = service.LayerOrTable(id.GetValue<int>())?.DisplayName ?? "Dirty Areas",
            })]),
            ["minScale"] = 0, ["maxScale"] = 0, ["defaultVisibility"] = true, ["extent"] = (said?["fullExtent"] ?? said?["initialExtent"])?.DeepClone(),
            ["hasAttachments"] = false, ["htmlPopupType"] = "esriServerHTMLPopupTypeNone", ["displayField"] = string.Empty, ["typeIdField"] = null,
            ["fields"] = null, ["relationships"] = new JsonArray(), ["canModifyLayer"] = false, ["hasLabels"] = false, ["supportsStatistics"] = false,
            ["supportsAdvancedQueries"] = false, ["isDataVersioned"] = service.BranchVersionedAt is not null, ["systemLayers"] = system,
            ["associationTypeValues"] = new JsonObject { ["connectivity"] = 1, ["containment"] = 2, ["attachment"] = 3 },
            ["capabilities"] = "Query",
        };
    }

    /// <summary><c>FeatureServer/queryDataElements</c> of a service with a network.</summary>
    /// <param name="context">The request.</param>
    /// <param name="service">The service.</param>
    /// <param name="serviceDocument">The service's document.</param>
    /// <param name="cancellation">Cancellation.</param>
    /// <returns>When it is answered.</returns>
    public static async Task DataElementsAsync(
        HttpContext context, PublishedService service, Func<Task<object>> serviceDocument, CancellationToken cancellation)
    {
        Task RefuseAsync(string message) => Results.Json(
                new { error = new { code = 400, message, details = Array.Empty<string>() } }, statusCode: StatusCodes.Status400BadRequest)
            .ExecuteAsync(context);

        (UtilityDefinition Definition, DateTimeOffset ChangedAt)? network = await FindAsync(context, service.Id).ConfigureAwait(false);
        (Graticula.Parcels.ParcelDefinition Definition, DateTimeOffset ChangedAt)? fabric =
            network is null ? await context.RequestServices.GetRequiredService<ParcelFabrics>().FindAsync(service.Id, cancellation).ConfigureAwait(false) : null;

        if (network is null && fabric is null)
        {
            await RefuseAsync($"'{service.QualifiedName}' has no utility network, trace network or parcel fabric, and data elements are answered for one that has.")
                .ConfigureAwait(false);
            return;
        }

        int own = network is null ? ParcelFabrics.FabricLayerId : UtilityNetworks.NetworkLayerId;
        int[] all = [.. service.LayersAndTables.Select(l => l.LayerIndex), own];
        int[] asked = all;

        if (await BranchVersioning.AskedAsync(context, "layers", cancellation).ConfigureAwait(false) is { } said)
        {
            string[] parts = said.Trim().Trim('[', ']').Split(',', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries);
            asked = [.. parts.Select(p => int.TryParse(p, out int id) ? id : -1)];

            if (asked.FirstOrDefault(id => !all.Contains(id), int.MinValue) is not int.MinValue)
            {
                await RefuseAsync("'layers' names a layer that the service does not have.").ConfigureAwait(false);
                return;
            }
        }

        JsonObject? document = Node(context, await serviceDocument().ConfigureAwait(false));
        JsonNode? extent = document?["fullExtent"] ?? document?["initialExtent"];
        JsonArray answer = [];

        foreach (int id in asked.Distinct())
        {
            JsonObject element = id == own
                ? network is { } n ? ArcGisDataElement.Write(n.Definition, id, n.ChangedAt) : ParcelFabricFace.Element(service, fabric!.Value.Definition, id, fabric.Value.ChangedAt)
                : await ElementAsync(context, service, service.LayerOrTable(id)!, network?.Definition.SourceOfLayer(id)?.GroupField,
                    network is { } its ? MembershipOf(its.Definition, id) : ParcelFabricFace.MembershipOf(fabric!.Value.Definition, id), cancellation).ConfigureAwait(false);

            if (id == own || !service.LayerOrTable(id)!.IsTable)
            {
                element["extent"] = extent?.DeepClone();
                element["spatialReference"] = extent?["spatialReference"]?.DeepClone();
            }

            answer.Add((JsonNode)new JsonObject { ["layerId"] = id, ["dataElement"] = element });
        }

        await Results.Json(new JsonObject { ["layerDataElements"] = answer }).ExecuteAsync(context).ConfigureAwait(false);
    }

    private static JsonObject? MembershipOf(UtilityDefinition it, int layer) => it.SourceOfLayer(layer) is null ? null : new JsonObject
    {
        ["type"] = it.Trace ? "esriTraceNetworkMembership" : "esriUtilityNetworkMembership", ["utilityNetworkName"] = it.Name,
    };

    private static async Task<JsonObject> ElementAsync(
        HttpContext context, PublishedService service, PublishedLayer layer, string? subtype, JsonObject? membership, CancellationToken cancellation)
    {
        (_, LayerDescription described) = await context.RequestServices.GetRequiredService<ServiceContexts>().GetAsync(layer, cancellation).ConfigureAwait(false);
        JsonArray fields = [];

        foreach (FieldDescription field in described.Fields)
        {
            fields.Add((JsonNode)new JsonObject
            {
                ["name"] = field.Name,
                ["type"] = field.Name == layer.Definition.IntegerIdentityColumn ? "esriFieldTypeOID"
                    : field.Name == GlobalIds.FieldOf(described.Fields) ? "esriFieldTypeGlobalID"
                    : Graticula.Api.ArcGis.FeatureServerMetadataWriter.TypeName(field.Type),
                ["aliasName"] = field.Label,
            });
        }

        bool hasGlobalIds = GlobalIds.FieldOf(described.Fields) is not null;

        JsonObject element = new()
        {
            ["layerId"] = layer.LayerIndex, ["datasetType"] = layer.IsTable ? "esriDTTable" : "esriDTFeatureClass", ["name"] = layer.Definition.Name,
            ["aliasName"] = layer.DisplayName, ["hasOID"] = layer.Definition.HasIntegerIdentity, ["oidFieldName"] = layer.Definition.IntegerIdentityColumn,
            ["hasGlobalID"] = hasGlobalIds, ["globalIdFieldName"] = GlobalIds.FieldOf(described.Fields) ?? string.Empty,
            ["fields"] = new JsonObject { ["fieldArray"] = fields }, ["subtypeFieldName"] = subtype ?? string.Empty,
            ["changeTracked"] = service.ChangeTracking,
            ["controllerMemberships"] = membership is null ? new JsonArray() : new JsonArray((JsonNode)membership),
        };

        if (!layer.IsTable)
        {
            element["featureType"] = "esriFTSimple";
            element["shapeType"] = Graticula.Api.ArcGis.ArcGisGeometryWriter.TypeName(layer.RequireGeometryType());
            element["shapeFieldName"] = layer.Definition.GeometryColumn;
        }

        return element;
    }

    /// <summary>
    /// What a client sends to a network's system layers, as the layers hold it: ArcGIS names an association's type in words
    /// and writes its fields in any case. The layers the server writes itself take no edits.
    /// </summary>
    /// <param name="context">The request.</param>
    /// <param name="layer">The layer.</param>
    /// <param name="adds">Its adds.</param>
    /// <param name="updates">Its updates.</param>
    /// <returns>A refusal, or the two to go on with.</returns>
    public static async Task<(string? Refused, string? Adds, string? Updates)> EditsAsync(
        HttpContext context, PublishedLayer layer, string? adds, string? updates)
    {
        UtilityNetworks networks = context.RequestServices.GetRequiredService<UtilityNetworks>();

        if (await networks.EditRefusalAsync(layer, context.RequestAborted).ConfigureAwait(false) is { } refused)
        {
            return (refused, adds, updates);
        }

        if (await networks.FindAsync(layer.ServiceId, context.RequestAborted).ConfigureAwait(false) is not { } network
            || network.Definition.AssociationsLayerId != layer.LayerIndex)
        {
            return (null, adds, updates);
        }

        string? wrong = null;
        string? Rewrite(string? features)
        {
            if (string.IsNullOrWhiteSpace(features))
            {
                return features;
            }

            JsonNode? all;

            try
            {
                all = JsonNode.Parse(features);
            }
            catch (JsonException)
            {
                return features;
            }

            foreach (JsonObject feature in (all as JsonArray ?? []).OfType<JsonObject>())
            {
                if (feature["attributes"] is not JsonObject bag)
                {
                    continue;
                }

                JsonObject lower = [];

                foreach ((string name, JsonNode? value) in bag.ToList())
                {
                    bag.Remove(name);
                    lower[name.ToLowerInvariant()] = value;
                }

                if (lower["associationtype"] is JsonValue kind && kind.TryGetValue(out string? words))
                {
                    if (Kinds.TryGetValue(words.Trim(), out AssociationKind read))
                    {
                        lower["associationtype"] = (int)read;
                    }
                    else if (!int.TryParse(words, out _))
                    {
                        wrong = $"'{words}' is not a type of association. It is one of {string.Join(", ", Kinds.Keys)}.";
                    }
                }

                foreach (string terminal in (string[])["fromterminalid", "toterminalid"])
                {
                    // -1 is how ArcGIS says that there is no terminal to name.
                    if (lower[terminal] is JsonValue number && number.TryGetValue(out int id) && id < 0)
                    {
                        lower[terminal] = null;
                    }
                }

                feature["attributes"] = lower;
            }

            return all?.ToJsonString();
        }

        string? added = Rewrite(adds), updated = Rewrite(updates);
        return (wrong, added, updated);
    }

    /// <summary>A service-level edit's <c>deletes</c> with the ids of its <c>deleteAssociations</c>, which ArcGIS 12.0 sends instead.</summary>
    /// <param name="entry">One layer's edits.</param>
    /// <returns>The deletes, or null when it has none.</returns>
    public static string? Deletes(JsonElement entry)
    {
        string? deletes = entry.TryGetProperty("deletes", out JsonElement said) && said.ValueKind != JsonValueKind.Null ? said.GetRawText() : null;

        if (!entry.TryGetProperty("deleteAssociations", out JsonElement gone) || gone.ValueKind != JsonValueKind.Array || gone.GetArrayLength() == 0)
        {
            return deletes;
        }

        JsonArray all = deletes is null ? [] : JsonNode.Parse(deletes) as JsonArray ?? [];

        foreach (JsonElement one in gone.EnumerateArray())
        {
            all.Add(one.GetProperty("globalId").GetString());
        }

        return all.ToJsonString();
    }

    /// <summary>Before the dirty areas layer is read: it shows what is dirty now.</summary>
    /// <param name="context">The request.</param>
    /// <param name="layer">The layer that is read.</param>
    /// <param name="cancellation">Cancellation.</param>
    /// <returns>When it does.</returns>
    public static async Task ShowAsync(HttpContext context, PublishedLayer layer, CancellationToken cancellation)
    {
        UtilityNetworks networks = context.RequestServices.GetRequiredService<UtilityNetworks>();

        if (await networks.FindAsync(layer.ServiceId, cancellation).ConfigureAwait(false) is { } found && found.Definition.DirtyAreasLayerId == layer.LayerIndex
            && await context.RequestServices.GetRequiredService<Graticula.Platform.Postgres.CatalogFallback>()
                .FindServiceAsync(layer.Folder, layer.ServiceName, cancellation).ConfigureAwait(false) is { Blind: false, Service: { } service }
            && await BranchVersioning.WholeAsync(context, service, cancellation).ConfigureAwait(false) is { } bound
            && await networks.OfAsync(bound, cancellation).ConfigureAwait(false) is { } network)
        {
            await networks.ShowDirtyAsync(network, cancellation).ConfigureAwait(false);
        }
    }
}
