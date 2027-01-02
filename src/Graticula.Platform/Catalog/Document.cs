using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using Graticula.Platform.Identity;

namespace Graticula.Platform.Catalog;

/// <summary>
/// A document — ADR-188: a file somebody brought, kept as an item with an owner and a sharing scope.
/// </summary>
/// <param name="Id">32 lower-case hexadecimal characters, an ArcGIS item id's shape, as a web map's is.</param>
/// <param name="Title">What it is called.</param>
/// <param name="Snippet">A line saying what it is for, or null.</param>
/// <param name="Owner">Who owns it.</param>
/// <param name="OwnerName">The owner's account name.</param>
/// <param name="Sharing">Its scope.</param>
/// <param name="FileName">The name it was uploaded under, and is downloaded under.</param>
/// <param name="Kind">What this server decided the file is.</param>
/// <param name="Size">Its length in bytes.</param>
/// <param name="Created">When it was first uploaded.</param>
/// <param name="Modified">When its file or its description last changed.</param>
/// <param name="SharedWith">The groups it is shared with.</param>
/// <param name="SharedWithNames">The same groups, by name.</param>
/// <param name="DeleteProtected">Whether a delete is refused until its owner turns this off.</param>
/// <param name="Tags">The words it is found by.</param>
/// <param name="ContentFolder">The owner's content folder it is in, or null for the root.</param>
/// <param name="Description">What it is about at length, or null.</param>
/// <param name="HasThumbnail">Whether its owner gave it a picture — D-321, migration 121.</param>
/// <param name="Url">An app's or a link's address (ADR-264), or null.</param>
/// <param name="ContentFile">
/// Where a scene layer package above the document limit is, relative to the server directories; null for every
/// document whose bytes are in the store (ADR-274).
/// </param>
/// <param name="TypeKeywords">An app's or a link's type keywords (ADR-264), or null for its kind's own.</param>
public sealed record Document(
    string Id,
    string Title,
    string? Snippet,
    Guid Owner,
    string OwnerName,
    SharingScope Sharing,
    string FileName,
    DocumentKind Kind,
    long Size,
    DateTimeOffset Created,
    DateTimeOffset Modified,
    IReadOnlyList<Guid>? SharedWith = null,
    IReadOnlyList<string>? SharedWithNames = null,
    bool DeleteProtected = false,
    IReadOnlyList<string>? Tags = null,
    Guid? ContentFolder = null,
    string? Description = null,
    bool HasThumbnail = false,
    string? Url = null,
    IReadOnlyList<string>? TypeKeywords = null,
    string? ContentFile = null);

/// <summary>What a document is, decided by this server from its first bytes and its name — ADR-188 §5.3.</summary>
/// <param name="Name">The short name stored with it: <c>pdf</c>, <c>xlsx</c> and so on.</param>
/// <param name="MediaType">The content type it is served with.</param>
/// <param name="ArcGisType">The ArcGIS item type a portal client is told.</param>
/// <param name="Extension">The extension a download is named with.</param>
public sealed record DocumentKind(string Name, string MediaType, string ArcGisType, string Extension);

/// <summary>The rules a document is held to, in one place for the store and the endpoints.</summary>
public static class Documents
{
    /// <summary>The largest file accepted unless a deployment says otherwise: 64 MB (ADR-188 §5.6).</summary>
    public const long DefaultMaximumBytes = 64L * 1024 * 1024;

    /// <summary>The longest file name kept.</summary>
    public const int MaximumFileNameLength = 200;

    private static readonly DocumentKind Pdf = new("pdf", "application/pdf", "PDF", ".pdf");
    private static readonly DocumentKind Word = new(
        "docx", "application/vnd.openxmlformats-officedocument.wordprocessingml.document", "Microsoft Word", ".docx");
    private static readonly DocumentKind Excel = new(
        "xlsx", "application/vnd.openxmlformats-officedocument.spreadsheetml.sheet", "Microsoft Excel", ".xlsx");
    private static readonly DocumentKind PowerPoint = new(
        "pptx", "application/vnd.openxmlformats-officedocument.presentationml.presentation", "Microsoft Powerpoint", ".pptx");
    private static readonly DocumentKind Csv = new("csv", "text/csv", "CSV", ".csv");
    private static readonly DocumentKind Png = new("png", "image/png", "Image", ".png");
    private static readonly DocumentKind Jpeg = new("jpeg", "image/jpeg", "Image", ".jpg");
    private static readonly DocumentKind Gif = new("gif", "image/gif", "Image", ".gif");
    private static readonly DocumentKind WebP = new("webp", "image/webp", "Image", ".webp");

    // ADR-257: the data files a portal client adds as items before it publishes them, kept as documents as a CSV is.
    private static readonly DocumentKind Shapefile = new("shapefile", "application/zip", "Shapefile", ".zip");
    private static readonly DocumentKind FileGeodatabase = new("filegdb", "application/zip", "File Geodatabase", ".zip");
    private static readonly DocumentKind GeoJson = new("geojson", "application/geo+json", "GeoJson", ".geojson");

    // ADR-263: what a layer's export becomes when the portal's export makes it an item — ADR-106's packaging, by its name.
    private static readonly DocumentKind GeoPackage = new("geopackage", "application/geopackage+sqlite3", "GeoPackage", ".gpkg");
    private static readonly DocumentKind Kml = new("kml", "application/vnd.google-earth.kml+xml", "KML", ".kml");
    private static readonly DocumentKind CsvCollection = new("csvcollection", "application/zip", "CSV Collection", ".zip");
    private static readonly DocumentKind FeatureCollection = new("featurecollection", "application/json", "Feature Collection", ".json");

