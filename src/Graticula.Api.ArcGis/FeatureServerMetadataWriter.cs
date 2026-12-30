using System;
using System.Collections.Generic;
using System.Linq;
using Graticula.Cartography;
using Graticula.Catalog;
using Graticula.Features;
using Graticula.Geometries;

namespace Graticula.Api.ArcGis;

/// <summary>
/// The metadata documents an ArcGIS client reads before it asks anything.
/// </summary>
/// <remarks>
/// <para>
/// <b>Without these, a server that answers <c>query</c> perfectly is one no
/// client can reach.</b> Every ArcGIS client — Pro, the JavaScript SDK,
/// esri-leaflet, QGIS's ArcGIS REST connection — begins at <c>/rest/info</c>,
/// walks the catalogue, reads the service document, then reads the layer
/// document to learn the fields, the geometry type, the object-id field and the
/// extent. Only then does it issue a query.
/// </para>
/// <para>
/// This was missing entirely until 2026-08-14, which made the v1 headline claim
/// — ArcGIS FeatureServer compatibility — true for one operation nothing could
/// find. Found by asking what a client actually requests, rather than by testing
/// the operation we had already built.
/// </para>
/// <para>
/// <b>Shapes follow Esri's published REST specification</b>, which CLAUDE.md §5
/// permits as documented behaviour. Values are ours; nothing here is copied.
/// </para>
/// </remarks>
public static class FeatureServerMetadataWriter
{
    /// <summary>
    /// The REST version we report.
    /// </summary>
    /// <remarks>
    /// <b>A number clients compare against, so it is a claim rather than a
    /// label.</b> Reporting a high version invites a client to use operations we
    /// do not implement; reporting a very low one makes modern clients refuse to
    /// connect. <b>12.1 since 2026-10-13, by owner decision</b>
    /// (<a href="../../docs/adr/ADR-181-the-rest-api-version-is-12-1.md">ADR-181</a>); it was 10.81, chosen
    /// before any client had been run against this server. Every comparison the JavaScript SDK 5.1 makes
    /// above 10.81 was read for the ADR, and the ones that reach a face this server has either change
    /// nothing or are gated on a capability it does not advertise.
    /// </remarks>
    public const double CurrentVersion = 12.1;

    /// <summary>
    /// The release <see cref="CurrentVersion"/> is, written out — what <c>/rest/info</c>, the hosting server's
    /// <c>/arcgis/admin</c> and the portal's <c>enterpriseVersion</c> all say, from this one place (ADR-181 §5).
    /// </summary>
    public static string FullVersion { get; } =
        string.Create(System.Globalization.CultureInfo.InvariantCulture, $"{CurrentVersion}.0");

    /// <summary>The maximum features one query will return.</summary>
    /// <remarks>Mirrors <see cref="FeatureQuery.MaximumLimit"/>, so a client that
    /// respects this never triggers our own clamp.</remarks>
    public const int MaxRecordCount = FeatureQuery.MaximumLimit;

    /// <summary>
    /// The figure to advertise, once a service's own ceiling is taken into account.
    /// </summary>
    /// <remarks>
    /// <b>Reporting the server's figure while enforcing a lower one is a lie a client
    /// acts on.</b> ADR-031 lets a service cap its rows; until 2026-08-17 both
    /// documents here reported the server constant regardless, so a service capped at
    /// 20,000 advertised 50,000 — and a client that trusts <c>maxRecordCount</c> to
    /// size its paging, as the SDK does, would page against a number that does not
    /// exist. The ceiling only narrows, so the smaller of the two is the truth.
    /// </remarks>
    /// <param name="ceiling">The service's ceiling, or null when it has none.</param>
    /// <returns>What the documents should say.</returns>
    public static int AdvertisedMaxRecordCount(int? ceiling) =>
        AdvertisedMaxRecordCount(ceiling, MaxRecordCount);

    /// <summary>
    /// The figure to advertise, given the service's ceiling and the deployment's.
    /// </summary>
    /// <param name="ceiling">The service's ceiling, or null when it has none.</param>
    /// <param name="serverCeiling">What this deployment permits at most.</param>
    /// <remarks>
    /// <b>The server's figure became configurable on 2026-08-19, and this overload is why that is not
    /// a new lie.</b> The reasoning above — *reporting the server's figure while enforcing a lower one
    /// is a lie a client acts on* — was written about a service ceiling against a compile-time
    /// constant. Once an operator can set the deployment's own maximum, the constant stops being the
    /// truth, and a server capped at 2,000 would advertise 50,000 to a client that sizes its paging
    /// from this number. The smallest of the three is what a client can rely on.
    /// </remarks>
    public static int AdvertisedMaxRecordCount(int? ceiling, int serverCeiling)
    {
        int server = Math.Clamp(serverCeiling, 1, MaxRecordCount);

        return ceiling is { } c && c < server ? c : server;
    }

    /// <summary>The <c>/rest/info</c> document.</summary>
    /// <param name="tokenServicesUrl">Where a client obtains a token.</param>
    /// <param name="owningSystemUrl">
    /// The portal this server belongs to, or null. Named since 2026-09-15: an ArcGIS client that is signed
    /// in to the portal reads it, and exchanges its portal token for this server's at
    /// <paramref name="tokenServicesUrl"/> instead of asking its user to sign in a second time.
    /// </param>
    /// <param name="soapUrl">
    /// The server's services root as ArcGIS names it, or null to leave it out. A federated ArcGIS Server writes it
    /// (<c>https://host/server/services</c>), and ArcGIS Pro's federated-server connection — the one Share As Web
    /// Layer uses for a map image layer — reads it (ADR-299). Named only where publishing from Pro is on.
    /// </param>
    /// <returns>An object ready for JSON serialisation.</returns>
    public static object ServerInfo(string tokenServicesUrl, string? owningSystemUrl = null, string? soapUrl = null) => soapUrl is null
        ? ServerInfoWithout(tokenServicesUrl, owningSystemUrl)
        : new
        {
            currentVersion = CurrentVersion,
            fullVersion = FullVersion,
            soapUrl,
            secureSoapUrl = (string?)null,
            owningSystemUrl,
            authInfo = new { isTokenBasedSecurity = true, tokenServicesUrl, shortLivedTokenValidity = 60 },
        };

    private static object ServerInfoWithout(string tokenServicesUrl, string? owningSystemUrl) => new
    {
        currentVersion = CurrentVersion,
        fullVersion = FullVersion,
        owningSystemUrl,

        // Declared so a client knows to authenticate rather than to guess from a
        // 401. isTokenBasedSecurity is what makes Pro prompt for credentials.
        authInfo = new
        {
            isTokenBasedSecurity = true,
            tokenServicesUrl,

            // Minutes: what a token from generateToken lives when its client does not ask for a
            // lifetime (AuthEndpoints.CompatibilityTokenLifetime, ADR-015 §4). It said 720, the session
            // lifetime, until 2026-09-15.
            shortLivedTokenValidity = 60,
        },
    };

    /// <summary>
    /// The <c>drawingInfo</c> an ArcGIS client draws with, from the generated appearance.
    /// </summary>
    /// <remarks>
    /// <para>
    /// <b>The renderer is <c>simple</c>, and the symbol vocabulary is the documented
    /// subset</b> — <c>esriSFS</c>, <c>esriSLS</c>, <c>esriSMS</c>. ADR-033 §5e says we do
    /// not claim CIM, and the honest way to not claim something is to emit only what we
    /// mean: a client asking for a fill gets a fill it understands rather than a symbol
    /// reference it has to resolve.
    /// </para>
    /// <para>
    /// <b>Colours are <c>[r, g, b, a]</c> with alpha in 0–255</b>, which is the shape the
    /// ArcGIS REST specification defines for a symbol colour. Opacity therefore lives in
    /// the alpha channel here and in a separate paint property on the tile face — the same
    /// decision expressed twice because the two formats spell it differently, which is
    /// precisely why one generator decides it and two writers only translate.
    /// </para>
    /// </remarks>
    /// <param name="layerName">The layer, which is what the colour is derived from.</param>
    /// <param name="geometryType">Its geometry, which decides the symbol shape.</param>
    /// <returns>An object ready for JSON serialisation.</returns>
    public static object DrawingInfo(string layerName, GeometryKind geometryType)
    {
        Appearance appearance = GeneratedSymbology.For(layerName, geometryType);

        (byte red, byte green, byte blue) = GeneratedSymbology.Bytes(appearance.Colour);
        int alpha = (int)Math.Round(appearance.Opacity * 255);

        int[] colour = [red, green, blue, alpha];

        object? outline = appearance.Outline is { } line
            ? new
            {
                type = "esriSLS",
                style = "esriSLSSolid",
                color = Outline(line),
                width = appearance.OutlineWidth,
            }
            : null;

        object symbol = appearance.Kind switch
        {
            AppearanceKind.Marker => new
            {
                type = "esriSMS",
                style = "esriSMSCircle",
                color = colour,

                // Points, because that is the unit an ArcGIS symbol size is in — the
                // generated appearance is in pixels, and at 96 DPI the conversion is
                // three quarters. Rounding is deliberate: a fractional point size is
                // rendered inconsistently across clients.
                size = Math.Round(appearance.Size * 2 * 0.75, 1),
                outline,
            },

            AppearanceKind.Line => new
            {
                type = "esriSLS",
                style = "esriSLSSolid",
                color = colour,
                width = Math.Round(appearance.Size * 0.75, 1),
            },

            _ => new
            {
                type = "esriSFS",
                style = "esriSFSSolid",
                color = colour,
                outline,
            },
        };

