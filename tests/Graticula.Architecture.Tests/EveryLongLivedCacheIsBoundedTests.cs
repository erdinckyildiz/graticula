using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;
using Xunit;

namespace Graticula.Architecture.Tests;

/// <summary>
/// Every structure the serving process carries between requests, and what bounds it.
/// </summary>
/// <remarks>
/// <para>
/// <b>[Q-64](../../docs/open-questions.md) asked how a leak is told from a legitimately
/// growing cache with no baseline, and the answer is decomposition rather than
/// history.</b> A fresh deployment has no history and never will on its first day. What
/// it can have is a complete list of what persists between requests, each with a bound
/// that is a property of the catalogue rather than of the request count — and then
/// <em>the heap grew and every count is flat</em> is a leak, and <em>the heap grew and a
/// count grew with it</em> is a cache doing its job. That is the signal the row wanted,
/// available on the first minute of the first day.
/// </para>
/// <para>
/// <b>It only works if the list is complete, which is what this test is.</b> Enumerating
/// them by hand found one that was neither bounded nor counted —
/// [D-160](../../docs/architecture-debt.md), a static dictionary keyed by layer id that
/// nothing ever removed from, growing with every publication a deployment had ever made.
/// One unlisted structure poisons the measurement before it is taken, so a new field
/// fails the build until somebody says what bounds it.
/// </para>
/// <para>
/// <b>Fixed lookup tables are listed too, and marked as fixed.</b> A table of operator
/// names built once at class load is not a cache and cannot grow; saying so costs a line
/// and stops the list reading as though somebody forgot them.
/// </para>
/// </remarks>
public sealed class EveryLongLivedCacheIsBoundedTests
{
    /// <summary>Where the serving process keeps things between requests.</summary>
    private static readonly string[] Assemblies =
    [
        "src/Graticula.Host",
        "src/Graticula.Platform.Postgres",
        "src/Graticula.Api.Wms",
        "src/Graticula.Api.Wfs",
        "src/Graticula.Api.ArcGis",
        "src/Graticula.Api.OgcFeatures",
        "src/Graticula.Api.Tiles",

        // ADR-066: a folder's DuckDB lives as long as the source, and it remembers its files.
        "src/Graticula.Providers.DuckDb",
    ];