    // ADR-376: what the analysis tasks read and answer as files. ArcGIS's own item types: a trained model, the images cut to
    // train one, spectra by name, and an extract's KML files. All but the first are zips, told apart by the type they are
    // added as.
    private static readonly DocumentKind DeepLearningPackage = new("dlpk", "application/zip", "Deep Learning Package", ".dlpk");
    private static readonly DocumentKind ImageCollection = new("imagecollection", "application/zip", "Image Collection", ".zip");
    private static readonly DocumentKind SpectralLibrary = new("spectrallibrary", "application/zip", "Spectral Library", ".zip");
    private static readonly DocumentKind KmlCollection = new("kmlcollection", "application/zip", "KML Collection", ".zip");

    /// <summary>Whether a document is a trained deep learning model (ADR-376).</summary>
    /// <param name="kind">The document's kind.</param>
    /// <returns>Whether it is.</returns>
    public static bool IsDeepLearningPackage(DocumentKind kind) => kind == DeepLearningPackage;

    // ADR-383: a group's items in one file, as Export Group Content writes it.
    private static readonly DocumentKind ExportPackage = new("epk", "application/zip", "Export Package", ".epk");

    /// <summary>The kind a group's exported content is kept as (ADR-383).</summary>
    public static DocumentKind ExportPackageKind => ExportPackage;

    /// <summary>Whether a document is a group's exported content (ADR-383).</summary>
    /// <param name="kind">The document's kind.</param>
    /// <returns>True for an export package.</returns>
    public static bool IsExportPackage(DocumentKind kind) => kind == ExportPackage;

    /// <summary>Whether a document of this kind may be larger than a document, up to the package limit (ADR-274).</summary>
    /// <param name="kind">The document's kind.</param>
    /// <returns>True for a scene, a 3D Tiles archive, a deep learning package and a group's content.</returns>
    public static bool MayBeLarge(DocumentKind kind) => IsThreeDPackage(kind) || IsDeepLearningPackage(kind) || IsExportPackage(kind);

    /// <summary>Whether a file of this name may be larger than a document (ADR-274).</summary>
    /// <param name="fileName">The file's name.</param>
    /// <returns>True for the four packages.</returns>
    public static bool MayBeLarge(string fileName) =>
        Path.GetExtension(fileName)?.ToLowerInvariant() is ".slpk" or ".3tz" or ".dlpk" or ".epk";

    // ADR-264: an app or a link is a document whose content is its JSON and which may carry a URL.
    private static readonly DocumentKind Dashboard = new("dashboard", "application/json", "Dashboard", ".json");
    private static readonly DocumentKind WebExperience = new("webexperience", "application/json", "Web Experience", ".json");
    private static readonly DocumentKind WebMappingApplication = new("webmappingapplication", "application/json", "Web Mapping Application", ".json");
    private static readonly DocumentKind Form = new("form", "application/json", "Form", ".json");
    private static readonly DocumentKind StoryMap = new("storymap", "application/json", "StoryMap", ".json");

    /// <summary>
    /// Which kind of its item type an app is, by its type keywords — ADR-384 §5.7: <c>story</c>, <c>briefing</c> or
    /// <c>collection</c> for a StoryMap, <c>site</c> or <c>sitepage</c> for either type of one (ADR-386), <c>instantapp</c> for a Web Mapping Application made with Instant Apps.
    /// </summary>
    /// <param name="document">The document.</param>
    /// <returns>The kind, or null where the item type says it all.</returns>
    public static string? VariantOf(Document document)
    {
        ArgumentNullException.ThrowIfNull(document);

        bool Has(string keyword) => document.TypeKeywords?.Contains(keyword, StringComparer.OrdinalIgnoreCase) == true;

        if (document.Kind == StoryMap)
        {
            return Has("storymapbriefing") || Has("alphabriefing") ? "briefing" : Has("storymapcollection") ? "collection" : "story";
        }

        if (document.Kind == Site || document.Kind == HubSite)
        {
            return "site";
        }

        if (document.Kind == SitePage || document.Kind == HubPage)
        {
            return "sitepage";
        }

        return document.Kind == WebMappingApplication && Has("instantApp") ? "instantapp" : null;
    }

    // ADR-385: a Jupyter notebook. Its content is the .ipynb file, which is JSON, so it is read and written as an app's is.
    private static readonly DocumentKind Notebook = new("notebook", "application/json", "Notebook", ".ipynb");

    /// <summary>Whether a document is a notebook (ADR-385).</summary>
    /// <param name="kind">The document's kind.</param>
    /// <returns>Whether it is.</returns>
    public static bool IsNotebook(DocumentKind kind) => kind == Notebook;

    // ADR-386: a site and its pages, as ArcGIS Enterprise Sites and ArcGIS Hub write them — one document, two item types each.
    private static readonly DocumentKind Site = new("site", "application/json", "Site Application", ".json");
    private static readonly DocumentKind SitePage = new("sitepage", "application/json", "Site Page", ".json");
    private static readonly DocumentKind HubSite = new("hubsite", "application/json", "Hub Site Application", ".json");
    private static readonly DocumentKind HubPage = new("hubpage", "application/json", "Hub Page", ".json");

    /// <summary>Whether a document is a site, of either of its item types (ADR-386).</summary>
    /// <param name="kind">The document's kind.</param>
    /// <returns>Whether it is.</returns>
    public static bool IsSite(DocumentKind kind) => kind == Site || kind == HubSite;

    // ADR-387: a workflow, the templates its jobs are created from. Its jobs are in tables of their own.
    private static readonly DocumentKind Workflow = new("workflow", "application/json", WorkflowType, ".json");

    /// <summary>The item type of a workflow, which is Graticula's own — ADR-387 §5.1.</summary>
    public const string WorkflowType = "Workflow";