        return new
        {
            renderer = new
            {
                type = "simple",
                symbol,

                // Named because ArcGIS Pro's table of contents shows this string, and an
                // empty label there reads as a broken layer rather than as a single
                // symbol. The layer's own name is the only honest thing to put in it.
                label = layerName,
                description = string.Empty,
            },

            // <b>Zero, and the opacity is in the symbol's alpha instead.</b> Both are
            // honoured by clients and applying both would multiply them, so a 45% fill
            // would arrive at 20% — the class of fault that looks like a rendering bug.
            transparency = 0,

            // No labels yet. Emitting null rather than omitting it says the server
            // considered labelling and has nothing to say, which is what ADR-033 §5g
            // leaves for later.
            labelingInfo = (object?)null,
        };
    }

    /// <summary>
    /// The stored symbology if there is one, and the generated appearance if not.
    /// </summary>
    /// <remarks>
    /// <para>
    /// <b>ADR-033 §5a and §5b in one method.</b> A layer with a canonical document has
    /// that document projected onto the three renderer families a client understands;
    /// a layer without one gets the generated appearance, which is a real answer and
    /// is reported as generated.
    /// </para>
    /// <para>
    /// <b>A stored document that will not convert falls back rather than 500s.</b> The
    /// write path refuses anything it cannot project, so reaching this catch means a
    /// document written by an older build is being read by a newer one — and a
    /// service document that answers 500 to an anonymous client is a worse outcome
    /// than one that draws the wrong colour. That lesson has a date on it: the
    /// capabilities guard did exactly this on 2026-08-17 and took sixteen conformance
    /// tests with it. The <c>drawingInfoGenerated</c> flag is what tells a reader
    /// which of the two happened.
    /// </para>
    /// </remarks>
    /// <summary>
    /// A layer's <c>drawingInfo</c>: its stored symbology, or a generated appearance.
    /// </summary>
    /// <remarks>
    /// <b>Made public 2026-08-20 because a second face needed it and took the wrong
    /// door.</b> The MapServer layer document called the two-argument
    /// <see cref="DrawingInfo(string, GeometryKind)"/>, which always synthesises from
    /// the name and geometry — so it reported a colour the server does not draw, while
    /// the legend, the rendered map and the FeatureServer document all agreed on the
    /// real one. Found by the correctness gate.
    /// </remarks>
    /// <param name="layerName">The layer's name, which decides a generated colour.</param>
    /// <param name="geometryType">What shape its features are.</param>
    /// <param name="symbology">Its stored canonical document, or null.</param>
    /// <param name="generated">Whether the answer was synthesised rather than stored.</param>
    /// <returns>The drawing information.</returns>
    public static object Drawing(
        string layerName, GeometryKind geometryType, string? symbology, out bool generated)
    {
        if (!string.IsNullOrWhiteSpace(symbology))
        {
            try
            {
                generated = false;

                return SymbologyConversion
                    .ToDrawingInfo(symbology, layerName, geometryType)
                    .DrawingInfo;
            }
            catch (SymbologyException)
            {
                // Fall through to the generated appearance.
            }
        }

        generated = true;
        return DrawingInfo(layerName, geometryType);
    }

    private static int[] Outline(string hex)
    {
        (byte red, byte green, byte blue) = GeneratedSymbology.Bytes(hex);
        return [red, green, blue, 255];
    }

    /// <summary>The service catalogue, at the root or inside a folder.</summary>
    /// <param name="serviceNames">The layers this caller may see, unqualified.</param>
    /// <param name="folders">Folder names to advertise. Empty inside a folder.</param>
    /// <param name="folder">
    /// Which folder is being listed, or null for the root. Service names are
    /// reported prefixed with it, because that is what a client builds its URL
    /// from.
    /// </param>
    /// <param name="tileServices">
    /// Layers that also have a VectorTileServer. ArcGIS lists a layer with two
    /// services as two entries of the same name and different types; omitting
    /// the second means a client browsing the catalogue never finds it.
    /// </param>
    /// <param name="systemServices">
    /// Services with no layer behind them — the geometry service — already
    /// carrying their folder in their name. Owner correction 2026-08-15:
    /// "geometry server is also a service", so it belongs in the directory
    /// beside the layers.
    /// </param>
    /// <param name="mapServices">
    /// Services with a drawable layer, which also answer as a MapServer — ADR-041.
    /// </param>
    /// <param name="imageServices">
    /// Registered coverages, which answer only as an ImageServer — ADR-043. Unlike the
    /// three above, these are not another face on a layer.
    /// </param>
    /// <returns>The catalogue document.</returns>
    public static object Catalogue(
        IEnumerable<string> serviceNames,
        IEnumerable<string> folders,
        string? folder = null,
        IEnumerable<string>? tileServices = null,
        IEnumerable<(string Name, string Type)>? systemServices = null,
        IEnumerable<string>? mapServices = null,
        IEnumerable<string>? imageServices = null)
    {
        ArgumentNullException.ThrowIfNull(serviceNames);
        ArgumentNullException.ThrowIfNull(folders);

        // <b>A service inside a folder reports its name with the folder on the
        // front.</b> That is what ArcGIS does, and a client builds its request
        // URL from this string — so returning the bare name here produces a
        // catalogue whose every entry 404s.
        string Qualify(string name) => folder is null ? name : $"{folder}/{name}";

        List<object> services =
            [.. serviceNames.Select(name => new { name = Qualify(name), type = "FeatureServer" })];

        // A layer can have two services and ArcGIS lists them as two entries
        // with the same name and different types. Omitting the tile entry means
        // a client browsing the catalogue never finds the tile service at all.
        if (tileServices is not null)
        {
            services.AddRange(
                tileServices.Select(name => new { name = Qualify(name), type = "VectorTileServer" }));
        }

        // <b>And the rendered face, added 2026-08-20 with ADR-041.</b> The same
        // service under a third type, for the same reason the tile entry exists: a
        // face that is not in the catalogue is a face only somebody who already knew
        // the URL can reach.
        if (mapServices is not null)
        {
            services.AddRange(
                mapServices.Select(name => new { name = Qualify(name), type = "MapServer" }));
        }

        // <b>And the raster face, added 2026-08-21 with ADR-043.</b> Unlike the three
        // above it is not the same service under another type: an image service holds a
        // coverage rather than layers, so it appears once and only here. Leaving it out
        // is what the criticism of MapServer's missing viewer was about two commits
        // earlier — a face nobody can find is a face nobody checks.
        if (imageServices is not null)
        {
            services.AddRange(
                imageServices.Select(name => new { name = Qualify(name), type = "ImageServer" }));
        }

        // A service that is not a layer — the geometry service — carries its
        // folder in its own name already, so it is added verbatim.
        if (systemServices is not null)
        {
            services.AddRange(systemServices.Select(s => new { name = s.Name, type = s.Type }));
        }

        return new
        {
            currentVersion = CurrentVersion,
            folders = folders.ToArray(),
            services,
        };
    }

    /// <summary>
    /// The folder hosted services live in.
    /// </summary>
    /// <remarks>
    /// <para>
    /// <b>Hosted and registered services are separated by URL, not only by a
    /// flag.</b> This is the ArcGIS Enterprise shape — hosted feature services
    /// live under a <c>Hosted</c> folder and referenced ones do not — and it
    /// matters beyond convention: the two have different lifecycles. A hosted
    /// service owns its table and unpublishing may drop it; a registered service
    /// points at somebody else's table and must never. Keeping them in one
    /// namespace means every operation has to re-derive which kind it is holding.
    /// </para>
    /// <para>
    /// Lower case, and routing is case-insensitive, so a client sending
    /// <c>Hosted</c> reaches the same place.
    /// </para>
    /// </remarks>
    public const string HostedFolder = "hosted";

    /// <summary>
    /// What <c>supportedAppendFormats</c> says, on a layer and on a service — the formats <c>append</c> reads (ADR-105, ADR-257, ADR-310).
    /// </summary>
    public const string AppendFormats = "geojson,jsonl,shapefile,csv,excel";

    /// <summary>One layer's entry in a service document.</summary>
    /// <param name="Id">Its number within the service, which is the URL segment.</param>
    /// <param name="Name">Its name.</param>
    /// <param name="GeometryType">Its declared geometry type.</param>
    /// <param name="Srid">Its spatial reference.</param>
    /// <param name="Extent">Where its features are, or null if unknown.</param>
    public readonly record struct ServiceLayer(
        int Id, string Name, GeometryKind GeometryType, int Srid, Envelope? Extent)
    {
        /// <summary>The group above it, or null at the top level.</summary>
        public int? ParentId { get; init; }

        /// <summary>The largest scale it draws at, or 0 for no limit — ADR-070.</summary>
        public double MinScale { get; init; }

        /// <summary>The smallest scale it draws at, or 0 for no limit — ADR-070.</summary>
        public double MaxScale { get; init; }

        /// <summary>Whether its points are cameras with images — ADR-374.</summary>
        public bool OrientedImagery { get; init; }

        /// <summary>
        /// Where a map of it should open, when that is not its whole extent — or null. Set where the whole extent is
        /// outside the visible range, so a client that opens on `initialExtent` lands where the layer is drawn.
        /// </summary>
        public Envelope? Initial { get; init; }

        /// <summary>
        /// The catalogue name when <see cref="Name"/> is the layer's title instead (2026-10-18), or null when they are
        /// the same. Written as <c>catalogName</c>, an extra property ArcGIS clients ignore, for the clients of this
        /// server that need an address and were reading it from <c>name</c>.
        /// </summary>
        public string? CatalogName { get; init; }
    }

    /// <summary>The <c>type</c> of a layer whose points are cameras with images — ADR-374.</summary>
    public const string OrientedImageryLayerType = "Oriented Imagery Layer";

