using System;
using System.Linq;
using System.Collections.Generic;
using System.Globalization;
using Graticula.Geometries;

namespace Graticula.Api.ArcGis;

/// <summary>
/// The documents a MapServer publishes: the service, a layer, and a legend.
/// </summary>
/// <remarks>
/// <para>
/// <b>[ADR-041](../../docs/adr/ADR-041-the-map-renderer.md) §5.5, and it is the face
/// the owner asked for first.</b> ADR-004 §0 recorded their preference on
/// 2026-08-13 — *"Prefer ArcGIS MapServer capability"* — and it stayed unbuildable
/// while nothing could draw. It costs almost nothing now: a different spelling of
/// extent, size, format and layer list over the renderer WMS already uses.
/// </para>
/// <para>
/// <b>Written from the published ArcGIS REST API</b>, which is documentation rather
/// than an implementation. [CLAUDE.md](../../CLAUDE.md) §5 forbids reproducing
/// proprietary source; a documented wire format is exactly what a compatibility
/// surface is allowed to implement, and §51 keeps the vocabulary out of the core.
/// </para>
/// <para>
/// <b>What it does not claim.</b> No tile cache
/// (<c>singleFusedMapCache: false</c>), no dynamic layers, no time-aware map service
/// — this face draws what the catalogue holds, with each layer's stored symbology,
/// and says so rather than advertising capabilities the export handler would then
/// have to refuse.
/// </para>
/// </remarks>
public static class MapServerMetadataWriter
{
    /// <summary>The API version these documents claim.</summary>
    /// <remarks>The same one the FeatureServer face claims; one server, one version.</remarks>
    public const double CurrentVersion = FeatureServerMetadataWriter.CurrentVersion;

    /// <summary>The image formats <c>export</c> will write.</summary>
    /// <remarks>
    /// <b>The PNG spellings are aliases, not different encoders.</b> ArcGIS
    /// distinguishes PNG8, PNG24 and PNG32 by bit depth; this server writes one PNG
    /// and accepts all three names, because a client that asks for PNG24 and is
    /// refused has been refused over a detail it cannot act on. What it must never do
    /// is answer a JPEG request with a PNG, which is a different thing entirely.
    /// </remarks>
    public const string SupportedImageFormats = "PNG32,PNG24,PNG,JPG,JPEG";

