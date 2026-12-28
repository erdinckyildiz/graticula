using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Threading;
using System.Threading.Tasks;
using Graticula.Api.ArcGis;
using Graticula.Cartography;
using Graticula.Catalog;
using Graticula.Features;
using Graticula.Geometries;
using Graticula.Parcels;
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

/// <summary>One kind of parcel a set-up asks for.</summary>
/// <param name="Name">What it is called.</param>
/// <param name="Administrative">Whether it covers other parcels.</param>
/// <param name="Strata">Whether its parcels lie over each other.</param>
/// <param name="PolygonLayerId">The layer its polygons are in already, or null for a new one.</param>
/// <param name="LineLayerId">The layer its lines are in already, or null for a new one.</param>
internal sealed record ParcelTypeRequest(string? Name, bool Administrative, bool Strata, int? PolygonLayerId, int? LineLayerId);

/// <summary>What a set-up of a parcel fabric sends.</summary>
/// <param name="Name">What the fabric is called.</param>
/// <param name="Wkid">The coordinate system, for a service that has no layer to take it from.</param>
/// <param name="Types">Every kind of parcel it is to have.</param>
internal sealed record ParcelSetupRequest(string? Name, int? Wkid, IReadOnlyList<ParcelTypeRequest>? Types);

/// <summary>What is made parcels of.</summary>
/// <param name="PolygonLayerId">The parcel type, by the layer of its polygons.</param>
/// <param name="Record">What the record that makes them is called.</param>
/// <param name="From">The service whose layer is copied, <c>folder/name</c>; null for the polygons of the type that no record made.</param>
/// <param name="FromLayer">Its layer.</param>
/// <param name="NameField">The field with the parcels' names.</param>
/// <param name="AreaField">The field with their stated areas.</param>
/// <param name="AreaUnit">The unit of those, by its code.</param>
internal sealed record ParcelLoadRequest(int PolygonLayerId, string? Record, string? From, int? FromLayer, string? NameField, string? AreaField, int? AreaUnit);

internal static partial class ParcelFabricEndpoints
{
    /// <summary>A field of a layer the fabric keeps.</summary>
    private sealed record Column(string Name, string Type, string Alias, int Length = 0, string? Domain = null)
    {
        public string Stored => Name.ToLowerInvariant();
    }

    private const int MostTypes = 50;

    private static readonly Dictionary<string, (int Code, string Name)[]> Domains = new()
    {
        ["PF_COGOType"] = [(1, "Entered"), (2, "From Geometry"), (3, "Computed")],
        ["PF_YesNo"] = [(0, "No"), (1, "Yes")],
        ["PF_AdjustmentConstraint"] = [(1, "XY free, Z constrained"), (2, "XYZ constrained")],
        ["PF_LabelPosition"] = [(1, "Right"), (2, "Left"), (3, "Centered")],
        ["PF_AreaUnits"] = [.. ParcelMeasures.AreaUnits.OrderBy(u => u.Key).Select(u => (u.Key, u.Value.Name))],
    };

    private static readonly Column CreatedBy = new("CreatedByRecord", "GUID", "Created By Record");
    private static readonly Column RetiredBy = new("RetiredByRecord", "GUID", "Retired By Record");
    private static readonly Column Retired = new("IsRetired", "Integer", "Is Retired", Domain: "PF_YesNo");
    private static readonly Column Floors = new("FloorOrder", "Integer", "Floor Order");

    private static readonly Column[] Cogo =
    [
        new("Direction", "Double", "Direction"), new("Distance", "Double", "Distance"), new("Radius", "Double", "Radius"), new("ArcLength", "Double", "Arc Length"),
        new("Radius2", "Double", "Radius2"), new("COGOType", "Integer", "COGO Type", Domain: "PF_COGOType"), new("IsCOGOGround", "Integer", "Is COGO Ground", Domain: "PF_YesNo"),
        new("Rotation", "Double", "Rotation"), new("Scale", "Double", "Scale"), new("DirectionAccuracy", "Double", "Direction Accuracy"),
        new("DistanceAccuracy", "Double", "Distance Accuracy"),
    ];

    private static readonly Column[] Ellipse =
    [
        new("EllipseMajor", "Double", "Error Ellipse Semi Major"), new("EllipseMinor", "Double", "Error Ellipse Semi Minor"),
        new("EllipseDirection", "Double", "Error Ellipse Direction"),
    ];

    private static readonly Column[] ParcelFields =
    [
        new("Name", "String", "Name", 255), CreatedBy, RetiredBy, new("StatedArea", "Double", "Stated Area"),
        new("StatedAreaUnit", "Integer", "Stated Area Unit", Domain: "PF_AreaUnits"), new("CalculatedArea", "Double", "Calculated Area"),
        new("MiscloseRatio", "Double", "Misclose Ratio"), new("MiscloseDistance", "Double", "Misclose Distance"),
        new("IsSeed", "Integer", "Is Seed", Domain: "PF_YesNo"), Retired,
    ];

    private static readonly Column[] LineFields =
        [CreatedBy, RetiredBy, new("ParentLineID", "GUID", "Parent Line ID"), .. Cogo, new("LabelPosition", "Integer", "Label Position", Domain: "PF_LabelPosition"), Retired];