    /// <summary>The union of the layers' <see cref="ServiceLayer.Initial"/> extents, or null when none has one.</summary>
    /// <param name="layers">The layers.</param>
    /// <returns>The extent, or null.</returns>
    public static Envelope? InitialOf(IReadOnlyList<ServiceLayer> layers)
    {
        ArgumentNullException.ThrowIfNull(layers);

        Envelope? union = null;

        foreach (ServiceLayer layer in layers)
        {
            if (layer.Initial is { IsEmpty: false } box)
            {
                union = union is { } so ? so.Union(box) : box;
            }
        }

        return union;
    }

    /// <summary>One table's entry in a service document — ADR-213.</summary>
    /// <param name="Id">Its number within the service; tables share the numbering with layers, as ArcGIS's do.</param>
    /// <param name="Name">Its name.</param>
    /// <remarks>
    /// <b>Two keys, which is all ArcGIS's own service document gives a table</b> — measured against Esri's sample server
    /// (<c>ServiceRequest/FeatureServer</c>, 2026-10-21): <c>{"id":1,"name":"ServiceRequestComment"}</c>. A client reads the
    /// rest from the table's own document.
    /// </remarks>
    public readonly record struct ServiceTable(int Id, string Name)
    {
        /// <summary>The catalogue name when <see cref="Name"/> is the table's title instead, or null.</summary>
        public string? CatalogName { get; init; }
    }

    /// <summary>One group layer's entry in a service document.</summary>
    /// <param name="Id">Its number within the service.</param>
    /// <param name="Name">Its name.</param>
    /// <param name="ParentId">The group above it, or null at the top level.</param>
    /// <param name="ChildIds">The indices directly beneath it.</param>
    public readonly record struct ServiceGroup(
        int Id, string Name, int? ParentId, IReadOnlyList<int> ChildIds);

    /// <summary>
    /// The service document at <c>/rest/services/{name}/FeatureServer</c>.
    /// </summary>
    /// <param name="layers">Its layers, in index order.</param>
    /// <param name="capabilities">What the caller may do — see the remarks on the type.</param>
    /// <param name="description">What the service is for, or null.</param>
    /// <param name="groups">
    /// Its group layers. They share one numbering with the feature layers and
    /// appear in the same <c>layers</c> array, because that is ArcGIS's shape:
    /// the tree is carried by <c>parentLayerId</c> and <c>subLayerIds</c> rather
    /// than by nesting the JSON.
    /// </param>
    /// <param name="maxRecordCount">
    /// This service's own row ceiling, or null when it has none. The smaller of it
    /// and the server's is advertised, because that is the one a client will meet.
    /// </param>
    /// <remarks>
    /// <para>
    /// <b>A service is a container of layers</b> — owner correction 2026-08-15.
    /// It used to take one layer and hard-code <c>id = 0</c>, which is why every
    /// route in this server ended in <c>/0</c>.
    /// </para>
    /// <para>
    /// <b>The extent is the union of its layers', and the spatial reference is
    /// the first layer's.</b> A service whose layers disagree about their
    /// reference cannot state one, and every client reads a single
    /// <c>spatialReference</c> here — so mixing them is refused at publication
    /// rather than papered over at read time.
    /// </para>
    /// </remarks>
    /// <param name="serverMaxRecordCount">
    /// What this deployment permits at most, so the document never advertises more than the
    /// server will give. Configurable since 2026-08-19; it was a compile-time constant.
    /// </param>
    /// <param name="copyrightText">The service's credits — copyright and attribution — or null for none.</param>
    /// <param name="tables">Its tables — ADR-213 — in index order; none when null.</param>
    public static object Service(
        IReadOnlyList<ServiceLayer> layers,
        string capabilities,
        string? description = null,
        IReadOnlyList<ServiceGroup>? groups = null,
        int? maxRecordCount = null,
        int serverMaxRecordCount = MaxRecordCount,
        string? copyrightText = null,
        IReadOnlyList<ServiceTable>? tables = null)
    {
        ArgumentNullException.ThrowIfNull(layers);
        // <b>An empty capabilities string is a real state, and refusing it was a 500 on a public
        // document.</b> Found 2026-08-17: `hosted/look_EarlyAlert` carried `capability_ceiling = {}`
        // — an explicit ceiling of *no operations* — so `Restrict` returned nothing, `Join` produced
        // `""`, and this guard threw. The service document answered **500** to an anonymous client,
        // and sixteen conformance tests with it.
        //
        // <b>The guard was asking the wrong question.</b> Null or whitespace is not one condition
        // here: null is a caller that forgot to pass anything, and empty is a service configured to
        // offer nothing. ArcGIS expresses the second as `"capabilities": ""`, which is a document a
        // client can read and act on. So null still throws — that is a programming error — and empty
        // renders.
        //
        // <b>It is this month's recurring class again</b>, from the other end: the write path
        // accepted a state the read path could not represent. D-57 was a setter writing a column
        // nothing read; this is a setter writing a value nothing could render. The lesson each time
        // is that the two paths have to agree about what the set of values *is*.
        ArgumentNullException.ThrowIfNull(capabilities);

        // A service with no layers is a real state — it has been created and not
        // filled yet — and it still has to answer with a valid document.
        int srid = layers.Count > 0 ? layers[0].Srid : 4326;
        Envelope? extent = Union(layers);

        return new
        {
            currentVersion = CurrentVersion,
            serviceDescription = string.Empty,
            hasVersionedData = false,
            supportsDisconnectedEditing = false,

            // ADR-288 §5.8: false here, and turned true — with syncCapabilities and Sync — for a sync-enabled hosted
            // service by `Offline.SyncDocument.ApplyToService`, so every other service says what ArcGIS's say.
            syncEnabled = false,
            hasStaticData = IsStatic(capabilities),
            maxRecordCount = AdvertisedMaxRecordCount(maxRecordCount, serverMaxRecordCount),
            supportedQueryFormats = "JSON, geoJSON, PBF",

            // <b>Computed per caller, and saying so accurately is the point.</b>
            // ADR-008 §2's never-degrade-silently applies here before anywhere
            // else: a client reads this string to decide whether to offer an
            // edit button, so over-claiming puts that button in front of
            // somebody who will be refused when they press it.
            capabilities,
            description = description ?? string.Empty,
            // Its owner's credits, which every client shows in its attribution.
            copyrightText = copyrightText ?? string.Empty,
            spatialReference = SpatialReference(srid),
            initialExtent = ExtentOrNull(InitialOf(layers) ?? extent, srid),
            fullExtent = ExtentOrNull(extent, srid),
            allowGeometryUpdates = capabilities.Contains("Update", StringComparison.Ordinal),
            units = UnitsOf(srid),

            // <b>One flat array holding a tree, which is ArcGIS's shape and not
            // an approximation of it.</b> Groups and feature layers share one
            // numbering and one list; the structure is carried by
            // <c>parentLayerId</c> and <c>subLayerIds</c> rather than by
            // nesting. A client reads the list once and rebuilds the tree.
            //
            // <b>-1 means no parent; null would mean unknown.</b> The two are
            // different answers and clients treat them differently, so the
            // field is always written.
            layers = Tree(layers, groups ?? []),
            tables = TablesOf(tables),
        };
    }

    /// <summary>The <c>tables</c> array of a service document — ADR-213 — in index order.</summary>
    /// <param name="tables">The tables, or null for none.</param>
    /// <returns>One entry per table.</returns>
    public static object[] TablesOf(IReadOnlyList<ServiceTable>? tables) =>
        [.. (tables ?? []).OrderBy(t => t.Id).Select(t => (object)new
        {
            id = t.Id,
            name = t.Name,
            catalogName = t.CatalogName ?? t.Name,
        })];

    /// <summary>
    /// Groups and feature layers as one list, ordered by index.
    /// </summary>
    /// <remarks>
    /// <b>Ordered by id, because the ids are the order.</b> A client that draws
    /// the list in the order given, with a group's children indented beneath it,
    /// gets the publisher's arrangement — and indices are allocated in
    /// publication order, so sorting by id is sorting by when things were added.
    /// </remarks>
    private static object[] Tree(
        IReadOnlyList<ServiceLayer> layers, IReadOnlyList<ServiceGroup> groups)
    {
        List<(int Id, object Entry)> entries = [];

        foreach (ServiceGroup group in groups)
        {
            entries.Add((group.Id, new
            {
                id = group.Id,
                name = group.Name,
                parentLayerId = group.ParentId ?? -1,
                defaultVisibility = true,

                // <b>Empty stays an empty array, never null.</b> A group with no
                // children is a real state — it was just created — and a client
                // reading null there may treat it as a leaf and draw the group
                // as though it were a layer with no geometry.
                subLayerIds = group.ChildIds.ToArray(),
                minScale = 0,
                maxScale = 0,
                type = "Group Layer",

                // A group has no geometry, and saying so as null rather than
                // omitting the field keeps every entry the same shape.
                geometryType = (string?)null,
            }));
        }

        foreach (ServiceLayer layer in layers)
        {
            entries.Add((layer.Id, new
            {
                id = layer.Id,
                name = layer.Name,
                catalogName = layer.CatalogName ?? layer.Name,
                parentLayerId = layer.ParentId ?? -1,
                defaultVisibility = true,
                subLayerIds = (int[]?)null,
                minScale = layer.MinScale,
                maxScale = layer.MaxScale,
                type = layer.OrientedImagery ? OrientedImageryLayerType : "Feature Layer",
                geometryType = (string?)ArcGisGeometryWriter.TypeName(layer.GeometryType),
            }));
        }

        entries.Sort((a, b) => a.Id.CompareTo(b.Id));

        return [.. entries.Select(e => e.Entry)];
    }