    /// <summary>The service document at <c>/rest/services/{name}/MapServer</c>.</summary>
    /// <param name="layers">Its layers, in index order.</param>
    /// <param name="capabilities">What this service offers, comma-separated.</param>
    /// <param name="maximumWidth">The widest image export will draw.</param>
    /// <param name="maximumHeight">The tallest image export will draw.</param>
    /// <param name="maxRecordCount">What a query may return.</param>
    /// <param name="time">The union of the layers' time extents, or null when none has time.</param>
    /// <param name="description">The service's description, or null for none.</param>
    /// <param name="copyrightText">The service's credits — copyright and attribution — or null for none.</param>
    /// <param name="groups">Its group layers, listed with the feature layers by index as the FeatureServer lists them (D-296).</param>
    /// <param name="tables">Its tables — ADR-213 — which ArcGIS's map service lists beside its layers and draws nothing of.</param>
    /// <returns>The document.</returns>
    public static object Service(
        IReadOnlyList<FeatureServerMetadataWriter.ServiceLayer> layers,
        string capabilities,
        int maximumWidth,
        int maximumHeight,
        int maxRecordCount,
        (DateTimeOffset? From, DateTimeOffset? Until)? time = null,
        string? description = null,
        string? copyrightText = null,
        IReadOnlyList<FeatureServerMetadataWriter.ServiceGroup>? groups = null,
        IReadOnlyList<FeatureServerMetadataWriter.ServiceTable>? tables = null)
    {
        ArgumentNullException.ThrowIfNull(layers);
        ArgumentNullException.ThrowIfNull(capabilities);

        int srid = layers.Count > 0 ? layers[0].Srid : 4326;
        Envelope? extent = Union(layers);

        return new
        {
            currentVersion = CurrentVersion,
            serviceDescription = string.Empty,

            // <b>"Layers" is ArcGIS's own default map name</b> and several clients
            // print it in a table of contents. A server inventing something here puts
            // its own word in the client's user interface.
            mapName = "Layers",
            // The service's own description, as the FeatureServer document states it — where its data comes from (2026-10-12).
            description = description ?? string.Empty,
            // Its owner's credits, which every client shows in its attribution.
            copyrightText = copyrightText ?? string.Empty,
            supportsDynamicLayers = false,

            layers = Entries(layers, groups ?? []),
            tables = FeatureServerMetadataWriter.TablesOf(tables),

            spatialReference = Reference(srid),
            singleFusedMapCache = false,

            // <b>Initial and full are the same extent, deliberately.</b> ArcGIS lets
            // them differ so a service can open zoomed to somewhere interesting; this
            // server has no opinion about where that is, and inventing one would move
            // every client's first view for no reason it could see.
            initialExtent = Box(FeatureServerMetadataWriter.InitialOf(layers) ?? extent, srid),
            fullExtent = Box(extent, srid),

            minScale = 0,
            maxScale = 0,
            units = Units(srid),
            supportedImageFormatTypes = SupportedImageFormats,

            documentInfo = new
            {
                Title = string.Empty,
                Author = string.Empty,
                Comments = string.Empty,
                Subject = string.Empty,
                Category = string.Empty,
                Keywords = string.Empty,
            },

            capabilities,
            supportedQueryFormats = "JSON, geoJSON, PBF",
            exportTilesAllowed = false,
            supportsDatumTransformation = true,
            maxRecordCount,
            maxImageHeight = maximumHeight,
            maxImageWidth = maximumWidth,
            supportedExtensions = string.Empty,

            // <b>The union of its layers' time — V-73.</b> The Maps SDK's MapImageLayer reads the service's
            // timeInfo to offer a time slider; none was written, so a service whose layers had time was drawn
            // as if it had none.
            timeInfo = time is { } span
                ? new
                {
                    timeExtent = new long?[] { span.From?.ToUnixTimeMilliseconds(), span.Until?.ToUnixTimeMilliseconds() },
                    timeReference = (object?)null,
                    timeRelation = "esriTimeRelationOverlaps",
                    defaultTimeInterval = 0,
                    defaultTimeIntervalUnits = "esriTimeUnitsUnknown",
                    hasLiveData = false,
                }
                : null,
        };
    }