    private static readonly Column[] ErrorFields =
    [
        new("OriginObjectClassName", "String", "Origin Object Class Name", 255), new("OriginObjectID", "Integer", "Origin Object ID"),
        new("DestinationObjectClassName", "String", "Destination Object Class Name", 255), new("DestinationObjectID", "Integer", "Destination Object ID"),
        new("RuleType", "Integer", "Rule Type"), new("RuleDescription", "String", "Rule Description", 255), new("IsException", "Integer", "Is Exception", Domain: "PF_YesNo"),
        new("Origin", "Integer", "Origin Layer"), new("OriginGuid", "GUID", "Origin GlobalID"), new("Destination", "Integer", "Destination Layer"),
        new("DestinationGuid", "GUID", "Destination GlobalID"),
    ];

    /// <summary>One layer of the fabric: which it is already, or what to make.</summary>
    private sealed record Part(string Key, int? LayerId, string Name, string Title, string Geometry, Column[] Fields);

    /// <summary>Maps the owner's set-up: <c>/admin/services/{name}/parcels</c>.</summary>
    /// <param name="app">The application.</param>
    public static void MapAdmin(WebApplication app)
    {
        ArgumentNullException.ThrowIfNull(app);
        app.MapGet("/admin/services/{name}/parcels", ReadSetupAsync);
        app.MapPost("/admin/services/{name}/parcels", SetUpAsync);
        app.MapDelete("/admin/services/{name}/parcels", TakeDownAsync);
        app.MapPost("/admin/services/{name}/parcels/load", LoadAsync);
        app.MapDelete("/admin/services/{name}/parcels/load", StopLoadAsync);
    }

    private static Task RefuseAsync(HttpContext context, int status, string message) =>
        Results.Json(new { error = new { code = status, message, details = Array.Empty<string>() } }, statusCode: status).ExecuteAsync(context);

    private static T Service<T>(HttpContext context) where T : notnull => context.RequestServices.GetRequiredService<T>();

    private static async Task<PublishedService?> OwnedAsync(
        HttpContext context, string name, string? folder, string does, PostgresLayerCatalog layers, CancellationToken cancellation)
    {
        string? at = string.IsNullOrWhiteSpace(folder) ? null : folder.Trim();
        return await Authorize.RequireAsync(context, Privilege.ContentPublishFeatures).ConfigureAwait(false)
            && await AdminEndpoints.ManagesServiceAsync(context, layers, at, name, does, cancellation).ConfigureAwait(false)
                ? await layers.FindServiceAsync(at, name, cancellation).ConfigureAwait(false) : null;
    }

    private static Task<SpatialUnit> UnitOfAsync(HttpContext context, int srid, CancellationToken cancellation) =>
        SpatialUnits.OfAsync(context.RequestServices.GetRequiredKeyedService<NpgsqlDataSource>(Program.DatastorePool), srid, cancellation);

    /// <summary>Why a service cannot have a fabric at all, or null.</summary>
    private static async Task<string?> RefusalAsync(HttpContext context, PublishedService service, CancellationToken cancellation) =>
        service.ViewOf is not null ? "A view has no parcel fabric of its own. Set it up on the service the view shows."
        : !string.Equals(service.Folder, FeatureServerMetadataWriter.HostedFolder, StringComparison.OrdinalIgnoreCase) || service.LayersAndTables.Any(l => !l.Definition.IsHosted)
            ? "A parcel fabric is kept in a hosted feature service. This one shows registered data."
        : await Service<UtilityNetworks>(context).FindAsync(service.Id, cancellation).ConfigureAwait(false) is not null
            ? "This service has a network. A parcel fabric is set up in a service of its own."
        : service.BranchVersionedAt is not null
            ? "The fabric's own layers are added to the service, which its versions do not allow. Turn versions off, set up the fabric, and turn them on again."
        : null;

    private static async Task ReadSetupAsync(
        HttpContext context, string name, string? folder, PostgresLayerCatalog layers, ParcelFabrics fabrics, ServiceContexts contexts, CancellationToken cancellation)
    {
        if (await OwnedAsync(context, name, folder, "see the parcel fabric of", layers, cancellation).ConfigureAwait(false) is not { } service)
        {
            return;
        }

        (ParcelDefinition Definition, DateTimeOffset ChangedAt)? found = await fabrics.FindAsync(service.Id, cancellation).ConfigureAwait(false);
        int? srid = SridOf(service, found?.Definition);
        JsonArray candidates = [];

        foreach (PublishedLayer layer in service.LayersAndTables.Where(l => !l.IsTable && found?.Definition.Types.All(t => t.PolygonLayerId != l.LayerIndex) != false))
        {
            if (Unfit(layer, polygon: true, srid) is null && !IsPart(found?.Definition, layer.LayerIndex)
                && KeptByServer(layer.Definition.Name, n => service.LayersAndTables.Any(l => l.Definition.Name.Equals(n, StringComparison.OrdinalIgnoreCase))) is null)
            {
                (_, LayerDescription described) = await contexts.GetAsync(layer, cancellation).ConfigureAwait(false);

                if (described.StoredOrdinates == GeometryOrdinates.None)
                {
                    candidates.Add((JsonNode)new JsonObject { ["id"] = layer.LayerIndex, ["name"] = layer.DisplayName });
                }
            }
        }

        JsonObject answer = new()
        {
            ["name"] = service.Name, ["folder"] = service.Folder,
            ["refusal"] = await RefusalAsync(context, service, cancellation).ConfigureAwait(false),
            ["definition"] = found is { } f ? JsonNode.Parse(f.Definition.Write()) : null, ["changedAt"] = found?.ChangedAt.ToUnixTimeMilliseconds(),
            ["srid"] = srid, ["polygonLayers"] = candidates, ["load"] = fabrics.LoadOf(service.Id)?.Say(),
            ["areaUnits"] = new JsonArray([.. ParcelMeasures.AreaUnits.OrderBy(u => u.Key).Select(u => (JsonNode)new JsonObject { ["code"] = u.Key, ["name"] = u.Value.Name })]),
        };

        if (srid is { } known)
        {
            SpatialUnit unit = await UnitOfAsync(context, known, cancellation).ConfigureAwait(false);
            answer["unit"] = new JsonObject { ["name"] = unit.Name, ["metres"] = unit.Metres, ["tolerance"] = unit.Millimetre };
        }

        if (found is { } it && await fabrics.OfAsync(service, cancellation).ConfigureAwait(false) is { } fabric)
        {
            JsonObject counts = [];

            foreach (ParcelType type in it.Definition.Types.Where(t => service.LayerOrTable(t.PolygonLayerId) is not null))
            {
                (long all, long loose) = await fabrics.CountAsync(fabric, type.PolygonLayerId, cancellation).ConfigureAwait(false);
                counts[type.PolygonLayerId.ToString(CultureInfo.InvariantCulture)] = new JsonObject { ["parcels"] = all, ["withoutRecord"] = loose };
            }

            answer["counts"] = counts;
        }

        await Results.Json(answer).ExecuteAsync(context).ConfigureAwait(false);
    }