    /// <summary>Whether a document is a workflow (ADR-387).</summary>
    /// <param name="kind">The document's kind.</param>
    /// <returns>Whether it is.</returns>
    public static bool IsWorkflow(DocumentKind kind) => kind == Workflow;

    // ADR-403: a data quality check, its rules. Its runs are in a table of their own, and what it finds in a layer.
    private static readonly DocumentKind Quality = new("qualitycheck", "application/json", QualityType, ".json");

    /// <summary>The item type of a data quality check, which is Graticula's own — ADR-403 §5.1.</summary>
    public const string QualityType = "Data Quality Check";

    // ADR-404: a scheduled report, its parts and whom it is sent to. Its runs and their files are in a table of their own.
    private static readonly DocumentKind Report = new("scheduledreport", "application/json", ReportType, ".json");

    /// <summary>The item type of a scheduled report, which is Graticula's own — ADR-404 §5.1.</summary>
    public const string ReportType = "Scheduled Report";

    /// <summary>Whether a document is a scheduled report (ADR-404).</summary>
    /// <param name="kind">The document's kind.</param>
    /// <returns>Whether it is.</returns>
    public static bool IsReport(DocumentKind kind) => kind == Report;

    /// <summary>Whether a document is a data quality check (ADR-403).</summary>
    /// <param name="kind">The document's kind.</param>
    /// <returns>Whether it is.</returns>
    public static bool IsQuality(DocumentKind kind) => kind == Quality;

    // ADR-388: a graph, the types its entities and relationships are of. They themselves are in tables of their own.
    private static readonly DocumentKind Knowledge = new("knowledge", "application/json", KnowledgeType, ".json");

    /// <summary>The item type of a knowledge graph — ADR-388 §5.1.</summary>
    public const string KnowledgeType = "Knowledge Graph";

    /// <summary>Whether a document is a knowledge graph (ADR-388).</summary>
    /// <param name="kind">The document's kind.</param>
    /// <returns>Whether it is.</returns>
    public static bool IsKnowledge(DocumentKind kind) => kind == Knowledge;

    // ADR-344 §5.3: a set of MCP tools offered at an address of its own, /mcp/{id}. Its content is { "tools": [names] }.
    // Graticula's own type: ArcGIS 12.2's MCP catalogs are server items whose type its public documentation does not name.
    private static readonly DocumentKind McpCatalog = new("mcpcatalog", "application/json", McpCatalogType, ".json");

    /// <summary>The item type of an MCP catalog — ADR-344 §5.3.</summary>
    public const string McpCatalogType = "MCP Catalog";

    // ADR-269: a scene layer package — a zip of I3S resources, Pro's or this server's own — kept as a file and served as
    // a SceneServer from it. Listed as the scene service it serves; Pro adds it as a "Scene Package" (ScenePackageType).
    private static readonly DocumentKind ScenePackage = new("slpk", "application/octet-stream", "Scene Service", ".slpk");

    // ADR-278: a 3D Tiles archive — a zip of an OGC 3D Tiles tileset, tileset.json at its root — kept as a file and served
    // from it. Listed as the 3D tiles service it serves, as a scene layer package is listed as its scene service.
    // "3DTiles Service", with no space: the type of ArcGIS Online's hosted 3D tiles items, read from a public one on
    // 2026-11-07 (ADR-281 §4). It was "3D Tiles Service" until then, an inference that was wrong.
    private static readonly DocumentKind TilesArchive = new("3tz", "application/octet-stream", "3DTiles Service", ".3tz");

    // ADR-280: a 3D object layer — models placed in the scene and edited there — whose features and models are the item's
    // own resources, served as a FeatureServer of multipatch features. Made by the server, never uploaded.
    private static readonly DocumentKind MeshLayer = new("meshlayer", "application/json", "Feature Service", ".json");

    // ADR-322: a network analysis service — its content is its definition (name, line layer, field mapping), served as an
    // NAServer. Made by the server, never uploaded. "Network Analysis Service" with the keywords Tool, Service, Network
    // Analysis Service, ArcGIS Server is ArcGIS's item type for a routing service, from the public item-type list
    // (https://developers.arcgis.com/rest/users-groups-and-items/items-and-item-types/, read 2026-12-08).
    private static readonly DocumentKind NetworkService = new("networkservice", "application/json", "Network Analysis Service", ".json");

    /// <summary>Whether a kind is a network analysis service (ADR-322).</summary>
    /// <param name="kind">The kind.</param>
    /// <returns>True for a network analysis service.</returns>
    public static bool IsNetworkService(DocumentKind kind) => kind == NetworkService;

    /// <summary>The kind a network analysis service is kept as (ADR-322).</summary>
    public static DocumentKind NetworkServiceKind => NetworkService;

    /// <summary>
    /// Whether a kind is a service whose content is its definition rather than a file — a locator, a stream service, a
    /// network analysis service: shared, deleted and listed in the recycle bin as the service it is.
    /// </summary>
    /// <param name="kind">The kind.</param>
    /// <returns>True for a definition.</returns>
    public static bool IsDefinition(DocumentKind kind) => kind == Locator || kind == StreamService || kind == NetworkService;

    /// <summary>
    /// What the recycle bin records a document as: its ArcGIS type for a definition or a hosted 3D layer — a scene layer
    /// package, a 3D Tiles archive — (the type a portal client is told when it lists the bin, and Studio names it by),
    /// <c>document</c> for every other.
    /// </summary>
    /// <param name="kind">The kind.</param>
    /// <returns>The recycle entry's kind.</returns>
    public static string RecycleKindOf(DocumentKind kind) => IsDefinition(kind) || IsThreeDPackage(kind) ? kind.ArcGisType : "document";