    /// <summary>
    /// The document for a group layer at <c>/FeatureServer/{id}</c>.
    /// </summary>
    /// <param name="group">The group.</param>
    /// <param name="capabilities">What the caller may do in this service.</param>
    /// <returns>The document.</returns>
    /// <remarks>
    /// <b>A group answers at its own index, and answers as a group.</b> A client
    /// that follows a <c>subLayerIds</c> entry, or a person who clicks it in the
    /// directory, arrives here — and getting a 404 for an id the service itself
    /// advertised is the kind of inconsistency that makes a client give up on
    /// the whole service. It has no fields and no extent because it has no data;
    /// those are absent rather than empty, which is the honest difference
    /// between <em>none</em> and <em>not applicable</em>.
    /// </remarks>
    public static object GroupLayerDocument(ServiceGroup group, string capabilities)
    {
        // Empty is a service that offers nothing — see Service() for why that renders
        // rather than throwing.
        ArgumentNullException.ThrowIfNull(capabilities);

        return new
        {
            currentVersion = CurrentVersion,
            id = group.Id,
            name = group.Name,
            type = "Group Layer",
            description = string.Empty,
            parentLayerId = group.ParentId ?? -1,
            subLayerIds = group.ChildIds.ToArray(),
            defaultVisibility = true,
            minScale = 0,
            maxScale = 0,
            capabilities,

            // Said out loud rather than left to inference. A client that tries
            // to query a group gets a refusal from the query endpoint; this is
            // where it can find out first.
            note = "A group layer organises other layers and holds no data of its own. It has no "
                 + "fields and cannot be queried; query the layers listed in subLayerIds.",
        };
    }

    /// <summary>The smallest box containing every layer's, or null.</summary>
    private static Envelope? Union(IReadOnlyList<ServiceLayer> layers)
    {
        Envelope? union = null;

        foreach (ServiceLayer layer in layers)
        {
            if (layer.Extent is not { } extent)
            {
                continue;
            }

            union = union is not { } sofar
                ? extent
                : new Envelope(
                    Math.Min(sofar.MinX, extent.MinX),
                    Math.Min(sofar.MinY, extent.MinY),
                    Math.Max(sofar.MaxX, extent.MaxX),
                    Math.Max(sofar.MaxY, extent.MaxY));
        }

        return union;
    }