    private static bool IsPart(ParcelDefinition? it, int layer) => it is not null
        && it.FeatureLayers.Concat(it.WrittenByServer).Concat([it.RecordsLayerId, it.AdjustmentPointsLayerId, it.AdjustmentLinesLayerId, it.AdjustmentVectorsLayerId]).Contains(layer);

    private static readonly string[] Worked =
        ["Dirty_Areas", "Point_Errors", "Line_Errors", "Polygon_Errors", "Adjustment_Points", "Adjustment_Lines", "Adjustment_Vectors", "Associations", "Subnetworks", "Rules"];

    /// <summary>
    /// What a layer is to the parcel fabric or the network of its service, when the server made it for itself: <c>work</c> for edits to
    /// validate, errors and the like, <c>records</c> for the plans of a fabric; null for a layer that is somebody's data. It is told by
    /// the name that a set-up finds the layer by again, so it holds after the fabric or the network was removed.
    /// </summary>
    /// <param name="name">The layer's own name, which is not the title that people see.</param>
    /// <param name="beside">Whether its service has a layer of a name.</param>
    /// <returns>It.</returns>
    internal static string? KeptByServer(string name, Func<string, bool> beside)
    {
        bool Of(string end) => name.EndsWith("_" + end, StringComparison.OrdinalIgnoreCase) && beside(name[..^end.Length] + Worked[0]);
        return Array.Exists(Worked, Of) ? "work" : Of("Records") ? "records" : null;
    }

    /// <summary>The one coordinate system of a service's layers, or null where there is none or more than one.</summary>
    private static int? SridOf(PublishedService service, ParcelDefinition? it)
    {
        if (it is not null && service.LayerOrTable(it.PointsLayerId) is { } points)
        {
            return points.Definition.Srid;
        }

        int[] all = [.. service.LayersAndTables.Where(l => !l.IsTable).Select(l => l.Definition.Srid).Distinct()];
        return all.Length == 1 ? all[0] : null;
    }

    /// <summary>Why a layer cannot be a kind of parcel, or null.</summary>
    private static string? Unfit(PublishedLayer? layer, bool polygon, int? srid) =>
        layer is null ? "The service has no such layer."
        : layer.IsTable || (polygon ? layer.GeometryType is not (GeometryKind.Polygon or GeometryKind.MultiPolygon)
            : layer.GeometryType is not (GeometryKind.LineString or GeometryKind.MultiLineString)) ? $"'{layer.DisplayName}' is not a layer of {(polygon ? "polygons" : "lines")}."
        : srid is { } at && layer.Definition.Srid != at ? $"'{layer.DisplayName}' is in the coordinate system {layer.Definition.Srid}, and the fabric is in {at}."
        : null;

    private static async Task TakeDownAsync(
        HttpContext context, string name, string? folder, PostgresLayerCatalog layers, ParcelFabrics fabrics, IAuditLog audit, CancellationToken cancellation)
    {
        if (await OwnedAsync(context, name, folder, "remove the parcel fabric of", layers, cancellation).ConfigureAwait(false) is not { } service)
        {
            return;
        }

        if (fabrics.LoadOf(service.Id) is { Running: true })
        {
            await RefuseAsync(context, 409, "Parcels are being loaded into it. Stop that first.").ConfigureAwait(false);
            return;
        }

        bool there = await fabrics.FindAsync(service.Id, cancellation).ConfigureAwait(false) is not null;
        await fabrics.DeleteAsync(service.Id, cancellation).ConfigureAwait(false);
        await AdminEndpoints.AuditAsync(context, audit, "service.parcels.delete", service.Name,
            AdminEndpoints.Detail(new { folder = service.Folder, there }), succeeded: true, cancellation).ConfigureAwait(false);
        await Results.Json(new { name = service.Name, removed = there }).ExecuteAsync(context).ConfigureAwait(false);
    }

    // ------------------------------------------------------------------------------------------------ making one