    /// <summary>One layer's document at <c>/rest/services/{name}/MapServer/{id}</c>.</summary>
    /// <param name="layer">The layer.</param>
    /// <param name="fields">Its columns, as the FeatureServer face describes them.</param>
    /// <param name="drawingInfo">Its symbology in Esri form, or null for none.</param>
    /// <param name="displayField">The column a client shows as a feature's name.</param>
    /// <param name="maxRecordCount">What a query may return.</param>
    /// <param name="hasLabels">Whether its stored style labels features.</param>
    /// <param name="capabilities">What this layer offers, comma-separated.</param>
    /// <param name="objectIdField">The layer's object id column, or null when it has none.</param>
    /// <param name="timeInfo">The layer's timeInfo, as the FeatureServer document writes it, or null.</param>
    /// <param name="archivingInfo">The layer's archivingInfo, as the FeatureServer document writes it, or null.</param>
    /// <param name="copyrightText">The service's credits — copyright and attribution — or null for none.</param>
    /// <param name="ordinates">The ordinates its geometries carry beyond X and Y.</param>
    /// <returns>The document.</returns>
    public static object Layer(
        FeatureServerMetadataWriter.ServiceLayer layer,
        IReadOnlyList<object> fields,
        object? drawingInfo,
        string? displayField,
        int maxRecordCount,
        bool hasLabels = false,
        string capabilities = "Map",
        string? objectIdField = null,
        object? timeInfo = null,
        object? archivingInfo = null,
        string? copyrightText = null,
        Graticula.Geometries.GeometryOrdinates ordinates = Graticula.Geometries.GeometryOrdinates.None)
    {
        ArgumentNullException.ThrowIfNull(fields);

        return new
        {
            currentVersion = CurrentVersion,
            id = layer.Id,
            name = layer.Name,
            type = "Feature Layer",

            // D-296: the group it sits in, as the service document says — a client reading one layer learns it here.
            parentLayerId = layer.ParentId ?? -1,
            description = string.Empty,
            geometryType = GeometryName(layer.GeometryType),

            // What the FeatureServer document of the same layer says. A client told nothing asks for both, and GeoJSON
            // with a measure is refused: RustGIS 0.13 could add no layer of a map service (2026-12-29).
            hasZ = (ordinates & Graticula.Geometries.GeometryOrdinates.Z) != 0,
            hasM = (ordinates & Graticula.Geometries.GeometryOrdinates.M) != 0,
            copyrightText = copyrightText ?? string.Empty,
            parentLayer = (object?)null,
            subLayers = Array.Empty<object>(),
            minScale = layer.MinScale,
            maxScale = layer.MaxScale,
            drawingInfo,
            defaultVisibility = true,
            extent = Box(layer.Extent, layer.Srid),
            hasAttachments = false,
            htmlPopupType = "esriServerHTMLPopupTypeNone",
            displayField = displayField ?? string.Empty,

            // <b>V-52.</b> Absent until 2026-09-23 while the FeatureServer document of the same layer had it, so a
            // MapImageLayer sublayer could not find the key its popups and selections join on.
            objectIdField,
            typeIdField = (string?)null,
            fields,
            relationships = Array.Empty<object>(),
            canModifyLayer = false,
            canScaleSymbols = false,

            // <b>Reported, not assumed.</b> This was hardcoded false for every layer
            // until the correctness gate read it against a layer whose stored style
            // has a `symbol` layer and does draw labels.
            hasLabels,
            capabilities,
            maxRecordCount,
            supportsStatistics = true,
            supportsAdvancedQueries = true,
            useStandardizedQueries = true, // FeatureServerMetadataWriter says why (2026-11-20).
            supportedQueryFormats = "JSON, geoJSON, PBF",
            isDataVersioned = false,

            // <b>The same layer's history, said here too — ADR-078, 2026-10-07.</b> `MapServer/{id}/query`
            // is the FeatureServer's handler and has answered `historicMoment` since history existed;
            // this document said nothing about it, which is the under-claim the FeatureServer
            // document had in `archivingInfo` until the SDK was pointed at it.
            isDataArchived = archivingInfo is not null,
            archivingInfo,

            // The FeatureServer document's own timeInfo for the same layer — V-73.
            timeInfo,
        };
    }

    /// <summary>A table's document at <c>/MapServer/{id}</c> — ADR-213.</summary>
    /// <param name="id">Its number in the service.</param>
    /// <param name="name">Its name.</param>
    /// <param name="fields">Its fields, as the layer document gives them.</param>
    /// <param name="displayField">The field a client labels a row with.</param>
    /// <param name="maxRecordCount">What a query may return.</param>
    /// <param name="capabilities">What it offers: <c>Query,Data</c>, or nothing under a ceiling.</param>
    /// <param name="objectIdField">The object id, or null.</param>
    /// <param name="copyrightText">The service's credits, or null.</param>
    /// <returns>The document.</returns>
    /// <remarks>
    /// <b>The keys a map service's table carries, and none of a layer's drawing ones</b> — no geometry type, extent,
    /// scales or drawing info, as the FeatureServer face's table document has none. Its query is the same handler's.
    /// </remarks>
    public static object Table(
        int id,
        string name,
        IReadOnlyList<object> fields,
        string? displayField,
        int maxRecordCount,
        string capabilities,
        string? objectIdField,
        string? copyrightText = null)
    {
        ArgumentNullException.ThrowIfNull(fields);

        return new
        {
            currentVersion = CurrentVersion,
            id,
            name,
            type = "Table",
            description = string.Empty,
            copyrightText = copyrightText ?? string.Empty,
            displayField = displayField ?? string.Empty,
            objectIdField,
            fields,
            relationships = Array.Empty<object>(),
            hasAttachments = false,
            capabilities,
            maxRecordCount,
            supportsStatistics = true,
            supportsAdvancedQueries = true,
            useStandardizedQueries = true, // FeatureServerMetadataWriter says why (2026-11-20).
            supportedQueryFormats = "JSON, geoJSON, PBF",
        };
    }

