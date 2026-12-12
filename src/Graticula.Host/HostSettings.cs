using System;
using System.Collections.Generic;
using Graticula.Formats;
using Graticula.Api.Wms;
using Graticula.Platform.Postgres;
using System.IO;
using System.Linq;
using System.Net;
using Microsoft.Extensions.Configuration;

namespace Graticula.Host;

/// <summary>
/// What the server needs in order to start.
/// </summary>
/// <remarks>
/// <para>
/// ADR-017 §5c: <b>configuration holds what is needed to start; everything else
/// is state and goes through the admin API.</b> Certificates, migrations and
/// pinning are all operations rather than file edits. If this class grows a
/// setting that changes behaviour at runtime, that setting is in the wrong
/// place.
/// </para>
/// <para>
/// Validated once, here, at startup. A server that starts and then fails on the
/// first request because a setting was wrong is harder to diagnose than one that
/// refuses with a reason.
/// </para>
/// </remarks>
internal sealed record HostSettings(
    string PlatformStore,
    string SecretKeyBase64,
    int SecretKeyVersion,
    IPAddress ListenAddress,
    int Port,
    string HostName,
    bool RequireHttps,
    string? CertificatePath,
    string? CertificatePassword,
    TimeSpan SessionLifetime,
    string StatePath,
    string ImportScratchPath,
    long ImportScratchBudgetBytes,
    string TileCachePath,
    long TileCacheBudgetBytes,
    long TileCacheLayerBudgetBytes,
    TimeSpan TileCacheLifetime,
    int OverlayWorkers,
    TimeSpan OverlayDeadline,
    long OverlayPreflightPairs,
    TimeSpan OverlayWait,
    TimeSpan OverlayIdle,
    TimeSpan CatalogFallbackWindow,
    long MaximumResponseBytes,
    TimeSpan RequestDeadline,
    int ConnectionBudget,
    int PerSourceConcurrency,

    // <b>How many callers queue per permit before arrivals are refused.</b> ADR-046: the wait
    // could not shed load from a workload faster than the wait itself, so the queue is what is
    // bounded. Settable because condition 2 asks for the number to be chosen against a
    // measurement rather than asserted, and because an operator who prefers a deep queue to a
    // 503 is making a legitimate choice about their own deployment.
    int QueueWaitersPerPermit,
    int MaximumRecordCount,
    int DefaultRecordCount,
    int MaximumImageWidth,
    int MaximumImageHeight,

    // <b>Who to ask about this server, and empty is the honest default.</b> WMS 1.3.0
    // recommends ContactInformation in the capabilities document and the CITE suite checks
    // for it. The cheap way to pass that check is to write something plausible, and that
    // is worse than failing it: a client that reads an address and finds nobody there has
    // been misled, while one that finds no address knows to look elsewhere. So this is a
    // deployment's to fill in and nobody's to invent.
    WmsContact WmsContact,

    // <b>On by default, and the switch exists for two reasons that are both real.</b> An
    // operator running a busy read-only deployment may not want a write per request at all,
    // and ADR-045 condition 1 asks for the log's cost on the request path to be *measured*,
    // which needs a way to turn it off and compare. A condition that can only be argued is
    // not a condition.
    //
    // <b>It does not turn off the audit trail or the text log.</b> Those are not this, and an
    // administrative action that cannot be recorded has not been authorised to happen.
    bool RequestLog,
    int JpegQuality,

    // <b>Where the map SDK is fetched from, and the security policy follows it —
    // [ADR-034](../../docs/adr/ADR-034-server-and-studio.md) §5e, condition 3.</b> The console
    // draws maps with Esri's Maps SDK, which is a third-party origin in this server's
    // Content-Security-Policy. Until this setting existed the address was a literal in three
    // places — the policy, `console.js` and `map.html` — so an operator pointing the SDK at
    // their own host would have been refused by a policy still naming Esri's, and the page
    // would render with a dead map and no error the server can see. That is
    // [D-44](../../docs/architecture-debt.md) exactly, and §5e's word for it is *trap*.
    //
    // <b>The pages read it from the server rather than carrying a copy.</b> `surface.js` is
    // generated from this value under both mounts, so there is one place the address lives and
    // the policy is derived from the same one. A page with a literal fallback would be a fourth
    // copy that the policy does not know about.
    string MapSdkUrl,

    // <b>Which peers may speak for somebody else, [D-12](../../docs/architecture-debt.md).</b>
    // Empty by default, and with it empty this server behaves exactly as it did: the socket
    // address is the caller, for every request. A deployment behind a reverse proxy names the
    // proxy here — an address or a CIDR range, comma separated — and only then does
    // `X-Forwarded-For` mean anything. The default is the safe one because the unsafe version of
    // this setting is worse than not having it: a forwarded header trusted from anybody lets every
    // caller pick their own rate-limit bucket, which is a limit of zero.
    IReadOnlyList<System.Net.IPNetwork> TrustedProxies,
    // <b>On by default, because turning it off refuses clients that have always worked.</b>
    // [D-120](../../docs/architecture-debt.md): Esri clients send a session token as `?token=`
    // on ordinary requests — it is how every one of them works — so a URL carrying a live
    // credential reaches this server's request log, and any proxy's, and any browser history
    // between here and the caller. <c>QueryRedaction</c> keeps it out of <em>our</em> log; it
    // cannot reach theirs.
    //
    // <b>So the switch is for a deployment that knows its clients do not need it</b>, which is
    // the condition D-120 states for closing. With it false the query parameter is not read at
    // all: a caller sending only <c>?token=</c> is anonymous and meets the ordinary refusal,
    // rather than a special one, because a message saying <em>your token channel is
    // disabled</em> would confirm the token was valid to somebody who guessed it.
    //
    // <b>Not a default this side can flip.</b> Off by default would refuse every unmodified
    // ArcGIS client on upgrade, which is Q-17's whole promise.
    bool AcceptTokenInQueryString,

    // <b>The passwords this deployment refuses, [D-23](../../docs/architecture-debt.md).</b> A
    // few hundred bases are built in; this names a file of more — the top ten thousand, the top
    // million, a breach corpus if somebody keeps one. Empty is the ordinary case and is not a
    // failure: the built-in list is the floor, and the mechanism is the durable part.
    IReadOnlySet<string> CommonPasswords,
    string? CommonPasswordFile = null,
    IReadOnlyList<string>? LegacyKeys = null,

    // <b>How much geometry one layer of a composition preview may read, and it is a bound on
    // the layer rather than on the picture.</b> [Q-148](../../docs/open-questions.md): the
    // preview's ceiling counts rows, and rows are not what a drawing costs — holding the row
    // count fixed and going from 5 vertices a feature to 500 multiplies the time by ten. The
    // worst layer in the measured corpus, 16,000 rows of 501 vertices, drew in 1,287 ms with the
    // 4,000-row ceiling doing nothing about it.
    //
    // <b>2 MB, and the number is where the dense case stops being slow rather than where it
    // stops being visible.</b> At this budget that layer draws in 82 ms, every dense layer in
    // the corpus lands in 67–82 ms whatever its row count, and no simple layer moves at all
    // because the row ceiling still binds first — a 16,000-row 5-vertex layer draws in 24.1 ms
    // either way. Raising it buys back features on dense layers linearly and costs time
    // linearly, which is the trade to state rather than to bury.
    //
    // <b>What it does not do.</b> It bounds a layer. Fifty layers each held to 2 MB is still
    // about 3.7 s of database time by arithmetic from the same measurements — against roughly
    // 64 s ungated, which is the size of what it does buy.
    //
    // <b>Zero disables it</b>, which is the behaviour of every build before this one, so a
    // deployment that would rather wait than see part of a layer can say so.
    //
    // <b>On the end and optional, because every caller predates it</b> — the convention this
    // file's neighbours already follow when a parameter is added.
    long PreviewGeometryBudgetBytes = CompositionPreview.DefaultGeometryBudgetBytes,

    // <b>The directory GeoParquet folders may be registered under — ADR-066 §3 — and unset by
    // default, which switches the feature off.</b> DuckDB reads a registered folder in this
    // process, so which directories an administrator may point it at is the deployment's decision
    // rather than the API's: a folder outside this root is refused at registration and refused
    // again at every query, so moving the root takes a folder out of service rather than leaving
    // it served from a place the deployment no longer names.
    string? GeoParquetRoot = null,

    // <b>DuckDB's memory ceiling per registered folder.</b> DuckDB's own default is 80% of the
    // machine, which is a notebook's number and not a server's.
    string GeoParquetMemoryLimit = "1GB",

    // <b>DuckDB's threads per folder, two unless the deployment says otherwise.</b> DuckDB's own
    // default is one per core for each folder, and a security review counted what that does across a
    // few registered folders on a server that is answering everything else too.
    int? GeoParquetThreads = 2,

    // <b>Where DuckDB extensions are loaded from by path — ADR-067 §5.1 — and unset by default,
    // which switches remote GeoParquet off.</b> The image sets it to the directory it carries
    // httpfs in. Nothing is ever installed or autoloaded from the network by this setting.
    string? DuckDbExtensions = null,

    // <b>Whether a remote location may resolve to a private, loopback or link-local address —
    // ADR-067 §5.2.</b> Off, because the server reads the location from inside the deployment's
    // network and an administrator pointing it inward reaches what the deployment did not publish.
    // A MinIO beside the server on a private network is the case for turning it on.
    bool RemoteDataAllowPrivate = false,

    // <b>Whether MotherDuck may be registered — ADR-067 §5.4 — and off by default.</b> On, the server downloads
    // MotherDuck's DuckDB extension into its state directory the first time a MotherDuck source is opened: the
    // image does not carry it, because MotherDuck's terms do not say anybody else may redistribute it.
    bool MotherDuck = false,

    // <b>Which web pages on other origins may read service responses — ADR-072.</b> `*` by default,
    // which is ArcGIS Server's own default; with credentials since Q-169, and the session cookie never counts across
    // origins (ADR-072 §5a). `none` turns it off, and a list
    // names origins. Parsed at startup so a mistyped origin refuses to start.
    CrossOriginReads? CorsOrigins = null,

    // <b>The most tiles one seed may cover — ADR-093 §5.2 — and it is refused before it starts rather
    // than cut short.</b> A quarter of a million is a metropolitan area from level 0 to about 16, and
    // at the 17.7 ms a cold tile measured (ADR-010 §11a) about an hour and a quarter of one build at a
    // time; an operator who means more narrows the area or the levels, or raises this knowingly.
    long TileSeedMaximumTiles = TileSeeder.DefaultMaximumTiles,

    // <b>How many tiles one seed builds at once — ADR-093 §5.5.</b> Two, so a seed cannot take a
    // source's permits from the maps being served off it: `PerSourceConcurrency` is 24 by default
    // and a seed holds at most this many of them. Raising it makes a seed faster by the same
    // arithmetic and takes the permits from the same place.
    int TileSeedConcurrency = TileSeeder.DefaultConcurrency,

    // <b>Where exported tile packages are written — ADR-098 §5.6 — and under StatePath by default, by owner
    // direction.</b> Unlike the tile cache, a package is something a person was handed an address for and may not
    // have fetched yet, so it has to survive a restart; the cost is that a backup of StatePath carries whatever
    // packages are live, which is why the budget below bounds them and a deployment may move this elsewhere.
    string? TileExportPath = null,

    // <b>The most bytes every live package may hold together — ADR-098 §5.6.</b> Ten gigabytes: a few city-sized
    // offline areas at once. An export that would not fit is refused before it starts, as a seed that would not
    // keep its tiles is.
    long TileExportBudgetBytes = TileExporter.DefaultBudgetBytes,

    // <b>How long a written package is kept before it is deleted — ADR-098 §5.6.</b> A day: long enough for a
    // device to come back into signal and fetch it, short enough that the disk is not a download archive.
    int TileExportRetentionHours = TileExporter.DefaultRetentionHours,

    // <b>The most tiles one export may hold unless a service says fewer — ADR-098 §5.3.</b> 100,000 is the default
    // ArcGIS documents for <c>maxExportTilesCount</c>; a service's own maximum can only lower it.
    long TileExportMaximumTiles = TileExporter.DefaultMaximumTiles,

    // <b>How long past its lifetime a tile may still be served while its source cannot build it — ADR-010
    // §5.1a, owner decision 2026-09-29.</b> A day: a map keeps its tiles through a night's outage, and a picture
    // older than that is refused rather than passed off as the map. A layer may set its own; zero turns it off.
    int TileStaleIfErrorHours = FileSystemTileCache.DefaultStaleIfErrorHours,

    // <b>The most rows one feature export writes across the layers it holds — ADR-106 §5.4.</b> Two million: more
    // than the synchronous route's million and still a file a person can open. An export over it is refused at the
    // request, and failed with the same sentence if the layers grew while it ran, rather than cut.
    long FeatureExportMaximumRows = FeatureExporter.DefaultMaximumRows,

    // <b>How long the reader may take to write one layer of a feature export — ADR-106 §5.2.</b> An hour, INFERRED:
    // the reader is killed at the deadline and the job fails naming it, which is better than a worker that waits
    // for ever on a driver that hung.
    int FeatureExportTimeoutMinutes = FeatureExporter.DefaultTimeoutMinutes,

    // <b>Attachments up to this size are read into memory and their connection given back before the client is
    // written to — owner decision 2026-10-13, ADR-013 condition 2.</b> Eight megabytes: a phone's photo is one to
    // five, and benchmarks/attachment-pool measured a one-megabyte attachment holding its connection for six of the
    // ten seconds a slow phone took to read it. Zero turns buffering off.
    long AttachmentBufferBytes = AttachmentBuffer.DefaultFileBytes,

    // <b>And at most this much held at once across every download, after which they stream as before.</b> 128 MB:
    // the bound buffering would otherwise lose, since a buffered download no longer waits for one of the pool's
    // eight connections. Over it, a download is not refused; it is streamed.
    long AttachmentBufferTotalBytes = AttachmentBuffer.DefaultTotalBytes,

    // <b>The largest image a file may declare when it is registered or uploaded — owner decision 2026-10-13,
    // ADR-009 condition 1.</b> A side of 1,048,576 pixels and 2^36 (about 68.7 billion) in all: the largest real
    // orthophotos (100,000 a side, ten billion pixels) fit with room, and a file declaring a million by a million in
    // a few kilobytes is refused at the door rather than catalogued and refused per request. A mosaic is not held to
    // it, since a mosaic is a virtual join of files that each were.
    int RasterMaximumSide = CoverageBounds.DefaultMaximumSide,
    long RasterMaximumPixels = CoverageBounds.DefaultMaximumPixels,

    // <b>The references WFS and WMS advertise beside each layer's own — Q-171, ADR-060 condition 4.</b> EPSG codes,
    // comma separated: a Turkish deployment names the TUREF zones. Advertised after WGS 84 and Web Mercator, which every
    // deployment advertises since the owner's answer to Q-171 (2026-10-15), reversing ADR-057 §5c's *"listelensin
    // istemiyorum"* for those two. A code outside the list is still answered: this is what a client is told, not what
    // it may ask.
    IReadOnlyList<int>? AdvertisedReferences = null,

    // <b>What an upload may be — Q-175, owner decision 2026-10-16: "Shapefile sınırları kalsın, değiştirilebilir
    // olsun."</b> The defaults are the limits as they were: 64 MB on the wire, 256 MB uncompressed in a shapefile,
    // a million features and fifty million vertices built from any one file. A national layer (Geofabrik's Turkey
    // buildings are 1.8 GB) is over them on purpose, and the refusal names the two ways such a layer is served
    // without an upload. A deployment that raises them accepts the cost the defaults were set against: the file is
    // read into memory, so the machine needs the memory to hold it.
    long UploadMaximumBytes = HostedDataEndpoints.DefaultMaximumBytes,
    long ShapefileMaximumBytes = ArchiveLimits.DefaultShapefileBytes,
    int ImportMaximumFeatures = 1_000_000,
    long ImportMaximumVertices = 50_000_000,

    // <b>The largest document a member may file — ADR-188 §5.6.</b> 64 MB, the data upload's number, and a setting
    // for the same reason: a document is read whole into memory on its way in and on its way out.
    long DocumentMaximumBytes = Graticula.Platform.Catalog.Documents.DefaultMaximumBytes,

    // <b>The most services kept warm at once — ADR-218.</b> Fifty: a pin costs a description every twenty seconds and
    // keeps a connection of its data source's pool open, which is cheap for one and is not for everything, and
    // ADR-007 §4.12's rule is that if everything is pinned nothing is.
    int PinnedServiceLimit = 50,

    // <b>Whether a webhook may post to a private, loopback or link-local address — ADR-266 §4.</b> Off, because a
    // webhook is a URL this server fetches from inside the deployment's network on an administrator's word, and pointed
    // inward it reaches what the deployment did not publish. An integration server beside this one is the case for
    // turning it on; with it on, plain HTTP is allowed to such an address and only to one.
    bool WebhooksAllowPrivate = false,

    // <b>Whether the assistant's OpenAI-compatible endpoint may be a private, loopback or link-local address — ADR-348.</b>
    // Off, for the reason a webhook's is: an organisation's administrator names the address and this server connects to it
    // from inside the network. A model served beside the server — Ollama, vLLM — is the case for turning it on; with it on,
    // plain HTTP is allowed to such an address and only to one.
    bool AssistantAllowPrivate = false)
{
    /// <summary>What may be built from one uploaded file: the defaults with this deployment's counts.</summary>
    public ImportLimits Import => ImportLimits.Default with
    {
        Features = ImportMaximumFeatures,
        Vertices = ImportMaximumVertices,
    };

    /// <summary>What a shapefile's archive may hold, with this deployment's size.</summary>
    public ArchiveLimits Shapefile => ArchiveLimits.ForShapefileOf(ShapefileMaximumBytes);

    /// <summary>
    /// What the OGC faces advertise beside each layer's own reference: WGS 84, Web Mercator, then the deployment's list —
    /// owner decision 2026-10-15, Q-171: *"Bu ikisi hep olsun. Map'in kendi projeksiyonu da yanlarında olsun."*
    /// </summary>
    public IReadOnlyList<int> Advertised => [.. AlwaysAdvertised.Concat(AdvertisedReferences ?? []).Distinct()];

    /// <summary>WGS 84 and Web Mercator, advertised by every deployment (Q-171).</summary>
    private static readonly int[] AlwaysAdvertised = [4326, 3857];

    /// <summary>How long past its lifetime a tile may be served while its source cannot build it.</summary>
    public TimeSpan TileStaleIfError => TimeSpan.FromHours(TileStaleIfErrorHours);

    /// <summary>
    /// Where packages are written: the setting, or <c>exports</c> under the server directories — the state directory on a
    /// node of its own, the shared path on a site (ADR-012 phase 1, D-282).
    /// </summary>
    public string TileExportDirectory => TileExportPath ?? Path.Combine(ServerDirectoryRoot, "exports");

    /// <summary>How long a written package is kept.</summary>
    public TimeSpan TileExportRetention => TimeSpan.FromHours(TileExportRetentionHours);

    /// <summary>
    /// Where feature exports are written: the <c>data</c> folder of <see cref="TileExportDirectory"/> — ADR-106 §5.4.
    /// </summary>
    /// <remarks>
    /// <b>A subfolder, so neither export's stray sweep can mistake the other's files for its own.</b> The tile
    /// exporter deletes what it does not know in the folder it owns; a feature export's files, one level down, are
    /// not in that listing.
    /// </remarks>
    public string FeatureExportDirectory => Path.Combine(TileExportDirectory, "data");

    /// <summary>How long the reader may take to write one layer of a feature export.</summary>
    public TimeSpan FeatureExportTimeout => TimeSpan.FromMinutes(FeatureExportTimeoutMinutes);

    /// <summary>
    /// Where the map SDK comes from unless a deployment says otherwise.
    /// </summary>
    /// <remarks>
    /// <b>Pinned, and the version is part of the value.</b> ADR-020 §4 chose Esri's CDN; a floating
    /// `latest` would change the console's behaviour without a commit. An air-gapped deployment (Q-15)
    /// points this at its own copy, which is the case the setting exists for.
    /// <b>4.34 since 2026-11-07</b> (ADR-273, by owner decision ADR-272 §5.2), raised from 4.29 with the
    /// 85 console tests that load the SDK run against it. <b>5.2 since 2026-11-07</b> (ADR-281, by owner
    /// decision): 5.x has no <c>init.js</c>, and the pages load its <c>core.js</c> as a module, which still
    /// answers <c>require</c>. An address ending in a 4.x version is loaded the classic way, so a
    /// deployment that pins 4.34 keeps working.
    /// </remarks>
    public const string DefaultMapSdkUrl = "https://js.arcgis.com/5.2/";

    /// <summary>
    /// The origin of <see cref="MapSdkUrl"/>, which is what a policy names.
    /// </summary>
    /// <remarks>
    /// A Content-Security-Policy source is an origin — scheme, host and port — not a path. The
    /// value validated at startup is an absolute URL, so this cannot throw here.
    /// </remarks>
    public string MapSdkOrigin => new Uri(MapSdkUrl).GetLeftPart(UriPartial.Authority);

    /// <summary>Reads and validates settings.</summary>
    /// <exception cref="InvalidOperationException">A setting is missing or unusable.</exception>
    public static HostSettings Read(IConfiguration configuration)
    {
        ArgumentNullException.ThrowIfNull(configuration);

        Reader keys = new(configuration);

        string platformStore = keys.Require("PlatformStore",
            "the connection string for the platform store");

        string key = keys.Require("SecretKey",
            "the base64 AES-256 key that seals data source credentials (ADR-002 §4.7)");

        try
        {
            int length = Convert.FromBase64String(key).Length;
            if (length != 32)
            {
                throw new InvalidOperationException(
                    $"Graticula:SecretKey decodes to {length} bytes; AES-256 needs 32.");
            }
        }
        catch (FormatException e)
        {
            throw new InvalidOperationException("Graticula:SecretKey is not valid base64.", e);
        }

        string listen = keys.Text("Listen") ?? "0.0.0.0";
        if (!IPAddress.TryParse(listen, out IPAddress? address))
        {
            throw new InvalidOperationException(
                $"Graticula:Listen '{listen}' is not an IP address.");
        }

        // HTTPS unless explicitly disabled — ADR-014 §2a. The default is the
        // secure one, and turning it off is a deliberate act that warns at every
        // startup rather than once.
        bool requireHttps = keys.Value("RequireHttps", true);
        bool requestLog = keys.Value("RequestLog", true);

        // <b>A budget with a default, because N6's finding was that there was
        // none at all.</b> 2 GB holds a useful seeded pyramid for a handful of
        // layers and will not surprise anybody running this on a laptop; a
        // deployment that wants more sets it, and the number is visible in one
        // place rather than implied by whatever the disk happened to have.
        long budget = keys.Value("TileCacheBudgetMB", 2048L);

        // <b>Per-layer quota, so one layer cannot take the whole cache.</b>
        // A quarter of the total: enough that a single busy layer is not
        // artificially starved, small enough that four of them cannot crowd
        // everything else out between them.
        long layerBudget = keys.Value("TileCacheLayerBudgetMB", Math.Max(1, budget / 4));

        // <b>Parsed at startup so a mistyped proxy address is a refusal to start</b>, not a
        // deployment that quietly behaves as though nothing were configured — which looks exactly
        // like the state this replaces, and is discovered when somebody's sign-in is rate-limited
        // by a stranger.
        IReadOnlyList<System.Net.IPNetwork> proxies =
            CallerAddress.Trusted(keys.Text("TrustedProxies"));

        // <b>Read at startup rather than per request</b>: a list somebody points at a breach
        // corpus is read once and held, and a file that is not there refuses to start rather than
        // leaving a deployment believing it has a defence it does not have.
        string? passwordFile = keys.Text("CommonPasswordFile");
        IReadOnlySet<string> common = Graticula.Host.CommonPasswords.Load(passwordFile);

        // <b>Validated here so a bad value is a sentence rather than a broken map.</b> The
        // Content-Security-Policy is built from this, and a policy naming something that is not
        // an origin is a policy the browser discards — which fails open in the direction that
        // matters. Refusing at startup is [D-171](../../docs/architecture-debt.md)'s rule: a
        // misconfigured server says which key and stops, rather than starting and misbehaving.
        string mapSdk = keys.Text("MapSdkUrl") ?? DefaultMapSdkUrl;

        if (!Uri.TryCreate(mapSdk, UriKind.Absolute, out Uri? sdkUri)
            || (sdkUri.Scheme != Uri.UriSchemeHttps && sdkUri.Scheme != Uri.UriSchemeHttp))
        {
            throw new InvalidOperationException(
                $"Graticula:MapSdkUrl is '{mapSdk}', which is not an absolute http or https URL. "
                + "It is where the console fetches the ArcGIS Maps SDK from, and its origin goes "
                + $"into this server's Content-Security-Policy. The default is {DefaultMapSdkUrl}.");
        }

        if (!mapSdk.EndsWith('/'))
        {
            throw new InvalidOperationException(
                $"Graticula:MapSdkUrl is '{mapSdk}' and must end with '/'. The console appends "
                + "paths to it — `esri/themes/light/main.css` — so a value without the slash "
                + "resolves one directory too high and the map loads nothing.");
        }

        // ADR-012 phase 1: one path every node of a site mounts. Unset, every directory below stays where it was.
        string? serverDirectories = keys.Text("ServerDirectories");

        return new HostSettings(
            platformStore,
            key,
            keys.Value("SecretKeyVersion", 1),
            address,
            keys.Value("Port", requireHttps ? 8443 : 8080),
            keys.Text("HostName") ?? Dns.GetHostName(),
            requireHttps,
            keys.Text("CertificatePath"),
            keys.Text("CertificatePassword"),

            // Twelve hours: long enough that a working day does not need a
            // second sign-in, short enough that a token copied out of a browser
            // is not useful next week. ADR-015 3 makes this cheap to change --
            // sessions are server-side, so shortening it takes effect at once
            // rather than waiting for issued tokens to expire.
            TimeSpan.FromHours(keys.Value("SessionHours", 12)),

            // ADR-016 §3's secret volume. Defaults to a directory beside the
            // process for a local run, and is mounted in a container. Anything
            // that must survive a container replacement and is not in the
            // platform database lives here — today that is the serving
            // certificate.
            keys.Text("StatePath")
                ?? Path.Combine(AppContext.BaseDirectory, "state"),

            // <b>Where an uploaded archive waits for a worker, and it is not under StatePath.</b>
            // Same reasoning as the tile cache below: this holds nothing that must survive a container
            // replacement. An archive whose job never ran is a job that failed, and the honest recovery
            // is to upload it again — not to back up somebody's geodatabase on the volume that carries
            // the serving certificate.
            //
            // <b>Shared with the worker, which is why it is configurable at all.</b> ADR-016 §2 puts
            // the worker in its own container, so this path is a volume both mount — the server writes,
            // the worker reads. A default beside the process works for a local run and is wrong in a
            // deployment, which is what the compose file is for.
            keys.Text("ImportScratchPath")
                ?? Path.Combine(AppContext.BaseDirectory, "import"),

            // <b>ADR-037 condition 6, and the number is the format's rather than round.</b> The
            // owner's three real geodatabases are 0.3, 3.9 and 0.06 MB compressed; 2 GB is three
            // orders of magnitude above the largest and still below what would trouble a disk. It
            // bounds **one upload at its transferred size** — the expansion is gone, because GDAL
            // reads inside the archive and nothing unpacks here.
            keys.Value("ImportScratchBudgetMB", 2048L) * 1024 * 1024,

            // <b>Not under StatePath, deliberately.</b> StatePath holds things
            // that must survive a container replacement — the serving
            // certificate. A tile cache must not: it is derived data, it is the
            // largest thing this server writes, and putting it on the volume
            // that must be backed up would make every backup carry gigabytes of
            // tiles that can be rebuilt from the database in seconds.
            // ADR-012 phase 1: on a site the tile cache is one of the server directories, as `arcgiscache` is ArcGIS's,
            // so an edit empties one cache rather than one node's.
            keys.Text("TileCachePath")
                ?? (serverDirectories is not null ? Path.Combine(serverDirectories, "tilecache") : null)
                ?? Path.Combine(AppContext.BaseDirectory, "tilecache"),

            budget * 1024 * 1024,
            layerBudget * 1024 * 1024,

            // <b>One hour, and it is a placeholder for a per-layer setting.</b>
            // ADR-010 §5.3 is explicit that TTL cannot be one global number — a
            // cadastral layer that changes twice a year and an incident layer
            // that changes every minute need opposite answers, and the
            // administrator is the only person who knows which is which (A-028).
            // Volatility is not in the schema yet, so this is the floor until it
            // is, and it is written here rather than left at some library
            // default so the gap is visible.
            TimeSpan.FromMinutes(
                keys.Value("TileCacheMinutes", 60)),

            // <b>Two, and the number is a memory budget rather than a
            // throughput one.</b> Each overlay worker may allocate up to its
            // 1 GB ceiling, so the server's total exposure to overlay is this
            // number times that ceiling and nothing else — which is the property
            // Q-97 exists to give an operator. Raising it raises the worst case
            // linearly, and that is the trade to state rather than to bury.
            Math.Max(1, keys.Value("OverlayWorkers", 2)),

            // <b>The overlay deadline, a setting since 2026-08-17 and a constant before it.</b>
            // The owner asked what the geometry service's timeout was — *"geometry server'in,
            // startı stop'u, timeout'u vs si yok mu?"* — and there is one, ten seconds, compiled
            // in. Their own earlier instruction is what makes a fixed one wrong: when they
            // removed the rule refusing six operations for being *potentially* expensive, the
            // instruction was **let them, and put a timeout on it.** A timeout the operator
            // cannot move is half of that.
            //
            // <b>Ten stays the default on the measurement.</b> Every real case in
            // benchmarks/geometry-overlay finished inside 350 ms and the smallest adversarial
            // input that matters took 17 seconds, so ten leaves real work thirty times its
            // measured cost and still refuses the attack.
            TimeSpan.FromSeconds(Math.Max(1, keys.Value("OverlayDeadlineSeconds", 10))),

            // <b>The pre-flight, zero meaning off, and zero is the default because it was
            // measured leaky.</b> It under-predicted cost by fourteen times: it admits a comb
            // that takes 884 ms and turns away nothing the deadline would not catch. Kept
            // reachable because a deployment that would rather refuse a heavy request in 80 ms
            // than spend the deadline on it can choose that — GeometryWorkerPool.PreflightAbove
            // is the value it used to have.
            Math.Max(0, (long)keys.Value("OverlayPreflightPairs", 0)),

            // <b>The queue wait, its own budget since 2026-08-17.</b> It used to be the work's
            // deadline, one number doing two jobs, and the comment beside it argued for the split
            // it was not making. ArcGIS Server Manager's Pooling page keeps them apart — *the
            // maximum time a client can use a service* and *the maximum time a client will wait to
            // get* one — and the owner asked whether that was a good example. It is: a deployment
            // can accept long work and still refuse to hold a connection behind somebody else's.
            //
            // The default equals the deadline, so an untouched deployment behaves exactly as it did.
            TimeSpan.FromSeconds(Math.Max(1, keys.Value("OverlayWaitSeconds",
                Math.Max(1, keys.Value("OverlayDeadlineSeconds", 10))))),

            // <b>How long an unused worker is kept, and this one closed a real gap.</b> A returned
            // worker went into a bag and came out again for ever, so a deployment that ran one
            // overlay at nine in the morning held two worker processes — each able to have grown to
            // its 1 GB ceiling — until it was restarted. Thirty minutes is the reference's own
            // number and it survives measurement: the cost of reclaiming is one cold start, and a
            // real one measured **674 ms against 26 ms warm** for the same trivial overlay — mostly
            // process launch and first-call JIT rather than the work. Half an hour of quiet is not
            // a window in which 650 ms matters, and two idle processes are memory nobody is getting
            // back. Zero keeps them for ever, which is the old behaviour.
            TimeSpan.FromSeconds(Math.Max(0, keys.Value("OverlayIdleSeconds",
                (int)GeometryWorkerPool.DefaultIdleBudget.TotalSeconds))),

            // <b>How long a remembered catalogue entry may be served while the
            // platform store is unreachable (Q-95).</b> Zero disables degraded
            // serving entirely, which is the posture for a deployment that would
            // rather stop than answer on a permission nobody can confirm — and
            // that is a real preference, so it is reachable from configuration
            // rather than only from a code change.
            TimeSpan.FromMinutes(keys.Value("CatalogFallbackMinutes", (int)CatalogFallback.DefaultWindow.TotalMinutes)),

            // <b>A ceiling on a response body, in bytes, because bytes are what a
            // ceiling is for (Q-113).</b> `resultRecordCount` bounds rows and
            // nothing bounded their width: every field of every feature at full
            // precision stays inside every limit this server had and can still be
            // hundreds of megabytes. A row is not a unit of cost — one polygon can
            // outweigh ten thousand points.
            //
            // <b>64 MiB, and the number is a judgement rather than a
            // measurement.</b> Large enough that no ordinary page reaches it, small
            // enough to bound one request's memory and one client's bandwidth.
            // **Zero disables it**, which is the behaviour of every build before
            // this one, so a deployment that would rather stream without a limit
            // can say so.
            Math.Max(0, keys.Value<long>("MaximumResponseBytes", 64L * 1024 * 1024)),

            // <b>How long a client may occupy any service, and 600 seconds is not our
            // number.</b> Owner requirement 2026-08-18: every service needs a timeout, not
            // only the geometry service. The default is what the reference's Pooling page
            // shows for *the maximum time a client can use a service* — ten minutes, which
            // is generous enough that no ordinary request meets it and finite enough that
            // one runaway does not hold a connection for ever.
            //
            // <b>A service may lower it and never raise it</b> (RequestDeadline.LowerTo),
            // which is ADR-031 §4's rule for the statement timeout applied to the whole
            // request. **Zero disables it**, which is the behaviour of every build before
            // this one — so a deployment that has its own front-end timeout can say so
            // rather than having two bounds disagree.
            TimeSpan.FromSeconds(Math.Max(0, keys.Value("RequestDeadlineSeconds", 600))),

            // <b>ADR-007 §4.8's two bounds, and the numbers come from a measurement rather than from
            // taste.</b> [Q-04](../../docs/open-questions.md) counted what a request costs: peak
            // backends track concurrent requests at about 1.3×, and every pool takes Npgsql's default
            // maximum of 100 because nothing sets it — so six data sources is 700 potential
            // connections per worker against a default PostgreSQL's `max_connections` of 100.
            //
            // **64 per worker** is chosen so that the worker's whole demand fits inside an
            // unconfigured PostgreSQL beside the platform store's own pool, with room for the
            // administrative connections a DBA needs to get in and look. **24 per data source** is
            // sized for blast radius rather than throughput, which is N4's whole point: one slow
            // database can then occupy at most a third of the worker instead of all of it.
            //
            // Zero means unbounded, for a deployment that has measured its own database and wants
            // this out of the way. It is not the default, because the state before this existed was
            // unbounded and that is what Q-04 found.
            Math.Max(0, keys.Value("ConnectionBudget", 64)),
            Math.Max(0, keys.Value("PerSourceConcurrency", 24)),
            // <b>Four, written here rather than read from `ConnectionBudget`.</b> The
            // constant there is the type's own default for callers that construct one
            // directly; a settings reader that referenced it would make the deployment's
            // default and the type's default one thing, and they are two — this one an
            // operator may change.
            Math.Max(1, keys.Value("QueueWaitersPerPermit", 4)),

            // <b>The most rows one query may return, for the whole deployment.</b> Owner, 2026-08-19:
            // *"dönebilecek max recordlarla alakalı genel bir kural olması lazım… düşünsene 3 milyonluk
            // record'u olan bir veriye n tane request atıldığını."* It was a compile-time constant —
            // `FeatureQuery.MaximumLimit`, 50,000 — and a service could lower it one service at a time
            // (ADR-031, Q-113), which means the next service published starts at 50,000 again. An
            // operator had no way to say *nothing on this server returns more than two thousand*.
            //
            // <b>The default stays at the model's own bound so that nothing changes by upgrading.</b>
            // Lowering it is the operator's decision, not ours to make on their behalf — but 1,000 to
            // 5,000 is the range a deployment serving a three-million-row layer wants, and it is what
            // ArcGIS Server itself ships (1,000). Clamped to the model's ceiling because
            // `FeatureQuery` refuses a larger limit outright: a setting that produced a request the
            // domain rejects would be a configuration error surfacing as a 500 on every query.
            Math.Clamp(
                keys.Value("MaximumRecordCount", Graticula.Features.FeatureQuery.MaximumLimit),
                1,
                Graticula.Features.FeatureQuery.MaximumLimit),

            // <b>And the page size when the caller does not ask.</b> Kept at 1,000, which is what the
            // parser's own constant was and what every ArcGIS client expects to page against. Clamped
            // to the ceiling above rather than validated against it, because the two are set
            // independently and a default larger than the maximum is a contradiction the operator
            // should not be able to write.
            Math.Clamp(keys.Value("DefaultRecordCount", 1000), 1, Math.Clamp(
                keys.Value("MaximumRecordCount", Graticula.Features.FeatureQuery.MaximumLimit),
                1,
                Graticula.Features.FeatureQuery.MaximumLimit)),

            // <b>The largest image a stranger may ask this server to allocate.</b>
            // ADR-041: a WMS WIDTH and HEIGHT are a memory allocation the caller
            // chooses, and 20,000 x 20,000 is four gigabytes of surface in a request
            // that costs nothing to send. 4,096 covers every real map client and a
            // print at 300 dpi on A3; an operator with a plotter raises it knowingly.
            // Published in the capabilities document as MaxWidth and MaxHeight, so a
            // client learns the limit rather than discovering it by refusal.
            Math.Clamp(keys.Value("MaximumImageWidth", 4096), 16, 16384),
            Math.Clamp(keys.Value("MaximumImageHeight", 4096), 16, 16384),

            new WmsContact(
                keys.Text("WmsContactPerson"),
                keys.Text("WmsContactOrganization"),
                keys.Text("WmsContactPosition"),
                keys.Text("WmsContactEmail"),
                keys.Text("WmsContactPhone")),
            requestLog,

            // JPEG quality. 85 is where the artefacts stop being visible on a map's
            // hard edges, which is a harder case than a photograph: a one-pixel road
            // over a flat fill is exactly what block transforms smear.
            Math.Clamp(keys.Value("JpegQuality", 85), 1, 100),

            mapSdk,

            proxies,
            keys.Value("AcceptTokenInQueryString", true),
            common,
            passwordFile,

            // What this start read under the former name, for the warning that tells the
            // operator which keys to move. Empty on a deployment configured as Graticula.
            keys.Legacy,

            // <b>In megabytes on the wire and bytes in the record, like the two budgets
            // above.</b> An operator writes 2 and means two megabytes; nothing that reads
            // this should have to multiply. Negative is clamped to zero, which is *off* —
            // a mistyped minus sign must not become a budget of one byte, which would draw
            // one feature of every layer and look like a broken preview.
            Math.Max(0, keys.Value(
                "PreviewGeometryBudgetMB",
                CompositionPreview.DefaultGeometryBudgetBytes / (1024 * 1024))) * 1024 * 1024,

            keys.Text("GeoParquetRoot"),
            keys.Text("GeoParquetMemoryLimit") ?? "1GB",
            Math.Max(1, keys.Value("GeoParquetThreads", 2)),
            keys.Text("DuckDbExtensions"),
            keys.Value("RemoteDataAllowPrivate", false),
            keys.Value("MotherDuck", false),
            CrossOriginReads.Parse(keys.Text("CorsOrigins")),

            // Clamped below at one: a cap of zero would refuse every seed with a sentence about a
            // number, and zero tiles is not a seed anybody asked for.
            Math.Max(1L, keys.Value("TileSeedMaximumTiles", TileSeeder.DefaultMaximumTiles)),

            // Clamped to a source's own bound at most, because more than that would queue behind
            // itself; and to one at least, because zero would never build anything. A source bound
            // of zero is *unbounded*, and then only the floor applies.
            Math.Clamp(
                keys.Value("TileSeedConcurrency", TileSeeder.DefaultConcurrency),
                1,
                keys.Value("PerSourceConcurrency", 24) is > 0 and int bound ? bound : int.MaxValue),

            keys.Text("TileExportPath"),

            // Megabytes on the wire, bytes in the record, like the cache's budget. Clamped at one megabyte: a budget
            // of nothing would refuse every export with a sentence about a number.
            //
            // <b>`ExportBudgetMB` is the name since ADR-106 shared the budget between tile packages and feature
            // exports; `TileExportBudgetMB` is still read as its old name</b>, so a deployment that set it keeps its
            // ten gigabytes without being told.
            Math.Max(1L, keys.Value("ExportBudgetMB", keys.Value("TileExportBudgetMB", TileExporter.DefaultBudgetBytes / (1024 * 1024))))
                * 1024 * 1024,

            // At least an hour: a package deleted before anybody could fetch it is an export that did nothing.
            Math.Max(1, keys.Value("TileExportRetentionHours", TileExporter.DefaultRetentionHours)),
            Math.Max(1L, keys.Value("TileExportMaximumTiles", TileExporter.DefaultMaximumTiles)),

            // Zero is off — no tile is served past its lifetime — and a negative number is the same zero rather
            // than a limit that has already passed.
            Math.Max(0, keys.Value("TileStaleIfErrorHours", FileSystemTileCache.DefaultStaleIfErrorHours)),

            // At least one row, so a cap of zero is not a refusal of every export with a sentence about a number.
            Math.Max(1L, keys.Value("FeatureExportMaxRows", FeatureExporter.DefaultMaximumRows)),
            Math.Max(1, keys.Value("FeatureExportTimeoutMinutes", FeatureExporter.DefaultTimeoutMinutes)),

            // Megabytes, as the other byte budgets here are; zero is off and a negative number the same zero.
            Math.Max(0L, keys.Value("AttachmentBufferMB", AttachmentBuffer.DefaultFileBytes / 1048576)) * 1048576,
            Math.Max(0L, keys.Value("AttachmentBufferTotalMB", AttachmentBuffer.DefaultTotalBytes / 1048576)) * 1048576,

            Math.Max(1, keys.Value("RasterMaximumSide", CoverageBounds.DefaultMaximumSide)),
            Math.Max(1L, keys.Value("RasterMaximumPixels", CoverageBounds.DefaultMaximumPixels)),
            ParseReferences(keys.Text("AdvertisedReferences")),

            // Megabytes, as the other byte budgets here are. At least one of each: a limit of zero would refuse every
            // upload with a sentence about a number, which is not how anybody turns uploading off.
            Math.Max(1L, keys.Value("UploadMaxMB", HostedDataEndpoints.DefaultMaximumBytes / 1048576)) * 1048576,
            Math.Max(1L, keys.Value("ShapefileMaxMB", ArchiveLimits.DefaultShapefileBytes / 1048576)) * 1048576,
            Math.Max(1, keys.Value("ImportMaxFeatures", ImportLimits.Default.Features)),
            Math.Max(1L, keys.Value("ImportMaxVertices", ImportLimits.Default.Vertices)),
            Math.Max(1L, keys.Value("DocumentMaxMB", Graticula.Platform.Catalog.Documents.DefaultMaximumBytes / 1048576)) * 1048576,
            Math.Max(0, keys.Value("PinnedServiceLimit", 50)),
            keys.Value("WebhooksAllowPrivate", false),
            keys.Value("AssistantAllowPrivate", false))
        {
            ServerDirectories = serverDirectories,
            // ADR-274: the largest scene layer package kept as a file; never below the document limit, which a package
            // under it stays inside.
            ScenePackageMaximumBytes = Math.Max(1L, keys.Value("ScenePackageMaxMB", DefaultScenePackageMaximumBytes / 1048576)) * 1048576,
            EmbedOrigins = ParseEmbedOrigins(keys.Text("EmbedOrigins")),
            AdvertiseOAuth = keys.Value("AdvertiseOAuth", false),
        };
    }

    /// <summary>
    /// The sites that may frame a scene's embed address — ADR-275, by owner decision ADR-272 §5.4. Empty is the default,
    /// and then nothing may frame anything of this server's, as before (<c>Graticula:EmbedOrigins</c>).
    /// </summary>
    public IReadOnlyList<string> EmbedOrigins { get; init; } = [];

    /// <summary>
    /// Whether the portal document says <c>supportsOAuth: true</c> — ADR-076 condition 3 (<c>Graticula:AdvertiseOAuth</c>).
    /// Off by default: the flow is served either way, and the flag is turned on for every deployment only after ArcGIS
    /// Pro has signed in with it on. A setting rather than a constant so that a trial deployment (dev) can turn it on
    /// without a build of its own; first written on the 2026-10-16 trial branch and brought here 2026-11-20.
    /// </summary>
    public bool AdvertiseOAuth { get; init; }

    /// <summary>
    /// <c>Graticula:EmbedOrigins</c>, a list of origins separated by commas or spaces. Each must be an http or https
    /// origin and nothing more — no path, no query, no wildcard — because it is written into a Content-Security-Policy,
    /// where a mistyped source would admit more than the operator meant. A wrong one stops the server at start, naming it.
    /// </summary>
    internal static IReadOnlyList<string> ParseEmbedOrigins(string? text)
    {
        if (string.IsNullOrWhiteSpace(text))
        {
            return [];
        }

        List<string> origins = [];

        foreach (string named in text.Split([',', ' ', ';'], StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
        {
            if (!Uri.TryCreate(named, UriKind.Absolute, out Uri? uri)
                || (uri.Scheme != Uri.UriSchemeHttps && uri.Scheme != Uri.UriSchemeHttp)
                || named.Contains('*', StringComparison.Ordinal)
                || (uri.AbsolutePath != "/" ) || uri.Query.Length > 0 || uri.Fragment.Length > 0
                || !string.IsNullOrEmpty(uri.UserInfo))
            {
                throw new InvalidOperationException(
                    $"Graticula:EmbedOrigins names '{named}', which is not an origin. Each is a scheme and a host, and a port "
                    + "when it is not the scheme's own — 'https://maps.example.org' — with no path, query or wildcard, because "
                    + "it is written into the Content-Security-Policy of a scene's embed address (ADR-275).");
            }

            string origin = uri.GetLeftPart(UriPartial.Authority);
            if (!origins.Contains(origin, StringComparer.OrdinalIgnoreCase))
            {
                origins.Add(origin);
            }
        }

        return origins;
    }

    /// <summary>The default of <see cref="ScenePackageMaximumBytes"/>: 4 GB.</summary>
    public const long DefaultScenePackageMaximumBytes = 4096L * 1048576;

    /// <summary>
    /// The largest scene layer package this server keeps — ADR-274. Above <see cref="DocumentMaximumBytes"/> a package
    /// is streamed to a file in the server directories rather than kept in the store (<c>Graticula:ScenePackageMaxMB</c>).
    /// </summary>
    public long ScenePackageMaximumBytes { get; init; } = DefaultScenePackageMaximumBytes;

    /// <summary>
    /// The site's server directories, one path every node mounts — ADR-012 phase 1, ArcGIS's shared server directories;
    /// null on a deployment of one node, which mounts nothing and keeps them under <see cref="StatePath"/> as before.
    /// </summary>
    public string? ServerDirectories { get; init; }

    /// <summary>Where the server directories are: the shared path, or the state directory on a node of its own.</summary>
    public string ServerDirectoryRoot => ServerDirectories ?? StatePath;

    /// <summary>Uploaded imagery and what tools write beside it.</summary>
    public string ImageryDirectory => Path.Combine(ServerDirectoryRoot, "imagery");

    /// <summary>Uploaded files waiting in the recycle bin (D-306).</summary>
    public string RecycleDirectory => Path.Combine(ServerDirectoryRoot, "recycle");

    /// <summary>Backups, unless <c>Graticula:BackupPath</c> names another place.</summary>
    public string BackupDirectory => Path.Combine(ServerDirectoryRoot, "backups");

    /// <summary>
    /// EPSG codes, comma or space separated, each with or without its <c>EPSG:</c>; a value that is not one refuses to
    /// start, as every list setting here does (D-171).
    /// </summary>
    /// <param name="text">The setting.</param>
    /// <returns>The codes, or empty.</returns>
    internal static IReadOnlyList<int> ParseReferences(string? text)
    {
        List<int> codes = [];

        foreach (string part in (text ?? string.Empty).Split([',', ' ', ';'], StringSplitOptions.RemoveEmptyEntries))
        {
            string bare = part.StartsWith("EPSG:", StringComparison.OrdinalIgnoreCase) ? part[5..] : part;

            if (!int.TryParse(bare, System.Globalization.NumberStyles.None, System.Globalization.CultureInfo.InvariantCulture, out int code)
                || code <= 0)
            {
                throw new InvalidOperationException(
                    $"Graticula:AdvertisedReferences names '{part}', which is not an EPSG code. Write codes such as "
                    + "5254, 5255 or EPSG:5256, separated by commas.");
            }

            if (!codes.Contains(code))
            {
                codes.Add(code);
            }
        }

        return codes;
    }

    /// <summary>
    /// Reads a setting under the product's name, and under the old one if it has to.
    /// </summary>
    /// <remarks>
    /// <para>
    /// <b>The fallback is the point, and it is not politeness</b> — ADR-032 §5. The
    /// product was renamed from <c>gis-server</c> on 2026-08-17, which renames its
    /// configuration section with it. One of those keys, <c>SecretKey</c>, is what
    /// decrypts every stored data-source credential: a rename that silently stopped
    /// reading the old name would turn a working server into one that cannot open its
    /// own catalogue, and would say so with a message about a *missing* setting rather
    /// than a *renamed* one. So both names are read, the new one wins, and a start that
    /// used an old key reports which — because a compatibility path nobody is told about
    /// is one nobody knows to stop relying on.
    /// </para>
    /// <para>
    /// Removing the fallback is a separate decision for a separate day, and the list of
    /// keys still in use is the evidence for taking it.
    /// </para>
    /// </remarks>
    private sealed class Reader(IConfiguration configuration)
    {
        private const string Section = "Graticula";
        private const string Was = "GisServer";

        private readonly List<string> _legacy = [];

        /// <summary>Old-name keys this start actually read, in the order found.</summary>
        public IReadOnlyList<string> Legacy => _legacy;

        /// <summary>The value under either name, or null.</summary>
        public string? Text(string name)
        {
            if (configuration[$"{Section}:{name}"] is { Length: > 0 } current)
            {
                return current;
            }

            if (configuration[$"{Was}:{name}"] is { Length: > 0 } legacy)
            {
                _legacy.Add($"{Was}:{name}");
                return legacy;
            }

            return null;
        }

        /// <summary>The typed value under either name, or the default.</summary>
        /// <remarks>
        /// `GetValue` is declared as returning <c>T?</c>, so the coalesce is what makes
        /// the signature honest rather than a suppression: a key that is present but
        /// unparseable is the one case where it can hand back null, and the default is
        /// the right answer to that.
        /// </remarks>
        public T Value<T>(string name, T defaultValue)
        {
            // Bound through the configuration provider rather than parsed here, so a
            // malformed number fails the same way it always did.
            if (configuration[$"{Section}:{name}"] is { Length: > 0 })
            {
                return configuration.GetValue($"{Section}:{name}", defaultValue) ?? defaultValue;
            }

            if (configuration[$"{Was}:{name}"] is { Length: > 0 })
            {
                _legacy.Add($"{Was}:{name}");
                return configuration.GetValue($"{Was}:{name}", defaultValue) ?? defaultValue;
            }

            return defaultValue;
        }

        /// <summary>The value under either name, or a refusal that says what to set.</summary>
        public string Require(string name, string what) =>
            Text(name)
            ?? throw new InvalidOperationException(
                $"{Section}:{name} is not configured. It is {what}. Set it in "
                + "appsettings.json, in user secrets, or as the environment variable "

                // Two underscores, not one. The environment provider maps '__'
                // to ':'; a single underscore produces a variable that is set,
                // looks right, and is never read. The first version of this
                // message said one underscore and cost a startup to find.
                + $"{Section}__{name}. The former name {Was}__{name} is still read, so "
                + "an existing deployment does not have to be reconfigured to start.");
    }
}