    private static async Task SetUpAsync(
        HttpContext context, string name, string? folder, ParcelSetupRequest request, PostgresLayerCatalog layers, ParcelFabrics fabrics, ServiceContexts contexts,
        IAuditLog audit, CancellationToken cancellation)
    {
        if (await OwnedAsync(context, name, folder, "set up a parcel fabric in", layers, cancellation).ConfigureAwait(false) is not { } service)
        {
            return;
        }

        ParcelDefinition? before = (await fabrics.FindAsync(service.Id, cancellation).ConfigureAwait(false))?.Definition;
        ParcelTypeRequest[] types = [.. (request.Types ?? []).Select(t => t with { Name = t.Name?.Trim() })];
        int? srid = SridOf(service, before) ?? types.Select(t => service.LayerOrTable(t.PolygonLayerId ?? -1)?.Definition.Srid).FirstOrDefault(s => s is not null)
            ?? (request.Wkid is { } asked ? ArcGisGeometryReader.Canonical(asked) : null);

        if (await WrongAsync(service, before, request.Name, types, srid, contexts, cancellation).ConfigureAwait(false) is { } wrong)
        {
            await RefuseAsync(context, 400, wrong).ConfigureAwait(false);
            return;
        }

        if (await SpatialUnits.DefinitionOfAsync(context.RequestServices.GetRequiredKeyedService<NpgsqlDataSource>(Program.DatastorePool), srid!.Value, cancellation).ConfigureAwait(false) is null)
        {
            await RefuseAsync(context, 400, $"The server does not know the coordinate system {srid}. Check the number.").ConfigureAwait(false);
            return;
        }

        SpatialUnit unit = await UnitOfAsync(context, srid.Value, cancellation).ConfigureAwait(false);

        if (unit.Name == "degrees")
        {
            await RefuseAsync(context, 400,
                $"Parcels are measured in a plane, and {srid} is in degrees. Use a projected coordinate system for the area, such as a national grid, a state plane or a UTM zone.")
                .ConfigureAwait(false);
            return;
        }

        Part[] parts = [.. PartsOf(service, before, types)];
        bool makes = parts.Any(p => p.LayerId is null);

        if ((before is null || makes ? await RefusalAsync(context, service, cancellation).ConfigureAwait(false) : null) is { } refusal)
        {
            await RefuseAsync(context, 409, refusal).ConfigureAwait(false);
            return;
        }

        (PublishedService now, int[] ids, (int Status, string Message)? stopped) = await MakeAsync(context, service, parts, srid.Value, layers, contexts, cancellation).ConfigureAwait(false);

        if (stopped is { } why)
        {
            await RefuseAsync(context, why.Status, why.Message).ConfigureAwait(false);
            return;
        }

        int Of(string key) => ids[Array.FindIndex(parts, p => p.Key == key)];
        ParcelDefinition made = new()
        {
            Name = string.IsNullOrWhiteSpace(request.Name) ? before?.Name ?? "Parcel Fabric" : request.Name.Trim(), Tolerance = unit.Millimetre, MetresPerUnit = unit.Metres,
            RecordsLayerId = Of("records"), PointsLayerId = Of("points"), ConnectionsLayerId = Of("connections"), AdjustmentPointsLayerId = Of("adjustmentPoints"),
            AdjustmentLinesLayerId = Of("adjustmentLines"), AdjustmentVectorsLayerId = Of("adjustmentVectors"), DirtyAreasLayerId = Of("dirty"),
            PointErrorsLayerId = Of("pointErrors"), LineErrorsLayerId = Of("lineErrors"), PolygonErrorsLayerId = Of("polygonErrors"),
            Types = [.. types.Select((t, i) => new ParcelType(t.Name!, Of($"polygons{i}"), Of($"lines{i}"), t.Administrative, t.Strata))],
        };
        await fabrics.SaveAsync(service.Id, made, cancellation).ConfigureAwait(false);
        await AdminEndpoints.AuditAsync(context, audit, "service.parcels", service.Name,
            AdminEndpoints.Detail(new { folder = service.Folder, types = made.Types.Select(t => t.Name), changed = before is not null }), succeeded: true, cancellation).ConfigureAwait(false);
        await Results.Json(new JsonObject { ["name"] = now.Name, ["folder"] = now.Folder, ["definition"] = JsonNode.Parse(made.Write()) }).ExecuteAsync(context).ConfigureAwait(false);
    }

    private static async Task<string?> WrongAsync(
        PublishedService service, ParcelDefinition? before, string? name, ParcelTypeRequest[] types, int? srid, ServiceContexts contexts, CancellationToken cancellation)
    {
        if (name is { Length: > 64 })
        {
            return "The name of the fabric has up to 64 characters.";
        }

        if (types.Length is 0 or > MostTypes)
        {
            return $"A parcel fabric has 1 to {MostTypes} parcel types, such as Lot.";
        }

        if (types.FirstOrDefault(t => string.IsNullOrWhiteSpace(t.Name) || t.Name.Length > 40) is not null)
        {
            return "Every parcel type has a name of 1 to 40 characters.";
        }

        if (types.GroupBy(t => t.Name, StringComparer.OrdinalIgnoreCase).FirstOrDefault(g => g.Count() > 1) is { } twice)
        {
            return $"Two parcel types are called '{twice.Key}'.";
        }

        if (types.SelectMany(t => (int?[])[t.PolygonLayerId, t.LineLayerId]).OfType<int>().GroupBy(i => i).FirstOrDefault(g => g.Count() > 1) is { } shared)
        {
            return $"'{service.LayerOrTable(shared.Key)?.DisplayName ?? shared.Key.ToString(CultureInfo.InvariantCulture)}' is given to two parcel types. Each has layers of its own.";
        }

        if (srid is null)
        {
            return "Say which coordinate system the fabric is in: 'wkid', a projected one.";
        }

        foreach (ParcelTypeRequest type in types)
        {
            foreach ((int? id, bool polygon) in ((int?, bool)[])[(type.PolygonLayerId, true), (type.LineLayerId, false)])
            {
                if (id is not { } given)
                {
                    continue;
                }

                PublishedLayer? layer = service.LayerOrTable(given);

                if (Unfit(layer, polygon, srid) is { } unfit)
                {
                    return $"The parcel type '{type.Name}' names layer {given}. {unfit}";
                }

                bool own = before is not null && (polygon ? before.OfPolygons(given) : before.OfLines(given)) is not null;

                if (!own && IsPart(before, given))
                {
                    return $"'{layer!.DisplayName}' has another part in the fabric already.";
                }

                (_, LayerDescription described) = await contexts.GetAsync(layer!, cancellation).ConfigureAwait(false);

                if (described.StoredOrdinates != GeometryOrdinates.None)
                {
                    return $"'{layer!.DisplayName}' keeps heights or measures, and the layers of a fabric here are flat. Copy it into a new parcel type instead.";
                }

                foreach (Column column in FieldsOf(type.Strata, polygon))
                {
                    if (described.Find(column.Stored) is { } there && KindOf(there.Type) != KindOf(column.Type))
                    {
                        return $"'{layer!.DisplayName}' has a field called '{there.Name}' of another type than the fabric needs. Rename it, or copy the layer into a new parcel type instead.";
                    }
                }
            }
        }

        return null;
    }

