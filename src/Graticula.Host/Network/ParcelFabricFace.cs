using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Threading;
using System.Threading.Tasks;
using Graticula.Parcels;
using Graticula.Platform.Catalog;
using Graticula.Platform.Postgres;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.DependencyInjection;

namespace Graticula.Host.Network;

/// <summary>
/// How a service that has a parcel fabric says so: the fabric's own layer, its data element, and what a client sends to the
/// layers the server writes — ADR-371 §5.6.
/// </summary>
/// <remarks>
/// The data element has the members that ArcGIS Pro writes for a parcel dataset when it exports a workspace's schema, in the
/// spelling its REST documents give such an element.
/// </remarks>
internal static class ParcelFabricFace
{
    private static ParcelFabrics Fabrics(HttpContext context) => context.RequestServices.GetRequiredService<ParcelFabrics>();

    /// <summary>What of the fabric draws over the features it is about: seen when it is asked for.</summary>
    private static bool Hidden(ParcelDefinition it, int layer) => it.WrittenByServer.Contains(layer) || layer == it.AdjustmentPointsLayerId
        || layer == it.AdjustmentLinesLayerId || layer == it.AdjustmentVectorsLayerId;

    /// <summary>A service document that says the service has a parcel fabric, or the document unchanged.</summary>
    /// <param name="context">The request.</param>
    /// <param name="document">The document.</param>
    /// <param name="service">The service.</param>
    /// <returns>The document to write.</returns>
    public static async Task<object> ApplyToServiceAsync(HttpContext context, object document, PublishedService service)
    {
        ArgumentNullException.ThrowIfNull(service);

        if (await Fabrics(context).FindAsync(service.Id, context.RequestAborted).ConfigureAwait(false) is not { } fabric
            || UtilityNetworkFace.Node(context, document) is not { } written)
        {
            return document;
        }

        ParcelDefinition it = fabric.Definition;
        written["controllerDatasetLayers"] = new JsonObject { ["parcelLayerId"] = ParcelFabrics.FabricLayerId };
        written["supportsQueryDataElements"] = true;

        if (written.ContainsKey("supportedExtensions"))
        {
            string there = written["supportedExtensions"]?.GetValue<string>() ?? string.Empty;
            const string Both = ParcelFabricEndpoints.Parcels + "," + ParcelFabricEndpoints.Validation;
            written["supportedExtensions"] = there.Length == 0 ? Both : there + "," + Both;
        }

        if (written["layers"] is JsonArray layers)
        {
            foreach (JsonObject layer in layers.OfType<JsonObject>().Where(l => l["id"]?.GetValue<int>() is { } id && Hidden(it, id)))
            {
                layer["defaultVisibility"] = false;
            }

            layers.Add((JsonNode)new JsonObject
            {
                ["id"] = ParcelFabrics.FabricLayerId, ["name"] = it.Name, ["parentLayerId"] = -1, ["defaultVisibility"] = true, ["subLayerIds"] = null,
                ["minScale"] = 0, ["maxScale"] = 0, ["type"] = "Parcel Layer",
            });
        }

        return written;
    }