    /// <summary>The type keywords a network analysis service's item carries, as ArcGIS's item-type list gives them.</summary>
    public static IReadOnlyList<string> NetworkServiceKeywords { get; } = ["Tool", "Service", "Network Analysis Service", "ArcGIS Server"];

    // ADR-326: a point-address locator — a field map over a point layer, served as a GeocodeServer from an index this
    // server builds. Its content is its definition; made by the server, never uploaded. "Geocoding Service" is ArcGIS's
    // item type for a locator service.
    private static readonly DocumentKind Locator = new("locator", "application/json", "Geocoding Service", ".json");

    /// <summary>Whether a kind is a point-address locator (ADR-326).</summary>
    /// <param name="kind">The kind.</param>
    /// <returns>True for a locator.</returns>
    public static bool IsLocator(DocumentKind kind) => kind == Locator;

    /// <summary>The kind a point-address locator is kept as (ADR-326).</summary>
    public static DocumentKind LocatorKind => Locator;
    // ADR-324: a stream service — its content is the stream's definition (fields, geometry, track), served as a
    // StreamServer and fed over HTTP. Made by the server, never uploaded.
    private static readonly DocumentKind StreamService = new("streamservice", "application/json", "Stream Service", ".json");

    /// <summary>Whether a kind is a stream service (ADR-324).</summary>
    /// <param name="kind">The kind.</param>
    /// <returns>True for a stream service.</returns>
    public static bool IsStreamService(DocumentKind kind) => kind == StreamService;

    /// <summary>The kind a stream service is kept as (ADR-324).</summary>
    public static DocumentKind StreamServiceKind => StreamService;

    /// <summary>Whether a kind is a 3D object layer (ADR-280).</summary>
    /// <param name="kind">The kind.</param>
    /// <returns>True for a mesh layer.</returns>
    public static bool IsMeshLayer(DocumentKind kind) => kind == MeshLayer;

    /// <summary>The kind a 3D object layer is kept as (ADR-280).</summary>
    public static DocumentKind MeshLayerKind => MeshLayer;

    /// <summary>Whether a kind is a 3D Tiles archive, served as a 3DTilesServer (ADR-278).</summary>
    /// <param name="kind">The kind.</param>
    /// <returns>True for an archive.</returns>
    public static bool IsTilesArchive(DocumentKind kind) => kind == TilesArchive;

    /// <summary>Whether a kind is a 3D package served from its zip — a scene layer package or a 3D Tiles archive.</summary>
    /// <param name="kind">The kind.</param>
    /// <returns>True for either.</returns>
    public static bool IsThreeDPackage(DocumentKind kind) => kind == ScenePackage || kind == TilesArchive;

    /// <summary>The item type Pro and the portal API add a scene layer package as (ADR-269).</summary>
    public const string ScenePackageType = "Scene Package";

    /// <summary>Whether a kind is a scene layer package, served as a SceneServer (ADR-269).</summary>
    /// <param name="kind">The kind.</param>
    /// <returns>True for a package.</returns>
    public static bool IsScenePackage(DocumentKind kind) => kind == ScenePackage;

    // ADR-269: a web scene is the 3D twin of a web map, a JSON document the Maps SDK and Pro read and write as an item.
    private static readonly DocumentKind WebScene = new("webscene", "application/json", "Web Scene", ".json");
    private static readonly DocumentKind FeatureServiceLink = new("featureservicelink", "application/json", "Feature Service", ".json");
    private static readonly DocumentKind MapServiceLink = new("mapservicelink", "application/json", "Map Service", ".json");
    private static readonly DocumentKind VectorTileServiceLink = new("vectortileservicelink", "application/json", "Vector Tile Service", ".json");
    private static readonly DocumentKind ImageServiceLink = new("imageservicelink", "application/json", "Image Service", ".json");
    private static readonly DocumentKind DocumentLink = new("documentlink", "application/json", "Document Link", ".json");

    /// <summary>The largest picture a document keeps as its thumbnail: 1 MB, ArcGIS's limit on an item's.</summary>
    public const int MaximumThumbnailBytes = 1 << 20;

    /// <summary>
    /// What a thumbnail is, from its first bytes alone — a PNG, JPEG, GIF or WebP picture — or null. D-321.
    /// </summary>
    /// <remarks>
    /// <b>By signature only.</b> A thumbnail has no name anybody chose, and the bytes are served back with the type this
    /// decides, so a file that is not a picture is never sent to a browser as one.
    /// </remarks>
    /// <param name="head">Its first bytes.</param>
    /// <returns>The kind, or null when it is not one of the four.</returns>
    public static DocumentKind? RecognisePicture(ReadOnlySpan<byte> head) =>
        head.StartsWith(PngSignature) ? Png
        : head.StartsWith(JpegSignature) ? Jpeg
        : head.StartsWith("GIF87a"u8) || head.StartsWith("GIF89a"u8) ? Gif
        : head.Length >= 12 && head[..4].SequenceEqual("RIFF"u8) && head[8..12].SequenceEqual("WEBP"u8) ? WebP
        : null;

    /// <summary>Every kind accepted, by its stored name.</summary>
    public static IReadOnlyList<DocumentKind> Accepted { get; } = [Pdf, Word, Excel, PowerPoint, Csv, Png, Jpeg, Gif, WebP, ScenePackage, TilesArchive];

    /// <summary>
    /// The data kinds kept only when the upload names its item type (ADR-257): a zipped shapefile, a zipped file
    /// geodatabase and GeoJSON, which the portal's <c>addItem</c> declares and Studio's own picker does not offer.
    /// </summary>
    public static IReadOnlyList<DocumentKind> Data { get; } = [Shapefile, FileGeodatabase, GeoJson];