    /// <summary>The layer document at <c>/rest/services/{name}/FeatureServer/0</c>.</summary>
    /// <param name="layer">The layer definition.</param>
    /// <param name="geometryType">Its declared geometry type, or null for a table — ADR-213 — which answers as one.</param>
    /// <param name="description">Its fields and extent.</param>
    /// <param name="capabilities">What the caller may do.</param>
    /// <param name="servedExtent">The extent already in the served reference, or null.</param>
    /// <param name="servedSrid">The reference the service is served in, or null for the layer's.</param>
    /// <param name="servedWkt">
    /// That reference written out, when the service named a definition rather than a code —
    /// owner decision 2026-09-06. A geometry transformed to a definition carries SRID 0, so the
    /// document says <c>wkt</c> and there is no code to report.
    /// </param>
    /// <param name="relationships">
    /// Declared relationships this layer takes part in, from either side, in the
    /// shape an ArcGIS client reads. A relationship a client cannot discover is
    /// one nobody follows.
    /// </param>
    /// <param name="layerId">
    /// Its number within the service, which is the segment the client used to
    /// reach it. Zero for a single-layer service, which was every service until
    /// 2026-08-15.
    /// </param>
    /// <param name="maxRecordCount">
    /// This service's own row ceiling, or null when it has none. The smaller of it
    /// and the server's is advertised, because that is the one a client will meet.
    /// </param>
    /// <param name="symbology">
    /// The layer's canonical CIM renderer, or null for the generated appearance.
    /// ADR-052 §3.1: this is the only authored artefact for how a layer looks, and
    /// every face derives from it rather than holding its own copy — including this
    /// one, which derives the <c>drawingInfo</c> it writes. <b>Said MapLibre until
    /// 2026-09-09</b>, from ADR-033 §5a, which ADR-052 reversed on 2026-09-03.
    /// </param>
    /// <param name="serverMaxRecordCount">
    /// What this deployment permits at most, so the document never advertises more than the
    /// server will give. Configurable since 2026-08-19; it was a compile-time constant.
    /// </param>
    /// <param name="relationshipsKnown">
    /// Whether <paramref name="relationships"/> is an answer or an absence of one.
    /// <see langword="false"/> only while the platform store is unreachable — see the remarks
    /// on <see cref="RelationshipsUnknown"/>.
    /// </param>
    /// <param name="parentLayerId">
    /// The group this layer sits in, or null for a layer at the top of the service.
    /// </param>
    /// <param name="minScale">The largest scale the layer draws at, or 0 for no limit — ADR-070.</param>
    /// <param name="maxScale">The smallest scale the layer draws at, or 0 for no limit — ADR-070.</param>
    /// <param name="time">The layer's time field and its measured extent, or null when it has none.</param>
    /// <param name="editOwnOnly">Whether editors may change only the features they added — ADR-115.</param>
    /// <param name="copyrightText">The service's credits — copyright and attribution — or null for none.</param>
    /// <param name="cacheMaxAge">The seconds a client may keep this layer's answers, as ArcGIS publishes it; zero, the default, for none.</param>
    /// <param name="displayName">The name to show when it is not the catalogue's, the layer's title; null for the catalogue name.</param>
    /// <param name="attachments">Whether it keeps attachments (ADR-207); null for hosted layers only.</param>
    public static object Layer(
        LayerDefinition layer,
        GeometryKind? geometryType,
        LayerDescription description,
        string capabilities,
        IEnumerable<object>? relationships = null,
        int layerId = 0,
        int? maxRecordCount = null,
        int serverMaxRecordCount = MaxRecordCount,
        string? symbology = null,
        bool relationshipsKnown = true,

        // <b>On the end and optional, because everything before them had callers.</b> Adding a
        // required parameter in the middle of this list broke a test project in CI that nothing
        // local had built — the same rule the `Columns` list keeps for its ordinals, for the
        // same reason.
        Envelope? servedExtent = null,
        int? servedSrid = null,

        // <b>On the end and optional, like the two before it.</b> Two required parameters added
        // mid-list here broke thirteen call sites in CI on 2026-09-05, and the lesson is the
        // reason this one is where it is.
        string? servedWkt = null,

        // <b>The group this layer is in, and it was missing entirely until 2026-09-08.</b> The
        // *service* document said layer 2 was inside group 1; the layer's own document did not
        // carry the key at all, so a client that read a layer directly could not tell it was in
        // a group. Found by ADR-057 condition 5 — pointing Esri's JavaScript API at a grouped
        // service — and on the end for the reason the two above give.
        int? parentLayerId = null,

        // <b>ADR-070, on the end for the reason the four above give.</b> Until then this document
        // did not carry the keys at all, and a client reads their absence as no limit.
        double minScale = 0,
        double maxScale = 0,

        // <b>The layer's time, for ArcGIS clients — 2026-09-15.</b> On the end and optional for the
        // reason the ones above give.
        (string Field, DateTimeOffset? From, DateTimeOffset? Until)? time = null,

        // ADR-115: editors change only what they added. On the end and optional, like the rest.
        bool editOwnOnly = false,

        // Its service's credits, which an ArcGIS client takes from the layer's own document. On the end, like the rest.
        string? copyrightText = null,

        // <b>How long a client may keep this layer's answers — ArcGIS's `cacheMaxAge`, 2026-10-15 (ADR-101 #3).</b>
        // The seconds `Cache-Control` already carries on `query`; zero for a layer somebody can edit, which nobody
        // keeps. On the end and optional, as the rule above says.
        int? cacheMaxAge = null,

        // <b>What the layer is called here, 2026-10-18</b>: its title when it has one (Pro's table-of-contents name for a
        // layer Pro published), else <c>layer.Name</c>. The catalogue name is still written, as <c>catalogName</c>.
        string? displayName = null,

        // <b>Whether it keeps attachments — ADR-207</b>: a registered layer does where an administrator switched them
        // on; null for the rule before that, hosted layers only. On the end, like the rest.
        bool? attachments = null)
    {
        ArgumentNullException.ThrowIfNull(layer);
        ArgumentNullException.ThrowIfNull(description);
        // Empty is a service that offers nothing — see Service() for why that renders
        // rather than throwing.
        ArgumentNullException.ThrowIfNull(capabilities);

        string shownName = displayName is { Length: > 0 } ? displayName : layer.Name;

        // A table has nothing to draw, so it has no drawing info rather than a generated one (ADR-213).
        object? drawing = null;
        bool generated = false;

        if (geometryType is { } drawn)
        {
            drawing = Drawing(layer.Name, drawn, symbology, out generated);
        }

        object document = new
        {
            currentVersion = CurrentVersion,
            id = layerId,
            name = shownName,

            // The address the clients of this server use for the layer, which `name` is not once it has a title.
            catalogName = layer.Name,
            type = "Feature Layer",
            description = string.Empty,
            geometryType = geometryType is { } kind ? ArcGisGeometryWriter.TypeName(kind) : null,
            copyrightText = copyrightText ?? string.Empty,

            // <b>-1 for a layer at the top, which is what the specification means by no
            // parent</b> — the same spelling `Service()` and `GroupLayerDocument()` already use
            // for a group at the top. Null would be a third way of saying it, in a document that
            // already has two readers.
            parentLayerId = parentLayerId ?? -1,

            // <b>Always null, and emitted rather than omitted.</b> A feature layer has no
            // children; a client that reads the key and finds nothing learns that, and one that
            // does not find the key at all has to guess whether this server forgot.
            subLayerIds = (int[]?)null,

            // Null when the layer has no integer identity. ADR-013 §2a: such a
            // layer is refused by the query endpoint, and a client reading this
            // document learns why before it tries.
            objectIdField = layer.IntegerIdentityColumn,
            // ArcGIS's statement of the same column, which the Maps SDK reads before objectIdField — V-88.
            uniqueIdField = layer.IntegerIdentityColumn is { } identity
                ? new { name = identity, isSystemMaintained = layer.IsHosted }
                : null,
            displayField = DisplayField(layer, description),
            // <b>The layer's GlobalID column where it has one — 2026-09-15.</b> This was always
            // empty, while ADR-013 §2 said hosted layers carried one. See `GlobalIds`.
            globalIdField = GlobalIds.FieldOf(description.Fields) ?? string.Empty,

            // <b>Said where applyEdits honours useGlobalIds=true — the ArcGIS veteran's second review, N8.</b> The layer's
            // applyEdits has matched features by GlobalID since 2026-09-15, and nothing said so; the JS SDK and Field
            // Maps decide on this flag whether to send GlobalIDs at all. Only on a layer that has the column and edits.
            supportsApplyEditsWithGlobalIds = GlobalIds.FieldOf(description.Fields) is not null && !IsStatic(capabilities),

            fields = Fields(layer, description, capabilities),

            // <b>Subtypes, in both of the shapes the ArcGIS REST reference gives them — ADR-065.</b>
            // `typeIdField` and `types` are the older pair, and what an editing client builds its
            // templates from; `subtypeField` and `subtypes` are the newer, and what a subtype group
            // layer reads. They describe one set, so they are written from one object. Null and
            // empty on a layer without subtypes, so a client is told there are none rather than
            // left to guess from an absent key — the reason `domain` has always been null rather
            // than missing.
            typeIdField = description.Subtypes?.Field,
            subtypeField = description.Subtypes?.Field,
            defaultSubtypeCode = description.Subtypes?.DefaultCode,
            types = Types(geometryType, description),
            subtypes = Subtypes(description),

            // <b>One template named after the layer, when it has no subtypes</b> — ArcGIS Server's own default, which
            // every hosted layer it publishes carries. With subtypes the specification puts the templates inside each
            // type, and this stays empty. It was empty here until the ArcGIS gap review of 2026-10-17: the argument
            // was that nobody had authored one, but this one makes no choice — its prototype sets no attribute — and
            // an editing client builds its *create* list from templates, so an empty list offered nothing to create.
            templates = description.Subtypes is null
                ? new object[]
                {
                    new
                    {
                        name = shownName,
                        description = string.Empty,
                        prototype = new { attributes = new Dictionary<string, object?>() },
                        drawingTool = DrawingTool(geometryType),
                    },
                }
                : Array.Empty<object>(),
            // <b>The reference this layer is served in, which is not always the one its table
            // is stored in.</b> ADR-057 §5c: a service may name its own, and a document that
            // reported the table's while the query answered the service's would be a contract
            // the response contradicts — measured, and the reason D-229 held the query half
            // back until this existed. The caller hands over an extent already moved, because
            // relabelling numbers measured in another reference is the worse of the two wrongs.
            extent = ExtentOrNull(
            servedExtent ?? description.Extent, servedSrid ?? layer.Srid, servedWkt),

            // <b>The reference, said even when there is no extent to carry it — 2026-09-15.</b> A
            // layer with no features has no extent, and the extent was the only place this document
            // named its reference, so a client opening a newly designed layer to start editing had
            // no way to learn it; found by a conformance test designing one in 4326. ArcGIS names it
            // here as well.
            sourceSpatialReference = SpatialReference(servedSrid ?? layer.Srid, servedWkt),

            // <b>The scales the layer draws at — ADR-070.</b> An ArcGIS client turns the layer off
            // outside them and asks for nothing, which is what protects a dense layer from a map
            // zoomed out over all of it; the tile and export faces enforce the same numbers for a
            // client that does not.
            minScale,
            maxScale,

            capabilities,

            // <b>Editor tracking, as the ArcGIS REST reference names it — ADR-064.</b> Which
            // columns record who created and last changed a feature and when, and — once a
            // creator is recorded — the creator field a client reads. Null on a layer
            // that records none, so a client is told there is no tracking rather than left to
            // guess from an absent key.
            editFieldsInfo = description.Tracking.Any
                ? (object?)new
                {
                    creationDateField = description.Tracking.Created,
                    creatorField = description.Tracking.Creator,
                    editDateField = description.Tracking.Edited,
                    editorField = description.Tracking.Editor,

                    // The dates are the database's clock, written as timestamps with a zone.
                    dateFieldsTimeReference = new { timeZone = "UTC", respectsDaylightSaving = false },
                }
                : null,
            // <b>Null always, since 2026-09-16 — ADR-075.</b> This said *others may not update or
            // delete* on every tracked layer, which was true while `features:edit` reached only the
            // caller's own features. The owner's rule replaced that: a layer is written to by its
            // owner, an administrator or a shared-update group, and each of those reaches every
            // feature — so the object would now tell a group's members they cannot change what the
            // server lets them change. ArcGIS emits it only where ownership-based access is
            // enforced, and nothing here enforces it any more.
            //
            // <b>And said again since ADR-115, where it is enforced</b>: a layer that holds its editors to their own
            // features says so, which is what Field Maps reads to offer Edit only on a feature the user added. Others
            // still query; the owner and administrators are not bound, which ArcGIS does not express here either.
            ownershipBasedAccessControlForFeatures = editOwnOnly
                ? (object?)new
                {
                    allowOthersToQuery = true,
                    allowOthersToUpdate = false,
                    allowOthersToDelete = false,
                    allowAnonymousToQuery = true,
                    allowAnonymousToUpdate = false,
                    allowAnonymousToDelete = false,
                }
                : null,

            // <b>What this layer looks like, which this document said nothing about until
            // 2026-08-17 (ADR-033).</b> An ArcGIS client with no `drawingInfo` invents a
            // default, so the same layer arrived grey in one client and blue in another
            // and the server had no opinion. It is generated rather than authored until
            // somebody stores a style — `drawingInfoGenerated` says which, because a
            // default presented as a decision is a decision nobody made.
            drawingInfo = drawing,
            drawingInfoGenerated = generated,

            maxRecordCount = AdvertisedMaxRecordCount(maxRecordCount, serverMaxRecordCount),
            // <b>The three page figures ArcGIS's layer carries beside it, all the same one here — V-88, ADR-197 §3.</b>
            // A standard query and a tile query are cut at the same page, and `maxRecordCountFactor` is not
            // honoured (the ceiling stays), so a factor of 1 is the truth and a client multiplying by it asks for
            // what it gets. They were absent, and a client reading them fell back to its own guesses.
            standardMaxRecordCount = AdvertisedMaxRecordCount(maxRecordCount, serverMaxRecordCount),
            tileMaxRecordCount = AdvertisedMaxRecordCount(maxRecordCount, serverMaxRecordCount),
            maxRecordCountFactor = 1,
            supportedQueryFormats = "JSON, geoJSON, PBF",
            // Hosted layers, and registered ones that keep attachments (ADR-207): declaring a capability on a layer
            // that refuses it is worse than not declaring it.
            hasAttachments = attachments ?? layer.IsHosted,

            // <b>What queryAttachments can filter and read — ADR-309 §1.</b> `keywords` and the rest are the properties
            // the endpoint answers; `exifInfo` is enabled since D-462 (2026-12-10): a JPEG's EXIF is read when
            // `returnMetadata=true` is asked, and null otherwise, as the reference says.
            // Said only where attachments are kept, because a client that finds this list offers to query by it.
            attachmentProperties = (attachments ?? layer.IsHosted)
                ? new object[]
                {
                    // D-462, 2026-12-10: each with the `fieldName` an `attachmentsDefinitionExpression` names it by — the
                    // reference says a client takes the names from here (10.8.1), and ArcGIS Online and Enterprise both
                    // write one (observed). The upper-case spellings are Enterprise 10.91's; every spelling is accepted.
                    new { name = "id", fieldName = "ATTACHMENTID", isEnabled = true },
                    new { name = "name", fieldName = "ATT_NAME", isEnabled = true },
                    new { name = "size", fieldName = "DATA_SIZE", isEnabled = true },
                    new { name = "contentType", fieldName = "CONTENT_TYPE", isEnabled = true },
                    new { name = "keywords", fieldName = "KEYWORDS", isEnabled = true },
                    new { name = "exifInfo", fieldName = "EXIFINFO", isEnabled = true },
                }
                : null,

            // <b>Declared relationships, so a client can find them.</b> A
            // relationship a client cannot discover is one nobody follows —
            // queryRelatedRecords needs an id, and this document is the only
            // place an ArcGIS client looks for it.
            relationships = relationships ?? Array.Empty<object>(),
            hasStaticData = IsStatic(capabilities),
            isDataVersioned = false,

            // Every version of every feature kept by the database, with when it was true — ADR-078.
            isDataArchived = description.Archived,

            // <b>Where the ArcGIS Maps SDK actually looks — found 2026-10-07 with the SDK pointed at an
            // archived layer.</b> `capabilities.query.supportsHistoricMoment` is read from this object,
            // not from `advancedQueryCapabilities` below, so with only that one the SDK said false and
            // answered historic queries anyway — a client that reads the flag before offering a time
            // slider would never offer one. ADR-078 condition 2.
            archivingInfo = ArchivingInfo(description),

            // <b>Two of these were false while the query endpoint honoured
            // them, and that is the never-degrade-silently rule broken in the
            // direction nobody checks.</b> ADR-008 §2 is usually read as "do not
            // over-claim", because over-claiming puts a button in front of
            // somebody that returns an error. Under-claiming is quieter and not
            // harmless: a client reading supportsPagination=false does not page,
            // so it asks for the whole layer in one request or gives up on the
            // large ones. resultOffset and resultRecordCount have worked since
            // the query endpoint was written, and orderByFields with them.
            //
            // <b>Pagination is honest here because the order is deterministic.</b>
            // Esri's documentation is explicit that a paginated query with a
            // constant where clause must return a consistent sort order across
            // pages, and PostgreSQL's LIMIT/OFFSET without an ORDER BY does not
            // — page two can repeat rows from page one. The provider therefore
            // orders by the identity column whenever an offset is given
            // (PostGisFeatureSource), which is what makes the claim true rather
            // than merely convenient.
            // <b>Standardized queries only — measured 2026-11-20 (ADR-083 condition 2).</b> The where clause is this server's
            // own grammar, ArcGIS's standardized list and nothing passed to the database, which is what the flag says; an
            // ArcGIS client reads it (the Maps SDK's `supportsStandardizedQueriesOnly`), and Map Viewer offered no date
            // field to filter on a layer without it. Esri's sample server says it on every layer.
            useStandardizedQueries = true,
            supportsAdvancedQueries = true,
            supportsStatistics = true,
            supportsPagination = true,
            supportsOrderBy = true,
            supportsDistinct = true,
            // A table has no extent to return, and ArcGIS's own answers returnExtentOnly with a 400 (ADR-213).
            supportsReturningQueryExtent = geometryType is not null,

            // <b>The nested object is the one clients actually read.</b> The
            // flat flags above are the older shape and are kept because some
            // clients still look at them; advancedQueryCapabilities is where the
            // ArcGIS REST specification puts these, and a client that reads only
            // it would have concluded we support nothing.
            // <b>Audited against the parser on 2026-08-15, not carried
            // forward.</b> Every true below names a parameter
            // FeatureServerQueryParameters honours today, and every false names
            // one it refuses by name with a reason. The list went stale once
            // already — pagination and ordering sat false for weeks while both
            // worked — so the rule now is that changing a flag and changing the
            // parser are the same commit.
            advancedQueryCapabilities = new
            {
                supportsPagination = true,
                supportsOrderBy = true,
                supportsStatistics = true,
                supportsDistinct = true,
                supportsReturningQueryExtent = geometryType is not null,

                // <b>queryAttachments answers where attachments do — 2026-09-15.</b>
                supportsQueryAttachments = attachments ?? layer.IsHosted,
                // ADR-309 §1: read by queryAttachments since 2026-11-21; orderByFields since 2026-12-10 (D-462).
                supportsQueryAttachmentsCountOnly = attachments ?? layer.IsHosted,
                supportsQueryAttachmentsWithReturnUrl = attachments ?? layer.IsHosted,
                supportsQueryAttachmentOrderByFields = attachments ?? layer.IsHosted,
                // <b>From the source, since a layer's file cannot answer it — ADR-066.</b>
                supportsQueryWithDistance = description.AnswersDistance,
                // <b>False from 2026-08-16 until the clause was parsed the way `where` is — D-41, Q-109.</b> It was
                // true before for the wrong reason: the clause was appended to the SQL statement unparsed, so the
                // flag advertised an injection as a feature. Now HavingClause rebuilds it with bound literals, and a
                // GeoParquet layer, whose statement takes none, says false.
                supportsHavingClause = description.AnswersHaving,
                // queryTopFeatures, answered where the source has a window (the ArcGIS gap review, 2026-10-17).
                supportsTopFeaturesQuery = description.AnswersTopFeatures,
                // Read on PostGIS polygon layers since the ArcGIS gap review of 2026-10-17; ignored before.
                supportsReturningGeometryCentroid = description.AnswersCentroid
                    && geometryType is GeometryKind.Polygon or GeometryKind.MultiPolygon,

                // <b>About outStatistics, groupBy and orderBy, not about `where`.</b> Esri's layer
                // reference ties this flag to an expression in those three — `onStatisticField`
                // as `str_angle*100`, its only example. False until the ArcGIS gap review of
                // 2026-10-17; since then `onStatisticField` takes an expression the where grammar
                // reads and binds (StatisticExpression), on PostGIS layers. <b>groupBy and orderBy
                // still take names only, and refuse an expression by name</b> — D-301.
                supportsSqlExpression = description.AnswersStatisticExpressions,
                // <b>`returnCountOnly` with `returnDistinctValues` — true since the ArcGIS gap review.</b>
                // Esri's reference names the flag without defining it; the query page's only count of
                // distinct values is that pair, which both providers have answered since 2026-08-19
                // (INFERRED that the flag means it, ADR-197 §2).
                supportsCountDistinct = true,
                supportsQueryWithResultType = false,

                // <b>True since 2026-09-04.</b> `PERCENTILE_CONT` and `PERCENTILE_DISC` are
                // served through PostgreSQL's ordered-set aggregates, with the fraction in
                // `statisticParameters.value` -- added because quantile classification needs a
                // statistic none of the others can produce (ADR-052 §3.11). This flag stayed
                // false for a day after `outStatistics` learned the two types, which is a
                // capability report disagreeing with the capability.
                supportsPercentileStatistics = true,

                // <b>A layer that keeps its history answers `historicMoment` — ADR-078.</b> The
                // parser refuses the parameter on every other layer, so this flag and that refusal
                // are the same fact.
                supportsQueryWithHistoricMoment = description.Archived,
            },

            // <b>What queryBins answers — ADR-309 §4.</b> Said where the source answers it (PostGIS) and nowhere else, one flag
            // for each thing the endpoint does and false for each it refuses by name. The reference defines the flags in
            // `queryBinsCapabilities`; where they sit in the layer document is INFERRED (the layer's top level).
            queryBinsCapabilities = description.AnswersBins
                ? new
                {
                    supportsAsync = false,
                    supportsAutoIntervalBin = true,
                    supportsFixedIntervalBin = true,
                    supportsFixedBoundariesBin = true,
                    supportsDateBin = true,
                    supportsStackBy = true,  // D-461, 2026-12-10
                    supportsSplitBy = true,  // D-461, 2026-12-10
                    supportsFirstDayOfWeek = true,
                    supportsSnapToData = true,
                    supportsReturnFullIntervalBin = true,
                    supportsNormalization = false,
                    supportsClassificationBin = false,
                    supportedStatisticTypes = new[]
                    {
                        "count", "sum", "min", "max", "avg", "stddev", "var", "percentile_cont", "percentile_disc",
                    },
                }
                : null,

            // <b>What the column declares, since `query` returns it — ADR-077, step 3.</b> These were false
            // as literals while the model could hold x and y only, and ADR-074 argued that true would offer
            // an elevation `query` never returned. It returns it now to a caller who sends `returnZ=true`,
            // which is what a client reads `hasZ` to decide to do. A bare `geometry` column declares
            // nothing and stays false (ADR-074 §4.1).
            hasZ = (description.StoredOrdinates & GeometryOrdinates.Z) != 0,
            hasM = (description.StoredOrdinates & GeometryOrdinates.M) != 0,

            // <b>Was false, 2026-09-13 to 2026-09-17, on a layer whose geometry this server would not rewrite whole —
            // ADR-074 §4.</b> The rule is otherwise *the capability set contains Update*, which
            // is the specification's derivation and is what the service document computes. It
            // over-claimed by one case: `PostGisFeatureWriter` refuses every geometry update to
            // a feature whose stored geometry carries Z or M, because writing this server's flat
            // shape over it discards an ordinate the client never saw (ADR-008 §4.5a) — so a
            // three-dimensional layer offered an edit tool that answered *refused* on every
            // save. Attribute editing is untouched, which is why `capabilities` still says
            // `Update`.
            // <b>And the case closed on 2026-09-17 — ADR-077 §10</b>: the writer now holds a geometry to the
            // row's own ordinates in both directions, so an edit that carries what the row stores is written,
            // and one that does not is refused with the reason.
            allowGeometryUpdates = capabilities.Contains("Update", StringComparison.Ordinal),
            // <b>True since f=pbf is answered — ADR-073.</b> `quantizationParameters` names the
            // integer grid a pbf geometry is written on; a json answer stays at full precision.
            supportsCoordinatesQuantization = true,

            // <b>Said since 2026-10-14, a fortnight after the route answered — ADR-105.</b> The ArcGIS API
            // for Python reads these before it sends anything, and `FeatureLayer.append` stopped in the
            // client with *Append is not supported on this layer* while `uploads/upload` and `append` both
            // worked. A hosted layer is the one the route accepts (`HostedLayerAtAsync`), and these are the
            // two formats it reads; a registered table is appended to by nobody. A CSV and a workbook since ADR-257,
            // which the same reader takes (ArcGisAppendEndpoints.Formats).
            cacheMaxAge = cacheMaxAge ?? 0,
            //
            // <b>Registered layers too since ADR-310</b>, where the caller may add features and the source takes writes: the
            // file's features go through the layer's edit writer, as an applyEdits adds do. JSON Lines since the same
            // decision, read by the reader that reads the others.
            supportsAppend = layer.IsHosted || (capabilities.Contains("Create", StringComparison.Ordinal) && description.Writable == true),
            supportedAppendFormats = layer.IsHosted || (capabilities.Contains("Create", StringComparison.Ordinal) && description.Writable == true)
                ? AppendFormats
                : string.Empty,

            // <b>What the query answers, which was nine relations while this said one.</b> A client
            // that reads the list offers only what is in it, so the Maps SDK's spatial filter
            // widgets offered *intersects* against a layer that computed contains, within and a
            // DE-9IM pattern. A source that answers no distance — a GeoParquet file — answers the
            // three box-and-intersects relations and no more, and says so.
            supportedSpatialRelationships = description.AnswersRelations
                ? new[]
                {
                    "esriSpatialRelIntersects", "esriSpatialRelContains", "esriSpatialRelCrosses",
                    "esriSpatialRelEnvelopeIntersects", "esriSpatialRelIndexIntersects",
                    "esriSpatialRelOverlaps", "esriSpatialRelTouches", "esriSpatialRelWithin",
                    "esriSpatialRelRelation",
                }
                : new[] { "esriSpatialRelIntersects", "esriSpatialRelEnvelopeIntersects", "esriSpatialRelIndexIntersects" },

            // <b>Present when the layer has a time field — 2026-09-15.</b> The field could be set
            // (`PUT /admin/layers/{name}/time-field`) and only WMS heard of it: no FeatureServer
            // document said the layer had time, so the Maps SDK's time slider and ArcGIS Pro's time
            // tools never offered it, and `time=` on the query was refused. The extent is the one
            // WMS measures; an end field, a track field and an interval this server does not have
            // are said as absent rather than guessed.
            timeInfo = TimeInfo(time),
        };

        object answered = relationshipsKnown ? document : RelationshipsUnknown(document);
        return geometryType is null ? AsTable(answered) : answered;
    }