    /// <summary>
    /// Each dictionary field that outlives a request, and what stops it growing.
    /// </summary>
    /// <remarks>
    /// <b>The bound must be a property of something other than how many requests have
    /// arrived.</b> A catalogue-shaped bound — layers, data sources, folders — is fine: a
    /// deployment with a thousand layers is allowed a thousand entries. An explicit
    /// capacity is fine. <em>Expires after five minutes</em> on its own is not, because
    /// staleness decides whether to trust an entry and not whether to keep it — which is
    /// precisely how D-160 happened.
    /// </remarks>
    private static readonly Dictionary<string, string> Bounds = new(StringComparer.Ordinal)
    {
        ["GroundTiles._tiles"] = "GroundTiles.MostKept (400) tiles of at most 200 KB; past it the oldest quarter is let go (ADR-404)",
        ["ReportDefinition.Kinds"] = "fixed: the seven kinds of part, and what each needs (ADR-404)",
        ["ReportMaker._layers"] = "one making of one report: the layers of its parts, of which it has at most ReportDefinition.MostParts (ADR-404)",
        ["ReportWords.Languages"] = "fixed: the six languages a report is made in (ADR-404)",
        ["QualityRunner._names"] = "one run: the columns of one findings layer, by the eighteen or so names a finding has (ADR-403)",
        ["QualityRunner._rows"] = "one run: the findings of one check's layer, which takes at most QualityLook.MostFaults of each rule in a run (ADR-403)",
        ["QualityValues._seen"] = "one rule of one run: the values of a layer, refused past QualityLook.MostTold (ADR-403)",
        ["HostedTasks.Others"] = "fixed: the other spellings ArcGIS's own clients use for a parameter, one row for each task that has any (ADR-376)",
        ["HostedTasks.Names"] = "fixed: the one task whose result is named by another parameter than outputName (ADR-376)",
        ["RasterAnalysisEndpoints.Unbuilt"] = "fixed: the raster analysis tasks refused by name, each with why (ADR-376)",
        ["NetworkGraphs._entries"] = "one per network service — a count of published services — forgotten when one is deleted (ADR-322 §5.2); each holds at most two graphs of at most 2,000,000 edges, the one serving and the one being built",
        ["NaParameters._values"] = "one request: an NaParameters is read per solve and holds that request's query and form fields (ADR-322 §5.4)",
        ["NaServerEndpoints._snaps"] = "one request: a Geometries is built per solve and holds the snapped position of each of that request's input locations (ADR-322 §5.4)",
        ["FormDefinition.names"] = "one check: a Checker is built per FormDefinition.Check, and holds the names of one form's questions (ADR-287)",
        ["FormDefinition.searches"] = "one check: a Checker is built per FormDefinition.Check, and holds the search() appearances of one form's rows (ADR-287 §5.23)",
        ["FormDefinition.translated"] = "one sheet: a Columns is built per sheet of one check, and holds that sheet's translated headers (ADR-287)",
        ["FormEndpoints.domainIds"] = "one publish: a Publisher is built per form publish, and holds that form's choice lists (ADR-287)",
        ["ReportTemplate._entries"] = "one report request: a ReportTemplate is opened per upload or report, and holds one template's parts, at most 64 MB unpacked (ADR-301)",
        ["ReportTemplate._parts"] = "one report request: the document, headers and footers of one template, at most its 2,000 parts (ADR-301)",
        ["ReportLookups._maps"] = "one report request: a ReportPrefetch is built per report and holds its maps, at most FormEndpoints.MaximumReportMaps (300) (ADR-301 §5.10)",
        ["ReportLookups._queries"] = "one report request: the queries one template asks while it is filled, each a distinct placeholder of it (ADR-301 §5.11)",
        ["ReportLookups._missingMaps"] = "one report request: the maps one fill asked for and the prefetch has not drawn yet, emptied every round (ADR-301 §5.10)",
        ["ReportLookups._missingQueries"] = "one report request: the queries one fill asked for and the prefetch has not answered yet, emptied every round (ADR-301 §5.11)",
        ["FormEndpoints.relationshipNumbers"] = "one publish: a Publisher is built per form publish, and holds that form's repeats (ADR-287)",
        ["FormDefinition.plain"] = "one sheet: a Columns is built per sheet of one check, and holds that sheet's headers (ADR-287)",
        ["ContingentValuesDocument._used"] = "one request: a DomainDictionaries is built per contingentValues answer, and holds the domains its served groups name, at most the layers' domains (ADR-314 §5.5)",
        ["AdminEndpoints.WebMapTasks._members"] = "one request: an Access is built per tasks answer, and holds at most the organization's groups (ADR-286)",
        ["McpAuthorization.FailedDocuments"] = "addresses whose metadata document failed to read in the last five minutes; at most 1,000 and swept when full (ADR-342)",
        ["McpAuthorization.Registered"] = "client addresses seen in the last hour; swept when over 10,000 and each address is capped at 60 an hour (ADR-342)",
        ["LinearReferencing._known"] = "one per service that was asked whether it has a linear referencing system — a count of services, each answer read again after a while (ADR-378)",
        ["LinearReferencing._gates"] = "one lock per service with a linear referencing system this node has edited — a count of services (ADR-378)",
        ["LinearReferencingEndpoints.Locks.LockFields"] = "fixed: the fields of a lock that a query may name (ADR-378)",
        ["LrsFiles.Kept"] = "at most 50 files handed out by exports, each kept one hour (ADR-378)",
        ["LayerExportEndpoints.Formats"] = "fixed: the three export formats (ADR-107)",
        ["JpegExifReader.Ifd0Tags"] = "fixed: the EXIF IFD0 tags the reader names (D-462, ADR-309 §5.1)",
        ["JpegExifReader.ExifTags"] = "fixed: the EXIF SubIFD tags the reader names (D-462, ADR-309 §5.1)",
        ["JpegExifReader.GpsTags"] = "fixed: the EXIF GPS tags the reader names (D-462, ADR-309 §5.1)",
        ["ModelConverters.Extensions"] = "fixed: the model formats the converters offer (ADR-282, ADR-283)",
        ["ModelConverters.tools"] = "fixed: the converter programs found on the path when the server starts, three at most (ADR-283)",
        ["AdminEndpoints.Meshes.MeshLocks"] = "one lock per 3D object layer this node has edited — a count of layers (ADR-280 §5.4; between nodes, ADR-283 §5.1)",
        ["ArcGisAdminEndpoints.Service.NotKept"] = "fixed: the documented updateDefinition keys this server does not keep (ADR-257 §13)",
        ["TenantDataSources.Roots"] = "one per platform pool the host registers to route by tenant: one (ADR-204)",
        ["OfflinePackagingEndpoints.Jobs"] = "at most MaximumJobs (1,024) finished packaging jobs, each kept ten minutes, oldest forgotten first (ADR-288 section 11a)",
        ["MapAreaRefreshScheduler._attempted"] = "one per scheduled map area whose refresh failed — a count of areas — and each forgotten ten minutes after the failure (D-405)",
        ["ReplicaJobs._jobs"] = "at most ReplicaJobs.MaximumJobs (512) replica jobs, each dropped a day after it finishes; past it a replica request is refused (ADR-288, D-400)",
        ["Tenancy._homes"] = "one per member who has signed in, each re-read after thirty seconds (ADR-204)",
        ["ScenePackages._open"] = "one per version of a scene layer package this node has served, each a document in the store (ADR-269)",
        ["WebhookedServices._known"] = "one per published service an edit has reached, at most MaximumEntries (10,000), forgotten whole when a webhook is written (ADR-266 condition 5)",
        ["PrintEndpoints.Jobs"] = "at most MaximumJobs (1,024) finished print jobs, each kept ten minutes, oldest forgotten first (ADR-265)",
        ["ExportOutputs.Pictures"] = "at most MaximumPictures (1,024) and MaximumBytes (256 MB), each kept ten minutes, oldest forgotten first (D-299)",
        ["PortalEndpoints.ProPublish.Staged"] = "at most MaximumStaged (256) service definitions from Pro and data files sent in parts (ADR-257), oldest forgotten first, and none whose scratch folder was swept (ADR-191)",
        ["InitialExtents.Found"] = "one per published layer per reference it is served in; a changed range replaces the layer's entry",
        ["GeometryServerEndpoints.Units.LinearUnits"] = "fixed: Esri's linear units, by code and name (ADR-145)",
        ["GeometryServerEndpoints.Units.AreaUnits"] = "fixed: Esri's area units, by name (ADR-145)",
        ["CoverageAdminEndpoints.Formats.Translated"] = "fixed: the file extensions GDAL writes as GeoTIFF on the way in (ADR-157)",
        ["ImageServerEndpoints.Catalog.CatalogTypes"] = "fixed: a mosaic catalog's fields and their types (ADR-152)",
        ["ImageServerEndpoints.Mensuration.LinearUnits"] = "fixed: Esri's linear units for measure (ADR-155)",
        ["ImageServerEndpoints.Mensuration.AreaUnits"] = "fixed: Esri's area units for measure (ADR-155)",
        ["OgcMapsEndpoints.WebColours"] = "fixed: the sixteen W3C basic colour names bgcolor takes (ADR-175)",
        ["OgcProcessesEndpoints.JobStore"] = "at most 1,000 jobs, each for an hour, finished and oldest evicted first (ADR-174)",
        ["BasicCredentials._held"] = "at most Capacity (1,000) credentials, each for fifteen minutes (ADR-178)",
        ["ArcGisAppendEndpoints.Uploads"] = "at most MaximumUploads waiting, each for an hour (ADR-105)",
        // ADR-135, 2026-10-02: a minute's request counts, emptied every minute and capped, because a path's name is the client's.
        ["ServiceUsageCounter._counts"] = "emptied every minute when written, and at most MaximumServicesAMinute names a minute",
        ["StreamLayers._held"] = "at most 64 layers' polygons, each at most 20,000 and read again after a minute; the one read longest ago goes first (ADR-381 §5.4)",
        ["StreamRunner._reads"] = "one per feed being read now, at most eight; a read takes itself out when it ends (ADR-381 §5.2)",
        ["StreamRunner._sockets"] = "one per stream that listens to a socket; closed and forgotten when its rules change or go (ADR-381 §5.2)",
        ["CollaborationChannel._seen"] = "at most MostNonces (100,000) request numbers, each for ten minutes; past that a request is refused (ADR-372 §5.4)",
        ["CollaborationSync._failed"] = "one per item a synchronisation could not send in the last hour — a count of items (ADR-372 §5.5)",
        ["CollaborationSync._running"] = "one per collaboration this deployment is a guest of, forgotten when it is gone (ADR-372 §5.5)",
        ["CollaborationSync._waiting"] = "one per collaboration this deployment is a guest of, forgotten when it is gone (ADR-372 §5.5)",
        ["ConnectionBudget._sources"] = "one semaphore per data source",
        ["ConnectionBudget._waiting"] = "one counter per data source",
        ["FileSystemTileCache._index"] = "byte budget with least-recently-used eviction",

        // ADR-326: one point-address index per locator item asked for on this node.
        ["Locators._entries"] = "one per locator item a request has reached and asked for within Graticula:Locators:IdleMinutes (a day by default), so the catalogue bounds it; an idle one, a deleted locator's included, is let go by the next request (D-525)",

        // ADR-299: what ArcGIS Pro uploaded for a publish, and the finished publishing job it polls.
        ["PortalEndpoints.ProReferencePublish.ProUploads"] = "at most MostHeld (256), each dropped after an hour or when its job runs; a further upload is refused",
        ["PortalEndpoints.ProReferencePublish.ProJobs"] = "at most MostHeld (256), each dropped after an hour; the oldest goes first when full",

        // ADR-010 §3, 2026-09-29: the per-layer counters a service's quota is summed from, and what each quota evicted.
        ["ExtensionCalls.Jobs"] = "at most fifty finished answers and export files of the operations of networks and parcel fabrics, each for an hour (ADR-370, ADR-371); the oldest goes when a fifty-first is kept",
        ["UtilityNetworkFace.Kinds"] = "a fixed table, the seven words ArcGIS has for a type of association; nothing is added to it",
        ["UtilityNetworks._known"] = "one per service asked whether it has a network, so the catalogue bounds it; read again after five seconds",
        ["UtilityNetworks._held"] = "at most MostHeld (8) graphs, the ones used last (ADR-370 §3)",
        ["UtilityNetworks._present"] = "at most MostHeld (8) readings of the layers, the ones used last",
        ["UtilityNetworks._gates"] = "one per service whose network was changed since the process started, so the catalogue bounds it",
        ["UtilityNetworks._shown"] = "one short text per version whose dirty areas were looked at, so the versions bound it; removed when the network is changed or removed",
        ["UtilityNetworks._drawing"] = "one per service whose dirty areas were written since the process started, so the catalogue bounds it",
        ["ParcelFabrics._known"] = "one per service asked whether it has a parcel fabric, so the catalogue bounds it; read again after five seconds (ADR-371)",
        ["ParcelFabrics._gates"] = "one per service whose fabric was changed since the process started, so the catalogue bounds it",
        ["ParcelFabrics.Load._loads"] = "the last load of each service whose fabric was filled since the process started, so the catalogue bounds it (ADR-371 §5.7)",
        ["ParcelFabrics.Topology._cells"] = "in an index that lives as long as one validation",
        ["ParcelFabricEndpoints.Setup.Domains"] = "the five value lists of the fabric's fields, written in the source",
        ["ParcelFabrics.Topology._drawing"] = "one per service whose dirty areas were written since the process started, so the catalogue bounds it",
        ["ParcelFabrics.Topology._held"] = "at most MostHeld (4) validated states, the ones used last (ADR-371 §5.5)",
        ["ParcelFabrics.Topology._present"] = "at most MostHeld (4) readings of the layers, the ones used last",
        ["ParcelFabrics.Topology._shown"] = "one short text per version whose dirty areas were looked at, so the versions bound it; removed when the fabric is changed or removed, and with the version",
        ["VersionManagementEndpoints.Jobs"] = "at most fifty finished answers of version operations asked for with async, each for an hour (ADR-369); the oldest goes when a fifty-first is kept",
        ["FileSystemTileCache._layerBytes"] = "one per layer with a tile in the cache, so the catalogue bounds it; removed when the layer is purged",
        ["FileSystemTileCache._purgedAt"] = "one per layer whose last purge could not move its directory aside, so the catalogue bounds it; removed when a later purge of that layer succeeds",
        ["FileSystemTileCache._quotaEvicted"] = "one per service whose quota has evicted a tile since the process started, so the catalogue bounds it",

        // ADR-010 §5.1a, 2026-09-29.
        ["CertificatePrincipals._answers"] = "one per organisation host and client certificate seen in the last minute, cleared whole past 10,000 (ADR-315 §5.5a); a certificate holder is a member the store already counts",
        ["StaleTileNotices._served"] = "one per service answered with a stale tile since the process started, so the catalogue bounds it",
        ["FeatureServerQueryWriter._fields"] = "one per column of the layer being queried; the writer is built per request and does not outlive it",
        // ADR-309, 2026-11-21: tables of constants, written once.
        ["AttachmentFilter.Fields"] = "fixed: the attachment properties an expression may name, written once",
        ["QueryBins.FixedUnits"] = "fixed: the clock and week units a date bin takes, written once",
        ["QueryBins.MonthUnits"] = "fixed: the calendar units a date bin takes, written once",
        ["InventoryScan.ServiceTypes"] = "fixed: the ArcGIS service types the inventory names, written once",
        ["OgcRecordsEndpoints._services"] = "one per service in the catalogue listing; built per records request and does not outlive it (ADR-177)",
        ["FeatureCollectionPbfWriter._fields"] = "one per column of the layer being queried; the pbf writer is built per request and does not outlive it",
        ["JobSignal._waiting"] = "one per job kind, and the kinds are an enum",
        ["LayerConnections._pools"] = "one pool per connection string; cleared on reload",
        ["LayerConnections._attachmentPools"] = "one pool per connection string; cleared on reload",
        ["GeoParquetSources._folders"] = "one DuckDB per folder or remote location a layer has read; closed when its source is removed, moved or quiesced, and a probe of any other folder opens and closes its own",
        ["GeoParquetFolder._tables"] = "one per file name read in one folder; replaced when the file changes",
        ["GeoParquetFolder._attachedDetails"] = "one per table in one attached database; removed when the table leaves the database, replaced when its version changes (ADR-067 §5.3)",
        ["GeoParquetFolder._edits"] = "one per table this server has edited in one attached database, a count — at most the database's tables, which the listing caps at a thousand (ADR-211)",
        ["GeoParquetFolder._attachedExtents"] ="one per table in one attached database, replaced when the table's version changes (ADR-067 §5.3)",
        ["GeoParquetFolder._remoteTables"] = "one per table name at one remote location, and only names the location's own listing holds (ADR-067 §5.2); replaced after the metadata lifetime",
        ["LogEndpoints._seen"] = "explicit capacity; cleared when full",
        ["GeneratedSprites.Composed"] = "explicit capacity of 32 composed sprite pictures; cleared when full (ADR-099)",
        ["ServiceContexts._entries"] = "one per table, and expires",
        ["ConnectionBudget._shared"] = "one per data source key the budget is asked for",
        ["FileSystemTileCache._tenantBytes"] = "one per organisation (tens, A-086)",
        ["ConnectionBudget._shares"] = "one per organisation per shared data source; emptied when the number of organisations changes",
        ["PinnedServices._warmed"] = "one per pinned service, under Graticula:PinnedServiceLimit; an unpinned one is removed each round",
        ["PinnedServices._read"] = "one per layer of a pinned service; removed with its service each round",
        ["SiteAnnouncements._handlers"] = "fixed: one per kind of change a node announces, registered once at start (ADR-012)",
        ["SiteAnnouncements._inline"] = "fixed: one per kind announced in arrival order, registered once at start — today only stream (ADR-324 §5.6)",
        ["StreamHub._streams"] = "the stream services this process has had a subscriber for: added only after the stream is found readable, each holding its open sockets; a deleted stream's empty entry stays until restart (ADR-324 §5.5)",
        ["StreamHub._rates"] = "the stream services this site has been POSTed to: one token bucket each, added after the stream is found readable here, or when another node of the site announces it admitted a POST to one (D-517, ADR-324 §5.4); a stream id the announcement carries is at most 64 characters",
        ["ServiceThumbnails._held"] =
            "explicit capacity of 256 pictures with oldest-drawn eviction; an evicted "
            + "picture is read back from disk (D-58, ADR-071)",
        ["ServiceThumbnails._drawing"] = "one per picture being drawn right now; removed when its draw ends (ADR-071)",
        ["ServiceContexts._known"] = "one per table; removed by Forget on unpublish and refresh",
        ["OidcClient._known"] = "one per issuer an operator configured (ADR-088); a removed provider's entry is an hour's worth of a discovery document, replaced when read again",
        ["ServiceContexts._times"] = "one per layer; removed by Forget on unpublish and refresh (D-160)",
        ["SourceBreaker._tripped"] = "one per data source; removed on recovery",
        ["StoreHosts.Built"] = "one per multi-host connection string a pool was built from: the platform store's pools, its datastore row's and its two listening sessions' (D-495), a handful (ADR-319 §5.2)",
        ["StoreEpoch._newest"] = "one per PostgreSQL system the platform store has been, a system identifier each: one, and one more for each time the cluster is rebuilt from nothing (ADR-319 §5.3)",
        ["StoreEpoch._primaries"] = "one per PostgreSQL system the platform store has been, as _newest: the start of the primary written to on each, replaced in place (ADR-319 §5.3, D-564)",
        ["StoreEpoch.Suspects"] = "one per database host this node has voted down, each for thirty seconds: the hosts the platform store names, two (ADR-319 §5.4)",
        ["StoreFailover._views"] = "one per host the platform store names, two (ADR-319 §5.4)",

        // ADR-059's register, and it is the breaker's shape: an operator can only quiesce a
        // source that exists, and every entry is removed as it is read once its window has ended.
        ["SourceQuiesce._quiesced"] =
            "one per data source; removed when its window ends or an operator resumes it",
        ["TileSingleFlight._building"] = "one per tile being built right now",
        ["TileSeeder._running"] = "one per seed this worker is running, which is one at a time; removed when the seed ends (ADR-093)",
        ["TileExporter._running"] = "one per export this worker is running, which is one at a time; removed when the export ends (ADR-098)",
        ["TileExportStaging._tiles"] = "one per non-empty tile of the export being written, capped by maxExportTilesCount; gone with the export (ADR-098)",
        ["CatalogFallback._last"] = "explicit capacity; cleared when full",
        ["CatalogFallback._listings"] = "one per organisation (tens, A-086), each replacing its own",
        ["DatumShiftNotices._seen"] =
            "explicit ceiling of 256 layer-and-reference pairs; stops recording rather "
            + "than evicting, because eviction would let the same notice be logged twice "
            + "(Q-141)",
        ["DenseTileNotices._noted"] =
            "one per layer drawn into a tile denser than its range is measured for, so the catalogue bounds it; an "
            + "explicit ceiling of 4,096 stops recording rather than evicting, and Forget removes a layer whose range "
            + "was set or kept (D-267)",
        ["UnindexedLayerNotices._seen"] =
            "one per layer tiled from a table with no spatial index, so the catalogue bounds it; an explicit "
            + "ceiling of 1,024 stops recording rather than evicting, for the same reason as DatumShiftNotices "
            + "(ADR-095 §5.2)",

        ["GeoParquetSources._failed"] =
            "at most one entry per remote or attached locator that has failed to open, a short string "
            + "each; replaced or removed when it is asked again after its cooling period (V-74)",
        // Fixed at class load. Not caches.
        ["FilterReader.Comparisons"] = "fixed: the comparison operators WFS defines",
        ["FilterReader.SpatialRelations"] = "fixed: the spatial relations WFS defines",
        ["LegendGraphic.Nothing"] = "fixed: the empty attribute set, shared and never written",
        ["MailText.Languages"] = "fixed: one per language Studio has (ADR-400)",
        ["CommonPasswords.Unleet"] = "fixed: the substitution table",
        ["FeatureServerQueryParameters.IgnoredParameters"] = "fixed: the parameters ArcGIS sends and we ignore",
        // ADR-183: one apply's lookups, built and dropped by a command that runs once, never by a request.
        ["CatalogManifest._contentFolders"] = "one apply: the content folders it creates, at most one per service",
        ["CatalogManifest._domains"] = "one apply: the catalogue's shared domains",
        ["CatalogManifest._layers"] = "one apply: the catalogue's layers",
        ["CatalogManifest._services"] = "one apply: the catalogue's services",
        ["CatalogManifest._sources"] = "one apply: the manifest's data sources",
        ["RasterOutputReservations._held"] = "ADR-325 §5.12: at most 20 unwritten promises a member, and every promise, written or not, swept an hour after it was made or written — so the GenerateRaster runs and createService calls of the last hour",
        ["FeatureServerQueryParameters.AcceptedWhenFalse"] = "fixed: three parameter names, built once",
        ["CustomRasterRegistry._answers"] = "what a registered raster function said about its arguments, emptied past 2,000 (ADR-395)",
        ["CustomRasterRegistry._listed"] = "the registered raster functions of an organisation, one entry each organisation (ADR-395)",
        ["NotebookLinks._links"] = "the machines for notebooks that are connected now, each of which an administrator added (ADR-397)",
        ["NotebookLink._open"] = "the notebooks open on one machine, at most 64, each taken out when it ends (ADR-397)",
        ["NotebookWorker._sessions"] = "the processes this machine holds for its server, the ended ones taken out at the next start (ADR-397)",
        ["CypherSql._scope"] = "the names of one question of a knowledge graph, thrown away when it is written (ADR-388)",
        ["CypherSql._written"] = "the names a question of a knowledge graph has already written, thrown away with it (ADR-388)",
        ["FeatureServerQueryParameters.AcceptedAtDefault"] = "fixed: the parameters accepted at their default, built once",
        ["GeometryServerEndpoints.Blocked"] = "fixed: the operations this surface refuses",
        ["GeometryServerEndpoints.Notations"] = "fixed: the coordinate notations",
        ["GeometryServerEndpoints.Transformations.GridAvailable"] = "the grid transformations in the generated register (ADR-160), one entry each at most",
    };