    /// <summary>The fabric's own layer, which holds no features and says what the others are.</summary>
    /// <param name="context">The request.</param>
    /// <param name="service">The service.</param>
    /// <param name="serviceDocument">The service's document, for its extent; read when a fabric is there.</param>
    /// <returns>It, or null when the service has none.</returns>
    public static async Task<JsonObject?> LayerAsync(HttpContext context, PublishedService service, Func<Task<object>> serviceDocument)
    {
        ArgumentNullException.ThrowIfNull(service);
        ArgumentNullException.ThrowIfNull(serviceDocument);

        if (await Fabrics(context).FindAsync(service.Id, context.RequestAborted).ConfigureAwait(false) is not { } fabric)
        {
            return null;
        }

        ParcelDefinition it = fabric.Definition;
        JsonObject? said = UtilityNetworkFace.Node(context, await serviceDocument().ConfigureAwait(false));
        return new JsonObject
        {
            ["currentVersion"] = said?["currentVersion"]?.DeepClone(), ["id"] = ParcelFabrics.FabricLayerId, ["name"] = it.Name, ["type"] = "Parcel Layer",
            ["description"] = string.Empty, ["geometryType"] = null, ["copyrightText"] = string.Empty, ["parentLayer"] = null, ["subLayers"] = new JsonArray(),
            ["minScale"] = 0, ["maxScale"] = 0, ["defaultVisibility"] = true, ["extent"] = (said?["fullExtent"] ?? said?["initialExtent"])?.DeepClone(),
            ["hasAttachments"] = false, ["htmlPopupType"] = "esriServerHTMLPopupTypeNone", ["displayField"] = string.Empty, ["typeIdField"] = null,
            ["fields"] = null, ["relationships"] = new JsonArray(), ["canModifyLayer"] = false, ["hasLabels"] = false, ["supportsStatistics"] = false,
            ["supportsAdvancedQueries"] = false, ["isDataVersioned"] = service.BranchVersionedAt is not null,
            ["systemLayers"] = new JsonObject
            {
                ["recordsLayerId"] = it.RecordsLayerId, ["pointsLayerId"] = it.PointsLayerId, ["connectionsLayerId"] = it.ConnectionsLayerId,
                ["adjustmentPointsLayerId"] = it.AdjustmentPointsLayerId, ["adjustmentLinesLayerId"] = it.AdjustmentLinesLayerId,
                ["adjustmentVectorsLayerId"] = it.AdjustmentVectorsLayerId, ["dirtyAreasLayerId"] = it.DirtyAreasLayerId,
                ["pointErrorsLayerId"] = it.PointErrorsLayerId, ["lineErrorsLayerId"] = it.LineErrorsLayerId, ["polygonErrorsLayerId"] = it.PolygonErrorsLayerId,
            },
            ["parcelTypes"] = new JsonArray([.. it.Types.Select(t => (JsonNode)new JsonObject
            {
                ["name"] = t.Name, ["polygonLayerId"] = t.PolygonLayerId, ["lineLayerId"] = t.LineLayerId, ["isAdministrative"] = t.Administrative, ["isStrata"] = t.Strata,
            })]),
            ["capabilities"] = "Query",
        };
    }

    /// <summary>What a layer is in the fabric, as its data element says it, or null.</summary>
    /// <param name="it">The fabric.</param>
    /// <param name="layer">The layer.</param>
    /// <returns>Its membership.</returns>
    public static JsonObject? MembershipOf(ParcelDefinition it, int layer)
    {
        ArgumentNullException.ThrowIfNull(it);
        (int Type, string Name)? part = layer == it.RecordsLayerId ? (1, "esriPCTRecords") : layer == it.PointsLayerId ? (2, "esriPCTPoints")
            : layer == it.ConnectionsLayerId ? (3, "esriPCTConnectionLines") : it.OfPolygons(layer) is not null ? (4, "esriPCTParcels")
            : it.OfLines(layer) is not null ? (5, "esriPCTParcelLines") : null;
        return part is not { } known ? null : new JsonObject
        {
            ["type"] = "esriParcelDatasetMembership", ["parcelDatasetName"] = it.Name, ["parcelClassType"] = known.Type, ["parcelClassTypeEnum"] = known.Name,
            ["isLargeParcelType"] = (it.OfPolygons(layer) ?? it.OfLines(layer))?.Administrative ?? false,
        };
    }