    /// <summary>The keys a table's document does not have, because each describes a geometry — ADR-213.</summary>
    /// <remarks>
    /// <b>Read off ArcGIS's own table document</b> — Esri's sample server, <c>ServiceRequest/FeatureServer/1</c>, 2026-10-21 —
    /// which carries none of them. Removed rather than written as null, because that document does not say
    /// <c>geometryType: null</c>: it has no such key, and a client that tells a table from a layer by the key's presence is
    /// following ArcGIS.
    /// </remarks>
    private static readonly string[] TableLacks =
    [
        "geometryType", "extent", "sourceSpatialReference", "minScale", "maxScale", "drawingInfo",
        "drawingInfoGenerated", "hasZ", "hasM", "allowGeometryUpdates", "supportedSpatialRelationships",
        "parentLayerId", "subLayerIds",
    ];

    /// <summary>A layer document turned into a table's: <c>type</c> is <c>Table</c> and the geometry keys are gone.</summary>
    /// <param name="document">The document, an anonymous object or the dictionary <see cref="RelationshipsUnknown"/> makes.</param>
    /// <returns>The table's document.</returns>
    /// <remarks>
    /// <b>A dictionary for the reason <see cref="RelationshipsUnknown"/> gives</b>: one document written once and narrowed,
    /// rather than thirty properties written twice and drifting apart.
    /// </remarks>
    private static Dictionary<string, object?> AsTable(object document)
    {
        Dictionary<string, object?> fields;

        if (document is Dictionary<string, object?> already)
        {
            fields = already;
        }
        else
        {
            fields = new(StringComparer.Ordinal);

            foreach (System.Reflection.PropertyInfo property in document.GetType().GetProperties())
            {
                fields[property.Name] = property.GetValue(document);
            }
        }

        foreach (string key in TableLacks)
        {
            fields.Remove(key);
        }

        fields["type"] = "Table";
        return fields;
    }