    /// <summary>The files the analysis tasks read and answer, kept as items (ADR-376).</summary>
    public static IReadOnlyList<DocumentKind> Analysis { get; } = [DeepLearningPackage, ImageCollection, SpectralLibrary, KmlCollection, ExportPackage];

    /// <summary>The kinds an export's file is kept as when the portal's export makes it an item (ADR-263): not uploaded.</summary>
    public static IReadOnlyList<DocumentKind> Exports { get; } = [GeoPackage, Kml, CsvCollection, FeatureCollection];

    /// <summary>
    /// The kinds a portal client adds with a <c>text</c> or a <c>url</c> rather than a file (ADR-264): apps, and services
    /// and documents elsewhere, registered by their address.
    /// </summary>
    public static IReadOnlyList<DocumentKind> Apps { get; } =
        [Dashboard, WebExperience, WebMappingApplication, Form, StoryMap, WebScene, FeatureServiceLink, MapServiceLink,
         VectorTileServiceLink, ImageServiceLink, DocumentLink, McpCatalog, Notebook, Site, SitePage, HubSite, HubPage, Workflow, Knowledge, Quality, Report];

    /// <summary>The app or link kind an ArcGIS item type names, or null for one that is not (ADR-264).</summary>
    /// <param name="arcGisType">The item type as a portal client sends it.</param>
    /// <returns>The kind, or null.</returns>
    public static DocumentKind? AppOfType(string? arcGisType) =>
        Apps.FirstOrDefault(kind => string.Equals(kind.ArcGisType, arcGisType?.Trim(), StringComparison.OrdinalIgnoreCase));

    /// <summary>Whether a kind is an app or a link — content that is its JSON, kept without a file of its own (ADR-264).</summary>
    /// <param name="kind">The kind.</param>
    /// <returns>True for an app or a link.</returns>
    public static bool IsApp(DocumentKind kind) => Apps.Contains(kind);

    /// <summary>
    /// Whether a kind is a link — a service or a document elsewhere, registered by its address — rather than an app whose
    /// item may also carry the address it launches at (ADR-264's review).
    /// </summary>
    /// <param name="kind">The kind.</param>
    /// <returns>True for a link.</returns>
    public static bool IsLink(DocumentKind kind) =>
        kind == FeatureServiceLink || kind == MapServiceLink || kind == VectorTileServiceLink || kind == ImageServiceLink
        || kind == DocumentLink;

    /// <summary>The kind stored under a name, or null for a name this build does not know.</summary>
    /// <param name="name">The stored name.</param>
    /// <returns>The kind.</returns>
    public static DocumentKind? Named(string? name)
    {
        foreach (DocumentKind kind in Accepted.Concat(Data).Concat(Analysis).Concat(Exports).Concat(Apps).Append(MeshLayer).Append(Locator).Append(StreamService).Append(NetworkService))
        {
            if (string.Equals(kind.Name, name, StringComparison.Ordinal))
            {
                return kind;
            }
        }

        return null;
    }