    private static string KindOf(FieldType type) => type switch
    {
        FieldType.Guid => "guid",
        FieldType.Text => "text",
        FieldType.SmallInteger or FieldType.Integer or FieldType.BigInteger or FieldType.Single or FieldType.Double => "number",
        FieldType.Date => "date",
        _ => type.ToString(),
    };

    private static string KindOf(string type) => type switch { "GUID" => "guid", "String" => "text", "Date" => "date", _ => "number" };

    private static Column[] FieldsOf(bool strata, bool polygon) => [.. polygon ? ParcelFields : LineFields, .. strata ? (Column[])[Floors] : []];

    /// <summary>The layers a fabric has, the ones that draw on top first.</summary>
    private static IEnumerable<Part> PartsOf(PublishedService service, ParcelDefinition? before, ParcelTypeRequest[] types)
    {
        const string Points = "esriGeometryPoint", Lines = "esriGeometryPolyline", Areas = "esriGeometryPolygon";

        Part One(string key, int? kept, string suffix, string title, string geometry, Column[] fields)
        {
            string name = $"{service.Name}_{suffix}";
            return new Part(key, kept is { } k && service.LayerOrTable(k) is not null ? k
                    : service.LayersAndTables.FirstOrDefault(l => l.Definition.Name.Equals(name, StringComparison.OrdinalIgnoreCase))?.LayerIndex,
                name, title, geometry, fields);
        }

        yield return One("pointErrors", before?.PointErrorsLayerId, "Point_Errors", "Point Errors", Points, ErrorFields);
        yield return One("lineErrors", before?.LineErrorsLayerId, "Line_Errors", "Line Errors", Lines, ErrorFields);
        yield return One("polygonErrors", before?.PolygonErrorsLayerId, "Polygon_Errors", "Polygon Errors", Areas, ErrorFields);
        yield return One("dirty", before?.DirtyAreasLayerId, "Dirty_Areas", "Dirty Areas", Areas,
            [new("Origin", "Integer", "Origin Layer"), new("OriginGuid", "GUID", "Origin GlobalID"), new("CreationDate", "Date", "Creation Date")]);
        yield return One("adjustmentVectors", before?.AdjustmentVectorsLayerId, "Adjustment_Vectors", "Adjustment Vectors", Lines, [new("PointID", "GUID", "Point ID")]);
        yield return One("adjustmentPoints", before?.AdjustmentPointsLayerId, "Adjustment_Points", "Adjustment Points", Points,
        [
            new("PointID", "GUID", "Point ID"), new("Name", "String", "Name", 255), new("Constrained", "String", "Constrained", 3), new("X", "Double", "X"),
            new("Y", "Double", "Y"), new("Z", "Double", "Z"), new("AdjustedX", "Double", "Adjusted X"), new("AdjustedY", "Double", "Adjusted Y"),
            new("AdjustedZ", "Double", "Adjusted Z"), new("XYAccuracy", "Double", "XY Accuracy"), new("ZAccuracy", "Double", "Z Accuracy"),
            new("XYUncertainty", "Double", "XY Uncertainty"), new("ZUncertainty", "Double", "Z Uncertainty"), new("StdDevE", "Double", "Standard Deviation East"),
            new("StdDevN", "Double", "Standard Deviation North"), new("StdDevUp", "Double", "Standard Deviation Up"), .. Ellipse,
            new("UpdateSource", "Integer", "Update Source", Domain: "PF_YesNo"),
        ]);
        yield return One("adjustmentLines", before?.AdjustmentLinesLayerId, "Adjustment_Lines", "Adjustment Lines", Lines,
        [
            new("PointID", "GUID", "Point ID"), new("LineID", "GUID", "Line ID"), new("Source", "String", "Source", 160), new("MeasurementType", "Integer", "Measurement Type"),
            new("Point1Name", "String", "Point 1 Name", 255), new("Point2Name", "String", "Point 2 Name", 255), new("Point3Name", "String", "Point 3 Name", 255),
            new("Measurement", "Double", "Measurement"), new("AdjustedMeasurement", "Double", "Adjusted Measurement"),
            new("MeasurementCorrection", "Double", "Measurement Correction"), new("MeasurementStdDev", "Double", "Measurement Standard Deviation"),
            new("AdjustedStdDev", "Double", "Adjusted Standard Deviation"), new("Residual", "Double", "Correction Standard Deviation"),
            new("NormalStatistic", "Double", "Standardised Normal Statistic"), new("StudentStatistic", "Double", "Standardised Student's t Statistic"),
            // Spelled as ArcGIS spells the field, which clients read by name.
            new("PelzerReliablity", "Double", "Pelzer's Reliability"), new("Outlier", "Integer", "Outlier", Domain: "PF_YesNo"),
        ]);
        yield return One("points", before?.PointsLayerId, "Points", "Points", Points,
        [
            CreatedBy, RetiredBy, new("Name", "String", "Name", 255), new("IsFixed", "Integer", "Fixed Shape", Domain: "PF_YesNo"),
            new("AdjustmentConstraint", "Integer", "Adjustment Constraint", Domain: "PF_AdjustmentConstraint"), new("Preserve", "Integer", "Preserve", Domain: "PF_YesNo"),
            new("X", "Double", "X"), new("Y", "Double", "Y"), new("Z", "Double", "Z"), new("XYAccuracy", "Double", "XY Accuracy"), new("ZAccuracy", "Double", "Z Accuracy"),
            new("XYUncertainty", "Double", "XY Uncertainty"), .. Ellipse, Retired,
        ]);
        yield return One("connections", before?.ConnectionsLayerId, "Connections", "Connections", Lines, [CreatedBy, RetiredBy, .. Cogo, Retired]);

        foreach (bool polygon in (bool[])[false, true])
        {
            for (int i = 0; i < types.Length; i++)
            {
                string name = types[i].Name!, plain = Plain(name) is { Length: > 0 } p ? p : $"Type_{i + 1}";
                int? kept = polygon ? types[i].PolygonLayerId
                    : types[i].LineLayerId ?? (types[i].PolygonLayerId is { } of ? before?.OfPolygons(of)?.LineLayerId : null);
                yield return One((polygon ? "polygons" : "lines") + i, kept, polygon ? plain : plain + "_Lines", polygon ? name : name + " Lines",
                    polygon ? Areas : Lines, FieldsOf(types[i].Strata, polygon));
            }
        }

        yield return One("records", before?.RecordsLayerId, "Records", "Records", Areas,
        [
            new("Name", "String", "Name", 255), new("RecordType", "Integer", "Record Type"), new("RecordedDate", "Date", "Recorded Date"),
            new("ParcelCount", "Integer", "Created Parcel Count"), new("RetiredParcelCount", "Integer", "Retired Parcel Count"),
        ]);
    }