    /// <summary>
    /// The same document, saying that its relationships are unknown rather than none.
    /// </summary>
    /// <remarks>
    /// <para>
    /// <b>[ADR-026](../../docs/adr/ADR-026-serving-through-a-platform-store-outage.md)
    /// condition 3.</b> Relationships live only in the platform store, so while that store is
    /// unreachable there is nothing to report them from — and the document reported an empty
    /// list, which is the same answer a layer with no relationships gives. The ADR's own
    /// consequences said so: *<c>X-Catalog-Age</c> is the only thing distinguishing that from a
    /// layer with no relationships, which is thinner than it should be*. A header is a fact
    /// about the response; this is a fact about the layer, and a client or a person reading the
    /// saved document has only the document.
    /// </para>
    /// <para>
    /// <b><c>relationships</c> keeps its empty array, deliberately.</b> ArcGIS has no vocabulary
    /// for *unknown* here, so anything else — null, absent — would be read as none by every
    /// client anyway while breaking the ones that call <c>.length</c> on it. The honest move is
    /// to leave the field a client reads alone and add the fields that say what it means.
    /// </para>
    /// <para>
    /// <b><c>catalogStale</c> is added here rather than invented.</b> The Host's own remark on
    /// <c>RelationshipsForAsync</c> already said *reporting none is a lie by omission unless the
    /// caller is told, which is what <c>catalogStale</c> on the layer document is for* — and
    /// there was no such field. A comment naming a mechanism that does not exist is worse than
    /// no comment, because it stops the next reader looking.
    /// </para>
    /// <para>
    /// <b>A dictionary rather than a second anonymous type</b>, because the alternative is
    /// thirty properties written twice, and the copy that drifts is the one nobody serves. This
    /// runs only while the platform store is down, so its reflection costs nothing that matters.
    /// </para>
    /// </remarks>
    /// <param name="document">The document as it would be served normally.</param>
    /// <returns>The same fields, plus the two that say what is not known.</returns>
    private static Dictionary<string, object?> RelationshipsUnknown(object document)
    {
        Dictionary<string, object?> fields = new(StringComparer.Ordinal);

        foreach (System.Reflection.PropertyInfo property in document.GetType().GetProperties())
        {
            fields[property.Name] = property.GetValue(document);
        }

        fields["relationshipsKnown"] = false;
        fields["catalogStale"] = true;

        return fields;
    }

    /// <summary>
    /// Whether a client may treat the data as unchanging: true only when the document offers no
    /// way to change it.
    /// </summary>
    /// <remarks>
    /// <b>This said true for every layer until 2026-09-15</b>, editable ones included. An ArcGIS
    /// client that reads it may keep what it drew and not ask again, and on a layer that was edited
    /// a minute ago that is a map showing a feature somebody deleted. Found by a review from an
    /// ArcGIS user's side, beside the query's own <c>max-age</c>.
    /// </remarks>
    /// <param name="capabilities">The document's capabilities.</param>
    /// <returns>Whether nothing here edits.</returns>
    public static bool IsStatic(string capabilities) =>
        !(capabilities.Contains("Create", StringComparison.Ordinal)
          || capabilities.Contains("Update", StringComparison.Ordinal)
          || capabilities.Contains("Delete", StringComparison.Ordinal)
          || capabilities.Contains("Editing", StringComparison.Ordinal));

    /// <summary>
    /// A layer's <c>archivingInfo</c>, or null for a layer that keeps no history — one writer for the
    /// FeatureServer and MapServer documents of one layer, since both faces' <c>query</c> answers
    /// <c>historicMoment</c> (ADR-078).
    /// </summary>
    /// <param name="description">The layer as described.</param>
    /// <returns>The object, or null.</returns>
    public static object? ArchivingInfo(LayerDescription description)
    {
        ArgumentNullException.ThrowIfNull(description);

        return description.ArchivedSince is { } since
            ? new { supportsQueryWithHistoricMoment = true, startArchivingMoment = since.ToUnixTimeMilliseconds() }
            : null;
    }

    /// <summary>
    /// A layer's <c>timeInfo</c>, or null for a layer without time — one writer for the FeatureServer and
    /// MapServer documents of one layer (V-73).
    /// </summary>
    /// <param name="time">The time field and its measured extent.</param>
    /// <returns>The object, or null.</returns>
    public static object? TimeInfo((string Field, DateTimeOffset? From, DateTimeOffset? Until)? time) =>
        time is { } declared
            ? new
            {
                startTimeField = declared.Field,
                endTimeField = (string?)null,
                trackIdField = (string?)null,
                timeExtent = new long?[]
                {
                    declared.From?.ToUnixTimeMilliseconds(),
                    declared.Until?.ToUnixTimeMilliseconds(),
                },
                timeReference = (object?)null,
                timeInterval = 0,
                timeIntervalUnits = "esriTimeUnitsUnknown",
                hasLiveData = false,
            }
            : null;

    /// <summary>Maps our field types onto ArcGIS's.</summary>
    /// <remarks>
    /// <b><see cref="FieldType.BigInteger"/> becomes a string, deliberately.</b>
    /// ArcGIS has no 64-bit integer field type at this version and JavaScript
    /// loses integer precision above 2^53 — an OSM identifier silently rounded
    /// is a bug nobody finds. The same choice is made when writing the value, so
    /// the declared type and the emitted value agree.
    /// </remarks>
    public static string TypeName(FieldType type) => type switch
    {
        FieldType.SmallInteger or FieldType.Boolean => "esriFieldTypeSmallInteger",
        FieldType.Integer => "esriFieldTypeInteger",
        FieldType.Single => "esriFieldTypeSingle",
        FieldType.Double => "esriFieldTypeDouble",
        FieldType.Date => "esriFieldTypeDate",
        FieldType.Guid => "esriFieldTypeGUID",
        FieldType.Binary => "esriFieldTypeBlob",
        _ => "esriFieldTypeString",
    };

    /// <summary>
    /// A column's ArcGIS type as a layer document names it: the object id and the GlobalID by their role,
    /// everything else by its data type.
    /// </summary>
    /// <remarks>
    /// <b>Public because two faces write a field list</b> — this document and the MapServer layer. The MapServer
    /// face called <see cref="TypeName"/> directly and so named the object id <c>esriFieldTypeInteger</c>,
    /// which is how the third ArcGIS review found it (V-52): the same column, two types, on two documents about
    /// one layer.
    /// </remarks>
    /// <param name="layer">The layer, for its object id column.</param>
    /// <param name="description">Its columns, for the GlobalID.</param>
    /// <param name="field">The column.</param>
    /// <returns>The <c>esriFieldType…</c> name.</returns>
    public static string FieldTypeOf(LayerDefinition layer, LayerDescription description, FieldDescription field)
    {
        ArgumentNullException.ThrowIfNull(layer);
        ArgumentNullException.ThrowIfNull(description);

        return string.Equals(field.Name, layer.IntegerIdentityColumn, StringComparison.Ordinal)
            ? "esriFieldTypeOID"
            : string.Equals(field.Name, GlobalIds.FieldOf(description.Fields), StringComparison.Ordinal)
                ? "esriFieldTypeGlobalID"
                : TypeName(field.Type);
    }