    /// <summary>
    /// The <c>export</c> answer when a client asks for JSON rather than the image.
    /// </summary>
    /// <remarks>
    /// <b>A client asking <c>f=json</c> wants to know where the picture goes</b>, not
    /// to receive it — the JavaScript API places an image element from this and then
    /// fetches the href. So the href must be an address the same client can request,
    /// which means the export URL it just sent with <c>f=image</c>.
    /// </remarks>
    /// <param name="href">Where the image can be fetched.</param>
    /// <param name="width">Its width.</param>
    /// <param name="height">Its height.</param>
    /// <param name="extent">What it covers.</param>
    /// <param name="srid">The CRS of that extent.</param>
    /// <param name="scale">The map scale denominator.</param>
    /// <returns>The document.</returns>
    public static object Export(
        string href, int width, int height, Envelope extent, int srid, double scale) => new
        {
            href,
            width,
            height,
            extent = Box(extent, srid),
            scale,
        };

    /// <summary>One layer's legend, for <c>/MapServer/legend</c>.</summary>
    /// <param name="layer">The layer.</param>
    /// <param name="entries">One per class, or one with an empty label.</param>
    /// <param name="width">A swatch's width.</param>
    /// <param name="height">A swatch's height.</param>
    /// <returns>The entry.</returns>
    public static object LegendLayer(
        FeatureServerMetadataWriter.ServiceLayer layer,
        IReadOnlyList<LegendEntry> entries,
        int width,
        int height)
    {
        ArgumentNullException.ThrowIfNull(entries);

        return new
        {
            layerId = layer.Id,
            layerName = layer.Name,
            layerType = "Feature Layer",
            minScale = layer.MinScale,
            maxScale = layer.MaxScale,

            // <b>One entry per class since 2026-08-25, which is
            // [Q-131](../../docs/open-questions.md)'s answer on this face.</b> The
            // label was empty here for as long as there was one swatch per layer,
            // because the swatch *was* the layer and a label would have repeated the
            // layer name beside it. A classified style has as many entries as classes
            // and each carries its own name -- which is the shape this response
            // already had and nothing was filling in.
            legend = entries.Select(entry => new
            {
                label = entry.Label,
                url = string.Empty,

                // <b>Inline, not a second request.</b> ArcGIS offers both; a client
                // that has to fetch a URL per entry makes one request per entry to
                // draw a table of contents, and the swatches are a few hundred bytes
                // each.
                imageData = Convert.ToBase64String(entry.Image),
                contentType = "image/png",
                height,
                width,
            }).ToArray(),
        };
    }

    /// <summary>One legend entry: a class's name and its picture.</summary>
    /// <param name="Label">What to call it, empty when the swatch is the whole layer.</param>
    /// <param name="Image">The PNG bytes.</param>
    public readonly record struct LegendEntry(string Label, byte[] Image);

    /// <summary>One <c>identify</c> hit.</summary>
    /// <param name="layerId">Which layer it came from.</param>
    /// <param name="layerName">That layer's name.</param>
    /// <param name="displayFieldName">The column a client shows as the name.</param>
    /// <param name="value">This feature's value in that column.</param>
    /// <param name="attributes">Its attributes.</param>
    /// <param name="geometryType">Its geometry's kind, or null when none was returned.</param>
    /// <param name="geometry">Its geometry, or null.</param>
    /// <returns>The result.</returns>
    public static object IdentifyResult(
        int layerId,
        string layerName,
        string displayFieldName,
        string value,
        IReadOnlyDictionary<string, object?> attributes,
        string? geometryType,
        object? geometry) => new
        {
            layerId,
            layerName,
            displayFieldName,
            value,
            attributes,
            geometryType,
            geometry,
        };