    private static string Root
    {
        get
        {
            DirectoryInfo? at = new(AppContext.BaseDirectory);

            while (at is not null && !Directory.Exists(Path.Combine(at.FullName, "src")))
            {
                at = at.Parent;
            }

            Assert.True(at is not null, "Could not find the repository root from the test assembly.");

            return at!.FullName;
        }
    }

    /// <summary>A field declaration of a dictionary type that lives beyond one request.</summary>
    /// <remarks>
    /// <b>Fields, not locals, and not return types either.</b> A dictionary built inside
    /// a method dies with the call and is nobody's problem, so the pattern requires an
    /// access modifier, which a local cannot have. Braces are excluded from the middle for
    /// the second case: <c>private static Dictionary&lt;…&gt; Parse(string s)</c> followed
    /// by a local of the same type read as one declaration until the body's opening brace
    /// was ruled out, and the check reported a local as an unbounded cache.
    /// </remarks>
    private static readonly Regex Declaration = new(
        @"(?:private|internal|public|protected)\s+(?:static\s+)?(?:readonly\s+)?"
        + @"(?:static\s+)?(?:Concurrent)?Dictionary<[^;{}]*?>\s*\r?\n?\s*(\w+)\s*(?:=|;)",
        RegexOptions.Compiled | RegexOptions.Multiline);