    /// <summary>The data element of the fabric.</summary>
    /// <param name="service">The service.</param>
    /// <param name="it">The fabric.</param>
    /// <param name="id">The number of its own layer.</param>
    /// <param name="changedAt">When it was last changed.</param>
    /// <returns>It.</returns>
    public static JsonObject Element(PublishedService service, ParcelDefinition it, int id, DateTimeOffset changedAt)
    {
        ArgumentNullException.ThrowIfNull(service);
        ArgumentNullException.ThrowIfNull(it);
        static JsonArray Ids(IEnumerable<int> all) => new([.. all.Select(i => (JsonNode)i)]);
        List<JsonNode> rules = [];

        void Rule(ParcelRule rule, int origin, int destination) => rules.Add(new JsonObject
        {
            ["ruleId"] = rules.Count + 1, ["name"] = new ParcelFault(rule, null!, 0, null!).Message, ["topologyRuleType"] = "esriTRT" + rule,
            ["originClassId"] = origin, ["destinationClassId"] = destination, ["allOriginSubtypes"] = true, ["allDestinationSubtypes"] = true, ["readOnlyParcelRule"] = rule is not ParcelRule.AreaNoOverlap,
        });

        Rule(ParcelRule.PointDisjoint, it.PointsLayerId, it.PointsLayerId);
        Rule(ParcelRule.LineEndpointCoveredByPoint, it.ConnectionsLayerId, it.PointsLayerId);

        foreach (ParcelType type in it.Types)
        {
            Rule(ParcelRule.LineEndpointCoveredByPoint, type.LineLayerId, it.PointsLayerId);
            Rule(ParcelRule.LineNoDangles, type.LineLayerId, type.LineLayerId);
            Rule(ParcelRule.LineNoSelfOverlap, type.LineLayerId, type.LineLayerId);
            Rule(ParcelRule.LineNoSelfIntersect, type.LineLayerId, type.LineLayerId);
            Rule(ParcelRule.LineCoveredByAreaBoundary, type.LineLayerId, type.PolygonLayerId);
            Rule(ParcelRule.AreaBoundaryCoveredByLine, type.PolygonLayerId, type.LineLayerId);

            if (!type.Strata)
            {
                Rule(ParcelRule.AreaNoOverlap, type.PolygonLayerId, type.PolygonLayerId);
            }
        }

        return new JsonObject
        {
            ["layerId"] = id, ["datasetType"] = "esriDTParcelDataset", ["name"] = it.Name, ["aliasName"] = it.Name, ["version"] = 5, ["minorVersion"] = 2,
            ["topologyEnabled"] = true, ["connectionClassId"] = it.ConnectionsLayerId, ["pointClassId"] = it.PointsLayerId, ["recordClassId"] = it.RecordsLayerId,
            ["adjustmentPointClassId"] = it.AdjustmentPointsLayerId, ["adjustmentLineClassId"] = it.AdjustmentLinesLayerId,
            ["adjustmentVectorClassId"] = it.AdjustmentVectorsLayerId, ["polygonClasses"] = Ids(it.Types.Select(t => t.PolygonLayerId)),
            ["lineClasses"] = Ids(it.Types.Select(t => t.LineLayerId)), ["largePolygonClasses"] = Ids(it.Types.Where(t => t.Administrative).Select(t => t.PolygonLayerId)),
            ["largeLineClasses"] = Ids(it.Types.Where(t => t.Administrative).Select(t => t.LineLayerId)),
            ["propsContainer"] = new JsonObject
            {
                ["type"] = "PropertySet",
                ["propertySetItems"] = new JsonArray("MaximumNumberOfParcelsForBuild", ParcelEditor.MostParcels, "MaximumNumberOfParcelsForValidate", ParcelEditor.MostParcels,
                    "MaximumParcelCountForRecordShape", ParcelFabrics.MostJoined, "ParcelFabricLastModifiedTime", changedAt.ToUnixTimeMilliseconds()),
            },
            ["parcelTypeNames"] = new JsonArray([.. it.Types.Select(t => (JsonNode)new JsonObject { ["classId"] = t.PolygonLayerId, ["name"] = t.Name })]),
            ["clusterTolerance"] = it.Tolerance, ["topologyRules"] = new JsonArray([.. rules]), ["changeTracked"] = service.ChangeTracking,
        };
    }