    /// <summary>A name as the name of a table can have it.</summary>
    private static string Plain(string name)
    {
        StringBuilder made = new();

        foreach (char c in name.Replace('ı', 'i').Normalize(NormalizationForm.FormD))
        {
            if (char.IsAsciiLetterOrDigit(c))
            {
                made.Append(c);
            }
            else if (CharUnicodeInfo.GetUnicodeCategory(c) != UnicodeCategory.NonSpacingMark && made.Length > 0 && made[^1] != '_')
            {
                made.Append('_');
            }
        }

        return made.ToString().Trim('_');
    }

    private static async Task<(int Status, string Message)?> DoneAsync(HttpContext context, string otherwise, Func<Task> handler)
    {
        (int status, string? message) = await PortalEndpoints.InnerStatusAsync(context, handler).ConfigureAwait(false);
        return status is >= 200 and < 300 ? null : (status, message ?? otherwise);
    }

    private static async Task<(PublishedService Now, int[] Ids, (int Status, string Message)? Failed)> MakeAsync(
        HttpContext context, PublishedService service, Part[] parts, int srid, PostgresLayerCatalog layers, ServiceContexts contexts, CancellationToken cancellation)
    {
        Part[] missing = [.. parts.Where(p => p.LayerId is null)];

        if (missing.Length > 0)
        {
            (int status, string? message, _) = await PortalEndpoints.DefineLayersAsync(context, service.Name, srid,
            [
                .. missing.Select(p => JsonSerializer.SerializeToElement(new
                {
                    name = p.Name, type = "Feature Layer", geometryType = p.Geometry, spatialReference = new { wkid = srid },
                    fields = p.Fields.Select(f => f.Length > 0
                        ? (object)new { name = f.Stored, alias = f.Alias, type = "esriFieldType" + f.Type, nullable = true, length = f.Length }
                        : new { name = f.Stored, alias = f.Alias, type = "esriFieldType" + f.Type, nullable = true }),
                })),
            ], string.Empty, cancellation).ConfigureAwait(false);

            if (status is < 200 or >= 300)
            {
                return (service, [], (status, $"The fabric's own layers were not made: {message}"));
            }
        }

        PublishedService now = await layers.FindServiceAsync(service.Folder, service.Name, cancellation).ConfigureAwait(false) ?? service;
        int[] ids = [.. parts.Select(p => p.LayerId ?? now.LayersAndTables.First(l => l.Definition.Name.Equals(p.Name, StringComparison.OrdinalIgnoreCase)).LayerIndex)];
        IAdminCatalog catalog = Service<IAdminCatalog>(context);

        for (int i = 0; i < parts.Length; i++)
        {
            PublishedLayer layer = now.LayerOrTable(ids[i])!;
            (_, LayerDescription described) = await contexts.GetAsync(layer, cancellation).ConfigureAwait(false);

            if (GlobalIds.FieldOf(described.Fields) is null && await DoneAsync(context, $"GlobalIDs were not added to '{layer.DisplayName}'.",
                    () => HostedDataEndpoints.AddGlobalIdsAsync(context, layer.Definition.Name, layers, Service<PostGisImporter>(context), contexts,
                        Service<ITileCache>(context), catalog, Service<IAuditLog>(context), cancellation)).ConfigureAwait(false) is { } failed)
            {
                return (now, ids, failed);
            }

            foreach (Column column in parts[i].Fields.Where(f => described.Find(f.Stored) is null))
            {
                if (await DoneAsync(context, $"The field '{column.Stored}' was not added to '{layer.DisplayName}'.", async () =>
                    {
                        if (await HostedDataEndpoints.AddFieldToAsync(
                                context, layer, new HostedDataEndpoints.FieldDesign(column.Stored, column.Type switch { "String" => "Text", "GUID" => "Guid", var t => t }, true,
                                    column.Length > 0 ? column.Length : null, Alias: column.Alias),
                                Service<PostGisImporter>(context), contexts, Service<ITileCache>(context), catalog, Service<IAuditLog>(context), cancellation)
                                .ConfigureAwait(false) is not null)
                        {
                            context.Response.StatusCode = 201;
                        }
                    }).ConfigureAwait(false) is { } refused)
                {
                    return (now, ids, refused);
                }
            }
        }

        // The labels and the domains of the fields, beside whatever the owner has said about them already.
        now = await layers.FindServiceAsync(service.Folder, service.Name, cancellation).ConfigureAwait(false) ?? now;

        for (int i = 0; i < parts.Length; i++)
        {
            PublishedLayer layer = now.LayerOrTable(ids[i])!;
            List<FieldOverride> overrides = [.. layer.FieldOverrides];
            bool changed = false;

            foreach (Column column in parts[i].Fields)
            {
                int at = overrides.FindIndex(o => o.Column.Equals(column.Stored, StringComparison.OrdinalIgnoreCase));
                FieldOverride kept = at >= 0 ? overrides[at] : new FieldOverride(column.Stored, column.Alias, Hidden: false);

                if (column.Domain is { } domain && kept.Domain is null)
                {
                    kept = kept with { Domain = FieldDomain.Coded(domain, Domains[domain].Select(c => new CodedValue(DomainValue.Of(c.Code), c.Name))) };
                }
                else if (at >= 0)
                {
                    continue;
                }

                changed = true;

                if (at >= 0)
                {
                    overrides[at] = kept;
                }
                else
                {
                    overrides.Add(kept);
                }
            }

            if (changed)
            {
                await catalog.SetFieldOverridesAsync(layer.Id, overrides, cancellation).ConfigureAwait(false);
            }

            if (parts[i].LayerId is null)
            {
                await catalog.SetLayerTitleAsync(layer.Id, parts[i].Title, cancellation).ConfigureAwait(false);
                SymbologyWrite written = SymbologyConversion.Read(JsonSerializer.Serialize(new { renderer = Drawn(parts[i]) }), layer.RequireGeometryType());
                await catalog.SetSymbologyAsync(layer.Id, written.Canonical, cancellation).ConfigureAwait(false);
            }
        }

        // ADR-311 §5.1: a service that tracks its changes keeps the history of its new layers too.
        if (missing.Length > 0 && now.ChangeTracking
            && await ChangeTrackingFlags.StartHistoryAsync(context.RequestServices, now, [], cancellation).ConfigureAwait(false) is { } untracked)
        {
            return (now, ids, (409, untracked));
        }

        return (now, ids, null);
    }