    /// <summary>
    /// Decides what a file is from its first bytes and its extension together, or why it is refused.
    /// </summary>
    /// <remarks>
    /// <para>
    /// <b>Both, never the client's content type.</b> The signature says what the bytes are; the extension says what
    /// the person meant. A PDF named <c>.xlsx</c> is refused rather than guessed at, because a file that is not what
    /// it says is the shape an attack takes and an honest mistake is cheap to correct.
    /// </para>
    /// <para>
    /// <b>CSV is the one kind without a signature</b>, so it is accepted only when the head is valid
    /// UTF-8 with no NUL and does not open like markup — a file beginning <c>&lt;</c> is HTML, SVG or XML whatever its
    /// name says, and every one of those is something a browser may run (ADR-188 §5.3).
    /// </para>
    /// <para>
    /// <b>A declared type is believed only where the bytes agree (ADR-257).</b> A <c>.zip</c> is a shapefile or a file
    /// geodatabase only when it was added as one, and what is inside it is the caller's to check, since this sees only
    /// the head. GeoJSON is plain text opening with <c>{</c>, named <c>.geojson</c>, or <c>.json</c> when added as
    /// GeoJson. Without a declared type a <c>.zip</c> is refused as it always was.
    /// </para>
    /// </remarks>
    /// <param name="fileName">The name it was uploaded under.</param>
    /// <param name="head">Its first bytes — at least the first 512, or all of a shorter file.</param>
    /// <param name="refusal">Why not, in a sentence for the person who uploaded it.</param>
    /// <param name="declaredType">The ArcGIS item type the upload names (<c>Shapefile</c>, <c>File Geodatabase</c>,
    /// <c>GeoJson</c> and so on), or null.</param>
    /// <returns>The kind, or null.</returns>
    public static DocumentKind? Recognise(string fileName, ReadOnlySpan<byte> head, out string? refusal, string? declaredType = null)
    {
        ArgumentNullException.ThrowIfNull(fileName);

        refusal = null;
        string extension = Path.GetExtension(fileName).ToLowerInvariant();
        string declared = (declaredType ?? string.Empty).Trim();

        // ADR-269: a scene layer package is a zip named .slpk, whatever type it was added as.
        if (head.StartsWith(ZipSignature) && extension == ".slpk")
        {
            return ScenePackage;
        }

        // ADR-278: a 3D Tiles archive is a zip named .3tz.
        if (head.StartsWith(ZipSignature) && extension == ".3tz")
        {
            return TilesArchive;
        }

        if (head.StartsWith(ZipSignature) && extension == ".dlpk")
        {
            return DeepLearningPackage;
        }

        if (head.StartsWith(ZipSignature) && extension == ".epk")
        {
            return ExportPackage;
        }

        if (head.StartsWith(ZipSignature) && extension == ".zip")
        {
            if (Analysis.FirstOrDefault(k => k.Extension == ".zip" && k.ArcGisType.Equals(declared, StringComparison.OrdinalIgnoreCase)) is { } zipped)
            {
                return zipped;
            }

            if (declared.Equals(Shapefile.ArcGisType, StringComparison.OrdinalIgnoreCase))
            {
                return Shapefile;
            }

            if (declared.Equals(FileGeodatabase.ArcGisType, StringComparison.OrdinalIgnoreCase))
            {
                return FileGeodatabase;
            }

            if (declared.Equals(CsvCollection.ArcGisType, StringComparison.OrdinalIgnoreCase))
            {
                return CsvCollection;
            }

            refusal = "A '.zip' is kept only as a Shapefile, a File Geodatabase, a CSV Collection, an Image Collection, a Spectral Library "
                + "or a KML Collection item; add it with that type. "
                + "Nothing was kept.";
            return null;
        }

        // ADR-383: what this server's own export makes an item of, brought back as one. Only when the upload names the type, as the
        // data kinds are; none of the three is shown in a page.
        if (extension == ".gpkg" && head.StartsWith("SQLite format 3"u8))
        {
            return GeoPackage;
        }

        if ((extension == Kml.Extension && declared.Equals(Kml.ArcGisType, StringComparison.OrdinalIgnoreCase)
                && FirstNonSpace(head) == (byte)'<' && head.IndexOf((byte)0) < 0)
            || (extension == FeatureCollection.Extension && declared.Equals(FeatureCollection.ArcGisType, StringComparison.OrdinalIgnoreCase)
                && LooksLikePlainText(head) && FirstNonSpace(head) == (byte)'{'))
        {
            return extension == Kml.Extension ? Kml : FeatureCollection;
        }

        if (extension == ".geojson" || (extension == ".json" && declared.Equals(GeoJson.ArcGisType, StringComparison.OrdinalIgnoreCase)))
        {
            if (!LooksLikePlainText(head) || FirstNonSpace(head) != (byte)'{')
            {
                refusal = $"'{fileName}' is named as GeoJSON but is not a JSON object in plain UTF-8 text.";
                return null;
            }

            return GeoJson;
        }

        DocumentKind? bySignature =
            head.StartsWith("%PDF-"u8) ? Pdf
            : head.StartsWith(PngSignature) ? Png
            : head.StartsWith(JpegSignature) ? Jpeg
            : head.StartsWith("GIF87a"u8) || head.StartsWith("GIF89a"u8) ? Gif
            : head.Length >= 12 && head[..4].SequenceEqual("RIFF"u8) && head[8..12].SequenceEqual("WEBP"u8) ? WebP
            : head.StartsWith(ZipSignature) ? OfficeByExtension(extension)
            : null;

        if (bySignature is not null)
        {
            if (!Matches(bySignature, extension))
            {
                refusal = $"The file is a {bySignature.ArcGisType} but is named '{extension}'. Rename it to "
                    + $"'{bySignature.Extension}' and upload it again.";
                return null;
            }

            return bySignature;
        }

        if (extension == ".csv")
        {
            if (!LooksLikePlainText(head))
            {
                refusal = "A '.csv' file must be plain UTF-8 text, and this one is not — or it opens like HTML or "
                    + "XML, which is not accepted as a document.";
                return null;
            }

            return Csv;
        }

        // <b>A name this server accepts on bytes it does not</b> — a design review read "'.pdf' is none of these" beside a
        // list that names PDF, which says the opposite of what happened. The name is right; the inside is not.
        if (Accepted.Append(ExportPackageKind).FirstOrDefault(kind => Matches(kind, extension)) is { } named)
        {
            string article = named.ArcGisType[0] is 'E' or 'I' or 'A' or 'O' ? "an" : "a";
            refusal = $"'{fileName}' is named '{extension}' but is not {article} {named.ArcGisType} inside. It may be damaged, or "
                + "another kind of file renamed.";
            return null;
        }

        refusal = "A document may be a PDF, a Word, Excel or PowerPoint file, a CSV file, or a PNG, JPEG, GIF "
            + $"or WebP picture. '{(extension.Length == 0 ? fileName : extension)}' is none of these.";
        return null;
    }

    /// <summary>A name a download can carry: the path removed, control characters and quotes taken out, bounded.</summary>
    /// <param name="fileName">The name as uploaded.</param>
    /// <param name="kind">What it is, for its extension when the name has lost it.</param>
    /// <returns>The name to keep.</returns>
    public static string CleanFileName(string? fileName, DocumentKind kind)
    {
        ArgumentNullException.ThrowIfNull(kind);

        string bare = Path.GetFileName((fileName ?? string.Empty).Replace('\\', '/'));
        StringBuilder kept = new(bare.Length);

        foreach (char c in bare)
        {
            if (!char.IsControl(c) && c is not ('"' or '/' or '\\'))
            {
                kept.Append(c);
            }
        }

        string name = kept.ToString().Trim();

        if (name.Length == 0)
        {
            name = "document" + kind.Extension;
        }

        return name.Length <= MaximumFileNameLength ? name : name[..(MaximumFileNameLength - kind.Extension.Length)] + kind.Extension;
    }

    private static readonly byte[] PngSignature = [0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A];
    private static readonly byte[] JpegSignature = [0xFF, 0xD8, 0xFF];
    private static readonly byte[] ZipSignature = [0x50, 0x4B, 0x03, 0x04];
    private static readonly byte[] ByteOrderMark = [0xEF, 0xBB, 0xBF];