    /// <summary>
    /// The length an ArcGIS client is told for a field: its declared one, and for a string with none, the length ArcGIS
    /// gives an unbounded text column.
    /// </summary>
    /// <remarks>
    /// <b>Found 2026-10-16 by ArcGIS Pro's own editing engine</b> (ADR-077 condition 5): a PostgreSQL <c>text</c> column
    /// has no declared length, so its field went out with none, and Pro read that as zero — <c>arcpy.da.InsertCursor</c>
    /// refused a five-letter name with <i>Field length exceeded</i> before sending anything. ArcGIS reports an unbounded
    /// text column (SQL Server's <c>nvarchar(max)</c>, a geodatabase field widened past its limit) as 1,073,741,822
    /// characters, and so does this now, on every face that writes <c>length</c>.
    /// </remarks>
    /// <param name="field">The field.</param>
    /// <returns>Its length, or null for a field that is not a string.</returns>
    public static int? LengthOf(FieldDescription field) =>
        field.MaxLength
        ?? (string.Equals(TypeName(field.Type), "esriFieldTypeString", StringComparison.Ordinal) ? UnboundedTextLength : null);

    /// <summary>The length ArcGIS gives a text column with no limit.</summary>
    public const int UnboundedTextLength = 1_073_741_822;

    private static object[] Fields(
        LayerDefinition layer, LayerDescription description, string capabilities) =>
        [.. description.Fields.Select(field => new
        {
            name = field.Name,
            type = FieldTypeOf(layer, description, field),
            // <b>The layer's label, and the column's own name when it has none — ADR-063.</b>
            // This sent the name as the alias for every field, which is not *no alias* but a
            // wrong one: a client shows it, and a geodatabase import that read the operator's
            // own labels threw them away before they could get here.
            alias = field.Label,
            length = LengthOf(field),
            nullable = field.Nullable,

            // The object id is never editable even when the layer is: it is
            // assigned by the database, and a client offering to change it would
            // be offering to break every reference to the feature.
            editable = capabilities.Contains("Update", StringComparison.Ordinal)
                && !string.Equals(field.Name, layer.IntegerIdentityColumn, StringComparison.Ordinal)

                // <b>ADR-064: who created or changed a row, and when, is this server's to
                // write.</b> The writer replaces whatever a client sends for these, and the
                // document says so here rather than letting a client find out.
                && !field.Maintained

                // The GlobalID is filled by this server and never changes, like the object id.
                && !string.Equals(field.Name, GlobalIds.FieldOf(description.Fields), StringComparison.Ordinal),
            // <b>ADR-065: what values the column may hold, and null when any its type allows.</b>
            // The writer both faces share refuses a value outside it, so a drop-down here is not a
            // suggestion a hand-made applyEdits can ignore.
            domain = field.Domain is { } domain ? Domain(domain) : null,
        })];

    /// <summary>A domain in the ArcGIS REST API's domain-object shape.</summary>
    /// <param name="domain">The domain.</param>
    /// <returns>The object.</returns>
    public static object Domain(FieldDomain domain)
    {
        ArgumentNullException.ThrowIfNull(domain);

        return domain.Kind == DomainKind.Range
            ? new
            {
                type = "range",
                name = domain.Name,
                range = new[] { Scalar(domain.Min), Scalar(domain.Max) },
            }
            : new
            {
                type = "codedValue",
                name = domain.Name,
                codedValues = domain.Codes.Select(c => new { name = c.Name, code = Scalar(c.Code) }).ToArray(),
            };
    }

    /// <summary>A domain value as JSON writes it: a number or a string.</summary>
    private static object? Scalar(DomainValue? value) =>
        value is not { } known ? null
        : known.Number is { } number ? number
        : known.Text;

    /// <summary>
    /// What a subtype says about each column's domain: its own, or <c>inherited</c>.
    /// </summary>
    /// <remarks>
    /// <b>Every column that has a domain for any feature is named</b>, so a client reading one
    /// subtype learns that a column it has a drop-down for elsewhere keeps the column's own here,
    /// rather than inferring it from a missing key.
    /// </remarks>
    private static Dictionary<string, object> SubtypeDomains(Subtype type, LayerDescription description)
    {
        Dictionary<string, object> domains = new(StringComparer.Ordinal);

        foreach (FieldDescription field in description.Fields)
        {
            if (type.Domains.TryGetValue(field.Name, out FieldDomain? own))
            {
                domains[field.Name] = Domain(own);
            }
            else if (field.Domain is not null || description.Subtypes!.Varies(field.Name))
            {
                domains[field.Name] = new { type = "inherited" };
            }
        }

        return domains;
    }

    /// <summary>A subtype's defaults, which a template carries and a subtype reports.</summary>
    private static Dictionary<string, object?> Defaults(Subtype type)
    {
        Dictionary<string, object?> defaults = new(StringComparer.Ordinal);

        foreach ((string column, DomainValue value) in type.Defaults)
        {
            defaults[column] = Scalar(value);
        }

        return defaults;
    }

    /// <summary>The <c>types</c> array: one per subtype, each with its template.</summary>
    /// <remarks>
    /// <b>A template per subtype, named after it, whose prototype sets the subtype column to its
    /// code</b> and carries its defaults. That is the shape the web map specification's type
    /// object gives, and it is what an editing client offers a person to choose from.
    /// </remarks>
    private static object[] Types(GeometryKind? geometryType, LayerDescription description)
    {
        if (description.Subtypes is not { } subtypes)
        {
            return [];
        }

        return [.. subtypes.Types.Select(type =>
        {
            Dictionary<string, object?> attributes = Defaults(type);
            attributes[subtypes.Field] = type.Code;

            return (object)new
            {
                id = type.Code,
                name = type.Name,
                domains = SubtypeDomains(type, description),
                templates = new[]
                {
                    new
                    {
                        name = type.Name,
                        description = string.Empty,
                        prototype = new { attributes },
                        drawingTool = DrawingTool(geometryType),
                    },
                },
            };
        })];
    }

    /// <summary>The <c>subtypes</c> array.</summary>
    private static object[] Subtypes(LayerDescription description) =>
        description.Subtypes is not { } subtypes
            ? []
            : [.. subtypes.Types.Select(type => (object)new
            {
                code = type.Code,
                name = type.Name,
                defaultValues = Defaults(type),
                domains = SubtypeDomains(type, description),
            })];

    /// <summary>The drawing tool a template offers, from the layer's geometry.</summary>
    private static string DrawingTool(GeometryKind? geometryType) => geometryType switch
    {
        GeometryKind.Point or GeometryKind.MultiPoint => "esriFeatureEditToolPoint",
        GeometryKind.LineString or GeometryKind.MultiLineString => "esriFeatureEditToolLine",
        GeometryKind.Polygon or GeometryKind.MultiPolygon => "esriFeatureEditToolPolygon",

        // A table draws nothing (ADR-213), which is what ArcGIS's own table templates say.
        null => "esriFeatureEditToolNone",

        // enum-default-is-deliberate: every kind is named above; a value cast in from outside the
        // enum draws nothing rather than a shape the layer cannot hold.
        _ => "esriFeatureEditToolNone",
    };

    /// <summary>
    /// The field a client labels features with by default.
    /// </summary>
    /// <remarks>
    /// The first text field that is not the object id, because that is almost
    /// always the name of the thing. Falling back to the object id gives a map
    /// labelled with row numbers, which is unhelpful but honest — and better
    /// than an empty string, which some clients render as a blank callout.
    /// </remarks>
    /// <param name="layer">The layer.</param>
    /// <param name="description">Its columns.</param>
    /// <returns>The field's name.</returns>
    public static string DisplayField(LayerDefinition layer, LayerDescription description)
    {
        foreach (FieldDescription field in description.Fields)
        {
            if (field.Type == FieldType.Text
                && !string.Equals(field.Name, layer.IntegerIdentityColumn, StringComparison.Ordinal))
            {
                return field.Name;
            }
        }

        return layer.IntegerIdentityColumn ?? layer.IdentityColumn;
    }

    /// <summary>
    /// A spatial reference object: a code, or the definition when there is no code.
    /// </summary>
    /// <remarks>
    /// <b>`wkt` is the specification's own alternative to `wkid`, not an invention.</b> A
    /// service may be served in a reference EPSG has no number for — owner decision 2026-09-06,
    /// <i>"epsg güzel ama wkt de kabul etmemiz lazım"</i> — and a geometry transformed to a
    /// written definition comes back from PostGIS with SRID 0, so there is no code to report
    /// even if one wanted to invent it.
    /// </remarks>
    /// <param name="srid">The code.</param>
    /// <param name="wkt">The definition, when the reference is one.</param>
    /// <returns>The object a client reads.</returns>
    private static object SpatialReference(int srid, string? wkt = null) =>
        wkt is { Length: > 0 } written
            ? new { wkt = written }
            : new { wkid = srid, latestWkid = srid };

    private static object? ExtentOrNull(Envelope? extent, int srid, string? wkt = null) =>
        extent is { } box
            ? new
            {
                xmin = box.MinX,
                ymin = box.MinY,
                xmax = box.MaxX,
                ymax = box.MaxY,
                spatialReference = SpatialReference(srid, wkt),
            }
            : null;

    /// <summary>
    /// The linear unit of a spatial reference.
    /// </summary>
    /// <remarks>
    /// <b>A two-case guess, and marked as one.</b> 4326 and the other geographic
    /// systems are degrees; everything else is assumed metres, which is wrong
    /// for the US State Plane systems in feet. Getting this right needs the PROJ
    /// lookup that ADR-003 puts behind a port we have not built, so it is
    /// narrow, visible, and cheap to fix when that arrives.
    /// </remarks>
    private static string UnitsOf(int srid) =>
        AxisOrder.IsGeographic(srid) ? "esriDecimalDegrees" : "esriMeters";
}