    [Fact]
    public void Every_dictionary_that_outlives_a_request_says_what_bounds_it()
    {
        List<string> unlisted = [];
        HashSet<string> found = [];

        foreach (string assembly in Assemblies)
        {
            string directory = Path.Combine(
                Root, assembly.Replace('/', Path.DirectorySeparatorChar));

            Assert.True(Directory.Exists(directory), $"{assembly} is not on disk.");

            foreach (string file in Directory.EnumerateFiles(directory, "*.cs", SearchOption.AllDirectories))
            {
                if (file.Contains($"{Path.DirectorySeparatorChar}obj{Path.DirectorySeparatorChar}",
                        StringComparison.Ordinal)
                    || file.Contains($"{Path.DirectorySeparatorChar}bin{Path.DirectorySeparatorChar}",
                        StringComparison.Ordinal))
                {
                    continue;
                }

                string type = Path.GetFileNameWithoutExtension(file);

                foreach (Match match in Declaration.Matches(File.ReadAllText(file)))
                {
                    string name = $"{type}.{match.Groups[1].Value}";

                    found.Add(name);

                    if (!Bounds.ContainsKey(name))
                    {
                        unlisted.Add(name);
                    }
                }
            }
        }

        Assert.True(
            unlisted.Count == 0,
            "These dictionaries outlive a request and nothing says what bounds them:\n  "
            + string.Join("\n  ", unlisted.Distinct().Order(StringComparer.Ordinal))
            + "\n\nAdd each to `Bounds` with the thing that stops it growing — a count of "
            + "layers, of data sources, of anything but requests — or `fixed:` if it is a "
            + "lookup table built once. Q-64's whole answer is that the list is complete: one "
            + "unbounded structure nobody can enumerate makes *the heap grew and every count "
            + "is flat* stop meaning anything, and D-160 is what that looks like when it "
            + "happens.");

        // <b>And the reverse, so the list does not accumulate ghosts.</b> A name here that
        // no longer exists is a bound nobody is keeping, which reads as coverage.
        List<string> gone = [.. Bounds.Keys.Where(k => !found.Contains(k))];

        Assert.True(
            gone.Count == 0,
            "These are listed as bounded and no longer exist:\n  "
            + string.Join("\n  ", gone.Order(StringComparer.Ordinal)));
    }
}