    private static DocumentKind? OfficeByExtension(string extension) => extension switch
    {
        ".docx" => Word,
        ".xlsx" => Excel,
        ".pptx" => PowerPoint,
        _ => null,
    };

    private static bool Matches(DocumentKind kind, string extension) =>
        extension == kind.Extension || (kind == Jpeg && extension == ".jpeg");

    /// <summary>The first byte of <paramref name="head"/> past a byte-order mark and white space, or 0.</summary>
    private static byte FirstNonSpace(ReadOnlySpan<byte> head)
    {
        ReadOnlySpan<byte> body = head.StartsWith(ByteOrderMark) ? head[3..] : head;

        foreach (byte b in body)
        {
            if (b is not ((byte)' ' or (byte)'\t' or (byte)'\r' or (byte)'\n'))
            {
                return b;
            }
        }

        return 0;
    }

    private static bool LooksLikePlainText(ReadOnlySpan<byte> head)
    {
        if (head.IndexOf((byte)0) >= 0)
        {
            return false;
        }

        // A byte-order mark is allowed, then the first character that is not white space must not open markup.
        ReadOnlySpan<byte> body = head.StartsWith(ByteOrderMark) ? head[3..] : head;
        int first = 0;

        while (first < body.Length && body[first] is (byte)' ' or (byte)'\t' or (byte)'\r' or (byte)'\n')
        {
            first++;
        }

        if (first < body.Length && body[first] == (byte)'<')
        {
            return false;
        }

        // The head may end inside a multi-byte character; up to three trailing bytes are left for the decoder.
        for (int trim = 0; trim <= Math.Min(3, body.Length); trim++)
        {
            try
            {
                _ = new UTF8Encoding(false, true).GetCharCount(body[..^trim]);
                return true;
            }
            catch (DecoderFallbackException)
            {
            }
        }

        return false;
    }
}

/// <summary>
/// Where documents are kept — ADR-188, migration 89: the item, and the bytes beside it in the platform store.
/// </summary>
/// <remarks>
/// <b>No authorisation here</b>, as <see cref="IWebMapStore"/> has none: who may read or change a document is
/// <see cref="LayerAccess"/>'s decision, made by the caller that knows who is asking.
/// </remarks>
public interface IDocumentStore
{
    /// <summary>Every document, without its bytes, newest change first.</summary>
    /// <param name="cancellationToken">Cancellation.</param>
    /// <returns>The documents.</returns>
    Task<IReadOnlyList<Document>> ListAsync(CancellationToken cancellationToken);

    /// <summary>One document, without its bytes, or null.</summary>
    /// <param name="id">Its id.</param>
    /// <param name="cancellationToken">Cancellation.</param>
    /// <returns>The document.</returns>
    Task<Document?> FindAsync(string id, CancellationToken cancellationToken);

    /// <summary>A document's bytes, or null when there is no such document.</summary>
    /// <param name="id">Its id.</param>
    /// <param name="cancellationToken">Cancellation.</param>
    /// <returns>The bytes.</returns>
    Task<byte[]?> ContentAsync(string id, CancellationToken cancellationToken);

    /// <summary>Keeps a new document under a fresh id.</summary>
    /// <param name="title">Its title.</param>
    /// <param name="snippet">Its snippet, or null.</param>
    /// <param name="owner">Its owner.</param>
    /// <param name="sharing">Its scope.</param>
    /// <param name="fileName">The name it is downloaded under, already cleaned.</param>
    /// <param name="kind">What it is, already decided.</param>
    /// <param name="content">Its bytes.</param>
    /// <param name="cancellationToken">Cancellation.</param>
    /// <param name="given">
    /// The id the server already gave the item — a portal multipart upload's, from <c>addItem</c> — or null for a fresh one.
    /// </param>
    /// <returns>The document as stored.</returns>
    Task<Document> CreateAsync(
        string title,
        string? snippet,
        Guid owner,
        SharingScope sharing,
        string fileName,
        DocumentKind kind,
        byte[] content,
        CancellationToken cancellationToken,
        Guid? given = null);

    /// <summary>
    /// Keeps a new document whose bytes are a file in the server directories rather than in the store — a scene layer
    /// package above the document limit (ADR-274). The file is complete and named by its hash before this is called.
    /// </summary>
    Task<Document> CreateFileAsync(
        string title,
        string? snippet,
        Guid owner,
        SharingScope sharing,
        string fileName,
        DocumentKind kind,
        long size,
        string contentFile,
        string sha256,
        CancellationToken cancellationToken,
        Guid? given = null);

    /// <summary>
    /// Every file the store's rows name (ADR-274), relative to the server directories, for the sweep — every
    /// organisation's documents and the recycle bin's copies of deleted ones.
    /// </summary>
    Task<IReadOnlySet<string>> ContentFilesAsync(CancellationToken cancellationToken);

    /// <summary>Replaces a document's title, snippet and scope; null when there is no such document.</summary>
    /// <param name="id">Its id.</param>
    /// <param name="title">The new title.</param>
    /// <param name="snippet">The new snippet, or null.</param>
    /// <param name="sharing">The new scope.</param>
    /// <param name="cancellationToken">Cancellation.</param>
    /// <returns>The document as stored.</returns>
    Task<Document?> UpdateAsync(string id, string title, string? snippet, SharingScope sharing, CancellationToken cancellationToken);

    /// <summary>Replaces a document's file, keeping everything else; false when there is no such document.</summary>
    /// <param name="id">Its id.</param>
    /// <param name="fileName">The new name, already cleaned.</param>
    /// <param name="kind">What the new file is.</param>
    /// <param name="content">Its bytes.</param>
    /// <param name="cancellationToken">Cancellation.</param>
    /// <returns>Whether the document exists.</returns>
    Task<bool> ReplaceAsync(string id, string fileName, DocumentKind kind, byte[] content, CancellationToken cancellationToken);