    /// <summary>
    /// How a layer the server makes is drawn: parcels as pale faces with dark outlines, historic ones as thin grey outlines
    /// that do not hide what replaced them, and what is wrong or not validated in the two colours a network has them in.
    /// </summary>
    private static object Drawn(Part part)
    {
        static object Line(int r, int g, int b, double width, int a = 255, string style = "esriSLSSolid") =>
            new { type = "esriSLS", style, color = (int[])[r, g, b, a], width };
        static object Area(int r, int g, int b, int a, object outline) => new { type = "esriSFS", style = "esriSFSSolid", color = (int[])[r, g, b, a], outline };
        static object Dot(int r, int g, int b, double size, string style = "esriSMSCircle") =>
            new { type = "esriSMS", style, color = (int[])[r, g, b, 255], size, outline = new { color = (int[])[255, 255, 255, 255], width = 0.75 } };
        static object One(object symbol) => new { type = "simple", symbol };
        static object ByHistory(object current, object historic) => new
        {
            type = "uniqueValue", field1 = "isretired", defaultSymbol = current, defaultLabel = "Current",
            uniqueValueInfos = (object[])[new { value = "1", label = "Historic", symbol = historic }],
        };

        return part.Key switch
        {
            "pointErrors" => One(Dot(179, 38, 30, 9, "esriSMSDiamond")),
            "lineErrors" => One(Line(179, 38, 30, 3)),
            "polygonErrors" => One(Area(179, 38, 30, 40, Line(179, 38, 30, 1.5))),
            "dirty" => One(Area(122, 62, 157, 26, Line(122, 62, 157, 1.5))),
            "adjustmentVectors" => One(Line(0, 122, 194, 2)),
            "adjustmentPoints" => One(Dot(0, 122, 194, 7)),
            "adjustmentLines" => One(Line(0, 122, 194, 1, style: "esriSLSDash")),
            "points" => ByHistory(Dot(62, 62, 62, 5), Dot(170, 170, 170, 4)),
            "connections" => ByHistory(Line(0, 115, 76, 1.25, style: "esriSLSDash"), Line(170, 170, 170, 0.75, style: "esriSLSDash")),
            "records" => One(Area(255, 255, 255, 0, Line(133, 87, 35, 2))),
            _ when part.Key.StartsWith("lines", StringComparison.Ordinal) => ByHistory(Line(62, 62, 62, 1), Line(170, 170, 170, 0.75)),
            _ => ByHistory(Area(252, 236, 190, 120, Line(115, 98, 60, 1)), Area(200, 200, 200, 0, Line(170, 170, 170, 0.75))),
        };
    }