    /// <summary>
    /// What a client sends to a fabric's layers, with its fields named as the layers name them: ArcGIS's clients write them in
    /// capitals and small letters. The layers the server writes take no edits, except that an error is marked as an exception.
    /// </summary>
    /// <param name="context">The request.</param>
    /// <param name="layer">The layer.</param>
    /// <param name="adds">Its adds.</param>
    /// <param name="updates">Its updates.</param>
    /// <param name="deletes">Its deletes.</param>
    /// <returns>A refusal, or the two to go on with.</returns>
    public static async Task<(string? Refused, string? Adds, string? Updates)> EditsAsync(
        HttpContext context, PublishedLayer layer, string? adds, string? updates, string? deletes)
    {
        ArgumentNullException.ThrowIfNull(layer);
        ParcelFabrics fabrics = Fabrics(context);

        if (await fabrics.FindAsync(layer.ServiceId, context.RequestAborted).ConfigureAwait(false) is not { } fabric)
        {
            return (null, adds, updates);
        }

        (bool ours, bool errors) = await fabrics.KeptAsync(layer, context.RequestAborted).ConfigureAwait(false);
        string? added = Lower(adds, null, out _), refused = null;
        string? updated = Lower(updates, errors ? ["objectid", "globalid", "isexception"] : null, out bool more);

        if (ours && (!errors || Has(adds) || Has(deletes) || more))
        {
            refused = errors
                ? $"'{layer.DisplayName}' shows where the fabric breaks a rule, and the server writes it. Only 'isException' of an error is changed."
                : $"'{layer.DisplayName}' shows what of the fabric is not validated, and the server writes it. Validate the fabric instead.";
        }
        else if (fabric.Definition.WrittenByServer.Contains(layer.LayerIndex) is false && fabrics.LoadOf(layer.ServiceId) is { Running: true })
        {
            refused = "Parcels are being loaded into this fabric. It is edited again when that is done.";
        }

        return (refused, added, updated);
    }

    private static bool Has(string? list) => !string.IsNullOrWhiteSpace(list) && list.Trim() is not ("[]" or "null");

    private static string? Lower(string? features, string[]? only, out bool more)
    {
        more = false;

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
            more |= only is not null && feature["geometry"] is not null;

            if (feature["attributes"] is not JsonObject bag)
            {
                continue;
            }

            foreach ((string name, JsonNode? value) in bag.ToList())
            {
                string lower = name.ToLowerInvariant();
                more |= only is not null && !only.Contains(lower);

                if (lower != name)
                {
                    bag.Remove(name);
                    bag[lower] = value;
                }
            }
        }

        return all?.ToJsonString();
    }

    /// <summary>Before the dirty areas layer is read: it shows what is dirty now.</summary>
    /// <param name="context">The request.</param>
    /// <param name="layer">The layer that is read.</param>
    /// <param name="cancellation">Cancellation.</param>
    /// <returns>When it does.</returns>
    public static async Task ShowAsync(HttpContext context, PublishedLayer layer, CancellationToken cancellation)
    {
        ArgumentNullException.ThrowIfNull(layer);
        ParcelFabrics fabrics = Fabrics(context);

        if (await fabrics.FindAsync(layer.ServiceId, cancellation).ConfigureAwait(false) is { } found && found.Definition.DirtyAreasLayerId == layer.LayerIndex
            && await context.RequestServices.GetRequiredService<CatalogFallback>().FindServiceAsync(layer.Folder, layer.ServiceName, cancellation).ConfigureAwait(false)
                is { Blind: false, Service: { } service }
            && await BranchVersioning.WholeAsync(context, service, cancellation).ConfigureAwait(false) is { } bound
            && await fabrics.OfAsync(bound, cancellation).ConfigureAwait(false) is { } fabric)
        {
            await fabrics.ShowDirtyAsync(fabric, cancellation).ConfigureAwait(false);
        }
    }
}