    /// <summary>
    /// Replaces a document's file with a scene layer package already kept as a file in the server directories (ADR-274
    /// condition 3), keeping everything else; the bytes the row held, if any, go. False when there is no such document.
    /// The file a replaced package named is left to the sweep, which removes it once nothing names it.
    /// </summary>
    /// <param name="id">Its id.</param>
    /// <param name="fileName">The new name, already cleaned.</param>
    /// <param name="kind">What the new file is.</param>
    /// <param name="size">Its size in bytes.</param>
    /// <param name="contentFile">Its name relative to the server directories.</param>
    /// <param name="sha256">Its SHA-256, in lower-case hex.</param>
    /// <param name="cancellationToken">Cancellation.</param>
    /// <returns>Whether the document exists.</returns>
    Task<bool> ReplaceFileAsync(
        string id, string fileName, DocumentKind kind, long size, string contentFile, string sha256, CancellationToken cancellationToken);

    /// <summary>Replaces a document's tags.</summary>
    /// <param name="id">The document.</param>
    /// <param name="tags">The tags, already normalised.</param>
    /// <param name="cancellationToken">Cancellation.</param>
    /// <returns>Whether the document exists.</returns>
    Task<bool> SetTagsAsync(string id, IReadOnlyList<string> tags, CancellationToken cancellationToken);

    /// <summary>Replaces an app's or a link's URL and type keywords (ADR-264); false when there is no such document.</summary>
    /// <param name="id">Its id.</param>
    /// <param name="url">The address, or null for none.</param>
    /// <param name="typeKeywords">The type keywords, or null for its kind's own.</param>
    /// <param name="cancellationToken">Cancellation.</param>
    /// <returns>Whether there was such a document.</returns>
    Task<bool> SetLinkAsync(string id, string? url, IReadOnlyList<string>? typeKeywords, CancellationToken cancellationToken);

    /// <summary>The export job an item is waiting for (ADR-263, D-384), or null when it waits for none.</summary>
    /// <param name="id">The document.</param>
    /// <param name="cancellationToken">Cancellation.</param>
    /// <returns>The job, or null.</returns>
    Task<Guid?> ExportJobAsync(string id, CancellationToken cancellationToken);

    /// <summary>
    /// Names the export job an item waits for, or, with <paramref name="job"/> null, says it waits no longer — only when it
    /// is still waiting for <paramref name="expected"/>, so two nodes finishing the same export clear it once.
    /// </summary>
    /// <param name="id">The document.</param>
    /// <param name="job">The job, or null.</param>
    /// <param name="expected">The job it must be waiting for now, or null to set it whatever it waits for.</param>
    /// <param name="cancellationToken">Cancellation.</param>
    /// <returns>Whether the document was changed.</returns>
    Task<bool> SetExportJobAsync(string id, Guid? job, Guid? expected, CancellationToken cancellationToken);

    /// <summary>Replaces a document's description.</summary>
    /// <param name="id">The document.</param>
    /// <param name="description">The description, or null.</param>
    /// <param name="cancellationToken">Cancellation.</param>
    /// <returns>Whether the document exists.</returns>
    Task<bool> SetDescriptionAsync(string id, string? description, CancellationToken cancellationToken);

    /// <summary>Protects a document from deletion, or stops protecting it.</summary>
    /// <param name="id">The document.</param>
    /// <param name="protectedFromDeletion">On or off.</param>
    /// <param name="cancellationToken">Cancellation.</param>
    /// <returns>Whether the document exists.</returns>
    Task<bool> SetDeleteProtectedAsync(string id, bool protectedFromDeletion, CancellationToken cancellationToken);

    /// <summary>Gives one document to another member; its scope is untouched and it leaves its folder.</summary>
    /// <param name="id">The document.</param>
    /// <param name="receiver">The member who receives it, by name.</param>
    /// <param name="cancellationToken">Cancellation.</param>
    /// <returns>What happened.</returns>
    Task<OwnerChange> ChangeOwnerAsync(string id, string receiver, CancellationToken cancellationToken);

    /// <summary>Keeps a picture as a document's thumbnail, or forgets it with null — D-321.</summary>
    /// <param name="id">The document.</param>
    /// <param name="picture">The picture's bytes, already recognised and bounded, or null.</param>
    /// <param name="cancellationToken">Cancellation.</param>
    /// <returns>Whether the document exists.</returns>
    Task<bool> SetThumbnailAsync(string id, byte[]? picture, CancellationToken cancellationToken);

    /// <summary>
    /// Keeps a picture this server drew from the document's first page (ADR-268), or with <paramref name="picture"/> null
    /// removes one it drew — and changes nothing when the document holds a picture its owner gave.
    /// </summary>
    /// <param name="id">The document.</param>
    /// <param name="picture">The PNG, or null.</param>
    /// <param name="cancellationToken">Cancellation.</param>
    /// <returns>Whether the document's picture changed.</returns>
    Task<bool> SetDrawnThumbnailAsync(string id, byte[]? picture, CancellationToken cancellationToken);

    /// <summary>A document's thumbnail, or null when it has none or there is no such document.</summary>
    /// <param name="id">The document.</param>
    /// <param name="cancellationToken">Cancellation.</param>
    /// <returns>The picture's bytes.</returns>
    Task<byte[]?> ThumbnailAsync(string id, CancellationToken cancellationToken);

    /// <summary>Removes a document; false when there was none.</summary>
    /// <param name="id">Its id.</param>
    /// <param name="cancellationToken">Cancellation.</param>
    /// <returns>Whether it went.</returns>
    Task<bool> DeleteAsync(string id, CancellationToken cancellationToken);
}