    // ------------------------------------------------------------------------------------------------ filling it

    private static async Task LoadAsync(
        HttpContext context, string name, string? folder, ParcelLoadRequest request, PostgresLayerCatalog layers, ParcelFabrics fabrics, ServiceContexts contexts,
        IAuditLog audit, CancellationToken cancellation)
    {
        if (await OwnedAsync(context, name, folder, "load parcels into", layers, cancellation).ConfigureAwait(false) is not { } service)
        {
            return;
        }

        if (await fabrics.OfAsync(service, cancellation).ConfigureAwait(false) is not { } fabric)
        {
            await RefuseAsync(context, 409, "The service has no parcel fabric yet. Set it up first.").ConfigureAwait(false);
            return;
        }

        if (fabric.Definition.OfPolygons(request.PolygonLayerId) is null || string.IsNullOrWhiteSpace(request.Record) || request.Record.Trim().Length > 255)
        {
            await RefuseAsync(context, 400, "Say which parcel type the parcels are of, by the layer of its polygons, and a name of 1 to 255 characters for the record that makes them.")
                .ConfigureAwait(false);
            return;
        }

        if (request.AreaUnit is { } unit && !ParcelMeasures.AreaUnits.ContainsKey(unit))
        {
            await RefuseAsync(context, 400, $"{unit} is not a unit of area.").ConfigureAwait(false);
            return;
        }

        PublishedLayer? from = null;
        string? nameField = null, areaField = null;

        if (!string.IsNullOrWhiteSpace(request.From))
        {
            int slash = request.From.LastIndexOf('/');
            string? at = slash > 0 ? request.From[..slash] : null;
            PublishedService? source = await layers.FindServiceAsync(at, request.From[(slash + 1)..], cancellation).ConfigureAwait(false);
            from = source?.LayerOrTable(request.FromLayer ?? 0);

            if (from is null || !await AdminEndpoints.ReadsAsync(context, from).ConfigureAwait(false))
            {
                if (from is null)
                {
                    await RefuseAsync(context, 404, $"There is no layer {request.FromLayer ?? 0} in '{request.From}'.").ConfigureAwait(false);
                }

                return;
            }

            if (Unfit(from, polygon: true, null) is { } unfit)
            {
                await RefuseAsync(context, 400, unfit).ConfigureAwait(false);
                return;
            }

            if (source!.Id == service.Id && IsPart(fabric.Definition, from.LayerIndex))
            {
                await RefuseAsync(context, 400, "This layer is a part of the fabric already.").ConfigureAwait(false);
                return;
            }

            (_, LayerDescription described) = await contexts.GetAsync(from, cancellation).ConfigureAwait(false);

            foreach (string? field in (string?[])[request.NameField, request.AreaField])
            {
                if (!string.IsNullOrWhiteSpace(field) && described.Find(field) is null)
                {
                    await RefuseAsync(context, 400, $"'{from.DisplayName}' has no field called '{field}'.").ConfigureAwait(false);
                    return;
                }
            }

            nameField = string.IsNullOrWhiteSpace(request.NameField) ? null : described.Find(request.NameField)?.Name;
            areaField = string.IsNullOrWhiteSpace(request.AreaField) ? null : described.Find(request.AreaField)?.Name;

            if (areaField is not null && KindOf(described.Find(areaField)!.Value.Type) != "number")
            {
                await RefuseAsync(context, 400, $"'{areaField}' is not a field of numbers.").ConfigureAwait(false);
                return;
            }
        }

        ParcelLoad load = new(request.PolygonLayerId, request.Record.Trim()) { From = from, NameField = nameField, AreaField = areaField, AreaUnit = request.AreaUnit };

        if (!fabrics.StartLoad(fabric, load))
        {
            await RefuseAsync(context, 409, "Parcels are being loaded into this fabric already.").ConfigureAwait(false);
            return;
        }

        await AdminEndpoints.AuditAsync(context, audit, "service.parcels.load", service.Name,
            AdminEndpoints.Detail(new { folder = service.Folder, type = request.PolygonLayerId, record = load.Record, from = request.From, fromLayer = request.FromLayer }),
            succeeded: true, cancellation).ConfigureAwait(false);
        await Results.Json(load.Say(), statusCode: StatusCodes.Status202Accepted).ExecuteAsync(context).ConfigureAwait(false);
    }

    private static async Task StopLoadAsync(
        HttpContext context, string name, string? folder, bool? dismiss, PostgresLayerCatalog layers, ParcelFabrics fabrics, CancellationToken cancellation)
    {
        if (await OwnedAsync(context, name, folder, "stop loading parcels into", layers, cancellation).ConfigureAwait(false) is { } service)
        {
            // One that has ended is not stopped; what it left to say can be put away.
            if (dismiss is true)
            {
                fabrics.ForgetLoad(service.Id);
            }
            else
            {
                fabrics.LoadOf(service.Id)?.Stop();
            }

            await Results.Json(fabrics.LoadOf(service.Id)?.Say() ?? new JsonObject()).ExecuteAsync(context).ConfigureAwait(false);
        }
    }
}