    /// <remarks>
    /// <b>Groups and layers as one list, ordered by index — D-296, 2026-10-14.</b> This listed the feature layers
    /// only, so a group the operator made, which the FeatureServer beside it lists, was nowhere in the map service:
    /// the reverse of ArcGIS, whose MapServer carries the groups and whose FeatureServer leaves them out. ArcGIS Pro
    /// builds its table of contents from this document and showed the group from neither face.
    /// </remarks>
    private static object[] Entries(
        IReadOnlyList<FeatureServerMetadataWriter.ServiceLayer> layers,
        IReadOnlyList<FeatureServerMetadataWriter.ServiceGroup> groups)
    {
        List<(int Id, object Entry)> entries = [];

        foreach (FeatureServerMetadataWriter.ServiceGroup group in groups)
        {
            entries.Add((group.Id, new
            {
                id = group.Id,
                name = group.Name,
                parentLayerId = group.ParentId ?? -1,
                defaultVisibility = true,
                subLayerIds = (object?)group.ChildIds.ToArray(),
                minScale = 0d,
                maxScale = 0d,
                type = "Group Layer",
                geometryType = (string?)null,
            }));
        }

        for (int i = 0; i < layers.Count; i++)
        {
            entries.Add((layers[i].Id, new
            {
                id = layers[i].Id,
                name = layers[i].Name,
                parentLayerId = layers[i].ParentId ?? -1,
                defaultVisibility = true,
                subLayerIds = (object?)null,
                minScale = layers[i].MinScale,
                maxScale = layers[i].MaxScale,
                type = "Feature Layer",
                geometryType = (string?)GeometryName(layers[i].GeometryType),
            }));
        }

        entries.Sort((a, b) => a.Id.CompareTo(b.Id));

        return [.. entries.Select(e => e.Entry)];
    }

    private static Envelope? Union(IReadOnlyList<FeatureServerMetadataWriter.ServiceLayer> layers)
    {
        Envelope whole = Envelope.Empty;

        foreach (FeatureServerMetadataWriter.ServiceLayer layer in layers)
        {
            if (layer.Extent is { IsEmpty: false } box)
            {
                whole = whole.IsEmpty ? box : whole.Union(box);
            }
        }

        return whole.IsEmpty ? null : whole;
    }

    private static object Reference(int srid) => new { wkid = srid, latestWkid = srid };

    private static object? Box(Envelope? extent, int srid) => extent is { } box
        ? new
        {
            xmin = box.MinX,
            ymin = box.MinY,
            xmax = box.MaxX,
            ymax = box.MaxY,
            spatialReference = Reference(srid),
        }
        : null;

    private static string Units(int srid) =>
        AxisOrder.IsGeographic(srid) ? "esriDecimalDegrees" : "esriMeters";

    /// <summary>An Esri geometry type name.</summary>
    /// <param name="kind">The geometry.</param>
    /// <returns>The name.</returns>
    public static string GeometryName(GeometryKind kind) => kind switch
    {
        GeometryKind.Point => "esriGeometryPoint",
        GeometryKind.MultiPoint => "esriGeometryMultipoint",
        GeometryKind.LineString or GeometryKind.MultiLineString => "esriGeometryPolyline",
        GeometryKind.Polygon or GeometryKind.MultiPolygon => "esriGeometryPolygon",
        _ => throw new ArgumentOutOfRangeException(
            nameof(kind),
            kind,
            "Every geometry kind needs a name here. A kind without one would be written as null, "
            + "and a client reads a null geometryType as a table rather than as a map layer."),
    };

    /// <summary>
    /// The scale denominator of an exported image.
    /// </summary>
    /// <remarks>
    /// <b>The same convention WMS publishes</b>, so the two faces of one renderer do
    /// not disagree about what 1:50,000 means: 0.28 mm per pixel, and degrees
    /// converted at 111,319.49 metres. A client comparing the scale in an export
    /// response with the scale in a WMS capabilities document is comparing the same
    /// number.
    /// </remarks>
    /// <param name="extent">What the image covers.</param>
    /// <param name="width">Its width in pixels.</param>
    /// <param name="srid">The CRS of the extent.</param>
    /// <returns>The denominator.</returns>
    public static double Scale(Envelope extent, int width, int srid) =>
        width <= 0
            ? 0
            : Graticula.Cartography.MapScale.Denominator(
                extent.Width / width, AxisOrder.IsGeographic(srid));

    /// <summary>A number as ArcGIS writes one in a URL.</summary>
    /// <param name="value">The number.</param>
    /// <returns>The text.</returns>
    public static string Number(double value) =>
        value.ToString("0.##########", CultureInfo.InvariantCulture);
}
