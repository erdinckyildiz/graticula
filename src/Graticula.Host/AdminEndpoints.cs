using System.Collections.Immutable;
using System;
using System.Diagnostics;
using System.Globalization;
using System.Collections.Generic;
using System.Linq;
using System.Security.Cryptography;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using Graticula.Api.ArcGis;
using Graticula.Geometries;
using Graticula.Cartography;
using Graticula.Catalog;
using Graticula.Platform.Admin;
using Graticula.Platform.Catalog;
using Graticula.Platform.Postgres;
using Graticula.Providers.PostGis;
using Graticula.Tiles;
using Graticula.Platform.Identity;
using Graticula.Platform.Jobs;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Npgsql;

namespace Graticula.Host;

/// <summary>A data source, named either as one string or as the fields it is made of.</summary>
/// <param name="Name">What to call it here.</param>
/// <param name="ConnectionString">The whole Npgsql string, for a caller that has one.</param>
/// <param name="Host">The server.</param>
/// <param name="Port">Its port, or null for 5432.</param>
/// <param name="Database">The database on it.</param>
/// <param name="Username">Who to connect as.</param>
/// <param name="Password">Their password, or null for a server that needs none.</param>
/// <param name="Kind"><c>postgis</c>, the default, or <c>geoparquet</c> — ADR-066.</param>
/// <param name="Path">
/// For <c>geoparquet</c>, the folder: relative to <c>Graticula:GeoParquetRoot</c> or inside it.
/// </param>
/// <param name="Url">For <c>geoparquet-remote</c>, the <c>s3://</c> prefix or file, or the <c>https://</c> file.</param>
/// <param name="Region">For an S3 location, the bucket's region.</param>
/// <param name="Endpoint">For an S3-compatible store, its host or host:port.</param>
/// <param name="AccessKeyId">For a private bucket, the access key id.</param>
/// <param name="SecretAccessKey">For a private bucket, the secret — written, never read back.</param>
/// <param name="UrlStyle">For an S3-compatible store, <c>vhost</c> or <c>path</c>.</param>
/// <param name="UseSsl">False only for an S3-compatible store without TLS.</param>
/// <param name="Token">For <c>motherduck</c>, the access token — written, never read back.</param>
/// <param name="Srid">
/// For <c>duckdb</c> and <c>motherduck</c>, the EPSG code geometry is in where a column's type does not say.
/// </param>
/// <param name="VerifyCertificate">For <c>sqlserver</c>, true to verify the server's certificate rather than trust it (D-313).</param>
/// <remarks>
/// <para>
/// <b>The fields exist because the console stopped asking for a string, and the assembly is
/// here rather than there.</b> A connection string is not text with semicolons in it: a
/// password containing one has to be quoted, and a browser building the string would be a
/// second implementation of Npgsql's escaping rules — written in a language with no
/// `NpgsqlConnectionStringBuilder`, and wrong on exactly the passwords nobody tests with.
/// So the form sends what a person typed and this server assembles it, with the same builder
/// that takes the string apart again in <c>WithoutSecrets</c>.
/// </para>
/// <para>
/// <b>Either form, never both.</b> A request carrying a string and fields is a caller that
/// believes two different things about what it is asking for, and picking one silently is how
/// an operator ends up correcting a source that was never the one on screen.
/// </para>
/// </remarks>
internal sealed record DataSourceRequest(
    string? Name,
    string? ConnectionString,
    string? Host = null,
    int? Port = null,
    string? Database = null,
    string? Username = null,
    string? Password = null,

    // <b>ADR-066: `geoparquet` with a `path`, or `postgis` — the default — with the fields
    // above.</b> On the end and optional, so every request written before a second kind existed
    // means what it meant.
    string? Kind = null,
    string? Path = null,

    // <b>ADR-067 §5.2: `geoparquet-remote` with a `url`, and for S3 optionally the rest.</b> The
    // secret is write-only: the readback endpoint says whether one is held and never what it is.
    string? Url = null,
    string? Region = null,
    string? Endpoint = null,
    string? AccessKeyId = null,
    string? SecretAccessKey = null,
    string? UrlStyle = null,
    bool? UseSsl = null,

    // <b>ADR-067 §5.3–5.4: `duckdb` with a `path`, `motherduck` with `database` and `token`, either with `srid`.</b>
    string? Token = null,
    int? Srid = null,

    // <b>D-313: `sqlserver` with `verifyCertificate: true` checks the server's certificate</b> rather than trusting it.
    bool? VerifyCertificate = null)
{
    /// <summary>Never a password or a secret: a record's generated text prints every property.</summary>
    /// <returns>The name and kind, and what was sent to reach it without anything secret.</returns>
    /// <remarks>
    /// A security review's P3: nothing logs this record today, and the first thing that did would
    /// have written the PostgreSQL password and the S3 secret beside the name.
    /// </remarks>
    public override string ToString() =>
        $"{Name} ({Kind ?? "postgis"}) {Url ?? Path ?? Host ?? (ConnectionString is null ? string.Empty : "connection string")}";
}

/// <summary>The reference a service should be served in, or null for each layer's own.</summary>
/// <param name="Srid">The EPSG code, or null to go back to the tables'.</param>
internal sealed record ServiceSridRequest(int? Srid);

/// <summary>A layer to publish.</summary>
/// <remarks>
/// <b><c>ServiceName</c> is the service to publish into, or null for a service
/// of this layer's own.</b> Naming an existing service adds this layer to it at
/// the next free index, which is how three related layers become one service —
/// owner correction 2026-08-15, <em>"a service is a combination of layers"</em>.
/// Omitting it keeps the behaviour every layer published before that date got.
/// </remarks>
/// <summary>A whole service, described before any of it exists.</summary>
/// <remarks>
/// <b>One request because it is one act — ADR-057 §5h.</b> A service is not created without
/// layers, so there is no container to make first; the composition arrives whole and is written
/// in one transaction or not at all.
/// </remarks>
/// <param name="Name">What the service is called.</param>
/// <param name="Folder">Its folder, or null for the root. Created if it does not exist.</param>
/// <param name="Description">What somebody finding it in a directory needs to know.</param>
/// <param name="Sharing">Who may see it.</param>
/// <param name="Srid">The reference to serve in, or null for each layer's own.</param>
/// <param name="Nodes">The tree, in draw order — the first is drawn on top.</param>
/// <param name="SridWkt">
/// The reference written out, for one EPSG has no code for — owner decision 2026-09-06. Sent
/// instead of <c>Srid</c>, never beside it.
/// </param>
/// <param name="ServesFeatures">Whether the feature face answers, or null for the default.</param>
/// <param name="ServesTiles">Whether the tile face answers, or null for the default.</param>
/// <param name="Capabilities">
/// The capability ceiling in ArcGIS's spelling, or null to leave it unset — ADR-057 §5g. It
/// narrows and never grants: what a caller may do is this intersected with their privileges and
/// with what the data supports.
/// </param>
/// <param name="Replace">
/// Whether a service already at this address should be replaced — ADR-057 §5e.
/// <para>
/// <b>Absent means no, and that is what makes the check worth having.</b> A publish onto an
/// occupied address is refused unless the caller says this, so the ordinary mistake — the same
/// name typed twice — cannot destroy a service by default. The screen only sends it after showing
/// what is there.
/// </para>
/// </param>
internal sealed record CompositionRequest(
    string? Name,
    string? Folder,
    string? Description,
    string? Sharing,
    int? Srid,
    IReadOnlyList<CompositionNodeRequest>? Nodes,
    string? SridWkt = null,
    bool? ServesFeatures = null,
    bool? ServesTiles = null,
    IReadOnlyList<string>? Capabilities = null,
    bool? Replace = null);

/// <summary>One entry in a composition: a group with its layers, or a layer.</summary>
/// <param name="Group">The group's name, when this is a group.</param>
/// <param name="Layer">The layer, when this is not.</param>
/// <param name="Layers">A group's layers, in draw order.</param>
internal sealed record CompositionNodeRequest(
    string? Group,
    PublishRequest? Layer,
    IReadOnlyList<PublishRequest>? Layers);

internal sealed record PublishRequest(
    string? Name,
    Guid DataSourceId,
    string? SchemaName,
    string? TableName,
    string? GeometryColumn,
    string? IdentityColumn,
    string? ObjectIdColumn,
    int Srid,
    string? GeometryType,
    string? Sharing,
    string? ServiceName = null,
    int? ParentLayerId = null,
    int? CacheSeconds = null,
    string? Folder = null,

    // <b>D-53: refuse a source whose geometry PostGIS calls invalid.</b> Off by default,
    // and that default is the decision rather than the timid option. A registered table
    // belongs to somebody else — 18 invalid rows in 25,280 is a fact about their data,
    // not a reason for this server to decline to serve it — and every layer published
    // before today was published without the question being asked. So the count is
    // *always reported* and the refusal is asked for by whoever wants it.
    // <b>How it is drawn, chosen on the Publish screen and carried here.</b> Null generates an
    // appearance from the geometry, which is what publishing did before ADR-057 §5g.
    string? Symbology = null,

    bool RequireValidGeometry = false,

    // <b>D-156: the override [geometry-crs-policy](../../docs/geometry-crs-policy.md) §2
    // asks for, made something somebody has to type.</b> That section wants a definition
    // able to say *the declared SRID is wrong, treat this as EPSG:x*, because a registered
    // read-only source cannot be corrected at its own table. It also wants the mismatch
    // detected and never published over silently, and only the first half shipped — so the
    // capability existed with no sentence attached to it.
    //
    // <b>Off by default, and that is the opposite decision from `RequireValidGeometry`
    // above.</b> Invalid geometry is a fact about somebody else's data and refusing over it
    // is the caller's choice; a reference that disagrees with its own table is a fact about
    // *this publish*, and everything downstream — the extent, the tile envelope, `outSR` —
    // is arithmetically correct and geographically wrong. That failure has no error and no
    // visual signature, so the default has to be the one that stops.
    bool OverrideDeclaredSrid = false);

/// <summary>Who receives everything a member owns.</summary>
/// <param name="To">The receiving member's sign-in name.</param>
internal sealed record TransferRequest(string? To);

/// <summary>A folder to create in the services directory.</summary>
/// <param name="Name">What to call it. One URL segment, matched without regard to case.</param>
internal sealed record FolderRequest(string? Name);

/// <summary>A group layer to create inside a service.</summary>
/// <param name="Name">What to call it.</param>
/// <param name="Folder">Which folder the service is in, or null for the root.</param>
/// <param name="ParentLayerId">A group to nest it under, or null for the top level.</param>
internal sealed record GroupLayerRequest(string? Name, string? Folder, int? ParentLayerId);

/// <summary>A group to create.</summary>
/// <param name="Name">Its name, unique case-insensitively.</param>
/// <param name="Title">A display title, or null.</param>
/// <param name="Description">What it is for, or null.</param>
/// <param name="ItemUpdate">
/// What it confers on the items shared with it — `none` (the default), `ownItems` or `allItems`.
/// **Fixed here and never again** (ADR-036 §4c): changing it would make every item already shared
/// with the group editable by every member, retroactively.
/// </param>
internal sealed record NewGroupRequest(
    string? Name, string? Title, string? Description, string? ItemUpdate);

/// <summary>A group's editable policies — ADR-036 §4g.</summary>
/// <remarks>
/// <para>
/// <b>The whole set at once, not a patch.</b> Four radio groups on one screen; a patch API would make
/// *"set visibility"* and *"set everything, with visibility changed"* two requests with one intent,
/// which is where a race lives.
/// </para>
/// <para>
/// <b>And every member is `required`, which is [D-79](../../docs/architecture-debt.md)'s repair.</b>
/// *Whole set* was a sentence in this comment and nothing else: the members were nullable, so a
/// caller sending only the four policies had `Title`, `Summary` and `Description` arrive as null and
/// **the store wrote the nulls over text an operator had typed**. Measured in
/// [ADR-036](../../docs/adr/ADR-036-groups.md) §4h against a running server: whole object overlaid
/// keeps the text, policies-only erases it. The console has always sent all seven — that is why
/// nothing had gone wrong yet, and it is exactly the kind of *nothing has gone wrong yet* this
/// register exists for.
/// </para>
/// <para>
/// <b>`required` rather than a not-null check, because the distinction is absence.</b> A caller may
/// legitimately clear a summary, so empty is a value and only *missing* is the error —
/// `System.Text.Json` refuses a body without the member, and a check on the deserialised value could
/// not tell the two apart at all.
/// </para>
/// </remarks>
internal sealed record GroupSettingsRequest
{
    /// <summary>The group's display name.</summary>
    public required string? Title { get; init; }

    /// <summary>One line, shown on the group's Overview.</summary>
    public required string? Summary { get; init; }

    /// <summary>What it is for.</summary>
    public required string? Description { get; init; }

    /// <summary>Who may discover it.</summary>
    public required string? Visibility { get; init; }

    /// <summary>How somebody joins.</summary>
    public required string? JoinPolicy { get; init; }

    /// <summary>Who may share a service with it.</summary>
    public required string? Contribute { get; init; }

    /// <summary>Whether the group is protected from deletion.</summary>
    public required bool DeleteLocked { get; init; }

    /// <summary>Who may see the member list — <c>members</c> or <c>managers</c>.</summary>
    /// <remarks>
    /// <b>Owner decision 2026-08-25.</b> Optional on the wire and defaulting to <c>members</c>,
    /// which is what every group did before this setting existed: a client written against the
    /// older shape keeps the behaviour it was written for rather than silently narrowing a
    /// group it did not mean to narrow.
    /// </remarks>
    public string? MemberList { get; init; }

    /// <summary>Whether a member may leave of their own accord.</summary>
    /// <remarks>
    /// <b>ArcGIS's *administrative group*, and it defaults to true.</b> False makes the group
    /// one nobody can walk out of, which is a deliberate act; defaulting to false would make
    /// every group administrative on upgrade, including every group that already exists.
    /// </remarks>
    public bool MembersMayLeave { get; init; } = true;
}

/// <summary>Whether a member is a manager of the group.</summary>
/// <param name="Manager">
/// True to make them a manager — ADR-036 §3's second axis. A manager holds the group's operations
/// inside it without owning it, and may not delete or transfer it.
/// </param>
internal sealed record GroupMemberRequest(bool Manager);

/// <summary>A role to create, with what it grants.</summary>
/// <param name="Name">Its name.</param>
/// <param name="Description">A one-line description, shown on the roles screen.</param>
/// <param name="Privileges">The privilege names it grants.</param>
internal sealed record NewRoleRequest(
    string? Name, string? Description, IReadOnlyList<string>? Privileges);

/// <summary>What a role grants, replacing all of it.</summary>
/// <param name="Privileges">
/// The complete set. **Not a patch** — ADR-035's directory replaces rather than merges, because
/// *untick one* and *tick everything but one* would otherwise be two requests with one intent.
/// </param>
internal sealed record RolePrivilegesRequest(IReadOnlyList<string>? Privileges);

/// <summary>A change of sharing scope.</summary>
internal sealed record SharingRequest(string? Sharing);

/// <summary>A service's description, as the item page writes it. Empty or null clears it.</summary>
internal sealed record DescriptionRequest(string? Description);

/// <summary>A service item's title, as the item page writes it (ADR-260). Empty or null returns it to the service's name.</summary>
internal sealed record TitleRequest(string? Title);

/// <summary>A service's credits, as the item page writes them — ArcGIS's <c>copyrightText</c>. Empty or null clears them.</summary>
internal sealed record CreditsRequest(string? Credits);

/// <summary>The edits an owner offers (Create, Update, Delete, Extract), or null to return to the ceiling alone.</summary>
internal sealed record EditingRequest(string[]? Operations);

/// <summary>Whether a service refuses to be deleted.</summary>
internal sealed record ProtectionRequest(bool Protected);

/// <summary>What <c>…/ogc</c> reads: the OGC faces to turn off — ADR-166.</summary>
internal sealed record OgcOffRequest(string?[]? Off);

/// <summary>What <c>…/ogc/terms</c> reads: the fees and access constraints a service's OGC documents state — ADR-167.</summary>
internal sealed record OgcTermsRequest(string? Fees, string? AccessConstraints);

/// <summary>What <c>…/ogc/inspire</c> reads — ADR-172. No metadata record makes it not an INSPIRE service.</summary>
internal sealed record OgcInspireRequest(string? MetadataUrl, string? Language, string? DatasetCode, string? DatasetNamespace);

/// <summary>
/// What a service is configured to offer. Null means unset, everywhere.
/// </summary>
/// <param name="Folder">Its folder, or null for the root.</param>
/// <param name="ServesFeatures">Whether the feature face is offered, or null for unset.</param>
/// <param name="ServesTiles">Whether the tile face is offered, or null for unset.</param>
/// <param name="Capabilities">
/// The ceiling, or null for unset. An **empty array is not null**: it means this
/// service offers nothing, which ADR-031 §2a keeps as a legitimate state distinct
/// from stopped.
/// </param>
/// <param name="StatementTimeoutMilliseconds">
/// A timeout this service asks for, or null for the source's own. May only lower.
/// </param>
/// <param name="MaxRecordCount">
/// The service's page size — ArcGIS's <c>maxRecordCount</c>: what a query naming none answers and the
/// most one answers — or null for the server's (ADR-084).
/// </param>
/// <param name="DefaultRecordCount">
/// <b>Refused since V-70 (ADR-084).</b> A default page beside the maximum was how a document came to
/// say one number over a query answering another; the page size is one number now. Kept on the request
/// so a script that sends it is told so, rather than ignored.
/// </param>
/// <param name="MaxResponseBytes">Most bytes one response body may reach, or null.</param>
/// <param name="MaxRequestBytes">Most bytes one request body may carry, or null.</param>
/// <param name="MaxEditsPerTransaction">Most edits one applyEdits may carry, or null.</param>
/// <param name="RequestDeadlineSeconds">
/// How long a client may occupy this service, or null for the server's own bound. **The whole
/// request**, not the database statement — <c>StatementTimeoutMilliseconds</c> above is that, and
/// it stops counting when the query returns. May only lower.
/// </param>
internal sealed record ServiceCapabilitiesRequest(
    string? Folder,
    bool? ServesFeatures,
    bool? ServesTiles,
    IReadOnlyList<string>? Capabilities,
    int? StatementTimeoutMilliseconds,
    int? MaxRecordCount = null,
    int? DefaultRecordCount = null,
    long? MaxResponseBytes = null,
    long? MaxRequestBytes = null,
    int? MaxEditsPerTransaction = null,
    int? RequestDeadlineSeconds = null);

/// <summary>How long a layer's tiles stay fresh, and how long past that they may stand in for a refused build.</summary>
/// <param name="Seconds">
/// Seconds, or null to fall back to the server default. <b>Zero is not
/// null</b>: zero means never serve a cached tile, which is a real answer for
/// a layer that changes continuously.
/// </param>
/// <param name="StaleSeconds">
/// How long past its lifetime a tile may be served while the layer's source cannot build it — ADR-010 §5.1a —
/// or null for the server's own limit; zero for never.
/// </param>
/// <remarks>
/// <b>Both are read as JSON rather than as numbers, so that a property left out is told from one sent as null</b>
/// (2026-09-29). The stale limit joined a body that already had one field, and a client that sets only the stale
/// limit must not reset the lifetime by not mentioning it — nor one that sets only the lifetime, which is every
/// client written before, reset the stale limit. A property that is absent leaves its setting alone; the one
/// exception keeps the old contract whole: a body naming neither is <c>{"seconds": null}</c>, as it always was.
/// </remarks>
internal sealed record CacheLifetimeRequest(JsonElement Seconds = default, JsonElement StaleSeconds = default);

/// <summary>Which column carries a layer's phenomenon time.</summary>
/// <param name="Field">
/// The column, or null to go back to deriving it. <b>Null is not "no time"</b>: a
/// layer with one date column still publishes a dimension over it, which is what
/// every layer did before [Q-129](../../docs/open-questions.md).
/// </param>
internal sealed record TimeFieldRequest(string? Field);

/// <summary>A member to create.</summary>
/// <param name="Name">Their sign-in name.</param>
/// <param name="DisplayName">What to show, or null for the name.</param>
/// <param name="Role">The role to grant.</param>
/// <param name="UserType">Their ceiling, or null for the default.</param>
/// <param name="Provider">
/// ADR-088: the sign-in provider the account signs in through, or null for an account with a password here.
/// </param>
/// <param name="Username">The name that provider gives them, or null for <paramref name="Name"/>.</param>
/// <remarks>
/// <b>There is no password field, and that is the decision.</b> Owner rule 2026-08-17: the system
/// issues the password, the administrator may pass it along, and its owner has to replace it. A
/// field here would let a caller choose somebody else's secret, which is the thing being removed —
/// see <see cref="IssuedPassword"/>.
/// </remarks>
/// <param name="Email">Their e-mail address, or null.</param>
/// <param name="Invite">Whether they are mailed a link to choose their own password, in place of one that is issued here — ADR-400.</param>
internal sealed record MemberRequest(
    string? Name, string? DisplayName, string? Role, string? UserType, Guid? Provider = null, string? Username = null,
    string? Email = null, bool Invite = false);

/// <summary>A role to hold, or null to hold none.</summary>
internal sealed record MemberRoleRequest(string? Role);

/// <summary>What a caller sends to change a member's ceiling.</summary>
/// <param name="UserType">The type they should hold.</param>
internal sealed record MemberUserTypeRequest(string? UserType);

/// <summary>What one operation on a service with no layers may spend.</summary>
/// <param name="DeadlineSeconds">
/// The cut-off in seconds, or null for the configured default. <b>Null is a value here, not an
/// omission</b> — it is how an administrator asks for the server's default back without typing a
/// copy of it that stops tracking the setting.
/// </param>
/// <param name="PreflightPairs">
/// The pre-flight threshold in candidate segment pairs, zero meaning none, or null for the
/// configured default.
/// </param>
/// <param name="WaitSeconds">
/// How long a request may queue for a free worker, or null for the configured default. <b>A
/// separate budget from the deadline</b>, which is ArcGIS Server Manager's Pooling page's split and
/// the one this server was missing: a deployment can accept long work and still refuse to hold a
/// connection behind somebody else's.
/// </param>
/// <param name="IdleSeconds">
/// How long a worker may sit unused before it is reclaimed — <b>zero meaning never</b>, which is
/// what this pool did before — or null for the configured default.
/// </param>

internal sealed record SystemLimitsRequest(
    int? DeadlineSeconds,
    long? PreflightPairs,
    int? WaitSeconds,
    int? IdleSeconds);

/// <summary>
/// The administrative surface (ADR-017).
/// </summary>
/// <remarks>
/// <para>
/// <b>A separate prefix, versioned separately</b> (§5a), because the admin
/// surface will change far faster than the data APIs.
/// </para>
/// <para>
/// <b>Every mutating call is audited</b> (§5d), including the ones that fail.
/// A register of successful actions answers <em>who did this</em> and cannot
/// answer <em>who tried</em>, and during an incident the second is the question.
/// </para>
/// <para>
/// <b>What is deliberately not here yet</b>, so the gap is visible rather than
/// assumed: §5b's rule that long operations return <c>202</c> and a job id. The
/// job system (ADR-011) is not built, and every operation below completes in one
/// round trip, so returning a job identifier would mean inventing a job resource
/// that is already finished. When registration grows a schema crawl, this
/// becomes wrong and §5b applies.
/// </para>
/// </remarks>
internal static partial class AdminEndpoints
{
    /// <summary>
    /// Every URL prefix that serves somebody's data, and therefore must be governed.
    /// </summary>
    /// <remarks>
    /// <b>One list, read by the audit and by the test that checks the audit.</b> It
    /// used to be a predicate here and a separate array of family names in
    /// <c>ServiceFolderConformanceTests</c>, so adding a surface meant editing two
    /// places — and the second was the one nobody edited. That is how WMS, MapServer
    /// and OGC API Features went unaudited while <c>/admin/routes</c> reported
    /// <em>ungoverned: 0</em>, which is
    /// [D-119](../../docs/architecture-debt.md)'s own defect recurring on the surfaces
    /// built after it closed.
    /// </remarks>
    public static readonly string[] Served =
    [
        "/rest/services",
        "/wfs",
        "/wms",
        "/ogc/features",

        // ADR-097. `/wmts` would match `/wms` as a plain prefix already; it is named so the list says what
        // it covers rather than covering it by accident.
        "/ogc/tiles",
        "/wmts",

        // ADR-170.
        "/wcs",
    ];

    /// <summary>Maps the admin surface.</summary>
    public static void MapAdmin(this WebApplication app)
    {
        ArgumentNullException.ThrowIfNull(app);

        // <b>The endpoint an Esri client probes before it will believe this is a
        // server.</b> ArcGIS Pro's *New ArcGIS Server* connection never touches
        // `/rest`: it asks `GET /admin/generateToken?f=json` and posts a SOAP body
        // to `/services`, and decides from those. Both answered 404, so the
        // connection could not be created and the REST surface behind it was never
        // reached. Found by pointing a real Pro at this server and reading the log
        // (Q-126).
        //
        // <b>Anonymous, deliberately, and it is the one route under /admin that
        // is.</b> A token endpoint that required a token would be a lock with its
        // key inside. The credential check is the same LoginService every other
        // door uses, so the throttle and the audit record are shared rather than
        // reimplemented — what differs is only the error shape, which the admin
        // API spells differently from the REST one.
        app.MapGet("/admin/generateToken", AdminTokenAsync);
        app.MapPost("/admin/generateToken", AdminTokenAsync);

        app.MapGet("/admin/health", HealthAsync);
        app.MapPost("/admin/datasources/test", TestDataSourceAsync);
        app.MapPost("/admin/datasources/databases", ListDatabasesAsync);
        app.MapPost("/admin/datasources", RegisterDataSourceAsync);
        app.MapGet("/admin/datasources", ListDataSourcesAsync);

        // <b>The one field a deployment is certain to have to change, and there was no way to.</b>
        // Owner, 2026-08-19: *"registered db path'ini güncelleyemiyorum sanırım"* — a moved host, a new
        // port or a rotated password meant registering a second source and republishing every layer.
        app.MapGet("/admin/datasources/{id:guid}/connection", ReadDataSourceConnectionAsync);
        app.MapPut("/admin/datasources/{id:guid}", UpdateDataSourceAsync);
        app.MapDelete("/admin/datasources/{id:guid}", RemoveDataSourceAsync);
        app.MapGet("/admin/datasources/{id:guid}/capability", CapabilityAsync);
        app.MapGet("/admin/datasources/{id:guid}/drift", DriftAsync);

        /*
          <b>ADR-059: the fifth of ADR-007 §4.8's five bullets, and the one never built.</b> A
          held connection blocks a DBA's `ALTER TABLE`, and on PostgreSQL the waiting DDL queues
          every request behind it — D-08 measured a 296 ms read holding its connection for 30.30 s
          that way. Quiescing closes this worker's pool for one source and refuses its requests
          until a deadline it sets itself.
        */
        app.MapPost("/admin/datasources/{id:guid}/quiesce", QuiesceAsync);
        app.MapDelete("/admin/datasources/{id:guid}/quiesce", ResumeAsync);
        app.MapPost("/admin/layers", PublishAsync);
        app.MapPost("/admin/publish", PublishCompositionAsync);

        // <b>Drawn before it exists, by owner decision 2026-09-06</b> — *"db'den okuduğunu
        // direkt çizebilen bir yapı olmalı"*. A POST because the composition is the body and it
        // is not a resource; nothing is written and nothing is remembered.
        app.MapPost("/admin/publish/preview", PreviewCompositionAsync);

        // <b>Where each layer is, so the screen can move a map to one.</b> Owner instruction
        // 2026-09-06 — *sağ clickte zoom to layer yapabilmeliyim*.
        app.MapPost("/admin/publish/extent", CompositionExtentAsync);

        // <b>ADR-057 §5e: the name is checked where it is typed, not where it is pressed.</b> A
        // GET because it asks a question and changes nothing, and one request per name rather
        // than a listing the browser filters — condition 1 is about which of those two this is.
        app.MapGet("/admin/publish/name", PublishNameAsync);

        // <b>Whether this server can serve in a reference the operator typed.</b> The Publish
        // screen offered three codes and nothing else; any EPSG code is now typeable, and a
        // control that accepts a code the server cannot project to is ADR-034's prohibition
        // wearing an input box.
        app.MapGet("/admin/references/{srid:int}", ReferenceKnownAsync);

        // <b>Every reference this server can serve in, searchable — owner instruction,
        // 2026-09-07:</b> *"tanımlı tüm srid leri gösterebilir miyiz."* The screen carried five
        // by name in a constant and could say nothing about the other six thousand.
        app.MapGet("/admin/references", SearchReferencesAsync);
        app.MapGet("/admin/layers", ListLayersAsync);
        app.MapGet("/admin/layers/{name}", GetLayerAsync);

        // <b>What this caller owns, and what is shared with them — ADR-034 §5f.</b> The
        // listing above needs `admin:viewAllContent`, so a publisher asking for their own
        // layers is refused: it is an administrator's view of everybody's content. Studio
        // cannot be built on it. This answers the other question, for whoever is asking,
        // with no privilege beyond being signed in.
        app.MapGet("/content/layers", ListMyContentAsync);
        app.MapGet("/content/analysis-tools", HostedTaskEndpoints.ListForStudioAsync);
        app.MapGet("/content/items", ListContentItemsAsync);
        MapWebMaps(app);         // ADR-079 — AdminEndpoints.WebMaps.cs
        MapDocuments(app);       // ADR-188 — AdminEndpoints.Documents.cs
        MapServiceAccounts(app); // ADR-200 — AdminEndpoints.ServiceAccounts.cs
        MapItemAnnotations(app); // ADR-202 — AdminEndpoints.ItemAnnotations.cs
        MapRecycleBin(app);      // ADR-203 — AdminEndpoints.RecycleBin.cs

        // <b>ADR-037's surface, and it is a read only.</b> A job is created by the act that needs one —
        // an upload, a seed — and never by asking for one, so there is no POST here. Cancelling is
        // absent *here* because stopping a worker mid-write needs a decision about what it leaves
        // behind, and offering the control before making that decision is how a half-written table
        // gets created. **A tile seed is the one kind where the decision is taken** (ADR-093 §5.4: what
        // it leaves is cached tiles), and it is cancelled where it is started, under the service —
        // `AdminEndpoints.TileSeed.cs` — so the control sits beside the only kind it applies to.
        app.MapGet("/admin/jobs", ListJobsAsync);
        app.MapGet("/admin/jobs/{id:guid}", DescribeJobAsync);
        app.MapPut("/admin/layers/{name}/sharing", SetSharingAsync);
        app.MapPut("/admin/layers/{name}/cache", SetCacheLifetimeAsync);
        app.MapPut("/admin/layers/{name}/time-field", SetTimeFieldAsync);
        MapFieldOverrides(app);  // ADR-063 — AdminEndpoints.FieldOverrides.cs
        ContingentValueEndpoints.MapAdmin(app);  // ADR-312 — ContingentValueEndpoints.cs
        OrientedImagery.OrientedImageryEndpoints.MapAdmin(app);  // ADR-374
        MapViews(app);           // ADR-113 — AdminEndpoints.Views.cs
        MapContentFolders(app);  // ADR-114 — AdminEndpoints.ContentFolders.cs
        MapVisibleRange(app);    // ADR-070 — AdminEndpoints.VisibleRange.cs
        MapServerSettings(app);  // ADR-084 — AdminEndpoints.Settings.cs
        MapSharedDomains(app);   // ADR-087 — AdminEndpoints.Domains.cs
        MapMemberProfiles(app);  // profiles, photos, member categories — AdminEndpoints.MemberProfiles.cs
        MapIdentityProviders(app); // ADR-088 — AdminEndpoints.IdentityProviders.cs
        MapClientCertificateAuthorities(app); // D-486 — AdminEndpoints.ClientCertificateAuthorities.cs
        MapThumbnails(app);      // ADR-071 — AdminEndpoints.Thumbnails.cs
        MapHistory(app);         // ADR-078 — AdminEndpoints.History.cs
        MapAttachments(app);     // ADR-207 — AdminEndpoints.Attachments.cs
        MapPublisherAddress(app); // ADR-299 — AdminEndpoints.PublisherAddress.cs
        MapSprite(app);          // ADR-092 — AdminEndpoints.Sprite.cs
        MapPinning(app);         // ADR-218 — AdminEndpoints.Pinning.cs
        MapStyles(app);          // ADR-094 — AdminEndpoints.Styles.cs
        MapTileSeed(app);        // ADR-093 — AdminEndpoints.TileSeed.cs
        MapTileExport(app);      // ADR-098 — AdminEndpoints.TileExport.cs
        MapTilingScheme(app);    // ADR-096 — AdminEndpoints.TilingScheme.cs
        app.MapPost("/admin/layers/{name}/start", (HttpContext c, string name, IAdminCatalog a,
            PostgresLayerCatalog p, IAuditLog l, CancellationToken t) =>
            SetStatusAsync(c, name, ServiceStatus.Started, a, p, l, t));
        app.MapPost("/admin/layers/{name}/stop", (HttpContext c, string name, IAdminCatalog a,
            PostgresLayerCatalog p, IAuditLog l, CancellationToken t) =>
            SetStatusAsync(c, name, ServiceStatus.Stopped, a, p, l, t));
        app.MapDelete("/admin/layers/{name}", UnpublishAsync);
        app.MapPost("/admin/layers/{name}/refresh", RefreshAsync);

        // A service that is not a layer, shared the same way. Owner correction
        // 2026-08-15: "we might make all services public, private or
        // organization" — including the geometry service, which has no layer
        // and was therefore governed by nothing.
        // <b>Members, and until 2026-08-17 there were none to speak of.</b> A deployment had
        // exactly one account for ever: first-run setup made the administrator and nothing made a
        // second, so `admin:manageMembers` was a privilege with nothing behind it and Studio was a
        // surface with no possible occupant — D-56.
        app.MapGet("/admin/members", ListMembersAsync);
        app.MapPost("/admin/members", CreateMemberAsync);
        app.MapPut("/admin/members/{name}/role", SetMemberRoleAsync);
        app.MapPut("/admin/members/{name}/usertype", SetMemberUserTypeAsync);
        app.MapPut("/admin/members/{name}/password", SetMemberPasswordAsync);

        // <b>ADR-015 §6c, owner decision 2026-08-18.</b> A member who owns nothing is removed
        // outright; one who owns something is refused unless the request says what to do with it.
        // The holdings are readable on their own so the console can ask before it acts.
        app.MapGet("/admin/members/{name}/holdings", GetMemberHoldingsAsync);
        app.MapPost("/admin/members/{name}/transfer", TransferMemberContentAsync);
        app.MapDelete("/admin/members/{name}", RemoveMemberAsync);
        app.MapPost("/admin/members/{name}/disable", (HttpContext c, string name,
            IMemberDirectory d, IIdentityStore i, IAuditLog l, CancellationToken t) =>
            SetMemberDisabledAsync(c, name, true, d, i, l, t));
        app.MapPost("/admin/members/{name}/enable", (HttpContext c, string name,
            IMemberDirectory d, IIdentityStore i, IAuditLog l, CancellationToken t) =>
            SetMemberDisabledAsync(c, name, false, d, i, l, t));

        app.MapGet("/admin/services", ListSystemServicesAsync);
        app.MapPut("/admin/services/{name}/sharing", SetServiceSharingAsync);
        app.MapPut("/admin/services/{name}/description", SetServiceDescriptionAsync);
        app.MapPut("/admin/services/{name}/title", SetServiceTitleAsync);
        app.MapPut("/admin/services/{name}/credits", SetServiceCreditsAsync);
        app.MapGet("/admin/services/{name}/stewardship", GetStewardshipAsync);
        app.MapPut("/admin/services/{name}/ogc", SetOgcOffAsync);
        app.MapPut("/admin/services/{name}/ogc/terms", SetOgcTermsAsync);
        app.MapPut("/admin/services/{name}/ogc/inspire", SetOgcInspireAsync);
        app.MapPut("/admin/services/{name}/editing", SetEditingOfferedAsync);
        app.MapPut("/admin/services/{name}/protection", SetDeleteProtectedAsync);

        // Portal's Change owner for one item — an administrator's act (2026-10-01).
        app.MapPut("/admin/services/{name}/owner", ChangeServiceOwnerAsync);

        // ADR-111: an item's tags.
        app.MapPut("/admin/services/{name}/tags", SetServiceTagsAsync);
        app.MapPut("/content/webmaps/{id}/tags", SetWebMapTagsAsync);
        app.MapPut("/content/webmaps/{id}/owner", ChangeWebMapOwnerAsync);

        // <b>A system service can be stopped, since 2026-08-17.</b> The owner asked why the
        // geometry service had no start and no stop, and the answer was that nothing had given
        // it one — <c>system_service</c> carried sharing and nothing else. Two routes rather
        // than a PUT with a body, matching the layer pair, so an operator learns one shape.
        app.MapPost("/admin/services/{name}/start", (HttpContext c, string name, string? folder,
            PostgresSystemServices y, IAuditLog l, CancellationToken t) =>
            SetSystemStatusAsync(c, name, folder, ServiceStatus.Started, y, l, t));

        app.MapPost("/admin/services/{name}/stop", (HttpContext c, string name, string? folder,
            PostgresSystemServices y, IAuditLog l, CancellationToken t) =>
            SetSystemStatusAsync(c, name, folder, ServiceStatus.Stopped, y, l, t));

        // <b>The bounds, readable and writable.</b> The owner asked why they could not define the
        // timeout — *"iyi de neden yok. yani ben neden max timeout süresi tanımlayamıyorum?"* —
        // and the honest answer was that nobody had built it, not that it was hard. GET beside PUT
        // because ADR-031 condition 3 asks that configuration be readable through the same API
        // that writes it, and because a screen that cannot read the current value draws its
        // controls from nothing (which shipped once already).
        app.MapGet("/admin/services/{name}/limits", GetSystemLimitsAsync);
        app.MapPut("/admin/services/{name}/limits", SetSystemLimitsAsync);
        // <b>GET as well as PUT, and its absence was a shipped fault.</b> A screen
        // for narrowing what a service offers has to show what it offers now, and
        // there was no route that could say — so the console asked, got 405, and drew
        // its controls from nothing. ADR-031 condition 3 asks that configuration be
        // readable through the same API that writes it.
        app.MapGet("/admin/services/{name}/capabilities", GetServiceCapabilitiesAsync);
        app.MapPut("/admin/services/{name}/capabilities", SetServiceCapabilitiesAsync);
        app.MapPut("/admin/services/{name}/srid", SetServiceSridAsync);

        // <b>Roles, and the privilege that has had nothing behind it since it was written.</b>
        // ADR-035: `admin:manageRoles` existed, was granted to the administrator, and no endpoint
        // required it — D-56's complaint about `admin:manageMembers`, in the privilege this decision
        // is about. These four give it something to guard.
        app.MapGet("/admin/roles", ListRolesAsync);
        app.MapPost("/admin/roles", CreateRoleAsync);
        app.MapPut("/admin/roles/{name}/privileges", SetRolePrivilegesAsync);
        app.MapDelete("/admin/roles/{name}", DeleteRoleAsync);

        // <b>Groups — ADR-036, and they are Studio's by ADR-034 §6.</b> The paths sit under
        // `/admin` because that is where every administrative surface of this server lives; which
        // *screen* they belong to is the console's decision and it puts them in Studio.
        app.MapGet("/admin/groups", ListGroupsAsync);
        app.MapPost("/admin/groups", CreateGroupAsync);
        app.MapDelete("/admin/groups/{name}", DeleteGroupAsync);
        app.MapPut("/admin/groups/{name}/settings", SetGroupSettingsAsync);
        app.MapGet("/admin/groups/{name}", DescribeGroupAsync);
        // <b>Who could be added, for the picker.</b> Names only, and only to somebody who already
        // manages the group — the alternative was granting `admin:manageMembers` so a dropdown could
        // be filled, which is a large privilege for a small need.
        app.MapGet("/admin/groups/{name}/candidates", ListGroupCandidatesAsync);

        app.MapPut("/admin/groups/{name}/members/{member}", SetGroupMemberAsync);
        app.MapDelete("/admin/groups/{name}/members/{member}", RemoveGroupMemberAsync);

        // <b>Leaving, which is not the same act as being removed — owner decision 2026-08-25.</b>
        // Its own route because it is the caller's own membership and needs no privilege and no
        // standing in the group beyond being in it; folding it into the route above would mean
        // that route's *owner or manager* guard had an exception, and an authorisation check
        // with an exception is the one that gets read wrong.
        app.MapDelete("/admin/groups/{name}/membership", LeaveGroupAsync);

        // <b>Joining, the other half — ADR-256.</b> A group whose join policy is *they add themselves* had no act by
        // which anybody could; the portal's community/groups/{id}/join and this route are the same act.
        app.MapPut("/admin/groups/{name}/membership", JoinGroupAsync);
        app.MapPut("/admin/groups/{name}/items/{service}", ShareWithGroupAsync);
        app.MapDelete("/admin/groups/{name}/items/{service}", UnshareFromGroupAsync);

        // ADR-079 condition 4: a web map goes into a group too.
        app.MapPut("/admin/groups/{name}/maps/{id}", ShareMapWithGroupAsync);
        app.MapDelete("/admin/groups/{name}/maps/{id}", UnshareMapFromGroupAsync);

        // Group layers. Owner request 2026-08-15: "enable group layers also."
        app.MapGet("/admin/routes", ListRoutesAsync);

        // <b>Listing and deleting a feature service, added 2026-08-17 — D-48.</b> A
        // service could be created and never removed, and worse, never seen: publishing
        // creates one implicitly and unpublishing the last layer leaves it behind, while
        // /admin/layers lists layers and /admin/services lists the system services,
        // which are a different table. So the ordinary residue of a day's work was
        // invisible, and the missing delete had nothing to be missing from.
        // <b>Folders, added 2026-08-17 — owner request.</b> *"örneğin turkiye folderi"*, and
        // then, from their reference's folder list: *"hosted da bir folder."* Both need a
        // folder to be a thing you can list and make, rather than a string that exists only
        // while something is in it.
        app.MapGet("/admin/folders", ListFoldersAsync);
        app.MapPost("/admin/folders", CreateFolderAsync);
        app.MapDelete("/admin/folders/{name}", DeleteFolderAsync);

        app.MapGet("/admin/featureservices", ListServicesAsync);
        app.MapPost("/admin/featureservices", CreateServiceAsync);
        app.MapDelete("/admin/featureservices/{name}", DeleteServiceAsync);

        // D-54: the empty containers a publish-and-unpublish cycle leaves behind. A
        // sweep an operator asks for, because nothing records which services were
        // created deliberately.
        app.MapGet("/admin/featureservices/empty", ListEmptyServicesAsync);
        app.MapPost("/admin/featureservices/sweep", SweepEmptyServicesAsync);
        app.MapPost("/admin/services/{name}/groups", CreateGroupLayerAsync);
        app.MapDelete("/admin/services/{name}/groups/{index:int}", DeleteGroupLayerAsync);

        // <b>The style, which is the one thing about a map this server cannot
        // guess.</b> ADR-028. GET is here rather than only on the public
        // resource so that an author can read back exactly what they stored,
        // including a null meaning "still the generated one".
        app.MapGet("/admin/services/{name}/style", GetStyleAsync);
        app.MapPut("/admin/services/{name}/style", SetStyleAsync);
        app.MapDelete("/admin/services/{name}/style", DeleteStyleAsync);

        // <b>Symbology is per layer, and the style above stays per service.</b>
        // ADR-033 §5d: a style names source layers and orders them, which is a
        // service-level fact; a symbol is a fact about one layer's features. Both
        // exist, and when a service style is stored it wins for the tile face.
        app.MapGet("/admin/layers/{name}/symbology", GetSymbologyAsync);
        app.MapPut("/admin/layers/{name}/symbology", SetSymbologyAsync);
        app.MapDelete("/admin/layers/{name}/symbology", DeleteSymbologyAsync);

        // <b>What a change will look like, before it is kept.</b> The symbology editor
        // could show swatches and a JSON document and never the map, which is the one
        // thing somebody choosing a colour is actually choosing. This draws the layer
        // with a candidate document through the same renderer, the same frame and the
        // same record ceiling the thumbnail uses — a preview drawn by a second path
        // would be a picture of the second path.
        app.MapPost("/admin/layers/{name}/symbology/preview", PreviewSymbologyAsync);

        // <b>ADR-052 §3.13, the console's door onto the same classifier.</b> The ArcGIS
        // operation lives at `/rest/.../generateRenderer` and answers with a `drawingInfo`,
        // which is the face a client wants; the editor holds CIM, and asking it to convert
        // would put a second reading of Esri's vocabulary in JavaScript. One implementation,
        // two doors, and this one hands back exactly what the form fills itself from.
        app.MapGet("/admin/layers/{name}/classify", ClassifyAsync);
    }

    /// <summary>
    /// Every route, and what governs who may reach it.
    /// </summary>
    /// <remarks>
    /// <para>
    /// <b>D-28, and it exists because an absence has nothing for a reviewer to
    /// look at.</b> The geometry service answered anonymously from the day it
    /// shipped, and no amount of reading the sharing code would have found it —
    /// the sharing code was correct. What was missing was a place for something
    /// that is not content. This turns "is anything ungoverned?" from a question
    /// somebody has to think of into a list they can read, and a test can assert
    /// is empty.
    /// </para>
    /// <para>
    /// <b>Administrative, because it enumerates every route including the ones
    /// a caller may not reach.</b> That is the opposite of what the directory
    /// does, and the reason it is not on the directory.
    /// </para>
    /// </remarks>
    private static async Task ListRoutesAsync(
        HttpContext context,
        EndpointDataSource endpoints,
        HostSettings settings,
        CancellationToken cancellation)
    {
        if (!await Authorize.RequireAsync(context, Privilege.AdminManageServer).ConfigureAwait(false))
        {
            return;
        }

        List<object> routes = [];

        foreach (Endpoint endpoint in endpoints.Endpoints)
        {
            if (endpoint is not RouteEndpoint route)
            {
                continue;
            }

            string pattern = route.RoutePattern.RawText ?? string.Empty;

            // Only the data surface. /admin is governed by privileges, which is
            // a different mechanism with its own tests, and /healthz is
            // deliberately open.
            //
            // <b>The data surface stopped being one prefix on 2026-08-19.</b> WFS
            // (ADR-039) serves features from outside /rest/services, and this
            // filter did not know that — so `/wfs` carried its markers and nothing
            // read them, and the endpoint reported *0 ungoverned* about a surface
            // it was not looking at. That is worse than no check: it is the
            // reassurance without the audit, which is the exact failure
            // `SharingGoverned`'s own remark warns about. Found by asking the
            // running server which routes it had audited.
            if (!Data(pattern))
            {
                continue;
            }

            SharingGoverned? governed = endpoint.Metadata.GetMetadata<SharingGoverned>();

            routes.Add(new
            {
                pattern = pattern.StartsWith('/') ? pattern : "/" + pattern,
                methods = endpoint.Metadata.GetMetadata<HttpMethodMetadata>()?.HttpMethods
                    ?? (IReadOnlyList<string>)["*"],
                governed = governed is not null,
                by = governed?.Source,
            });
        }

        await Results.Json(new
        {
            routes = routes.OrderBy(r => r.GetType().GetProperty("pattern")!.GetValue(r) as string,
                StringComparer.Ordinal),

            // Stated rather than left for the reader to count. A non-zero number
            // here is ADR-018 condition 5 failing.
            ungoverned = routes.Count(r =>
                !(bool)r.GetType().GetProperty("governed")!.GetValue(r)!),

            // <b>What this audit looked at, said out loud.</b> A reader could see
            // *ungoverned: 0* and not what the zero was about — and on 2026-08-20 it
            // was about a set that excluded three whole protocol surfaces. An audit
            // that does not publish its own scope cannot be checked against the
            // server it audits. [D-119](../../docs/architecture-debt.md).
            filteredOn = Served,

            // <b>Who may read this server from a web page — ADR-072, owner decision on Q-151.</b>
            // It belongs beside the governance audit rather than on a screen of its own: both
            // answer *what can reach this data and by what rule*, and the cross-origin policy was
            // the half an administrator could not see at all. Reported, never set: the setting is
            // a deployment's, made where the deployment is configured.
            crossOrigin = CrossOriginReads.Of(settings).Describe(),
        }).ExecuteAsync(context).ConfigureAwait(false);

        // <b>Every prefix that serves somebody's data.</b> Adding a protocol
        // surface means adding it here, and the conformance suite asserts that
        // each named family actually appears — so a surface forgotten here shows
        // up as a missing family rather than as silence.
        //
        // <b>That safety net did not fire, and the reason is worth keeping.</b>
        // [D-119](../../docs/architecture-debt.md) closed on 2026-08-19 saying
        // exactly the sentence above, and then WMS, MapServer and OGC API Features
        // were built without being added here — so `/admin/routes` went on reporting
        // *ungoverned: 0* about a set that excluded eight routes, which is D-119's own
        // defect with more surfaces behind it. The net could not catch it because the
        // suite's family list named only the surfaces that already existed. **A list
        // that has to be edited twice for one surface gets edited once.**
        static bool Data(string pattern)
        {
            string path = pattern.StartsWith('/') ? pattern : "/" + pattern;

            foreach (string prefix in Served)
            {
                if (path.StartsWith(prefix, StringComparison.OrdinalIgnoreCase))
                {
                    return true;
                }
            }

            return false;
        }
    }

    /// <summary>
    /// The layers this caller may see, and which of them are theirs.
    /// </summary>
    /// <remarks>
    /// <para>
    /// <b>No privilege beyond being signed in, and that is the point.</b> Everything else on
    /// this surface asks for one; this asks *who are you* and answers accordingly. A reader
    /// with no content of their own gets the public and organisation-shared layers, which is
    /// exactly what they can already reach through the services directory — so this discloses
    /// nothing new. It reshapes what the directory says into what a content screen needs.
    /// </para>
    /// <para>
    /// <b>Mine and shared-with-me are reported apart</b>, because a publisher acts differently
    /// on each: one they may restyle and unpublish, the other they may only look at. Returning
    /// one flat list and letting the browser guess from an owner name is how a UI ends up
    /// offering a delete that will be refused.
    /// </para>
    /// <para>
    /// <b>The same evaluator the serving path uses</b> — <see cref="LayerAccess"/> — rather
    /// than a second reading of the sharing rules. ADR-018's refusal is deliberately identical
    /// for absent and not-shared, and a listing that computed visibility its own way would
    /// eventually disagree with the endpoint that enforces it. That disagreement is
    /// [D-45](../../docs/architecture-debt.md) in a different shape: two documents, one
    /// question, and a client that cannot act on either.
    /// </para>
    /// </remarks>
    /// <summary>
    /// Everything this caller may see, as items, with why they may see each one.
    /// </summary>
    /// <remarks>
    /// <para>
    /// <b>Asked for by the owner, 2026-08-18:</b> *"content can be my own, from my groups, or shared in
    /// organization. I think we need a public section as well to get publicly shared items."* Four
    /// sections, and the interesting part is that **they are not four queries**. <see
    /// cref="LayerAccess.Evaluate"/> already returns exactly this as its <c>Reason</c> — Owner, Group,
    /// Organization, Public — because ADR-018 condition 3 wanted an auditable answer to *why could they
    /// see this* rather than a boolean. The console has been receiving that value on every row of
    /// <c>/content/layers</c> since it was written and throwing it into two buckets called <c>mine</c>
    /// and <c>shared</c>.
    /// </para>
    /// <para>
    /// <b>Items are services, where <c>/content/layers</c> returns layers.</b> A service is the thing
    /// that is shared, owned, named in a directory and drawable; a layer is a member of one. The old
    /// listing is per layer because it was written to feed a map, and it stays for that — this is not a
    /// rename of it. A screen that lets somebody *choose* something to share has to offer the unit
    /// sharing operates on, which is the defect this endpoint exists to fix: the group page offered a
    /// list of qualified service names in a select box, and the owner pointed out that at their scale —
    /// 512 items — a list of names is not something a person can choose from.
    /// </para>
    /// <para>
    /// <b>The whole set, unpaged, and that is a decision with a stated limit.</b> The scale target is
    /// 100–1,000 services (§60), the evaluation is per service in memory because sharing depends on
    /// group membership, and paging in SQL would mean paging *before* the filter that decides
    /// visibility — which cannot produce a correct page count. So the caller receives everything it may
    /// see, with per-scope counts, and pages in the client. **What makes this honest rather than lazy is
    /// that it is measured when it stops being true**: the catalogue read has already been the cost once
    /// in this repository, and the repair was to stop reading every service to answer about one.
    /// </para>
    /// <para>
    /// <b><see cref="LayerAccess.Reason.AdministrativeOverride"/> is reported as its own scope and not
    /// folded into any other.</b> An administrator reading somebody else's private service is
    /// legitimate and must be distinguishable — ADR-018 condition 3 — and a listing that quietly mixed
    /// it into *organization* would be the console misreporting the sharing model to the one person who
    /// can change it.
    /// </para>
    /// </remarks>
    /// <summary>
    /// Jobs this caller may see, newest first.
    /// </summary>
    /// <remarks>
    /// <b>Their own, or everybody's for an administrator</b> — the same two axes every other listing
    /// here uses. `?running=true` narrows to what is queued or running, which is the question a screen
    /// asks when it is deciding whether to keep polling, and `?mine=true` narrows an administrator's to their own.
    /// </remarks>
    private static async Task ListJobsAsync(
        HttpContext context, IJobStore jobs, CancellationToken cancellation)
    {
        RequestPrincipal current = context.Features.Get<RequestPrincipal>()!;

        if (current.Principal.IsAnonymous)
        {
            await Refuse(context, 401, "A job belongs to somebody, so this needs to know who you are.")
                .ConfigureAwait(false);
            return;
        }

        // `?mine=true` narrows an administrator's listing to their own jobs: the question Studio asks when it looks for a
        // run of the reader's own to follow again after a reload (D-524), which another member's run must not answer.
        bool all = current.Authorization.Allows(Privilege.AdminManageAllContent) && context.Request.Query["mine"] != "true";
        bool running = context.Request.Query["running"] == "true";

        IReadOnlyList<JobRecord> found = await jobs
            .ListAsync(current.Principal.Id, all, running, cancellation).ConfigureAwait(false);

        await Results.Json(new
        {
            jobs = found.Select(Wire),
            listing = all ? "every job on the server" : "your jobs",
        }).ExecuteAsync(context).ConfigureAwait(false);
    }

    /// <summary>
    /// One job.
    /// </summary>
    /// <remarks>
    /// <b>404 for somebody else's, not 403.</b> ADR-018's reasoning about private content applied to an
    /// id: a 403 confirms the job exists, which turns this into a way to learn what other people are
    /// doing. The store puts the ownership test in its `where` clause so the two cases are one answer.
    /// </remarks>
    private static async Task DescribeJobAsync(
        HttpContext context, Guid id, IJobStore jobs, CancellationToken cancellation)
    {
        RequestPrincipal current = context.Features.Get<RequestPrincipal>()!;

        if (current.Principal.IsAnonymous)
        {
            await Refuse(context, 401, "A job belongs to somebody, so this needs to know who you are.")
                .ConfigureAwait(false);
            return;
        }

        bool all = current.Authorization.Allows(Privilege.AdminManageAllContent);

        JobRecord? found = await jobs
            .FindAsync(id, current.Principal.Id, all, cancellation).ConfigureAwait(false);

        if (found is null)
        {
            await Refuse(context, 404, $"No job '{id}'.").ConfigureAwait(false);
            return;
        }

        await Results.Json(Wire(found)).ExecuteAsync(context).ConfigureAwait(false);
    }

    /// <summary>One job on the wire.</summary>
    /// <remarks>
    /// <b>`detail` is passed through as a string rather than re-parsed.</b> It is JSON the worker or the
    /// endpoint wrote and nothing here reads inside it; parsing it to re-serialise it would be two
    /// chances to change what it says and no chance to improve it.
    /// </remarks>
    private static object Wire(JobRecord job) => new
    {
        id = job.Id,
        kind = job.Kind switch
        {
            JobKind.GeodatabaseInspect => "geodatabase.inspect",
            JobKind.GeodatabaseImport => "geodatabase.import",
            JobKind.TileSeed => "tile.seed",
            JobKind.TileExport => "tile.export",
            JobKind.FeatureExport => "feature.export",
            JobKind.Analysis => "analysis.run",
            JobKind.Tool => "tool.run",
            JobKind.GroupPackage => "group.package",
            JobKind.Notebook => "notebook.run",
            _ => "unknown",
        },
        status = job.Status.ToString().ToLowerInvariant(),
        progress = job.Progress,
        subject = job.Subject,
        detail = job.Detail,
        failure = job.Failure,
        created = job.Created,
        started = job.Started,
        finished = job.Finished,

        // <b>Which program took it, D-96.</b> A job that failed used to name only what went
        // wrong; when the worker was one nobody remembered starting, that was a traceback about
        // a field this server does not send and forty minutes of looking. Null while queued.
        claimedBy = job.ClaimedBy,

        // The request shape it was written in. A worker claims only what it speaks, so a job
        // sitting queued while workers run is a question this answers.
        protocol = job.Protocol,
    };

    private static async Task ListContentItemsAsync(
        HttpContext context,
        IAdminCatalog catalog,
        PostgresLayerCatalog layers,
        IGroupDirectory groups,
        IAuditLog audit,
        CancellationToken cancellation)
    {
        RequestPrincipal current = context.Features.Get<RequestPrincipal>()!;

        if (current.Principal.IsAnonymous)
        {
            await Refuse(context, 401,
                "This lists the content you can see, so it needs to know who you are. Sign in at "
                + "/rest/auth/login. What is public is in the services directory at /rest/services, "
                + "which needs no credential.").ConfigureAwait(false);
            return;
        }

        // <b>Two listings joined on the qualified name, because neither alone can answer this.</b>
        // `layers.ListServicesAsync` carries `SharedWith` — the groups a service is shared with, which
        // the evaluator needs — and `catalog.ListServicesAsync` carries the owner's *name*, the cover
        // to draw and the two dates. Joining them here beats widening either: one is the runtime's view
        // of what is served and the other is the administrative view of what exists.
        // <b>Every kind, because a coverage is content.</b> `ListServicesAsync` answers *what
        // can a face serve* and keeps image services out — right for the faces, wrong here,
        // and wrong invisibly: a raster somebody published was missing from their own content
        // with no error and nothing on the screen to ask about. Three of them on the owner's
        // own server the day it was found.
        IReadOnlyList<PublishedService> served =
            await layers.ListEveryKindAsync(cancellation).ConfigureAwait(false);

        IReadOnlyList<AdminService> known =
            await catalog.ListServicesAsync(cancellation).ConfigureAwait(false);

        Dictionary<string, AdminService> byName = new(StringComparer.OrdinalIgnoreCase);

        foreach (AdminService one in known)
        {
            byName[one.Qualified] = one;
        }

        // Which groups this caller is in, so a `group`-scoped service can say *which* group put it
        // here — the fact that makes the scope actionable rather than just a label.
        Dictionary<string, string> groupTitles = new(StringComparer.OrdinalIgnoreCase);
        Dictionary<Guid, string> groupNames = [];
        Dictionary<Guid, string> groupKeys = [];

        foreach (GroupSummary g in await groups
            .ListAsync(current.Principal.Id, false, cancellation).ConfigureAwait(false))
        {
            groupTitles[g.Name] = g.Title ?? g.Name;
            groupNames[g.Id] = g.Title ?? g.Name;

            // <b>The key as well as the title, because the two are used for different things.</b> A
            // title is what a reader sees; the *name* is what `/admin/groups/{name}/items/{service}`
            // takes, and the Share dialog has to be able to unshare what it lists (§5l).
            groupKeys[g.Id] = g.Name;
        }

        List<object> items = [];
        List<string> overridden = [];
        SortedSet<string> folders = new(StringComparer.OrdinalIgnoreCase);
        Dictionary<string, int> counts = new(StringComparer.Ordinal)
        {
            ["mine"] = 0,
            ["group"] = 0,
            ["organization"] = 0,
            ["public"] = 0,
            ["administrative"] = 0,
        };

        // An image service's portal item belongs to its coverage (ADR-267 condition 1): its item page addresses it by its
        // service address, as before, and the item panel by this id.
        Dictionary<Guid, string> imageItems = context.RequestServices.GetService(typeof(ICoverageCatalog)) is ICoverageCatalog coverages
            ? (await coverages.ListAsync(cancellation).ConfigureAwait(false))
                .GroupBy(c => c.ServiceId).ToDictionary(g => g.Key, g => PortalEndpoints.CoverageItemId(g.First()))
            : [];

        foreach (PublishedService service in served)
        {
            LayerAccess.Reason reason = LayerAccess.Evaluate(
                service.Sharing, service.Owner, current.Principal, current.Authorization,
                service.SharedWith);

            if (!reason.IsAllowed())
            {
                continue;
            }

            // <b>Ownership first, and the evaluator deliberately does not do it that way.</b>
            // `Evaluate` checks `Public` before `Owner` because it answers *why are you allowed* and
            // the cheapest sufficient reason is the right answer to that question — a public service is
            // readable whoever asks. **A content scope answers a different question**: *whose is this,
            // and how did it reach me.* Using the reason as the label put ten of this server's eleven
            // services under *public* for the person who owns them, so *My content* would have shown
            // one item to an operator who published all eleven. Measured before it reached a screen.
            //
            // Recorded rather than fixed in `Evaluate`: changing that order would make an audit line
            // say *they read it because they own it* where *because it is public to everybody* is the
            // stronger and more useful fact.
            bool owned = service.Owner is { } who && who == current.Principal.Id;

            string scope = owned
                ? "mine"
                : reason switch
                {
                    LayerAccess.Reason.Group => "group",
                    LayerAccess.Reason.Organization => "organization",
                    LayerAccess.Reason.Public => "public",
                    LayerAccess.Reason.AdministrativeOverride => "administrative",

                    // enum-default-is-deliberate: an unrecognised allowed reason that is not ownership
                    // is reported as the narrowest scope rather than the widest, for the reason
                    // `ReadVisibility` gives — a scope this build does not understand must not read as
                    // *public*.
                    _ => "organization",
                };

            counts[scope]++;
            folders.Add(service.Folder ?? string.Empty);

            if (scope == "administrative")
            {
                overridden.Add(service.QualifiedName);
            }

            byName.TryGetValue(service.QualifiedName, out AdminService admin);

            items.Add(new
            {
                name = service.QualifiedName,

                // <b>The portal's item id — ADR-196.</b> Studio's item page is addressed by it, as Portal's
                // `item.html?id=` is, so a link survives a rename or a move between folders. An image service's
                // item is its coverage's, which this listing does not hold; it keeps its service address.
                itemId = string.Equals(service.Kind, "ImageServer", StringComparison.OrdinalIgnoreCase)
                    ? null
                    : PortalEndpoints.ItemIdOf(service,
                        string.Equals(service.Kind, "VectorTileServer", StringComparison.OrdinalIgnoreCase)
                            ? "VectorTileServer" : "FeatureServer"),
                imageItemId = imageItems.GetValueOrDefault(service.Id),
                bare = service.Name,
                // ADR-260: what a person calls it; the name stays its address.
                title = service.Title,
                folder = service.Folder,
                kind = service.Kind,
                description = service.Description,
                // Its credits, which the item page shows and edits with the description.
                credits = service.CopyrightText,
                tags = service.Tags,

                // ADR-113: whether it is a view, and whether it has any.
                isView = service.ViewOf is not null,
                hasViews = service.HasViews,

                // ADR-114: the owner's content folder it is in, or null for the root.
                contentFolder = service.ContentFolder,

                // ADR-135: the requests it has answered, so its owner sees what is used and what is not.
                usage = (context.RequestServices.GetService(typeof(ServiceUsageCounter)) as ServiceUsageCounter)?.Of(service.Id) is { } used
                    ? new
                    {
                        requests30 = used.Last30,
                        requests7 = used.Last7,
                        requests = used.Total,
                        lastUsed = used.LastDay?.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture),
                    }
                    : null,
                owner = admin.OwnerName,
                sharing = PostgresSharing(service.Sharing),
                status = Wire(service.Status),
                layers = service.Layers.Count,

                // ADR-213: its tables, apart from its layers.
                tables = service.Tables.Count,
                scope,

                // ADR-075, D-271: whether this caller may change the item — share it, restyle it.
                manages = LayerAccess.MayManage(service.Owner, current.Principal, current.Authorization),

                // ADR-106 §5.5: whether this caller may export its data — Studio's *Export data*: its owner and
                // administrators always, another signed-in reader where the owner chose Extract. Said here since
                // 2026-11-03 rather than as `Extract` in the ArcGIS capabilities, which ArcGIS clients read as
                // createReplica's, which this server answers only to editors of a sync-enabled hosted service (ADR-288; the ArcGIS veteran's review).
                exportsData = LayerAccess.MayManage(service.Owner, current.Principal, current.Authorization)
                    || (!current.Principal.IsAnonymous
                        && service.LayersAndTables.Any(l => l.CapabilityCeiling?.Contains("Extract") == true)),

                // <b>Which group, not just *a* group.</b> `Evaluate` iterates the item's groups
                // against the caller's and returns on the first hit, so the answer is in hand at the
                // moment of the decision and was being discarded — leaving a screen able to group rows
                // under *shared with a group you are in* and unable to say which one, which is the
                // weaker sentence and the less actionable one. Empty for every other scope.
                throughGroups = scope == "group"
                    ? service.SharedWith
                        .Where(g => current.Authorization.Groups.Contains(g))
                        .Select(g => groupNames.TryGetValue(g, out string? had) ? had : null)
                        .Where(n => n is not null)
                        .ToList()
                    : [],

                // <b>Every group it is shared with, and only for somebody who may change that.</b>
                // `throughGroups` above answers *how this reached you* and is empty for any other
                // scope, which is what the content sections need. The Share dialog needs a different
                // fact — [ADR-034](../../docs/adr/ADR-034-server-and-studio.md) §5l — and that fact is
                // more sensitive: the set of groups an item is in names other people's teams to
                // anybody who can see the item, including groups they are not in.
                //
                // <b>So it is the owner's answer, or an administrator's.</b> ADR-018's reasoning one
                // level down: a scope is public information about an item, and the set of groups is
                // information about the groups. Absent rather than empty for everybody else, so a
                // reader cannot tell *shared with nothing* from *not yours to know*.
                sharedWith = owned || current.Authorization.Allows(Privilege.AdminManageAllContent)
                    ? service.SharedWith
                        .Select(g => new
                        {
                            // <b>Null when the caller is not in it, which an owner can be.</b> An
                            // administrator may share somebody's item into a group its owner does not
                            // belong to; the owner then sees that it is shared and cannot name the
                            // group, which is the honest answer rather than an invented one.
                            name = groupKeys.TryGetValue(g, out string? keyed) ? keyed : null,
                            title = groupNames.TryGetValue(g, out string? titled)
                                ? titled
                                : "a group you are not in",
                        })
                        .ToList<object>()
                    : null,

                // <b>Why the caller may read it, beside whose it is.</b> The two differ for an owner's
                // public service — theirs, and readable by anybody — and both facts are worth showing:
                // one says which section it belongs in, the other says who else can see it.
                because = reason.ToString().ToLowerInvariant(),

                // <b>What to draw, and it is a layer because a service holds no geometry.</b> The same
                // `cover` the Services screen draws with, so a picker and a listing show the same
                // picture of the same thing rather than two idioms for one fact.
                cover = admin.Cover is null
                    ? null
                    : new
                    {
                        layer = admin.Cover.Value.Name,
                        index = admin.Cover.Value.LayerIndex,
                        url = $"/rest/services/{service.QualifiedName}"
                            + $"/FeatureServer/{admin.Cover.Value.LayerIndex}",
                    },

                // <b>Empty is said rather than left to be inferred from a null cover.</b> A service
                // with no layers has nothing to share into a group and nothing to draw; a picker that
                // offered it would offer a row whose thumbnail can only be hatching and whose add
                // achieves nothing. The listing keeps it — it is real, and its owner needs to see the
                // residue publishing leaves — and says which it is.
                //
                // <b>An image service has no layers and is not empty.</b> It has a raster, which is
                // the thing it is for; counting layers to decide would have called every coverage a
                // residue on the day they joined this listing. The question is *is there anything in
                // it*, and layers are only how a feature service answers that.
                empty = service.LayersAndTables.Count == 0
                    && !string.Equals(service.Kind, "ImageServer", StringComparison.Ordinal),

                updated = admin.Updated == default ? (DateTimeOffset?)null : admin.Updated,
                created = admin.Created == default ? (DateTimeOffset?)null : admin.Created,
            });
        }

        // <b>ADR-018 condition 3, and it was not being kept for a listing.</b> *"An administrator
        // reading a private layer is legitimate and must leave a record, or the sharing model is
        // decorative."* Every per-layer read audits; **the listings did not**, so an administrator
        // could enumerate every private service on the server and leave nothing behind. Found by a
        // design review asking whether the sentence a screen was about to show — *every one of these
        // reads is recorded against your name* — was true. It was not. It is now.
        //
        // <b>One row per listing, naming the count and the services.</b> Not one per item: a listing
        // is one act, and four hundred rows for one screen would make the log unreadable, which is the
        // way an audit trail actually dies.
        if (overridden.Count > 0)
        {
            await AuditAsync(
                context, audit, "content.override", null,
                Detail(new { count = overridden.Count, services = overridden }),
                succeeded: true, cancellation).ConfigureAwait(false);
        }

        await Results.Json(new
        {
            items,
            counts,

            // <b>The folders present in what this caller can see, rather than every folder on the
            // server.</b> A rail offering a folder whose every service is invisible to you is a dead
            // entry, and `/admin/folders` — which lists them all — needs `admin:manageServer`, so a
            // publisher could not fill a rail from it anyway. The root is the empty string, which is
            // how `AdminFolder` reports it too.
            folders,

            groups = groupTitles,

            // ADR-135: the day counting began, so a service with no requests reads as unused rather than unmeasured.
            usageSince = (context.RequestServices.GetService(typeof(ServiceUsageCounter)) as ServiceUsageCounter)?.Since?
                .ToString("yyyy-MM-dd", CultureInfo.InvariantCulture),

            // Only when there is something else to see: on a first run, with nothing at all, *everything here belongs to
            // somebody else* describes a list that does not exist (ADR-079 condition 2's review, 2026-10-14).
            note = counts["mine"] == 0 && counts.Values.Sum() > 0
                ? "You have published nothing yet. Everything here belongs to somebody else and is "
                  + "listed under why you can see it."
                : null,
        }).ExecuteAsync(context).ConfigureAwait(false);
    }

    private static async Task ListMyContentAsync(
        HttpContext context,
        IAdminCatalog catalog,
        PostgresLayerCatalog layers,
        CancellationToken cancellation)
    {
        RequestPrincipal current = context.Features.Get<RequestPrincipal>()!;

        // <b>`IsAnonymous`, not an empty id — the first version of this check was dead
        // code.</b> An anonymous request carries a real `Principal.Anonymous` with its own
        // identity, because ADR-015 §2a made anonymous a principal whose grants are looked up
        // like anybody's. Comparing its id to `Guid.Empty` therefore never matched, and an
        // unauthenticated caller received a 200 listing the public layers under a heading that
        // says *mine*. Measured, not reasoned: the endpoint answered 200 with no credential.
        if (current.Principal.IsAnonymous)
        {
            await Refuse(context, 401,
                "This lists your own content, so it needs to know who you are. Sign in at "
                + "/rest/auth/login. The public layers are in the services directory at "
                + "/rest/services, which needs no credential.").ConfigureAwait(false);
            return;
        }

        // The services, because a layer's address is its service and its index — the fact
        // /admin/layers does not carry and D-45 records. A content screen has to be able to
        // build a URL.
        // <b>`ListServicesAsync`, not `ListEveryKindAsync`, and the difference is the subject.</b>
        // This endpoint emits one entry per *layer* — a coverage has none, so widening the
        // listing here would add nothing and say something untrue about what it is for.
        // `/content/items` is the one that lists what a person owns, and that one was widened.
        IReadOnlyList<PublishedService> services =
            await layers.ListServicesAsync(cancellation).ConfigureAwait(false);

        List<object> mine = [];
        List<object> shared = [];
        List<object> notShared = [];

        foreach (PublishedService service in services)
        {
            LayerAccess.Reason reason = LayerAccess.Evaluate(
                service.Sharing, service.Owner, current.Principal, current.Authorization,
                service.SharedWith);

            if (!reason.IsAllowed())
            {
                continue;
            }

            bool owned = service.Owner == current.Principal.Id;

            foreach (PublishedLayer layer in service.LayersAndTables)
            {
                object entry = new
                {
                    name = layer.Definition.Name,

                    // ADR-075, D-271: whether this caller may change the layer's settings.
                    manages = LayerAccess.MayManage(service.Owner, current.Principal, current.Authorization),
                    service = service.QualifiedName,
                    folder = service.Folder,
                    layerId = layer.LayerIndex,

                    // The address, built here rather than left to be guessed. This is the
                    // whole of D-45's complaint answered for this listing.
                    url = $"/rest/services/{service.QualifiedName}/FeatureServer/{layer.LayerIndex}",

                    sharing = PostgresSharing(service.Sharing),
                    status = Wire(service.Status),
                    hosted = layer.Definition.IsHosted,

                    // <b>Whether the tile face answers — D-264</b>, which is not *hosted* since ADR-066 §9.
                    // The same rule the tile endpoint applies, asked of the same object rather than
                    // written out a second time.
                    tileable = VectorTileEndpoints.Tileable(layer),
                    geometry = layer.GeometryType?.ToString(),

                    // Why it is visible, in the evaluator's own words: owner, organisation, or
                    // public. A publisher reading *organization* knows why they cannot restyle
                    // it before they try.
                    because = reason.ToString(),

                    // <b>The two per-layer settings Settings › Feature layer shows, for an owner who is not an
                    // administrator</b> — the console draws them from this listing when the administrative one
                    // is not theirs to read, so without them a title or a time column that is set showed empty.
                    title = layer.Title,
                    timeField = layer.TimeField,
                };

                // <b>Three lists, because two of them made a false statement.</b> Everything not
                // owned went into `shared`, under a heading this console renders as *visible to you
                // and owned by somebody else* — including the private services an administrator sees
                // through `admin:viewAllContent`. Nobody shared those. It was invisible on the
                // development server only because one account owns every service there, which is the
                // kind of accident that ships a defect. Found in the design review of 2026-08-18.
                (owned
                    ? mine
                    : reason == LayerAccess.Reason.AdministrativeOverride ? notShared : shared)
                    .Add(entry);
            }
        }

        await Results.Json(new
        {
            mine,
            shared,

            // Private to their owners, and visible only through `admin:viewAllContent`. Its own list
            // rather than folded into `shared`, and the read is recorded — see `/content/items`.
            notShared,

            // Said rather than counted by the caller, because "you have published nothing
            // yet" and "nothing is shared with you" are different first-run screens.
            note = mine.Count == 0
                ? "You have not published anything yet. Everything listed under 'shared' is "
                  + "visible to you but owned by somebody else."
                : null,
        }).ExecuteAsync(context).ConfigureAwait(false);
    }

    /// <summary>
    /// Every folder, with what is in it.
    /// </summary>
    /// <remarks>
    /// <b>The root is in the list, as an entry with an empty name.</b> Their reference shows
    /// *Site (root)* at the top of its folder list and the owner pointed at that screen; a
    /// list of folders that omits the place half the services are is a list you cannot
    /// navigate from. It carries the same counts as any other entry.
    /// </remarks>
    private static async Task ListFoldersAsync(
        HttpContext context, IAdminCatalog catalog, CancellationToken cancellation)
    {
        if (!await Authorize.RequireAsync(context, Privilege.AdminManageServer).ConfigureAwait(false))
        {
            return;
        }

        IReadOnlyList<AdminFolder> folders =
            await catalog.ListFoldersAsync(cancellation).ConfigureAwait(false);

        IReadOnlyList<AdminService> services =
            await catalog.ListServicesAsync(cancellation).ConfigureAwait(false);

        int rootServices = services.Count(s => s.Folder is null);
        int rootLayers = services.Where(s => s.Folder is null).Sum(s => s.Layers);

        await Results.Json(new
        {
            root = new
            {
                name = string.Empty,
                services = rootServices,
                layers = rootLayers,

                // The root cannot be created or removed, and saying so here means a console
                // does not have to know it as a special case.
                fixedFolder = true,
            },

            folders = folders.Select(f => new
            {
                f.Name,
                f.Services,
                f.SystemServices,
                f.Layers,
                empty = f.IsEmpty,

                // <b>Registered means the folder exists in its own right.</b> False is a
                // folder that only exists because a service points at it — real enough to
                // serve a URL, and it will disappear when that service goes. Migration 18
                // adds no foreign key, so this is reported rather than assumed away.
                f.Registered,

                // Reserved rather than special-cased in the console: `hosted` is the default
                // home for datastore data and `Utilities` holds the geometry service, so
                // removing either would take a folder out from under a URL that answers.
                reserved = Reserved(f.Name),
            }),
        }).ExecuteAsync(context).ConfigureAwait(false);
    }

    /// <summary>Names a folder may not be given, and may not lose.</summary>
    /// <remarks>
    /// <c>hosted</c> is where the datastore publishes by default and <c>Utilities</c> is
    /// where the geometry service lives. <c>System</c> is not used yet and is held back
    /// because ArcGIS uses it, and a folder somebody creates today would collide with a
    /// system folder tomorrow.
    /// </remarks>
    private static bool Reserved(string name) =>
        name.Equals("hosted", StringComparison.OrdinalIgnoreCase)
        || name.Equals("Utilities", StringComparison.OrdinalIgnoreCase)
        || name.Equals("System", StringComparison.OrdinalIgnoreCase)
        || name.Equals(ArcGisAddresses.VersionedFolder, StringComparison.OrdinalIgnoreCase);

    /// <summary>
    /// Makes a folder, so a publish can name it.
    /// </summary>
    /// <remarks>
    /// <b><c>admin:manageServer</c>, not a content privilege.</b> A folder holds no data and
    /// is part of the address space this server serves — creating one is arranging the
    /// server, not publishing content into it.
    /// </remarks>
    private static async Task CreateFolderAsync(
        HttpContext context,
        FolderRequest request,
        IAdminCatalog catalog,
        IAuditLog audit,
        CancellationToken cancellation)
    {
        ArgumentNullException.ThrowIfNull(request);

        if (!await Authorize.RequireAsync(context, Privilege.AdminManageServer).ConfigureAwait(false))
        {
            return;
        }

        string name = (request.Name ?? string.Empty).Trim();

        if (!TryReadFolderName(name, out string? error))
        {
            await Refuse(context, 400, error!).ConfigureAwait(false);
            return;
        }

        RequestPrincipal current = context.Features.Get<RequestPrincipal>()!;

        bool created = await catalog
            .CreateFolderAsync(name, current.Principal.Id, cancellation).ConfigureAwait(false);

        await AuditAsync(
            context, audit, "folder.create", name, Detail(new { created }),
            succeeded: true, cancellation).ConfigureAwait(false);

        // <b>200 rather than 201 when it was already there, and not a 409.</b> Creating a
        // folder is arranging a namespace: asking for one that exists has already achieved
        // what the caller wanted, and a conflict would make every publish-into-a-folder flow
        // handle an error that means *fine*.
        context.Response.StatusCode = created ? 201 : 200;

        await Results.Json(new
        {
            name,
            created,
            url = $"/rest/services/{Uri.EscapeDataString(name)}",
            note = created
                ? "The folder exists and is empty. Publish into it by naming it, and it will "
                  + "appear in the services directory."
                : "That folder already existed, so nothing changed. Folder names are matched "
                  + "without regard to case.",
        }).ExecuteAsync(context).ConfigureAwait(false);
    }

    /// <summary>
    /// Deletes a folder, and refuses while anything is in it.
    /// </summary>
    /// <remarks>
    /// <b>Reserved folders are refused outright</b>, before the occupancy check, because an
    /// empty <c>hosted</c> is still where the next datastore publish goes and an empty
    /// <c>Utilities</c> is still the geometry service's address. The refusal says which,
    /// rather than answering 404 for a folder the directory lists.
    /// </remarks>
    private static async Task DeleteFolderAsync(
        HttpContext context,
        string name,
        IAdminCatalog catalog,
        IAuditLog audit,
        CancellationToken cancellation)
    {
        if (!await Authorize.RequireAsync(context, Privilege.AdminManageServer).ConfigureAwait(false))
        {
            return;
        }

        if (Reserved(name))
        {
            await Refuse(context, 409,
                $"'{name}' is a reserved folder. 'hosted' is where datastore layers are "
                + "published by default, 'Utilities' holds the geometry service, and 'System' "
                + "is held back for the same reason ArcGIS uses it.").ConfigureAwait(false);
            return;
        }

        (Removal outcome, int services, int system) = await catalog
            .DeleteFolderAsync(name, cancellation).ConfigureAwait(false);

        await AuditAsync(
            context, audit, "folder.delete", name,
            Detail(new { outcome = outcome.ToString(), services, systemServices = system }),
            succeeded: outcome == Removal.Removed, cancellation).ConfigureAwait(false);

        if (outcome == Removal.Absent)
        {
            await Refuse(context, 404, $"No folder '{name}'.").ConfigureAwait(false);
            return;
        }

        if (outcome == Removal.Occupied)
        {
            await Refuse(context, 409,
                $"'{name}' still holds {Count(services, "service")}"
                + (system > 0 ? $" and {Count(system, "system service")}" : string.Empty)
                + ". A folder is an address, so removing it would take those services' URLs "
                + "with it — move or delete them first.").ConfigureAwait(false);
            return;
        }

        await Results.Json(new
        {
            name,
            removed = true,
            note = "The folder was empty, so nothing published moved or was removed.",
        }).ExecuteAsync(context).ConfigureAwait(false);
    }

    /// <summary>
    /// Whether a name can be a folder in a URL.
    /// </summary>
    /// <remarks>
    /// <b>Checked here as well as by the database's constraint</b>, and the two say the same
    /// thing on purpose: the constraint is what stops a value arriving by any other route,
    /// and this is what lets the operator read why. A folder becomes a path segment, so a
    /// slash or a percent in one produces a service nobody can address.
    /// </remarks>
    /// <summary>What cannot appear in one segment of a URL.</summary>
    /// <remarks>
    /// The same set migration 18's check constraint refuses, written out in both places on
    /// purpose: the constraint stops a value arriving by another route, and this is what
    /// lets the operator read why theirs was refused.
    /// </remarks>
    private static readonly System.Buffers.SearchValues<char> NotInAFolderName =
        System.Buffers.SearchValues.Create(@"/\?#%");

    private static bool TryReadFolderName(string name, out string? error)
    {
        error = null;

        if (name.Length == 0)
        {
            error = "A folder needs a name.";
            return false;
        }

        if (name.Length > 128)
        {
            error = "A folder name is at most 128 characters.";
            return false;
        }

        if (name.AsSpan().IndexOfAny(NotInAFolderName) >= 0)
        {
            error = $"'{name}' cannot be a folder: a folder is one segment of a URL, so it may "
                  + "not contain / \\ ? # or %.";
            return false;
        }

        if (Reserved(name))
        {
            error = $"'{name}' already exists as a reserved folder — 'hosted' for datastore "
                  + "layers, 'Utilities' for the geometry service, 'System' held back.";
            return false;
        }

        return true;
    }

    /// <summary>
    /// Every feature service, and what each one holds.
    /// </summary>
    /// <remarks>
    /// <para>
    /// <b>Administrative, and it enumerates regardless of sharing</b> — the same
    /// reasoning as the layer listing. What the services *directory* shows is filtered
    /// by what the caller may read; this is the estate, including the private and the
    /// stopped, which is what an administrator has to be able to see.
    /// </para>
    /// <para>
    /// <b>The counts are the reason it exists.</b> A service holding nothing is the one
    /// an operator wants to remove, and until this route there was no way to find one.
    /// </para>
    /// </remarks>
    private static async Task ListServicesAsync(
        HttpContext context,
        IAdminCatalog catalog,
        PostgresLayerCatalog published,
        SourceQuiesce quiesce,
        CancellationToken cancellation)
    {
        if (!await Authorize.RequireAsync(context, Privilege.AdminManageServer).ConfigureAwait(false))
        {
            return;
        }

        IReadOnlyList<AdminService> services =
            await catalog.ListServicesAsync(cancellation).ConfigureAwait(false);

        /*
          <b>Which of these are refusing, and until when — [D-232](../../docs/architecture-debt.md).</b>
          A service's `status` is stored ([ADR-020](../../docs/adr/ADR-020-admin-console-and-service-status.md))
          and a quiesce is per-process and keyed by connection string
          ([ADR-059](../../docs/adr/ADR-059-quiescing-a-data-source.md) §5d). Two states designed
          separately, with no path between them: with both fixture sources quiesced, all eight
          services read **started** and the health panel read **100%**, on the screen captioned
          *Manage and monitor your GIS services*. That is not a wrong answer — the service is
          started and will answer when the window ends — which is what makes it the kind of
          half-truth worth an endpoint change.

          <b>The vocabulary already exists.</b> [ADR-031](../../docs/adr/ADR-031-service-capability-configuration.md)
          §2a keeps *running and refusing* as a state distinct from *stopped*, which is exactly
          what these services are. So this does not touch `status`, which is the stored fact; it
          says separately what the process is doing with it.

          <b>Free when nothing is held, which is almost always.</b> The register is in memory, so
          `Count` costs nothing, and a server with no quiesce does not read the layer table at
          all. The listing is only paid for during a window somebody opened deliberately, which
          is the only time the answer is anything but *no*.
        */
        Dictionary<string, DateTimeOffset> refusing = new(StringComparer.Ordinal);

        if (quiesce.Count > 0)
        {
            foreach (PublishedLayer layer in
                await published.ListAsync(cancellation).ConfigureAwait(false))
            {
                if (quiesce.Holding(layer.ConnectionString) is not { } held)
                {
                    continue;
                }

                string folder = layer.Folder is { Length: > 0 } named ? named + "/" : string.Empty;
                string key = folder + layer.ServiceName;

                // <b>The latest window, because the service is back when the last one lapses.</b>
                // Two sources under one service can be quiesced separately and for different
                // lengths; saying the earlier time would promise a recovery that has not
                // happened yet.
                if (!refusing.TryGetValue(key, out DateTimeOffset until) || held.Until > until)
                {
                    refusing[key] = held.Until;
                }
            }
        }

        await Results.Json(new
        {
            services = services.Select(s => new
            {
                s.Name,
                s.Folder,
                qualified = s.Qualified,
                s.Kind,
                sharing = PostgresSharing(s.Sharing),
                status = Wire(s.Status),
                s.Description,
                owner = s.OwnerName,
                s.Layers,

                // ADR-213: its tables, apart from its layers, so a listing can say "1 layer · 3 tables".
                s.Tables,
                s.Groups,

                // Said rather than left to be derived from two numbers, because it is
                // the only question this listing is asked: may I remove this one?
                empty = s.IsEmpty,

                // <b>Running and refusing — D-232.</b> Null for the ordinary case, so a client
                // that does not know about this reads the listing exactly as it did. `until` is
                // the whole of what an operator needs: the outage is temporary by construction
                // and the question they are actually asking is *when does this come back*.
                refusing = refusing.TryGetValue(s.Qualified, out DateTimeOffset ends)
                    ? new { until = ends }
                    : null,

                // One member, for a caller that has to draw the service or change its
                // status — see AdminServiceCover. Null for an empty service, and a client
                // must handle that: an empty service is the ordinary residue of
                // unpublishing the last layer.
                cover = s.Cover is { } cover
                    ? new { name = cover.Name, layerIndex = cover.LayerIndex }
                    : null,
            }),
        }).ExecuteAsync(context).ConfigureAwait(false);
    }

    /// <summary>
    /// Deletes a service, and refuses while it still holds anything.
    /// </summary>
    /// <remarks>
    /// <para>
    /// <b>409 rather than a cascade</b>, and the refusal names what is in the way. A
    /// cascade would unpublish layers as a side effect of a call about their container,
    /// and unpublishing is not a bookkeeping change: it purges tiles and forgets a
    /// remembered shape. Somebody who wants that should ask for it per layer, where the
    /// response tells them the source table was not touched.
    /// </para>
    /// <para>
    /// <b>404 and 409 are kept apart.</b> Absent means the name may be wrong; occupied
    /// means the name is right and the order of operations is not. Answering the first
    /// for the second sends an operator looking for a service that is in front of them.
    /// </para>
    /// <para>
    /// <b><c>admin:manageAllContent</c>, the same as unpublishing a layer.</b> It is a
    /// content-destroying act on somebody's published estate, not server administration
    /// — and holding the two to one privilege is what stops a role from being able to
    /// remove the container but not the thing inside it.
    /// </para>
    /// </remarks>
    /// <summary>
    /// Which services hold nothing, so an operator can see before deciding.
    /// </summary>
    /// <remarks>
    /// <b>A read before a write, and it is what makes the sweep safe to offer.</b>
    /// D-54 refused automatic removal because a service created by a publish and one
    /// created on purpose are the same row. Naming them first moves the judgement to
    /// the person who knows: a container they meant to keep is kept by not pressing
    /// the button.
    /// </remarks>
    private static async Task ListEmptyServicesAsync(
        HttpContext context,
        IAdminCatalog catalog,
        CancellationToken cancellation)
    {
        if (!await Authorize.RequireAsync(context, Privilege.AdminManageServer)
                .ConfigureAwait(false))
        {
            return;
        }

        // <b>`AdminService.IsEmpty` already exists, and using it is the point.</b> It
        // was added when empty services first became visible (D-48), and a second
        // definition of *empty* written here is how two answers to one question start
        // disagreeing — which is D-46's whole subject.
        IReadOnlyList<AdminService> services =
            await catalog.ListServicesAsync(cancellation).ConfigureAwait(false);

        var empty = services
            .Where(s => s.IsEmpty)
            .Select(s => new
            {
                name = s.Name,
                folder = s.Folder,
                qualified = s.Qualified,
                sharing = s.Sharing.ToString().ToLowerInvariant(),
                kind = s.Kind,
            })
            .ToArray();

        await Results.Json(new
        {
            empty,
            count = empty.Length,
            note = empty.Length == 0
                ? "Every service holds something."
                : "These hold no layers and no groups. Publishing a layer creates the service "
                    + "that holds it and unpublishing the last one leaves the container, so this "
                    + "is usually the residue of that. Nothing records which services were "
                    + "created deliberately, which is why removing them is a decision rather "
                    + "than a cleanup that happens by itself.",
        }).ExecuteAsync(context).ConfigureAwait(false);
    }

    /// <summary>
    /// Removes every service that holds nothing.
    /// </summary>
    /// <remarks>
    /// <b>Audited by name, not by count.</b> Removing four services and recording *4*
    /// leaves nobody able to answer *which*, and this is the operation whose whole risk
    /// is that it took away something somebody wanted — so the names go in the record.
    /// </remarks>
    private static async Task SweepEmptyServicesAsync(
        HttpContext context,
        IAdminCatalog catalog,
        IAuditLog audit,
        CancellationToken cancellation)
    {
        if (!await Authorize.RequireAsync(context, Privilege.AdminManageServer)
                .ConfigureAwait(false))
        {
            return;
        }

        IReadOnlyList<string> removed =
            await catalog.SweepEmptyServicesAsync(cancellation).ConfigureAwait(false);

        await AuditAsync(
            context, audit, "service.sweep", $"{removed.Count} service(s)",
            Detail(new { removed }), succeeded: true, cancellation).ConfigureAwait(false);

        await Results.Json(new
        {
            removed,
            count = removed.Count,
            note = removed.Count == 0
                ? "Nothing to remove: every service holds something."
                : "Removed. Nothing was unpublished — a service holding a layer or a group is "
                    + "never swept, which is also why the geometry service is untouched.",
        }).ExecuteAsync(context).ConfigureAwait(false);
    }

    internal static async Task DeleteServiceAsync(
        HttpContext context,
        string name,
        string? folder,
        bool? drop,
        IAdminCatalog catalog,
        PostgresLayerCatalog published,
        PostGisImporter importer,
        ServiceContexts contexts,
        ITileCache tiles,
        IAuditLog audit,
        SourceQuiesce quiesce,
        RecycleBinService recycle,
        LayerConnections connections,
        CancellationToken cancellation)
    {
        string? at = string.IsNullOrWhiteSpace(folder) ? null : folder.Trim();

        // <b>Its owner's act, or an administrator's — ADR-102 condition 2, owner decision 2026-10-01.</b> This asked
        // for `admin:manageAllContent` alone, so the page offered a publisher a Delete the API refused. And not while
        // the service is protected: the protection is stored and the API is what enforces it.
        if (await published.FindServiceAsync(at, name, cancellation).ConfigureAwait(false) is not null)
        {
            if (!await ManagesServiceAsync(context, published, at, name, "delete", cancellation).ConfigureAwait(false)
                || !await NotProtectedAsync(context, catalog, name, at, cancellation).ConfigureAwait(false))
            {
                return;
            }
        }
        else if (!await Authorize.RequireAsync(context, Privilege.AdminManageAllContent).ConfigureAwait(false))
        {
            return;
        }

        // <b>A source goes after its views (ADR-113 §5.4)</b>: they read its rows through PostgreSQL views, and the
        // catalogue's `on delete restrict` would refuse anyway — this says which views, before anything is touched.
        PublishedService? target = await published.FindServiceAsync(at, name, cancellation).ConfigureAwait(false);

        if (target is { HasViews: true })
        {
            string views = string.Join(", ", (await published.ListServicesAsync(cancellation).ConfigureAwait(false))
                .Where(s => s.Reads(target.Id)).Select(s => $"'{s.Name}'"));

            await Refuse(context, 409, $"'{name}' has views ({views}). Delete them first; nothing was deleted.")
                .ConfigureAwait(false);
            return;
        }

        bool isView = target?.ViewOf is not null;

        // ADR-207, as for one layer's unpublish: what this server made beside a registered layer goes first.
        List<string> uncheckedLayers = [];

        if (target is not null
            && await RegisteredKeepsRefusalAsync(
                context, connections,
                (await published.ListAsync(cancellation).ConfigureAwait(false)).Where(l => l.ServiceId == target.Id),
                layer => $"Layer '{layer.Definition.Name}' of '{name}'", "deleted", uncheckedLayers, cancellation)
                .ConfigureAwait(false))
        {
            return;
        }

        // ADR-203: a whole delete goes into the recycle bin — the hosted tables only it publishes set aside, its rows kept
        // with their ids — and comes back from there until it expires.
        if (drop == true && target is not null)
        {
            IReadOnlyList<PublishedLayer> all = await published.ListAsync(cancellation).ConfigureAwait(false);
            List<PublishedLayer> held = [.. all.Where(l => l.ServiceId == target.Id)];

            foreach (PublishedLayer layer in held.Where(l => l.Definition.IsHosted))
            {
                if (quiesce.Holding(layer.ConnectionString) is { } outOfService)
                {
                    throw new SourceQuiescedException(SourceQuiesce.Says(outOfService), outOfService.Until);
                }
            }

            List<(string Table, bool View)> tables = TablesOnlyItHolds(all, target.Id, isView);

            (Guid? entry, string? refused) = await recycle.RecycleServiceAsync(
                target.Id, target.Name, target.Owner, context.Features.Get<RequestPrincipal>()!.Principal.Id, tables, cancellation)
                .ConfigureAwait(false);

            await AuditAsync(context, audit, "service.delete", name,
                Detail(new { folder = at, recycled = entry, tables = tables.Select(t => t.Table), @unchecked = uncheckedLayers }),
                succeeded: entry is not null, cancellation).ConfigureAwait(false);

            if (entry is null)
            {
                await Refuse(context, 409, refused!).ConfigureAwait(false);
                return;
            }

            foreach (PublishedLayer layer in held)
            {
                contexts.Forget(layer);
                tiles.Purge(layer.Id);
            }

            await Results.Json(new
            {
                name,
                folder = at,
                removed = true,
                recycled = entry,
                until = DateTimeOffset.UtcNow + recycle.Retention,
                note = $"In the recycle bin until it expires, with its {Count(tables.Count, "hosted table")}; restore it from "
                    + "/admin/recycle-bin. A registered layer's table is never touched.",
            }).ExecuteAsync(context).ConfigureAwait(false);
            return;
        }

        // <b>`drop=true` empties the service on the way out — owner instruction, ADR-034 §5k.</b> The
        // copy under the delete button used to read *the tables in the datastore are not dropped*, and
        // the owner's answer was that it should not be true: *"servis hosted sa ve silindiyse, datastore
        // dan silinmesi lazım."* Between the two refusals this server had — a service that will not go
        // while it holds layers, and an unpublish that will not touch the table — there was **no route
        // that dropped a hosted table at all**, so importing a geodatabase and changing your mind left
        // fifty-five tables and a database client.
        //
        // <b>Hosted only, and that line is the one this product is built on.</b> A hosted table was
        // created by `PostGisImporter`, named by us, and belongs to the service. A registered one points
        // at somebody else's database and is never touched — its registration goes and the table stays
        // exactly as it was.
        //
        // <b>Off by default, so nothing but the console's own confirmed button does this.</b> A script
        // calling the endpoint the way it always has still gets the 409, which is the answer it was
        // written against.
        List<object> emptied = [];

        if (drop == true)
        {
            IReadOnlyList<PublishedLayer> everything = await published.ListAsync(cancellation).ConfigureAwait(false);
            IReadOnlyList<PublishedLayer> inside = everything
                .Where(l => string.Equals(l.ServiceName, name, StringComparison.Ordinal)
                    && string.Equals(l.Folder ?? null, at, StringComparison.Ordinal))
                .ToList();

            /*
              <b>A quiesced database is a precondition, not a per-layer failure — and the
              difference is what this loop got wrong until 2026-09-09.</b> The `catch` below is
              written for *one table that will not drop*, and it is right about that. A quiesce
              is not one table: every layer in this list is on the database an operator has taken
              out of service, so every iteration would fail the same way — after unpublishing.

              <b>Measured, by a test written to assert something else.</b> With the datastore
              quiesced, this endpoint answered **200** with `unpublished: true, dropped: false`
              and the quiesce sentence in `failure`. So the catalogue half of the delete
              committed and the database half did not: the registration is gone, the table is
              still there, and the two have diverged with a success status on the response. At
              fifty-five layers that is fifty-five orphaned tables and an empty catalogue.

              <b>So it is asked once, before anything is unpublished.</b> `SourceQuiescedException`
              carries its own sentence and `ErrorResponse` turns it into the 503 every other
              surface gives, so the operator gets the same answer here as anywhere else: come
              back when the window ends. Nothing has been changed in the meantime, which is the
              property the per-layer catch cannot offer.
            */
            foreach (PublishedLayer held in inside.Where(l => l.Definition.IsHosted))
            {
                if (quiesce.Holding(held.ConnectionString) is { } outOfService)
                {
                    throw new SourceQuiescedException(
                        SourceQuiesce.Says(outOfService), outOfService.Until);
                }
            }

            foreach (PublishedLayer layer in inside)
            {
                string layerName = layer.Definition.Name;
                bool hosted = layer.Definition.IsHosted;
                bool dropped = false;
                string? failure = null;

                bool unpublished = await catalog
                    .UnpublishLayerAsync(layer.Id, cancellation).ConfigureAwait(false);

                if (unpublished)
                {
                    contexts.Forget(layer);

                    // ADR-010 §5.1's *wrong* class rather than the stale one, for the reason
                    // `UnpublishAsync` gives: a name republished over a different table would otherwise
                    // serve the old table's pictures until the TTL ran out.
                    tiles.Purge(layer.Id);
                }

                // <b>A table another service still publishes is kept</b> — possible since migration 40 let two
                // services name one table, and found while surveying for ADR-113: this dropped it from under the other.
                PublishedLayer? sharer = everything.FirstOrDefault(other => other.ServiceId != layer.ServiceId
                    && string.Equals(other.Definition.SchemaName, layer.Definition.SchemaName, StringComparison.Ordinal)
                    && string.Equals(other.Definition.TableName, layer.Definition.TableName, StringComparison.Ordinal)
                    && string.Equals(other.ConnectionString, layer.ConnectionString, StringComparison.Ordinal));

                if (unpublished && hosted && sharer is not null)
                {
                    failure = $"kept: '{sharer.ServiceName}' still publishes the table.";
                }
                else if (unpublished && hosted)
                {
                    try
                    {
                        // A view's table is a PostgreSQL view over its source's, and only the view goes (ADR-113).
                        if (isView)
                        {
                            await importer.DropViewAsync(layer.Definition.TableName, cancellation).ConfigureAwait(false);
                        }
                        else
                        {
                            await importer.DropAsync(
                                layer.Definition.SchemaName,
                                layer.Definition.TableName,
                                cancellation).ConfigureAwait(false);
                        }

                        dropped = true;
                    }
                    catch (Exception refused)
                    {
                        // <b>Reported, not swallowed, and not fatal to the rest.</b> One table that will
                        // not drop — a lock, a permission — must not leave the other fifty-four
                        // unpublished and unaccounted for. The response says which.
                        failure = refused.Message;
                    }
                }

                emptied.Add(new
                {
                    layer = layerName,
                    hosted,
                    unpublished,
                    dropped,
                    table = hosted ? $"{layer.Definition.SchemaName}.{layer.Definition.TableName}" : null,
                    failure,
                });
            }

            // <b>The group layers go too, and counting them was where the first version went wrong.</b>
            // I called `DeleteServiceAsync` to learn how many were left — and that call **deletes the
            // service when it can**, so with the layers already unpublished it succeeded, and the real
            // call afterwards answered *no service* while the tables had in fact been dropped. A right
            // outcome reported as a 404. Found by deleting a service I had made for the purpose.
            //
            // So nothing is asked twice: the group layers are removed by walking indices until the walk
            // stops removing anything, and the service is deleted exactly once, below.
            for (int index = 0, quiet = 0; index < 256 && quiet < 8; index++)
            {
                (Removal went, _) = await catalog
                    .DeleteGroupLayerAsync(name, at, index, cancellation).ConfigureAwait(false);

                quiet = went == Removal.Removed ? 0 : quiet + 1;
            }
        }

        (Removal outcome, int layers, int groups) = await catalog
            .DeleteServiceAsync(name, at, cancellation).ConfigureAwait(false);

        await AuditAsync(
            context, audit, "service.delete", name,
            Detail(new { folder = at, outcome = outcome.ToString(), layers, groups, dropped = emptied, @unchecked = uncheckedLayers }),
            succeeded: outcome == Removal.Removed, cancellation).ConfigureAwait(false);

        if (outcome == Removal.Absent)
        {
            await Refuse(context, 404,
                $"No service '{name}'" + (at is null ? " at the root." : $" in folder '{at}'."))
                .ConfigureAwait(false);
            return;
        }

        if (outcome == Removal.Occupied)
        {
            await Refuse(context, 409,
                $"'{name}' still holds {Count(layers, "layer")} and {Count(groups, "group layer")}. "
                + "Deleting a service does not delete what is in it — unpublish the layers first, or "
                + "ask for it with drop=true, which unpublishes them and drops the tables of the "
                + "hosted ones. A registered layer's table is never touched.")
                .ConfigureAwait(false);
            return;
        }

        int droppedTables = emptied.Count(e =>
            e.GetType().GetProperty("dropped")?.GetValue(e) is true);

        int leftAlone = emptied.Count(e =>
            e.GetType().GetProperty("hosted")?.GetValue(e) is false);

        await Results.Json(new
        {
            name,
            folder = at,
            removed = true,

            // <b>Per layer, because a service holding one hosted and one registered layer does two
            // different things.</b> A single *deleted* would hide the half that was left alone, which is
            // the half somebody else's database is on the other end of.
            layers = emptied,

            note = emptied.Count == 0
                ? "The service held no layers, so nothing was published through it and no data was "
                  + "removed with it."
                : $"Unpublished {Count(emptied.Count, "layer")}"
                  + (droppedTables > 0 ? $", dropped {Count(droppedTables, "table")}" : "")
                  + (leftAlone > 0
                      ? $", and left {Count(leftAlone, "registered table")} untouched — a registered "
                        + "layer points at a database that is not ours"
                      : "")
                  + ".",
        }).ExecuteAsync(context).ConfigureAwait(false);
    }

    /// <summary>
    /// Deletes a group layer, and refuses while anything is nested under it.
    /// </summary>
    /// <remarks>
    /// <b>Children are not reparented.</b> Moving a layer to the root as a side effect
    /// of removing the group above it changes where a saved web map finds it — silently,
    /// and for everybody who has one. The refusal counts the children so the operator
    /// can move them deliberately, and the index is never reused afterwards, which is
    /// the same promise the layer indices already make.
    /// </remarks>
    private static async Task DeleteGroupLayerAsync(
        HttpContext context,
        string name,
        int index,
        string? folder,
        IAdminCatalog catalog,
        IAuditLog audit,
        CancellationToken cancellation)
    {
        if (!await Authorize.RequireAsync(context, Privilege.AdminManageAllContent)
            .ConfigureAwait(false))
        {
            return;
        }

        string? at = string.IsNullOrWhiteSpace(folder) ? null : folder.Trim();

        (Removal outcome, int children) = await catalog
            .DeleteGroupLayerAsync(name, at, index, cancellation).ConfigureAwait(false);

        await AuditAsync(
            context, audit, "group.delete", $"{name}/{index}",
            Detail(new { folder = at, index, outcome = outcome.ToString(), children }),
            succeeded: outcome == Removal.Removed, cancellation).ConfigureAwait(false);

        if (outcome == Removal.Absent)
        {
            await Refuse(context, 404,
                $"No group layer {index} in '{name}'"
                + (at is null ? " at the root." : $" in folder '{at}'."))
                .ConfigureAwait(false);
            return;
        }

        if (outcome == Removal.Occupied)
        {
            await Refuse(context, 409,
                $"Group layer {index} still has {Count(children, "child")}. Move them to another "
                + "group or to the top of the service first — they are not reparented for you, "
                + "because that would move them in every saved map that points at them.")
                .ConfigureAwait(false);
            return;
        }

        await Results.Json(new
        {
            service = name,
            folder = at,
            index,
            removed = true,
            note = $"Group layer {index} is gone. Its number is not reused, so a saved map that "
                 + "pointed at it gets a 404 rather than somebody else's layer.",
        }).ExecuteAsync(context).ConfigureAwait(false);
    }

    /// <summary>Counts a thing in words, because "1 layers" reads as a bug.</summary>
    private static string Count(int howMany, string what) =>
        howMany == 1 ? $"1 {what}" : $"{howMany} {what}s";

    /// <summary>
    /// Draws a composition that has not been published yet.
    /// </summary>
    /// <remarks>
    /// <para>
    /// <b>Owner decision, 2026-09-06:</b> <i>"db'den okuduğunu direkt çizebilen bir yapı olmalı.
    /// db bağlantısı varsa çizebilmeli de. gerçek önizleme ile benzer bir yapı."</i> The Publish
    /// screen builds a service out of tables in registered databases; until this existed the way
    /// to find out what you had built was to publish it.
    /// </para>
    /// <para>
    /// <b>It reads the same validation as publishing, so a composition that draws is a
    /// composition that publishes.</b> A preview with looser rules would show a picture of
    /// something the next request refuses, which is worse than no picture — the operator would
    /// trust it.
    /// </para>
    /// <para>
    /// <b>Everything it draws with is <see cref="CompositionPreview"/>'s</b>, which is
    /// <c>MapServer/export</c>'s loop. See that type for why nothing has to be published first.
    /// </para>
    /// </remarks>
    /// <param name="context">The request.</param>
    /// <param name="request">The composition.</param>
    /// <param name="catalog">Where a data source's connection string comes from.</param>
    /// <param name="contexts">The feature sources and their described shapes.</param>
    /// <param name="canvases">What the image is drawn on.</param>
    /// <param name="projector">For combining extents across references.</param>
    /// <param name="settings">The server's image and record ceilings.</param>
    /// <param name="cancellation">The caller's.</param>
    /// <returns>The task.</returns>
    private static async Task PreviewCompositionAsync(
        HttpContext context,
        CompositionRequest? request,
        IAdminCatalog catalog,
        ServiceContexts contexts,
        IMapCanvasFactory canvases,
        IProjector projector,
        HostSettings settings,
        CancellationToken cancellation)
    {
        ArgumentNullException.ThrowIfNull(catalog);
        ArgumentNullException.ThrowIfNull(contexts);
        ArgumentNullException.ThrowIfNull(canvases);
        ArgumentNullException.ThrowIfNull(settings);

        if (!await Authorize.RequireAsync(context, Privilege.ContentPublishFeatures)
            .ConfigureAwait(false))
        {
            return;
        }

        if (!TryComposition(request, out List<CompositionNode>? composed, out string? bad))
        {
            await Refuse(context, 400, bad!).ConfigureAwait(false);
            return;
        }

        (List<PublishedLayer>? layers, string? why) = await CompositionPreview
            .LayersAsync(composed!, catalog, cancellation).ConfigureAwait(false);

        if (layers is null)
        {
            await Refuse(context, 400, why!).ConfigureAwait(false);
            return;
        }

        /*
          <b>The reference the picture is drawn in is the caller's when they have a map.</b> The
          Publish screen puts this drawing over a Web Mercator ground, so a composition an
          operator has chosen to serve in 4326 must still be *drawn* in 3857 or it lines up with
          nothing. The service's own reference is not lost by that — it is what `Served in` sets
          and what the reprojection marks in the tree are about — but a preview that distorted
          itself to demonstrate the choice would be a picture of no map at all.

          <b>`bboxSR` and not just `bbox`, and the symbology preview learnt this the hard way.</b>
          Four numbers with no reference were read as the layer's own, every seeded fixture is
          3857, so the two agreed in every test and disagreed on the first 4326 layer somebody
          opened — the picture was of somewhere else.
        */
        int srid = CompositionPreview.ReadReference(
            context.Request.Query["bboxSR"],
            request!.Srid,
            layers);

        (int width, int height) = CompositionPreview.ReadSize(
            context.Request.Query["size"],
            new WidthHeight(settings.MaximumImageWidth, settings.MaximumImageHeight));

        // <b>The caller's frame wins, and the layers' own is the fallback.</b> A screen that
        // lets somebody pan sends a bbox; the first draw has nothing to send, and asking the
        // operator where their data is defeats the picture.
        if (!CompositionPreview.TryReadExtent(context.Request.Query["bbox"], out Envelope extent))
        {
            if (await CompositionPreview
                    .ExtentAsync(contexts, layers, srid, projector, cancellation)
                    .ConfigureAwait(false) is not { } found)
            {
                await Refuse(
                    context, 409,
                    "None of these tables would say where their data is, so there is nothing to "
                    + "frame a drawing on. They may be empty, or unreachable — publishing will "
                    + "say which.").ConfigureAwait(false);

                return;
            }

            extent = found;
        }

        PixelTransform transform = new(extent, width, height);

        using IMapCanvas canvas = canvases.Create(width, height);

        MapRenderer renderer = new(canvas, transform, AxisOrder.IsGeographic(srid));

        renderer.Clear(Rgba.Transparent);

        /*
          <b>Which layers were drawn in part — ADR-057 condition 7.</b> The preview bounds what
          it draws of each layer, and until 2026-09-08 nothing said when that bit: the drawing is
          *part of* the layer and looks exactly like all of it, so an operator judged a
          composition on a picture that was quietly a sample. The class's own comment claimed
          "the screen says so" while no code anywhere did.

          <b>Two reasons, one observable fact, and one signal.</b> Since 2026-09-09 a layer can
          also be cut short by the geometry budget rather than by the row ceiling
          ([Q-148](../../docs/open-questions.md)), and both mean the same thing to whoever is
          looking at the picture: *this may be part of it*. A second header for the second reason
          would make the screen ask which bound bit, which is a question about this server's
          implementation and not about their composition.
        */
        int ceiling = CompositionPreview.RecordCeiling(settings.MaximumRecordCount);

        List<string> sampled = await CompositionPreview
            .DrawAsync(
                contexts, renderer, transform, layers, srid, ceiling,
                settings.PreviewGeometryBudgetBytes, cancellation)
            .ConfigureAwait(false);

        renderer.FinishLabels();

        byte[] image = canvas.Encode(MapImageFormat.Png, settings.JpegQuality);

        // <b>What was drawn, beside the drawing.</b> A picture cannot say which reference it is
        // in or how far it reaches, and both are things the operator is deciding — so the frame
        // travels in headers rather than being guessed from the image.
        context.Response.Headers["X-Graticula-Extent"] = string.Create(
            CultureInfo.InvariantCulture,
            $"{extent.MinX},{extent.MinY},{extent.MaxX},{extent.MaxY}");

        context.Response.Headers["X-Graticula-Srid"] =
            srid.ToString(CultureInfo.InvariantCulture);

        // <b>The ceiling always, so a screen can name the number rather than hard-code it.</b>
        // A console with 4,000 written into it would go on saying 4,000 after the server's
        // limit changed, which is the class of drift this repository keeps finding.
        //
        // <b>It is the row ceiling and not the limit any one layer got.</b> Since the geometry
        // budget arrived a dense layer is drawn to fewer than this, so the number here is *the
        // most a layer may draw* rather than *what these layers drew* — and the sentence the
        // console builds from it says exactly that much and no more.
        context.Response.Headers["X-Graticula-Ceiling"] =
            ceiling.ToString(CultureInfo.InvariantCulture);

        /*
          <b>Percent-encoded, and that is not fussiness.</b> A header value is ASCII, and a
          layer's name is whatever the operator typed — `su hattı` and a comma are both
          ordinary. Encoding each name and joining with commas keeps the list parseable by
          `split(",").map(decodeURIComponent)` and cannot be broken by a name.

          <b>Names rather than indices, although the indices were the first idea.</b> The
          composition's numbering counts groups as well as layers, and this loop walks the
          layers alone and bottom-first — so an index emitted here would mean something
          different from the index the screen draws, and would mean it silently.
        */
        if (sampled.Count > 0)
        {
            context.Response.Headers["X-Graticula-Sampled"] =
                string.Join(",", sampled.Select(Uri.EscapeDataString));
        }

        context.Response.ContentType = "image/png";

        await context.Response.Body.WriteAsync(image, cancellation).ConfigureAwait(false);
    }

    /// <summary>
    /// Reads a composition's nodes, or says which entry it could not read.
    /// </summary>
    /// <remarks>
    /// <b>One reading, three routes.</b> Publishing, drawing and reporting an extent all take
    /// the same body, and a composition that draws has to be a composition that publishes — so
    /// this is written once. It was inlined twice before the third route needed it, which is
    /// the moment [D-46](../../docs/architecture-debt.md) says to stop copying.
    /// </remarks>
    /// <param name="request">The composition.</param>
    /// <param name="composed">The tree, when it reads.</param>
    /// <param name="error">Which entry did not, and why.</param>
    /// <returns>Whether it read.</returns>
    private static bool TryComposition(
        CompositionRequest? request,
        out List<CompositionNode>? composed,
        out string? error)
    {
        composed = null;
        error = null;

        if (request?.Nodes is not { Count: > 0 } nodes)
        {
            error = "A service is not created without layers. Send the layers it is made of — "
                + "there is no empty service to fill in afterwards.";

            return false;
        }

        List<CompositionNode> read = [];
        int at = 0;

        foreach (CompositionNodeRequest node in nodes)
        {
            at++;

            if (node.Group is { Length: > 0 } named)
            {
                List<LayerPublication> children = [];

                foreach (PublishRequest child in node.Layers ?? [])
                {
                    if (!TryReadPublication(child, out LayerPublication? one, out string? bad))
                    {
                        error = $"Entry {at}, in group '{named}': {bad}";
                        return false;
                    }

                    // A table sits beside the service's layers, never in a group — ArcGIS's tree is the layers' (ADR-213).
                    if (one!.GeometryColumn is null)
                    {
                        error = $"Entry {at}, in group '{named}': '{one.Name}' is a table. A table sits beside a service's "
                            + "layers, not inside a group layer; put it outside the group, after the layers.";
                        return false;
                    }

                    children.Add(one!);
                }

                read.Add(new CompositionNode(named, null, children));
                continue;
            }

            if (node.Layer is null)
            {
                error = $"Entry {at} is neither a group nor a layer. A composition holds one or "
                    + "the other.";

                return false;
            }

            if (!TryReadPublication(node.Layer, out LayerPublication? layer, out string? refused))
            {
                error = $"Entry {at}: {refused}";
                return false;
            }

            read.Add(new CompositionNode(null, layer));
        }

        composed = read;

        return true;
    }

    /// <summary>
    /// Where each layer of an unpublished composition is.
    /// </summary>
    /// <remarks>
    /// <b>The same body as the preview, and the same validation.</b> A composition that reports
    /// an extent is a composition that draws and publishes; three readings of one shape would
    /// be three chances for them to disagree about what a valid one is.
    /// </remarks>
    /// <param name="context">The request.</param>
    /// <param name="request">The composition.</param>
    /// <param name="catalog">Where a data source's connection string comes from.</param>
    /// <param name="contexts">The feature sources and their described shapes.</param>
    /// <param name="projector">For reporting every extent in one reference.</param>
    /// <param name="cancellation">The caller's.</param>
    /// <returns>The task.</returns>
    private static async Task CompositionExtentAsync(
        HttpContext context,
        CompositionRequest? request,
        IAdminCatalog catalog,
        ServiceContexts contexts,
        IProjector projector,
        CancellationToken cancellation)
    {
        ArgumentNullException.ThrowIfNull(catalog);
        ArgumentNullException.ThrowIfNull(contexts);

        if (!await Authorize.RequireAsync(context, Privilege.ContentPublishFeatures)
            .ConfigureAwait(false))
        {
            return;
        }

        if (!TryComposition(request, out List<CompositionNode>? composed, out string? bad))
        {
            await Refuse(context, 400, bad!).ConfigureAwait(false);
            return;
        }

        (List<PublishedLayer>? layers, string? why) = await CompositionPreview
            .LayersAsync(composed!, catalog, cancellation).ConfigureAwait(false);

        if (layers is null)
        {
            await Refuse(context, 400, why!).ConfigureAwait(false);
            return;
        }

        int srid = CompositionPreview.ReadReference(
            context.Request.Query["outSR"], request!.Srid, layers);

        (List<(string Name, Envelope Extent)> each, Envelope? all) = await CompositionPreview
            .EachExtentAsync(contexts, layers, srid, projector, cancellation)
            .ConfigureAwait(false);

        await Results.Json(new
        {
            srid,
            all = all is { } whole ? Four(whole) : null,
            layers = each.Select(e => new { name = e.Name, extent = Four(e.Extent) }),
        }).ExecuteAsync(context).ConfigureAwait(false);

        static double[] Four(Envelope e) => [e.MinX, e.MinY, e.MaxX, e.MaxY];
    }

    /// <summary>
    /// Whether this server can project to a reference.
    /// </summary>
    /// <remarks>
    /// <para>
    /// <b>Because the Publish screen lets an operator type one — owner instruction,
    /// 2026-09-06:</b> *"sadece 3 projeksiyon görebiliyorum. kendi istediğimi de girebilmeliyim."*
    /// Three codes in a list is a list of what somebody thought of, not of what the server can
    /// do; PROJ knows thousands and the screen should let any of them be asked for.
    /// </para>
    /// <para>
    /// <b>And answer honestly when it cannot.</b> An input that takes any number and fails at
    /// publish is worse than a list of three: the operator finds out after composing. This is
    /// the question the screen asks while they type.
    /// </para>
    /// </remarks>
    /// <param name="context">The request.</param>
    /// <param name="srid">The EPSG code asked about.</param>
    /// <param name="projector">What knows.</param>
    /// <param name="cancellation">The caller's.</param>
    /// <returns>The task.</returns>
    private static async Task ReferenceKnownAsync(
        HttpContext context,
        int srid,
        IProjector projector,
        CancellationToken cancellation)
    {
        ArgumentNullException.ThrowIfNull(projector);

        if (!await Authorize.RequireAsync(context, Privilege.ContentPublishFeatures)
            .ConfigureAwait(false))
        {
            return;
        }

        if (srid <= 0)
        {
            await Refuse(context, 400, $"'{srid}' is not an EPSG code.").ConfigureAwait(false);
            return;
        }

        bool known = await projector.KnowsAsync(srid, cancellation).ConfigureAwait(false);

        // <b>And which reference it is, not only that it is one — owner instruction,
        // 2026-09-07:</b> *"3857 yazınca web mercator yazıyor ama 4236 yazınca adı çıkmıyor."*
        // The screen knew five names from a constant and was silent about the rest, so an
        // operator typing a code got *yes, usable* and no way to check they had typed the code
        // they meant. 4236 is Hu Tzu Shan 1950 and a typo for 4326 that this now catches.
        string? name = known
            ? (await projector.ReferencesAsync(cancellation).ConfigureAwait(false))
                .FirstOrDefault(r => r.Srid == srid).Name
            : null;

        // <b>The reference's own domain, when there is one.</b> It is what makes *this code is
        // known* useful rather than merely true: a projected reference for another country will
        // draw, and it will draw the operator's data somewhere absurd.
        Envelope? domain = known
            ? await projector.DomainOfAsync(srid, cancellation).ConfigureAwait(false)
            : null;

        await Results.Json(new
        {
            srid,
            known,

            // Empty rather than absent when the projection database cannot be listed: the
            // screen then shows the code, which is where it was before names existed.
            name = string.IsNullOrEmpty(name) ? null : name,
            domain = domain is { } d ? new[] { d.MinX, d.MinY, d.MaxX, d.MaxY } : null,
        }).ExecuteAsync(context).ConfigureAwait(false);
    }

    /// <summary>
    /// The references this server can serve in, filtered by a word or a code.
    /// </summary>
    /// <remarks>
    /// <para>
    /// <b>Owner instruction, 2026-09-07:</b> *"tanımlı tüm srid leri gösterebilir miyiz."* The
    /// Publish screen offered five references by name from a constant in the page and could say
    /// nothing about the six thousand others a deployment's PROJ knows. A box that takes any
    /// code is only half of *let me choose my own*: the other half is being able to find one.
    /// </para>
    /// <para>
    /// <b>Searched rather than listed whole.</b> Six thousand options in a datalist is a control
    /// no browser draws usefully and a payload nobody reads; a word gives the twenty that matter.
    /// The whole list is read once by the projector and searched in memory, so this costs a
    /// string comparison per row rather than a query — measured, because the obvious
    /// implementation asks <c>postgis_srs_all()</c> per keystroke at 1.37 seconds a time.
    /// </para>
    /// <para>
    /// <b>A code matches as a code, and it is ranked first.</b> Somebody typing 5254 wants
    /// EPSG:5254, not the eleven references whose names contain those digits.
    /// </para>
    /// </remarks>
    /// <param name="context">The request.</param>
    /// <param name="projector">What knows.</param>
    /// <param name="cancellation">The caller's.</param>
    /// <returns>The task.</returns>
    private static async Task SearchReferencesAsync(
        HttpContext context,
        IProjector projector,
        CancellationToken cancellation)
    {
        ArgumentNullException.ThrowIfNull(context);
        ArgumentNullException.ThrowIfNull(projector);

        if (!await Authorize.RequireAsync(context, Privilege.ContentPublishFeatures)
            .ConfigureAwait(false))
        {
            return;
        }

        string wanted = (context.Request.Query["q"].ToString() ?? string.Empty).Trim();

        IReadOnlyList<KnownReference> all =
            await projector.ReferencesAsync(cancellation).ConfigureAwait(false);

        IEnumerable<KnownReference> matching = wanted.Length is 0
            ? all
            : all.Where(r =>
                r.Name.Contains(wanted, StringComparison.OrdinalIgnoreCase)
                || r.Srid.ToString(CultureInfo.InvariantCulture)
                    .StartsWith(wanted, StringComparison.Ordinal));

        // <b>Exact code, then codes beginning with it, then EPSG before anybody else, then the
        // name that begins with what was typed.</b> The reference somebody is looking at while
        // they type is the one they typed; after that, a bare code means its EPSG meaning.
        // <b>Measured against the obvious ranking</b>, which was shortest-name-first and put
        // ESRI's `World_Mercator` above `WGS 84 / Pseudo-Mercator` for a search of *mercator* —
        // a list whose first answer is not the one everybody means is a list nobody reads twice.
        KnownReference[] answer = [.. matching
            .OrderBy(r => Code(r) == wanted ? 0 : 1)
            .ThenBy(r => wanted.Length is not 0
                && Code(r).StartsWith(wanted, StringComparison.Ordinal) ? 0 : 1)
            .ThenBy(r => string.Equals(r.Authority, "EPSG", StringComparison.OrdinalIgnoreCase)
                ? 0 : 1)
            .ThenBy(r => wanted.Length is not 0
                && r.Name.StartsWith(wanted, StringComparison.OrdinalIgnoreCase) ? 0 : 1)
            .ThenBy(r => wanted.Length is 0 ? 0 : r.Name.Length)
            .ThenBy(r => r.Srid)
            .Take(SearchCeiling)];

        static string Code(KnownReference r) =>
            r.Srid.ToString(CultureInfo.InvariantCulture);

        await Results.Json(new
        {
            total = all.Count,
            matched = matching.Count(),
            references = answer.Select(r => new { srid = r.Srid, name = r.Name, authority = r.Authority }),
        }).ExecuteAsync(context).ConfigureAwait(false);
    }

    /// <summary>
    /// How many references one search answers with.
    /// </summary>
    /// <remarks>
    /// <b>A datalist is read, not scrolled.</b> Twenty is more than fits on the screen under the
    /// box and few enough that the browser draws them all; the count of what matched is sent
    /// beside them so the screen can say when there is more rather than pretending there is not.
    /// </remarks>
    private const int SearchCeiling = 20;

    /// <summary>
    /// Answers the address an empty service used to be created at.
    /// </summary>
    /// <remarks>
    /// <para>
    /// <b>A service is not created without layers — owner decision, 2026-09-06:</b>
    /// <i>"hayır. katmansız servis yaratılamaz."</i>
    /// <see href="../../docs/adr/ADR-057-composing-and-publishing-a-service.md">ADR-057</see>
    /// condition 4. What this endpoint made was a container with a name in it, and the two acts
    /// that filled it — adding groups, then publishing layers naming a group by a numeric index —
    /// were separate calls in an order the API knew and nobody else did. A design review called
    /// that shape <i>the API rendered as a form</i>; <c>POST /admin/publish</c> takes the whole
    /// composition in one request and is the only way in now.
    /// </para>
    /// <para>
    /// <b>It refuses rather than disappearing.</b> A route that is unmapped answers 404, which
    /// tells a caller their URL is wrong — and it is not wrong, it is retired. The sentence names
    /// the replacement, because a caller who has this address written down is exactly the reader
    /// who needs to be told where it went.
    /// </para>
    /// <para>
    /// <b>Empty services still exist, and that is not a contradiction.</b> ADR-057 §5h: unpublishing
    /// the last layer of a service leaves the container, which is why
    /// <c>POST /admin/featureservices/sweep</c> and D-54 are still here. <i>Created</i> is the act
    /// this refuses; <i>exists</i> is a state that arrives by removal and is answered by removal.
    /// </para>
    /// <para>
    /// <b>Amended 2026-11-02, owner decision (<i>"Boş servise izin ver"</i>), ADR-257 §11.</b> The portal's
    /// <c>createService</c> now makes an empty hosted service, because the ArcGIS API for Python's
    /// <c>create_service</c> and <c>create_view</c> fill one afterwards with <c>addToDefinition</c> and cannot be
    /// sent any other way. This address stays retired: Studio and Server compose a service with its layers, and the
    /// empty one is the ArcGIS client protocol's, reached through that protocol's door.
    /// </para>
    /// </remarks>
    /// <param name="context">The request.</param>
    /// <returns>The task.</returns>
    private static async Task CreateServiceAsync(HttpContext context)
    {
        if (!await Authorize.RequireAsync(context, Privilege.ContentPublishFeatures)
            .ConfigureAwait(false))
        {
            return;
        }

        await Refuse(
            context, 400,
            "A service is not created without layers. This address made an empty container to "
            + "fill in afterwards and no longer does — send the whole composition to "
            + "POST /admin/publish instead: its name, its folder, and the layers and groups it "
            + "is made of, in one request. An ArcGIS client that makes a service empty and adds its layers "
            + "after uses the portal's createService and the service's addToDefinition.").ConfigureAwait(false);
    }

    /// <summary>
    /// Creates a group layer inside a service.
    /// </summary>
    /// <remarks>
    /// <para>
    /// <b>Publishing, not administration.</b> Adding a group is arranging your
    /// own content, which is what <c>content:publishFeatures</c> covers — the
    /// same privilege that put the layers there. Requiring an administrative
    /// privilege to tidy them into folders would mean the person who published
    /// three layers cannot group them.
    /// </para>
    /// <para>
    /// <b>A bad parent is refused by the database, and the message says so
    /// plainly.</b> The foreign key requires the parent index to name a group in
    /// the same service, so naming a feature layer as a parent — which no client
    /// knows how to draw — cannot be written at all.
    /// </para>
    /// </remarks>
    private static async Task CreateGroupLayerAsync(
        HttpContext context,
        string name,
        GroupLayerRequest request,
        IAdminCatalog catalog,
        IAuditLog audit,
        PostgresLayerCatalog owners,
        CancellationToken cancellation)
    {
        ArgumentNullException.ThrowIfNull(request);

        if (!await Authorize.RequireAsync(context, Privilege.ContentPublishFeatures)
            .ConfigureAwait(false))
        {
            return;
        }

        if (string.IsNullOrWhiteSpace(request.Name))
        {
            await Refuse(context, 400, "'name' is required.").ConfigureAwait(false);
            return;
        }

        // ADR-075: whose service it is — the privilege above never asked.
        if (!await ManagesServiceAsync(
                context, owners, string.IsNullOrWhiteSpace(request.Folder) ? null : request.Folder.Trim(),
                name, "add a group layer to", cancellation).ConfigureAwait(false))
        {
            return;
        }

        try
        {
            GroupLayerAddress? created = await catalog.CreateGroupLayerAsync(
                string.IsNullOrWhiteSpace(request.Folder) ? null : request.Folder.Trim(),
                name,
                request.Name.Trim(),
                request.ParentLayerId,
                cancellation).ConfigureAwait(false);

            if (created is not { } address)
            {
                await Refuse(context, 404,
                    $"No service '{name}'"
                    + (string.IsNullOrWhiteSpace(request.Folder)
                        ? " at the root. Pass 'folder' if it is in one, e.g. \"hosted\"."
                        : $" in folder '{request.Folder}'.")).ConfigureAwait(false);
                return;
            }

            await AuditAsync(
                context, audit, "service.group.create", $"{name}/{address.LayerIndex}",
                Detail(new { group = request.Name, parent = request.ParentLayerId }),
                succeeded: true, cancellation).ConfigureAwait(false);

            await Results.Json(
                new
                {
                    id = address.Id,
                    name = request.Name,
                    layerId = address.LayerIndex,
                    parentLayerId = request.ParentLayerId ?? -1,
                    type = "Group Layer",
                },
                statusCode: StatusCodes.Status201Created)
                .ExecuteAsync(context).ConfigureAwait(false);
        }
        catch (PostgresException e) when (e.SqlState is "23503" or "23514")
        {
            await AuditAsync(
                context, audit, "service.group.create", name,
                Detail(new { sqlState = e.SqlState }), succeeded: false, cancellation)
                .ConfigureAwait(false);

            await Refuse(context, 400,
                e.SqlState == "23503"
                    ? $"Layer {request.ParentLayerId} of '{name}' is not a group layer, or does "
                      + "not exist. A group can only be nested inside another group — a feature "
                      + "layer cannot contain anything, and no client would know how to draw it."
                    : "A group layer cannot be its own parent.").ConfigureAwait(false);
        }
    }

    /// <summary>
    /// Sets a layer's tile cache lifetime.
    /// </summary>
    /// <remarks>
    /// <para>
    /// <b>D-25, and the number is domain knowledge rather than tuning.</b>
    /// [ADR-010](../../docs/adr/ADR-010-caching.md) §5.3 says volatility is a
    /// per-layer property set by the administrator, and A-028 records why: a
    /// cadastral layer changes twice a year, an incident layer changes every
    /// minute, and nobody but the person who publishes them knows which is
    /// which. Until now it was one global hour, wrong in both directions.
    /// </para>
    /// <para>
    /// <b>Publishing, not administration.</b> Whoever published the layer knows
    /// how often it changes; requiring a server administrator to set it would
    /// put the decision with the person who has the least information.
    /// </para>
    /// </remarks>
    private static async Task SetCacheLifetimeAsync(
        HttpContext context,
        string name,
        CacheLifetimeRequest request,
        IAdminCatalog catalog,
        IAuditLog audit,
        PostgresLayerCatalog owners,
        CancellationToken cancellation)
    {
        ArgumentNullException.ThrowIfNull(request);

        if (!await Authorize.RequireAsync(context, Privilege.ContentPublishTiles)
            .ConfigureAwait(false))
        {
            return;
        }

        // ADR-075: whose layer it is — the privilege above never asked. And the write below takes the
        // layer this answered with, not its name: D-276.
        if (await ManagedLayerAsync(context, owners, name, "set the cache lifetime of", cancellation).ConfigureAwait(false)
            is not { } layer)
        {
            return;
        }

        (bool secondsSent, int? seconds, string? secondsWrong) = SecondsIn(request.Seconds, "seconds");
        (bool staleSent, int? staleSeconds, string? staleWrong) = SecondsIn(request.StaleSeconds, "staleSeconds");

        if ((secondsWrong ?? staleWrong) is { } wrong)
        {
            await Refuse(context, 400, wrong).ConfigureAwait(false);
            return;
        }

        // The old contract, kept whole: a body naming neither field is `{"seconds": null}`.
        if (!secondsSent && !staleSent)
        {
            secondsSent = true;
        }

        if (secondsSent
            && !await catalog.SetCacheLifetimeAsync(layer.Id, seconds, cancellation).ConfigureAwait(false))
        {
            await Refuse(context, 404, $"No layer '{name}'.").ConfigureAwait(false);
            return;
        }

        if (staleSent
            && !await catalog.SetStaleLimitAsync(layer.Id, staleSeconds, cancellation).ConfigureAwait(false))
        {
            await Refuse(context, 404, $"No layer '{name}'.").ConfigureAwait(false);
            return;
        }

        await AuditAsync(
            context, audit, "layer.cache", name,
            secondsSent && staleSent ? Detail(new { seconds, staleSeconds })
                : staleSent ? Detail(new { staleSeconds })
                : Detail(new { seconds }),
            succeeded: true, cancellation).ConfigureAwait(false);

        string? lifetimeNote = !secondsSent ? null : seconds switch
        {
            null => "This layer now uses the server's default tile lifetime.",
            0 => "Tiles for this layer are never served from cache, and Cache-Control says "
                 + "no-store so nothing downstream keeps one either.",
            _ => "Tiles for this layer expire after this many seconds, here and in every "
                 + "cache downstream — the same number is sent as Cache-Control max-age. "
                 + "Nothing was purged: changing freshness does not make a cached tile wrong.",
        };

        string? staleNote = !staleSent ? null : staleSeconds switch
        {
            null => "While this layer's data source cannot build a tile, the cached copy may stand in for up to "
                    + "the server's own limit past its lifetime (Graticula:TileStaleIfErrorHours).",
            0 => "While this layer's data source cannot build a tile, the tile is refused rather than served "
                 + "past its lifetime.",
            _ => "While this layer's data source cannot build a tile, a cached copy up to this many seconds past "
                 + "its lifetime stands in for it, marked X-Tile-Cache: STALE. A tile an edit or a refresh removed "
                 + "is never served this way.",
        };

        await Results.Json(new
        {
            name,
            cacheSeconds = secondsSent ? seconds : layer.CacheLifetime is { } kept ? (int?)kept.TotalSeconds : null,
            staleSeconds = staleSent ? staleSeconds : layer.StaleLimit is { } held ? (int?)held.TotalSeconds : null,
            note = string.Join(" ", new[] { lifetimeNote, staleNote }.Where(n => n is not null)),
        }).ExecuteAsync(context).ConfigureAwait(false);
    }

    /// <summary>
    /// A number of seconds from a JSON property: whether it was sent at all, the number or null, and the refusal
    /// when it is neither — for <see cref="CacheLifetimeRequest"/>, where absent and null mean different things.
    /// </summary>
    /// <param name="value">The property as it arrived; <see cref="JsonValueKind.Undefined"/> when it did not.</param>
    /// <param name="field">Its name, for the refusal.</param>
    /// <returns>Sent, the value, and the sentence refusing it or null.</returns>
    internal static (bool Sent, int? Value, string? Wrong) SecondsIn(JsonElement value, string field) =>
        value.ValueKind switch
        {
            JsonValueKind.Undefined => (false, null, null),
            JsonValueKind.Null => (true, null, null),
            JsonValueKind.Number when value.TryGetInt32(out int seconds) && seconds >= 0 => (true, seconds, null),
            _ => (true, null,
                $"'{field}' must be a whole number of seconds, 0 or more, or null for the server's own figure. "
                + "Use 0 for 'never', and leave the property out to keep what the layer has."),
        };

    /// <summary>
    /// Declares which column carries a layer's time.
    /// </summary>
    /// <remarks>
    /// <para>
    /// <b>[Q-129](../../docs/open-questions.md), and it is a publisher's fact.</b>
    /// The dimension was derived from the schema — one <c>Date</c> column or no
    /// dimension — which is right for a table with one date and wrong in both
    /// directions for a table with two. `created_at` and `observed_at` published
    /// nothing, which is honest and useless; a table with only `created_at`
    /// published an animation of when rows were inserted, which looks exactly like
    /// an animation of when things happened. Nobody but the person who published
    /// the layer knows which column is which.
    /// </para>
    /// <para>
    /// <b>Checked here and stored anyway when it does not hold.</b> The response
    /// says whether the column is there and is a date, because this is the moment
    /// somebody is reading. It is still stored: a registered table's schema drifts
    /// under us (A-023), so a publisher may reasonably declare a column ahead of a
    /// migration, and refusing would make this endpoint depend on a describe that
    /// can fail for reasons that have nothing to do with the declaration.
    /// </para>
    /// <para>
    /// <b><c>content:publishFeatures</c>, like the symbology.</b> Which column is
    /// time is a statement about what the data means, and that belongs with whoever
    /// published it.
    /// </para>
    /// </remarks>
    private static async Task SetTimeFieldAsync(
        HttpContext context,
        string name,
        TimeFieldRequest request,
        PostgresLayerCatalog layers,
        ServiceContexts contexts,
        IAdminCatalog catalog,
        IAuditLog audit,
        CancellationToken cancellation)
    {
        ArgumentNullException.ThrowIfNull(request);

        if (!await Authorize.RequireAsync(context, Privilege.ContentPublishFeatures)
            .ConfigureAwait(false))
        {
            return;
        }

        string? field = request.Field?.Trim();

        field = field is { Length: > 0 } ? field : null;

        if (field is { Length: > 63 })
        {
            await Refuse(
                context, 400,
                $"'{field}' is {field.Length} characters. A column name is at most 63, which is "
                + "PostgreSQL's own limit, so this cannot be naming a column that exists.")
                .ConfigureAwait(false);

            return;
        }

        // D-109: an ambiguous name is refused rather than resolved by sort order.
        if (await ManagedLayerAsync(context, layers, name, "set the time field of", cancellation).ConfigureAwait(false)
            is not { } layer)
        {
            await AuditAsync(
                context, audit, "layer.timeField", name, Detail(new { found = false }),
                succeeded: false, cancellation).ConfigureAwait(false);

            return;
        }

        // The layer the check answered with, not its name — D-276.
        if (!await catalog.SetTimeFieldAsync(layer.Id, field, cancellation).ConfigureAwait(false))
        {
            await Refuse(context, 404, $"No layer '{name}'.").ConfigureAwait(false);
            return;
        }

        await RaiseLayerDefinitionChangedAsync(context, layer, cancellation, "timeInfo").ConfigureAwait(false);

        // <b>The shape this layer is serving from is cached.</b> Nothing here changes
        // the columns, but the dimension is measured per layer and held for five
        // minutes, so a declaration made now would otherwise take that long to show
        // up in a capabilities document.
        contexts.Forget(layer);

        bool holds = true;
        string? resolved = null;

        // <b>Best effort, and a failure here is not a failure of the declaration.</b>
        // The source may be unreachable; the declaration is already stored and the
        // read path checks it again on every request.
        try
        {
            (_, Graticula.Features.LayerDescription described) =
                await contexts.GetAsync(layer, cancellation).ConfigureAwait(false);

            holds = Graticula.Api.Wms.TimeDimension.DeclarationHolds(described.Fields, field);
            resolved = Graticula.Api.Wms.TimeDimension.FieldOf(described.Fields, field);
        }
        catch (Exception e) when (e is not OperationCanceledException)
        {
            holds = true;
        }

        await AuditAsync(
            context, audit, "layer.timeField", name,
            Detail(new { field, holds }),
            succeeded: true, cancellation).ConfigureAwait(false);

        await Results.Json(new
        {
            name,
            timeField = field,
            declarationHolds = holds,
            dimensionOver = resolved,
            note = field is null
                ? "This layer's time dimension is derived again: its one date column, or no "
                  + "dimension when it has none or several."
                : holds
                    ? $"`{field}` carries this layer's time. WMS `TIME` and the OGC API "
                      + "`datetime` filter both use it, and the capabilities document publishes "
                      + "its extent."
                    : $"Stored, but `{field}` is not a date column on this layer today, so the "
                      + "dimension falls back to the derived one. Declaring a column before the "
                      + "schema has it is allowed; if that was not the intention, check the "
                      + "spelling against the layer's fields.",
        }).ExecuteAsync(context).ConfigureAwait(false);
    }

    /// <summary>Every service that is not a layer, and how it is shared.</summary>
    private static async Task ListSystemServicesAsync(
        HttpContext context, PostgresSystemServices services, CancellationToken cancellation)
    {
        // Reading the list is an administrative act: it enumerates services
        // regardless of their sharing, which is exactly what the directory does
        // not do.
        if (!await Authorize.RequireAsync(context, Privilege.AdminManageServer).ConfigureAwait(false))
        {
            return;
        }

        await Results.Json(new
        {
            services = (await services.ListAsync(cancellation).ConfigureAwait(false))
                .Select(s => new
                {
                    s.Name,
                    s.Kind,
                    s.Folder,
                    sharing = PostgresSharing(s.Sharing),
                    status = Wire(s.Status),
                }),
        }).ExecuteAsync(context).ConfigureAwait(false);
    }

    /// <summary>Changes who may use a service that has no layer.</summary>
    /// <remarks>
    /// <b>The same privileges as a layer's sharing, for the same reason.</b>
    /// Opening the geometry service to the public is the same act as opening a
    /// layer to the public — it makes a server resource reachable without an
    /// account — so it takes <c>sharing:shareToPublic</c>, not a separate
    /// administrative privilege that would let one be granted without the other.
    /// </remarks>
    /// <summary>Reads back the stored style, or says there is none.</summary>
    /// <summary>
    /// The canonical symbology document, and both faces derived from it.
    /// </summary>
    /// <remarks>
    /// <para>
    /// <b>Returns the derived <c>drawingInfo</c> beside the canonical document, and
    /// the losses with it.</b> ADR-033 §5e says the feature face is honest about its
    /// subset; a reader who can see only the canonical document cannot tell what an
    /// ArcGIS client will actually receive, which is the question an operator has.
    /// </para>
    /// <para>
    /// <b>An unstyled layer answers with the generated appearance and says so</b> —
    /// §5b makes that a real answer with a version of 0, rather than an absence.
    /// </para>
    /// </remarks>
    private static async Task GetSymbologyAsync(
        HttpContext context,
        string name,
        IAdminCatalog catalog,
        PostgresLayerCatalog owners,
        CancellationToken cancellation)
    {
        if (!await Authorize.RequireAsync(context, Privilege.ContentPublishFeatures)
                .ConfigureAwait(false))
        {
            return;
        }

        // Sharing governs reading, on this surface too — ADR-018 §3b. And the document read is the
        // one this check answered for: a name read on its own took the first layer of several (D-276).
        if (await ReadableLayerAsync(context, owners, name, cancellation).ConfigureAwait(false)
            is not { } readable)
        {
            return;
        }

        // A table draws nothing, so it has no symbology to read or write (ADR-213).
        if (await RefusedAsTableAsync(context, readable).ConfigureAwait(false))
        {
            return;
        }

        if (await catalog.FindLayerForSymbologyAsync(readable.Id, cancellation).ConfigureAwait(false)
            is not { } layer)
        {
            await Refuse(context, 404, $"No layer '{name}'.").ConfigureAwait(false);
            return;
        }

        if (layer.Symbology is not { } canonical)
        {
            await Results.Json(new
            {
                name = layer.Name,
                service = layer.ServiceName,
                serviceFolder = layer.ServiceFolder,
                geometry = layer.Geometry.ToString(),
                stored = false,

                // Zero, exactly as ADR-033 §5b asks: a generated appearance is
                // reported as generated rather than presented as somebody's choice.
                version = 0,

                // <b>The generated appearance as CIM, not as null (ADR-052).</b> The editor
                // authors CIM now, and a form that filled itself from the derived
                // `drawingInfo` would flatten a stack the moment anybody pressed Store. It is
                // built by running the generated `drawingInfo` through the same conversion a
                // paste takes, so there is one implementation of that reading rather than a
                // second one here.
                symbology = GeneratedCim(layer.Name, layer.Geometry),
                drawingInfo = FeatureServerMetadataWriter.DrawingInfo(layer.Name, layer.Geometry),
                losses = Array.Empty<string>(),
                note = "This layer has no stored symbology, so both faces draw it in the "
                    + "generated appearance — deterministic from the layer's name, the same "
                    + "colour tomorrow and on another deployment.",
            }).ExecuteAsync(context).ConfigureAwait(false);

            return;
        }

        DerivedDrawingInfo derived;

        try
        {
            derived = SymbologyConversion.ToDrawingInfo(canonical, layer.Name, layer.Geometry);
        }
        catch (SymbologyException e)
        {
            // <b>A stored document that cannot be derived is reported, not hidden.</b>
            // It can only happen if a document written by an older build is read by a
            // newer one, and a reader who sees the canonical form and no drawingInfo
            // with no explanation would go looking in the wrong place.
            await Results.Json(new
            {
                name = layer.Name,
                service = layer.ServiceName,
                serviceFolder = layer.ServiceFolder,
                geometry = layer.Geometry.ToString(),
                stored = true,
                version = 1,
                symbology = System.Text.Json.JsonSerializer.Deserialize<
                    System.Text.Json.JsonElement>(canonical),
                drawingInfo = (object?)null,
                losses = new[] { e.Message },
                note = "The stored document could not be projected onto an Esri renderer, so the "
                    + "feature face falls back to the generated appearance.",
            }).ExecuteAsync(context).ConfigureAwait(false);

            return;
        }

        await Results.Json(new
        {
            name = layer.Name,
            service = layer.ServiceName,
            serviceFolder = layer.ServiceFolder,
            geometry = layer.Geometry.ToString(),
            stored = true,
            version = 1,
            symbology = System.Text.Json.JsonSerializer.Deserialize<
                System.Text.Json.JsonElement>(canonical),
            drawingInfo = derived.DrawingInfo,
            losses = derived.Losses,
            styleLosses = TileStyleLosses(canonical, layer.Name, layer.Geometry, derived.Losses),
            note = derived.Losses.Count == 0
                ? "Everything in this style survives on both faces."
                : "The tile face draws the canonical document; the list above is what the "
                    + "feature face cannot express.",
        }).ExecuteAsync(context).ConfigureAwait(false);
    }


    /// <summary>
    /// What the tile face's published style cannot carry, beyond what the feature face already
    /// reported.
    /// </summary>
    /// <remarks>
    /// <b>Its own list, because it answers a different question</b> — D-280. The tile style is
    /// spread into one filtered layer per class so that ArcGIS Pro draws it; when a renderer has
    /// too many classes for that, the style keeps its `match` and Pro draws nothing, and the
    /// only place an operator can learn that before a client does is here. Kept apart from
    /// `losses`, which is the feature face's list and what the console's badge counts, so that
    /// adding a face did not change the meaning of the list every existing reader already reads.
    /// </remarks>
    /// <param name="canonical">The stored document.</param>
    /// <param name="name">The layer, which the style's source layer is named after.</param>
    /// <param name="geometry">What the layer is made of.</param>
    /// <param name="already">What the feature face already said, so it is not said twice.</param>
    /// <returns>The sentences, possibly none.</returns>
    private static string[] TileStyleLosses(
        string canonical, string name, GeometryKind geometry, IReadOnlyCollection<string> already)
    {
        try
        {
            return [.. SymbologyConversion.ToStyle(canonical, name, geometry).Losses
                .Where(l => !already.Contains(l, StringComparer.Ordinal))];
        }
        catch (SymbologyException e)
        {
            return [e.Message];
        }
    }

    /// <summary>
    /// The generated appearance as a CIM renderer, for a layer that has stored none.
    /// </summary>
    /// <remarks>
    /// <b>Derived from the generated `drawingInfo` rather than built here.</b> That keeps one
    /// implementation of *what the generated appearance is*; a second one would drift, and the
    /// drift would show as an editor whose first draw differs from the map beside it.
    /// </remarks>
    /// <param name="name">The layer.</param>
    /// <param name="geometry">What it is made of.</param>
    /// <returns>The renderer, or null when it cannot be built.</returns>
    private static System.Text.Json.Nodes.JsonObject? GeneratedCim(
        string name, GeometryKind geometry)
    {
        try
        {
            System.Text.Json.Nodes.JsonNode drawing =
                System.Text.Json.Nodes.JsonNode.Parse(
                    System.Text.Json.JsonSerializer.Serialize(
                        FeatureServerMetadataWriter.DrawingInfo(name, geometry)))!;

            return CimEsri
                .FromDrawingInfo((System.Text.Json.Nodes.JsonObject)drawing, geometry)
                .Renderer;
        }
        catch (SymbologyException)
        {
            // <b>Null rather than a refusal.</b> The generated appearance is this server's own
            // and cannot normally fail to convert; if it ever does, the page still opens and
            // says the layer is generated, which is more useful than a 500.
            return null;
        }
    }

    /// <summary>
    /// Builds a classified renderer from a field and a method, as CIM.
    /// </summary>
    /// <remarks>
    /// <para>
    /// <b>[ADR-052](../../docs/adr/ADR-052-the-canonical-symbology-document-is-cim.md)
    /// §3.13.</b> The editor knew how to draw a class and not how to find one. Choosing *by the
    /// value of a field* made one class whose value was the empty string; choosing *by ranges of
    /// a number* made one bound of zero and an <i>Add a class</i> button that added one to it.
    /// The values were always a query away and nothing asked.
    /// </para>
    /// <para>
    /// <b>A GET, deliberately.</b> It computes and stores nothing — the answer goes into the
    /// form, and the operator still presses <i>Store</i>. That also means the console's test
    /// harness, which traps every write, can exercise this the way a person does.
    /// </para>
    /// </remarks>
    private static async Task ClassifyAsync(
        HttpContext context,
        string name,
        IAdminCatalog catalog,
        PostgresLayerCatalog layers,
        ServiceContexts contexts,
        CancellationToken cancellation)
    {
        if (!await Authorize.RequireAsync(context, Privilege.ContentPublishFeatures)
                .ConfigureAwait(false))
        {
            return;
        }

        // <b>Resolved first, and read by what it resolved to — D-276.</b> The name was read on its own
        // here and the layer resolved again further down, so with two layers of one name the classes
        // could be built from one layer's rows and the other's geometry. Resolving first also means a
        // layer the caller may not read is refused before its field is judged.
        if (await ReadableLayerAsync(context, layers, name, cancellation).ConfigureAwait(false)
            is not { } layer)
        {
            return;
        }

        // A table draws nothing, so it has no symbology to read or write (ADR-213).
        if (await RefusedAsTableAsync(context, layer).ConfigureAwait(false))
        {
            return;
        }

        if (await catalog.FindLayerForSymbologyAsync(layer.Id, cancellation).ConfigureAwait(false)
            is not { } symbolised)
        {
            await Refuse(context, 404, $"No layer '{name}'.").ConfigureAwait(false);
            return;
        }

        string field = context.Request.Query["field"].ToString();
        string kind = context.Request.Query["type"].ToString();

        if (string.IsNullOrWhiteSpace(field))
        {
            await Refuse(context, 400, "`field` is required: it is what the classes are of.")
                .ConfigureAwait(false);
            return;
        }

        System.Text.Json.Nodes.JsonObject asked;
        bool numeric = false;

        try
        {
                if (kind.Equals("uniqueValue", StringComparison.OrdinalIgnoreCase))
            {
                // <b>Up to three, comma separated.</b> ArcGIS classifies by three fields at once
                // and Map Viewer's own panel lets you add them one at a time; a classification
                // of *land use within district* is two fields, and offering one was offering
                // half the renderer. ADR-052 §3.17.
                System.Text.Json.Nodes.JsonArray several = [];

                foreach (string one in field.Split(
                    ',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
                {
                    several.Add(one);
                }

                asked = new System.Text.Json.Nodes.JsonObject
                {
                    ["type"] = "uniqueValueDef",
                    ["uniqueValueFields"] = several,
                    ["fieldDelimiter"] =
                        context.Request.Query["delimiter"].ToString() is { Length: > 0 } between
                            ? between
                            : ", ",
                };
            }
            else if (kind.Equals("classBreaks", StringComparison.OrdinalIgnoreCase))
            {
                numeric = true;

                asked = new System.Text.Json.Nodes.JsonObject
                {
                    ["type"] = "classBreaksDef",
                    ["classificationField"] = field,
                    ["classificationMethod"] =
                        EsriMethod(context.Request.Query["method"].ToString()),
                    ["breakCount"] =
                        Whole(context.Request.Query["classes"].ToString(), 5, "classes"),
                    ["classificationIntervalSize"] =
                        Whole(context.Request.Query["interval"].ToString(), 1, "interval"),
                };
            }
            else
            {
                await Refuse(
                    context, 400,
                    $"`type` of '{kind}' is neither `uniqueValue` nor `classBreaks`.")
                    .ConfigureAwait(false);
                return;
            }
        }
        catch (SymbologyException badNumber)
        {
            await Refuse(context, 400, badNumber.Message).ConfigureAwait(false);
            return;
        }

        (Graticula.Features.IFeatureSource source,
            Graticula.Features.LayerDescription described) =
            await contexts.GetAsync(layer, cancellation).ConfigureAwait(false);

        // <b>Checked here, before the database is asked to average a name.</b> Classifying by
        // ranges runs `avg`, `stddev` and `percentile_cont` over the column; over text those do
        // not exist, and PostgreSQL says so with a 42883 that this server used to read as *PostGIS
        // may not be installed*. `ErrorResponse` no longer misdiagnoses it — but a sentence about
        // an undefined function is still a worse answer than one naming the field and its type,
        // and a caller reaching this has made a plain mistake with a plain explanation.
        if (numeric)
        {
            Graticula.Features.FieldDescription? column = null;

            foreach (Graticula.Features.FieldDescription one in described.Fields)
            {
                if (one.Name.Equals(field.Trim(), StringComparison.OrdinalIgnoreCase))
                {
                    column = one;
                    break;
                }
            }

            if (column is { } found && !Countable(found.Type))
            {
                await Refuse(
                    context, 400,
                    $"'{field}' holds {found.Type.ToString().ToLowerInvariant()} values, and "
                    + "classifying by ranges needs a number — the classes are arithmetic on the "
                    + "column. Classify by the value of the field instead, or pick a numeric one.")
                    .ConfigureAwait(false);
                return;
            }
        }

        try
        {
            System.Text.Json.Nodes.JsonObject renderer = await GenerateRendererEndpoints
                .BuildAsync(asked, source, described, symbolised.Geometry, cancellation)
                .ConfigureAwait(false);

            // <b>Through the same conversion a paste takes.</b> The builder answers in Esri's
            // vocabulary because that is what the REST operation must return; the editor holds
            // CIM. Converting here rather than in the browser means one reading of `drawingInfo`
            // rather than two that can drift.
            CimWrite written = CimEsri.FromDrawingInfo(
                new System.Text.Json.Nodes.JsonObject { ["renderer"] = renderer },
                symbolised.Geometry);

            await Results.Json(new
            {
                name = symbolised.Name,
                field,
                symbology = System.Text.Json.JsonSerializer.Deserialize<
                    System.Text.Json.JsonElement>(written.Renderer.ToJsonString()),
                losses = written.Losses,
            }).ExecuteAsync(context).ConfigureAwait(false);
        }
        catch (SymbologyException why)
        {
            await Refuse(context, 400, why.Message).ConfigureAwait(false);
        }
    }

    /// <summary>Whether a field's values can be averaged and ordered.</summary>
    /// <param name="type">The column's type.</param>
    /// <returns>True when a range classification can be computed over it.</returns>
    /// <remarks>
    /// <b>A date is countable and a boolean is not.</b> Dates order and average — a
    /// classification by decade is a real map — while a column of two values has nothing a
    /// range means. `Unknown` is left out because it is rendered as text.
    /// </remarks>
    private static bool Countable(Graticula.Features.FieldType type) => type is
        Graticula.Features.FieldType.SmallInteger
        or Graticula.Features.FieldType.Integer
        or Graticula.Features.FieldType.BigInteger
        or Graticula.Features.FieldType.Single
        or Graticula.Features.FieldType.Double
        or Graticula.Features.FieldType.Date;

    /// <summary>
    /// Reads a request body up to a bound, and says whether there was more.
    /// </summary>
    /// <remarks>
    /// <b>The two callers of this both used to stop at the bound and hand on what they had.</b>
    /// That is the worst of both: the memory is spent and the document is a lie. A parser then
    /// reports the cut as a syntax error — *there is an open object that should be closed* — and
    /// the operator goes looking for a bracket they never left out. Found 2026-09-04 by the owner
    /// pressing Store on a classification this server had generated for them.
    /// </remarks>
    /// <param name="context">The request.</param>
    /// <param name="limit">The most characters to accept.</param>
    /// <param name="cancellation">The caller's.</param>
    /// <returns>The body, and whether it was longer than the bound.</returns>
    private static async Task<(string Body, bool Longer)> BoundedBodyAsync(
        HttpContext context, int limit, CancellationToken cancellation)
    {
        using System.IO.StreamReader reader = new(context.Request.Body);

        // One past the limit, so a body exactly at it is accepted and one over is seen.
        char[] buffer = new char[limit + 1];
        int read = 0;

        while (read < buffer.Length)
        {
            int got = await reader
                .ReadAsync(buffer.AsMemory(read, buffer.Length - read), cancellation)
                .ConfigureAwait(false);

            if (got == 0)
            {
                break;
            }

            read += got;
        }

        return read > limit
            ? (string.Empty, true)
            : (new string(buffer, 0, read), false);
    }

    /// <summary>The console's method name, in Esri's spelling.</summary>
    /// <remarks>
    /// <b>Three vocabularies for one list of seven, and this is the second hop.</b> The console
    /// sends CIM's spelling because that is what the stored document will say; the REST operation
    /// takes Esri's. Mapping here rather than in the browser keeps the console ignorant of a
    /// vocabulary it has no other reason to know.
    /// </remarks>
    /// <param name="cim">What the console asked for.</param>
    /// <returns>The Esri name.</returns>
    private static string EsriMethod(string cim) => cim switch
    {
        "EqualInterval" => "esriClassifyEqualInterval",
        "DefinedInterval" => "esriClassifyDefinedInterval",
        "GeometricalInterval" => "esriClassifyGeometricalInterval",
        "StandardDeviation" => "esriClassifyStandardDeviation",
        "Quantile" => "esriClassifyQuantile",
        _ => "esriClassifyNaturalBreaks",
    };

    /// <summary>A whole number from the query string, or a default when it was not sent.</summary>
    /// <remarks>
    /// <b>Absent takes the default; present and wrong is refused.</b> The first version treated
    /// any value that did not parse to a positive number as absent, so `classes=0` was quietly
    /// rewritten to five and reported as success — indistinguishable from having asked for five.
    /// `classes=99` was refused clearly by the classifier, and `classes=0` was not refused at
    /// all, which is the worse of the two by a distance: a confident answer built from a number
    /// nobody chose. Found by a design review on 2026-09-04.
    /// </remarks>
    /// <param name="text">What the caller sent, possibly nothing.</param>
    /// <param name="fallback">What to use when they sent nothing.</param>
    /// <param name="what">The parameter's name, for the refusal.</param>
    /// <returns>The number.</returns>
    /// <exception cref="SymbologyException">It was sent and is not a positive whole number.</exception>
    private static int Whole(string text, int fallback, string what)
    {
        if (string.IsNullOrWhiteSpace(text))
        {
            return fallback;
        }

        if (int.TryParse(text, System.Globalization.NumberStyles.Integer,
                System.Globalization.CultureInfo.InvariantCulture, out int value)
            && value > 0)
        {
            return value;
        }

        throw new SymbologyException(
            $"`{what}` of '{text}' is not a positive whole number. Leave it out to take the "
            + $"default of {fallback}.");
    }

    /// <summary>
    /// Draws a layer with a symbology that is not stored, and answers a PNG.
    /// </summary>
    /// <remarks>
    /// <para>
    /// <b>The same privilege as storing one.</b> It renders the layer's own features, so it is
    /// exactly as revealing as the thumbnail, and it is offered only to somebody who could have
    /// stored the document and looked at the result anyway.
    /// </para>
    /// <para>
    /// <b>Nothing is written and nothing is cached.</b> The candidate is converted the way a
    /// `PUT` would convert it — so a `drawingInfo` pasted from ArcGIS previews as it would
    /// store — and then thrown away. A cache here would hold pictures of documents that do not
    /// exist.
    /// </para>
    /// <para>
    /// <b>A refusal is a status and a sentence, because the caller is a form.</b> The editor
    /// shows it under the preview; an image that silently failed to draw would be read as *this
    /// style draws nothing*, which is a different and much worse message.
    /// </para>
    /// </remarks>
    /// <param name="context">The request.</param>
    /// <param name="name">The layer.</param>
    /// <param name="catalog">For the layer's geometry, which the conversion needs.</param>
    /// <param name="layers">The runtime catalogue, for the layer itself.</param>
    /// <param name="contexts">Where a layer's source comes from.</param>
    /// <param name="canvases">The canvas factory.</param>
    /// <param name="settings">For the record ceiling.</param>
    /// <param name="cancellation">The caller's.</param>
    /// <returns>The task.</returns>
    private static async Task PreviewSymbologyAsync(
        HttpContext context,
        string name,
        IAdminCatalog catalog,
        PostgresLayerCatalog layers,
        ServiceContexts contexts,
        IMapCanvasFactory canvases,
        HostSettings settings,
        CancellationToken cancellation)
    {
        if (!await Authorize.RequireAsync(context, Privilege.ContentPublishFeatures)
                .ConfigureAwait(false))
        {
            return;
        }

        // Resolved first and read by what it resolved to, as the classifier above is — D-276.
        if (await ReadableLayerAsync(context, layers, name, cancellation).ConfigureAwait(false)
            is not { } layer)
        {
            return;
        }

        // A table draws nothing, so it has no symbology to read or write (ADR-213).
        if (await RefusedAsTableAsync(context, layer).ConfigureAwait(false))
        {
            return;
        }

        if (await catalog.FindLayerForSymbologyAsync(layer.Id, cancellation).ConfigureAwait(false)
            is not { } symbolised)
        {
            await Refuse(context, 404, $"No layer '{name}'.").ConfigureAwait(false);
            return;
        }

        string body;

        using (System.IO.StreamReader reader = new(context.Request.Body))
        {
            body = await reader.ReadToEndAsync(cancellation).ConfigureAwait(false);
        }

        string? candidate = null;

        if (!string.IsNullOrWhiteSpace(body))
        {
            try
            {
                candidate = SymbologyConversion.Read(
                    body, symbolised.Geometry, pictures: PicturesDrawnBy(symbolised.Symbology)).Canonical;
            }
            catch (SymbologyException why)
            {
                await Refuse(context, 400, why.Message).ConfigureAwait(false);
                return;
            }
        }

        (Graticula.Features.IFeatureSource source,
            Graticula.Features.LayerDescription described) =
            await contexts.GetAsync(layer, cancellation).ConfigureAwait(false);

        if (described.Extent is not { } extent)
        {
            await Refuse(
                context, 409,
                $"'{name}' has no extent, so there is nothing to draw it in. A layer with no "
                + "features cannot be previewed; store the document and look at it when it has "
                + "some.").ConfigureAwait(false);

            return;
        }

        // <b>An extent the caller names, or the one the features occupy.</b> Added 2026-09-04
        // to measure whether this editor can sit beside a map the reader pans, rather than
        // beside one still picture of a fixed frame — the question ADR-051 could not ask,
        // because a fixed frame cannot answer *what does this look like at z14 over Ankara*.
        //
        // <b>Additive on purpose.</b> Without `bbox` this is the same request it was: the frame
        // is computed from the drawn features and the size is the thumbnail's. If the map-shaped
        // editor is not built, this parameter goes with it.
        //
        // <b>In the layer's own coordinates unless `bboxSR` says otherwise, and that clause is
        // the repair.</b> This comment used to end *a caller working in a different reference is
        // asking for a reprojection this route does not do, and would get a picture of the wrong
        // place rather than a refusal* — and the caller written the same day was the console's
        // own map, which works in Web Mercator because that is what the basemap tiles are in.
        // Every seeded fixture is 3857, so the two agreed in every test and disagreed on the
        // first real layer: a 4326 extent read as metres is a box a few metres wide off the
        // Gulf of Guinea, and the owner saw a symbology screen whose map was open ocean.
        //
        // <b>So the picture is drawn in the reference the caller framed it in</b>, and a
        // caller that names no reference still means the layer's own.
        //
        // <b>Reprojecting the frame instead was the first repair and it was not enough.</b> It
        // turned the four numbers into a box in the layer's coordinates and drew that box —
        // which puts every feature at its *linear* position inside a box whose edges are right
        // and whose interior is not. Web Mercator's y is logarithmic in latitude, so a 4326
        // layer drawn that way lands its northern edge tens of pixels above the coastline on
        // the basemap under it while its southern edge is nearly right: the frame agreed and
        // the contents did not. Measured on `tr_ilce` over a viewport from 28°N to 51°N: 44
        // pixels at 42°N, 19 at 36°N. Any pair of references that are not an affine of each
        // other does the same thing, and most pairs are not.
        //
        // <b>Drawing in the caller's reference has no such gap</b>, because the projection is
        // done per feature by PostGIS rather than once for the corners: `DrawLayerAsync` puts
        // `outSrid` and `filterSrid` on the query, which is what it does for every WMS request
        // in another reference. It is also what makes the simplification tolerance right — the
        // transform's units-per-pixel are the drawn reference's, not the stored one's.
        //
        // <b>And a frame that lands nowhere in the layer's reference is an empty picture rather
        // than a 400.</b> The check that used to be here read the reprojected corners for
        // infinities; there are no corners to read now, and the failure it guarded against is
        // caught where WMS catches it — `IsOutsideItsReference` around the query, drawing
        // nothing. That is a change in what the console sees on an impossible frame: a
        // transparent overlay rather than a refusal. The console's map is Web Mercator and
        // every published layer can be drawn there, so the case is theory rather than practice,
        // and an empty overlay over a basemap says *nothing here* legibly enough.
        (Envelope frame, int wide, int tall, int sr)? asked =
            ReadPreviewFrame(context, out string? badFrame);

        if (badFrame is not null)
        {
            await Refuse(context, 400, badFrame).ConfigureAwait(false);
            return;
        }

        byte[] picture = asked is { } want
            ? await ThumbnailEndpoints.RenderAsync(
                contexts, canvases, layer, want.frame, settings, candidate, cancellation,
                want.wide, want.tall,
                want.sr != 0 ? want.sr : layer.Definition.Srid).ConfigureAwait(false)
            : await ThumbnailEndpoints.PictureAsync(
                contexts, canvases, source, layer, extent, settings, candidate, cancellation)
                .ConfigureAwait(false);

        // <b>`no-store`, because the whole point is that this document is not the stored one.</b>
        // A cached preview would show somebody an earlier edit and let them keep it.
        context.Response.Headers.CacheControl = "no-store";
        context.Response.ContentType = "image/png";
        context.Response.ContentLength = picture.Length;

        await context.Response.Body.WriteAsync(picture, cancellation).ConfigureAwait(false);
    }

    /// <summary>
    /// The frame and size a preview request asked for, or null for the layer's own.
    /// </summary>
    /// <remarks>
    /// <para>
    /// <b>Both or neither, and both are bounded.</b> `bbox` is four numbers in the layer's own
    /// coordinate reference, `size` is `width x height` in pixels. A caller naming an extent
    /// without a size gets the thumbnail's 336×224 stretched over it, which is a picture of the
    /// right place at the wrong shape — so the size is optional and defaults, but a degenerate
    /// extent is refused rather than drawn as a division by nothing.
    /// </para>
    /// <para>
    /// <b>2048 is the ceiling and it is arbitrary in the way a ceiling has to be.</b> The
    /// renderer draws every feature within the record count into a canvas the caller sized;
    /// without a bound, one request asks this server for a 16,000-pixel square. Twice a 4K
    /// viewport's long edge is past anything a map panel needs and short of anything that
    /// hurts.
    /// </para>
    /// </remarks>
    /// <param name="context">The request.</param>
    /// <param name="why">The refusal, when the parameters are present and wrong.</param>
    /// <returns>The frame and size, or null when none was asked for.</returns>
    private static (Envelope Frame, int Wide, int Tall, int Sr)? ReadPreviewFrame(
        HttpContext context, out string? why)
    {
        why = null;

        string? bbox = context.Request.Query["bbox"];

        if (string.IsNullOrWhiteSpace(bbox))
        {
            return null;
        }

        string[] parts = bbox.Split(',', StringSplitOptions.TrimEntries);

        if (parts.Length != 4
            || !double.TryParse(parts[0], NumberStyles.Float, CultureInfo.InvariantCulture, out double minX)
            || !double.TryParse(parts[1], NumberStyles.Float, CultureInfo.InvariantCulture, out double minY)
            || !double.TryParse(parts[2], NumberStyles.Float, CultureInfo.InvariantCulture, out double maxX)
            || !double.TryParse(parts[3], NumberStyles.Float, CultureInfo.InvariantCulture, out double maxY))
        {
            why = "'bbox' is four numbers separated by commas — minx,miny,maxx,maxy — in the "
                + "reference named by 'bboxSR', or the layer's own when that is absent.";

            return null;
        }

        if (!(maxX > minX) || !(maxY > minY))
        {
            why = "'bbox' has no width or no height, so there is nothing to draw into. The "
                + "order is minx,miny,maxx,maxy.";

            return null;
        }

        int wide = ThumbnailEndpoints.Width;
        int tall = ThumbnailEndpoints.Height;

        string? size = context.Request.Query["size"];

        if (!string.IsNullOrWhiteSpace(size))
        {
            string[] two = size.Split('x', StringSplitOptions.TrimEntries);

            if (two.Length != 2
                || !int.TryParse(two[0], NumberStyles.Integer, CultureInfo.InvariantCulture, out wide)
                || !int.TryParse(two[1], NumberStyles.Integer, CultureInfo.InvariantCulture, out tall)
                || wide < 1 || tall < 1 || wide > 2048 || tall > 2048)
            {
                why = "'size' is two whole numbers as 'width x height', each between 1 and 2048.";

                return null;
            }
        }

        // <b>Which reference those four numbers are in, and it defaults to the layer's.</b>
        // Spelled `bboxSR` because that is what ArcGIS calls it everywhere it takes a box and
        // a reference together, and a caller who already speaks that face should not have to
        // learn a second spelling for the same idea.
        int sr = 0;

        string? bboxSr = context.Request.Query["bboxSR"];

        if (!string.IsNullOrWhiteSpace(bboxSr)
            && (!int.TryParse(bboxSr, NumberStyles.Integer, CultureInfo.InvariantCulture, out sr)
                || sr < 1))
        {
            why = "'bboxSR' is the whole-number code of the reference 'bbox' is written in — "
                + "3857 for Web Mercator, for instance. Leave it out to use the layer's own.";

            return null;
        }

        return (new Envelope(minX, minY, maxX, maxY), wide, tall, sr);
    }

    /// <summary>
    /// Stores a symbology document, in either format.
    /// </summary>
    /// <remarks>
    /// <para>
    /// <b>ADR-052 §3.1: the body may be a CIM renderer, a MapLibre style or an Esri
    /// <c>drawingInfo</c>.</b> The three are told apart by disjoint root keys rather
    /// than by a flag, so nobody has to declare which they pasted — and the two that
    /// are not canonical are converted on the way in, which is the whole of the
    /// migration promise this endpoint exists to make. <b>This said <i>the two</i>
    /// until 2026-09-09</b>, six days after ADR-052 made CIM the stored vocabulary and
    /// this endpoint started reading it first.
    /// </para>
    /// <para>
    /// <b>The losses are in the response, and that is §7's second condition.</b> A
    /// conversion that silently approximates is the failure mode the decision
    /// accepted a risk on; returning the report at the moment somebody writes the
    /// style is the only time they are certainly reading.
    /// </para>
    /// <para>
    /// <b><c>content:publishFeatures</c>, like the service style.</b> Choosing what a
    /// layer looks like is a publisher's job — the person who published it is the
    /// person who knows what colour it should be.
    /// </para>
    /// </remarks>
    private static async Task SetSymbologyAsync(
        HttpContext context,
        string name,
        IAdminCatalog catalog,
        IAuditLog audit,

        // <b>Two more, for D-218's open half.</b> A renderer that interpolates a column of words
        // draws one flat colour and said `losses: []`; checking that needs the layer's schema,
        // which is what these two answer between them. `ServiceContexts` keeps it thirty
        // seconds, so the cost on a write nobody makes often is a cached read.
        PostgresLayerCatalog published,
        ServiceContexts contexts,

        // ADR-071: the kept picture shows the old appearance until it is drawn again.
        ThumbnailWarmer thumbnails,
        CancellationToken cancellation)
    {
        if (!await Authorize.RequireAsync(context, Privilege.ContentPublishFeatures)
                .ConfigureAwait(false))
        {
            return;
        }

        // ADR-075: whose layer it is — the privilege above never asked. The read and the write below
        // take the layer this answered with: by name they reached every layer called that, whoever
        // owned it (D-276).
        if (await ManagedLayerAsync(context, published, name, "restyle", cancellation).ConfigureAwait(false)
            is not { } owned)
        {
            return;
        }

        // A table draws nothing, so it has no symbology to read or write (ADR-213).
        if (await RefusedAsTableAsync(context, owned).ConfigureAwait(false))
        {
            return;
        }

        // <b>Bounded, and it says when it hit the bound.</b> The read is capped so an unbounded
        // body cannot be allocated before it is measured — but the first version simply stopped
        // at the cap and handed on what it had, so a document one character too long arrived at
        // the parser as **truncated JSON** and the operator was told *the document is not JSON:
        // there is an open object or array that should be closed*. Measured 2026-09-04 on the
        // owner's own layer: a 256-class classification, 357,744 characters as the console's
        // indented box writes it, cut at 262,145 and reported as malformed. It was neither
        // malformed nor, once stored, too long — the canonical form is 165,470.
        //
        // <b>The same bound `SymbologyConversion.Read` applies, named once.</b> This used to be
        // *eight times the stored cap*, and the stored cap is gone — ADR-054 withdrew it, so the
        // arithmetic had nothing left to multiply. What is left is one number about this server:
        // how much it will read and parse in a single request. The request may be indented,
        // quoted, or carry a `drawingInfo` that converts to something far smaller, and none of
        // that is measured any more once it is inside the bound.
        (string body, bool cutShort) = await BoundedBodyAsync(
            context, SymbologyConversion.MaximumReadCharacters, cancellation)
            .ConfigureAwait(false);

        if (cutShort)
        {
            await Refuse(
                context, 413,
                $"The request is longer than {SymbologyConversion.MaximumReadCharacters:N0} "
                + "characters. That is not a limit on how many classes a map may have — it is "
                + "what this server will read in one request, and it was not read rather than "
                + "being read in part.")
                .ConfigureAwait(false);
            return;
        }

        if (string.IsNullOrWhiteSpace(body))
        {
            await Refuse(
                context, 400,
                "The body is empty. Send a CIM renderer, a MapLibre style or an Esri drawingInfo, "
                    + "or DELETE this "
                + "resource to go back to the generated appearance.").ConfigureAwait(false);

            return;
        }

        // <b>`?pictures=keep` keeps a picture this server cannot use as a loss instead of refusing it</b> —
        // ADR-099 §5.1, for `graticula tools migrate`, which carries a real server's drawing across and must
        // not lose a whole layer's appearance because one class names its picture by URL. The URL is kept,
        // never fetched. Anybody else is refused with the reason, as before.
        bool keep = string.Equals(
            context.Request.Query["pictures"].ToString(), "keep", StringComparison.OrdinalIgnoreCase);

        if (await StoreSymbologyAsync(
                context, owned, body, keep, catalog, audit, published, contexts, thumbnails, cancellation)
                .ConfigureAwait(false) is not { } stored)
        {
            return;
        }

        (SymbolisedLayer layer, SymbologyWrite written, DerivedDrawingInfo derived, string[] losses) = stored;

        await Results.Json(new
        {
            name = layer.Name,
            service = layer.ServiceName,
            serviceFolder = layer.ServiceFolder,
            geometry = layer.Geometry.ToString(),
            from = written.Source,
            bytes = written.Canonical.Length,
            replaced = layer.Symbology is not null,
            symbology = System.Text.Json.JsonSerializer.Deserialize<
                System.Text.Json.JsonElement>(written.Canonical),
            drawingInfo = derived.DrawingInfo,
            losses,
            styleLosses = TileStyleLosses(written.Canonical, layer.Name, layer.Geometry, losses),
            note = losses.Length == 0
                ? "Nothing was lost: both faces draw what you sent."
                : "Stored. The list above is what did not survive — read it now rather than "
                    + "from a client's rendering later.",
        }).ExecuteAsync(context).ConfigureAwait(false);
    }

    /// <summary>What a symbology write stored, and what of it did not survive.</summary>
    /// <param name="Layer">The layer as it was before the write.</param>
    /// <param name="Written">The canonical document.</param>
    /// <param name="Derived">What the feature face draws from it.</param>
    /// <param name="Losses">Both lists of losses: the reading's, then the feature face's.</param>
    internal sealed record StoredSymbology(
        SymbolisedLayer Layer, SymbologyWrite Written, DerivedDrawingInfo Derived, string[] Losses);

    /// <summary>
    /// Stores a drawing on a layer the caller is known to manage, with everything that follows from it: the
    /// webhook, the kept picture and the audit record.
    /// </summary>
    /// <remarks>
    /// <b>One body behind two doors</b> — <c>PUT /admin/layers/{name}/symbology</c>, and a hosted layer's
    /// ArcGIS <c>updateDefinition</c> (ADR-377). The caller has asked the privilege and whose layer it is; this
    /// asks neither. It writes the refusal itself, and answers null when it did.
    /// </remarks>
    internal static async Task<StoredSymbology?> StoreSymbologyAsync(
        HttpContext context,
        PublishedLayer owned,
        string body,
        bool keepUnusablePictures,
        IAdminCatalog catalog,
        IAuditLog audit,
        PostgresLayerCatalog published,
        ServiceContexts contexts,
        ThumbnailWarmer thumbnails,
        CancellationToken cancellation)
    {
        string name = owned.Definition.Name;

        // A table draws nothing, so it has no symbology to read or write (ADR-213).
        if (await RefusedAsTableAsync(context, owned).ConfigureAwait(false))
        {
            return null;
        }

        if (await catalog.FindLayerForSymbologyAsync(owned.Id, cancellation).ConfigureAwait(false)
            is not { } layer)
        {
            await Refuse(context, 404, $"No layer '{name}'.").ConfigureAwait(false);
            return null;
        }

        /*
          <b>The layer's columns, so a ramp told to read words is reported rather than drawn —
          [D-218](../../docs/architecture-debt.md)'s open half.</b> The console's form refuses the
          choice now; a document authored in ArcGIS Pro arrives here without passing through it,
          and used to be stored with `losses: []` and drawn as one flat colour.

          <b>Best effort, because a schema this server cannot read must not stop somebody storing
          a style.</b> `ServiceContexts` answers from a thirty-second memory and falls back to
          what it last knew; if the source is unreachable there is nothing to check against, and
          refusing the write would turn a database outage into an editing outage. `Read` reports
          nothing when the fields are null, which is what it always did.
        */
        IReadOnlyList<Graticula.Features.FieldDescription>? columns = null;

        try
        {
            (_, Graticula.Features.LayerDescription shape) =
                await contexts.GetAsync(owned, cancellation).ConfigureAwait(false);

            columns = shape.Fields;
        }
        catch (Exception e) when (e is Npgsql.NpgsqlException or InvalidOperationException)
        {
            // Nothing to check against. The write goes ahead and says what it always said.
        }

        SymbologyWrite written;

        try
        {
            written = SymbologyConversion.Read(
                body, layer.Geometry, columns, PicturesDrawnBy(layer.Symbology), keepUnusablePictures, layer.Symbology);
        }
        catch (SymbologyException e)
        {
            await Refuse(context, 400, e.Message).ConfigureAwait(false);
            return null;
        }

        if (!await catalog.SetSymbologyAsync(owned.Id, written.Canonical, cancellation)
                .ConfigureAwait(false))
        {
            await Refuse(context, 404, $"No layer '{name}'.").ConfigureAwait(false);
            return null;
        }

        await RaiseLayerDefinitionChangedAsync(context, owned, cancellation, "drawingInfo").ConfigureAwait(false);

        await ForgetThumbnailsAsync(name, published, thumbnails, cancellation).ConfigureAwait(false);

        DerivedDrawingInfo derived =
            SymbologyConversion.ToDrawingInfo(written.Canonical, layer.Name, layer.Geometry);

        // <b>Both sets of losses, kept apart.</b> One list is what did not survive
        // being read; the other is what the feature face cannot express. They are
        // different questions — the first is about the document that was sent and the
        // second about every client that will read it — and merging them would leave
        // an operator unable to tell which they can fix.
        string[] losses = [.. written.Losses, .. derived.Losses];

        // The document is not in the audit record: it is readable through this API
        // anyway, and an audit log that copies its subject is a second place to keep
        // the same thing correct.
        await AuditAsync(
            context, audit, "layer.symbology", name,
            Detail(new
            {
                bytes = written.Canonical.Length,
                from = written.Source,
                replaced = layer.Symbology is not null,
                losses = losses.Length,
            }),
            succeeded: true, cancellation).ConfigureAwait(false);

        return new StoredSymbology(layer, written, derived, losses);
    }

    /// <summary>
    /// The pictures a layer's stored symbology draws, by the names its tile style gives them — ADR-099.
    /// </summary>
    /// <remarks>
    /// <b>What a MapLibre style's <c>icon-image</c> may name when it is stored back.</b> A style carries a name
    /// in a sprite sheet and no picture; the names this server can turn back into pictures are the ones its own
    /// tile style published for this layer, which are the pictures the layer draws now. Changing a class's
    /// picture in a style is therefore done by sending CIM or a <c>drawingInfo</c>, which carry the picture.
    /// </remarks>
    /// <param name="stored">The layer's stored document, or null.</param>
    /// <returns>The pictures, by name.</returns>
    private static Dictionary<string, MarkerPicture> PicturesDrawnBy(string? stored) =>
        SpriteLayout.PicturesOf([stored]).ToDictionary(p => p.Name, StringComparer.Ordinal);

    /// <summary>
    /// Clears a layer's symbology, which puts back the generated appearance.
    /// </summary>
    /// <remarks>
    /// <b>Not a deletion of appearance.</b> §5b: a layer with no stored document has
    /// a generated one, deterministic from its name, and that is a real answer rather
    /// than a blank. The response says which colour it went back to, because *back to
    /// the default* means nothing to somebody looking at a map.
    /// </remarks>
    private static async Task DeleteSymbologyAsync(
        HttpContext context,
        string name,
        IAdminCatalog catalog,
        IAuditLog audit,
        PostgresLayerCatalog published,
        ThumbnailWarmer thumbnails,
        CancellationToken cancellation)
    {
        if (!await Authorize.RequireAsync(context, Privilege.ContentPublishFeatures)
                .ConfigureAwait(false))
        {
            return;
        }

        // ADR-075: whose layer it is — the privilege above never asked. The read and the write below
        // take the layer this answered with: by name they reached every layer called that, whoever
        // owned it (D-276).
        if (await ManagedLayerAsync(context, published, name, "reset the symbology of", cancellation).ConfigureAwait(false)
            is not { } owned)
        {
            return;
        }

        // A table draws nothing, so it has no symbology to read or write (ADR-213).
        if (await RefusedAsTableAsync(context, owned).ConfigureAwait(false))
        {
            return;
        }

        if (await catalog.FindLayerForSymbologyAsync(owned.Id, cancellation).ConfigureAwait(false)
            is not { } layer)
        {
            await Refuse(context, 404, $"No layer '{name}'.").ConfigureAwait(false);
            return;
        }

        bool had = layer.Symbology is not null;

        if (!await catalog.SetSymbologyAsync(owned.Id, null, cancellation).ConfigureAwait(false))
        {
            await Refuse(context, 404, $"No layer '{name}'.").ConfigureAwait(false);
            return;
        }

        await RaiseLayerDefinitionChangedAsync(context, owned, cancellation, "drawingInfo").ConfigureAwait(false);

        await ForgetThumbnailsAsync(name, published, thumbnails, cancellation).ConfigureAwait(false);

        await AuditAsync(
            context, audit, "layer.symbology.clear", name,
            Detail(new { had }), succeeded: true, cancellation).ConfigureAwait(false);

        Appearance generated = GeneratedSymbology.For(layer.Name, layer.Geometry);

        await Results.Json(new
        {
            name = layer.Name,
            cleared = had,
            colour = generated.Colour,
            note = had
                ? $"Back to the generated appearance, which for this layer is {generated.Colour}."
                : "This layer had no stored symbology; nothing changed.",
        }).ExecuteAsync(context).ConfigureAwait(false);
    }

    private static async Task GetStyleAsync(
        HttpContext context,
        string name,
        string? folder,
        IAdminCatalog catalog,
        PostgresLayerCatalog owners,
        StyleOriginList origins,
        CancellationToken cancellation)
    {
        if (!await Authorize.RequireAsync(context, Privilege.ContentPublishFeatures)
                .ConfigureAwait(false))
        {
            return;
        }

        string? at = FolderOf(folder);

        if (await catalog.FindServiceForStyleAsync(at, name, cancellation).ConfigureAwait(false)
            is not { } service)
        {
            await Refuse(context, 404, NoService(name, at)).ConfigureAwait(false);
            return;
        }

        // Sharing governs reading, on this surface too — ADR-018 §3b.
        if (await owners.FindServiceAsync(service.Folder, service.Name, cancellation).ConfigureAwait(false) is not { } readable
            || !LayerAccess.Evaluate(
                    readable.Sharing, readable.Owner,
                    context.Features.Get<RequestPrincipal>()!.Principal,
                    context.Features.Get<RequestPrincipal>()!.Authorization,
                    readable.SharedWith).IsAllowed())
        {
            await Refuse(context, 404, NoService(name, at)).ConfigureAwait(false);
            return;
        }

        if (service.Style is null)
        {
            await Results.Json(new
            {
                name = service.Name,
                folder = service.Folder,
                stored = false,
                sourceLayers = service.SourceLayers,
                // <b>This sentence said "one colour per geometry type" until 2026-08-17</b>,
                // which was true of the generated style for as long as it was two constants.
                // ADR-033 §5b gave each layer its own colour, so the description outlived the
                // thing it described by exactly one commit — and operator-facing text about
                // what the server will do is the worst place for that.
                note = "This service has no stored style, so it serves a generated one: a "
                     + "deterministic colour per layer, in publication order, with no labels. "
                     + "A style written here replaces it for the tile face only — an ArcGIS "
                     + "client reads drawingInfo from the layer document, which is still "
                     + "generated until ADR-033's canonical per-layer symbology is built.",
            }).ExecuteAsync(context).ConfigureAwait(false);

            return;
        }

        // ADR-028 condition 3: a stored style the service's layers have since outgrown is not served to clients, and
        // the author reading it back is told why, beside the document — which stays byte for byte what they sent.
        // Since ADR-094 the same is true of a style naming an origin an administrator has since taken off the list.
        if (await StyleRefusalAsync(service.Style, service, catalog, origins, cancellation).ConfigureAwait(false)
            is { } stale)
        {
            context.Response.Headers["Graticula-Style-Stale"] =
                Uri.EscapeDataString("Not served: the generated style is, because " + stale);
        }

        // Which of the service's styles this is, for a reader who knows there can be several.
        context.Response.Headers["Graticula-Style-Name"] = service.StyleName ?? StyleNames.Default;

        // The document as it was stored, byte for byte. An author diffing this
        // against their file should see nothing.
        await Results.Content(service.Style, "application/json; charset=utf-8")
            .ExecuteAsync(context).ConfigureAwait(false);
    }

    /// <summary>
    /// Stores a style, having checked it against the service it is for.
    /// </summary>
    /// <remarks>
    /// <para>
    /// <b>Read as text, not bound as a model.</b> A style is an open-ended
    /// document — the specification allows properties this server has never
    /// heard of, and a client that understands them should get them back. Binding
    /// it to a type would silently drop everything the type does not know, which
    /// is the worst possible failure for a document somebody hand-wrote.
    /// </para>
    /// <para>
    /// <b>content:publishFeatures, not an administrator privilege.</b> Styling
    /// a service is a publisher's job, and the person who published a layer is
    /// the person who knows what colour it should be.
    /// </para>
    /// </remarks>
    private static async Task SetStyleAsync(
        HttpContext context,
        string name,
        string? folder,
        IAdminCatalog catalog,
        IAuditLog audit,
        PostgresLayerCatalog owners,
        StyleOriginList origins,
        CancellationToken cancellation)
    {
        if (!await Authorize.RequireAsync(context, Privilege.ContentPublishFeatures)
                .ConfigureAwait(false))
        {
            return;
        }

        string? at = FolderOf(folder);

        // <b>[D-275](../../docs/architecture-debt.md): the folder is part of the address.</b> This
        // looked the service up by name alone and took the first row, asked below whether the caller
        // owned it, and then stored the style against every service of that name in every folder — so
        // a publisher who owned `a/roads` restyled `b/roads`. The lookup, the check and the write now
        // all name the one service the request named.
        if (await catalog.FindServiceForStyleAsync(at, name, cancellation).ConfigureAwait(false)
            is not { } service)
        {
            await Refuse(context, 404, NoService(name, at)).ConfigureAwait(false);
            return;
        }

        // ADR-075: whose service it is — the privilege above never asked.
        if (!await ManagesServiceAsync(context, owners, service.Folder, service.Name, "restyle", cancellation).ConfigureAwait(false))
        {
            return;
        }

        // <b>An alias for the default style since ADR-094</b>, whatever it is called, so every console, script
        // and test that stored a service's one style goes on storing the one <c>root.json</c> serves. A service with
        // no default takes this one as its default and calls it <c>default</c>, as it always did.
        //
        // <b>Bounded before it is read, not after</b>, and refused at the bound rather than passed on in part —
        // `StoreStyleAsync` carries both.
        await StoreStyleAsync(
            context, service, service.StyleName ?? StyleNames.Default, catalog, audit, origins, cancellation)
            .ConfigureAwait(false);
    }

    /// <summary>
    /// Refuses a published service that would take a system service's address.
    /// </summary>
    /// <param name="context">The request.</param>
    /// <param name="services">The system services.</param>
    /// <param name="name">The name being published under.</param>
    /// <param name="folder">Its folder, or null for the root.</param>
    /// <param name="cancellation">Cancellation.</param>
    /// <returns>True when the refusal was written and the caller should stop.</returns>
    /// <remarks>
    /// <para>
    /// <b>[ADR-028](../../docs/adr/ADR-028-style-documents.md) condition 5, and the latent bug
    /// it names is reachable in two requests.</b> `/admin/services/{name}/sharing`,
    /// `/style` and `/groups` address a *system* service when one answers to that name and
    /// folder, and a *published* one otherwise — the system lookup wins. Measured 2026-08-27:
    /// creating a FeatureServer called `Geometry` in `Utilities` succeeds, and
    /// `PUT /admin/services/Geometry/sharing?folder=Utilities` afterwards changes **the system
    /// geometry service's** scope, from `organization` to `public`, and answers as though it had
    /// changed the published one.
    /// </para>
    /// <para>
    /// <b>Closed at the source rather than at each route.</b> Renaming the three routes would
    /// break addresses ADR-020 §5c's frozen-URL rule protects, and disambiguating inside each
    /// one is three places to keep in step for a collision nobody wants anyway. **A published
    /// service may not take a system service's address**, so the ambiguity cannot arise.
    /// </para>
    /// <para>
    /// <b>409 rather than 400.</b> The request is well formed and the name is legitimate
    /// everywhere else; what is wrong is that something is already there. The message says which
    /// folder, because the same name at the root is fine and a caller who is refused should be
    /// able to see why the obvious retry works.
    /// </para>
    /// </remarks>
    private static async Task<bool> RefusedBySystemServiceAsync(
        HttpContext context,
        PostgresSystemServices services,
        string name,
        string? folder,
        CancellationToken cancellation)
    {
        if (await SystemServiceAsync(services, name, folder, cancellation).ConfigureAwait(false)
            is not { } taken)
        {
            return false;
        }

        await Refuse(
            context, 409,
            $"This server already serves a {taken.Kind} called '{name}'"
            + (folder is { Length: > 0 } ? $" in folder '{folder}'" : " at the root")
            + ", so a published service cannot take that address: the administrative routes for "
            + "sharing, styles and group layers would then address two different things by one "
            + "name. Publish it under another name, or in another folder.")
            .ConfigureAwait(false);

        return true;
    }

    /// <summary>The folder a request named, or null for the root.</summary>
    /// <param name="folder">The <c>?folder=</c> value as it arrived.</param>
    /// <returns>It trimmed, or null when it is absent or blank.</returns>
    /// <remarks>
    /// <b>Absent means the root, and never *any folder*.</b> This is what every route that already
    /// took a folder did — sharing, start and stop, the capabilities read, the group delete — each
    /// with its own copy of the one line. [D-275](../../docs/architecture-debt.md) is what a lookup
    /// that searched every folder cost, so the rule has one spelling here rather than the chance to
    /// grow a second.
    /// </remarks>
    private static string? FolderOf(string? folder) =>
        string.IsNullOrWhiteSpace(folder) ? null : folder.Trim();

    /// <summary>The refusal for a service that is not at the address asked for.</summary>
    /// <param name="name">The service name.</param>
    /// <param name="folder">The folder asked for, or null for the root.</param>
    /// <returns>The sentence, naming the folder.</returns>
    /// <remarks>
    /// <b>The folder is named, and at the root the way to name one is said.</b> A caller who
    /// addressed <c>hosted/roads</c> by its bare name, as these routes used to allow, is now told
    /// that the root has no <c>roads</c> — which is true and useless unless it also says how to
    /// ask for the other one.
    /// </remarks>
    private static string NoService(string name, string? folder) =>
        folder is null
            ? $"No service '{name}' at the root. Pass ?folder= if it is in one, e.g. ?folder=hosted."
            : $"No service '{name}' in folder '{folder}'.";

    /// <summary>
    /// A system service by name, but only when the caller asked for the folder it is in.
    /// </summary>
    /// <param name="services">Where system services live.</param>
    /// <param name="name">The bare name from the route.</param>
    /// <param name="folder">The folder the caller named, or null for the root.</param>
    /// <param name="cancellation">The request's token.</param>
    /// <returns>The system service, or null when the caller meant a different one.</returns>
    /// <remarks>
    /// <para>
    /// <b>[D-39](../../docs/architecture-debt.md): <c>/admin/services/{name}</c> means two
    /// different things.</b> <c>…/sharing</c> reached a system service, <c>…/groups</c> and
    /// <c>…/style</c> reached a published one, and a published service named <c>Geometry</c> would
    /// have made a sharing change land on the geometry server instead. Latent, because no
    /// published service has that name — and a latent collision is one nobody notices until
    /// somebody publishes a layer and names it after a utility.
    /// </para>
    /// <para>
    /// <b>The row prescribed a route rename, and this is not one.</b> A rename moves eighteen
    /// console call sites and thirteen test ones to fix a collision that has a smaller cause: the
    /// lookup ignored a parameter it already had. A system service lives in a folder —
    /// <c>Utilities/Geometry</c> — and every one of these routes already carries <c>?folder=</c>,
    /// because the published services they share the path with need it. Asking whether the folder
    /// matches makes the two addresses distinct, which is what the rename was for.
    /// </para>
    /// <para>
    /// <b>What this makes true.</b> <c>hosted/Geometry</c> resolves to the published service,
    /// because its folder is not <c>Utilities</c>. A root-level <c>Geometry</c> resolves to the
    /// published one for the same reason. <c>Utilities/Geometry</c> resolves to the system one,
    /// and no name reaches nothing it used to reach: the console asks for the system service with
    /// its own folder, which is what the listing gave it.
    /// </para>
    /// <para>
    /// <b>This paragraph used to end <em>there is no name that reaches the wrong thing</em>, and
    /// that was one address too confident</b> — [D-187](../../docs/architecture-debt.md).
    /// <c>Utilities/Geometry</c> is a name a published service could take, and taking it put the
    /// caller back exactly where D-39 started: measured 2026-08-27, creating a FeatureServer
    /// called <c>Geometry</c> in <c>Utilities</c> succeeded, and the next sharing change landed
    /// on the geometry server. Comparing folders removed every collision **except the one where
    /// the folders are equal**, which is the only one left to remove and needed the other half —
    /// <see cref="RefusedBySystemServiceAsync"/>, which stops that address existing
    /// </para>
    /// </remarks>
    private static async Task<SystemService?> SystemServiceAsync(
        PostgresSystemServices services,
        string name,
        string? folder,
        CancellationToken cancellation)
    {
        SystemService? found = await services.FindAsync(name, cancellation).ConfigureAwait(false);

        if (found is not { } service)
        {
            return null;
        }

        string asked = folder?.Trim() ?? string.Empty;
        string lives = service.Folder ?? string.Empty;

        return string.Equals(asked, lives, StringComparison.OrdinalIgnoreCase) ? service : null;
    }

    /// <summary>Drops the stored style, returning the service to the generated one.</summary>
    private static async Task DeleteStyleAsync(
        HttpContext context,
        string name,
        string? folder,
        IAdminCatalog catalog,
        IAuditLog audit,
        PostgresLayerCatalog owners,
        CancellationToken cancellation)
    {
        if (!await Authorize.RequireAsync(context, Privilege.ContentPublishFeatures)
                .ConfigureAwait(false))
        {
            return;
        }

        string? at = FolderOf(folder);

        if (await catalog.FindServiceForStyleAsync(at, name, cancellation).ConfigureAwait(false)
            is not { } service)
        {
            await Refuse(context, 404, NoService(name, at)).ConfigureAwait(false);
            return;
        }

        // ADR-075: whose service it is — the privilege above never asked.
        if (!await ManagesServiceAsync(context, owners, service.Folder, service.Name, "reset the style of", cancellation).ConfigureAwait(false))
        {
            return;
        }

        // By id, and by the default's own name: the alias removes the default and leaves the service's other
        // styles where they are (ADR-094), so root.json goes back to the generated style as it always did.
        if (service.StyleName is { } defaultName)
        {
            await catalog.DeleteNamedStyleAsync(service.Id, defaultName, cancellation).ConfigureAwait(false);
        }

        await AuditAsync(
            context, audit, "service.style.clear", name,
            Detail(new { folder = service.Folder, had = service.Style is not null }),
            succeeded: true, cancellation).ConfigureAwait(false);

        await Results.Json(new
        {
            name = service.Name,
            folder = service.Folder,
            stored = false,
            had = service.Style is not null,
            note = "Back to the generated style.",
        }).ExecuteAsync(context).ConfigureAwait(false);
    }

    /// <remarks>
    /// <para>
    /// <b>Every service, not only a system service — corrected 2026-08-18.</b> This handler took
    /// only <see cref="PostgresSystemServices"/>, so a path spelled <c>/admin/services/…</c>
    /// answered 404 for every ordinary service on the server. The owner said *"server tarafında
    /// sharing mekanizması çok işlemiyor"*, and this was most of the reason.
    /// </para>
    /// <para>
    /// <b>The consequence was worse than a missing route.</b> A service's scope was reachable only
    /// through <c>PUT /admin/layers/{name}/sharing</c> — which writes the *owning service's*
    /// column, correctly, since migration 11. So a service with three layers had three routes to
    /// one setting ([D-61](../../docs/architecture-debt.md)'s exact shape), and an **empty** service
    /// had none: Server creates empty services, and an empty service is created `private`, so
    /// Server could create a thing whose sharing nothing on the server could change. Measured by
    /// doing it — both candidate routes answered 404.
    /// </para>
    /// <para>
    /// <b>System services keep their own path through this handler.</b> They live in a different
    /// table and are not content; the branch is on which kind of service the name resolves to, and
    /// a system service is tried first because its names are fixed and few.
    /// </para>
    /// </remarks>
    /// <summary>The operations an owner may offer or withhold; Query is always offered where the ceiling allows it.</summary>
    internal static readonly string[] OwnerOperations = ["Create", "Update", "Delete", "Extract"];

    /// <summary>
    /// What a service's owner has set — the edits it offers and its delete protection — with the administrator's ceiling
    /// beside it, so the page can offer only what the ceiling allows (ADR-102, owner decision 2026-10-01).
    /// </summary>
    private static async Task GetStewardshipAsync(
        HttpContext context, string name, string? folder, IAdminCatalog catalog, PostgresLayerCatalog owners,
        CancellationToken cancellation)
    {
        string? at = string.IsNullOrWhiteSpace(folder) ? null : folder.Trim();

        // Read by whoever may read the service; the same 404 as its other routes for anybody else.
        RequestPrincipal current = context.Features.Get<RequestPrincipal>()!;
        var service = await owners.FindServiceAsync(at, name, cancellation).ConfigureAwait(false);

        // ADR-166: an image service is a service too — its row is in the same table — and its OGC faces are read here.
        PublishedCoverage? coverage = service is null
            && context.RequestServices.GetService(typeof(ICoverageCatalog)) is ICoverageCatalog coverages
            ? await coverages.FindAsync(at, name, cancellation).ConfigureAwait(false)
            : null;
        (Guid? owner, SharingScope sharing, IReadOnlyCollection<Guid> sharedWith) = service is not null
            ? (service.Owner, service.Sharing, service.SharedWith)
            : coverage is not null ? (coverage.Owner, coverage.Sharing, coverage.SharedWith) : (null, SharingScope.Private, []);
        bool known = service is not null || coverage is not null;
        bool manages = known && LayerAccess.MayManage(owner, current.Principal, current.Authorization);

        if (!known
            || (!manages && !LayerAccess.Evaluate(sharing, owner, current.Principal, current.Authorization,
                    sharedWith).IsAllowed())
            || await catalog.FindStewardshipAsync(name, at, cancellation).ConfigureAwait(false) is not { } found)
        {
            await Refuse(context, 404, $"No service '{name}'" + (at is null ? " at the root." : $" in folder '{at}'."))
                .ConfigureAwait(false);
            return;
        }

        await Results.Json(new
        {
            name,
            folder = at,
            editingOffered = found.EditingOffered,
            ceiling = found.Ceiling,
            deleteProtected = found.DeleteProtected,
            ogcOff = found.OgcOff ?? [],
            ogcFees = found.OgcFees,
            ogcAccessConstraints = found.OgcAccessConstraints,
            ogcInspire = Graticula.Catalog.InspireSettings.Parse(found.OgcInspire),
            manages,
        }).ExecuteAsync(context).ConfigureAwait(false);
    }

    /// <summary>
    /// Sets the edits a service offers, inside the administrator's ceiling — the owner's act or an administrator's
    /// (ADR-102 condition 1, owner decision 2026-10-01). An operation the ceiling does not allow is refused by name.
    /// </summary>
    private static async Task SetEditingOfferedAsync(
        HttpContext context, string name, string? folder, EditingRequest request, IAdminCatalog catalog,
        IAuditLog audit, PostgresLayerCatalog owners, ServiceContexts contexts, CancellationToken cancellation)
    {
        ArgumentNullException.ThrowIfNull(request);
        string? at = string.IsNullOrWhiteSpace(folder) ? null : folder.Trim();

        if (!await ManagesServiceAsync(context, owners, at, name, "change the editing of", cancellation).ConfigureAwait(false))
        {
            return;
        }

        string[]? wanted = request.Operations;

        if (wanted is not null)
        {
            string[] unknown = [.. wanted.Where(op => !OwnerOperations.Contains(op, StringComparer.Ordinal))];

            if (unknown.Length > 0)
            {
                await Refuse(context, 400,
                    $"{string.Join(", ", unknown)}: an owner offers Create, Update, Delete and Extract; Query is always offered.")
                    .ConfigureAwait(false);
                return;
            }

            ServiceStewardship? now = await catalog.FindStewardshipAsync(name, at, cancellation).ConfigureAwait(false);
            string[] over = now?.Ceiling is { } ceiling ? [.. wanted.Where(op => !ceiling.Contains(op))] : [];

            if (over.Length > 0)
            {
                await Refuse(context, 400,
                    $"The server administrator does not allow {string.Join(", ", over)} on this service, so it cannot be offered.")
                    .ConfigureAwait(false);
                return;
            }

            if (wanted.Any(op => op != "Extract") && await JoinRefusalAsync(owners, name, at, cancellation).ConfigureAwait(false) is { } joined)
            {
                await Refuse(context, 400, joined).ConfigureAwait(false);
                return;
            }

            wanted = [.. OwnerOperations.Where(wanted.Contains)];
        }

        if (!await catalog.SetEditingOfferedAsync(name, at, wanted, cancellation).ConfigureAwait(false))
        {
            await Refuse(context, 404, $"No service '{name}'" + (at is null ? " at the root." : $" in folder '{at}'."))
                .ConfigureAwait(false);
            return;
        }

        // What is served changed, so what the serving path holds for this service is read again.
        if (await owners.FindServiceAsync(at, name, cancellation).ConfigureAwait(false) is { } changed)
        {
            foreach (PublishedLayer layer in changed.LayersAndTables)
            {
                contexts.Forget(layer);
            }
        }

        await AuditAsync(context, audit, "service.editing", name, Detail(new { folder = at, offered = wanted }),
            succeeded: true, cancellation).ConfigureAwait(false);

        await Results.Json(new { name, folder = at, editingOffered = wanted }).ExecuteAsync(context).ConfigureAwait(false);
    }

    /// <summary>
    /// States a service's INSPIRE settings — ADR-172: its metadata record and language make its own WMS an INSPIRE View
    /// service, and a data set's identifier makes its own WFS a Download service. No metadata record clears them.
    /// </summary>
    private static async Task SetOgcInspireAsync(
        HttpContext context, string name, string? folder, OgcInspireRequest request, IAdminCatalog catalog,
        IAuditLog audit, PostgresLayerCatalog owners, CancellationToken cancellation)
    {
        ArgumentNullException.ThrowIfNull(request);
        string? at = string.IsNullOrWhiteSpace(folder) ? null : folder.Trim();

        if (!await ManagesServiceAsync(context, owners, at, name, "state the INSPIRE settings of", cancellation).ConfigureAwait(false))
        {
            return;
        }

        static string? Blank(string? text) => string.IsNullOrWhiteSpace(text) ? null : text.Trim();
        Graticula.Catalog.InspireSettings? settings = Blank(request.MetadataUrl) is { } url
            ? new Graticula.Catalog.InspireSettings(
                url, Graticula.Catalog.InspireSettings.Normalise(Blank(request.Language) ?? "eng"), Blank(request.DatasetCode), Blank(request.DatasetNamespace))
            : null;

        if (settings?.Refusal() is { } refused)
        {
            await Refuse(context, 400, refused).ConfigureAwait(false);
            return;
        }

        // A language alone is not a setting — the form always sends one (ux review: clearing the record was refused).
        if (settings is null && (Blank(request.DatasetCode) ?? Blank(request.DatasetNamespace)) is not null)
        {
            await Refuse(context, 400, "A data set identifier belongs to an INSPIRE service, which has a metadata record; give its address, or clear the identifier.").ConfigureAwait(false);
            return;
        }

        if (!await catalog.SetOgcInspireAsync(name, at, settings?.ToJson(), cancellation).ConfigureAwait(false))
        {
            await Refuse(context, 404, $"No service '{name}'" + (at is null ? " at the root." : $" in folder '{at}'."))
                .ConfigureAwait(false);
            return;
        }

        await AuditAsync(context, audit, "service.ogc.inspire", name, Detail(new { folder = at, inspire = settings }),
            succeeded: true, cancellation).ConfigureAwait(false);

        await Results.Json(new { name, folder = at, ogcInspire = settings }).ExecuteAsync(context).ConfigureAwait(false);
    }

    /// <summary>
    /// States the fees and access constraints a service's own OGC capabilities documents carry — ADR-167. Blank states
    /// none; each is a line of text, at most 1,000 characters.
    /// </summary>
    private static async Task SetOgcTermsAsync(
        HttpContext context, string name, string? folder, OgcTermsRequest request, IAdminCatalog catalog,
        IAuditLog audit, PostgresLayerCatalog owners, CancellationToken cancellation)
    {
        ArgumentNullException.ThrowIfNull(request);
        string? at = string.IsNullOrWhiteSpace(folder) ? null : folder.Trim();

        if (!await ManagesServiceAsync(context, owners, at, name, "state the OGC terms of", cancellation).ConfigureAwait(false))
        {
            return;
        }

        string? fees = string.IsNullOrWhiteSpace(request.Fees) ? null : request.Fees.Trim();
        string? access = string.IsNullOrWhiteSpace(request.AccessConstraints) ? null : request.AccessConstraints.Trim();

        if ((fees?.Length ?? 0) > 1000 || (access?.Length ?? 0) > 1000)
        {
            await Refuse(context, 400, "Fees and access constraints are each at most 1,000 characters.").ConfigureAwait(false);
            return;
        }

        if (!await catalog.SetOgcTermsAsync(name, at, fees, access, cancellation).ConfigureAwait(false))
        {
            await Refuse(context, 404, $"No service '{name}'" + (at is null ? " at the root." : $" in folder '{at}'."))
                .ConfigureAwait(false);
            return;
        }

        await AuditAsync(context, audit, "service.ogc.terms", name, Detail(new { folder = at, fees, accessConstraints = access }),
            succeeded: true, cancellation).ConfigureAwait(false);

        await Results.Json(new { name, folder = at, ogcFees = fees, ogcAccessConstraints = access }).ExecuteAsync(context)
            .ConfigureAwait(false);
    }

    /// <summary>The OGC faces there are to turn off, by the name the column keeps — ADR-166.</summary>
    private static readonly string[] OgcFaces = ["WMS", "WFS", "OGCFeatures", "WMTS", "KML", "WCS"];

    /// <summary>
    /// Turns a service's OGC faces off and on — its owner's act or an administrator's, as ArcGIS Manager's
    /// per-service capabilities: ADR-166. The ArcGIS face is not here; it is the service.
    /// </summary>
    private static async Task SetOgcOffAsync(
        HttpContext context, string name, string? folder, OgcOffRequest request, IAdminCatalog catalog,
        IAuditLog audit, PostgresLayerCatalog owners, CancellationToken cancellation)
    {
        ArgumentNullException.ThrowIfNull(request);
        string? at = string.IsNullOrWhiteSpace(folder) ? null : folder.Trim();

        if (!await ManagesServiceAsync(context, owners, at, name, "turn OGC faces off for", cancellation).ConfigureAwait(false))
        {
            return;
        }

        List<string> off = [];

        foreach (string? asked in request.Off ?? [])
        {
            if (OgcFaces.FirstOrDefault(f => string.Equals(f, asked?.Trim(), StringComparison.OrdinalIgnoreCase)) is not { } face)
            {
                await Refuse(context, 400, $"'{asked}' is not an OGC face. They are {string.Join(", ", OgcFaces)}.").ConfigureAwait(false);
                return;
            }

            if (!off.Contains(face))
            {
                off.Add(face);
            }
        }

        if (!await catalog.SetOgcOffAsync(name, at, off, cancellation).ConfigureAwait(false))
        {
            await Refuse(context, 404, $"No service '{name}'" + (at is null ? " at the root." : $" in folder '{at}'."))
                .ConfigureAwait(false);
            return;
        }

        await AuditAsync(context, audit, "service.ogc", name, Detail(new { folder = at, off }), succeeded: true, cancellation)
            .ConfigureAwait(false);

        await Results.Json(new { name, folder = at, ogcOff = off }).ExecuteAsync(context).ConfigureAwait(false);
    }

    /// <summary>
    /// Protects a service from deletion, or stops protecting it — its owner's act or an administrator's; the delete
    /// routes refuse a protected service (ADR-102 condition 2, owner decision 2026-10-01).
    /// </summary>
    internal static async Task SetDeleteProtectedAsync(
        HttpContext context, string name, string? folder, ProtectionRequest request, IAdminCatalog catalog,
        IAuditLog audit, PostgresLayerCatalog owners, CancellationToken cancellation)
    {
        ArgumentNullException.ThrowIfNull(request);
        string? at = string.IsNullOrWhiteSpace(folder) ? null : folder.Trim();

        if (!await ManagesServiceAsync(context, owners, at, name, "change the protection of", cancellation).ConfigureAwait(false))
        {
            return;
        }

        if (!await catalog.SetDeleteProtectedAsync(name, at, request.Protected, cancellation).ConfigureAwait(false))
        {
            await Refuse(context, 404, $"No service '{name}'" + (at is null ? " at the root." : $" in folder '{at}'."))
                .ConfigureAwait(false);
            return;
        }

        await AuditAsync(context, audit, "service.protection", name, Detail(new { folder = at, @protected = request.Protected }),
            succeeded: true, cancellation).ConfigureAwait(false);

        await Results.Json(new { name, folder = at, deleteProtected = request.Protected }).ExecuteAsync(context).ConfigureAwait(false);
    }

    /// <summary>What <c>…/tags</c> reads.</summary>
    internal sealed record TagsRequest(string?[]? Tags);

    /// <summary>Replaces a service's tags — its owner's act, or an administrator's (ADR-075, ADR-111).</summary>
    private static async Task SetServiceTagsAsync(
        HttpContext context, string name, string? folder, TagsRequest request, IAdminCatalog catalog,
        IAuditLog audit, PostgresLayerCatalog owners, CancellationToken cancellation)
    {
        ArgumentNullException.ThrowIfNull(request);
        string? at = string.IsNullOrWhiteSpace(folder) ? null : folder.Trim();

        if (!await ManagesServiceAsync(context, owners, at, name, "tag", cancellation).ConfigureAwait(false))
        {
            return;
        }

        if (ItemTags.Normalise(request.Tags, out string? why) is not { } tags)
        {
            await Refuse(context, 400, why!).ConfigureAwait(false);
            return;
        }

        if (!await catalog.SetServiceTagsAsync(name, at, tags, cancellation).ConfigureAwait(false))
        {
            await Refuse(context, 404, $"No service '{name}'" + (at is null ? " at the root." : $" in folder '{at}'."))
                .ConfigureAwait(false);
            return;
        }

        await AuditAsync(context, audit, "service.tags", name, Detail(new { folder = at, tags }), succeeded: true, cancellation)
            .ConfigureAwait(false);

        await Results.Json(new { name, folder = at, tags }).ExecuteAsync(context).ConfigureAwait(false);
    }

    /// <summary>Replaces a web map's tags — whoever may change the map (ADR-111).</summary>
    private static async Task SetWebMapTagsAsync(
        HttpContext context, string id, TagsRequest request, IWebMapStore maps, IAuditLog audit, CancellationToken cancellation)
    {
        ArgumentNullException.ThrowIfNull(request);
        RequestPrincipal current = context.Features.Get<RequestPrincipal>()!;

        if (await maps.FindAsync(id, cancellation).ConfigureAwait(false) is not { } map
            || !LayerAccess.MayManage(map.Owner, current.Principal, current.Authorization))
        {
            await Refuse(context, 404, "No such map, or not one you may change.").ConfigureAwait(false);
            return;
        }

        if (ItemTags.Normalise(request.Tags, out string? why) is not { } tags)
        {
            await Refuse(context, 400, why!).ConfigureAwait(false);
            return;
        }

        await maps.SetTagsAsync(id, tags, cancellation).ConfigureAwait(false);

        await AuditAsync(context, audit, "webmap.tags", id, Detail(new { tags }), succeeded: true, cancellation)
            .ConfigureAwait(false);

        await Results.Json(new { id, tags }).ExecuteAsync(context).ConfigureAwait(false);
    }

    /// <summary>What <c>…/owner</c> reads: the member who receives the item.</summary>
    internal sealed record OwnerRequest(string? To);

    /// <summary>
    /// Gives one service to another member — Portal's *Change owner* for one item (the ArcGIS review's sixth item).
    /// </summary>
    /// <remarks>
    /// <b>An administrator's act</b>, as in Portal: <c>admin:manageAllContent</c>. Nothing is unpublished, the sharing
    /// and its groups stay, and every URL a client holds still works — the member transfer's rule for one item.
    /// </remarks>
    internal static async Task ChangeServiceOwnerAsync(
        HttpContext context, string name, string? folder, OwnerRequest request, IAdminCatalog catalog,
        IAuditLog audit, CancellationToken cancellation)
    {
        ArgumentNullException.ThrowIfNull(request);

        if (!await Authorize.RequireAsync(context, Privilege.AdminManageAllContent).ConfigureAwait(false))
        {
            return;
        }

        if (request.To is not { Length: > 0 } receiver)
        {
            await Refuse(context, 400, "'to' names the member who receives the service.").ConfigureAwait(false);
            return;
        }

        string? at = string.IsNullOrWhiteSpace(folder) ? null : folder.Trim();

        switch (await catalog.ChangeServiceOwnerAsync(name, at, receiver, cancellation).ConfigureAwait(false))
        {
            case OwnerChange.NoMember:
                await Refuse(context, 404, $"No member '{receiver}' to give it to.").ConfigureAwait(false);
                return;
            case OwnerChange.NoItem:
                await Refuse(context, 404, $"No service '{name}'" + (at is null ? " at the root." : $" in folder '{at}'."))
                    .ConfigureAwait(false);
                return;
        }

        await AuditAsync(context, audit, "service.owner", name, Detail(new { folder = at, to = receiver }),
            succeeded: true, cancellation).ConfigureAwait(false);

        await Results.Json(new
        {
            name,
            folder = at,
            owner = receiver,
            note = $"'{name}' now belongs to '{receiver}'. Its sharing, its groups and its addresses are as they were.",
        }).ExecuteAsync(context).ConfigureAwait(false);
    }

    /// <summary>Gives one web map to another member — an administrator's act; its scope is untouched.</summary>
    internal static async Task ChangeWebMapOwnerAsync(
        HttpContext context, string id, OwnerRequest request, IWebMapStore maps, IAuditLog audit, CancellationToken cancellation)
    {
        ArgumentNullException.ThrowIfNull(request);

        if (!await Authorize.RequireAsync(context, Privilege.AdminManageAllContent).ConfigureAwait(false))
        {
            return;
        }

        if (request.To is not { Length: > 0 } receiver)
        {
            await Refuse(context, 400, "'to' names the member who receives the map.").ConfigureAwait(false);
            return;
        }

        switch (await maps.ChangeOwnerAsync(id, receiver, cancellation).ConfigureAwait(false))
        {
            case OwnerChange.NoMember:
                await Refuse(context, 404, $"No member '{receiver}' to give it to.").ConfigureAwait(false);
                return;
            case OwnerChange.NoItem:
                await Refuse(context, 404, "No such map.").ConfigureAwait(false);
                return;
        }

        await AuditAsync(context, audit, "webmap.owner", id, Detail(new { to = receiver }), succeeded: true, cancellation)
            .ConfigureAwait(false);

        await Results.Json(new { id, owner = receiver }).ExecuteAsync(context).ConfigureAwait(false);
    }

    /// <summary>Refuses with 409 when a service is protected from deletion; true when it may go.</summary>
    /// <remarks>
    /// <b>Also what empties or replaces a layer's rows</b> — owner decision 2026-10-01 for overwrite, and truncate
    /// with it (owner decision the same day): protection that stopped a delete and let every feature be wiped protected the item and not
    /// its data. <paramref name="what"/> names the act in the refusal.
    /// </remarks>
    internal static async Task<bool> NotProtectedAsync(
        HttpContext context, IAdminCatalog catalog, string name, string? folder, CancellationToken cancellation,
        string what = "deleted")
    {
        if (await catalog.FindStewardshipAsync(name, folder, cancellation).ConfigureAwait(false) is { DeleteProtected: true })
        {
            await Refuse(context, 409,
                $"'{name}' is protected from deletion, so its data cannot be {what} either. Its owner or an administrator "
                + "turns that off in Settings › General first.")
                .ConfigureAwait(false);
            return false;
        }

        return true;
    }

    /// <summary>The longest description the item page may store.</summary>
    internal const int MaximumDescriptionLength = 4000;

    /// <summary>The longest credits the item page may store — a line in a map's attribution, not a licence.</summary>
    internal const int MaximumCreditsLength = 1000;

    /// <summary>
    /// Replaces an ordinary service's credits — the copyright and attribution its data asks for, ArcGIS's
    /// <c>copyrightText</c> and Portal's <c>accessInformation</c>, which every client shows in its attribution. Its owner's
    /// act, or an administrator's (ADR-075).
    /// </summary>
    /// <remarks>
    /// <b>2026-10-13.</b> Every service document wrote <c>copyrightText</c> as an empty string and nothing stored one, so
    /// the showcase's Copernicus attribution sat in the description, where no client's attribution reads it (the ArcGIS
    /// veteran's review).
    /// </remarks>
    private static async Task SetServiceCreditsAsync(
        HttpContext context,
        string name,
        string? folder,
        CreditsRequest request,
        IAdminCatalog catalog,
        IAuditLog audit,
        PostgresLayerCatalog owners,
        CancellationToken cancellation)
    {
        ArgumentNullException.ThrowIfNull(request);
        ArgumentNullException.ThrowIfNull(catalog);

        string? text = string.IsNullOrWhiteSpace(request.Credits) ? null : request.Credits.Trim();

        if (text is { Length: > MaximumCreditsLength })
        {
            await Refuse(context, 400,
                $"Credits may be at most {MaximumCreditsLength} characters; these are {text.Length}.")
                .ConfigureAwait(false);
            return;
        }

        string? at = string.IsNullOrWhiteSpace(folder) ? null : folder.Trim();

        if (!await ManagesServiceAsync(context, owners, at, name, "change the credits of", cancellation).ConfigureAwait(false))
        {
            return;
        }

        if (!await catalog.SetServiceCreditsAsync(name, at, text, cancellation).ConfigureAwait(false))
        {
            await Refuse(context, 404,
                $"No service '{name}'" + (at is null ? " at the root." : $" in folder '{at}'."))
                .ConfigureAwait(false);
            return;
        }

        await AuditAsync(
            context, audit, "service.credits", name,
            Detail(new { folder = at, credits = text }),
            succeeded: true, cancellation).ConfigureAwait(false);

        await Results.Json(new { name, folder = at, credits = text })
            .ExecuteAsync(context).ConfigureAwait(false);
    }

    /// <summary>
    /// Replaces an ordinary service's description — its owner's act, or an administrator's (ADR-075).
    /// </summary>
    /// <remarks>
    /// <b>2026-09-30.</b> The column has been on <c>service</c> since the catalogue began and only the
    /// publish composition wrote it, so the item page asked for a description it gave no way to write.
    /// Bounded, because it is shown in every listing and audited in full.
    /// </remarks>
    private static async Task SetServiceDescriptionAsync(
        HttpContext context,
        string name,
        string? folder,
        DescriptionRequest request,
        IAdminCatalog catalog,
        IAuditLog audit,
        PostgresLayerCatalog owners,
        CancellationToken cancellation)
    {
        ArgumentNullException.ThrowIfNull(request);
        ArgumentNullException.ThrowIfNull(catalog);

        string? text = string.IsNullOrWhiteSpace(request.Description) ? null : request.Description.Trim();

        if (text is { Length: > MaximumDescriptionLength })
        {
            await Refuse(context, 400,
                $"A description may be at most {MaximumDescriptionLength} characters; this one is {text.Length}.")
                .ConfigureAwait(false);
            return;
        }

        string? at = string.IsNullOrWhiteSpace(folder) ? null : folder.Trim();

        if (!await ManagesServiceAsync(context, owners, at, name, "describe", cancellation).ConfigureAwait(false))
        {
            return;
        }

        if (!await catalog.SetServiceDescriptionAsync(name, at, text, cancellation).ConfigureAwait(false))
        {
            await Refuse(context, 404,
                $"No service '{name}'" + (at is null ? " at the root." : $" in folder '{at}'."))
                .ConfigureAwait(false);
            return;
        }

        await AuditAsync(
            context, audit, "service.describe", name,
            Detail(new { folder = at, description = text }),
            succeeded: true, cancellation).ConfigureAwait(false);

        await Results.Json(new { name, folder = at, description = text })
            .ExecuteAsync(context).ConfigureAwait(false);
    }

    /// <summary>
    /// Replaces a service item's title — its owner's act, or an administrator's, as its description is (ADR-260).
    /// </summary>
    /// <remarks>
    /// <b>The title, not the name.</b> The name stays the service's address. An empty title is the name again, which is
    /// what every service's title was until this door existed.
    /// </remarks>
    private static async Task SetServiceTitleAsync(
        HttpContext context,
        string name,
        string? folder,
        TitleRequest request,
        IAdminCatalog catalog,
        IAuditLog audit,
        PostgresLayerCatalog owners,
        CancellationToken cancellation)
    {
        ArgumentNullException.ThrowIfNull(request);
        ArgumentNullException.ThrowIfNull(catalog);

        string title = string.IsNullOrWhiteSpace(request.Title) ? name.Trim() : request.Title.Trim();

        if (title.Length > WebMaps.MaximumTitleLength)
        {
            await Refuse(context, 400,
                $"A title may be at most {WebMaps.MaximumTitleLength} characters; this one is {title.Length}.")
                .ConfigureAwait(false);
            return;
        }

        string? at = string.IsNullOrWhiteSpace(folder) ? null : folder.Trim();

        if (!await ManagesServiceAsync(context, owners, at, name, "retitle", cancellation).ConfigureAwait(false))
        {
            return;
        }

        if (!await catalog.SetServiceTitleAsync(name, at, title, cancellation).ConfigureAwait(false))
        {
            await Refuse(context, 404,
                $"No service '{name}'" + (at is null ? " at the root." : $" in folder '{at}'."))
                .ConfigureAwait(false);
            return;
        }

        await AuditAsync(
            context, audit, "service.title", name,
            Detail(new { folder = at, title }),
            succeeded: true, cancellation).ConfigureAwait(false);

        await Results.Json(new { name, folder = at, title })
            .ExecuteAsync(context).ConfigureAwait(false);
    }

    internal static async Task SetServiceSharingAsync(
        HttpContext context,
        string name,
        string? folder,
        SharingRequest request,
        PostgresSystemServices services,
        IAdminCatalog catalog,
        IAuditLog audit,
        PostgresLayerCatalog owners,
        CancellationToken cancellation)
    {
        ArgumentNullException.ThrowIfNull(request);
        ArgumentNullException.ThrowIfNull(catalog);

        if (!TryReadScope(request.Sharing, out SharingScope scope, out string? error))
        {
            await Refuse(context, 400, error!).ConfigureAwait(false);
            return;
        }

        Privilege needed = SharingPrivileges.ToShareAt(scope) is { } named && scope != SharingScope.Group
            ? named
            : Privilege.SharingShareToOrganization;

        if (!await Authorize.RequireAsync(context, needed).ConfigureAwait(false))
        {
            return;
        }

        string? at = string.IsNullOrWhiteSpace(folder) ? null : folder.Trim();

        SystemService? before = await SystemServiceAsync(services, name, folder, cancellation)
            .ConfigureAwait(false);

        if (before is null)
        {
            // ADR-075: whose service it is. A system service is the administrator's and is
            // answered below; a catalogue service is its owner's or an administrator's.
            if (!await ManagesServiceAsync(context, owners, at, name, "share", cancellation).ConfigureAwait(false))
            {
                return;
            }

            // An ordinary service. One statement, and it reports the scope it replaced.
            SharingScope? had = await catalog
                .SetServiceSharingAsync(name, at, scope, cancellation).ConfigureAwait(false);

            if (had is null)
            {
                await Refuse(context, 404,
                    $"No service '{name}'" + (at is null ? " at the root." : $" in folder '{at}'."))
                    .ConfigureAwait(false);
                return;
            }

            await AuditAsync(
                context, audit, "service.share", name,
                Detail(new { folder = at, from = PostgresSharing(had.Value), to = PostgresSharing(scope) }),
                succeeded: true, cancellation).ConfigureAwait(false);

            await Results.Json(new
            {
                name,
                folder = at,
                from = PostgresSharing(had.Value),
                to = PostgresSharing(scope),
            }).ExecuteAsync(context).ConfigureAwait(false);

            return;
        }

        // ADR-220: a system service is already the deployment's, every organisation's; the level is a catalogue item's.
        if (scope == SharingScope.AllOrganizations)
        {
            await Refuse(context, 400,
                $"'{name}' is a system service, which every organization on this server already uses. Share it with the "
                + "organization or the public instead.").ConfigureAwait(false);
            return;
        }

        if (!await services.SetSharingAsync(name, scope, cancellation).ConfigureAwait(false))
        {
            await Refuse(context, 404, $"No service '{name}'.").ConfigureAwait(false);
            return;
        }

        await AuditAsync(
            context, audit, "service.share", name,
            Detail(new
            {
                from = before is { } b ? PostgresSharing(b.Sharing) : null,
                to = PostgresSharing(scope),
            }),
            succeeded: true, cancellation).ConfigureAwait(false);

        await Results.Json(new { name, sharing = PostgresSharing(scope) })
            .ExecuteAsync(context).ConfigureAwait(false);
    }

    /// <summary>
    /// Stores what a service offers — a ceiling, never a grant (ADR-031).
    /// </summary>
    /// <remarks>
    /// <para>
    /// <b>The privilege is <c>admin:manageServer</c>, not a sharing one.</b>
    /// Narrowing what a service does is server administration; it cannot widen who
    /// may read — that is sharing, and ADR-031 §2b keeps the two apart so there are
    /// not two controls over one fact.
    /// </para>
    /// <para>
    /// <b>The refusals are the domain's own words.</b> An unknown capability name
    /// and a non-positive timeout are both refused by
    /// <see cref="ServiceCapabilityLimits"/>, which explains why — an unrecognised
    /// name would be dropped by the intersection, and a zero timeout is how
    /// PostgreSQL spells *no limit*. Catching its exception and returning its
    /// message keeps one explanation rather than a second one written here that can
    /// drift from it.
    /// </para>
    /// </remarks>
    private static async Task SetServiceCapabilitiesAsync(
        HttpContext context,
        string name,
        ServiceCapabilitiesRequest request,
        IAdminCatalog catalog,
        IAuditLog audit,
        CancellationToken cancellation)
    {
        if (!await Authorize.RequireAsync(context, Privilege.AdminManageServer).ConfigureAwait(false))
        {
            return;
        }

        // <b>Refused rather than rounded, because rounding here would raise it.</b> The bound is
        // enforced as Npgsql's command timeout, which is whole seconds, so 500 ms would be applied
        // as 1,000 — a service asking for less time being given more, which is the one direction
        // §2a forbids. Adjusting an operator's number upward without saying so is worse than
        // refusing it, and no service anywhere has a sub-second value set (checked, not assumed),
        // so nothing is being taken away.
        if (request.StatementTimeoutMilliseconds is { } asked and > 0 and < 1000)
        {
            await Refuse(context, 400,
                $"A statement timeout of {asked} ms cannot be honoured exactly: it is enforced in "
                + "whole seconds, so this would be applied as 1000 ms — more time than you asked "
                + "for. Use 1000 or more, or leave it unset for the data source's own bound.")
                .ConfigureAwait(false);
            return;
        }

        // <b>A page size below one is refused in the words the Settings screen uses</b>, rather than as the
        // constructor's exception text, which reached the console with its parameter name and "Actual value
        // was 0" appended — design review 2026-09-24. Above the ceiling is held down, this page's rule.
        if (request.MaxRecordCount is < 1)
        {
            await Refuse(context, 400,
                "A page size is at least 1: a query that may answer nothing is what switching Query off says. "
                + "Leave it empty for the server's page size.")
                .ConfigureAwait(false);
            return;
        }

        if (request.DefaultRecordCount is not null)
        {
            await Refuse(context, 400,
                "defaultRecordCount is not a setting any more: a service has one page size, maxRecordCount, "
                + "which is both what a query naming none answers and the most one answers — ArcGIS's "
                + "rule. Send maxRecordCount alone, or leave it out for the server's page size.")
                .ConfigureAwait(false);
            return;
        }

        ServiceCapabilityLimits limits;

        try
        {
            limits = new ServiceCapabilityLimits(
                request.ServesFeatures,
                request.ServesTiles,
                request.Capabilities,
                request.StatementTimeoutMilliseconds is { } ms
                    ? TimeSpan.FromMilliseconds(ms)
                    : null)
                .With(new ServiceCostCeilings(
                    maximumRecordCount: request.MaxRecordCount,
                    maximumResponseBytes: request.MaxResponseBytes,
                    maximumRequestBytes: request.MaxRequestBytes,
                    maximumEditsPerTransaction: request.MaxEditsPerTransaction,
                    requestDeadline: request.RequestDeadlineSeconds is { } seconds
                        ? TimeSpan.FromSeconds(seconds)
                        : null));
        }
        catch (Exception e) when (e is ArgumentException or ArgumentOutOfRangeException)
        {
            // The sentence the domain wrote, without what .NET appends to it for a developer — the parameter
            // name and the value — which reached an administrator's screen as part of the refusal.
            await Refuse(context, 400, Sentence(e)).ConfigureAwait(false);
            return;
        }

        string? folder = string.IsNullOrWhiteSpace(request.Folder) ? null : request.Folder.Trim();

        // ADR-368 §5.4: a join view's rows are read only, and a ceiling that allowed an edit would promise one.
        if ((limits.Ceiling is null || limits.Ceiling.Any(c => !string.Equals(c, "Query", StringComparison.OrdinalIgnoreCase)))
            && await JoinRefusalAsync(context.RequestServices.GetRequiredService<PostgresLayerCatalog>(), name, folder, cancellation)
                .ConfigureAwait(false) is { } joined)
        {
            await Refuse(context, 400, joined + " It offers Query alone.").ConfigureAwait(false);
            return;
        }

        if (!await catalog
            .SetServiceCapabilitiesAsync(name, folder, limits, cancellation)
            .ConfigureAwait(false))
        {
            await AuditAsync(
                context, audit, "service.capabilities", name,
                Detail(new { folder }), succeeded: false, cancellation).ConfigureAwait(false);

            await Refuse(context, 404,
                $"No service '{name}'" + (folder is null ? " at the root." : $" in folder '{folder}'."))
                .ConfigureAwait(false);
            return;
        }

        await AuditAsync(
            context, audit, "service.capabilities", name,
            Detail(new
            {
                folder,
                servesFeatures = limits.ServesFeatures,
                servesTiles = limits.ServesTiles,
                capabilities = limits.Ceiling,
                statementTimeoutMs = limits.StatementTimeout?.TotalMilliseconds,
                requestDeadlineSeconds = limits.Cost.RequestDeadline?.TotalSeconds,
            }),
            succeeded: true, cancellation).ConfigureAwait(false);

        await Results.Json(new
        {
            name,
            folder,
            servesFeatures = limits.ServesFeatures,
            servesTiles = limits.ServesTiles,
            capabilities = limits.Ceiling,
            statementTimeoutMs = limits.StatementTimeout is { } t ? (int?)t.TotalMilliseconds : null,
            maxRecordCount = limits.Cost.MaximumRecordCount,
            maxResponseBytes = limits.Cost.MaximumResponseBytes,
            maxRequestBytes = limits.Cost.MaximumRequestBytes,
            maxEditsPerTransaction = limits.Cost.MaximumEditsPerTransaction,
            requestDeadlineSeconds = limits.Cost.RequestDeadline is { } deadline
                ? (int?)deadline.TotalSeconds
                : null,

            // <b>Said back, because a ceiling is easy to misread as a grant.</b> An
            // operator who ticks Update on a service whose readers lack the
            // privilege will see no change in behaviour, and this is where that is
            // explained rather than in a document they are not reading.
            note = limits.IsUnset
                ? "Nothing is configured, so this service offers whatever its data supports and "
                  + "its callers' privileges allow."
                : "These are limits, not grants: a caller still needs the privilege. What is "
                  + "served is the intersection of the data, this configuration, and the caller.",
        }).ExecuteAsync(context).ConfigureAwait(false);
    }

    /// <summary>
    /// Says what a service is configured to offer.
    /// </summary>
    /// <remarks>
    /// <para>
    /// <b>Same shape as the write, deliberately.</b> The console reads this into the
    /// same controls it later PUTs back, so a difference between the two documents
    /// would show up as a field that silently resets. The one difference is
    /// <c>configured</c>: a caller cannot otherwise distinguish "nothing set" from
    /// "everything set to the default", and those mean different things the next time
    /// the server's own defaults change.
    /// </para>
    /// <para>
    /// <b>Read, not audited.</b> The write is in the audit log because it changes what
    /// the server does; reading a ceiling changes nothing, and an audit trail that
    /// records every screen opening is one nobody reads.
    /// </para>
    /// </remarks>
    /// <summary>
    /// Which kind of service this is, asked of the one catalogue that can answer.
    /// </summary>
    /// <remarks>
    /// <b>A lookup rather than a column on the limits row, because the limits row is a
    /// feature service's.</b> An ImageServer has no capability ceiling and never will;
    /// what the console needs from here is one fact to stop it drawing five operations
    /// the service does not answer.
    /// </remarks>
    /// <summary>Who may read a service, for a page that shows one service.</summary>
    /// <param name="catalog">The admin catalogue.</param>
    /// <param name="coverages">The coverage catalogue.</param>
    /// <param name="name">The service.</param>
    /// <param name="folder">Its folder, or null.</param>
    /// <param name="cancellation">Cancellation.</param>
    /// <returns>The scope, lower-cased, or null when the service is not found.</returns>
    /// <remarks>
    /// <para>
    /// <b>Two catalogues, because a coverage is not in the feature-service listing.</b> An
    /// ImageServer holds a coverage and is a row in `coverage`; asking only
    /// `ListServicesAsync` would report every image service as *not found* and the page would
    /// show nothing — which is the same class of omission
    /// [D-136](../../docs/architecture-debt.md) records, arriving through a different door.
    /// </para>
    /// <para>
    /// <b>A listing rather than a lookup, because there is no lookup.</b>
    /// `IAdminCatalog` answers *every service* and nothing narrower; adding a
    /// single-service read for one field on one page would be a port change for a caption.
    /// The listing is already what the services screen reads on every visit.
    /// </para>
    /// </remarks>
    private static async Task<string?> SharingOfAsync(
        IAdminCatalog catalog,
        ICoverageCatalog coverages,
        string name,
        string? folder,
        CancellationToken cancellation)
    {
        ArgumentNullException.ThrowIfNull(catalog);
        ArgumentNullException.ThrowIfNull(coverages);

        if (await coverages.FindAsync(folder, name, cancellation).ConfigureAwait(false)
            is { } coverage)
        {
            return coverage.Sharing.ToString().ToLowerInvariant();
        }

        foreach (AdminService service in
            await catalog.ListServicesAsync(cancellation).ConfigureAwait(false))
        {
            if (string.Equals(service.Name, name, StringComparison.Ordinal)
                && string.Equals(service.Folder, folder, StringComparison.Ordinal))
            {
                return service.Sharing.ToString().ToLowerInvariant();
            }
        }

        return null;
    }

    private static async Task<string> KindOfAsync(
        ICoverageCatalog coverages,
        string name,
        string? folder,
        CancellationToken cancellation)
    {
        ArgumentNullException.ThrowIfNull(coverages);

        string? at = string.IsNullOrWhiteSpace(folder) ? null : folder.Trim();

        return await coverages.FindAsync(at, name, cancellation).ConfigureAwait(false) is not null
            ? "ImageServer"
            : "FeatureServer";
    }

    private static async Task GetServiceCapabilitiesAsync(
        HttpContext context,
        string name,
        string? folder,
        IAdminCatalog catalog,
        ICoverageCatalog coverages,
        HostSettings settings,
        CancellationToken cancellation)
    {
        if (!await Authorize.RequireAsync(context, Privilege.AdminManageServer).ConfigureAwait(false))
        {
            return;
        }

        string? at = string.IsNullOrWhiteSpace(folder) ? null : folder.Trim();

        ServiceCapabilityLimits? limits = await catalog
            .FindServiceCapabilitiesAsync(name, at, cancellation).ConfigureAwait(false);

        if (limits is null)
        {
            await Refuse(context, 404,
                $"No service '{name}'" + (at is null ? " at the root." : $" in folder '{at}'."))
                .ConfigureAwait(false);
            return;
        }

        await Results.Json(new
        {
            name,
            folder = at,
            configured = !limits.IsUnset,

            // <b>What the server itself allows, so the console can show it as the placeholder.</b>
            // This file's own rule about controls: a box displaying a figure it did not read is a
            // box that lies the moment somebody changes the setting. `Graticula:RequestDeadline-
            // Seconds` is a deployment's choice, so 600 hard-coded in the console would be wrong
            // for any deployment that chose otherwise. Nought means the deployment asked for no
            // bound at all, which the console says in words rather than as a number.
            serverRequestDeadlineSeconds = settings.RequestDeadline > TimeSpan.Zero
                ? (int?)settings.RequestDeadline.TotalSeconds
                : null,

            // <b>The kind, so the console can tell which settings apply.</b> This
            // endpoint answers for any service and every field below describes a
            // feature service; an ImageServer holds a coverage and has none of them,
            // so the console needs one fact to know not to draw them. Reading it from
            // the row rather than inferring it from null capabilities: a feature
            // service that has never been configured has nulls too.
            kind = await KindOfAsync(coverages, name, at, cancellation)
                .ConfigureAwait(false),

            // <b>And who may read it, because the page that shows a service's settings said
            // nothing about that.</b> [D-141](../../docs/architecture-debt.md): sharing is a
            // pill on the services list, and an operator who arrived from a bookmark or a
            // shared link — the path that was broken for a different reason the same day —
            // read a whole settings page with no sign of whether the thing was private.
            // *You can see it on the other screen* is not an answer when the other screen is
            // not the one they are on.
            sharing = await SharingOfAsync(catalog, coverages, name, at, cancellation)
                .ConfigureAwait(false),

            servesFeatures = limits.ServesFeatures,
            servesTiles = limits.ServesTiles,
            capabilities = limits.Ceiling,

            // <b>Not the export policy (ADR-098), which is read and written at …/exports.</b> This document is
            // read, changed and PUT back whole, and an object here that the PUT does not take broke exactly that:
            // CeilingReachesEveryReadFaceTests read it, could not write it back, and left three fixture services
            // with a face turned off (2026-09-29, 99 conformance failures from one). Every value here must be one
            // this route's PUT accepts.
            statementTimeoutMs = limits.StatementTimeout is { } t ? (int?)t.TotalMilliseconds : null,
            maxRecordCount = limits.Cost.MaximumRecordCount,

            // What an empty page size means for this service: the server's, set on Settings — V-70; and the
            // ceiling a value is held down to, which the page says rather than leaving to be discovered.
            serverPageSize = await ServerPageSize.OfAsync(context, cancellation).ConfigureAwait(false),
            pageSizeCeiling = Math.Clamp(settings.MaximumRecordCount, 1, Graticula.Features.FeatureQuery.MaximumLimit),
            maxResponseBytes = limits.Cost.MaximumResponseBytes,
            maxRequestBytes = limits.Cost.MaximumRequestBytes,
            maxEditsPerTransaction = limits.Cost.MaximumEditsPerTransaction,
            requestDeadlineSeconds = limits.Cost.RequestDeadline is { } deadline
                ? (int?)deadline.TotalSeconds
                : null,
        }).ExecuteAsync(context).ConfigureAwait(false);
    }

    /// <summary>
    /// Every role, what it grants, and the catalogue it is drawn from.
    /// </summary>
    /// <remarks>
    /// <para>
    /// <b>The catalogue travels with the answer, and that is what makes the screen possible.</b> A
    /// console that knew the privilege list would carry a second copy of it, and the two would
    /// disagree the first time one moved — the failure ADR-035 §2 spends three bullets on. So the
    /// response says which privileges exist, which section each belongs to, what each requires and
    /// what each already contains.
    /// </para>
    /// <para>
    /// <b>The administrator is reported with its rows and marked as unchangeable.</b> §4b: the
    /// authorization check never reads them, so they are there for the screen to show. Saying
    /// *"cannot be edited"* in the document is what lets the console disable the controls rather than
    /// letting somebody try.
    /// </para>
    /// </remarks>
    private static async Task ListRolesAsync(
        HttpContext context,
        IRoleDirectory roles,
        IRoleGrants grants,
        CancellationToken cancellation)
    {
        if (!await Authorize.RequireAsync(context, Privilege.AdminManageRoles).ConfigureAwait(false))
        {
            return;
        }

        IReadOnlyList<RoleGrant> held = await roles.ListAsync(cancellation).ConfigureAwait(false);

        // <b>What the running server is actually using, beside what the store says.</b> They are the
        // same set unless something is wrong, and *unless something is wrong* is not a thing an
        // operator can check without being shown both. This exists because they disagreed during
        // development and no screen could have told anybody.
        ImmutableDictionary<string, ImmutableHashSet<Privilege>> inForce = grants.All();

        await Results.Json(new
        {
            roles = held.Select(r => new
            {
                name = r.Name,
                description = r.Description,
                builtIn = r.BuiltIn,
                members = r.Members,
                privileges = r.Privileges.Select(Roles.NameOf).OrderBy(n => n, StringComparer.Ordinal),

                // The administrator, and only the administrator. A built-in role's *privileges* are
                // editable — the owner's rule is about the administrator, not about being built in.
                editable = !string.Equals(r.Name, Roles.Administrator, StringComparison.Ordinal)
                    && BuiltInRoleRefusal(r.Name) is null,

                // Built-in roles cannot be deleted, because the migration seed would recreate them
                // on a fresh store and the two would disagree about what exists.
                removable = !r.BuiltIn,

                // What this process is enforcing right now. Equal to `privileges` unless a refresh
                // has been missed, which is worth being able to see rather than deduce.
                inForce = (inForce.TryGetValue(StoredRoleName(context, r.Name), out ImmutableHashSet<Privilege>? live)
                        ? live
                        : [])
                    .Select(Roles.NameOf).OrderBy(n => n, StringComparer.Ordinal),
            }),

            catalogue = Roles.AllPrivileges.Select(p => new
            {
                name = Roles.NameOf(p),

                // <b>What it lets somebody do, D-100.</b> The screen an administrator reads to
                // decide who can do what carried eighteen bare identifiers and no meaning. The
                // sentence lives beside the enum, so a privilege cannot be added without one.
                description = Roles.DescriptionOf(p),

                administrative = Roles.IsAdministrative(p),

                // <b>Which user types cannot carry it, from the table that enforces it.</b>
                // ADR-018 §1: what somebody may do is their type's ceiling intersected with what
                // their roles grant, so a privilege ticked here does nothing for a member whose
                // type withholds it — and until this field the Roles screen could not say which
                // ticks those were. Computed from `UserTypes.Ceilings` rather than restated, so
                // the screen and the refusal cannot disagree: a type added to that table appears
                // here without anybody remembering to add it.
                cappedFor = UserTypes.All
                    .Where(t => !UserTypes.CeilingOf(t).Contains(p))
                    .ToArray(),

                // <b>And the shortest true sentence about it, computed here because the order is
                // this table's rather than the screen's.</b> `UserTypes.All` is a ladder — viewer,
                // editor, creator, unrestricted — so *the first type that carries it* says the
                // whole of the ceiling in two words where `cappedFor` needs a list. Measured
                // 2026-09-05: every one of the eighteen is capped for somebody, because a viewer
                // carries almost nothing, so a screen that greyed each capped row would grey all
                // eighteen and mean nothing by it. Null when nothing carries it, which cannot
                // happen today and must not be silently rendered as *anyone* if it ever does.
                leastUserType = UserTypes.All
                    .FirstOrDefault(t => UserTypes.CeilingOf(t).Contains(p)),

                requires = Roles.Prerequisites.TryGetValue(p, out var needs)
                    ? needs.Select(Roles.NameOf)
                    : [],
                includes = Roles.Implies.TryGetValue(p, out var narrower)
                    ? narrower.Select(Roles.NameOf)
                    : [],
            }),

            note = "An administrator passes every privilege check without consulting these rows "
                + "(ADR-035 §4b), so its grants are shown and cannot be changed. Everything else "
                + "is a ceiling narrowed further by each member's user type.",
        }).ExecuteAsync(context).ConfigureAwait(false);
    }

    /// <summary>Creates a role.</summary>
    private static async Task CreateRoleAsync(
        HttpContext context,
        NewRoleRequest request,
        IRoleDirectory roles,
        IRoleGrants grants,
        IAuditLog audit,
        CancellationToken cancellation)
    {
        ArgumentNullException.ThrowIfNull(request);

        if (!await Authorize.RequireAsync(context, Privilege.AdminManageRoles).ConfigureAwait(false))
        {
            return;
        }

        if (string.IsNullOrWhiteSpace(request.Name))
        {
            await Refuse(context, 400, "'name' is required.").ConfigureAwait(false);
            return;
        }

        // ADR-204 §5e item 18: a backslash separates an organisation from a name, and a built-in's name is taken in
        // every organisation — ArcGIS Online's rule, that a custom role is not named as a default one.
        if (request.Name.Contains('\\', StringComparison.Ordinal)
            || Roles.All.Contains(request.Name.Trim(), StringComparer.OrdinalIgnoreCase))
        {
            await Refuse(context, 400, request.Name.Contains('\\', StringComparison.Ordinal)
                ? $"'{request.Name.Trim()}' cannot be a role's name: a backslash separates an organization from a "
                    + "name, so a role's name may not hold one."
                : $"'{request.Name.Trim()}' is a built-in role's name, which is taken in every organization. Choose "
                    + "another name for the custom role.").ConfigureAwait(false);
            return;
        }

        (RoleChange outcome, string? detail) = await roles.CreateAsync(
            request.Name.Trim(),
            request.Description?.Trim() ?? string.Empty,
            request.Privileges ?? [],
            cancellation).ConfigureAwait(false);

        if (outcome != RoleChange.Done)
        {
            await RefuseRoleChangeAsync(context, request.Name, outcome, detail).ConfigureAwait(false);
            return;
        }

        await grants.RefreshAsync(cancellation).ConfigureAwait(false);

        await AuditAsync(
            context, audit, "role.create", request.Name,
            Detail(new { privileges = request.Privileges ?? [] }),
            succeeded: true, cancellation).ConfigureAwait(false);

        await Results.Json(new
        {
            name = request.Name.Trim(),
            privileges = request.Privileges ?? [],
            note = "It grants nothing to anybody until a member is given it.",
        }, statusCode: StatusCodes.Status201Created).ExecuteAsync(context).ConfigureAwait(false);
    }

    /// <summary>Replaces what a role grants.</summary>
    private static async Task SetRolePrivilegesAsync(
        HttpContext context,
        string name,
        RolePrivilegesRequest request,
        IRoleDirectory roles,
        IRoleGrants grants,
        IAuditLog audit,
        CancellationToken cancellation)
    {
        ArgumentNullException.ThrowIfNull(request);

        if (!await Authorize.RequireAsync(context, Privilege.AdminManageRoles).ConfigureAwait(false))
        {
            return;
        }

        if (request.Privileges is null)
        {
            await Refuse(context, 400,
                "'privileges' is required, and an empty array is how a role is emptied. Omitting it "
                + "would make *grant nothing* and *leave unchanged* the same request.")
                .ConfigureAwait(false);
            return;
        }

        if (BuiltInRoleRefusal(name) is { } builtIn)
        {
            await Refuse(context, 409, builtIn).ConfigureAwait(false);
            return;
        }

        (RoleChange outcome, string? detail) = await roles
            .SetPrivilegesAsync(name, request.Privileges, cancellation).ConfigureAwait(false);

        if (outcome != RoleChange.Done)
        {
            await RefuseRoleChangeAsync(context, name, outcome, detail).ConfigureAwait(false);
            return;
        }

        // <b>Before the response, not after.</b> An administrator who has just revoked a privilege
        // and is told it worked must not have the next request answered from a stale set — ADR-031
        // §2b's argument for sharing, and a revocation is the direction where staleness is unsafe.
        await grants.RefreshAsync(cancellation).ConfigureAwait(false);

        await AuditAsync(
            context, audit, "role.privileges", name,
            Detail(new { privileges = request.Privileges }),
            succeeded: true, cancellation).ConfigureAwait(false);

        await Results.Json(new
        {
            name,
            privileges = request.Privileges,
            note = "In force now. Each member's user type still narrows what this confers on them.",
        }).ExecuteAsync(context).ConfigureAwait(false);
    }

    /// <summary>Removes a role nobody holds.</summary>
    private static async Task DeleteRoleAsync(
        HttpContext context,
        string name,
        IRoleDirectory roles,
        IRoleGrants grants,
        IAuditLog audit,
        CancellationToken cancellation)
    {
        if (!await Authorize.RequireAsync(context, Privilege.AdminManageRoles).ConfigureAwait(false))
        {
            return;
        }

        RoleChange outcome = await roles.RemoveAsync(name, cancellation).ConfigureAwait(false);

        if (outcome != RoleChange.Done)
        {
            await RefuseRoleChangeAsync(context, name, outcome, null).ConfigureAwait(false);
            return;
        }

        await grants.RefreshAsync(cancellation).ConfigureAwait(false);

        await AuditAsync(
            context, audit, "role.delete", name, Detail(new { removed = name }),
            succeeded: true, cancellation).ConfigureAwait(false);

        await Results.Json(new { name, removed = true })
            .ExecuteAsync(context).ConfigureAwait(false);
    }

    /// <summary>
    /// One refusal per outcome, each saying what to do instead.
    /// </summary>
    /// <remarks>
    /// <b>In one place because the three handlers share every outcome.</b> A refusal written per
    /// handler is how two of them come to disagree about what *"still held"* means.
    /// </remarks>
    private static Task RefuseRoleChangeAsync(
        HttpContext context, string name, RoleChange outcome, string? detail) => outcome switch
    {
        RoleChange.Absent => Refuse(context, 404, $"No role '{name}'."),

        RoleChange.Exists => Refuse(context, 409,
            $"A role called '{name}' already exists. Edit its privileges instead, or choose "
            + "another name."),

        RoleChange.Administrator => Refuse(context, 409,
            "The administrator role cannot be changed or removed. Its authority is a property of "
            + "the server rather than a set of rows — it passes every privilege check without "
            + "consulting them (ADR-035 §4b) — so an accepted edit would change nothing while "
            + "appearing to. To take administrative power away from somebody, change their role "
            + "rather than the role's privileges."),

        RoleChange.BuiltIn => Refuse(context, 409,
            $"'{name}' is one of the five roles this server ships with, and it cannot be removed: "
            + "the schema seed recreates it on a fresh store, so removing it here would leave two "
            + "answers about which roles exist. "
            + (BuiltInRoleRefusal(name) is null
                ? $"Its privileges are editable — PUT /admin/roles/{name}/privileges — and a role you no longer want "
                    + "can be emptied."
                : "While this server holds several organizations its privileges are fixed too, because every "
                    + "organization shares it; make a custom role instead.")),

        RoleChange.MissingPrerequisite => Refuse(context, 400,
            $"{detail}. That privilege is useless without the one it requires, so it is refused "
            + "rather than quietly granted alongside it: adding a privilege you did not tick would "
            + "widen the role without saying so. Tick the prerequisite, or untick this."),

        RoleChange.UnknownPrivilege => Refuse(context, 400,
            $"'{detail}' is not a privilege this server has. GET /admin/roles lists every one, "
            + "with what each requires."),

        RoleChange.StillHeld => Refuse(context, 409,
            $"Members still hold '{name}', so removing it would quietly reduce what they may do. "
            + "Change their roles first — GET /admin/members says who holds what."),

        _ => Refuse(context, 500, "Unhandled role outcome."),
    };

    /// <summary>
    /// Whether this caller may act on the administrator role, and the refusal if not.
    /// </summary>
    /// <param name="context">The request.</param>
    /// <param name="what">What they were trying to do, for the sentence.</param>
    /// <returns>True to proceed. If false, the response has been written.</returns>
    /// <remarks>
    /// <para>
    /// <b>ADR-035 §4g and condition 7: reserved by role, not by privilege.</b> Three acts are the
    /// administrator's alone — changing a role to or from administrator, deleting an administrator,
    /// and resetting an administrator's password. All three used to require
    /// <c>admin:manageMembers</c>, and since ADR-035 a deployment can grant that to any role it
    /// likes. So a role holding it could make its own holder an administrator, and §4a's editability
    /// contained its own defeat: one privilege away from every other.
    /// </para>
    /// <para>
    /// <b>Asked of <see cref="Authorization.IsAdministrator"/>, which is not a set of rows.</b> That
    /// flag comes from holding the role, and the role's authority is a property of the code — so no
    /// edit to <c>role_privilege</c> and no <c>UPDATE</c> against the store can produce it.
    /// </para>
    /// <para>
    /// <b>403 rather than 404, unlike the group refusals.</b> Hiding the existence of the
    /// administrator role from somebody who can already list the roles would be hiding nothing; what
    /// this refusal must do is explain that no privilege grants this, or the reader spends their
    /// afternoon editing a role that will never work.
    /// </para>
    /// </remarks>
    internal static async Task<bool> AdministratorOnlyAsync(HttpContext context, string what)
    {
        RequestPrincipal current = context.Features.Get<RequestPrincipal>()!;

        if (current.Authorization.IsAdministrator)
        {
            return true;
        }

        await Refuse(context, 403,
            $"{what} is reserved to the administrator role, and no privilege grants it. Editing a "
            + "role cannot produce this — the administrator's authority is a property of the server "
            + "rather than a set of grants (ADR-035 §4b), and the acts that create or remove an "
            + "administrator are held to the same rule so that no other role can reach it. Ask an "
            + "administrator.").ConfigureAwait(false);

        return false;
    }

    /// <summary>
    /// Groups this caller can see, and where they stand in each.
    /// </summary>
    /// <remarks>
    /// <b>Membership decides what is listed, and <c>admin:manageAllContent</c> widens it.</b> A
    /// group somebody is not in is not theirs to know about — the same reasoning ADR-018 §3b gives
    /// for a private item. An administrator sees all of them because a group whose owner has left
    /// must be administrable, which is ADR-015 §6c's problem in a new place.
    /// </remarks>
    private static async Task ListGroupsAsync(
        HttpContext context,
        IGroupDirectory groups,
        TenantDirectory tenants,
        CancellationToken cancellation)
    {
        RequestPrincipal current = context.Features.Get<RequestPrincipal>()!;

        if (current.Principal.IsAnonymous)
        {
            await Refuse(context, 401, "Groups are for members. Sign in.").ConfigureAwait(false);
            return;
        }

        bool all = current.Authorization.Allows(Privilege.AdminManageAllContent);

        IReadOnlyList<GroupSummary> mine = await groups
            .ListAsync(current.Principal.Id, all, cancellation).ConfigureAwait(false);

        // ADR-204 §5e item 17.4: the groups of other organisations this member is in, as ArcGIS Online lists external
        // groups on the member's own Groups page. They are opened at their organisation's address, where the member
        // reads as an outsider; an organisation that names no address of its own is listed without a link. Answered at
        // home only: an outsider here is already elsewhere, and their home's groups are not this organisation's to list.
        Guid here = context.Features.Get<TenantFeature>()?.Tenant.Id ?? Graticula.Platform.Tenancy.TenantScope.DefaultTenant;
        IReadOnlyList<GroupElsewhere> elsewhere = current.HomeOrganisation is not null
            ? []
            : await tenants.GroupsElsewhereAsync(current.Principal.Id, here, cancellation).ConfigureAwait(false);
        string port = context.Request.Host.Port is { } p ? $":{p}" : string.Empty;

        await Results.Json(new
        {
            elsewhere = elsewhere.Select(g => new
            {
                name = g.Name,
                title = g.Title,
                standing = g.Standing,
                organization = new { key = g.Tenant.Key, name = g.Tenant.Name },
                url = g.Tenant.Hosts.Count == 0 ? null : $"{context.Request.Scheme}://{g.Tenant.Hosts[0]}{port}/studio/",
            }),

            groups = mine.Select(g => new
            {
                name = g.Name,
                title = g.Title,
                description = g.Description,
                owner = g.Owner,
                itemUpdate = Wire(g.ItemUpdate),
                summary = g.Summary,
                visibility = Wire(g.Visibility),
                joinPolicy = Wire(g.JoinPolicy),
                contribute = Wire(g.Contribute),
                deleteLocked = g.DeleteLocked,
                createdAt = g.CreatedAt,
                members = g.Members,
                items = g.Items,
                standing = g.Standing.ToString().ToLowerInvariant(),

                // What this caller may do to this group, so the screen does not have to work it out
                // from `standing` and a privilege list and get it wrong differently from the server.
                mayManage = all
                    || g.Standing is GroupStanding.Owner or GroupStanding.Manager,
                mayDelete = all || g.Standing == GroupStanding.Owner,
                mayJoin = MayJoin(current, g),
            }),

            // <b>"Or can find" since ADR-256 §5.7.</b> The list has carried the public and organisation-visible groups the
            // caller is outside since visibility was enforced (PostgresGroupDirectory.ListAsync), and this sentence said
            // only *own or belong to* — wrong on exactly the rows a Join button is for.
            listing = all ? "every group on the server" : "groups you are in or can find",

            note = "A group confers reading: what is shared with it is readable by its members "
                + "and by nobody else. A group whose itemUpdate is allItems also confers "
                + "editing what is shared with it, to every member, whatever privileges they "
                + "hold (ADR-036 §4a-i, owner decision 2026-08-25). Any other group leaves "
                + "editing to features:edit and features:fullEdit.",
        }).ExecuteAsync(context).ConfigureAwait(false);
    }

    /// <summary>One group, its members and what is shared with it.</summary>
    internal static async Task DescribeGroupAsync(
        HttpContext context,
        string name,
        IGroupDirectory groups,
        CancellationToken cancellation)
    {
        RequestPrincipal current = context.Features.Get<RequestPrincipal>()!;

        if (current.Principal.IsAnonymous)
        {
            await Refuse(context, 401, "Groups are for members. Sign in.").ConfigureAwait(false);
            return;
        }

        bool all = current.Authorization.Allows(Privilege.AdminManageAllContent);

        IReadOnlyList<GroupSummary> visible = await groups
            .ListAsync(current.Principal.Id, all, cancellation).ConfigureAwait(false);

        GroupSummary? found = visible
            .FirstOrDefault(g => string.Equals(g.Name, name, StringComparison.OrdinalIgnoreCase));

        if (found is null)
        {
            // <b>404 rather than 403, and the reason is ADR-018's.</b> A 403 on a named group
            // confirms it exists, which turns this endpoint into a directory of every group on the
            // server for anybody who can guess names.
            await Refuse(context, 404, $"No group '{name}'.").ConfigureAwait(false);
            return;
        }

        // <b>An outsider reached this group through its visibility, and gets its identity and not its
        // contents.</b> ADR-036 §4g: being able to see that a group exists is not being able to read
        // what is in it. So the member list and the item list are withheld on standing rather than
        // filtered — a filtered list of nine members that renders as zero reads as an empty group,
        // which is a different false statement rather than none.
        //
        // <b>An administrator is not an outsider here even when they are outside the group</b>, which
        // is the same exception every other group act makes: a group whose owner has left still has to
        // be administrable.
        bool inside = all || found.Standing != GroupStanding.Outside;

        /*
          <b>And who, among those inside, may see who else is — owner decision 2026-08-25.</b>
          `memberList = managers` narrows the list to the group's owner and its managers.
          Before this setting existed the list went to anybody inside, which is the wider of
          the two values and stays the default.

          <b>An administrator passes, as they do at every other group act.</b> A group whose
          owner has left still has to be administrable, and a member list an administrator
          cannot read is one they cannot repair.

          <b>Withheld, not filtered.</b> The same reasoning as `inside` above: a filtered list
          of nine members that renders as zero reads as an empty group, which is a different
          false statement rather than none. `null` says *not yours to see*; `[]` would say
          *nobody is in it*.
        */
        bool seesMembers = inside
            && (all
                || found.MemberList == GroupMemberList.Members
                || found.Standing is GroupStanding.Owner or GroupStanding.Manager);

        await Results.Json(new
        {
            id = found.Id.ToString("N"),
            name = found.Name,
            title = found.Title,
            summary = found.Summary,
            description = found.Description,
            owner = found.Owner,
            itemUpdate = Wire(found.ItemUpdate),

            // <b>These two were in the listing and not here, and the group's page reads them seven
            // times.</b> So `undefined` was falsy for every caller: the owner of a group, and an
            // unrestricted administrator, were shown a Settings tab saying *"these are the owner's and
            // its managers' to set"* and no controls at all, while a plain member's view was
            // accidentally correct. **The page's whole write surface was invisible to exactly the
            // people it was built for.**
            //
            // <b>Third time in this project that a control has been present and unseeable</b> — after
            // the groups screen's first-run form and *New group* writing into a hidden container — and
            // the lesson from those is the cheap one: assert `offsetParent`, not presence. Found by a
            // design review that could not review the page until it worked around this.
            mayManage = all || found.Standing is GroupStanding.Owner or GroupStanding.Manager,
            mayDelete = all || found.Standing == GroupStanding.Owner,

            visibility = Wire(found.Visibility),
            joinPolicy = Wire(found.JoinPolicy),
            contribute = Wire(found.Contribute),
            deleteLocked = found.DeleteLocked,
            memberList = Wire(found.MemberList),
            membersMayLeave = found.MembersMayLeave,

            // ADR-204 §5c: whether members of other organisations may be added — the console's switch reads it.
            admitsOtherTenants = await groups.AdmitsOtherTenantsAsync(found.Name, cancellation).ConfigureAwait(false),
            partnersOnly = await groups.AdmitsPartnersOnlyAsync(found.Name, cancellation).ConfigureAwait(false),

            // <b>Whether *this* caller may walk out, worked out here rather than on the
            // screen.</b> The page would otherwise derive it from three fields and get it
            // wrong differently from the server — which is what `mayManage` above exists to
            // prevent, for the same reason.
            mayLeave = found.MembersMayLeave
                && found.Standing is GroupStanding.Member or GroupStanding.Manager,
            mayJoin = MayJoin(current, found),
            createdAt = found.CreatedAt,
            standing = found.Standing.ToString().ToLowerInvariant(),

            members = seesMembers
                ? (await groups.MembersAsync(found.Name, cancellation).ConfigureAwait(false))
                    .Select(m => new
                    {
                        name = m.Name,
                        displayName = m.DisplayName,
                        standing = m.Standing.ToString().ToLowerInvariant(),
                        joined = m.Joined,
                        addedBy = m.AddedBy,
                    })
                : null,

            items = inside
                ? (await groups.ItemsAsync(found.Name, cancellation).ConfigureAwait(false))
                    .Select(i => new
                    {
                        name = i.Name,
                        sharing = i.Sharing,
                        kind = i.Kind,
                        mapId = i.MapId,
                        shared = i.Shared,
                        sharedBy = i.SharedBy,

                        // What a picture of it is drawn from — a service holds no geometry, so the
                        // cover is a layer. Reported here so the Content tab does not have to join
                        // two listings in the browser to show a thumbnail.
                        cover = i.CoverLayer is null
                            ? null
                            : new
                            {
                                layer = i.CoverLayer,
                                index = i.CoverIndex,
                                url = $"/rest/services/{i.Name}/FeatureServer/{i.CoverIndex}",
                            },
                    })
                : null,

            // <b>Said rather than implied by an absence.</b> A reader outside the group needs to know
            // that the lists are withheld and not empty, and so does a script.
            inside,
        }).ExecuteAsync(context).ConfigureAwait(false);
    }

    /// <summary>Members who could be added to this group.</summary>
    /// <remarks>
    /// <b>Guarded by managing the group rather than by a privilege over members.</b> The membership
    /// axis is the authority here (ADR-036 §3): somebody who neither owns nor manages the group has
    /// no business enumerating who could join it, and somebody who does needs exactly this.
    /// </remarks>
    private static async Task ListGroupCandidatesAsync(
        HttpContext context,
        string name,
        IGroupDirectory groups,
        Npgsql.NpgsqlDataSource root,
        CancellationToken cancellation)
    {
        RequestPrincipal current = context.Features.Get<RequestPrincipal>()!;

        if (current.Principal.IsAnonymous)
        {
            await Refuse(context, 401, "Sign in.").ConfigureAwait(false);
            return;
        }

        bool all = current.Authorization.Allows(Privilege.AdminManageAllContent);

        GroupSummary? found = (await groups
                .ListAsync(current.Principal.Id, all, cancellation).ConfigureAwait(false))
            .FirstOrDefault(g => string.Equals(g.Name, name, StringComparison.OrdinalIgnoreCase));

        // 404 rather than 403, for the reason DescribeGroupAsync gives.
        if (found is null)
        {
            await Refuse(context, 404, $"No group '{name}'.").ConfigureAwait(false);
            return;
        }

        if (!all && found.Standing is not (GroupStanding.Owner or GroupStanding.Manager))
        {
            await RefuseGroupChangeAsync(context, name, GroupChange.NotYours, null)
                .ConfigureAwait(false);
            return;
        }

        // ADR-219 §5.2: a group that admits other organisations also lists the members of partners who let this
        // organisation find them, named with their organisation.
        IReadOnlyList<string> partners = Graticula.Platform.Tenancy.TenantScope.MultiTenant
            && context.Features.Get<TenantFeature>() is { } here
            && await groups.AdmitsOtherTenantsAsync(found.Name, cancellation).ConfigureAwait(false)
                ? await PartnershipEndpoints.PartnerCandidatesAsync(root, here.Tenant.Id, found.Name, cancellation).ConfigureAwait(false)
                : [];

        await Results.Json(new
        {
            group = found.Name,
            candidates = (await groups.CandidatesAsync(found.Name, cancellation)
                .ConfigureAwait(false)).Concat(partners),
            note = partners.Count == 0
                ? "Enabled members who are not in this group yet."
                : "Enabled members who are not in this group yet, and the members of partner organizations that let this "
                    + "one find them, named organization\\name.",
        }).ExecuteAsync(context).ConfigureAwait(false);
    }

    /// <summary>Creates a group.</summary>
    private static async Task CreateGroupAsync(
        HttpContext context,
        NewGroupRequest request,
        IGroupDirectory groups,
        IAuditLog audit,
        CancellationToken cancellation)
    {
        ArgumentNullException.ThrowIfNull(request);

        // The act is shared with the portal's createGroup (ADR-256), so the privilege, the store and the audit are one.
        (GroupAct act, Guid id) = await CreateGroupActAsync(
            context, groups, audit, request.Name, request.Title, request.Description, request.ItemUpdate, "admin", cancellation)
            .ConfigureAwait(false);

        if (!act.Done)
        {
            await RefuseAsync(context, act).ConfigureAwait(false);
            return;
        }

        TryReadItemUpdate(request.ItemUpdate, out GroupItemUpdate itemUpdate, out _);

        await Results.Json(new
        {
            id,
            name = request.Name!.Trim(),
            itemUpdate = Wire(itemUpdate),
            note = "You own it and manage it. Nothing is shared with it yet, and a service reaches "
                + "its members only once its own sharing scope is 'group'.",
        }, statusCode: StatusCodes.Status201Created).ExecuteAsync(context).ConfigureAwait(false);
    }

    /// <summary>Removes a group.</summary>
    private static async Task DeleteGroupAsync(
        HttpContext context,
        string name,
        IGroupDirectory groups,
        IAuditLog audit,
        CancellationToken cancellation)
    {
        GroupAct act = await DeleteGroupActAsync(context, groups, audit, name, "admin", cancellation).ConfigureAwait(false);

        if (!act.Done)
        {
            await RefuseAsync(context, act).ConfigureAwait(false);
            return;
        }

        await Results.Json(new
        {
            name,
            removed = true,
            note = "The services that were shared with it still exist and are read under their own "
                + "sharing scope. Deleting a group never unpublishes anybody's data.",
        }).ExecuteAsync(context).ConfigureAwait(false);
    }

    /// <summary>Changes a group's editable policies.</summary>
    /// <remarks>
    /// <b>Guarded by managing the group, not by a privilege.</b> ADR-036 §3's second axis: these are
    /// settings on one object, and the person who owns or manages it is the one who decides. An
    /// administrator passes through, as everywhere else, because a group whose owner has left still
    /// has to be administrable.
    /// </remarks>
    private static async Task SetGroupSettingsAsync(
        HttpContext context,
        string name,
        GroupSettingsRequest request,
        IGroupDirectory groups,
        IAuditLog audit,
        CancellationToken cancellation)
    {
        ArgumentNullException.ThrowIfNull(request);

        GroupAct act = await SetGroupSettingsActAsync(context, groups, audit, name, request, "admin", cancellation)
            .ConfigureAwait(false);

        if (!act.Done)
        {
            await RefuseAsync(context, act).ConfigureAwait(false);
            return;
        }

        // Read again for the answer; the act has already refused anything these could not read.
        TryReadVisibility(request.Visibility, out GroupVisibility visibility, out _);
        TryReadJoinPolicy(request.JoinPolicy, out GroupJoinPolicy join, out _);
        TryReadContribute(request.Contribute, out GroupContribute contribute, out _);

        await Results.Json(new
        {
            group = name,
            visibility = Wire(visibility),
            joinPolicy = Wire(join),
            contribute = Wire(contribute),
            deleteLocked = request.DeleteLocked,
            // <b>The note said 'it can now be found by anybody' while nothing read the column.</b>
            // `public` is refused above, so the only widening this can report is `organization`, and
            // it is now a claim the listing actually keeps: the disjunct is in the `where`, and the
            // reader who arrives through it is `Outside` and gets no member or item list.
            note = visibility == GroupVisibility.Members
                ? "Only its members can find it. What is shared with it was already readable by them "
                  + "and by nobody else, and that has not changed."
                : visibility == GroupVisibility.Public
                ? "Anybody can now find it, signed in or not. A signed-out reader sees only what is shared "
                  + "with the public; the member list is withheld from everybody outside it."
                : "Any signed-in member can now find it. What is shared with it is still readable "
                  + "only by its members — being able to see that a group exists is not being able "
                  + "to read what is in it, and the member and item lists are withheld from anybody "
                  + "outside it.",
        }).ExecuteAsync(context).ConfigureAwait(false);
    }

    /// <summary>
    /// Whether this caller may add themselves to this group — ADR-256 §5.7, so Studio's <i>Join group</i> is drawn exactly
    /// where <see cref="IGroupDirectory.JoinAsync"/> would succeed rather than worked out on the screen from three fields.
    /// </summary>
    /// <remarks>
    /// <b>The store's own rule, read from the row it already returned:</b> outside the group, the policy is <c>self</c>,
    /// the group is findable (organisation or public), and the caller is at home — a member of another organisation who
    /// reached this host is admitted only by a manager (ADR-204), and <c>JoinAsync</c> refuses them. The store stays the
    /// authority; this decides only whether a button is drawn.
    /// </remarks>
    private static bool MayJoin(RequestPrincipal current, GroupSummary group) =>
        !current.Principal.IsAnonymous
        && current.HomeOrganisation is null
        && group.Standing == GroupStanding.Outside
        && group.JoinPolicy == GroupJoinPolicy.Self
        && group.Visibility is GroupVisibility.Organization or GroupVisibility.Public;

    private static string Wire(GroupVisibility visibility) => visibility switch
    {
        GroupVisibility.Organization => "organization",
        GroupVisibility.Public => "public",
        _ => "members",
    };

    private static string Wire(GroupJoinPolicy policy) => policy switch
    {
        GroupJoinPolicy.Request => "request",
        GroupJoinPolicy.Self => "self",
        _ => "invitation",
    };

    private static string Wire(GroupContribute contribute) =>
        contribute == GroupContribute.Members ? "members" : "managers";

    private static bool TryReadVisibility(
        string? said, out GroupVisibility visibility, out string? error)
    {
        visibility = GroupVisibility.Members;
        error = null;

        switch (said?.Trim())
        {
            case null or "" or "members": return true;
            case "organization": visibility = GroupVisibility.Organization; return true;

            // Gone from 2026-08-25 (Q-119) and back on 2026-10-18 by owner decision (ADR-199): the portal's group search
            // now answers a signed-out caller, so there is a place for it to happen.
            case "public": visibility = GroupVisibility.Public; return true;

            default:
                error = $"'{said}' is not a group visibility. Use 'members' (the default), 'organization' or "
                    + "'public'. It says who may find the group, not who may read what is shared with it.";
                return false;
        }
    }

    private static bool TryReadJoinPolicy(
        string? said, out GroupJoinPolicy policy, out string? error)
    {
        policy = GroupJoinPolicy.Invitation;
        error = null;

        switch (said?.Trim())
        {
            case null or "" or "invitation": return true;
            case "self": policy = GroupJoinPolicy.Self; return true;

            // Accepted here and refused by the store, which is where the reason lives.
            case "request": policy = GroupJoinPolicy.Request; return true;

            default:
                error = $"'{said}' is not a join policy. Use 'invitation' (the default) or 'self'.";
                return false;
        }
    }

    private static bool TryReadContribute(
        string? said, out GroupContribute contribute, out string? error)
    {
        contribute = GroupContribute.Managers;
        error = null;

        switch (said?.Trim())
        {
            case null or "" or "managers": return true;
            case "members": contribute = GroupContribute.Members; return true;

            default:
                error = $"'{said}' is not a contributor policy. Use 'managers' (the default) or "
                    + "'members'. It says who may share a service with the group; what a share lets "
                    + "them do with it afterwards is the group's item-update capability, which was "
                    + "fixed when the group was created.";
                return false;
        }
    }

    private static bool TryReadMemberList(
        string? said, out GroupMemberList list, out string? error)
    {
        list = GroupMemberList.Members;
        error = null;

        switch (said?.Trim())
        {
            case null or "" or "members": return true;
            case "managers": list = GroupMemberList.Managers; return true;

            default:
                error = $"'{said}' is not a member-list setting. Use 'members' (the default) or "
                    + "'managers'. It says who may see who is in the group; neither value reaches "
                    + "outside it, so this can only narrow what the group's visibility allows.";
                return false;
        }
    }

    /// <summary>A member leaves a group of their own accord.</summary>
    /// <remarks>
    /// <para>
    /// <b>Owner decision 2026-08-25, and it had to be built for the setting beside it to mean
    /// anything.</b> The owner asked for ArcGIS's *administrative group* — one whose members
    /// cannot leave — and there was no way to leave a group at all: removal was an owner's, a
    /// manager's or an administrator's act. A flag forbidding something nobody could do would
    /// have been the same defect the shared-update capability had for as long as it existed.
    /// </para>
    /// <para>
    /// <b>No privilege is asked for, deliberately.</b> This is the caller's own membership.
    /// Requiring <c>groups:manageMembers</c> would mean a member could be put into a group and
    /// then need an administrator to get out of it, which is not a security property — it is a
    /// support ticket.
    /// </para>
    /// </remarks>
    private static async Task LeaveGroupAsync(
        HttpContext context,
        string name,
        IGroupDirectory groups,
        IAuditLog audit,
        CancellationToken cancellation)
    {
        GroupAct act = await LeaveGroupActAsync(context, groups, audit, name, "admin", cancellation).ConfigureAwait(false);

        if (!act.Done)
        {
            await RefuseAsync(context, act).ConfigureAwait(false);
            return;
        }

        await Results.Json(new
        {
            group = name,
            left = true,
            note = "You are no longer a member. What was shared with this group is no "
                 + "longer readable through it.",
        }).ExecuteAsync(context).ConfigureAwait(false);
    }

    /// <summary>The caller joins a group that lets people add themselves — ADR-256.</summary>
    private static async Task JoinGroupAsync(
        HttpContext context,
        string name,
        IGroupDirectory groups,
        IAuditLog audit,
        CancellationToken cancellation)
    {
        GroupAct act = await JoinGroupActAsync(context, groups, audit, name, "admin", cancellation).ConfigureAwait(false);

        if (!act.Done)
        {
            await RefuseAsync(context, act).ConfigureAwait(false);
            return;
        }

        await Results.Json(new
        {
            group = name,
            joined = true,
            note = "You are a member. What is shared with this group is readable through it.",
        }).ExecuteAsync(context).ConfigureAwait(false);
    }

    /// <summary>Adds a member, or makes one a manager.</summary>
    private static async Task SetGroupMemberAsync(
        HttpContext context,
        string name,
        string member,
        GroupMemberRequest request,
        IGroupDirectory groups,
        IAuditLog audit,
        CancellationToken cancellation)
    {
        ArgumentNullException.ThrowIfNull(request);

        GroupAct act = await SetGroupMemberActAsync(context, groups, audit, name, member, request.Manager, "admin", cancellation)
            .ConfigureAwait(false);

        if (!act.Done)
        {
            await RefuseAsync(context, act).ConfigureAwait(false);
            return;
        }

        await Results.Json(new
        {
            group = name,
            member,
            manager = request.Manager,
        }).ExecuteAsync(context).ConfigureAwait(false);
    }

    /// <summary>Removes a member.</summary>
    private static async Task RemoveGroupMemberAsync(
        HttpContext context,
        string name,
        string member,
        IGroupDirectory groups,
        IAuditLog audit,
        CancellationToken cancellation)
    {
        GroupAct act = await RemoveGroupMemberActAsync(context, groups, audit, name, member, "admin", cancellation)
            .ConfigureAwait(false);

        if (!act.Done)
        {
            await RefuseAsync(context, act).ConfigureAwait(false);
            return;
        }

        await Results.Json(new { group = name, member, removed = true })
            .ExecuteAsync(context).ConfigureAwait(false);
    }

    /// <summary>Shares a service with a group.</summary>
    private static Task ShareWithGroupAsync(
        HttpContext context,
        string name,
        string service,
        string? folder,
        IGroupDirectory groups,
        IAuditLog audit,
        CancellationToken cancellation) =>
        ShareAsync(context, name, service, folder, groups, audit, true, cancellation);

    /// <summary>Stops sharing a service with a group.</summary>
    private static Task UnshareFromGroupAsync(
        HttpContext context,
        string name,
        string service,
        string? folder,
        IGroupDirectory groups,
        IAuditLog audit,
        CancellationToken cancellation) =>
        ShareAsync(context, name, service, folder, groups, audit, false, cancellation);

    private static async Task ShareAsync(
        HttpContext context,
        string name,
        string service,
        string? folder,
        IGroupDirectory groups,
        IAuditLog audit,
        bool wanted,
        CancellationToken cancellation)
    {
        if (!await Authorize.RequireAsync(context, Privilege.GroupsShareTo).ConfigureAwait(false))
        {
            return;
        }

        RequestPrincipal current = context.Features.Get<RequestPrincipal>()!;

        GroupChange outcome = await groups.ShareAsync(
            current.Principal.Id,
            current.Authorization.Allows(Privilege.AdminManageAllContent),
            name,
            service,
            string.IsNullOrWhiteSpace(folder) ? null : folder.Trim(),
            wanted,
            cancellation).ConfigureAwait(false);

        if (outcome != GroupChange.Done)
        {
            await RefuseGroupChangeAsync(context, name, outcome, service).ConfigureAwait(false);
            return;
        }

        await AuditAsync(
            context, audit, wanted ? "group.share" : "group.unshare", name,
            Detail(new { service, folder }),
            succeeded: true, cancellation).ConfigureAwait(false);

        await Results.Json(new
        {
            group = name,
            service,
            folder,
            shared = wanted,

            // <b>Said every time, because it is the step people miss.</b> Sharing into a group and
            // setting the service's scope to `group` are two acts; either alone is a state that
            // reads as done and is not.
            // <b>And said without a route in it.</b> This reaches an operator as a toast; an HTTP
            // method and a path template there is the server explaining its own API to somebody who
            // pressed a button. A design review read it cold and flagged exactly that.
            note = wanted
                ? "Its own sharing scope must be 'group' as well before the group's members can read "
                  + "it — that is set on the service, not here."
                : "Its scope is unchanged. If no group is left, a 'group'-scoped service is readable "
                  + "by its owner and administrators only.",
        }).ExecuteAsync(context).ConfigureAwait(false);
    }

    /// <summary>Shares a web map with a group — ADR-079 condition 4.</summary>
    private static Task ShareMapWithGroupAsync(
        HttpContext context, string name, string id, IGroupDirectory groups, IAuditLog audit, CancellationToken cancellation) =>
        ShareMapAsync(context, name, id, groups, audit, true, cancellation);

    /// <summary>Stops sharing a web map with a group.</summary>
    private static Task UnshareMapFromGroupAsync(
        HttpContext context, string name, string id, IGroupDirectory groups, IAuditLog audit, CancellationToken cancellation) =>
        ShareMapAsync(context, name, id, groups, audit, false, cancellation);

    private static async Task ShareMapAsync(
        HttpContext context, string name, string id, IGroupDirectory groups, IAuditLog audit, bool wanted,
        CancellationToken cancellation)
    {
        if (!await Authorize.RequireAsync(context, Privilege.GroupsShareTo).ConfigureAwait(false))
        {
            return;
        }

        RequestPrincipal current = context.Features.Get<RequestPrincipal>()!;

        GroupChange outcome = await groups.ShareMapAsync(
            current.Principal.Id, current.Authorization.Allows(Privilege.AdminManageAllContent), name, id, wanted, cancellation)
            .ConfigureAwait(false);

        if (outcome != GroupChange.Done)
        {
            await RefuseGroupChangeAsync(context, name, outcome, "the map").ConfigureAwait(false);
            return;
        }

        await AuditAsync(context, audit, wanted ? "group.share.map" : "group.unshare.map", name, Detail(new { map = id }),
            succeeded: true, cancellation).ConfigureAwait(false);

        await Results.Json(new
        {
            group = name,
            map = id,
            shared = wanted,
            note = wanted
                ? "The map's own sharing must be 'group' as well before the group's members can open it."
                : "Its sharing is unchanged. If no group is left, a 'group'-shared map opens for its owner and administrators only.",
        }).ExecuteAsync(context).ConfigureAwait(false);
    }

    /// <summary>One refusal per outcome.</summary>
    private static Task RefuseGroupChangeAsync(
        HttpContext context, string name, GroupChange outcome, string? target)
    {
        (int status, string message) = GroupChangeRefusal(name, outcome, target);

        return Refuse(context, status, message);
    }

    /// <summary>One refusal per outcome, as a status and a sentence — Studio's and, since ADR-256, the portal's.</summary>
    internal static (int Status, string Message) GroupChangeRefusal(
        string name, GroupChange outcome, string? target) => outcome switch
    {
        GroupChange.Absent => (404, $"No group '{name}'."),

        GroupChange.Exists => (409,
            $"A group called '{name}' already exists. Names are compared without regard to case."),

        GroupChange.NotYours => (403,
            $"You neither own nor manage '{name}'. The privilege to manage a group's members is not "
            + "the privilege to manage every group's members (ADR-036 §3) — ask its owner to make "
            + "you a manager."),

        GroupChange.OwnerOnly => (403,
            $"Only the owner of '{name}' may do that. A manager may add members and share items; "
            + "deleting and transferring stay with the owner, which is the difference between "
            + "delegating work and delegating control."),

        GroupChange.ItemNotYours => (403,
            $"'{target}' is not yours, so it was not shared into '{name}'. A service goes into a group "
            + "because its owner or an administrator put it there — running the group is not owning "
            + "what is in it (ADR-075)."),
        GroupChange.NoSuchTarget => (404,
            $"'{target}' is not something this server has, or is disabled."),

        GroupChange.Locked => (409,
            $"'{name}' is locked against deletion. Turn that off on its Settings tab first — the lock "
            + "exists because a confirmation is dismissed by habit, and it binds an administrator too: "
            + "a protection the most privileged caller passes through is a protection against typing "
            + "rather than against deleting."),

        // <b>Two settings share this outcome and the message says which.</b> A refusal naming the
        // wrong one of them is worse than a generic refusal: it sends the operator to change a control
        // that was not the problem.
        GroupChange.NotBuilt => (400, target == "public"
            ? "'public' is a group visibility this server stores and does not honour yet. It would "
              + "mean 'discoverable by anybody, including an anonymous caller', and there is nowhere "
              + "for that to happen: the group listing requires a signed-in caller, so 'public' and "
              + "'organization' would be enforced identically while the setting claimed otherwise. "
              + "Accepting it would report a discovery this server does not perform (D-67, Q-119). "
              + "Use 'members' or 'organization' — 'organization' already makes the group findable by "
              + "every signed-in member without letting any of them read what is in it."
            : $"'{target}' is a join policy this server stores and does not honour yet. Joining by "
              + "request needs a queue of pending requests — a table, a screen, and a decision about "
              + "who reviews them — and none of that is built. Accepting the setting anyway would make "
              + "it a policy reported and unenforced, which this project has already had to correct "
              + "once (D-67). Use 'invitation' or 'self'."),

        GroupChange.Immutable => (409,
            $"What '{name}' confers on its items was fixed when it was created and cannot be "
            + "changed. Widening it would make every item already shared with the group editable by "
            + "every member, retroactively (ADR-036 §4c). Make a new group and move the shares."),

        GroupChange.InvitationOnly => (403,
            $"'{name}' takes members by invitation only. Ask its owner or a manager to add you."),

        _ => (500, "Unhandled group outcome."),
    };

    private static string Wire(GroupMemberList list) =>
        list == GroupMemberList.Managers ? "managers" : "members";

    private static string Wire(GroupItemUpdate update) => update switch
    {
        GroupItemUpdate.OwnItems => "ownItems",
        GroupItemUpdate.AllItems => "allItems",
        _ => "none",
    };

    private static bool TryReadItemUpdate(
        string? said, out GroupItemUpdate update, out string? error)
    {
        update = GroupItemUpdate.None;
        error = null;

        switch (said?.Trim())
        {
            case null or "" or "none": return true;
            case "ownItems": update = GroupItemUpdate.OwnItems; return true;
            case "allItems": update = GroupItemUpdate.AllItems; return true;

            default:
                error = $"'{said}' is not a group item-update capability. Use 'none' (the default), "
                    + "'ownItems' or 'allItems'. It is fixed at creation and cannot be changed "
                    + "afterwards, so it is worth getting right now (ADR-036 §4c).";
                return false;
        }
    }

    /// <summary>
    /// Health, and it must answer when the platform store does not.
    /// </summary>
    /// <remarks>
    /// ADR-017 §6, and ADR-019 §4 made it the test of whether the seam between
    /// the catalogue and the runtime is real. <b>A 500 from the admin API during
    /// an outage is the worst possible response</b>, because it removes the only
    /// tool the administrator has left.
    /// </remarks>
    /// <summary>
    /// Issues a token in the shape the ArcGIS Server administrative API uses.
    /// </summary>
    /// <remarks>
    /// <para>
    /// <b>The same store and the same scope as the other two token doors.</b> One place checks a
    /// password and one session store holds the result, and nothing is elevated by asking at this
    /// path rather than at <c>/rest/generateToken</c>. <b>The token is scoped to the ArcGIS surfaces
    /// since 2026-09-15</b> — ADR-015 §4, owner decision on Q-154 — so despite the path it does not
    /// open the native administration API under <c>/admin</c>; that token comes from
    /// <c>/rest/auth/login</c>.
    /// </para>
    /// <para>
    /// <b>The error shape is the admin API's, which is not the REST one.</b>
    /// <c>{"status":"error","messages":[...],"code":N}</c> rather than
    /// <c>{"error":{...}}</c>. Answering the REST shape here would be a document
    /// the client cannot read, which is the same failure as answering nothing.
    /// </para>
    /// <para>
    /// <b>A credential-less probe is answered rather than refused blankly.</b> Pro
    /// asks with no username at all, to find out whether this endpoint exists. It
    /// gets a 401 with a message saying what is missing — which is true, is
    /// readable, and is not a 404.
    /// </para>
    /// </remarks>
    /// <summary>The token a request carries, in its query or its Authorization or X-Esri-Authorization header.</summary>
    private static string PresentedToken(HttpContext context)
    {
        string query = context.Request.Query["token"].ToString().Trim();
        if (query.Length > 0) return query;
        string header = context.Request.Headers["X-Esri-Authorization"].ToString();
        if (header.Length == 0) header = context.Request.Headers.Authorization.ToString();
        return header.StartsWith("Bearer ", StringComparison.OrdinalIgnoreCase) ? header[7..].Trim() : string.Empty;
    }

    private static async Task AdminTokenAsync(
        HttpContext context,
        LoginService login,
        CancellationToken cancellation)
    {
        // <b>The hosting server's exchange, while Pro's publishing calls are recorded</b> (dev, PortalEndpoints.ProCapture).
        // Pro, signed in to the portal, asks this admin URL for a server token with the portal's token and no
        // username; refusing it — "'username' and 'password' are required" — is what stopped Share As Web Layer
        // reading the server's folders and cache directory (traced 2026-10-17). The answer is the same token, as at
        // /rest/generateToken (AuthEndpoints.TryExchangeAsync).
        bool capturing = PortalEndpoints.PublishingFromPro(context.RequestServices.GetRequiredService<IConfiguration>());

        // <b>Already signed in by the token it carries</b>: Pro sends the portal token in a header and no Referer, and
        // the request pipeline has admitted it as the caller; the exchange's own binding check, which reads a Referer,
        // refused the same token (traced 2026-10-17). The admitted token is the answer.
        if (capturing
            && context.Features.Get<RequestPrincipal>() is { } signedIn && signedIn.Principal != Principal.Anonymous
            && string.IsNullOrWhiteSpace(context.Request.Query["username"].ToString())
            && PresentedToken(context) is { Length: > 0 } admitted)
        {
            // <b>Not a token: what the server's transport is — measured 2026-11-10 (ADR-299).</b> A federated ArcGIS
            // Server 12.0 (an organization's QA Enterprise, the owner's test Enterprise) answers this exact request — the portal
            // token in X-Esri-Authorization, no username, GET — with <c>{"ssl":{"supportsSSL":true,"sslPort":443}}</c>
            // and nothing else; the request is Pro's server connection asking how to reach the admin API, not asking
            // for a token. Answered with a token until then, Share As Web Layer's hosted path went on regardless and
            // its map image path stopped at analyzer 00290 with no further request on the wire.
            _ = admitted;
            bool https = string.Equals(context.Request.Scheme, "https", StringComparison.OrdinalIgnoreCase);
            await Results.Json(new
            {
                ssl = new
                {
                    supportsSSL = https,
                    sslPort = context.Request.Host.Port ?? (https ? 443 : 80),
                },
            }).ExecuteAsync(context).ConfigureAwait(false);
            return;
        }

        if (capturing
            && await AuthEndpoints.TryExchangeAsync(context, cancellation, thisServerWhenUnnamed: true).ConfigureAwait(false)
                is { Asked: true } exchanged)
        {
            if (exchanged.Error is { } refusal)
            {
                await AdminTokenError(context, StatusCodes.Status200OK, exchanged.Status, refusal).ConfigureAwait(false);
                return;
            }

            await Results.Json(new
            {
                token = exchanged.Token,
                expires = exchanged.Expires.ToUnixTimeMilliseconds(),
            }).ExecuteAsync(context).ConfigureAwait(false);
            return;
        }

        string? name = null;
        string? password = null;

        if (context.Request.HasFormContentType)
        {
            IFormCollection form = await context.Request.ReadFormAsync(cancellation)
                .ConfigureAwait(false);

            name = form["username"].ToString();
            password = form["password"].ToString();
        }

        if (string.IsNullOrWhiteSpace(name))
        {
            name = context.Request.Query["username"].ToString();
        }

        if (string.IsNullOrEmpty(password))
        {
            password = context.Request.Query["password"].ToString();
        }

        if (string.IsNullOrWhiteSpace(name) || string.IsNullOrEmpty(password))
        {
            // <b>200, and this is the one place this server answers a failure with
            // a success code.</b> A request carrying no credentials at all is not a
            // rejected sign-in; it is ArcGIS Pro asking whether this endpoint
            // exists, which is the first thing it does when adding a server. Esri's
            // own administrative API answers that question with 200 and an error
            // object, and a client that reads 401 as *no such server* stops there —
            // which it did, measured, with the 401 this used to send.
            //
            // <b>The distinction it rests on is real rather than convenient:</b> a
            // probe with no username is a different event from a wrong password,
            // and the wrong password still gets 401 below. The status code stays
            // truthful about authentication and stops being wrong about existence.
            await AdminTokenError(
                    context,
                    StatusCodes.Status200OK,
                    StatusCodes.Status400BadRequest,
                    "Token not generated. 'username' and 'password' are required.")
                .ConfigureAwait(false);

            return;
        }

        (bool bindable, string? bound, string? unbindable) =
            await AuthEndpoints.RequestedBindingAsync(context, cancellation).ConfigureAwait(false);

        if (!bindable)
        {
            await Results.Json(new { error = new { code = 400, message = unbindable, details = Array.Empty<string>() } }, statusCode: StatusCodes.Status400BadRequest)
                .ExecuteAsync(context).ConfigureAwait(false);
            return;
        }

        LoginResult result = await login
            .AuthenticateAsync(
                name, password, CallerAddress.Of(context), cancellation,
                await AuthEndpoints.RequestedLifetimeAsync(context, cancellation).ConfigureAwait(false),
                bound, SessionScopes.ArcGis)
            .ConfigureAwait(false);

        if (!result.Succeeded)
        {
            // One message for wrong-name, wrong-password and disabled, for the
            // reason the other doors give: distinguishing them is an account
            // enumeration oracle. A throttle is still told apart, because a
            // locked-out administrator cannot learn that any other way.
            (int status, string message) = result.Failure switch
            {
                LoginFailure.AddressThrottled or LoginFailure.AccountThrottled => (
                    StatusCodes.Status429TooManyRequests,
                    "Token not generated. Too many failed sign-in attempts. Wait and try again."),
                // ADR-201: the password was right and the account asks for a second step, which a token request
                // cannot carry. Said only after the password is proven.
                LoginFailure.SecondFactorRequired or LoginFailure.SecondFactorInvalid or LoginFailure.SecondFactorSetupRequired => (
                    StatusCodes.Status401Unauthorized,
                    "Token not generated. This account signs in with a second step, which a token request cannot carry. Sign in "
                    + "through the portal's sign-in page (OAuth), as ArcGIS Pro and the ArcGIS API for Python do; a "
                    + "script uses an API key (ADR-200)."),
                _ => (
                    StatusCodes.Status401Unauthorized,
                    "Token not generated. The name or password is incorrect."),
            };

            await AdminTokenError(context, status, status, message).ConfigureAwait(false);
            return;
        }

        AuthenticatedSession session = result.Session!.Value;

        await Results.Json(new
        {
            token = result.Token!,
            expires = session.ExpiresAt.ToUnixTimeMilliseconds(),
        }).ExecuteAsync(context).ConfigureAwait(false);
    }

    /// <summary>An administrative-API error, whose two codes are not the same thing.</summary>
    /// <remarks>
    /// <b>The transport says whether the endpoint answered; the body says what went
    /// wrong.</b> They agree everywhere except the credential-less probe, where the
    /// endpoint exists and answers — 200 — about a request that was incomplete —
    /// 400. Collapsing them would mean either telling a prober there is no server
    /// here, or telling a monitor that a failure was a success.
    /// </remarks>
    private static Task AdminTokenError(
        HttpContext context, int status, int code, string message) =>
        Results.Json(
            new
            {
                status = "error",
                messages = new[] { message },
                code,
            },
            statusCode: status).ExecuteAsync(context);

    private static async Task HealthAsync(
        HttpContext context,
        IAdminCatalog catalog,

        // <b>The layer catalogue as well, for D-154's one field.</b> `/admin/health` is an
        // administrative route, so it takes the raw catalogue for the reason every
        // administrative route does: an operator asking what is wrong must be told what is
        // actually there rather than what was remembered.
        PostgresLayerCatalog layerCatalog,
        ServiceContexts contexts,
        ITileCache tiles,
        TileSingleFlight flight,
        ConnectionBudget budget,
        DatumShiftNotices datumShifts,
        UnindexedLayerNotices unindexed,
        DatastoreUsageHold datastoreUsage,
        NpgsqlDataSource root,
        CancellationToken cancellation)
    {
        string? storeError = null;
        int layers = 0;
        (long Services, long Organizations)? server = null;

        try
        {
            layers = (await catalog.ListLayersAsync(cancellation).ConfigureAwait(false)).Count;

            // <b>The whole server's, where it holds several organisations — ADR-221.</b> This route is the system
            // administrator's then, and its page (System › Status) is about the machine; the catalogue above is the
            // host's organisation's, so it counted the default organisation's layers and called them the server's.
            if (Graticula.Platform.Tenancy.TenantScope.MultiTenant)
            {
                await using NpgsqlCommand count = root.CreateCommand(
                    "select (select count(*) from layer), (select count(*) from service), (select count(*) from tenant)");
                await using NpgsqlDataReader read = await count.ExecuteReaderAsync(cancellation).ConfigureAwait(false);

                if (await read.ReadAsync(cancellation).ConfigureAwait(false))
                {
                    layers = (int)read.GetInt64(0);
                    server = (read.GetInt64(1), read.GetInt64(2));
                }
            }
        }
        catch (NpgsqlException e)
        {
            storeError = e.Message;
        }

        // <b>Reachable without authentication, and therefore redacted.</b> It
        // has to be anonymous: sessions live in the platform store, so during
        // the outage this endpoint exists for, nobody can authenticate. That
        // makes the raw error a disclosure to anyone who can reach the port —
        // it named the store's host and port until this was noticed — so the
        // detail is shown only to a caller who has proved they operate the
        // server, and during an outage that is nobody. D-03's rule. <b>The break-glass
        // path that would have answered it is not being built</b> — owner decision
        // 2026-09-11, D-18 — because the operator reads the same detail in the server's
        // own log, where `SourceBreaker` writes it once per outage.
        //
        // <b>The redaction covered the error and nothing else, until the §66
        // security gate on 2026-08-15.</b> An anonymous caller was told there
        // are 26 layers while the catalogue showed them 2 services — so this
        // endpoint published the existence of private content, on a server that
        // answers 404 for a private layer precisely so that nobody can learn it
        // is there. Every other surface refuses to confirm; this one counted.
        //
        // So an anonymous caller now gets what the endpoint is for and nothing
        // else: is it alive, and is the store reachable. Inventory, cache state
        // and our own version are operational detail, and operational detail is
        // for operators.
        RequestPrincipal current = context.Features.Get<RequestPrincipal>()!;
        bool maySeeDetail = current.Authorization.Allows(Privilege.AdminManageServer);

        Dictionary<string, object?> health = new()
        {
            ["status"] = storeError is null ? "ok" : "degraded",

            ["platformStore"] = new
            {
                reachable = storeError is null,
                error = maySeeDetail ? storeError : storeError is null ? null : "redacted",
            },
        };

        if (!maySeeDetail)
        {
            health["note"] =
                "Liveness only. Counts, cache state and the server version are shown to a caller "
                + "holding admin:manageServer, because an inventory is a disclosure about content "
                + "this server otherwise refuses to confirm exists.";

            await Results.Json(health).ExecuteAsync(context).ConfigureAwait(false);
            return;
        }

        health["version"] =
            typeof(AdminEndpoints).Assembly.GetName().Version?.ToString() ?? "unknown";

        /*
          <b>Which console this server is serving, so a reader can tell what they are running —
          owner, 2026-09-06:</b> *"şuraya bir versiyon numarası yazalım, neyle karşı karşıya
          olduğumuza bakayım."* ~~The assembly version is `1.0.0.0` and has been all year; it
          answers *which product*, never *which build*.~~ **Corrected 2026-09-10: it answers
          which build now.** The owner made every commit a release, so `deploy/server.Dockerfile`
          passes the release's number into `dotnet publish` and the assembly carries it. A
          locally built image still says `dev`, which is true of a locally built image.

          <b>The console stamp below is not made redundant by that</b>, and this is the part
          worth keeping straight: the version says which *server* is running, and the stamp says
          which *console* the browser is holding. They disagree exactly when the browser has
          cached a stale page, which is the case it was added for.

          <b>The console's own file, because that is the thing that goes stale.</b> These pages
          are build-free static files with no cache-busting name: a browser holding yesterday's
          `console.js` runs yesterday's console against today's server, and every symptom of that
          looks like a bug in the server. The page compares this against the bytes it actually
          loaded — which it can read from its own resource timing — so the mismatch is visible
          rather than deduced.
        */
        try
        {
            // <b>Beside the assembly, which is where the content files are copied.</b> Asking
            // the hosting environment for its web root would be more correct in general and is
            // one more service on a handler that takes seven; the file sits next to the binary
            // in every layout this server ships.
            System.IO.FileInfo console = new(System.IO.Path.Combine(
                AppContext.BaseDirectory, "wwwroot", "console.js"));

            health["console"] = console.Exists
                ? new { bytes = console.Length, at = console.LastWriteTimeUtc }
                : null;
        }
        catch (Exception reading)
            when (reading is System.IO.IOException or UnauthorizedAccessException)
        {
            // <b>Not knowing which console is served is not a degraded server.</b> This is a
            // convenience for a reader; a health endpoint that failed over it would be reporting
            // the wrong thing entirely.
            health["console"] = null;
        }

        // <b>The counters a load run needs to tell an allocation ceiling from a
        // connection-pool limit.</b> Four benchmark rounds concluded that this
        // system's cost is memory traffic and that it is invisible at
        // concurrency 1; the §66 performance gate then failed on F1 because the
        // feature path had never been measured, and a black-box probe could say
        // only that throughput plateaued. Throughput alone cannot distinguish a
        // server that is out of memory bandwidth from one that is out of
        // connections from one sharing a host with something else. Allocation
        // rate, GC pause share and CPU can.
        //
        // <b>Here rather than at /metrics, and that is the decision.</b> The
        // experiment harness had a public /metrics; this route already exists,
        // already resolves a principal, and already redacts everything below
        // this line from a caller without admin:manageServer. Adding a second
        // surface would mean a second authorization story for the same
        // disclosure — and D-03 records over-disclosure to unauthenticated
        // callers as open debt, so a new anonymous endpoint reporting heap size
        // and uptime is the wrong direction.
        //
        // <b>Sampled either side of a run and subtracted</b>, which is why they
        // are cumulative totals rather than rates. A rate computed here would be
        // a rate over the server's whole life, which is not a measurement of
        // anything a caller is doing.
        Process self = Process.GetCurrentProcess();

        health["runtime"] = new
        {
            allocatedBytes = GC.GetTotalAllocatedBytes(precise: false),
            heapBytes = GC.GetTotalMemory(forceFullCollection: false),

            // Not a GC "count" per se: these are cumulative collection counts by
            // generation, so a difference over a run is how many happened during
            // it.
            gen0 = GC.CollectionCount(0),
            gen1 = GC.CollectionCount(1),
            gen2 = GC.CollectionCount(2),

            // <b>The number four rounds kept coming back to.</b> One measured
            // 80.9% of wall time in GC pause at 18% CPU: a server doing almost
            // nothing and stopped most of the time.
            gcPauseMilliseconds = GC.GetTotalPauseDuration().TotalMilliseconds,

            cpuMilliseconds = self.TotalProcessorTime.TotalMilliseconds,
            uptimeMilliseconds = (DateTimeOffset.UtcNow - self.StartTime.ToUniversalTime())
                .TotalMilliseconds,
            cores = Environment.ProcessorCount,
            serverGc = System.Runtime.GCSettings.IsServerGC,
        };

        health["platformStore"] = new
        {
            reachable = storeError is null,
            layers,
            error = storeError,
        };

        if (server is { } whole)
        {
            health["server"] = new
            {
                services = whole.Services,
                organizations = whole.Organizations,
                note = "Counted across every organization on this server.",
            };
        }

        // <b>The one outage with a date known in advance — ADR-017 §3.4 step 1.</b> Walked
        // 2026-08-27: this route answered and carried no certificate, while the process had
        // held one since startup. An expiry an operator has to infer from a client's
        // handshake error is an expiry this server watched arrive and did not mention. Null
        // on a plain-HTTP deployment, which is not a failure and is why the key is only
        // added when there is something to say.
        if (ServingCertificate.Describe(DateTimeOffset.UtcNow) is { } certificate)
        {
            health["servingCertificate"] = certificate;
        }

        // Not a vanity statistic. This is the one piece of state the request
        // path carries between requests, and a cache nobody can see is a
        // cache nobody suspects when the answers go stale. The lifetime is
        // reported alongside the count so an operator reading a wrong field
        // list knows exactly how long to wait, or that /refresh exists.
        // ADR-010 §6b: cache state must be readable. An operator asking
        // "is this seeded" or "why is the disk full" has no other way to
        // find out, and a cache nobody can see is one nobody suspects when
        // the datastore starts working harder than it should.
        /*
          <b>What admission control is actually doing, which was unobservable.</b>
          [ADR-046](../../docs/adr/ADR-046-admission-control-bounds-the-queue-not-the-wait.md):
          the budget refuses when too many callers are already waiting, and until this was
          reported there was no way to tell a server that is shedding load from one that is
          quietly queueing. `SemaphoreSlim` exposes free permits and not waiters, so the count
          is the budget's own.

          <b>Operational detail, so it is behind the privilege like everything else here.</b>
          How close a deployment is to its bound is a capacity fact about the server, which is
          exactly the class of thing the §66 security gate took out of the anonymous answer.
        */
        // <b>Which registrations this process cannot open — D-154.</b> A source sealed with a
        // key this process does not hold used to make `/rest/services` answer 503 for
        // everybody; the listing omits those layers now and names the source here, which is
        // where operational detail belongs. **Not on the directory itself**: that document is
        // Esri's shape and a member of ours on it is the compatibility question
        // [Q-141](../../docs/open-questions.md) asks about a datum caution, with the same
        // answer. Empty is the ordinary case and is not a failure.
        health["unopenableSources"] = layerCatalog.UnopenableSources;

        // <b>Which layers this server has served across a datum — Q-141.</b> The
        // caution is here and in the log rather than on the response, because the
        // person who can install PROJ's shift grids is the one reading this page and
        // not the client that asked. Empty is the ordinary case. `truncated` says the
        // ceiling was reached, because a list that silently stops is worse than a
        // short one that says so.
        health["datumShifts"] = new
        {
            layers = datumShifts.Report(),
            truncated = datumShifts.Truncated,
            note = "Serving a layer in a reference on another datum is a transform "
                 + "PROJ performs without failing, and if the shift grids for the "
                 + "accurate path are missing it falls back to a ballpark one — the "
                 + "result can be metres out with no error and no visual signature. "
                 + "Said once per layer and target reference. See "
                 + "docs/geometry-crs-policy.md §3.",
        };

        // <b>Which layers are tiled from a table with no spatial index — ADR-095 §5.2.</b> Served, and
        // slowly: every cold tile reads the whole table. Mostly a registered table, which is somebody
        // else's to index. Said once per layer in the log as well.
        health["unindexedLayers"] = new
        {
            layers = unindexed.Report(),
            truncated = unindexed.Truncated,
            note = "Each of these was tiled from a table with no spatial index on its geometry "
                 + "column, so a cold tile reads the whole table. The tiles are correct. A GiST "
                 + "index is the fix and belongs to whoever owns the table.",
        };

        health["admissionControl"] = new
        {
            perSource = budget.PerSource,
            worker = budget.Worker,
            queueDepth = budget.QueueDepth,
            waitSeconds = budget.Wait.TotalSeconds,
            waitingForWorker = budget.WaitingForWorker,
            waitingForSource = budget.WaitingForSource,

            // ADR-046 at the platform store (2026-11-01): requests reading it before a data source, and their queue.
            store = context.RequestServices.GetService<StoreGate>() is { } gate
                ? new { permits = gate.Permits, inside = gate.Inside, waiting = gate.Waiting, queueDepth = gate.QueueDepth,
                        queueCeiling = gate.QueueCeiling, standing = gate.Standing, refused = gate.Refused }
                : null,
        };

        health["tileCache"] = new
        {
            entries = tiles.Report(null).Entries,
            megabytes = Math.Round(tiles.Report(null).Bytes / 1048576.0, 1),

            // Builds in flight. A number that stays high is a datastore that
            // cannot keep up with cold tiles, which looks like a slow server and
            // is actually a slow query.
            building = flight.InFlight,
            note = "Tiles held on disk. A miss is datastore load (ADR-021), so this is the "
                 + "number that says how much of the tile traffic the datastore is actually "
                 + "seeing. X-Tile-Cache on a tile response says HIT or MISS.",
        };

        /*
          <b>How large the datastore is, and whose layers fill it — D-237.</b> Q-61 asked for
          per-user quotas and got a *no*; the accounting stayed owed although the enforcement did
          not, because without it a publisher uploading through the night is found by PostgreSQL
          rather than by anybody reading this page. Held for a minute, since Operations samples
          every five seconds and the statement grows with the number of hosted tables. Skipped
          while the store is unreachable: it would only wait for the same failure again.
        */
        if (storeError is null)
        {
            try
            {
                DatastoreUsageHold.Reading? reading = await datastoreUsage
                    .ReadAsync(catalog.DatastoreUsageAsync, cancellation)
                    .ConfigureAwait(false);

                const int Listed = 20;

                health["datastore"] = reading is null ? new { measuring = true } : new
                {
                    databaseBytes = reading.Usage.DatabaseBytes,
                    hostedBytes = reading.Usage.HostedBytes,
                    owners = reading.Usage.Owners.Take(Listed).Select(o => new
                    {
                        owner = o.OwnerName,
                        tables = o.Tables,
                        featureBytes = o.FeatureBytes,
                        attachmentBytes = o.AttachmentBytes,
                    }),
                    ownersNotListed = Math.Max(0, reading.Usage.Owners.Count - Listed),
                    measuredAt = reading.At,
                    holdSeconds = (int)DatastoreUsageHold.Hold.TotalSeconds,
                    note = "Hosted layers and their attachments as PostgreSQL sizes them, by the "
                         + "owner of the service that serves them. databaseBytes is the whole "
                         + "database the datastore lives in, which also holds the platform store. "
                         + "No quota is enforced on either.",
                };
            }
            catch (NpgsqlException measuring)
            {
                health["datastore"] = new { error = measuring.Message };
            }
        }

        health["describedShapes"] = new
        {
            count = contexts.Count,
            lifetimeSeconds = (int)ServiceContexts.Lifetime.TotalSeconds,

            // <b>D-160, and it is here so that [Q-64](../../docs/open-questions.md) has
            // something to subtract.</b> Each layer's measured time extent used to live
            // in the WMS face as a static dictionary nothing ever removed from, so it
            // grew with every publication a deployment had ever made. It is cleared with
            // the shapes now, and counted here for the same reason they are: a cache
            // nobody can see is a cache nobody suspects, and growth with no corresponding
            // load is the only signal that separates a leak from a warm cache.
            timeExtents = contexts.TimeCount,

            // <b>Two numbers, because they answer different questions during an
            // outage.</b> D-127: `count` is how much is fresh and `servableWhileBlind` is
            // how much can still be answered from memory. The gap between them used to be
            // the whole of ADR-026's fifteen minutes turning into thirty seconds, and an
            // administrator reading this during an outage is the person who needs to know
            // which number they are looking at.
            servableWhileBlind = contexts.KnownCount,
            note = "Table shapes remembered from the data source (D-17). `count` expires "
                 + "after lifetimeSeconds so an ALTER TABLE is noticed; "
                 + "`servableWhileBlind` does not expire and is used only when the source "
                 + "cannot be reached at all, so a document that needs a field list still "
                 + "has one for as long as the catalogue memory lasts (ADR-026). Sharing "
                 + "and started/stopped are deliberately NOT cached and are read per "
                 + "request. POST /admin/layers/{name}/refresh forgets both immediately.",
        };

        // Said explicitly in the degraded case, because an administrator
        // reading this during an outage should not have to infer which half
        // of the answer they are allowed to trust.
        health["note"] = storeError is null
            ? "The platform store is reachable, so everything below is current."
            : "The platform store is unreachable. Serving continues for public layers already "
              + "seen (ADR-026), but the catalogue, identity and audit are unavailable, so most "
              + "of this API will refuse. This is the failure ADR-019 accepted when it fused the "
              + "catalogue and the runtime into one deployable.";

        await Results.Json(health).ExecuteAsync(context).ConfigureAwait(false);
    }

    /// <summary>
    /// ADR-017 §3.3's dry run: connect, check rights, list what is publishable,
    /// and create nothing.
    /// </summary>
    private static async Task TestDataSourceAsync(
        HttpContext context,
        DataSourceRequest request,
        IDataSourceProbe probe,
        GeoParquetSources geoParquet,
        CancellationToken cancellation)
    {
        if (!await Authorize.RequireAsync(context, Privilege.ContentRegisterDataStore)
            .ConfigureAwait(false))
        {
            return;
        }

        if (Assemble(request, out string? unusable, geoParquet: geoParquet) is not { } connection)
        {
            await Refuse(context, 400, unusable!).ConfigureAwait(false);
            return;
        }

        ProbeResult result =
            await probe.ProbeAsync(connection, cancellation).ConfigureAwait(false);

        // 200 even when the source is unusable. The request succeeded — the
        // answer is "no", and it is the answer that was asked for. A 4xx here
        // would make a working diagnostic look like a broken call.
        await Results.Json(Describe(result)).ExecuteAsync(context).ConfigureAwait(false);
    }

    /// <summary>
    /// The databases a server offers the credential that was typed.
    /// </summary>
    /// <remarks>
    /// <para>
    /// <b>The one field on a registration form this server can fill in itself.</b> Everything
    /// else — the host, the port, the account, the password — is knowledge the operator brought
    /// with them. The database is knowledge the server they just named already has, and asking
    /// them to type it is how a form catches a spelling mistake three steps after it was made.
    /// Owner, 2026-09-05, asking for the dialog ArcGIS Pro opens.
    /// </para>
    /// <para>
    /// <b>It is also the test, which is why it is worth more than a list.</b> Nothing comes back
    /// unless the host resolved, the port answered, TLS agreed and the credential was accepted —
    /// so a filled combo says all four in one gesture, and an empty one says which of them
    /// failed in the probe's own words.
    /// </para>
    /// <para>
    /// <b>No new reach, and that is checked rather than asserted.</b> `POST /admin/datasources/test`
    /// has taken an arbitrary host and credential from this same privilege since ADR-017, opened
    /// a connection to it and reported what happened. This asks the same holder for the same
    /// thing and reads strictly less of what it finds. What it must not become is a door that a
    /// weaker privilege can open, so it is guarded by `ContentRegisterDataStore` like its
    /// neighbours and audited like nothing, because it writes nothing.
    /// </para>
    /// <para>
    /// <b>200 with an outcome, never 4xx, for the same reason `test` does it.</b> *Your password
    /// is wrong* is the answer to the question, not a failure to answer it, and a 401 here would
    /// be indistinguishable in a browser from the console's own session having expired.
    /// </para>
    /// </remarks>
    /// <param name="context">The request.</param>
    /// <param name="request">Where and as whom to connect.</param>
    /// <param name="probe">The port that does the connecting.</param>
    /// <param name="geoParquet">The folder register, which refuses a folder with a sentence.</param>
    /// <param name="cancellation">The caller's.</param>
    /// <returns>The task.</returns>
    private static async Task ListDatabasesAsync(
        HttpContext context,
        DataSourceRequest request,
        IDataSourceProbe probe,
        GeoParquetSources geoParquet,
        CancellationToken cancellation)
    {
        if (!await Authorize.RequireAsync(context, Privilege.ContentRegisterDataStore)
            .ConfigureAwait(false))
        {
            return;
        }

        // <b>The database is optional here and required everywhere else.</b> This is the call
        // that answers *which databases are there*, so a caller that already had to know one
        // would have no reason to make it.
        if (Assemble(request, out string? unusable, databaseOptional: true, geoParquet: geoParquet) is not { } connection)
        {
            await Refuse(context, 400, unusable!).ConfigureAwait(false);
            return;
        }

        DatabaseListing listing =
            await probe.ListDatabasesAsync(connection, cancellation).ConfigureAwait(false);

        await Results.Json(new
        {
            outcome = listing.Outcome.ToString(),
            message = listing.Message,
            databases = listing.Databases,
        }).ExecuteAsync(context).ConfigureAwait(false);
    }

    /// <summary>
    /// Publishes a whole service: its layers, its groups and its reference, in one act.
    /// </summary>
    /// <remarks>
    /// <para>
    /// <b>[ADR-057](../../docs/adr/ADR-057-composing-and-publishing-a-service.md) §5a, §5h.</b>
    /// The composition is the service. Until this existed the only way to build one was three
    /// separate calls in the order the API wanted — create an empty container, add groups,
    /// publish layers naming a group by a numeric index nobody could find — which is the shape
    /// a design review called *the API rendered as a form*.
    /// </para>
    /// <para>
    /// <b>Refused whole rather than half-written.</b> Each layer is validated before anything is
    /// inserted, and the message names <i>which</i> entry was wrong: a composition that failed
    /// on its fourth layer having written three is the residue §5h refuses to create on purpose
    /// and must not create by accident.
    /// </para>
    /// <para>
    /// <b>Uniqueness is the database's, not this method's.</b> A name already taken in that
    /// folder violates `service_name_in_folder`, and catching the violation is how the answer
    /// stays true under two operators pressing Publish at once — a check-then-insert would be
    /// right up to the moment it mattered. §5e's *only its owner may replace it* is a rule about
    /// replacing, and replacing is not built yet: for now a taken name is refused whoever owns
    /// it, which is stated rather than implied.
    /// </para>
    /// </remarks>
    /// <param name="context">The request.</param>
    /// <param name="request">The composition.</param>
    /// <param name="catalog">The catalogue.</param>
    /// <param name="layers">The layers, so each one published can be measured for its visible range (ADR-070).</param>
    /// <param name="systemServices">The addresses a published service may not take.</param>
    /// <param name="projector">What is asked whether it can serve in the reference chosen.</param>
    /// <param name="contexts">The remembered shapes, so a replaced layer's are dropped.</param>
    /// <param name="tiles">The tile cache, so a replaced layer's pictures are dropped.</param>
    /// <param name="audit">The log.</param>
    /// <param name="geoParquet">The folders, against whose files a GeoParquet layer is checked.</param>
    /// <param name="warmer">Draws each published layer's thumbnail ahead of its first viewer (ADR-071).</param>
    /// <param name="cancellation">The caller's.</param>
    /// <returns>The task.</returns>
    private static async Task PublishCompositionAsync(
        HttpContext context,
        CompositionRequest? request,
        IAdminCatalog catalog,
        PostgresLayerCatalog layers,
        PostgresSystemServices systemServices,
        IProjector projector,
        ServiceContexts contexts,
        ITileCache tiles,
        IAuditLog audit,
        GeoParquetSources geoParquet,
        ThumbnailWarmer warmer,
        CancellationToken cancellation)
    {
        ArgumentNullException.ThrowIfNull(catalog);

        if (!await Authorize.RequireAsync(context, Privilege.ContentPublishFeatures)
            .ConfigureAwait(false))
        {
            return;
        }

        if (request is null || string.IsNullOrWhiteSpace(request.Name))
        {
            await Refuse(context, 400, "`name` is required: it is what the service is called.")
                .ConfigureAwait(false);

            return;
        }

        if (request.Nodes is not { Count: > 0 } nodes)
        {
            await Refuse(
                context, 400,
                "A service is not created without layers. Send the layers it is made of — "
                + "there is no empty service to fill in afterwards.").ConfigureAwait(false);

            return;
        }

        if (!TryReadScope(request.Sharing ?? "private", out SharingScope scope, out string? why))
        {
            await Refuse(context, 400, why!).ConfigureAwait(false);
            return;
        }

        // <b>A code or a definition, never both — owner decision 2026-09-06.</b>
        // `ServedReference` is where that rule lives, so the endpoint asks rather than
        // restating it; migration 41's constraint says the same thing to the database, and two
        // statements of one rule are one statement and a copy that drifts.
        if (!ServedReference.TryRead(
                request.Srid, request.SridWkt, out ServedReference reference, out string? badRef))
        {
            await Refuse(context, 400, badRef!).ConfigureAwait(false);
            return;
        }

        // <b>Asked before anything is written, because the alternative is a published service
        // that answers nothing.</b> A code PROJ does not know, or a definition it will not read,
        // reaches `ST_Transform` on the first query and fails there — after the composition is
        // in the catalogue and the operator has moved on.
        if (reference.Srid is { } wantedCode
            && !await projector.KnowsAsync(wantedCode, cancellation).ConfigureAwait(false))
        {
            await Refuse(
                context, 400,
                $"This server cannot project to EPSG:{wantedCode}. Send a reference it knows, "
                + "the definition written out, or nothing to serve each layer in its own.")
                .ConfigureAwait(false);

            return;
        }

        if (reference.Wkt is { Length: > 0 } wantedText
            && await projector
                .ProjectToDefinitionAsync(
                    [new Point(0, 0)], 4326, wantedText, cancellation)
                .ConfigureAwait(false) is null)
        {
            await Refuse(
                context, 400,
                "This server could not read that reference definition. PROJ takes WKT 1, WKT 2 "
                + "and a PROJ string; whatever was sent is none of them, or names something it "
                + "does not have.").ConfigureAwait(false);

            return;
        }

        /*
          <b>What the service can do, chosen at publish — ADR-057 §5g.</b> Both halves are
          narrowings and neither is a grant: a face that is off means the URL does not answer,
          and the ceiling is intersected with what the caller's privileges carry and what the
          data supports. A composition that says nothing about either publishes what every
          service published before this existed.

          <b>MapServer and the OGC faces are not here, and that is ADR-034 rather than an
          omission.</b> They are derived from the feature face today — there is no column to set
          and no endpoint to set it — so a switch for them would be a control for a capability
          that does not exist. §5g used to say all four are switches; two of them are, and the
          decision has been corrected rather than half-built.
        */
        if (request.Capabilities is { } wanted)
        {
            foreach (string capability in wanted)
            {
                if (!ServiceCapabilityLimits.Known.Contains(capability, StringComparer.Ordinal))
                {
                    await Refuse(
                        context, 400,
                        $"'{capability}' is not a capability this server understands. It knows "
                        + $"{string.Join(", ", ServiceCapabilityLimits.Known)}.")
                        .ConfigureAwait(false);

                    return;
                }
            }

            // <b>`Query` cannot be dropped here, and ADR-031 §2a keeps it droppable
            // elsewhere.</b> A service that answers nothing is a real state and it is reached by
            // *stopping* the service, which says so in the directory. Publishing straight into it
            // would put a service in the catalogue that looks running and refuses everything, and
            // the operator who did it by leaving a box unticked would have no way to tell.
            if (!wanted.Contains("Query", StringComparer.Ordinal))
            {
                await Refuse(
                    context, 400,
                    "A published service answers queries. To publish one that serves nothing, "
                    + "publish it and then stop it — a stopped service says so in the directory, "
                    + "and one that is running and refusing everything does not.")
                    .ConfigureAwait(false);

                return;
            }
        }

        // <b>Both faces off is a service at no address at all.</b> Unset is different: it means
        // *whatever this server serves by default*, which is how every service published before
        // §5g behaves.
        if (request.ServesFeatures == false && request.ServesTiles == false)
        {
            await Refuse(
                context, 400,
                "A service with neither the feature face nor the tile face answers at no address. "
                + "Leave one of them on, or stop the service after publishing it.")
                .ConfigureAwait(false);

            return;
        }

        /*
          <b>The three guards this endpoint was written without, added 2026-09-06.</b> Every one
          of them is on `POST /admin/layers`, twenty lines apart, and this route reached the
          catalogue past all three — which is [D-46](../../docs/architecture-debt.md) exactly: a
          second way in that does not carry what the first way carries. Found while moving the
          conformance suite off the empty-service endpoint for ADR-057 condition 4, by reading
          what that endpoint checked that this one does not.

          They run before the tree is read, so a composition that is refused for its address is
          refused for its address rather than for the first layer that happens to be malformed.
        */
        string? folder = string.IsNullOrWhiteSpace(request.Folder) ? null : request.Folder.Trim();

        if (folder is { Length: > 0 } inFolder
            && !inFolder.Equals(
                FeatureServerMetadataWriter.HostedFolder, StringComparison.OrdinalIgnoreCase)
            && !TryReadFolderName(inFolder, out string? folderError))
        {
            await Refuse(context, 400, folderError!).ConfigureAwait(false);
            return;
        }

        // Opening a service to the public is the same act whether it is done at creation or
        // afterwards, so it takes the same privilege — `CreateServiceAsync`'s rule, and it
        // covers the organization scope as well, which the layer route does not.
        if (scope != SharingScope.Private)
        {
            Privilege needed = SharingPrivileges.ToShareAt(scope) is { } named && scope != SharingScope.Group
                ? named
                : Privilege.SharingShareToOrganization;

            if (!await Authorize.RequireAsync(context, needed).ConfigureAwait(false))
            {
                return;
            }
        }

        // ADR-028 condition 5: a published service may not take a system service's address.
        // D-187 is what happens when it can — the administrative routes address two different
        // things by one name and the system lookup wins.
        if (await RefusedBySystemServiceAsync(
                context, systemServices, request.Name.Trim(), folder, cancellation)
            .ConfigureAwait(false))
        {
            return;
        }

        RequestPrincipal current = context.Features.Get<RequestPrincipal>()!;

        /*
          <b>§5e, at the end of the address checks and before anything is read out of the tree.</b>
          The constraint below is still the authority — two people pressing Publish in the same
          second is a race no pre-check can win, which is why the 23505 handler stays. What this
          adds is the *decision*: whether an occupied address is a refusal or a replacement, and
          who is allowed to make it.

          <b>Not yours is refused whatever the request says.</b> Replacing somebody else's service
          is deleting it, and this endpoint's privilege is `content:publishFeatures` — the one
          that says a person may publish, not that they may destroy what other people published.
          An administrator who genuinely means to take the address has a route already: delete it
          and publish, which is two deliberate acts and is audited as two.
        */
        Guid? replacing = null;

        if (await catalog.FindServiceAtAsync(folder, request.Name.Trim(), cancellation)
            .ConfigureAwait(false) is { } standing)
        {
            bool mine = standing.Owner is { } owner && owner == current.Principal.Id;
            string where = folder is { Length: > 0 } ? $"folder '{folder}'" : "the root";

            if (!mine)
            {
                await Refuse(
                    context, 409,
                    $"'{standing.Name}' is already published in {where} by somebody else. Names "
                    + "are unique inside a folder; another folder may hold the same one.")
                    .ConfigureAwait(false);

                return;
            }

            if (request.Replace != true)
            {
                await Refuse(
                    context, 409,
                    $"'{standing.Name}' is already published in {where}, by you: "
                    + $"{Count(standing.Layers, "layer")} and {Count(standing.Groups, "group layer")}, "
                    + $"published {standing.Published:yyyy-MM-dd}. Send `replace: true` to publish "
                    + "over it, or choose another name.")
                    .ConfigureAwait(false);

                return;
            }

            replacing = standing.Id;
        }

        if (!TryComposition(request, out List<CompositionNode>? composed, out string? unreadable))
        {
            await Refuse(context, 400, unreadable!).ConfigureAwait(false);
            return;
        }

        // <b>Every GeoParquet layer checked against its file — ADR-066 — on this route as on
        // `POST /admin/layers`.</b> D-46 is why it is said twice: a second way in that does not
        // carry what the first way carries is the defect that route's own guards were added for.
        for (int at = 0; at < composed!.Count; at++)
        {
            List<LayerPublication> read = [];

            foreach (LayerPublication layer in composed[at].Children ?? (composed[at].Layer is { } one ? [one] : []))
            {
                if (await TableSourceRefusalAsync(catalog, layer, cancellation).ConfigureAwait(false) is { } notHere)
                {
                    await Refuse(context, 422, notHere).ConfigureAwait(false);
                    return;
                }

                (LayerPublication asRead, string? versioned) =
                    await GeodatabaseSources.ForPublishAsync(catalog, layer, cancellation).ConfigureAwait(false);

                if (versioned is not null)
                {
                    await Refuse(context, 422, versioned).ConfigureAwait(false);
                    return;
                }

                read.Add(asRead);

                if (await NoPostgisRefusalAsync(catalog, layer, cancellation).ConfigureAwait(false) is { } noPostgis)
                {
                    await Refuse(context, 422, noPostgis).ConfigureAwait(false);
                    return;
                }

                if (await GeoParquetRefusalAsync(catalog, geoParquet, projector, layer, cancellation)
                        .ConfigureAwait(false) is { } refusal)
                {
                    await Refuse(context, 422, refusal).ConfigureAwait(false);
                    return;
                }
            }

            // ADR-389: each layer goes on as its table is read, which for a geodatabase's class is not as it is stored.
            composed[at] = composed[at].Children is not null
                ? composed[at] with { Children = read }
                : composed[at].Layer is not null ? composed[at] with { Layer = read[0] } : composed[at];
        }

        if (catalog is not PostgresAdminCatalog postgres)
        {
            await Refuse(context, 501, "This catalogue cannot publish a composition.")
                .ConfigureAwait(false);

            return;
        }

        try
        {
            PublishedComposition made = await postgres
                .PublishCompositionAsync(
                    new ServiceComposition(
                        request.Name.Trim(),

                        // Trimmed and nulled above, so a folder of one space is the root and not
                        // a folder whose name is a space.
                        folder,
                        string.IsNullOrWhiteSpace(request.Description)
                            ? null
                            : request.Description.Trim(),
                        PostgresSharing(scope),
                        request.Srid,
                        composed!,
                        request.SridWkt,
                        request.ServesFeatures,
                        request.ServesTiles,
                        request.Capabilities,
                        replacing),
                    current.Principal.Id,
                    cancellation)
                .ConfigureAwait(false);

            /*
              <b>The replaced layers' tiles go, and the ids are the transaction's rather than the
              check's.</b> `FindServiceAtAsync` ran before the transaction and a layer could have
              been published into that service in between; the delete inside the transaction is
              what actually happened, so it is what says which pictures are now unreachable.

              <b>Unreachable is not the same as gone.</b> A new layer gets a new id, so nothing
              serves the old tiles — they would simply occupy the cache for the life of the
              deployment. This is the same pair of calls the unpublish and delete paths make, for
              the same reason ADR-010 §5.1 gives about republishing over a different table.
            */
            foreach (Guid gone in made.ReplacedLayers ?? [])
            {
                contexts.Forget(gone);
                tiles.Purge(gone);
            }

            await AuditAsync(
                context, audit, "service.publish", made.Name,
                Detail(new
                {
                    id = made.ServiceId,
                    folder = made.Folder,
                    layers = made.Layers.Count,
                    groups = made.Groups.Count,
                    srid = request.Srid,
                    features = request.ServesFeatures,
                    tiles = request.ServesTiles,
                    capabilities = request.Capabilities,

                    // <b>Audited as its own fact, because it is a different act.</b> A
                    // replacement destroys a composition somebody could still be using, and a
                    // log that recorded it as a publish would leave nothing to read afterwards
                    // about where the previous one went.
                    replaced = replacing is not null,
                    replacedLayers = made.ReplacedLayers?.Count ?? 0,
                }),
                succeeded: true, cancellation).ConfigureAwait(false);

            // <b>ADR-070: each layer measured and given the range its data suggests</b>, as ArcGIS
            // Online does for a layer published from a file. After the audit, because the service
            // exists whatever this finds.
            List<object> visibleRanges = [];

            // ADR-389 §5.5: what each layer's geodatabase says of its fields, and what of that could not be carried.
            List<object> geodatabase = [];

            foreach ((string layerName, _) in made.Layers)
            {
                await WarmThumbnailAsync(layerName, made.Name, layers, warmer, cancellation).ConfigureAwait(false);

                if (await CarryGeodatabaseAsync(context, layerName, made.Name, layers, contexts, catalog, cancellation)
                        .ConfigureAwait(false) is { } carried)
                {
                    geodatabase.Add(new { name = layerName, carried });
                }

                visibleRanges.Add(new
                {
                    name = layerName,
                    visibleRange = await SuggestAndStoreAsync(
                        layerName, made.Name, layers, contexts, catalog, projector, cancellation)
                        .ConfigureAwait(false),
                });
            }

            // <b>200 when it replaced, 201 when it created</b> — the codes mean *here is the
            // result* and *a new thing exists at this address*, and a replacement is the first.
            int code = replacing is null
                ? StatusCodes.Status201Created
                : StatusCodes.Status200OK;

            context.Response.StatusCode = code;

            await Results.Json(new
            {
                id = made.ServiceId,
                name = made.Name,
                folder = made.Folder,
                url = made.Folder is { Length: > 0 } inside
                    ? $"/rest/services/{inside}/{made.Name}/FeatureServer"
                    : $"/rest/services/{made.Name}/FeatureServer",
                srid = request.Srid,

                // <b>Echoed, because a ceiling that was silently ignored looks like one that
                // was applied.</b> The screen shows what it asked for either way; the answer is
                // the only thing that can disagree with it.
                servesFeatures = request.ServesFeatures,
                servesTiles = request.ServesTiles,
                capabilities = request.Capabilities,
                layers = made.Layers.Select(l => new { name = l.Name, id = l.Index }),
                groups = made.Groups.Select(g => new { name = g.Name, id = g.Index }),
                visibleRanges,
                geodatabase,

                // <b>Said back, because the caller asked for a replacement and a create looks
                // identical from here.</b> `replace: true` on a free name creates one — the
                // operator's intent is *let this address be this service* either way — and the
                // screen's confirmation should not claim something was overwritten when nothing
                // was there.
                replaced = replacing is not null,
            }, statusCode: code).ExecuteAsync(context)
                .ConfigureAwait(false);
        }
        catch (PostgresException e) when (e.SqlState == "23505")
        {
            // <b>The database's rules, caught rather than pre-checked — and there are four of
            // them, which is what the first version of this got wrong.</b> §5e is about the
            // service name, so that is the message this handler was written with; the first
            // composition to publish one table twice came back saying its *name* was taken,
            // which is a sentence about the wrong object and sends an operator to rename
            // something that is fine. Asking before inserting would be right up to the moment
            // two people press Publish in the same second, so the constraint stays the
            // authority and the translation names which one spoke.
            string where = string.IsNullOrWhiteSpace(request.Folder)
                ? "the root"
                : $"'{request.Folder}'";

            // <b>Matched on the stem, not the whole name.</b> The service index is called
            // `service_name_in_folder_ci` — a later migration made it case-insensitive and
            // renamed it — and an exact match answered the generic sentence instead, which is
            // how this was found. An index can be rebuilt under a new suffix; what it is about
            // does not change.
            bool Named(string stem) =>
                e.ConstraintName is { Length: > 0 } named
                && named.StartsWith(stem, StringComparison.Ordinal);

            string sentence = true switch
            {
                _ when Named("service_name_in_folder") =>
                    $"'{request.Name}' already exists in {where}. Names are unique inside a "
                    + "folder; another folder may hold the same one.",

                // <b>Once per service, and it used to be once per server.</b> The global form
                // was migration 1's and nobody had decided it; the owner did on 2026-09-06 —
                // *a table used in one service does not stop it being used in another* — and
                // migration 40 scoped it. What is left refuses the same table twice inside one
                // composition, which is an accidental double-drag rather than an intention.
                _ when Named("layer_table_unique") =>
                    "This composition holds the same table twice. One table is one layer within "
                    + "a service — other services may serve it too, and this one may not serve "
                    + "it more than once.",

                _ when Named("layer_name_unique_in_service") =>
                    "Two layers in this composition have the same name. A layer's name is how a "
                    + "client asks for it inside a service, so they have to differ.",

                _ when Named("group_layer_index_unique")
                    || Named("layer_index_unique_in_service") =>
                    "Two things in this composition were given the same index, which is this "
                    + "server's fault rather than yours. Please report it with what you were "
                    + "publishing.",

                // <b>The constraint's own name, and it earns its place.</b> The first
                // unmatched one was `service_name_in_folder_ci`, and this sentence is what
                // said so in a single request rather than a debugging session.
                _ => "This composition collides with something already published "
                    + $"({e.ConstraintName}).",
            };

            await AuditAsync(
                context, audit, "service.publish", request.Name,
                Detail(new { folder = request.Folder, constraint = e.ConstraintName }),
                succeeded: false, cancellation).ConfigureAwait(false);

            await Refuse(context, 409, sentence).ConfigureAwait(false);
        }
    }

    /// <summary>What an operator asks for when taking a source out of service.</summary>
    /// <param name="Seconds">
    /// How long, or null for the default. Clamped to <see cref="SourceQuiesce.LongestWindow"/>.
    /// </param>
    /// <param name="Why">
    /// What they are doing, which goes into the sentence every refused caller reads. Optional and
    /// worth filling in: <i>quiesced for a schema change</i> is what stops somebody paging the
    /// on-call engineer about a 503.
    /// </param>
    internal sealed record QuiesceRequest(int? Seconds, string? Why);

    /// <summary>
    /// Takes a data source out of service so its tables can be altered.
    /// </summary>
    /// <remarks>
    /// <para>
    /// <b>[ADR-059](../../docs/adr/ADR-059-quiescing-a-data-source.md).</b> This closes the
    /// worker's pool for that source and refuses every request that would reach it, with a
    /// sentence naming who did it and when it ends. It does not hold requests: a wait whose
    /// length an operator controls is a queue that grows until it collapses, which is what
    /// [ADR-046](../../docs/adr/ADR-046-admission-control-bounds-the-queue-not-the-wait.md)
    /// already decided about waits.
    /// </para>
    /// <para>
    /// <b>It ends by itself, and that is the safety rather than a convenience.</b> Every other
    /// refusal in this server ends on its own — the breaker cools, the queue drains. This is the
    /// only one a person starts, so an operator called away mid-change would otherwise leave a
    /// service down with the server behaving exactly as instructed.
    /// </para>
    /// <para>
    /// <b><c>admin:manageServer</c>, not a content privilege.</b> Nothing about a layer changes;
    /// this makes every service over that source unavailable, which is an operational act on the
    /// process and on somebody's database.
    /// </para>
    /// <para>
    /// <b>Node-local.</b> A second worker holds its own connections and must be quiesced too —
    /// ADR-059 §4 states that as a limit, and the response says so rather than leaving an
    /// operator to find out from a DBA who is still blocked.
    /// </para>
    /// </remarks>
    /// <param name="context">The request.</param>
    /// <param name="id">The data source.</param>
    /// <param name="request">How long, and why.</param>
    /// <param name="catalog">The catalogue, for the source's connection string.</param>
    /// <param name="connections">The pools, which are what actually hold the tables.</param>
    /// <param name="quiesce">The register of sources out of service.</param>
    /// <param name="audit">The log.</param>
    /// <param name="cancellation">The caller's.</param>
    /// <returns>The task.</returns>
    private static async Task QuiesceAsync(
        HttpContext context,
        Guid id,
        QuiesceRequest? request,
        IAdminCatalog catalog,
        LayerConnections connections,
        SourceQuiesce quiesce,
        IAuditLog audit,
        CancellationToken cancellation)
    {
        ArgumentNullException.ThrowIfNull(catalog);
        ArgumentNullException.ThrowIfNull(quiesce);

        if (!await Authorize.RequireAsync(context, Privilege.AdminManageServer)
            .ConfigureAwait(false))
        {
            return;
        }

        if (await catalog.ConnectionStringOfAsync(id, cancellation).ConfigureAwait(false)
            is not { Length: > 0 } connection)
        {
            await Refuse(context, 404, $"There is no data source with id {id}.")
                .ConfigureAwait(false);

            return;
        }

        RequestPrincipal current = context.Features.Get<RequestPrincipal>()!;

        SourceQuiesce.Held held = quiesce.Hold(
            connection,
            current.QualifiedName,
            request?.Seconds is { } seconds ? TimeSpan.FromSeconds(seconds) : null,
            string.IsNullOrWhiteSpace(request?.Why) ? null : request!.Why!.Trim());

        // <b>Marked before the pool is closed, and the order is the whole of §5c.</b> Closing
        // first would leave a window in which a request rebuilds the pool it was about to be
        // refused from — and the rebuilt pool is exactly the connection the DBA is waiting for.
        bool closed = connections.CloseSource(connection);

        /*
          <b>Which other registered sources this takes out with it — found by running it.</b>
          ADR-059 §5d said *per data source*; the register is keyed by connection string, because
          that is what a pool is keyed by (ADR-007 §4.8), and two registered sources may point at
          one database. Quiescing either takes both out, which is correct — the DBA's lock is on
          the database — and a response naming only the one that was asked for is a half-truth an
          operator would find out about from whoever was serving the other.
        */
        List<string> also = [];

        foreach (RegisteredDataSource other in
            await catalog.ListDataSourcesAsync(cancellation).ConfigureAwait(false))
        {
            if (other.Id == id)
            {
                continue;
            }

            // <b>The third place this comparison was written, and the third spelling of it —
            // D-251.</b> The register held by the raw string, the listing compared the raw
            // string, and so did this; all three agreed only when two registrations of one
            // database had been typed identically. `SourceQuiesce.DatabaseKey` is the one
            // answer now, and it is the one the hold is actually kept under.
            if (await catalog.ConnectionStringOfAsync(other.Id, cancellation).ConfigureAwait(false)
                is { Length: > 0 } theirs
                && string.Equals(
                    SourceQuiesce.DatabaseKey(theirs),
                    SourceQuiesce.DatabaseKey(connection),
                    StringComparison.Ordinal))
            {
                also.Add(other.Name);
            }
        }

        await AuditAsync(
            context, audit, "datasource.quiesce", id.ToString(),
            Detail(new
            {
                until = held.Until,
                why = held.Why,
                poolWasOpen = closed,
            }),
            succeeded: true, cancellation).ConfigureAwait(false);

        await Results.Json(new
        {
            source = id,
            quiesced = true,
            by = held.Who,
            since = held.Since,
            until = held.Until,
            why = held.Why,

            // <b>Said, because *nothing was open* and *the connections are gone* look identical
            // from here and mean different things to whoever is about to run the DDL.</b>
            poolWasOpen = closed,

            // <b>And which other sources went out with it.</b> Empty is the ordinary case; a
            // name in here means somebody registered the same database twice and both are now
            // refusing.
            alsoQuiesced = also,
            // <b>And that a restart lifts it — owner decision, 2026-09-09, [Q-65](../../docs/open-questions.md).</b>
            // `SourceQuiesce` is a dictionary in this process, so a restart drops every hold
            // silently and reconnects to the database the DBA is altering — [D-08](../../docs/architecture-debt.md)
            // measured that at a 30.30 s blocked read. Asked whether to persist the hold or
            // to say so, the owner chose the sentence: no column, no migration, and no answer
            // owed to *when does a persisted hold expire*. What it costs is named here rather
            // than discovered, which is the whole of what the decision buys.
            note = "This worker has closed its connections to that database and refuses requests "
                 + "that would reach it until the time above. A request already in flight keeps "
                 + "its connection until it finishes. Another worker holds its own connections "
                 + "and must be quiesced separately. This hold lives in memory: if this server "
                 + "restarts before the time above, it is lifted and the connections come back."
                 + (also.Count > 0
                     ? " This connection is also registered as "
                       + string.Join(", ", also)
                       + ", and those are out of service too: a quiesce is per database, and "
                       + "that is where the DBA's lock is."
                     : string.Empty),
        }).ExecuteAsync(context).ConfigureAwait(false);
    }

    /// <summary>
    /// Puts a data source back in service before its window ends.
    /// </summary>
    /// <param name="context">The request.</param>
    /// <param name="id">The data source.</param>
    /// <param name="catalog">The catalogue.</param>
    /// <param name="quiesce">The register.</param>
    /// <param name="audit">The log.</param>
    /// <param name="cancellation">The caller's.</param>
    /// <returns>The task.</returns>
    /// <remarks>
    /// <b>Nothing is reopened here, and that is deliberate.</b> The pool is keyed by connection
    /// string and rebuilt on the next request, which is the path a cold start takes — so resuming
    /// is only the removal of a refusal. Opening one eagerly would be this server deciding to
    /// connect to a database at a moment nobody asked it to, which is what it spent D-131
    /// learning not to do.
    /// </remarks>
    private static async Task ResumeAsync(
        HttpContext context,
        Guid id,
        IAdminCatalog catalog,
        SourceQuiesce quiesce,
        IAuditLog audit,
        CancellationToken cancellation)
    {
        ArgumentNullException.ThrowIfNull(catalog);
        ArgumentNullException.ThrowIfNull(quiesce);

        if (!await Authorize.RequireAsync(context, Privilege.AdminManageServer)
            .ConfigureAwait(false))
        {
            return;
        }

        if (await catalog.ConnectionStringOfAsync(id, cancellation).ConfigureAwait(false)
            is not { Length: > 0 } connection)
        {
            await Refuse(context, 404, $"There is no data source with id {id}.")
                .ConfigureAwait(false);

            return;
        }

        bool was = quiesce.Resume(connection);

        await AuditAsync(
            context, audit, "datasource.resume", id.ToString(),
            Detail(new { wasQuiesced = was }), succeeded: true, cancellation)
            .ConfigureAwait(false);

        await Results.Json(new
        {
            source = id,
            quiesced = false,

            // <b>*It was not quiesced* is a real answer and not an error.</b> A window that ended
            // by itself leaves nothing to resume, and an operator pressing Resume after lunch has
            // done nothing wrong — answering 404 would tell them the source is missing.
            wasQuiesced = was,
            note = was
                ? "That database answers again. The pool is rebuilt on the next request."
                : "That database was already answering: the window had ended by itself, or "
                + "nobody had quiesced it on this worker.",
        }).ExecuteAsync(context).ConfigureAwait(false);
    }

    /// <summary>
    /// Answers whether a service may be published under a name, while somebody is typing it.
    /// </summary>
    /// <remarks>
    /// <para>
    /// <b>[ADR-057](../../docs/adr/ADR-057-composing-and-publishing-a-service.md) §5e, which was
    /// decided on 2026-09-05 and had no code behind it until 2026-09-08.</b> The screen read the
    /// name only when Publish was pressed, so a collision was found after the composition was
    /// finished — and the sentence that came back was a translated constraint violation, which is
    /// a good refusal in the wrong place. The decision was *checked where it is made*.
    /// </para>
    /// <para>
    /// <b>It answers 200 for every outcome, including the refusals.</b> Nothing here is an error:
    /// the caller asked a question and each answer is a fact about the address. Spending 409 on
    /// *taken* would make the browser's console red on the ordinary path of someone trying names,
    /// and would make the reply indistinguishable from the publish that really is refused.
    /// </para>
    /// <para>
    /// <b>Every refusal the publish can make about an address is made here, in the same order.</b>
    /// A check that knew about existing services and not about reserved folders or system service
    /// addresses would answer *free* about a name `POST /admin/publish` then refuses — which is
    /// worse than not checking, because the operator has been told it was fine.
    /// </para>
    /// <para>
    /// <b>The owner is named only when it is the caller.</b> A service somebody else owns is
    /// reported as taken and nothing else: this endpoint is reachable by anyone who may publish,
    /// and the alternative turns a name box into a way to enumerate who owns what. What is
    /// already disclosed by the publish refusal — that the address is occupied — is disclosed
    /// here and no more.
    /// </para>
    /// </remarks>
    /// <param name="context">The request.</param>
    /// <param name="name">The name being typed.</param>
    /// <param name="folder">The folder chosen, or null for the root.</param>
    /// <param name="catalog">The catalogue.</param>
    /// <param name="systemServices">The addresses a published service may not take.</param>
    /// <param name="cancellation">The caller's.</param>
    /// <returns>The task.</returns>
    private static async Task PublishNameAsync(
        HttpContext context,
        string? name,
        string? folder,
        IAdminCatalog catalog,
        PostgresSystemServices systemServices,
        CancellationToken cancellation)
    {
        ArgumentNullException.ThrowIfNull(catalog);

        // The same privilege the publish takes. Asking whether a name is free is a step in
        // publishing, and a caller who may not publish has no question to ask here.
        if (!await Authorize.RequireAsync(context, Privilege.ContentPublishFeatures)
            .ConfigureAwait(false))
        {
            return;
        }

        if (string.IsNullOrWhiteSpace(name))
        {
            await Refuse(context, 400, "`name` is required: it is what is being checked.")
                .ConfigureAwait(false);

            return;
        }

        string wanted = name.Trim();
        string? at = string.IsNullOrWhiteSpace(folder) ? null : folder.Trim();

        static async Task Say(HttpContext context, object answer) =>
            await Results.Json(answer).ExecuteAsync(context).ConfigureAwait(false);

        if (at is { Length: > 0 } inFolder
            && !inFolder.Equals(
                FeatureServerMetadataWriter.HostedFolder, StringComparison.OrdinalIgnoreCase)
            && !TryReadFolderName(inFolder, out string? folderError))
        {
            await Say(context, new
            {
                name = wanted,
                folder = at,
                available = false,
                replaceable = false,
                reason = "folder",
                refusal = folderError,
            }).ConfigureAwait(false);

            return;
        }

        if (await SystemServiceAsync(systemServices, wanted, at, cancellation)
            .ConfigureAwait(false) is { } system)
        {
            await Say(context, new
            {
                name = wanted,
                folder = at,
                available = false,
                replaceable = false,
                reason = "system",
                refusal = $"This server already serves a {system.Kind} called '{wanted}'"
                    + (at is { Length: > 0 } ? $" in folder '{at}'" : " at the root")
                    + ", so a published service cannot take that address.",
            }).ConfigureAwait(false);

            return;
        }

        if (await catalog.FindServiceAtAsync(at, wanted, cancellation).ConfigureAwait(false)
            is not { } standing)
        {
            await Say(context, new
            {
                name = wanted,
                folder = at,
                available = true,
                replaceable = false,
                reason = "free",
                refusal = (string?)null,
            }).ConfigureAwait(false);

            return;
        }

        RequestPrincipal current = context.Features.Get<RequestPrincipal>()!;
        bool mine = standing.Owner is { } owner && owner == current.Principal.Id;

        string where = at is { Length: > 0 } ? $"folder '{at}'" : "the root";

        if (!mine)
        {
            await Say(context, new
            {
                name = wanted,
                folder = at,
                available = false,
                replaceable = false,
                reason = "taken",
                refusal = $"'{standing.Name}' is already published in {where} by somebody else. "
                    + "Names are unique inside a folder; another folder may hold the same one.",
            }).ConfigureAwait(false);

            return;
        }

        // <b>What is there, so overwriting is a decision made against the thing being
        // overwritten</b> — §5e's own words. A dialog that says only *this exists, replace it?*
        // asks somebody to agree to something they cannot see.
        await Say(context, new
        {
            name = wanted,
            folder = at,
            available = false,
            replaceable = true,
            reason = "yours",
            refusal = (string?)null,
            existing = new
            {
                id = standing.Id,
                name = standing.Name,
                layers = standing.Layers,
                groups = standing.Groups,
                published = standing.Published,
                owner = standing.OwnerName,
            },
        }).ConfigureAwait(false);
    }

    /// <summary>
    /// Sets the reference a service is served in.
    /// </summary>
    /// <remarks>
    /// <para>
    /// <b>ADR-057 §5c.</b> A service composed from tables stored in three different systems
    /// answers in one, and which one is a property of the service rather than of whichever
    /// table a client happened to open. Until migration 39 there was nowhere to say it.
    /// </para>
    /// <para>
    /// <b>Null clears it, and that is a request rather than an omission.</b> Going back to
    /// *each layer's own* is a thing an author can want; an API where null means *leave it*
    /// could not express it, so the body carries the property explicitly and its absence is
    /// read as null.
    /// </para>
    /// <para>
    /// <b>Refused rather than accepted-and-ignored when the reference is not one.</b> The
    /// column's check constraint would refuse a zero anyway; catching it here says which value
    /// was wrong instead of returning a database error, and the message names what a caller
    /// should send.
    /// </para>
    /// <para>
    /// <b>`AdminManageServer`, beside the capability ceiling it sits next to.</b> Which
    /// coordinates a service answers in is a serving decision, not a content one — the same
    /// judgement `/capabilities` and `/limits` are already guarded by.
    /// </para>
    /// </remarks>
    /// <param name="context">The request.</param>
    /// <param name="name">The service.</param>
    /// <param name="folder">Its folder, from <c>?folder=</c>; absent or empty is the root.</param>
    /// <param name="request">The reference, or null.</param>
    /// <param name="catalog">The catalogue.</param>
    /// <param name="audit">The log.</param>
    /// <param name="cancellation">The caller's.</param>
    /// <returns>The task.</returns>
    private static async Task SetServiceSridAsync(
        HttpContext context,
        string name,
        string? folder,
        ServiceSridRequest? request,
        IAdminCatalog catalog,
        IAuditLog audit,
        CancellationToken cancellation)
    {
        ArgumentNullException.ThrowIfNull(catalog);

        if (!await Authorize.RequireAsync(context, Privilege.AdminManageServer)
            .ConfigureAwait(false))
        {
            return;
        }

        int? wanted = request?.Srid;

        if (wanted is { } given && given <= 0)
        {
            await Refuse(
                context, 400,
                $"'{given}' is not a spatial reference. Send an EPSG code — 3857, 4326, 5254 — "
                + "or null to serve each layer in whatever its own table is stored in.")
                .ConfigureAwait(false);

            return;
        }

        if (catalog is not PostgresAdminCatalog postgres)
        {
            await Refuse(context, 501, "This catalogue cannot set a service's reference.")
                .ConfigureAwait(false);

            return;
        }

        // <b>[D-275](../../docs/architecture-debt.md): one service, not every service of the name.</b>
        // The statement matched the name alone, so a reference set on `a/roads` was set on `b/roads`.
        string? at = FolderOf(folder);

        bool found = await postgres
            .SetServiceSridAsync(at, name, wanted, cancellation)
            .ConfigureAwait(false);

        if (!found)
        {
            await Refuse(context, 404, NoService(name, at)).ConfigureAwait(false);
            return;
        }

        await AuditAsync(
            context, audit, "service.srid", name,
            Detail(new { folder = at, srid = wanted }), succeeded: true, cancellation).ConfigureAwait(false);

        await Results.Json(new { name, folder = at, srid = wanted }).ExecuteAsync(context)
            .ConfigureAwait(false);
    }

    /// <summary>
    /// Removes a registered source that nothing is published on.
    /// </summary>
    /// <remarks>
    /// <para>
    /// <b>The other half of being able to correct a mistake.</b> A source could be registered and,
    /// from 2026-08-19, corrected — and still not removed, so a typo in a name or a database that
    /// turned out to be the wrong one stayed in the list for ever. The same afternoon the owner asked
    /// for the update, which is what made the gap visible: they are the same gap.
    /// </para>
    /// <para>
    /// <b>Refused while it holds layers, and the count is in the refusal.</b> Cascading would unpublish
    /// somebody's services as a side effect of tidying a list — the reasoning
    /// <c>DELETE /admin/featureservices</c> already uses for a service that holds layers.
    /// </para>
    /// <para>
    /// <b>And the datastore cannot be removed at all.</b> It is not a registration an operator made;
    /// it is where hosted data lives, created at setup and depended on by every import. Removing its
    /// row would leave the server unable to publish anything hosted, with no way back through the API.
    /// </para>
    /// </remarks>
    private static async Task RemoveDataSourceAsync(
        HttpContext context,
        Guid id,
        IAdminCatalog catalog,
        IAuditLog audit,
        GeoParquetSources geoParquet,
        CancellationToken cancellation)
    {
        if (!await Authorize.RequireAsync(context, Privilege.ContentRegisterDataStore)
            .ConfigureAwait(false))
        {
            return;
        }

        RegisteredDataSource? found = null;

        foreach (RegisteredDataSource one in
                 await catalog.ListDataSourcesAsync(cancellation).ConfigureAwait(false))
        {
            if (one.Id == id)
            {
                found = one;
                break;
            }
        }

        if (found is null)
        {
            await Refuse(context, 404, $"No data source '{id}'.").ConfigureAwait(false);
            return;
        }

        // <b>The datastore is recognised by its name, which is the one place that name is load
        // bearing.</b> `HostedDataEndpoints` finds it the same way; the alternative is a column, and
        // ADR-019 gave the datastore a reserved name precisely so that no schema change is needed to
        // know which source it is.
        if (string.Equals(
                found.Value.Name,
                PostgresAdminCatalog.DatastoreName,
                StringComparison.Ordinal))
        {
            await Refuse(
                context, 409,
                "That is the datastore, and it cannot be removed. It is not a registration somebody "
                + "made — it is where hosted data lives, and without its row this server cannot "
                + "publish or import anything hosted.").ConfigureAwait(false);
            return;
        }

        if (found.Value.LayerCount > 0)
        {
            await Refuse(
                context, 409,
                $"'{found.Value.Name}' still has {Count(found.Value.LayerCount, "layer")} published on "
                + "it. Unpublish them first: removing the source would take their services with it, and "
                + "unpublishing has consequences of its own — it purges tiles and forgets a remembered "
                + "shape — which should not happen as a side effect of tidying a list.")
                .ConfigureAwait(false);
            return;
        }

        string? removedLocator = await LocatorOrNullAsync(catalog, id, cancellation).ConfigureAwait(false);

        if (!await catalog.RemoveDataSourceAsync(id, cancellation).ConfigureAwait(false))
        {
            await Refuse(context, 404, $"No data source '{id}'.").ConfigureAwait(false);
            return;
        }

        // <b>A removed folder's DuckDB is closed</b> — a security review found it open for the life of
        // the process. Nothing is published on the source by now, so nothing is reading with it.
        if (GeoParquetLocator.Is(removedLocator))
        {
            geoParquet.Close(removedLocator!);
        }

        await AuditAsync(
            context, audit, "datasource.remove", found.Value.Name,
            Detail(new { id }), succeeded: true, cancellation).ConfigureAwait(false);

        await Results.Json(new
        {
            id,
            name = found.Value.Name,
            removed = true,
            note = "Nothing was published on it, so nothing moved or stopped serving.",
        }).ExecuteAsync(context).ConfigureAwait(false);
    }

    /// <summary>
    /// Replaces a registered source's connection string, after checking the new one.
    /// </summary>
    /// <remarks>
    /// <para>
    /// <b>Probed before written, like registration — and then checked further, because this is worse
    /// than registration when it is wrong.</b> A bad registration leaves a source nobody has published
    /// on. A bad *update* points every layer already on that source at a database that does not hold
    /// their tables, and the symptom arrives later as 503s on services that were working.
    /// </para>
    /// <para>
    /// <b>So the tables are checked too, and a mismatch is refused rather than warned about.</b>
    /// Every layer on the source names a schema and a table; the new connection is asked whether they
    /// are there. If any are missing the update is refused and they are named — the common case for
    /// this endpoint is *the same database at a new address*, where nothing is missing, so a refusal
    /// here means the operator has pointed it somewhere else. <c>force=true</c> proceeds anyway,
    /// because *somewhere else on purpose* is a real intention: a restored replica, a renamed schema, a
    /// staging copy being promoted.
    /// </para>
    /// <para>
    /// <b>The datastore is not exempt.</b> Moving the hosted datastore is a legitimate operation and
    /// the same check protects it — pointing it at an empty database is exactly the mistake that would
    /// otherwise be discovered one query at a time.
    /// </para>
    /// </remarks>
    private static async Task UpdateDataSourceAsync(
        HttpContext context,
        Guid id,
        DataSourceRequest request,
        bool? force,
        IAdminCatalog catalog,
        IDataSourceProbe probe,
        IAuditLog audit,
        GeoParquetSources geoParquet,
        ITileCache tiles,
        CancellationToken cancellation)
    {
        if (!await Authorize.RequireAsync(context, Privilege.ContentRegisterDataStore)
            .ConfigureAwait(false))
        {
            return;
        }

        if (request is null)
        {
            await Refuse(context, 400, "A connection is required.").ConfigureAwait(false);
            return;
        }

        if (Assemble(request, out string? unusable, geoParquet: geoParquet) is not { } connection)
        {
            await Refuse(
                context, 400,
                unusable
                ?? "A connection is required. Send the whole connection, not the part that changed "
                + "— the stored one is sealed and this server does not read it back to merge into "
                + "it.")
                .ConfigureAwait(false);
            return;
        }

        IReadOnlyList<RegisteredDataSource> sources =
            await catalog.ListDataSourcesAsync(cancellation).ConfigureAwait(false);

        RegisteredDataSource? existing = null;

        foreach (RegisteredDataSource one in sources)
        {
            if (one.Id == id)
            {
                existing = one;
                break;
            }
        }

        if (existing is null)
        {
            await Refuse(context, 404, $"No data source '{id}'.").ConfigureAwait(false);
            return;
        }

        // <b>The datastore's connection is configuration, and this row is a copy of it.</b>
        // `EnsureDatastoreAsync` runs on every start and upserts the row from
        // `Graticula:PlatformStore`, so a change made here works, reports success, and is
        // silently undone by the next restart — which is worse than a refusal in every way a
        // control can be. Removal has refused this since ADR-019 gave the datastore a reserved
        // name; the update path did not, and one rule with two doors and one guard is D-46's
        // subject. Found 2026-09-05 by the owner, who already believed it could not be changed.
        if (string.Equals(
                existing.Value.Name,
                PostgresAdminCatalog.DatastoreName,
                StringComparison.Ordinal))
        {
            await Refuse(
                context, 409,
                "That is the datastore, and its connection is not a registration this server "
                + "keeps — it is read from the 'Graticula:PlatformStore' setting and written "
                + "into this row on every start. Changing it here would hold until the next "
                + "restart and no longer. Change the setting and restart.").ConfigureAwait(false);

            return;
        }

        // <b>A source keeps its kind — ADR-066.</b> Every layer on it was published against a
        // table in a database or a file in a folder, and a correction that turned one into the
        // other would leave every one of them pointing at something of the wrong shape.
        if (!string.Equals(GeoParquetLocator.KindOf(connection), existing.Value.Kind, StringComparison.Ordinal))
        {
            await Refuse(
                context, 409,
                $"'{existing.Value.Name}' is a {existing.Value.Kind} source and the correction describes a "
                + $"{GeoParquetLocator.KindOf(connection)} one. A source cannot change kind; register the "
                + "new one alongside it and publish its layers there.").ConfigureAwait(false);

            return;
        }

        ProbeResult result =
            await probe.ProbeAsync(connection, cancellation).ConfigureAwait(false);

        if (result.Outcome == ProbeOutcome.CannotConnect)
        {
            await AuditAsync(
                context, audit, "datasource.update", existing.Value.Name,
                Detail(new { id, outcome = result.Outcome.ToString(), reason = result.Message }),
                succeeded: false, cancellation).ConfigureAwait(false);

            await Refuse(context, 400, result.Message).ConfigureAwait(false);
            return;
        }

        // <b>What the layers on this source need, against what the new connection offers.</b> The
        // probe already lists the publishable tables there, so this is a set comparison rather than a
        // second round of queries.
        HashSet<string> offered = new(StringComparer.OrdinalIgnoreCase);

        foreach (SourceTable table in result.Tables)
        {
            offered.Add($"{table.SchemaName}.{table.TableName}");
        }

        List<string> missing = [];

        foreach (LayerTable needed in
                 await catalog.TablesOnAsync(id, cancellation).ConfigureAwait(false))
        {
            if (!offered.Contains(needed.Qualified))
            {
                missing.Add($"{needed.Layer} ({needed.Qualified})");
            }
        }

        if (missing.Count > 0 && force != true)
        {
            await AuditAsync(
                context, audit, "datasource.update", existing.Value.Name,
                Detail(new { id, outcome = "tablesMissing", missing = missing.Count }),
                succeeded: false, cancellation).ConfigureAwait(false);

            await Refuse(
                context, 409,
                $"The new connection reaches a database, and {Count(missing.Count, "layer")} on this "
                + "source would stop working there because their tables are not in it: "
                + $"{string.Join(", ", missing.Count > 6 ? [.. missing[..6], "…"] : missing)}. "
                + "The usual reason for this endpoint is the same database at a new address, where "
                + "nothing is missing — so this looks like the wrong database. Send force=true if it "
                + "is deliberate.").ConfigureAwait(false);
            return;
        }

        string? previousLocator = await LocatorOrNullAsync(catalog, id, cancellation).ConfigureAwait(false);

        // Read before the update, which may rename the source the listing names layers by.
        Guid[] layersOnSource =
        [
            .. (await catalog.ListLayersAsync(cancellation).ConfigureAwait(false))
                .Where(layer => string.Equals(layer.DataSourceName, existing.Value.Name, StringComparison.Ordinal))
                .Select(layer => layer.Id),
        ];

        if (!string.Equals(existing.Value.Name, PostgresAdminCatalog.DatastoreName, StringComparison.Ordinal)
            && DatastoreNameRefusal(request.Name) is { } reserved)
        {
            await Refuse(context, 409, reserved).ConfigureAwait(false);
            return;
        }

        if (!await catalog.UpdateDataSourceAsync(
                id, request.Name, connection, cancellation).ConfigureAwait(false))
        {
            await Refuse(context, 404, $"No data source '{id}'.").ConfigureAwait(false);
            return;
        }

        // <b>A source pointed somewhere else throws its layers' tiles away — ADR-095 §5.4.</b> The layer
        // ids survive this update, and a tile's key is the layer id and a fingerprint, so until
        // 2026-09-29 the new database's map was served the old one's tiles for their whole lifetime. A
        // registered PostGIS layer's fingerprint now carries its database, which is what holds on every
        // node; this purge is what frees the disk and makes this node's answer immediate. <b>Only when the
        // place moved</b>: a rotated password or a changed pool setting is the same database, and a seeded
        // pyramid is not thrown away for it. A locator this server cannot read is treated as moved, because
        // keeping tiles it cannot vouch for is the worse error.
        int tilesPurged = 0;

        if (Moved(previousLocator, connection))
        {
            foreach (Guid layer in layersOnSource)
            {
                tilesPurged += tiles.Purge(layer);
            }
        }

        // <b>A folder moved elsewhere closes the DuckDB it was read with.</b> Unlike a database pool,
        // which is left to drain because a query may still be reading from it, a folder's instance is
        // shared by reference with every query holding a connection, so closing it here ends nothing
        // that is running and stops it outliving its registration.
        if (GeoParquetLocator.Is(previousLocator)
            && !string.Equals(previousLocator, connection, StringComparison.Ordinal))
        {
            geoParquet.Close(previousLocator!);
        }

        await AuditAsync(
            context, audit, "datasource.update", request.Name ?? existing.Value.Name,
            Detail(new
            {
                id,
                summary = Summarise(connection),
                outcome = result.Outcome.ToString(),
                publishable = result.Tables.Count,
                missing = missing.Count,
                forced = missing.Count > 0,
                tilesPurged,
            }),
            succeeded: true, cancellation).ConfigureAwait(false);

        await Results.Json(new
        {
            id,
            name = request.Name ?? existing.Value.Name,
            summary = Summarise(connection),
            publishable = result.Tables.Count,
            missing,
            tilesPurged,
            note = "Layers on this source use the new connection from their next query. Pools are "
                + "per data source and cached by connection string, so the old pool is left to drain "
                + "and prune rather than being closed under a query that is still reading.",
        }).ExecuteAsync(context).ConfigureAwait(false);
    }

    private static async Task RegisterDataSourceAsync(
        HttpContext context,
        DataSourceRequest request,
        IAdminCatalog catalog,
        IDataSourceProbe probe,
        IAuditLog audit,
        GeoParquetSources geoParquet,
        CancellationToken cancellation)
    {
        if (!await Authorize.RequireAsync(context, Privilege.ContentRegisterDataStore)
            .ConfigureAwait(false))
        {
            return;
        }

        if (string.IsNullOrWhiteSpace(request.Name))
        {
            await Refuse(context, 400, "name is required.").ConfigureAwait(false);
            return;
        }

        if (Assemble(request, out string? unusable, geoParquet: geoParquet) is not { } connection)
        {
            await Refuse(context, 400, unusable!).ConfigureAwait(false);
            return;
        }

        ProbeResult result =
            await probe.ProbeAsync(connection, cancellation).ConfigureAwait(false);

        // Probed before writing. ADR-017 §3.3's point is that registration
        // should not leave a broken row behind for somebody to find later — and
        // a source we cannot even connect to is broken by any reading.
        if (result.Outcome == ProbeOutcome.CannotConnect)
        {
            await AuditAsync(
                context, audit, "datasource.register", request.Name,
                Detail(new { outcome = result.Outcome.ToString(), reason = result.Message }),
                succeeded: false, cancellation).ConfigureAwait(false);

            await Refuse(context, 400, result.Message).ConfigureAwait(false);
            return;
        }

        Guid id;

        try
        {
            id = await catalog
                .RegisterDataSourceAsync(request.Name, GeoParquetLocator.KindOf(connection), connection, cancellation)
                .ConfigureAwait(false);
        }
        catch (PostgresException e) when (e.SqlState == "23505")
        {
            await AuditAsync(
                context, audit, "datasource.register", request.Name,
                Detail(new { outcome = "duplicate" }), succeeded: false, cancellation)
                .ConfigureAwait(false);

            await Refuse(context, 409, DatastoreNameRefusal(request.Name)
                    ?? $"Your organization already has a data source named '{request.Name}'.")
                .ConfigureAwait(false);
            return;
        }

        // The detail records host and database and never the credential. An
        // audit log that leaks what it audits is a new place to steal from.
        await AuditAsync(
            context, audit, "datasource.register", request.Name,
            Detail(new
            {
                id,
                summary = Summarise(connection),
                outcome = result.Outcome.ToString(),
                publishable = result.Tables.Count,
            }),
            succeeded: true, cancellation).ConfigureAwait(false);

        await Results.Json(
            new
            {
                id,
                name = request.Name,
                probe = Describe(result),
                note = string.Equals(request.Kind, DataSourceKinds.DuckDb, StringComparison.OrdinalIgnoreCase) ? DuckDbFileHeld : null,
            },
            statusCode: StatusCodes.Status201Created).ExecuteAsync(context).ConfigureAwait(false);
    }

    /// <summary>
    /// What registering a DuckDB file costs its owner — ADR-211 condition 1, said in the answer rather than left to be
    /// discovered: the server holds the file open to read and write it, and DuckDB lets one program do that at a time.
    /// </summary>
    internal const string DuckDbFileHeld =
        "While this source is registered, this server keeps the file open to read and edit it, and DuckDB lets only one "
        + "program do that at a time: DBeaver, the DuckDB command line or Python cannot open the file until the source is "
        + "removed, and a file already open in one of them cannot be registered. On a read-only mount the file is only "
        + "read, and other programs may read it too.";

    private static async Task ListDataSourcesAsync(
        HttpContext context,
        IAdminCatalog catalog,
        SourceQuiesce quiesce,
        GeoParquetSources geoParquet,
        CancellationToken cancellation)
    {
        if (!await Authorize.RequireAsync(context, Privilege.ContentRegisterDataStore)
            .ConfigureAwait(false))
        {
            return;
        }

        IReadOnlyList<RegisteredDataSource> sources =
            await catalog.ListDataSourcesAsync(cancellation).ConfigureAwait(false);

        // ADR-299 condition 4: the address ArcGIS Pro reaches each database at, where it differs, shown and set here.
        IReadOnlyDictionary<Guid, string> publishers = catalog is PostgresAdminCatalog withAddresses
            ? await withAddresses.PublisherAddressesAsync(cancellation).ConfigureAwait(false)
            : new Dictionary<Guid, string>();

        // <b>The host and database are in the listing now, and the credential still is not.</b>
        // `ListDataSourcesAsync` leaves `Summary` empty on purpose — it does not hold the protector —
        // with the note that decrypting every credential *to render a list would be a lot of key use
        // for a cosmetic column*. It stopped being cosmetic on 2026-08-19, when the connection string
        // became editable: an operator about to change one has to be able to see what it currently
        // points at, and a screen that shows only a name cannot tell `kurum-postgis` on the old host
        // from `kurum-postgis` on the new one. So this endpoint, which does hold the protector, opens
        // each one and reports `Summarise` — host, port and database, never the password.
        //
        // The cost is one AES-GCM open per source on a page an administrator opened deliberately.
        // At the 100–1,000 services CLAUDE.md §7 targets that is a handful of sources, not a
        // per-request cost, and it is the same decrypt `capability` already does for one.
        List<object> listed = [];

        /*
          <b>Which sources reach the same database, worked out before anything is listed.</b>
          A quiesce is keyed by connection string (ADR-059 §5d), so two sources pointing at one
          database go out together — and until 2026-09-09 the screen said so only *afterwards*,
          in a toast that hides after seven seconds. A design review put it plainly: the dialog
          on `datastore` said **8 layers** when nine were about to stop answering, and never
          named `probe`; the persistent row on `probe` then read as though somebody had taken
          *it* out deliberately.

          <b>Computed here rather than guessed on the screen.</b> The console could group by the
          `summary` it already shows — but that is host, port and database, so two sources
          differing only in their credential would look shared and would not be. The key the
          register actually uses is the whole connection string, `Ordinal`, and this is the one
          place that holds every decrypted one.
        */
        Dictionary<Guid, string> reachable = [];

        foreach (RegisteredDataSource source in sources)
        {
            try
            {
                if (await catalog.ConnectionStringOfAsync(source.Id, cancellation)
                        .ConfigureAwait(false) is { Length: > 0 } key)
                {
                    reachable[source.Id] = key;
                }
            }
            catch (CryptographicException)
            {
                // Sealed with another key. It is listed below without a summary, and it cannot
                // be said to share a database with anything, because nobody here can read which.
            }
        }

        foreach (RegisteredDataSource source in sources)
        {
            string? connection = reachable.GetValueOrDefault(source.Id);
            (string platform, string? authentication) = Describe(source.Kind, connection);

            listed.Add(new
            {
                source.Id,
                source.Name,
                source.Kind,

                // <b>ADR-055 condition 1</b>: the two controls Pro's dialog draws and this one left out while each had
                // one value — named by the server, so the console and an API client read the same words.
                platform,
                authentication,
                source.LayerCount,
                summary = connection is null ? null : Summarise(connection),
                sealedWithAnotherKey = connection is null,
                publisherAddress = publishers.GetValueOrDefault(source.Id),

                // <b>Whether this worker is holding it out of service — ADR-059.</b> A quiesce
                // is invisible otherwise: the screen that registers a source is where somebody
                // looks when a DBA says the database will not let them work, and a listing that
                // did not say would leave the operator's own instruction the last place they
                // would think to check.
                quiesced = connection is { Length: > 0 } key
                    && quiesce.Holding(key) is { } held
                        ? new
                        {
                            by = held.Who,
                            since = held.Since,
                            until = held.Until,
                            why = held.Why,
                        }
                        : null,

                // <b>The other sources this one shares a database with, by name.</b> Empty for
                // almost every deployment; the screen uses it to say what a quiesce is really
                // about to take out, before the operator agrees to it rather than after.
                sharesWith = connection is null
                    ? Array.Empty<string>()
                    : sources
                        // <b>The same key the register holds by — D-251.</b> This compared the
                        // whole connection string, so two registrations of one database that
                        // were typed differently shared nothing here and were not taken out
                        // together there. One function decides it now, and it is the one that
                        // enforces it.
                        .Where(other => other.Id != source.Id
                            && reachable.TryGetValue(other.Id, out string? key)
                            && string.Equals(
                                SourceQuiesce.DatabaseKey(key),
                                SourceQuiesce.DatabaseKey(connection),
                                StringComparison.Ordinal))
                        .Select(other => other.Name)
                        .ToArray(),
            });
        }

        // <b>Where a GeoParquet folder may be registered from, or null when nowhere — ADR-066.</b>
        // The registration form says it before somebody types a path, so an operator on a server
        // with the feature off is told so by the form rather than by a refusal after the attempt.
        await Results.Json(new
        {
            dataSources = listed,
            geoParquetRoot = geoParquet.Root,

            // ADR-067 §5.2: whether this server can read GeoParquet over https and S3, for the same reason.
            remoteGeoParquet = geoParquet.RemoteEnabled,

            // ADR-067 §5.4: whether MotherDuck may be registered. DuckDB files follow the root above.
            motherDuck = geoParquet.MotherDuckEnabled,
        }).ExecuteAsync(context).ConfigureAwait(false);
    }

    /// <summary>
    /// ADR-017 §3.3 step 4: the honest list of what we could do with this
    /// source, given the rights actually granted.
    /// </summary>
    /// <summary>
    /// Whether the tables a data source's layers read have changed since this server last read them — ADR-017 §3.1
    /// step 3, <i>has the source changed</i>, 2026-10-16.
    /// </summary>
    /// <remarks>
    /// <b>Every layer on the source, each table read once now beside the shape this server remembers.</b> A column
    /// added, gone, or of another type or nullability is named; a layer nothing has read since this server started has
    /// nothing to compare with and says so; a source that will not answer says why. The privilege is the one
    /// <c>/capability</c> asks, for the same source. Nothing is changed by asking: what is remembered goes on being
    /// served until its thirty seconds run out or an error renews it, and <c>POST /admin/layers/{name}/refresh</c>
    /// renews it now.
    /// </remarks>
    private static async Task DriftAsync(
        HttpContext context,
        Guid id,
        IAdminCatalog catalog,
        CatalogFallback services,
        ServiceContexts contexts,
        CancellationToken cancellation)
    {
        if (!await Authorize.RequireAsync(context, Privilege.ContentRegisterDataStore).ConfigureAwait(false))
        {
            return;
        }

        string? connectionString = await catalog.ConnectionStringOfAsync(id, cancellation).ConfigureAwait(false);

        if (connectionString is null)
        {
            await Refuse(context, 404, $"No data source '{id}'.").ConfigureAwait(false);
            return;
        }

        CatalogListing listing = await services.ListServicesAsync(cancellation).ConfigureAwait(false);
        List<object> layers = [];
        int changed = 0;

        foreach (PublishedLayer layer in (listing.Services ?? [])
                     .SelectMany(service => service.LayersAndTables)
                     .Where(layer => string.Equals(layer.ConnectionString, connectionString, StringComparison.Ordinal))
                     .OrderBy(layer => layer.Definition.Name, StringComparer.Ordinal))
        {
            (Graticula.Features.LayerDescription? remembered, Graticula.Features.LayerDescription? now, string? error) =
                await contexts.CompareAsync(layer, cancellation).ConfigureAwait(false);

            string table = $"{layer.Definition.SchemaName}.{layer.Definition.TableName}";

            if (now is null)
            {
                layers.Add(new { name = layer.Definition.Name, table, state = "unreachable", note = error });
                continue;
            }

            if (remembered is null)
            {
                layers.Add(new { name = layer.Definition.Name, table, state = "notYetRead", note = "Nothing has read this layer since the server started, so there is no earlier shape to compare with." });
                continue;
            }

            (string[] added, string[] removed, string[] retyped) = Drift(remembered.Fields, now.Fields);

            bool moved = added.Length + removed.Length + retyped.Length > 0;
            changed += moved ? 1 : 0;

            layers.Add(new
            {
                name = layer.Definition.Name,
                table,
                state = moved ? "changed" : "unchanged",
                added,
                removed,
                retyped,
            });
        }

        await Results.Json(new
        {
            dataSource = id,
            checkedAt = DateTimeOffset.UtcNow,
            layers,
            note = layers.Count == 0
                ? "No published layer reads this data source."
                : changed == 0
                    ? "No layer's table has changed since this server last read it."
                    : $"{changed} layer{(changed == 1 ? "'s table has" : "s' tables have")} changed since this server last read "
                      + (changed == 1 ? "it" : "them") + ". What was read is served until it is read again — within thirty "
                      + "seconds, or now with POST /admin/layers/{name}/refresh.",
        }).ExecuteAsync(context).ConfigureAwait(false);
    }

    /// <summary>
    /// The columns added, gone, and changed in type, nullability or length between two reads of one table.
    /// </summary>
    /// <param name="was">The columns as last read.</param>
    /// <param name="now">The columns as read now.</param>
    /// <returns>Each list by name, in order.</returns>
    internal static (string[] Added, string[] Removed, string[] Retyped) Drift(
        IReadOnlyList<Graticula.Features.FieldDescription> was, IReadOnlyList<Graticula.Features.FieldDescription> now)
    {
        Dictionary<string, Graticula.Features.FieldDescription> before = was.ToDictionary(f => f.Name, StringComparer.Ordinal);
        Dictionary<string, Graticula.Features.FieldDescription> after = now.ToDictionary(f => f.Name, StringComparer.Ordinal);

        return (
            [.. after.Keys.Except(before.Keys, StringComparer.Ordinal).Order(StringComparer.Ordinal)],
            [.. before.Keys.Except(after.Keys, StringComparer.Ordinal).Order(StringComparer.Ordinal)],
            [.. before.Keys.Intersect(after.Keys, StringComparer.Ordinal)
                .Where(name => before[name].Type != after[name].Type || before[name].Nullable != after[name].Nullable
                    || before[name].MaxLength != after[name].MaxLength)
                .Order(StringComparer.Ordinal)]);
    }

    private static async Task CapabilityAsync(
        HttpContext context,
        Guid id,
        IAdminCatalog catalog,
        IDataSourceProbe probe,
        CancellationToken cancellation)
    {
        if (!await Authorize.RequireAsync(context, Privilege.ContentRegisterDataStore)
            .ConfigureAwait(false))
        {
            return;
        }

        string? connectionString =
            await catalog.ConnectionStringOfAsync(id, cancellation).ConfigureAwait(false);

        if (connectionString is null)
        {
            await Refuse(context, 404, $"No data source '{id}'.").ConfigureAwait(false);
            return;
        }

        ProbeResult result = await probe.ProbeAsync(connectionString, cancellation).ConfigureAwait(false);

        await Results.Json(Describe(result)).ExecuteAsync(context).ConfigureAwait(false);
    }

    /// <summary>A source's unsealed locator, or null when it cannot be read.</summary>
    /// <summary>Whether a source's correction points it at a different place, not only a different credential.</summary>
    /// <param name="previous">The locator before, or null when it could not be read.</param>
    /// <param name="next">The locator after.</param>
    /// <returns>True when the tiles of its layers may have been drawn from other data.</returns>
    /// <remarks>
    /// <b>A PostgreSQL connection is compared by <see cref="SourceQuiesce.DatabaseKey"/></b> — host, port and
    /// database, the fold ADR-059 §5d uses for *the same database* — so a password rotation is not a move. A
    /// file source is compared by its whole locator, which is its place. Null is a move: see the caller.
    /// </remarks>
    internal static bool Moved(string? previous, string next)
    {
        if (previous is null)
        {
            return true;
        }

        if (GeoParquetLocator.Is(previous) || GeoParquetLocator.Is(next))
        {
            return !string.Equals(previous, next, StringComparison.Ordinal);
        }

        return !string.Equals(
            SourceQuiesce.DatabaseKey(previous), SourceQuiesce.DatabaseKey(next), StringComparison.Ordinal);
    }

    private static async Task<string?> LocatorOrNullAsync(
        IAdminCatalog catalog, Guid id, CancellationToken cancellation)
    {
        try
        {
            return await catalog.ConnectionStringOfAsync(id, cancellation).ConfigureAwait(false);
        }
        catch (CryptographicException)
        {
            return null;
        }
    }

    /// <summary>Whether a registered source is a GeoParquet folder.</summary>
    /// <remarks>
    /// <b>False when the locator cannot be read</b>, so a source sealed with another key takes the
    /// PostGIS path it always took and fails there with the sentence that path already has.
    /// </remarks>
    /// <summary>
    /// Why a table cannot be published from this publication's source, or null when it can or it is not a table — ADR-213
    /// §5e.
    /// </summary>
    /// <remarks>
    /// <b>A table is PostGIS's alone, for now.</b> The other engines' sources read a geometry column on every request, and
    /// a file has one by definition; a table published over either would be refused by its first query instead of here,
    /// where the publisher can still do something about it. <b>One rule for both doors</b> — a single layer and a
    /// composition — because a guard on one and not the other is D-46.
    /// </remarks>
    private static async Task<string?> TableSourceRefusalAsync(
        IAdminCatalog catalog, LayerPublication publication, CancellationToken cancellation)
    {
        if (publication.GeometryColumn is not null)
        {
            return null;
        }

        string connection = await catalog.ConnectionStringOfAsync(publication.DataSourceId, cancellation)
            .ConfigureAwait(false) ?? string.Empty;

        string kind = GeoParquetLocator.KindOf(connection);

        return TablesServedBy.Contains(kind)
            ? null
            : $"'{publication.SchemaName}.{publication.TableName}' was not published: a table with no geometry is "
              + $"published from {string.Join(", ", TablesServedBy)}. A {kind} source serves layers with geometry only (ADR-213).";
    }

    /// <summary>
    /// Why a layer cannot be published from a PostgreSQL database that has no PostGIS — D-311 — or null: another kind of
    /// source, PostGIS present, or a database that could not be asked.
    /// </summary>
    /// <remarks>
    /// <b>The probe already said so, and the API did not listen.</b> <c>POST /admin/datasources</c> answered
    /// <c>canPublish: false</c> for a CockroachDB database, and <c>POST /admin/layers</c> then published a table from it
    /// whose every query answered 500. The console's dialog reads <c>canPublish</c>; a script does not have to, so the
    /// question is asked again here, of the one thing that decided the probe's answer.
    /// </remarks>
    private static async Task<string?> NoPostgisRefusalAsync(
        IAdminCatalog catalog, LayerPublication publication, CancellationToken cancellation)
    {
        string? connection;

        try
        {
            connection = await catalog.ConnectionStringOfAsync(publication.DataSourceId, cancellation).ConfigureAwait(false);
        }
        catch (CryptographicException)
        {
            return null;
        }

        if (connection is not { Length: > 0 } || GeoParquetLocator.KindOf(connection) != DataSourceKinds.PostGis)
        {
            return null;
        }

        try
        {
            await using NpgsqlConnection open = new(StoreHosts.ForConnection(connection));
            await open.OpenAsync(cancellation).ConfigureAwait(false);
            await using NpgsqlCommand command = new(
                "select exists (select 1 from pg_extension where extname = 'postgis')", open);

            return await command.ExecuteScalarAsync(cancellation).ConfigureAwait(false) is true
                ? null
                : $"'{publication.SchemaName}.{publication.TableName}' was not published: {PostgresDataSourceProbe.PostgisMissing}";
        }
        catch (Exception e) when (e is NpgsqlException or ArgumentException or InvalidOperationException or TimeoutException)
        {
            return null;
        }
    }

    /// <summary>
    /// The kinds of source whose readers serve a table with no geometry column — ADR-213 condition 7, one engine at a time
    /// as each is measured against its own database. The Publish screen's <c>pubWhyNot</c> in console.js carries the same
    /// list, so a row says it before the server refuses it; widen both together.
    /// </summary>
    private static readonly string[] TablesServedBy =
    [
        DataSourceKinds.PostGis, DataSourceKinds.SqlServer, DataSourceKinds.MySql, DataSourceKinds.Oracle,
        DataSourceKinds.GeoParquet, DataSourceKinds.GeoParquetRemote, DataSourceKinds.DuckDb, DataSourceKinds.MotherDuck,
    ];

    private static async Task<bool> IsGeoParquetAsync(
        IAdminCatalog catalog, Guid dataSourceId, CancellationToken cancellation)
    {
        try
        {
            return GeoParquetLocator.Is(
                await catalog.ConnectionStringOfAsync(dataSourceId, cancellation).ConfigureAwait(false));
        }
        catch (CryptographicException)
        {
            return false;
        }
    }

    /// <summary>Why a layer cannot be published from its GeoParquet file, or null.</summary>
    /// <returns>Null for a layer on any other kind of source, and for one its file serves.</returns>
    private static async Task<string?> GeoParquetRefusalAsync(
        IAdminCatalog catalog,
        GeoParquetSources geoParquet,
        IProjector projector,
        LayerPublication publication,
        CancellationToken cancellation)
    {
        string? locator;

        try
        {
            locator = await catalog.ConnectionStringOfAsync(publication.DataSourceId, cancellation)
                .ConfigureAwait(false);
        }
        catch (CryptographicException)
        {
            return null;
        }

        if (!GeoParquetLocator.Is(locator))
        {
            return null;
        }

        // ADR-067 condition 5: a reference declared at registration is checked against the table's coordinates.
        return geoParquet.RefusalFor(locator!, publication)
            ?? await geoParquet.DeclaredReferenceRefusalAsync(locator!, publication, projector, cancellation).ConfigureAwait(false);
    }

    /// <summary>
    /// Asks the source's own database what it makes of the geometry to be published.
    /// </summary>
    /// <remarks>
    /// <b>Over the registered credential, not over the platform store's.</b> The table
    /// being published may live in somebody else's database entirely — that is what a
    /// registered source is — so the only connection that can see it is the one the
    /// operator registered. Reading it through the platform store's pool would answer
    /// about a table of the same name in the wrong place, which is a worse failure than
    /// not asking.
    /// </remarks>
    /// <summary>Refuses a symbology request for a table, which has nothing to draw — ADR-213.</summary>
    /// <returns>Whether the refusal was written.</returns>
    private static async Task<bool> RefusedAsTableAsync(HttpContext context, PublishedLayer layer)
    {
        if (!layer.IsTable)
        {
            return false;
        }

        await Refuse(
                context, 400,
                $"'{layer.Definition.Name}' is a table. A table has no geometry, so it is not drawn and has no "
                + "symbology (ADR-213).")
            .ConfigureAwait(false);

        return true;
    }

    private static async Task<GeometryValidity?> ValidityOfSourceAsync(
        IAdminCatalog catalog, LayerPublication publication, CancellationToken cancellation)
    {
        // A table has no geometry to measure, and unmeasured publishes (ADR-213).
        if (publication.GeometryColumn is not { } column)
        {
            return null;
        }

        try
        {
            if (await catalog.ConnectionStringOfAsync(publication.DataSourceId, cancellation)
                    .ConfigureAwait(false) is not { Length: > 0 } connection)
            {
                return null;
            }

            if (GeoParquetLocator.Is(connection))
            {
                return null;
            }

            // ADR-205, ADR-208: another engine's table is measured by that engine, by its own rules, in the same bound.
            if (SqlEngines.For(connection) is { } sql)
            {
                return await sql.ValidityAsync(
                        connection, publication.SchemaName, publication.TableName, column,
                        TimeSpan.FromSeconds(30), cancellation)
                    .ConfigureAwait(false) is { } measured
                    ? new GeometryValidity(measured.Rows, measured.Invalid, measured.Reasons)
                    : null;
            }

            NpgsqlDataSourceBuilder builder = new(connection);

            // <b>Its own bound, because a validity scan is a sequential pass.</b> A
            // publish is interactive: somebody is waiting on this response, and a scan of
            // a hundred-million-row table is not worth the wait. Thirty seconds either
            // answers or reports itself as unmeasured, which is a real answer.
            builder.ConnectionStringBuilder.CommandTimeout = 30;

            await using NpgsqlDataSource source = StoreHosts.Build(builder);

            // ADR-389: a geodatabase's class is measured as it is read, not with every row it ever had.
            LayerDefinition asRead = GeodatabaseSources.Definition(publication);

            return asRead.Geodatabase is null
                ? await GeometryValidity.MeasureAsync(
                    source, publication.SchemaName, publication.TableName, column, cancellation).ConfigureAwait(false)
                : await GeometryValidity.MeasureAsync(
                    source, PostGisGeodatabase.Relation(asRead), LayerDefinition.Quote(asRead.ShapeColumn!), cancellation)
                    .ConfigureAwait(false);
        }
        catch (Exception e) when (e is NpgsqlException or ArgumentException
            or InvalidOperationException or TimeoutException)
        {
            // Unmeasured, and the caller says so rather than guessing.
            return null;
        }
    }

    /// <summary>
    /// Asks the source whether the declared reference is the one it holds.
    /// </summary>
    /// <remarks>
    /// <b>The same shape as <see cref="ValidityOfSourceAsync"/> and for the same reason
    /// — D-53's argument applied to D-156.</b> Before the write, so a refusal leaves
    /// nothing behind; its own short bound, because a publish is interactive; and
    /// <see langword="null"/> for *could not ask* rather than a guess. The difference is
    /// what happens next: an unscannable table is still servable, so validity may be
    /// unmeasured and publish anyway, while an unverifiable reference is the thing being
    /// declared — and that distinction is made by the caller, not here.
    /// </remarks>
    private static async Task<DeclaredReference?> DeclaredReferenceOfSourceAsync(
        IAdminCatalog catalog, LayerPublication publication, CancellationToken cancellation)
    {
        // A table has no geometry to measure, and unmeasured publishes (ADR-213).
        if (publication.GeometryColumn is not { } column)
        {
            return null;
        }

        try
        {
            if (await catalog.ConnectionStringOfAsync(publication.DataSourceId, cancellation)
                    .ConfigureAwait(false) is not { Length: > 0 } connection)
            {
                return null;
            }

            if (GeoParquetLocator.Is(connection))
            {
                return null;
            }

            // ADR-205, ADR-208: another engine's table's reference is the one its catalogue names.
            if (SqlEngines.For(connection) is { } sql)
            {
                return await sql.ReferenceAsync(
                        connection, publication.SchemaName, publication.TableName, column,
                        publication.Srid, cancellation)
                    .ConfigureAwait(false) is { } found
                    ? new DeclaredReference(publication.Srid, found.Stored, found.Complaint)
                    : null;
            }

            NpgsqlDataSourceBuilder builder = new(connection);

            // <b>Ten seconds, not thirty.</b> This is an aggregate over an index-backed
            // extent rather than a sequential validity pass, and a publisher waiting on
            // a reference check is waiting on one number.
            builder.ConnectionStringBuilder.CommandTimeout = 10;

            await using NpgsqlDataSource source = StoreHosts.Build(builder);

            // ADR-389: Esri's shape type keeps the geodatabase's own number for a reference, looked up in its own register.
            if (publication.Geodatabase is { StGeometry: true })
            {
                await using NpgsqlConnection open = await source.OpenConnectionAsync(cancellation).ConfigureAwait(false);
                (int? held, _, _) = await PostgresGeodatabase.ShapeAsync(
                    open, publication.SchemaName, publication.TableName, column, cancellation).ConfigureAwait(false);

                return held is not { } stored
                    ? null
                    : new DeclaredReference(publication.Srid, stored, stored == publication.Srid
                        ? null
                        : $"the column holds EPSG:{stored} and this asked for EPSG:{publication.Srid}");
            }

            return await DeclaredReference.MeasureAsync(
                source,
                publication.SchemaName,
                publication.TableName,
                column,
                publication.Srid,
                cancellation).ConfigureAwait(false);
        }
        catch (Exception e) when (e is NpgsqlException or ArgumentException
            or InvalidOperationException or TimeoutException)
        {
            return null;
        }
    }

    /// <summary>
    /// Gives a layer just published from an enterprise geodatabase the labels, domains and subtypes kept there — ADR-389.
    /// </summary>
    private static async Task<object?> CarryGeodatabaseAsync(
        HttpContext context,
        string layerName,
        string serviceName,
        PostgresLayerCatalog layers,
        ServiceContexts contexts,
        IAdminCatalog catalog,
        CancellationToken cancellation)
    {
        IReadOnlyList<PublishedLayer> named = await layers.NamedAsync(layerName, cancellation).ConfigureAwait(false);

        return named.FirstOrDefault(l => string.Equals(l.ServiceName, serviceName, StringComparison.OrdinalIgnoreCase))
                is { Definition.IsHosted: false } layer
            ? await GeodatabaseSources.CarryAsync(
                layer, contexts, catalog, context.RequestServices.GetRequiredService<IFieldDomainStore>(),
                context.Features.Get<RequestPrincipal>()?.Principal.Id, cancellation).ConfigureAwait(false)
            : null;
    }

    private static async Task PublishAsync(
        HttpContext context,
        PublishRequest request,
        IAdminCatalog catalog,
        PostgresLayerCatalog layers,
        PostgresSystemServices systemServices,
        IAuditLog audit,
        GeoParquetSources geoParquet,
        IProjector projector,
        ServiceContexts contexts,
        ThumbnailWarmer warmer,
        CancellationToken cancellation)
    {
        if (!await Authorize.RequireAsync(context, Privilege.ContentPublishFeatures)
            .ConfigureAwait(false))
        {
            return;
        }

        if (!TryReadPublication(request, out LayerPublication? publication, out string? error))
        {
            await Refuse(context, 400, error!).ConfigureAwait(false);
            return;
        }

        // <b>A folder named here is created if it does not exist</b> — owner request — so it is
        // checked with the same rule `POST /admin/folders` applies. A publish that invented an
        // unaddressable folder would leave a service nobody can reach at a URL nobody can
        // type, and the reserved names would be silently duplicated in a different case.
        if (publication!.Folder is { Length: > 0 } named
            && !named.Equals(FeatureServerMetadataWriter.HostedFolder, StringComparison.OrdinalIgnoreCase)
            && !TryReadFolderName(named, out string? folderError))
        {
            await Refuse(context, 400, folderError!).ConfigureAwait(false);
            return;
        }

        // Publishing straight to public needs the privilege that puts data on
        // the internet, separately from the one that publishes at all.
        if (publication!.Sharing == SharingScope.Public
            && !await Authorize.RequireAsync(context, Privilege.SharingShareToPublic)
                .ConfigureAwait(false))
        {
            return;
        }

        // <b>ADR-028 condition 5, and the name here can be implicit.</b> A publish with no
        // `serviceName` creates a service named after the layer, so this checks what the service
        // will actually be called rather than what the request happened to say.
        if (await RefusedBySystemServiceAsync(
                context,
                systemServices,
                publication.ServiceName is { Length: > 0 } given ? given : publication.Name,
                publication.Folder,
                cancellation).ConfigureAwait(false))
        {
            return;
        }

        RequestPrincipal current = context.Features.Get<RequestPrincipal>()!;

        /*
          <b>Whose service is this, [D-104](../../docs/architecture-debt.md).</b>
          `PublishLayerAsync` puts a layer into the existing service when the name and folder
          match, which is the mechanism that lets three layers share one service and is working
          as designed. It never asked whose service that was, so `serviceName` set to a
          stranger's service added a layer to it and the caller needed only
          `content:publishFeatures`.

          <b>The hole is narrow and it is still a hole.</b> The layer arrives with its own
          sharing scope and its own owner and the container's scope is explicitly not reset, so
          this was never a way to read anything. It was a way to put a layer inside a container
          somebody else is answerable for — and the person who has to explain what is in
          their service is its owner.

          <b>`admin:manageAllContent` passes, because that privilege is exactly this.</b> An
          administrator reorganising somebody's services is the case it exists for, and refusing
          them here would mean the only way to do it is to change the owner first.

          <b>A service with no owner is nobody's and is left alone.</b> The seeded ones predate
          ownership; refusing over a null would break publishing into them for everybody
          including the person who made them.
        */
        if (publication.ServiceName is { Length: > 0 } wanted
            && await layers.FindServiceAsync(publication.Folder, wanted, cancellation)
                .ConfigureAwait(false) is { Owner: { } owner } existing
            && owner != current.Principal.Id
            && !current.Authorization.Allows(Privilege.AdminManageAllContent))
        {
            await Refuse(
                context, 403,
                $"'{existing.QualifiedName}' belongs to somebody else, so this layer was not "
                + "added to it. Publishing into a service puts your layer inside a container "
                + "another member is answerable for. Publish under a service name of your own, "
                + "or ask its owner.").ConfigureAwait(false);

            return;
        }

        // <b>D-53: ask PostGIS what it makes of the source before recording it.</b> Publish
        // recorded a table it never looked at, so `hosted.tr_ilce_511f6767` was serving 18
        // invalid geometries out of 25,280 and the way that came to light was another
        // server refusing to publish the same table. Asking is cheap to write and the
        // answer is worth having whichever way it comes back.
        //
        // <b>Before the write, because a refusal has to leave nothing behind.</b> If the
        // caller asked for validity and the source has none, no row is created — a
        // half-publish that has to be undone is the shape D-48 was about.
        //
        // <b>Never fails the publish by itself.</b> A source this server cannot scan — no
        // permission on the table, a timeout on a very large one — is still a source it
        // can serve, and answering 500 because a *report* could not be produced would
        // refuse work over a diagnostic. `null` means unmeasured and says so.
        // <b>A GeoParquet layer is checked against its file instead — ADR-066.</b> Validity and the
        // declared reference are PostGIS's measurements over a table; a file's reference is read
        // from the file and is not declared by anybody, and its geometry is not scanned, so the
        // two questions below are not asked of it and the ones that matter for a file are.
        bool fromFile = await IsGeoParquetAsync(catalog, publication.DataSourceId, cancellation)
            .ConfigureAwait(false);

        if (await TableSourceRefusalAsync(catalog, publication, cancellation).ConfigureAwait(false) is { } notHere)
        {
            await Refuse(context, 400, notHere).ConfigureAwait(false);
            return;
        }

        (publication, string? versioned) =
            await GeodatabaseSources.ForPublishAsync(catalog, publication, cancellation).ConfigureAwait(false);

        if (versioned is not null)
        {
            await Refuse(context, 422, versioned).ConfigureAwait(false);
            return;
        }

        if (await NoPostgisRefusalAsync(catalog, publication, cancellation).ConfigureAwait(false) is { } noPostgis)
        {
            await Refuse(context, 422, noPostgis).ConfigureAwait(false);
            return;
        }

        if (fromFile)
        {
            if (await GeoParquetRefusalAsync(catalog, geoParquet, projector, publication, cancellation)
                    .ConfigureAwait(false) is { } refusal)
            {
                await Refuse(context, 422, refusal).ConfigureAwait(false);
                return;
            }

            if (request.RequireValidGeometry)
            {
                await Refuse(
                    context, 422,
                    $"'{publication.TableName}.parquet' was not published because requireValidGeometry "
                    + "was asked for, and validity is measured by PostGIS over a table — a GeoParquet "
                    + "file is read in place and its geometry is not scanned. Publish without that "
                    + "flag, or import the file into the datastore where it can be measured.")
                    .ConfigureAwait(false);

                return;
            }
        }

        GeometryValidity? validity = fromFile
            ? null
            : await ValidityOfSourceAsync(catalog, publication, cancellation).ConfigureAwait(false);

        if (request.RequireValidGeometry && validity is not null && !validity.AllValid)
        {
            await Refuse(
                context, 422,
                $"'{publication.SchemaName}.{publication.TableName}' was not published because "
                + $"requireValidGeometry was asked for and {validity.Explanation} Publish without "
                + "that flag to serve it as it is — the count is reported either way — or repair "
                + "the source. This server does not repair somebody else's data.")
                .ConfigureAwait(false);

            return;
        }

        if (request.RequireValidGeometry && validity is null)
        {
            await Refuse(
                context, 422,
                $"'{publication.SchemaName}.{publication.TableName}' was not published because "
                + "requireValidGeometry was asked for and the geometry could not be scanned — so "
                + "this server cannot tell you whether the condition holds. Check that the "
                + "registered credential can read the table.")
                .ConfigureAwait(false);

            return;
        }

        // <b>D-156: never publish silently over a reference that disagrees with its
        // table.</b> geometry-crs-policy §2 asks for the mismatch to be detected and for
        // the override to be explicit, and until 2026-08-24 this path took `srid` from the
        // request body, checked that it was a positive integer, and never looked at what
        // the column held — while the probe that listed the table had reported its real
        // SRID a hundred lines earlier.
        //
        // <b>Refuses rather than warns, and the choice is the failure's shape.</b> A layer
        // published under the wrong reference answers every request successfully: the
        // extent is computed from it, the tile envelope is transformed into it, `outSR`
        // reprojects from it, and each of those is arithmetically correct and
        // geographically wrong. A warning in a response body is read once; the data is
        // wrong for as long as it is published.
        //
        // <b>Unmeasured is not a refusal.</b> A source this server cannot scan is still a
        // source it can serve — the same reasoning as the validity probe above — so a null
        // check publishes.
        DeclaredReference? reference = fromFile
            ? null
            : await DeclaredReferenceOfSourceAsync(catalog, publication, cancellation).ConfigureAwait(false);

        if (!request.OverrideDeclaredSrid && reference is { Agrees: false } mismatch)
        {
            await Refuse(
                context, 422,
                $"'{publication.SchemaName}.{publication.TableName}' was not published "
                + $"because {mismatch.Complaint}. Publishing over that would answer every "
                + "request successfully and put the data somewhere it is not — there is no "
                + "error to see afterwards, because every calculation downstream is correct "
                + "and the reference under it is not. Republish with the reference the table "
                + "holds, or send overrideDeclaredSrid: true if the table's own declaration "
                + "is the wrong one and you mean to correct it here.")
                .ConfigureAwait(false);

            return;
        }

        try
        {
            PublishedLayerAddress published = await catalog
                .PublishLayerAsync(publication, current.Principal.Id, cancellation)
                .ConfigureAwait(false);

            await AuditAsync(
                context, audit, "layer.publish", publication.Name,
                Detail(new
                {
                    id = published.Id,
                    service = published.ServiceName,
                    layer = published.LayerIndex,
                    table = $"{publication.SchemaName}.{publication.TableName}",
                    sharing = PostgresSharing(publication.Sharing),
                    arcGisServable = publication.ObjectIdColumn is not null,
                    invalidGeometries = validity?.Invalid,

                    // <b>An override is the interesting row in this log.</b> It is
                    // somebody saying the table's own declaration is wrong, which is
                    // exactly the act geometry-crs-policy §2 allows and exactly the one
                    // a later reader will want to find.
                    declaredSrid = publication.Srid,
                    storedSrid = reference?.Stored,
                    overrodeDeclaredSrid = request.OverrideDeclaredSrid
                        && reference is { Agrees: false },
                }),
                succeeded: true, cancellation).ConfigureAwait(false);

            // ADR-071: its picture is drawn now, in the background, rather than by its first viewer.
            warmer.Enqueue(published.Id);

            object? geodatabase = await CarryGeodatabaseAsync(
                context, publication.Name, published.ServiceName, layers, contexts, catalog, cancellation).ConfigureAwait(false);

            object visibleRange = await SuggestAndStoreAsync(
                publication.Name, published.ServiceName, layers, contexts, catalog, projector, cancellation)
                .ConfigureAwait(false);

            await Results.Json(
                new
                {
                    id = published.Id,
                    name = publication.Name,

                    // Where it actually is, which is no longer derivable from
                    // its name: a layer added to an existing service is an index
                    // inside that service.
                    service = published.ServiceName,
                    layerId = published.LayerIndex,

                    // <b>Where it actually is, which may not be where it was asked to go.</b>
                    // Hosted data lands in `hosted` whatever the request said (owner rule
                    // 2026-08-17), so a caller building a URL from the service name alone would
                    // get a 404 and read it as a failed publish.
                    folder = published.Folder,
                    url = published.Folder is { Length: > 0 } inFolder
                        ? $"/rest/services/{inFolder}/{published.ServiceName}/FeatureServer/{published.LayerIndex}"
                        : $"/rest/services/{published.ServiceName}/FeatureServer/{published.LayerIndex}",
                    sharing = PostgresSharing(publication.Sharing),
                    arcGisServable = publication.ObjectIdColumn is not null,

                    // A table — ADR-213 — said as one, so the response does not describe geometry it has none of.
                    table = publication.GeometryColumn is null,

                    // <b>What PostGIS makes of the source (D-53).</b> Reported on every
                    // publish, including the ones that did not ask, because the whole
                    // defect was that nobody was told. Null for a table, which has no geometry to scan.
                    geometry = publication.GeometryColumn is null
                        ? null
                        : validity is null
                        ? new
                        {
                            valid = (bool?)null,
                            invalid = (long?)null,
                            reasons = Array.Empty<string>(),
                            note = "The geometry could not be scanned, so this says nothing "
                                 + "about it. The layer is published.",
                        }
                        : new
                        {
                            valid = (bool?)validity.AllValid,
                            invalid = (long?)validity.Invalid,
                            reasons = validity.Reasons.ToArray(),
                            note = validity.Explanation,
                        },

                    // <b>ADR-074: what happens to an elevation, said at publish time.</b> The
                    // loss was reported by the geodatabase import job and nowhere else, so a
                    // table registered from somebody's own database was published 3D and served
                    // 2D with nothing said at any point. Null on the ordinary layer rather than
                    // a sentence saying nothing happened.
                    elevation = Ordinates.OfTypeName(request.GeometryType) is var declared
                        && declared != GeometryOrdinates.None
                            ? $"This table's geometry column declares {Ordinates.Name(declared)}. The "
                              + "ArcGIS FeatureServer returns it to a query that asks (returnZ, returnM) and "
                              + "stores it from an edit that sends it; WFS, OGC API Features, vector tiles "
                              + "and map images serve x and y (ADR-077)."
                            : null,

                    // ADR-013 §2a, said at publish time rather than discovered
                    // at the first query by somebody who cannot fix it.
                    note = publication.ObjectIdColumn is null
                        ? "No integer object-id column was given, so this layer is not servable "
                          + "through the ArcGIS surface. It remains servable natively."
                        : null,

                    // ADR-070: the scales it was given, measured from the data.
                    visibleRange,

                    // ADR-389: how a geodatabase's class is read, and what its definitions gave the layer's fields.
                    reads = publication.Geodatabase is { } reading ? GeodatabaseClasses.Says(reading) : null,
                    geodatabase,
                },
                statusCode: StatusCodes.Status201Created).ExecuteAsync(context).ConfigureAwait(false);
        }
        catch (PostgresException e) when (e.SqlState is "23505" or "23503" or "23514")
        {
            await AuditAsync(
                context, audit, "layer.publish", publication.Name,
                Detail(new { sqlState = e.SqlState }), succeeded: false, cancellation)
                .ConfigureAwait(false);

            await Refuse(context, 409, Conflict(e, publication)).ConfigureAwait(false);
        }
        catch (UnknownDataSourceException e)
        {
            // <b>D-147: this used to be a 201.</b> The publish statement reads the data source
            // first and every insert selects from that read, so an id nothing matches wrote no
            // folder, no service and no layer — and the response said where the layer was.
            await AuditAsync(
                context, audit, "layer.publish", publication.Name,
                Detail(new { dataSource = e.DataSourceId }), succeeded: false, cancellation)
                .ConfigureAwait(false);

            await Refuse(
                context, 404,
                $"There is no data source with id {e.DataSourceId}. Nothing was published. "
                + "GET /admin/datasources lists the ones this server has.").ConfigureAwait(false);
        }
    }

    private static async Task ListLayersAsync(
        HttpContext context, IAdminCatalog catalog, HostSettings settings, CancellationToken cancellation)
    {
        // `mine=true` is the caller's own part of the list, which a publisher reads too: Create join view offers it to every
        // publisher and was answered 403 for whoever is not an administrator.
        bool mine = context.Request.Query["mine"] == "true";

        if (!await Authorize.RequireAsync(context, mine ? Privilege.ContentPublishFeatures : Privilege.AdminViewAllContent)
            .ConfigureAwait(false))
        {
            return;
        }

        IReadOnlyList<AdminLayer> layers =
            await catalog.ListLayersAsync(cancellation).ConfigureAwait(false);

        RequestPrincipal current = context.Features.Get<RequestPrincipal>()!;
        HashSet<(string?, string, string)> names = NamesByService(layers);
        layers = mine ? [.. layers.Where(l => LayerAccess.MayManage(l.Owner, current.Principal, current.Authorization))] : layers;

        await Results.Json(new
        {
            layers = layers.Select(l => LayerRow(l, current, settings, names)),
        }).ExecuteAsync(context).ConfigureAwait(false);
    }

    /// <summary>
    /// One layer, as the listing describes it — ADR-017 §3, 2026-10-12.
    /// </summary>
    /// <remarks>
    /// <para>
    /// <b>The address a scenario step meant by <i>read this layer back</i>, and there was none.</b>
    /// Every write under <c>/admin/layers/{name}</c> existed — sharing, cache, time field, title,
    /// visible range, symbology, refresh — and the walk in ADR-017 condition 2 found no
    /// <c>GET</c> among them, so the only way to read one layer was the whole listing.
    /// </para>
    /// <para>
    /// <b>The listing's row, from the same method</b>, so the two cannot describe a layer
    /// differently; and the name is resolved by <see cref="OneNamedLayerAsync"/>, so an
    /// ambiguous one is a 409 naming the services and <c>?service=</c> chooses, as it does on
    /// every other route under this path.
    /// </para>
    /// </remarks>
    private static async Task GetLayerAsync(
        HttpContext context,
        string name,
        IAdminCatalog catalog,
        PostgresLayerCatalog published,
        HostSettings settings,
        CancellationToken cancellation)
    {
        RequestPrincipal current = context.Features.Get<RequestPrincipal>()!;
        IReadOnlyList<AdminLayer> layers =
            await catalog.ListLayersAsync(cancellation).ConfigureAwait(false);

        // A layer's own owner reads its row as an administrator does; somebody else's is not said to exist.
        if (!layers.Any(l => string.Equals(l.Name, name, StringComparison.OrdinalIgnoreCase)
                && LayerAccess.MayManage(l.Owner, current.Principal, current.Authorization))
            && !await Authorize.RequireAsync(context, Privilege.AdminViewAllContent).ConfigureAwait(false))
        {
            return;
        }

        if (await OneNamedLayerAsync(context, published, name, cancellation).ConfigureAwait(false)
            is not { } found)
        {
            return;
        }

        if (layers.Where(l => l.Id == found.Id).Select(l => (AdminLayer?)l).FirstOrDefault() is not { } layer)
        {
            // Resolved a moment ago and gone now: unpublished in between.
            await Refuse(context, 404, $"No layer '{name}'.").ConfigureAwait(false);
            return;
        }

        if (!LayerAccess.MayManage(layer.Owner, current.Principal, current.Authorization)
            && !await Authorize.RequireAsync(context, Privilege.AdminViewAllContent).ConfigureAwait(false))
        {
            return;
        }

        await Results.Json(LayerRow(layer, current, settings, NamesByService(layers)))
            .ExecuteAsync(context).ConfigureAwait(false);
    }

    /// <summary>Which layer names each service has, in lower case.</summary>
    private static HashSet<(string?, string, string)> NamesByService(IReadOnlyList<AdminLayer> layers) =>
        [.. layers.Where(l => l.Hosted).Select(l => (l.Folder, l.Service, l.Name.ToLowerInvariant()))];

    /// <summary>How the admin API describes one layer, in the listing and on its own.</summary>
    private static object LayerRow(AdminLayer l, RequestPrincipal current, HostSettings settings, HashSet<(string?, string, string)> names) => new
    {
        l.Id,
        l.Name,

        // <b>Whether this caller may change it — ADR-075, D-271.</b> The server's answer, so the
        // console does not keep a second copy of the rule and offer controls that answer 403.
        manages = LayerAccess.MayManage(l.Owner, current.Principal, current.Authorization),
        dataSource = l.DataSourceName,
        table = l.Qualified,
        sharing = PostgresSharing(l.Sharing),
        status = Wire(l.Status),
        owner = l.OwnerName,
        l.ArcGisServable,

        // <b>Whether the data is in the datastore</b> — which the console reads for the
        // edit-and-alter controls, and no longer for tiles.
        l.Hosted,

        // <b>Whether the tile face answers — D-264.</b> *Hosted* was the tile question until
        // ADR-066 §9, and a GeoParquet layer is tiled and never hosted: the tile-cache page said
        // *this layer has no tile cache* over a layer whose tiles were being cached. Showing a
        // control everywhere and letting it 400 is the other half of the same mistake.
        l.Tileable,

        // <b>Whether its schema may be edited — ADR-058, and it is not the same as
        // hosted.</b> A datastore source can serve a schema this server did not create,
        // and the field endpoints refuse that; the console needs the server's answer
        // rather than its own guess, or it draws an Add field button that always fails.
        alterable = HostedDataEndpoints.AlterableSchema(
            l.Hosted,
            l.Qualified.Contains('.', StringComparison.Ordinal)
                ? l.Qualified[..l.Qualified.IndexOf('.', StringComparison.Ordinal)]
                : null),

        // <b>Where it is, which ADR-020 §2 asked for and this listing did not give.</b>
        // A caller that has to work out a layer's URL from its name walks the services
        // directory, and a stopped service is absent from that walk — see AdminLayer's
        // own remark for the three defects that came of it.
        l.Service,
        l.Folder,
        l.LayerIndex,
        url = l.Address,

        // Q-129: which column this layer's time comes from, when somebody said.
        timeField = l.TimeField,

        // ADR-179: what the OGC faces call it, or null for its name.
        title = l.Title,

        // D-159: the console has read this off this listing since the tile-cache
        // control was written, and it was not here.
        cacheSeconds = l.CacheSeconds,

        // <b>ADR-010 §6b: the coherence policy, readable per layer — ADR-095 §5.3.</b> What the
        // tiles and query answers are kept for when `cacheSeconds` is null (a registered PostGIS
        // layer's default is shorter than a hosted one's), and how closely they follow the data:
        // `exact` for hosted, `file-version` for a file whose version rides in the tile key, and
        // `best-effort` for a database other tools write to, where only that lifetime bounds an
        // edit this server did not make.
        kind = l.Kind,
        tileLifetimeSeconds = l.CacheSeconds
            ?? (long)TileSources.DefaultLifetimeOf(l.Hosted, l.Kind, settings.TileCacheLifetime).TotalSeconds,
        coherence = TileSources.CoherenceOf(l.Hosted, l.Kind),

        // ADR-070: the scales it draws at; 0 or null is no limit on that side.
        minScale = l.MinScale ?? 0,
        maxScale = l.MaxScale ?? 0,

        // D-267: the densest tile drawn past what the range is measured for, or null — a suggestion to measure again.
        denseTile = l.DenseTile is { } d
            ? new { level = d.Level, x = d.X, y = d.Y, features = d.Features, noted = d.Noted, kept = d.Kept }
            : null,

        // ADR-326: its ArcGIS geometry type, or null for a table — added on the end, so a caller that does not read it is
        // unchanged, and New item › Locator lists point layers from this one read instead of every layer's document.
        geometryType = l.GeometryType is { } g && Enum.TryParse(g, out GeometryKind declared) && Enum.IsDefined(declared)
            ? ArcGisGeometryWriter.TypeName(declared)
            : null,

        // ADR-371: 'work' or 'records' for a layer that a parcel fabric or a network made for itself, so that no list offers it as data.
        keptByServer = l.Hosted ? Network.ParcelFabricEndpoints.KeptByServer(l.Name, n => names.Contains((l.Folder, l.Service, n.ToLowerInvariant()))) : null,
    };

    /// <remarks>
    /// <para>
    /// <b>This does not purge the tile cache, and ADR-010 §5.1 says it should.</b>
    /// That row — *permissions changed → purge, and this one is a security
    /// matter* — was written before §4 settled how tile keys work, and for tiles
    /// the two do not agree. §4's rule is that authorization for a tile is
    /// <em>uniform</em>: a layer is readable or it is not, the check runs
    /// <em>before</em> the cache lookup, and every authorized caller shares one
    /// entry. So a sharing change cannot make a single cached byte wrong. It
    /// changes who reaches the cache, not what the cache holds.
    /// </para>
    /// <para>
    /// Purging anyway would throw away a whole seeded pyramid every time
    /// somebody moved a layer from organisation to public — the most ordinary
    /// administrative act there is — for no correctness gain at all.
    /// </para>
    /// <para>
    /// <b>What would change this:</b> row-level or field-level filtering, where
    /// the effective grant alters the output. §4 already answers that case with
    /// a grant fingerprint in the key, which makes the invalidation structural
    /// rather than a sweep. Neither exists yet. When one does, this comment is
    /// wrong and the fingerprint is the fix, not a purge here.
    /// </para>
    /// </remarks>
    private static async Task SetSharingAsync(
        HttpContext context,
        string name,
        SharingRequest request,
        IAdminCatalog catalog,
        IAuditLog audit,
        PostgresLayerCatalog owners,
        CancellationToken cancellation)
    {
        if (!TryReadScope(request.Sharing, out SharingScope scope, out string? error))
        {
            await Refuse(context, 400, error!).ConfigureAwait(false);
            return;
        }

        Privilege needed = SharingPrivileges.ToShareAt(scope) is { } named && scope != SharingScope.Group
            ? named
            : Privilege.SharingShareToOrganization;

        if (!await Authorize.RequireAsync(context, needed).ConfigureAwait(false))
        {
            return;
        }

        // ADR-075: whose layer it is — the privilege above never asked.
        //
        // <b>[D-276](../../docs/architecture-debt.md): and the write takes the layer this answered
        // with.</b> It took the name, so a publisher who chose their own `roads` with `?service=`
        // passed this check and then set the scope of every service holding a layer called `roads` —
        // which is publishing somebody else's data, with a 200 that named only their own.
        if (await ManagedLayerAsync(context, owners, name, "share", cancellation).ConfigureAwait(false)
            is not { } layer)
        {
            return;
        }

        // Read first, so the audit record can say what it was as well as what it
        // became. ADR-017 §5d asks for before and after, and after alone answers
        // "what is it now" — which anybody can see — rather than "what changed".
        // By id, for the reason above: the first row of that name was not always this layer.
        AdminLayer? before = (await catalog.ListLayersAsync(cancellation).ConfigureAwait(false))
            .FirstOrDefault(l => l.Id == layer.Id) is { Name: not null } found ? found : null;

        AdminLayer? after = await catalog
            .SetSharingAsync(layer.Id, scope, cancellation).ConfigureAwait(false);

        if (after is null)
        {
            await Refuse(context, 404, $"No layer '{name}'.").ConfigureAwait(false);
            return;
        }

        await AuditAsync(
            context, audit, "layer.share", name,
            Detail(new
            {
                from = before is { } b ? PostgresSharing(b.Sharing) : null,
                to = PostgresSharing(scope),
            }),
            succeeded: true, cancellation).ConfigureAwait(false);

        await Results.Json(new
        {
            name,
            from = before is { } was ? PostgresSharing(was.Sharing) : null,
            to = PostgresSharing(scope),
        }).ExecuteAsync(context).ConfigureAwait(false);
    }

    /// <summary>A member search, from <c>/admin/members</c>' query string.</summary>
    /// <remarks>
    /// <c>q</c> text; <c>role</c> and <c>type</c> repeated or comma-separated; <c>status</c> <c>active</c> or
    /// <c>disabled</c>; <c>group</c> a group's name; <c>signedIn</c> <c>7d</c>, <c>30d</c>, <c>90d</c> (within),
    /// <c>older90d</c> (not within, or never) or <c>never</c>; <c>sort</c>; <c>order</c> <c>desc</c>;
    /// <c>start</c>; <c>num</c>, at most 500; <c>category</c> ids, a category matching those under it too. A value it does not know matches as if it were not sent.
    /// </remarks>
    private static MemberQuery MemberQueryOf(IQueryCollection asked)
    {
        static List<string> Many(Microsoft.Extensions.Primitives.StringValues values) =>
            [.. values.SelectMany(v => (v ?? string.Empty).Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))];

        DateTimeOffset now = DateTimeOffset.UtcNow;
        string signedIn = asked["signedIn"].ToString();

        return new MemberQuery(
            Text: asked["q"].ToString(),
            Roles: Many(asked["role"]),
            UserTypes: Many(asked["type"]),
            Disabled: asked["status"].ToString() switch { "active" => false, "disabled" => true, _ => null },
            Group: asked["group"].ToString(),
            SignedInSince: signedIn switch
            {
                "7d" => now.AddDays(-7),
                "30d" => now.AddDays(-30),
                "90d" => now.AddDays(-90),
                _ => null,
            },
            SignedInBefore: signedIn == "older90d" ? now.AddDays(-90) : null,
            NeverSignedIn: signedIn == "never",
            Sort: asked["sort"].ToString() is { Length: > 0 } sort ? sort : "name",
            Descending: string.Equals(asked["order"], "desc", StringComparison.OrdinalIgnoreCase),
            Start: int.TryParse(asked["start"], out int start) ? start : 0,
            Count: int.TryParse(asked["num"], out int count) ? count : 25,
            Categories: [.. Many(asked["category"]).Select(c => Guid.TryParse(c, out Guid id) ? id : Guid.Empty)
                .Where(id => id != Guid.Empty)]);
    }

    /// <summary>Everybody with an account, and what they hold.</summary>
    /// <remarks>
    /// <b><c>admin:manageMembers</c>, and reading is the same privilege as writing here.</b> A
    /// list of accounts is not neutral: it is the shape of an organisation and a target list for
    /// somebody guessing passwords. ADR-018 has no separate *view members* privilege, and
    /// inventing one to make the listing softer would be a privilege whose only purpose is to be
    /// granted by mistake.
    /// </remarks>
    private static async Task ListMembersAsync(
        HttpContext context,
        IMemberDirectory directory,
        IRoleDirectory roles,
        IIdentityProviderStore providers,
        PostgresSecondFactorStore secondFactors,
        CancellationToken cancellation)
    {
        if (!await Authorize.RequireAsync(context, Privilege.AdminManageMembers)
            .ConfigureAwait(false))
        {
            return;
        }

        // <b>A page when one is asked for — 2026-10-17.</b> `num` makes this a search done in the database
        // (`SearchMembersAsync`), filtered, ordered and paged as Portal's Members page is; without it the
        // answer is every member, as it always was, for the callers that need the whole list.
        IQueryCollection asked = context.Request.Query;
        MemberPage? page = null;
        IReadOnlyList<Member> members;

        if (asked.ContainsKey("num"))
        {
            page = await directory.SearchMembersAsync(MemberQueryOf(asked), cancellation).ConfigureAwait(false);
            members = [.. page.Members.Select(l => l.Member)];
        }
        else
        {
            members = await directory.ListMembersAsync(cancellation).ConfigureAwait(false);
        }

        Dictionary<Guid, MemberListing> listed = page is null
            ? []
            : page.Members.ToDictionary(l => l.Member.Id);

        IReadOnlyList<RoleGrant> defined = await roles.ListAsync(cancellation).ConfigureAwait(false);

        // ADR-088/089: who signs in through a provider, and whose role that provider's groups decide.
        IReadOnlyDictionary<Guid, ExternalMember> external = await providers.ExternalMembersAsync(cancellation).ConfigureAwait(false);

        // D-307: who has a second factor on, so the screen offers its removal only where there is one.
        IReadOnlySet<Guid> covered = await secondFactors.EnabledAsync(cancellation).ConfigureAwait(false);

        await Results.Json(new
        {
            members = members.Select(m => new
            {
                m.Name,
                signsInWith = external.TryGetValue(m.Id, out ExternalMember? via) ? via.Provider : null,
                roleManaged = via?.RoleManaged ?? false,
                secondFactor = covered.Contains(m.Id),
                displayName = m.DisplayName,
                m.Roles,
                userType = m.UserType,
                disabled = m.IsDisabled,
                createdAt = m.CreatedAt,

                // Why there is no delete on this surface, said per row rather than in a paragraph
                // somebody has to find.
                ownsServices = m.OwnsServices,

                // Only on a page: the whole list does not read sessions, photos or categories.
                lastSignIn = listed.TryGetValue(m.Id, out MemberListing l) ? l.LastSignIn : null,
                email = l.Email,
                photo = l.PhotoUpdatedAt is { } photoAt
                    ? $"/rest/members/{Uri.EscapeDataString(m.Name)}/photo?v={photoAt.ToUnixTimeMilliseconds()}"
                    : null,
                categories = l.Categories ?? [],
            }),
            total = page?.Total ?? members.Count,
            // <b>Every role, not only the five built-in ones — corrected 2026-08-18.</b> A
            // deployment can define its own roles now (ADR-035), and a picker listing `Roles.All`
            // would offer five choices on a server that has seven.
            roles = defined.Select(r => r.Name),
            userTypes = UserTypes.All,

            // <b>What each role can do, from the store rather than from the compiled table.</b> A
            // console drawing a role picker needs to say what the choice means, and the alternative
            // is a copy of ADR-018 §2a in JavaScript — the copy nobody updates.
            //
            // <b>This read `Roles.PrivilegesOf` until 2026-08-18, and from the moment role grants
            // became editable that was a lie.</b> It happened to agree with the store because
            // nothing had edited a role yet, which is the worst kind of agreement: it survives every
            // test and breaks the first time the feature is used. Found while measuring ADR-035 —
            // the screen reported `user` without a privilege the store had just been given.
            grants = defined.ToDictionary(
                r => r.Name,
                r => r.Privileges.Select(Roles.NameOf).OrderBy(p => p, StringComparer.Ordinal)),
        }).ExecuteAsync(context).ConfigureAwait(false);
    }

    /// <summary>Creates a member with a role and a first password.</summary>
    /// <remarks>
    /// <para>
    /// <b>The endpoint <see href="../../docs/architecture-debt.md">D-56</see> asked for.</b> Until
    /// this existed a deployment had one account for ever, so
    /// <see href="../../docs/adr/ADR-034-server-and-studio.md">ADR-034</see>'s Studio had no
    /// possible occupant and its condition 1 — *no screen appears that its reader cannot use* —
    /// could not be tested, because the test needs somebody without <c>admin:manageServer</c>.
    /// </para>
    /// <para>
    /// <b>The password is issued here, unless the member is invited.</b> Where the organisation sends mail the
    /// member can be mailed a link and choose it themselves (ADR-400 §5.2). Without mail the one-time
    /// password is in the answer, which is why every write on this surface requires HTTPS.
    /// </para>
    /// <para>
    /// <b>The role is required and there is no default.</b> A member created with no role holds
    /// nothing and reads as broken; a member defaulted to <c>publisher</c> is an authorization
    /// decision made by whoever wrote the default. Naming it is one field.
    /// </para>
    /// </remarks>
    internal static async Task CreateMemberAsync(
        HttpContext context,
        MemberRequest request,
        IMemberDirectory directory,
        IRoleDirectory roles,
        IPasswordHasher hasher,
        IIdentityProviderStore providers,
        IAuditLog audit,
        CancellationToken cancellation)
    {
        ArgumentNullException.ThrowIfNull(request);

        if (!await Authorize.RequireAsync(context, Privilege.AdminManageMembers)
            .ConfigureAwait(false))
        {
            return;
        }

        string name = (request.Name ?? "").Trim();

        if (name.Length == 0)
        {
            await Refuse(context, 400, "A member needs a name to sign in with.")
                .ConfigureAwait(false);
            return;
        }

        // <b>No backslash — ADR-204 §5e item 16.</b> `organisation\name` is how a member of another organisation is
        // named, so a name holding one would read as somebody else's.
        if (name.Contains('\\', StringComparison.Ordinal))
        {
            await Refuse(context, 400,
                $"'{name}' cannot be a member's name: a backslash separates an organization from a name, as in "
                + "'atos\\ali@firma.com'.").ConfigureAwait(false);
            return;
        }

        string role = (request.Role ?? "").Trim();

        // <b>Every role the deployment has, not the five this build ships with.</b> The second place
        // this was wrong: `Roles.All` here meant a role a deployment had just defined could not be
        // given to a new member either — so the feature was half-built in two handlers, and they
        // failed differently enough that fixing one looked like fixing it.
        IReadOnlyList<RoleGrant> defined = await roles.ListAsync(cancellation).ConfigureAwait(false);

        if (!defined.Any(r => string.Equals(r.Name, role, StringComparison.Ordinal)))
        {
            await Refuse(
                context, 400,
                $"'{role}' is not a role on this server. It has "
                + $"{string.Join(", ", defined.Select(r => r.Name))}, and one is required: a member "
                + "with none holds nothing, and a default would be an authorization decision made by "
                + "whoever wrote it.").ConfigureAwait(false);
            return;
        }

        // <b>ADR-035 §4g: creating an administrator is the administrator's act too.</b> Not in that
        // section's list, and it follows from it — a role that could create a member and hand them the
        // administrator role would reach it in two calls instead of one, which is the same escalation
        // with an extra step.
        if (string.Equals(role, Roles.Administrator, StringComparison.Ordinal)
            && !await AdministratorOnlyAsync(context, "Creating an administrator")
                .ConfigureAwait(false))
        {
            return;
        }

        string userType = (request.UserType ?? UserTypes.Unrestricted).Trim();

        if (!UserTypes.All.Contains(userType, StringComparer.Ordinal))
        {
            await Refuse(
                context, 400,
                $"'{userType}' is not a user type. They are {string.Join(", ", UserTypes.All)}, and "
                + "a type is a ceiling: it caps whatever the role grants (ADR-018 §3).")
                .ConfigureAwait(false);
            return;
        }

        // <b>ADR-088: an account that signs in through a provider has no password here.</b> It is made ahead of its
        // owner's first sign-in with the name the provider will give, and that sign-in binds it — which is how an
        // operator who turned automatic accounts off lets a person in.
        if (request.Provider is { } providerId)
        {
            if (await providers.FindAsync(providerId, cancellation).ConfigureAwait(false) is not { } provider)
            {
                await Refuse(context, 400, $"There is no sign-in provider {providerId}.").ConfigureAwait(false);
                return;
            }

            // <b>The provider's name for them, given whole — design review 2026-09-24.</b> Defaulting to the
            // account's name made an account that Entra or Okta, which send an e-mail address, never matched.
            if (string.IsNullOrWhiteSpace(request.Username))
            {
                await Refuse(context, 400,
                    $"Give the name {provider.Settings.Name} sends for '{name}' — usually their e-mail or sign-in name "
                    + "there, in full. It is how their first sign-in finds this account.").ConfigureAwait(false);
                return;
            }

            string username = request.Username.Trim();

            Principal? external = await providers.CreateMemberAsync(
                providerId, subject: null, username, name,
                string.IsNullOrWhiteSpace(request.DisplayName) ? null : request.DisplayName.Trim(),
                role, userType, cancellation, numberIfTaken: false).ConfigureAwait(false);

            if (external is null)
            {
                await Refuse(context, 409,
                    $"There is already a member called '{name}', or {provider.Settings.Name} already names an account "
                    + $"'{username}' here.").ConfigureAwait(false);
                return;
            }

            await AuditAsync(
                context, audit, "member.create", name,
                Detail(new { role, userType, provider = provider.Settings.Name, username }),
                succeeded: true, cancellation).ConfigureAwait(false);

            context.Response.StatusCode = StatusCodes.Status201Created;

            await Results.Json(new
            {
                name = external.Name,
                role,
                userType,
                provider = provider.Settings.Name,
                username,
                note = $"'{name}' signs in with {provider.Settings.Name} as {username}. There is no password here to give them.",
            }).ExecuteAsync(context).ConfigureAwait(false);
            return;
        }

        // ADR-400 §5.2: invited by mail, they choose the password themselves. What cannot be mailed is said before the account is made.
        string? email = string.IsNullOrWhiteSpace(request.Email) ? null : request.Email.Trim();
        Notifications.AccountMail account = context.RequestServices.GetRequiredService<Notifications.AccountMail>();

        if (email is not null && !Notifications.MailSettings.IsAddress(email))
        {
            await Refuse(context, 400, "That is not an e-mail address.").ConfigureAwait(false);
            return;
        }

        if (request.Invite && (email is null || !(await account.OffersAsync(cancellation).ConfigureAwait(false)).Ready))
        {
            await Refuse(context, 400, email is null
                ? "An invitation needs the member's e-mail address."
                : "This organization sends no e-mail. Its administrator sets a mail server on Organization > Settings > General.").ConfigureAwait(false);
            return;
        }

        // <b>The server chooses it.</b> Owner rule 2026-08-17: an administrator does not get to
        // pick somebody else's password. It is dirty from the moment it exists — the store sets
        // must_change on every credential it writes — so this is a one-use secret rather than an
        // account password that happens to be known to two people.
        string password = IssuedPassword.Issue();

        Principal? created = await directory.CreateMemberAsync(
            name,
            string.IsNullOrWhiteSpace(request.DisplayName) ? null : request.DisplayName.Trim(),
            hasher.Hash(password),
            role,
            userType,
            cancellation).ConfigureAwait(false);

        if (created is null)
        {
            await Refuse(context, 409, $"There is already a member called '{name}'.")
                .ConfigureAwait(false);
            return;
        }

        string? notInvited = null;

        if (email is not null)
        {
            await context.RequestServices.GetRequiredService<IMemberProfiles>().SetProfileAsync(
                created.Name, new ProfileEdit(created.DisplayName, email, null, "organization"), cancellation).ConfigureAwait(false);

            if (request.Invite && await context.RequestServices.GetRequiredService<Notifications.MailStore>().MemberAsync(created.Name, cancellation).ConfigureAwait(false) is { } member)
            {
                notInvited = await account.SendAsync(member, "invite", cancellation).ConfigureAwait(false);
            }
        }

        // <b>Audited without the password and without a hash of it.</b> An audit row is read by
        // more people than the credential table and lives longer.
        await AuditAsync(
            context, audit, "member.create", name,
            Detail(new { role, userType, invited = request.Invite && notInvited is null }),
            succeeded: true, cancellation).ConfigureAwait(false);

        context.Response.StatusCode = StatusCodes.Status201Created;

        if (request.Invite && notInvited is null)
        {
            // The password that was issued is said to nobody: the link replaces it.
            await Results.Json(new
            {
                name = created.Name,
                role,
                userType,
                invited = true,
                email,
                note = $"An invitation was sent to {email}. Its link works once, for 7 days.",
            }).ExecuteAsync(context).ConfigureAwait(false);
            return;
        }

        await Results.Json(new
        {
            name = created.Name,
            role,
            userType,
            // <b>Returned once, and this is the only time it exists in the clear.</b> It is not
            // stored — only its Argon2id hash is — so an administrator who loses it issues another
            // rather than looking it up.
            password,
            mustChange = true,
            notInvited,
            note = $"Give this password to '{name}'. It works once: the server marks it as needing "
                 + "replacement, so their first act after signing in has to be setting their own — "
                 + "nothing else answers until they do. It is not stored in the clear and is not "
                 + "shown again; if it is lost, issue another.",
        }).ExecuteAsync(context).ConfigureAwait(false);
    }

    /// <summary>Replaces the role a member holds.</summary>
    /// <remarks>
    /// <b>It refuses to remove the last administrator, and that refusal is the whole reason this
    /// is not one <c>update</c>.</b> A server whose only administrator has been demoted cannot be
    /// administered by anybody, and there is no recovery path short of SQL against the platform
    /// store — the same class of unrecoverable state the first-run setup is careful about at the
    /// other end of the account's life.
    /// </remarks>
    internal static async Task SetMemberRoleAsync(
        HttpContext context,
        string name,
        MemberRoleRequest request,
        IMemberDirectory directory,
        IIdentityStore identity,
        IRoleDirectory roles,
        IIdentityProviderStore providers,
        IAuditLog audit,
        CancellationToken cancellation)
    {
        ArgumentNullException.ThrowIfNull(request);
        ArgumentNullException.ThrowIfNull(roles);

        if (!await Authorize.RequireAsync(context, Privilege.AdminManageMembers)
            .ConfigureAwait(false))
        {
            return;
        }

        // <b>ADR-089, by owner decision: a role a group mapping gives is the mapping's.</b> Changed here, it would be
        // put back silently at the member's next sign-in; the refusal says where it is changed instead.
        if ((await directory.ListMembersAsync(cancellation).ConfigureAwait(false))
                .FirstOrDefault(m => string.Equals(m.Name, name, StringComparison.OrdinalIgnoreCase)) is { } target
            && (await providers.ExternalMembersAsync(cancellation).ConfigureAwait(false)).TryGetValue(target.Id, out ExternalMember? external)
            && external.RoleManaged)
        {
            await Refuse(context, 409,
                $"'{name}' gets their role from {external.Provider}'s groups, at each sign-in. Change it there — the "
                + "group they are in, or the mapping on Organization > Settings > Security > Sign-in — or it would be put "
                + "back the next time they sign in.")
                .ConfigureAwait(false);
            return;
        }

        string? role = string.IsNullOrWhiteSpace(request.Role) ? null : request.Role.Trim();

        // <b>Every role the deployment has, not the five this build ships with.</b> This read
        // `Roles.All`, so from the moment ADR-035 let a deployment define a role, it could define one
        // and not assign it — the feature was half-built and the refusal said *"'x' is not a role"*
        // about a role that plainly was. D-74's pattern for the fourth time in one day: a reader of a
        // set that stopped being fixed.
        if (role is not null)
        {
            IReadOnlyList<RoleGrant> defined =
                await roles.ListAsync(cancellation).ConfigureAwait(false);

            if (!defined.Any(r => string.Equals(r.Name, role, StringComparison.Ordinal)))
            {
                await Refuse(context, 400,
                    $"'{role}' is not a role on this server. GET /admin/roles lists them.")
                    .ConfigureAwait(false);
                return;
            }
        }

        // <b>ADR-035 §4g: to or from administrator is the administrator's act.</b> Both directions —
        // granting it is the escalation, and removing it is how somebody would clear the way.
        bool touchesAdministrator =
            string.Equals(role, Roles.Administrator, StringComparison.Ordinal)
            || await HoldsAdministratorAsync(directory, name, cancellation).ConfigureAwait(false);

        if (touchesAdministrator
            && !await AdministratorOnlyAsync(
                context, "Changing a role to or from administrator").ConfigureAwait(false))
        {
            return;
        }

        if (role != Roles.Administrator
            && !await SomebodyElseAdministersAsync(directory, name, cancellation)
                .ConfigureAwait(false))
        {
            await Refuse(
                context, 409,
                $"'{name}' is the only administrator. Taking that role away would leave a server "
                + "nobody can administer, and there is no way back except SQL against the platform "
                + "store. Make somebody else an administrator first.").ConfigureAwait(false);
            return;
        }

        if (role != Roles.Administrator
            && await RefusedAsLastLocalAdministratorAsync(context, name, "Taking that role away", identity, cancellation)
                .ConfigureAwait(false))
        {
            return;
        }

        IReadOnlyList<string>? before =
            await directory.SetRoleAsync(name, role, cancellation).ConfigureAwait(false);

        if (before is null)
        {
            await Refuse(context, 404, $"There is no member called '{name}'.")
                .ConfigureAwait(false);
            return;
        }

        await AuditAsync(
            context, audit, "member.role", name,
            Detail(new { from = before, to = role }),
            succeeded: true, cancellation).ConfigureAwait(false);

        await Results.Json(new
        {
            name,
            from = before,
            to = role,

            // <b>Said because it is not obvious and it is a security answer.</b> Sessions carry a
            // principal, not a privilege set, and the privileges are resolved per request — so a
            // demotion takes effect on the member's next request rather than on their next sign-in.
            note = "Their existing sessions are unaffected as sessions and immediately affected as "
                 + "privileges: what a role grants is resolved on every request, not stamped into "
                 + "the token.",
        }).ExecuteAsync(context).ConfigureAwait(false);
    }

    /// <summary>
    /// Changes the ceiling a member's roles are capped by.
    /// </summary>
    /// <remarks>
    /// <para>
    /// <b>ADR-018's privilege table has always said `admin:manageRoles` grants *roles and user
    /// types*, and until 2026-09-05 only the first half existed.</b> A type was chosen when the
    /// member was created and could not be changed afterwards — by this API, by the console, or
    /// by anything short of SQL. The owner asked how to change one and the honest answer was that
    /// they could not, which is a promise the authorization model made and the surface did not
    /// keep. Found by them looking at the Members screen and reading the column.
    /// </para>
    /// <para>
    /// <b>Separate from the role, because a ceiling is not a grant.</b> §1: what a member may do
    /// is their type's ceiling intersected with what their roles grant. Lowering a type takes
    /// privileges from every role at once and changes no role; the endpoint that sets one must
    /// never quietly move the other, so there are two.
    /// </para>
    /// <para>
    /// <b>The last administrator keeps their ceiling, for the same reason they keep their
    /// role.</b> `admin:*` lives only in the unrestricted ceiling (§3a), so moving the only
    /// administrator to any other type leaves a server nobody can administer — the same lockout
    /// `SetMemberRoleAsync` refuses, arriving by the other door. This is the shape D-46 records:
    /// one rule, two paths to it, and only one of them guarded.
    /// </para>
    /// </remarks>
    /// <param name="context">The request.</param>
    /// <param name="name">The member.</param>
    /// <param name="request">The type they should hold.</param>
    /// <param name="directory">The member store.</param>
    /// <param name="audit">The log.</param>
    /// <param name="cancellation">The caller's.</param>
    /// <returns>The task.</returns>
    private static async Task SetMemberUserTypeAsync(
        HttpContext context,
        string name,
        MemberUserTypeRequest request,
        IMemberDirectory directory,
        IAuditLog audit,
        CancellationToken cancellation)
    {
        ArgumentNullException.ThrowIfNull(request);
        ArgumentNullException.ThrowIfNull(directory);

        if (!await Authorize.RequireAsync(context, Privilege.AdminManageRoles)
                .ConfigureAwait(false))
        {
            return;
        }

        string userType = (request.UserType ?? "").Trim();

        if (!UserTypes.All.Contains(userType, StringComparer.Ordinal))
        {
            await Refuse(
                context, 400,
                $"'{userType}' is not a user type. They are {string.Join(", ", UserTypes.All)}, "
                + "and a type is a ceiling: it caps whatever the role grants (ADR-018 §3).")
                .ConfigureAwait(false);

            return;
        }

        // <b>Only the unrestricted ceiling carries `admin:*`.</b> So this is the same lockout the
        // role endpoint refuses, reached by changing the ceiling instead of the grant.
        if (!string.Equals(userType, UserTypes.Unrestricted, StringComparison.Ordinal)
            && await HoldsAdministratorAsync(directory, name, cancellation).ConfigureAwait(false)
            && !await SomebodyElseAdministersAsync(directory, name, cancellation)
                .ConfigureAwait(false))
        {
            await Refuse(
                context, 409,
                $"'{name}' is the only administrator, and no ceiling except '"
                + $"{UserTypes.Unrestricted}' carries the administrative privileges (ADR-018 §3a). "
                + "Moving them to a narrower user type would leave a server nobody can administer — the "
                + "role would still say administrator and every one of its privileges would do "
                + "nothing. Make somebody else an administrator first.").ConfigureAwait(false);

            return;
        }

        string? before =
            await directory.SetUserTypeAsync(name, userType, cancellation).ConfigureAwait(false);

        if (before is null)
        {
            await Refuse(context, 404, $"There is no member called '{name}'.")
                .ConfigureAwait(false);

            return;
        }

        await AuditAsync(
            context, audit, "member.usertype", name,
            Detail(new { from = before, to = userType }),
            succeeded: true, cancellation).ConfigureAwait(false);

        await Results.Json(new
        {
            name,
            from = before,
            to = userType,

            // <b>The same sentence the role change makes, and for the same reason.</b> Privileges
            // are resolved per request rather than stamped into the token, so a lowered ceiling
            // binds on the member's next request and not on their next sign-in.
            note = "Their existing sessions are unaffected as sessions and immediately affected "
                 + "as privileges: the ceiling is applied on every request, not stamped into the "
                 + "token.",
        }).ExecuteAsync(context).ConfigureAwait(false);
    }

    /// <summary>Whether an administrator other than this member exists.</summary>
    /// <remarks>
    /// Asked of the listing rather than with a count query, because the listing already reports
    /// roles and a second SQL path for the same fact is a second place to get it wrong.
    /// </remarks>
    /// <summary>Whether a named member holds the administrator role.</summary>
    /// <remarks>
    /// <b>From the listing, like its neighbour, and for the same reason.</b> `IIdentityStore` answers
    /// by principal id and every caller here has a name; the member listing is one statement and is
    /// already read on this path to count administrators.
    /// </remarks>
    /// <summary>
    /// The one layer with this name, or null with the refusal already written.
    /// </summary>
    /// <param name="context">The request.</param>
    /// <param name="layers">The catalogue.</param>
    /// <param name="name">The bare layer name from the path.</param>
    /// <param name="cancellation">Cancellation.</param>
    /// <returns>The layer, or null when it is absent or the name names more than one.</returns>
    /// <remarks>
    /// <para>
    /// <b>[D-109](../../docs/architecture-debt.md): a bare layer name is not unique and nothing
    /// said so.</b> `FindAsync` answers `order by s.name limit 1`, so an operator could open the
    /// settings of a layer they were not looking at. One archive publishes fifty-five layers
    /// under names their owner chose, and an Esri estate has `Segment_Boundary` in three of them.
    /// </para>
    /// <para>
    /// <b>409 rather than a guess, and the refusal names the services.</b> The operator knows
    /// which one they meant; the server does not, and the only thing it can usefully do is say
    /// what the choices are and how to express one. `?service=` is that expression, and it is
    /// how the same collision is already resolved everywhere a service is addressed.
    /// </para>
    /// </remarks>
    /// <param name="service">The service to look in, as <c>?service=</c> says it; null reads the request's.</param>
    /// <remarks>
    /// <b><c>internal</c> since 2026-09-08, because ADR-058's field endpoints need the same
    /// lookup.</b> D-109's rule — an ambiguous name is refused rather than resolved by sort
    /// order — is a property of *how this server addresses a layer by name*, not of one
    /// endpoint. A second implementation of it would be a second answer to *which layer did you
    /// mean*, and only one of them would have been tested.
    /// </remarks>
    internal static async Task<PublishedLayer?> OneNamedLayerAsync(
        HttpContext context,
        PostgresLayerCatalog layers,
        string name,
        CancellationToken cancellation,
        string? service = null)
    {
        IReadOnlyList<PublishedLayer> found =
            await layers.NamedAsync(name, cancellation).ConfigureAwait(false);

        string? wanted = service ?? context.Request.Query["service"].FirstOrDefault();

        if (wanted is { Length: > 0 })
        {
            found =
            [
                .. found.Where(l => string.Equals(
                    l.ServiceName, wanted, StringComparison.OrdinalIgnoreCase)
                    || string.Equals(Qualified(l), wanted, StringComparison.OrdinalIgnoreCase)),
            ];
        }

        if (found.Count == 0)
        {
            await Refuse(
                context, 404,
                wanted is { Length: > 0 }
                    ? $"No layer '{name}' in service '{wanted}'."
                    : $"No layer '{name}'.").ConfigureAwait(false);

            return null;
        }

        if (found.Count > 1)
        {
            await Refuse(
                context, 409,
                $"'{name}' is the name of {found.Count} layers, so this request did not say which "
                + "one: "
                + string.Join(", ", found.Select(Qualified))
                + ". Add ?service=<name> to choose.").ConfigureAwait(false);

            return null;
        }

        return found[0];
    }

    /// <summary>A layer's service as an operator would type it.</summary>
    private static string Qualified(PublishedLayer layer) =>
        layer.Folder is { Length: > 0 } folder
            ? folder + "/" + layer.ServiceName
            : layer.ServiceName;

    internal static async Task<bool> HoldsAdministratorAsync(
        IMemberDirectory directory, string name, CancellationToken cancellation) =>
        (await directory.ListMembersAsync(cancellation).ConfigureAwait(false))
            .Any(m => string.Equals(m.Name, name, StringComparison.OrdinalIgnoreCase)
                && m.Roles.Contains(Roles.Administrator, StringComparer.Ordinal));

    /// <summary>Why the last administrator cannot be removed.</summary>
    /// <remarks>
    /// <b>One sentence, two callers.</b> [D-101](../../docs/architecture-debt.md) added a check
    /// before the dispositions run, and the transactional one after them stayed; two spellings of
    /// the same refusal is the recurring debt D-46 names, and here it would mean the same request
    /// explaining itself differently depending on which of the two caught it.
    /// </remarks>
    /// <param name="name">The member.</param>
    /// <returns>The refusal.</returns>
    private static string OnlyAdministrator(string name) =>
        $"'{name}' is the only administrator who can still sign in. A server with no "
        + "administrator cannot be recovered without editing the database by hand, so "
        + "this is refused whichever disposition was asked for. Make another "
        + "administrator first.";

    private static async Task<bool> SomebodyElseAdministersAsync(
        IMemberDirectory directory, string name, CancellationToken cancellation) =>
        (await directory.ListMembersAsync(cancellation).ConfigureAwait(false))
            .Any(m => !string.Equals(m.Name, name, StringComparison.OrdinalIgnoreCase)
                && !m.IsDisabled
                && m.Roles.Contains(Roles.Administrator, StringComparer.Ordinal));

    /// <summary>Disables or re-enables a member.</summary>
    /// <remarks>
    /// <para>
    /// <b>There is no delete, and the listing's <c>ownsServices</c> is why.</b> A member owns
    /// content: removing the row would orphan every service whose owner points at it, and the
    /// sharing evaluator reads that column to decide who may read what. Disabling stops the
    /// sign-in and leaves the ownership standing, which is the reversible half of the same intent.
    /// </para>
    /// <para>
    /// <b>Their sessions are revoked, which disabling alone would not do.</b> A disabled account
    /// with a live session is an account that keeps working until the session expires — the
    /// opposite of what an administrator revoking access believes they have done.
    /// </para>
    /// </remarks>
    internal static async Task SetMemberDisabledAsync(
        HttpContext context,
        string name,
        bool disabled,
        IMemberDirectory directory,
        IIdentityStore identity,
        IAuditLog audit,
        CancellationToken cancellation)
    {
        if (!await Authorize.RequireAsync(context, Privilege.AdminManageMembers)
            .ConfigureAwait(false))
        {
            return;
        }

        if (disabled
            && !await SomebodyElseAdministersAsync(directory, name, cancellation)
                .ConfigureAwait(false))
        {
            await Refuse(
                context, 409,
                $"'{name}' is the only administrator, so disabling them would leave a server "
                + "nobody can administer.").ConfigureAwait(false);
            return;
        }

        if (disabled
            && await RefusedAsLastLocalAdministratorAsync(context, name, "Disabling them", identity, cancellation)
                .ConfigureAwait(false))
        {
            return;
        }

        bool? was = await directory
            .SetDisabledAsync(name, disabled, cancellation).ConfigureAwait(false);

        if (was is null)
        {
            await Refuse(context, 404, $"There is no member called '{name}'.")
                .ConfigureAwait(false);
            return;
        }

        await AuditAsync(
            context, audit, disabled ? "member.disable" : "member.enable", name,
            Detail(new { wasDisabled = was }),
            succeeded: true, cancellation).ConfigureAwait(false);

        await Results.Json(new
        {
            name,
            wasDisabled = was,
            disabled,
            note = disabled
                ? "They cannot sign in, and what they own is untouched — which is why there is no "
                  + "delete here: removing the row would orphan every service that names them as "
                  + "its owner."
                : "They can sign in again with the password they had.",
        }).ExecuteAsync(context).ConfigureAwait(false);
    }

    /// <summary>
    /// What a member owns, so an operator can decide before removing them.
    /// </summary>
    /// <remarks>
    /// <b>A read before a destructive write, the same shape as the empty-service sweep.</b>
    /// ADR-015 §6c puts the judgement with the operator, and a judgement needs the names — *3
    /// services* does not say whether transferring them is right.
    /// </remarks>
    private static async Task GetMemberHoldingsAsync(
        HttpContext context,
        string name,
        IMemberDirectory members,
        CancellationToken cancellation)
    {
        if (!await Authorize.RequireAsync(context, Privilege.AdminManageMembers)
                .ConfigureAwait(false))
        {
            return;
        }

        if (await members.HoldingsOfAsync(name, cancellation).ConfigureAwait(false)
            is not { } holdings)
        {
            await Refuse(context, 404, $"No member '{name}'.").ConfigureAwait(false);
            return;
        }

        await Results.Json(new
        {
            name,
            services = holdings.Services,
            folders = holdings.Folders,
            groups = holdings.Groups,
            webMaps = holdings.WebMaps,
            documents = holdings.Documents,
            recycled = holdings.Recycled,
            owns = holdings.Any,
            note = holdings.Any
                ? $"This member owns {holdings.Explanation}. Removing them needs a decision: "
                    + "transfer these to another member, and nothing stops serving; or delete them for good, "
                    + "which removes the services with their hosted tables and uploaded images, the folders "
                    + "and what waits in their recycle bin, with the account."
                : "This member owns nothing, so removing them takes nothing with it.",

            // <b>Named even at zero.</b> Groups are ADR-018's deferred sharing scope and have no
            // table yet; a caller that reads this field today keeps working on the day they arrive,
            // which is the whole reason the owner asked for them to be in the decision.
            groupsNote = "Groups do not exist yet. When they do, they are a third owned thing and "
                + "both dispositions cover them without a new shape here.",
        }).ExecuteAsync(context).ConfigureAwait(false);
    }

    /// <summary>
    /// Moves everything one member owns to another, without removing anybody.
    /// </summary>
    /// <remarks>
    /// <b>Separate from the removal because it is a separate intent.</b> Somebody changing teams
    /// hands over their content and keeps their account; folding that into the delete would make
    /// the only way to reassign content the destruction of an account.
    /// </remarks>
    private static async Task TransferMemberContentAsync(
        HttpContext context,
        string name,
        TransferRequest request,
        IMemberDirectory members,
        IAuditLog audit,
        CancellationToken cancellation)
    {
        if (!await Authorize.RequireAsync(context, Privilege.AdminManageMembers)
                .ConfigureAwait(false))
        {
            return;
        }

        if (request?.To is not { Length: > 0 } receiver)
        {
            await Refuse(context, 400, "'to' names the member who receives the content.")
                .ConfigureAwait(false);

            return;
        }

        if (string.Equals(name, receiver, StringComparison.OrdinalIgnoreCase))
        {
            await Refuse(context, 400, "A member cannot transfer their content to themselves.")
                .ConfigureAwait(false);

            return;
        }

        if (await members.HoldingsOfAsync(name, cancellation).ConfigureAwait(false) is null)
        {
            await Refuse(context, 404, $"No member '{name}'.").ConfigureAwait(false);
            return;
        }

        if (await members.HoldingsOfAsync(receiver, cancellation).ConfigureAwait(false) is null)
        {
            await Refuse(context, 404, $"No member '{receiver}' to transfer to.")
                .ConfigureAwait(false);

            return;
        }

        int moved = await members.TransferOwnershipAsync(name, receiver, cancellation)
            .ConfigureAwait(false);

        await AuditAsync(
            context, audit, "member.transfer", name,
            Detail(new { to = receiver, moved }), succeeded: true, cancellation)
            .ConfigureAwait(false);

        await Results.Json(new
        {
            from = name,
            to = receiver,
            moved,
            note = moved == 0
                ? $"'{name}' owned nothing, so nothing moved."
                : $"{moved} thing(s) now belong to '{receiver}'. Nothing was unpublished and every "
                    + "URL a client holds still works.",
        }).ExecuteAsync(context).ConfigureAwait(false);
    }

    /// <summary>
    /// Removes a member, disposing of what they own the way the caller said.
    /// </summary>
    /// <remarks>
    /// <para>
    /// <b>ADR-015 §6c.</b> No disposition and nothing owned: removed. No disposition and something
    /// owned: **409 naming what is attached and the two choices** — the server does not pick.
    /// <c>?transferTo=x</c> moves it; <c>?deleteOwned=true</c> takes it along.
    /// </para>
    /// <para>
    /// <b>The delete disposition goes through the recycle bin and empties it at once, not through SQL</b> — owner
    /// decision 2026-10-19: *"sahipsiz nesne olamaz"*. Until then it unpublished the layers and deleted the services, and
    /// measured, that left a hosted layer's table in the datastore and an image service's uploaded files on disk, published
    /// by nothing and owned by nobody. The bin's path is the one that knows what a service takes with it — its hosted
    /// tables, its uploaded images, every row its keys reach — so deleting for good is setting aside and emptying, and
    /// there is one description of a service's belongings rather than two. Tiles are purged here, as the service delete
    /// does (D-46).
    /// </para>
    /// </remarks>
    /// <summary>Studio's Remove member, its collaborators taken from the request — the portal's delete door (ADR-262).</summary>
    internal static Task RemoveMemberRequestAsync(HttpContext context, string name, CancellationToken cancellation)
    {
        IServiceProvider s = context.RequestServices;
        return RemoveMemberAsync(context, name, s.GetRequiredService<IMemberDirectory>(), s.GetRequiredService<IAdminCatalog>(),
            s.GetRequiredService<PostgresLayerCatalog>(), s.GetRequiredService<ICoverageCatalog>(), s.GetRequiredService<ServiceContexts>(),
            s.GetRequiredService<ITileCache>(), s.GetRequiredService<SourceQuiesce>(), s.GetRequiredService<RecycleBinService>(),
            s.GetRequiredService<HostSettings>(), s.GetRequiredService<IAuditLog>(), s.GetRequiredService<IIdentityStore>(),
            s.GetRequiredService<LayerConnections>(), cancellation);
    }

    private static async Task RemoveMemberAsync(
        HttpContext context,
        string name,
        IMemberDirectory members,
        IAdminCatalog catalog,
        PostgresLayerCatalog layers,
        ICoverageCatalog coverages,
        ServiceContexts contexts,
        ITileCache tiles,
        SourceQuiesce quiesce,
        RecycleBinService recycle,
        HostSettings settings,
        IAuditLog audit,
        IIdentityStore identity,
        LayerConnections connections,
        CancellationToken cancellation)
    {
        if (!await Authorize.RequireAsync(context, Privilege.AdminManageMembers)
                .ConfigureAwait(false))
        {
            return;
        }

        RequestPrincipal current = context.Features.Get<RequestPrincipal>()!;

        if (string.Equals(current.Principal.Name, name, StringComparison.OrdinalIgnoreCase))
        {
            await Refuse(
                context, 409,
                "A member cannot remove themselves: the session doing the work would be revoked "
                + "halfway through it. Ask another administrator.").ConfigureAwait(false);

            return;
        }

        bool administers = await HoldsAdministratorAsync(members, name, cancellation)
            .ConfigureAwait(false);

        // <b>ADR-035 §4g: removing an administrator is the administrator's act.</b> Before the
        // last-administrator refusal, because that one is about the *server's* recoverability and
        // this one is about who may reach the role at all — a role granted `admin:manageMembers`
        // could otherwise delete every administrator but one and then take the role for itself.
        if (administers
            && !await AdministratorOnlyAsync(context, "Removing an administrator")
                .ConfigureAwait(false))
        {
            return;
        }

        if (await members.HoldingsOfAsync(name, cancellation).ConfigureAwait(false)
            is not { } holdings)
        {
            await Refuse(context, 404, $"No member '{name}'.").ConfigureAwait(false);
            return;
        }

        /*
          <b>Asked here, before anything is destroyed, and that is the whole of
          [D-101](../../docs/architecture-debt.md).</b> The refusal below is real and
          transactional — `PostgresMemberDirectory.CheckAsync` runs inside the removal's own
          transaction, so a *transfer* that meets it rolls back and moves nothing. The
          `deleteOwned` branch is not transactional and could not be: it unpublishes layers,
          purges tiles and deletes services and folders through the paths that own those side
          effects, each committing as it goes, and only then asks to remove the member. Refused
          at that point, the layers are already gone and the answer is *this was refused
          whichever disposition was asked for*.

          <b>So the same question is asked first, from what the member listing already knows.</b>
          It costs one read of a list this handler has read anyway, and it means no disposition
          runs on a removal that cannot succeed.

          <b>The check below stays, and is not redundant.</b> This one races: another
          administrator can be disabled between here and there. That is what a transaction and a
          row lock are for, and what this is not.
        */
        if (administers
            && !await SomebodyElseAdministersAsync(members, name, cancellation)
                .ConfigureAwait(false))
        {
            await Refuse(context, 409, OnlyAdministrator(name)).ConfigureAwait(false);
            return;
        }

        if (administers
            && await RefusedAsLastLocalAdministratorAsync(context, name, "Removing them", identity, cancellation)
                .ConfigureAwait(false))
        {
            return;
        }

        string? transferTo = context.Request.Query["transferTo"].FirstOrDefault();

        bool deleteOwned = string.Equals(
            context.Request.Query["deleteOwned"].FirstOrDefault(),
            "true",
            StringComparison.OrdinalIgnoreCase);

        if (holdings.Any && transferTo is not { Length: > 0 } && !deleteOwned)
        {
            await Refuse(
                context, 409,
                $"'{name}' owns {holdings.Explanation}, so this request did not say enough to be "
                + "carried out. Either transfer it — DELETE with ?transferTo=<member>, and nothing "
                + "stops serving — or delete it for good, with ?deleteOwned=true, which removes the "
                + "services with their hosted tables and uploaded images, the folders, and what waits "
                + "in their recycle bin.").ConfigureAwait(false);

            return;
        }

        MemberRemoval outcome;
        int unpublished = 0;
        List<string> uncheckedLayers = [];

        // D-407: their web maps go with them by SQL, and a map's areas and packages by cascade as rows. What each package
        // stood for - a registered replica and a file - is read now and put away once the removal has gone through. A
        // transfer moves the maps, so there is nothing to put away.
        IReadOnlyList<MapAreaPackage> theirPackages = transferTo is { Length: > 0 }
            ? []
            : context.RequestServices.GetService<IMapAreaStore>() is { } areaStore
                ? await areaStore.PackagesOfOwnerAsync(name, cancellation).ConfigureAwait(false)
                : [];

        if (transferTo is { Length: > 0 } receiver)
        {
            if (string.Equals(name, receiver, StringComparison.OrdinalIgnoreCase))
            {
                await Refuse(context, 400, "A member cannot transfer their content to themselves.")
                    .ConfigureAwait(false);

                return;
            }

            outcome = await members.TransferAndRemoveAsync(name, receiver, cancellation)
                .ConfigureAwait(false);
        }
        else if (deleteOwned && holdings.Any)
        {
            IReadOnlyList<PublishedLayer> all = await layers.ListAsync(cancellation).ConfigureAwait(false);
            IReadOnlyList<PublishedService> services = await layers.ListServicesAsync(cancellation).ConfigureAwait(false);
            HashSet<string> theirs = new(holdings.Services, StringComparer.Ordinal);

            static string Qualified(PublishedService s) => string.IsNullOrEmpty(s.Folder) ? s.Name : $"{s.Folder}/{s.Name}";

            // <b>Asked before anything goes.</b> A view another member owns reads one of these through PostgreSQL, and a
            // hosted table on a quiesced database cannot be moved; either found halfway would leave half a removal.
            foreach (PublishedService source in services.Where(s => s.HasViews && theirs.Contains(Qualified(s))))
            {
                string[] others = [.. services
                    .Where(v => v.Reads(source.Id) && !theirs.Contains(Qualified(v))).Select(v => $"'{Qualified(v)}'")];

                if (others.Length > 0)
                {
                    await Refuse(context, 409,
                        $"'{Qualified(source)}' has views other members own ({string.Join(", ", others)}). Delete or transfer "
                        + "those first; nothing was removed.").ConfigureAwait(false);
                    return;
                }
            }

            foreach (PublishedLayer held in all.Where(l => l.Definition.IsHosted
                && services.Any(s => s.Id == l.ServiceId && theirs.Contains(Qualified(s)))))
            {
                if (quiesce.Holding(held.ConnectionString) is { } outOfService)
                {
                    throw new SourceQuiescedException(SourceQuiesce.Says(outOfService), outOfService.Until);
                }
            }

            // ADR-207, as a service's own delete asks it (D-309): these services are emptied from the recycle bin in this
            // request, so a history trigger left on a registered table would record to nobody from now on.
            if (await RegisteredKeepsRefusalAsync(
                    context, connections,
                    all.Where(l => services.Any(s => s.Id == l.ServiceId && theirs.Contains(Qualified(s)))),
                    layer => $"Layer '{layer.Definition.Name}' of '{name}'",
                    $"removed and '{name}' was kept", uncheckedLayers, cancellation)
                .ConfigureAwait(false))
            {
                return;
            }

            Guid by = current.Principal.Id;

            // Views before their sources: a source's restricting key holds while a view of it is there.
            foreach (string qualified in holdings.Services
                .OrderBy(q => services.FirstOrDefault(s => Qualified(s) == q)?.ViewOf is null ? 1 : 0))
            {
                (string? folder, string bare) = SplitQualified(qualified);
                (Guid? entry, string? refused) = (null, null);

                if (await coverages.FindAsync(folder, bare, cancellation).ConfigureAwait(false) is { } coverage)
                {
                    List<string> files = CoverageAdminEndpoints.Uploaded(settings, coverage.Path)
                        ? CoverageAdminEndpoints.UploadedFilesOf(coverage.Path)
                        : [];
                    (entry, refused) = await recycle.RecycleCoverageAsync(
                        coverage.ServiceId, qualified, coverage.Owner, by, files, cancellation).ConfigureAwait(false);
                }
                else if (services.FirstOrDefault(s => Qualified(s) == qualified) is { } service)
                {
                    (entry, refused) = await recycle.RecycleServiceAsync(
                        service.Id, qualified, service.Owner, by, TablesOnlyItHolds(all, service.Id, service.ViewOf is not null),
                        cancellation).ConfigureAwait(false);

                    foreach (PublishedLayer held in all.Where(l => l.ServiceId == service.Id && entry is not null))
                    {
                        contexts.Forget(held);
                        tiles.Purge(held.Id);
                        unpublished++;
                    }
                }
                else
                {
                    // A service of a kind neither catalogue lists has no tables or files of its own: its rows are all.
                    await catalog.DeleteServiceAsync(bare, folder, cancellation).ConfigureAwait(false);
                    continue;
                }

                if (entry is null)
                {
                    await Refuse(context, 409,
                        $"'{qualified}' could not be deleted, so '{name}' was kept: {refused} Any service listed before it "
                        + "in the member's holdings is already gone.").ConfigureAwait(false);
                    return;
                }

                await EmptyFromRecycleBinAsync(recycle, entry.Value, cancellation).ConfigureAwait(false);
            }

            // And what was already waiting in their bin: nobody would be left who may restore it.
            foreach (Guid waiting in holdings.RecycledEntries ?? [])
            {
                await EmptyFromRecycleBinAsync(recycle, waiting, cancellation).ConfigureAwait(false);
            }

            foreach (string folder in holdings.Folders)
            {
                await catalog.DeleteFolderAsync(folder, cancellation).ConfigureAwait(false);
            }

            outcome = await members.RemoveAsync(name, cancellation).ConfigureAwait(false);
        }
        else
        {
            outcome = await members.RemoveAsync(name, cancellation).ConfigureAwait(false);
        }

        if (outcome != MemberRemoval.Removed)
        {
            (int code, string why) = outcome switch
            {
                MemberRemoval.Absent => (404, $"No member '{name}'."),

                MemberRemoval.LastAdministrator => (409, OnlyAdministrator(name)),

                MemberRemoval.TargetAbsent => (
                    404, $"There is no member '{transferTo}' to transfer to. Nothing was changed."),

                MemberRemoval.TargetDisabled => (
                    409,
                    $"'{transferTo}' is disabled, so nobody could administer what was moved to "
                    + "them. Enable them first, or choose another member. Nothing was changed."),

                _ => (
                    409,
                    $"'{name}' still owns something, so the account was kept rather than left "
                    + "pointing at nothing. This is a fault in the removal itself — see D-66."),
            };

            await Refuse(context, code, why).ConfigureAwait(false);
            return;
        }

        if (theirPackages.Count > 0)
        {
            await MapAreaPackaging.DiscardAsync(context.RequestServices, theirPackages, CancellationToken.None).ConfigureAwait(false);
        }

        await AuditAsync(
            context, audit, "member.remove", name,
            Detail(new
            {
                transferredTo = transferTo,
                deletedOwned = deleteOwned,
                services = holdings.Services.Count,
                folders = holdings.Folders.Count,
                webMaps = holdings.WebMaps,
                documents = holdings.Documents,
                recycled = holdings.Recycled,
                unpublished,
                @unchecked = uncheckedLayers,
            }),
            succeeded: true, cancellation).ConfigureAwait(false);

        await Results.Json(new
        {
            removed = name,
            transferredTo = transferTo,
            unpublished,
            note = transferTo is { Length: > 0 }
                ? $"'{name}' is gone and everything they owned belongs to '{transferTo}'. Nothing "
                    + "was unpublished."
                : holdings.Any
                    ? $"'{name}' is gone, with {unpublished} layer(s) unpublished and "
                        + $"{holdings.Services.Count} service(s), {holdings.Folders.Count} "
                        + $"folder(s), {holdings.WebMaps} web map(s), {holdings.Documents} document(s) and "
                        + $"{holdings.Recycled} recycle bin item(s) removed for good."
                    : $"'{name}' is gone. They owned nothing.",
        }).ExecuteAsync(context).ConfigureAwait(false);
    }

    /// <summary>
    /// The hosted tables a service alone publishes — what deleting it takes from the datastore. A table another service
    /// still publishes stays where it is: that service still reads it.
    /// </summary>
    private static List<(string Table, bool View)> TablesOnlyItHolds(IReadOnlyList<PublishedLayer> all, Guid serviceId, bool isView) =>
        [.. all
            .Where(l => l.ServiceId == serviceId && l.Definition.IsHosted && !all.Any(other => other.ServiceId != serviceId
                && string.Equals(other.Definition.SchemaName, l.Definition.SchemaName, StringComparison.Ordinal)
                && string.Equals(other.Definition.TableName, l.Definition.TableName, StringComparison.Ordinal)
                && string.Equals(other.ConnectionString, l.ConnectionString, StringComparison.Ordinal)))
            .Select(l => (l.Definition.TableName, isView))
            .Distinct()];

    /// <summary>Empties one entry from the recycle bin for good, if it is still there.</summary>
    private static async Task EmptyFromRecycleBinAsync(RecycleBinService recycle, Guid entry, CancellationToken cancellation)
    {
        if (await recycle.Bin.FindAsync(entry, cancellation).ConfigureAwait(false) is { } waiting)
        {
            await recycle.PurgeAsync(waiting, cancellation).ConfigureAwait(false);
        }
    }

    /// <summary>Splits a qualified service name into its folder and its name.</summary>
    private static (string? Folder, string Name) SplitQualified(string qualified)
    {
        int slash = qualified.LastIndexOf('/');

        return slash < 0
            ? (null, qualified)
            : (qualified[..slash], qualified[(slash + 1)..]);
    }

    /// <summary>Sets a member's password without knowing the old one.</summary>
    /// <remarks>
    /// <b>A stronger act than it looks, and separate from the self-service change for that
    /// reason.</b> <c>PUT /rest/auth/password</c> requires the current password; this cannot,
    /// because an administrator resetting a forgotten one does not know it. So it hands somebody a
    /// working credential for an account that owns content, and it is audited under its own name.
    /// </remarks>
    private static async Task SetMemberPasswordAsync(
        HttpContext context,
        string name,
        IMemberDirectory directory,
        IPasswordHasher hasher,
        IIdentityProviderStore providers,
        IAuditLog audit,
        CancellationToken cancellation)
    {
        if (!await Authorize.RequireAsync(context, Privilege.AdminManageMembers)
            .ConfigureAwait(false))
        {
            return;
        }

        // <b>ADR-089: an account a provider signs in has no password here, and is not given one</b> — design review
        // 2026-09-24. A password here is checked first, so one issued would cut the account off from its directory:
        // disabling it there, changing its password there or taking it out of a group would stop mattering.
        if ((await directory.ListMembersAsync(cancellation).ConfigureAwait(false))
                .FirstOrDefault(m => string.Equals(m.Name, name, StringComparison.OrdinalIgnoreCase)) is { } signsInElsewhere
            && (await providers.ExternalMembersAsync(cancellation).ConfigureAwait(false))
                .TryGetValue(signsInElsewhere.Id, out ExternalMember? via))
        {
            await Refuse(context, 409,
                $"'{name}' signs in with {via.Provider}, which keeps their password. A password here would be checked "
                + $"instead of {via.Provider}'s, and cut them off from it.").ConfigureAwait(false);
            return;
        }

        // <b>ADR-035 §4g: resetting an administrator's password is the administrator's act.</b> It is
        // the quietest of the three — no role changes, nothing deleted — and it is the one that hands
        // somebody an administrator's session outright, because the issued password comes back in the
        // response.
        if (await HoldsAdministratorAsync(directory, name, cancellation).ConfigureAwait(false)
            && !await AdministratorOnlyAsync(
                context, "Resetting an administrator's password").ConfigureAwait(false))
        {
            return;
        }

        // Issued, not accepted — see CreateMemberAsync. There is no body on this request at all,
        // which is the clearest statement available that the caller does not choose it.
        string password = IssuedPassword.Issue();

        if (!await directory.SetPasswordAsync(name, hasher.Hash(password), cancellation)
            .ConfigureAwait(false))
        {
            await Refuse(context, 404, $"There is no member called '{name}'.")
                .ConfigureAwait(false);
            return;
        }

        await AuditAsync(
            context, audit, "member.password", name, Detail(new { reset = true }),
            succeeded: true, cancellation).ConfigureAwait(false);

        await Results.Json(new
        {
            name,
            password,
            mustChange = true,

            // <b>Two facts an administrator would otherwise assume, one of them wrongly.</b> Their
            // old sessions keep working, because a session is not a credential; and the new
            // password reaches nothing but its own replacement, so *keeps working* does not mean
            // *keeps working with this*.
            note = $"Give this password to '{name}'. It needs replacing on first use, so it will "
                 + "not do anything except set their own. Their existing sessions are untouched — a "
                 + "session is not a credential, and revoking them is a separate act.",
        }).ExecuteAsync(context).ConfigureAwait(false);
    }

    /// <summary>What one operation on a service with no layers may spend.</summary>
    /// <remarks>
    /// <b>Reports the effective value and the default beside it.</b> An administrator looking at
    /// this needs to know three things and they are three different facts: what is stored (null
    /// means nobody has said), what the server would use if nothing were stored, and therefore what
    /// is in force right now. Reporting only the last of those is how a screen ends up unable to
    /// tell *set to ten* from *defaulting to ten*, which is the state the three-way rule exists to
    /// keep visible.
    /// </remarks>
    private static async Task GetSystemLimitsAsync(
        HttpContext context,
        string name,
        string? folder,
        PostgresSystemServices services,
        IGeometryEngine engine,
        HostSettings settings,
        CancellationToken cancellation)
    {
        if (!await Authorize.RequireAsync(context, Privilege.AdminManageServer)
            .ConfigureAwait(false))
        {
            return;
        }

        SystemService? found = await SystemServiceAsync(services, name, folder, cancellation)
            .ConfigureAwait(false);

        if (found is not { } service)
        {
            await Refuse(context, 404, $"No system service '{name}'.").ConfigureAwait(false);
            return;
        }

        GeometryWorkerPool? pool = engine as GeometryWorkerPool;

        double defaultDeadline =
            (pool?.EnforcedDeadline ?? GeometryWorkerPool.Deadline).TotalSeconds;

        long defaultPreflight =
            pool?.EnforcedPreflightPairs ?? GeometryWorkerPool.MaximumCandidatePairs;

        double defaultWait = (pool?.EnforcedWait ?? GeometryWorkerPool.Deadline).TotalSeconds;

        // <b>Read from the pool rather than from the setting, because the request path may have
        // pushed a stored value into it.</b> Reporting the configured number while the pool holds
        // another would be the fault this endpoint exists to remove, one field along.
        double defaultIdle =
            (pool?.IdleBudget ?? GeometryWorkerPool.DefaultIdleBudget).TotalSeconds;

        await Results.Json(new
        {
            name = service.Name,
            kind = service.Kind,

            // What is stored: null means nobody has said.
            deadlineSeconds = service.DeadlineSeconds,
            preflightPairs = service.PreflightPairs,
            waitSeconds = service.WaitSeconds,
            idleSeconds = service.IdleSeconds,

            // What the server would use if nothing were stored — from configuration, not from a
            // constant, so this answer moves when Graticula:OverlayDeadlineSeconds does.
            defaultDeadlineSeconds = defaultDeadline,
            defaultPreflightPairs = defaultPreflight,
            defaultWaitSeconds = defaultWait,
            defaultIdleSeconds = defaultIdle,

            // And therefore what is in force, so a caller does not have to do the arithmetic and
            // get it subtly different from the request path.
            effectiveDeadlineSeconds = service.DeadlineSeconds ?? defaultDeadline,
            effectivePreflightPairs = service.PreflightPairs ?? defaultPreflight,
            effectiveWaitSeconds = service.WaitSeconds ?? defaultWait,
            effectiveIdleSeconds = service.IdleSeconds ?? defaultIdle,

            // <b>Two bounds that are not settings, said here rather than left to be discovered
            // by an administrator who assumed this endpoint covered everything.</b>
            maximumVertices = GeometryServerEndpoints.MaximumVertices,
            workers = settings.OverlayWorkers,
            note = "maximumVertices is fixed: every operation on this surface is one pass over "
                 + "the coordinates, so input size bounds the work exactly and a cap is the right "
                 + "mechanism rather than a preference. The 1 GB worker heap ceiling is fixed for "
                 + "the same reason — total exposure is `workers` times that ceiling. `workers` is "
                 + "one number rather than a minimum and a maximum, so this pool does not grow or "
                 + "shrink: elastic pooling needs a concrete problem before it earns the machinery "
                 + "(§82). The four budgets above are per service; `workers` is per server, from "
                 + "Graticula:OverlayWorkers. ADR-022 §3.",
        }).ExecuteAsync(context).ConfigureAwait(false);
    }

    /// <summary>Sets what one operation on a service with no layers may spend.</summary>
    /// <remarks>
    /// <para>
    /// <b>Null clears, which is not the same as omitting.</b> An administrator who wants the
    /// server's default back says <c>null</c> and gets it, rather than looking the default up and
    /// typing a copy that stops tracking it. The three-way rule, the same one a layer's cache TTL
    /// follows.
    /// </para>
    /// <para>
    /// <b>Refused rather than clamped.</b> A deadline of zero, or of a day, is a mistake worth
    /// saying out loud: silently clamping it would leave an administrator believing a number the
    /// server is not using, which is the exact fault this endpoint was written to remove.
    /// </para>
    /// </remarks>
    private static async Task SetSystemLimitsAsync(
        HttpContext context,
        string name,
        string? folder,
        SystemLimitsRequest request,
        PostgresSystemServices services,
        IAuditLog audit,
        CancellationToken cancellation)
    {
        ArgumentNullException.ThrowIfNull(request);

        if (!await Authorize.RequireAsync(context, Privilege.AdminManageServer)
            .ConfigureAwait(false))
        {
            return;
        }

        if (request.DeadlineSeconds is { } seconds && (seconds < 1 || seconds > 3600))
        {
            await Refuse(
                context, 400,
                $"A deadline of {seconds} seconds is outside 1..3600. Zero would refuse every "
                + "request and an hour is longer than any client will wait — if the intent is no "
                + "deadline at all, there is no such setting, because the deadline is what keeps "
                + "an adversarial input from taking the host down (ADR-022 §2b).")
                .ConfigureAwait(false);
            return;
        }

        if (request.PreflightPairs is { } pairs && pairs < 0)
        {
            await Refuse(
                context, 400,
                "A negative pre-flight threshold has no meaning. Zero is how the pre-flight is "
                + "turned off, and null restores the server's default.").ConfigureAwait(false);
            return;
        }

        if (request.WaitSeconds is { } waiting && (waiting < 1 || waiting > 3600))
        {
            await Refuse(
                context, 400,
                $"A queue wait of {waiting} seconds is outside 1..3600. This is how long a request "
                + "may wait for a free worker, which is a different budget from how long the work "
                + "itself may take — zero would refuse every request that arrives while the pool "
                + "is busy.").ConfigureAwait(false);
            return;
        }

        if (request.IdleSeconds is { } idle && (idle < 0 || idle > 86_400))
        {
            await Refuse(
                context, 400,
                $"An idle budget of {idle} seconds is outside 0..86400. Zero is meaningful here — "
                + "it keeps worker processes for ever, which is what this server did before the "
                + "budget existed — and a day is longer than any deployment gains from.")
                .ConfigureAwait(false);
            return;
        }

        if (!await services
            .SetBoundsAsync(
                name,
                request.DeadlineSeconds,
                request.PreflightPairs,
                request.WaitSeconds,
                request.IdleSeconds,
                cancellation)
            .ConfigureAwait(false))
        {
            await Refuse(context, 404, $"No system service '{name}'.").ConfigureAwait(false);
            return;
        }

        await AuditAsync(
            context, audit, "service.limits", name,
            Detail(new
            {
                deadlineSeconds = request.DeadlineSeconds,
                preflightPairs = request.PreflightPairs,
            }),
            succeeded: true, cancellation).ConfigureAwait(false);

        await Results.Json(new
        {
            name,
            deadlineSeconds = request.DeadlineSeconds,
            preflightPairs = request.PreflightPairs,
            waitSeconds = request.WaitSeconds,
            idleSeconds = request.IdleSeconds,
            note = request.DeadlineSeconds is null
                ? "Back to the configured defaults. They apply from the next operation — the "
                  + "per-request budgets are read per request and the idle budget on the reaper's "
                  + "next sweep, so nothing has to be restarted."
                : $"Operations on this service are cut off after {request.DeadlineSeconds} "
                  + "seconds and queue for at most "
                  + (request.WaitSeconds is { } w ? $"{w} seconds" : "the default")
                  + ", starting with the next one. Nothing is restarted.",
        }).ExecuteAsync(context).ConfigureAwait(false);
    }

    /// <summary>
    /// Starts or stops a service that has no layers.
    /// </summary>
    /// <remarks>
    /// <para>
    /// <b>Added because it was missing and the console was pretending otherwise.</b> The owner,
    /// 2026-08-17: *"geometry server'in, startı stop'u, timeout'u vs si yok mu?"* The row showed
    /// a <c>started</c> pill that was a literal in the markup — the server had no status to
    /// report, so the console reported one anyway.
    /// </para>
    /// <para>
    /// <b>Separate from the layer route, and the reason is D-57.</b> That defect was a setter
    /// addressed by one thing writing another's column. A system service is a different table
    /// with no layers in it, so it gets its own setter over its own row rather than a shared
    /// one that has to decide which table it meant.
    /// </para>
    /// <para>
    /// <b>503 when stopped, not 404.</b> A stopped service exists and has been turned off, which
    /// is a different fact from *no such service*, and an operator reading a client's logs needs
    /// to be able to tell them apart. The sharing refusal stays 404, because there the
    /// indistinguishability is the point.
    /// </para>
    /// </remarks>
    private static async Task SetSystemStatusAsync(
        HttpContext context,
        string name,
        string? folder,
        ServiceStatus status,
        PostgresSystemServices services,
        IAuditLog audit,
        CancellationToken cancellation)
    {
        if (!await Authorize.RequireAsync(context, Privilege.AdminManageServer)
            .ConfigureAwait(false))
        {
            return;
        }

        // <b>D-39: the folder is what says which service this is.</b> Asked for before the write,
        // because `SetStatusAsync` matches on the name alone and would start the geometry server
        // for a caller who meant a published service that happens to share its name.
        if (await SystemServiceAsync(services, name, folder, cancellation).ConfigureAwait(false)
            is null)
        {
            await Refuse(context, 404, $"No system service '{name}'.").ConfigureAwait(false);
            return;
        }

        ServiceStatus? previous = await services
            .SetStatusAsync(name, status, cancellation).ConfigureAwait(false);

        if (previous is null)
        {
            await Refuse(context, 404, $"No system service '{name}'.").ConfigureAwait(false);
            return;
        }

        await AuditAsync(
            context, audit,
            status == ServiceStatus.Started ? "service.start" : "service.stop", name,
            Detail(new { from = Wire(previous.Value), to = Wire(status) }),
            succeeded: true, cancellation).ConfigureAwait(false);

        await Results.Json(new
        {
            name,
            from = Wire(previous.Value),
            to = Wire(status),
            note = status == ServiceStatus.Stopped
                ? "Every operation on this service now answers 503. Its sharing is unchanged, so "
                  + "starting it restores exactly the audience it had."
                : "The service is answering again.",
        }).ExecuteAsync(context).ConfigureAwait(false);
    }

    /// <summary>
    /// Starts or stops a service (ADR-020 §3).
    /// </summary>
    /// <remarks>
    /// <para>
    /// <b><c>admin:manageServer</c>, not the publisher privilege.</b> Publishing
    /// is a content act; stopping a running service is an operational one that
    /// affects every consumer of it, including people the publisher has never
    /// met.
    /// </para>
    /// <para>
    /// <b>The path names a layer and the effect is the service's</b>, which is worth saying
    /// out loud because getting it wrong shipped. Status moved onto the service in migration
    /// 11 — a container is started or stopped, not a member — but this route was already
    /// layer-scoped and stayed. Until 2026-08-17 the setter behind it wrote <c>layer.status</c>
    /// to match the path, and every reader took <c>service.status</c>, so a stop answered 200
    /// and changed nothing at all
    /// (<see href="../../docs/architecture-debt.md">D-57</see>). Stopping any member stops
    /// the service; the note in the answer says *service* for that reason.
    /// </para>
    /// </remarks>
    private static async Task SetStatusAsync(
        HttpContext context,
        string name,
        ServiceStatus status,
        IAdminCatalog catalog,
        PostgresLayerCatalog layers,
        IAuditLog audit,
        CancellationToken cancellation)
    {
        if (!await Authorize.RequireAsync(context, Privilege.AdminManageServer)
            .ConfigureAwait(false))
        {
            return;
        }

        // <b>One layer, the way every other `/admin/layers/{name}/…` route resolves one — D-276.</b>
        // This was the one that did not: it wrote by name, so stopping `roads` stopped every service
        // holding a layer called `roads`, and the answer named one. An ambiguous name is now a 409
        // listing the services and `?service=` chooses, which is D-109's rule.
        if (await OneNamedLayerAsync(context, layers, name, cancellation).ConfigureAwait(false)
            is not { } layer)
        {
            return;
        }

        ServiceStatus? previous =
            await catalog.SetStatusAsync(layer.Id, status, cancellation).ConfigureAwait(false);

        if (previous is null)
        {
            await Refuse(context, 404, $"No layer '{name}'.").ConfigureAwait(false);
            return;
        }

        await AuditAsync(
            context, audit, status == ServiceStatus.Started ? "layer.start" : "layer.stop", name,
            Detail(new { from = Wire(previous.Value), to = Wire(status) }),
            succeeded: true, cancellation).ConfigureAwait(false);

        await Results.Json(new
        {
            name,
            from = Wire(previous.Value),
            to = Wire(status),

            // Said because it is the question an operator asks next, and the
            // answer is not obvious: stopping does not change who the service is
            // shared with, so starting it again restores exactly what it was.
            note = status == ServiceStatus.Stopped
                ? "Requests for this service now answer 503. Its sharing is unchanged, so starting "
                  + "it restores exactly the audience it had."
                : "The service is serving again.",
        }).ExecuteAsync(context).ConfigureAwait(false);
    }

    /// <summary>
    /// Why a registered layer is not removed while its database does not answer: whether a history trigger this server made
    /// is still on its table cannot be read, and ADR-207 removes nothing that would leave one recording to nobody. Found
    /// 2026-10-21, when a layer of a stopped Oracle answered its delete with 500.
    /// </summary>
    private static string Unchecked(string what, System.Data.Common.DbException silent) =>
        $"{what} is served from a database that did not answer ({silent.Message.Split('\n')[0].Trim()}), so whether it keeps "
        + "a history this server made for it cannot be checked, and it is not removed without that (ADR-207). Remove it once "
        + "the database answers again — or, if it is gone for good, repeat the request with unchecked=true, and anything "
        + "this server made there stays there (D-312). Nothing was deleted.";

    /// <summary>
    /// Whether the caller said a registered layer's database is gone for good, so its removal may go without the ADR-207
    /// check — D-312. It skips only a check that could not be made: a database that answers is still asked, and a history
    /// or attachments it reports still refuse.
    /// </summary>
    private static bool UncheckedAsked(HttpContext context) =>
        string.Equals(context.Request.Query["unchecked"].FirstOrDefault(), "true", StringComparison.OrdinalIgnoreCase);

    /// <summary>
    /// Asks ADR-207's question of each registered layer about to go and answers the request for the first that keeps
    /// something, or whose database does not answer. True when the request has been answered.
    /// </summary>
    /// <remarks>
    /// <para>
    /// <b>One question for every way a registered layer leaves</b> — a layer's unpublish, its service's delete, and a
    /// member removed with their content. The last asked nothing until D-309: it set the services aside and emptied them
    /// from the recycle bin in the same request, so a history trigger went on recording to a table nothing read.
    /// </para>
    /// <para>
    /// <b>With <c>unchecked=true</c> a database that does not answer is passed over (D-312)</b> and the layer's name added
    /// to <paramref name="uncheckedLayers"/>, for the audit record. Not attachments kept in the datastore: those are this
    /// server's own tables, still reachable, and switching them off removes them, so they are not left behind for a
    /// reason that does not apply to them.
    /// </para>
    /// </remarks>
    internal static async Task<bool> RegisteredKeepsRefusalAsync(
        HttpContext context, LayerConnections connections, IEnumerable<PublishedLayer> going,
        Func<PublishedLayer, string> named, string nothing, List<string> uncheckedLayers, CancellationToken cancellation)
    {
        bool skip = UncheckedAsked(context);

        foreach (PublishedLayer layer in going.Where(l => !l.Definition.IsHosted))
        {
            string? kept;

            try
            {
                kept = await KeptForRegisteredAsync(connections, layer, cancellation).ConfigureAwait(false);
            }
            catch (System.Data.Common.DbException silent)
            {
                if (!skip)
                {
                    await Refuse(context, 503, Unchecked(named(layer), silent)).ConfigureAwait(false);
                    return true;
                }

                if (string.Equals(layer.AttachmentsIn, AttachmentPlaces.Datastore, StringComparison.Ordinal))
                {
                    kept = "attachments in Graticula's datastore";
                }
                else
                {
                    uncheckedLayers.Add(named(layer));
                    continue;
                }
            }

            if (kept is not null)
            {
                string at = layer.Definition.Name;

                await Refuse(context, 409,
                    $"{named(layer)} keeps {kept}, which this server made for it. Switch "
                    + $"{(kept.Contains(" and ", StringComparison.Ordinal) ? "them" : "it")} off first — POST "
                    + $"/admin/layers/{at}/attachments with {{\"in\": null}}, POST /admin/layers/{at}/history with "
                    + $"{{\"enabled\": false}} — (ADR-207); nothing was {nothing}.").ConfigureAwait(false);
                return true;
            }
        }

        return false;
    }

    /// <summary>What this server made for a registered layer and keeps — attachments, a history — or null for nothing.</summary>
    private static async Task<string?> KeptForRegisteredAsync(
        LayerConnections connections, PublishedLayer layer, CancellationToken cancellation)
    {
        bool attachments = layer.AttachmentsIn is not null;
        bool history = false;

        if ((Graticula.Platform.Admin.GeoParquetLocator.KindOf(layer.ConnectionString) == DataSourceKinds.PostGis
                || Graticula.Platform.Admin.SqlLocators.Is(layer.ConnectionString))
            && layer.Definition.IntegerIdentityColumn is not null)
        {
            history = await connections.HistoryFor(layer).IsOnAsync(cancellation).ConfigureAwait(false);
        }

        return (attachments, history) switch
        {
            (true, true) => "attachments and a history",
            (true, false) => "attachments",
            (false, true) => "a history",
            _ => null,
        };
    }

    private static async Task UnpublishAsync(
        HttpContext context,
        string name,
        IAdminCatalog catalog,
        PostgresLayerCatalog layers,
        ServiceContexts contexts,
        ITileCache tiles,
        IAuditLog audit,
        LayerConnections connections,
        CancellationToken cancellation)
    {
        // <b>Read before the delete, and now it decides the delete.</b> D-109: this used to
        // read one layer for the cache key and then delete by name — which, with two layers of
        // one name, removed both and purged the tiles of one. The read is the same read; what
        // changed is that the delete takes its id, and that an ambiguous name is refused here
        // rather than resolved by whichever service sorts first.
        if (await OneNamedLayerAsync(context, layers, name, cancellation).ConfigureAwait(false)
            is not { } going)
        {
            return;
        }

        // The layer's service decides, as it does for the service's own delete (ADR-102 condition 2).
        if (!await ManagesServiceAsync(context, layers, going.Folder, going.ServiceName, "remove a layer from", cancellation)
                .ConfigureAwait(false)
            || !await NotProtectedAsync(context, catalog, going.ServiceName, going.Folder, cancellation).ConfigureAwait(false))
        {
            return;
        }

        // <b>ADR-207: what this server made for a registered layer goes before the layer does.</b> Its attachments and its
        // history live in tables beside the customer's table, or in the datastore, and a trigger on that table goes on
        // recording every edit after nothing here reads it — so unpublishing first would leave them to nobody.
        List<string> uncheckedLayers = [];

        if (await RegisteredKeepsRefusalAsync(
                context, connections, [going], _ => $"'{name}'", "removed", uncheckedLayers, cancellation)
            .ConfigureAwait(false))
        {
            return;
        }

        bool removed = await catalog.UnpublishLayerAsync(going.Id, cancellation)
            .ConfigureAwait(false);

        if (removed)
        {
            contexts.Forget(going);

            // ADR-010 §5.1's *wrong* class, not the stale one. An unpublished
            // layer's tiles must go rather than expire: republishing the same
            // name over a different table would otherwise serve the old table's
            // pictures until the TTL ran out.
            tiles.Purge(going.Id);
        }

        await AuditAsync(
            context, audit, "layer.unpublish", name, Detail(new { removed, @unchecked = uncheckedLayers }),
            succeeded: removed, cancellation).ConfigureAwait(false);

        if (!removed)
        {
            await Refuse(context, 404, $"No layer '{name}'.").ConfigureAwait(false);
            return;
        }

        // <b>Whether that was the last one — [D-157](../../docs/architecture-debt.md).</b>
        // An emptied service stays in the directory, answers its own document, and 404s
        // every layer inside it. Measured rather than read from the route table: the
        // service is listed, `/FeatureServer` answers 200, `/FeatureServer/0` answers
        // 404. The route that removes it exists — `DELETE /admin/featureservices/{name}`
        // — and D-157 said it did not, which is the half of that row that was wrong.
        // What was missing is that nobody arriving here is told, and this is the last
        // moment anything can tell them.
        IReadOnlyList<AdminLayer> left =
            await catalog.ListLayersAsync(cancellation).ConfigureAwait(false);

        bool emptied = !left.Any(l =>
            string.Equals(l.Service, going.ServiceName, StringComparison.Ordinal)
            && string.Equals(l.Folder, going.Folder, StringComparison.Ordinal));

        string address = going.Folder is { Length: > 0 } inside
            ? $"{inside}/{going.ServiceName}"
            : going.ServiceName;

        await Results.Json(new
        {
            name,
            removed = true,

            // Said out loud, because "delete" on a layer that reads somebody
            // else's database could reasonably be feared to mean more.
            note = "The registration was removed. The table in the data source was not touched.",

            service = new
            {
                name = address,
                isEmpty = emptied,
                note = emptied
                    ? $"'{address}' now holds no layers. It stays in the services directory and "
                      + "answers its own document, and every layer address inside it answers "
                      + "404 — so a client browsing the catalogue finds a service that promises "
                      + "something and delivers nothing, and the name stays taken. Remove it "
                      + $"with DELETE /admin/featureservices/{going.ServiceName}"
                      + (going.Folder is { Length: > 0 } folder ? $"?folder={folder}" : string.Empty)
                      + ", which takes `drop=true` if the hosted tables should go with it."
                    : $"'{address}' still holds other layers and is unchanged.",
            },

            // <b>And what there is no other way to do — D-34.</b> There is no move, no rename
            // and no reorder, so an operator correcting a placement arrives here whether they
            // meant to or not, and this is the last moment anything can tell them what it
            // costs. **The index is the cost.** ADR-013 §4 says a layer index is referenced by
            // saved web maps and must never be reused, so republishing does not put the layer
            // back where it was: it puts it at the next index, and a client that stored the old
            // address keeps it. That is worth knowing *before* the republish rather than after.
            moving = "There is no move, rename or reorder: correcting a service or group name "
                   + "means publishing this layer again. It will be given the next free layer "
                   + "index rather than this one — an index is never reused — so any client "
                   + "holding the old URL will not follow it.",
        }).ExecuteAsync(context).ConfigureAwait(false);
    }

    /// <summary>
    /// Forgets a layer's remembered shape, so the next request re-reads it.
    /// </summary>
    /// <remarks>
    /// <para>
    /// <b>This endpoint exists because the cache lifetime is a guess.</b>
    /// <see cref="ServiceContexts.Lifetime"/> bounds how long a table altered
    /// underneath us goes unnoticed, and the number was argued for rather than
    /// measured. An operator who has just added a column and does not want to
    /// wait it out should not have to restart the server — which is what they
    /// would do instead, and it would take every other layer down with it.
    /// </para>
    /// <para>
    /// <b>It needs <c>admin:manageServer</c>, not a content privilege.</b>
    /// Nothing about the layer changes; this is an operational act on the
    /// process, and the caller is being trusted with a lever over its behaviour.
    /// </para>
    /// <para>
    /// <b>It is local to this process.</b> Two servers over one platform store
    /// means two caches, and this clears the one that answered the call. That is
    /// stated in the response rather than left as a surprise — D-17 fixed the
    /// per-request cost, not the multi-process story, and pretending otherwise
    /// is how an operator comes to believe they have fixed something.
    /// </para>
    /// </remarks>
    private static async Task RefreshAsync(
        HttpContext context,
        string name,
        PostgresLayerCatalog layers,
        ServiceContexts contexts,
        ITileCache tiles,
        IAuditLog audit,
        CancellationToken cancellation)
    {
        if (!await Authorize.RequireAsync(context, Privilege.AdminManageServer).ConfigureAwait(false))
        {
            return;
        }

        // D-109: an ambiguous name is refused rather than resolved by sort order. Evicting the
        // wrong layer's shape is harmless and answering *done* about it is not.
        if (await OneNamedLayerAsync(context, layers, name, cancellation).ConfigureAwait(false)
            is not { } layer)
        {
            await AuditAsync(context, audit, "layer.refresh", name, Detail(new { found = false }),
                succeeded: false, cancellation).ConfigureAwait(false);

            return;
        }

        contexts.Forget(layer);

        // <b>And the engine's own column list</b> (ADR-212): Oracle, MySQL and SQL Server keep a
        // table's columns for a minute below the shape forgotten above, so a refresh after an
        // ALTER answered *refreshed* and went on serving the old columns until that ran out.
        SqlEngines.For(layer.ConnectionString)?.ColumnsChanged(layer);

        // <b>Tiles go too, and the shape change alone would not have removed
        // them.</b> A fingerprint change makes entries built from the old
        // columns unreachable, which is structural invalidation and correct —
        // but an operator refreshing after an ALTER that changed *values*
        // rather than columns keeps the same fingerprint and would keep the old
        // pictures. Refresh means *forget what you know about this layer*, so
        // it means both.
        int purged = tiles.Purge(layer.Id);

        // The same rows under its views (ADR-113), as a schema change purges them.
        foreach (Guid shown in layer.ViewLayers)
        {
            purged += tiles.Purge(shown);
        }

        await AuditAsync(context, audit, "layer.refresh", name,
            Detail(new { found = true, tilesPurged = purged }),
            succeeded: true, cancellation).ConfigureAwait(false);

        await Results.Json(new
        {
            name,
            refreshed = true,
            tilesPurged = purged,
            // A table (ADR-213) has neither an extent nor tiles, so its note says columns only.
            note = (layer.IsTable
                       ? "The next request re-reads this table's columns from the data source. "
                       : "The next request re-reads this table's columns and extent from the data "
                         + "source, and any cached tiles are gone. ")
                 + "This clears the caches of the server "
                 + "that answered the call; another server over the same platform store keeps its "
                 + "own until they expire.",
        }).ExecuteAsync(context).ConfigureAwait(false);
    }

    // ---------- helpers ----------

    private static object Describe(ProbeResult result) => new
    {
        outcome = result.Outcome.ToString(),
        result.Message,
        canPublish = result.CanPublish,
        serverVersion = result.ServerVersion,
        postgisVersion = result.PostgisVersion,
        skipped = (result.Skipped ?? []).Select(t => new { name = t.Name, reason = t.Reason }),
        tables = result.Tables.Select(t => new
        {
            t.SchemaName,
            t.TableName,
            t.GeometryColumn,
            t.Srid,
            geometryType = t.GeometryType,

            // <b>What the column declares beyond x and y, named for the console — ADR-074.</b>
            // The type name already carries it (`POINTZ`), and a person reading a table list
            // does not parse suffixes; a publisher deciding whether this server is the right
            // home for their contours is exactly who needs to see it before publishing.
            ordinates = Ordinates.Name(Ordinates.OfTypeName(t.GeometryType)),
            objectIdColumn = t.CandidateObjectIdColumn,

            // <b>D-50: the nomination is a choice among named candidates.</b> `POST
            // /admin/layers` requires `identityColumn` and Q-57 makes it a nomination
            // rather than an inference — *declared, not inferred* — and until this the
            // probe reported one suggestion, and only when an ArcGIS-shaped object id
            // already existed. Everything else was typed from memory, where a typo is a
            // 400 and a wrong-but-existing column decides which row an edit lands on.
            primaryKeyColumn = t.PrimaryKeyColumn,
            identityCandidates = t.IdentityCandidates,

            // V-77, by owner decision: offered, and said — an object id past 32 bits.
            wideIdentityCandidates = t.WideIdentityCandidates ?? [],

            arcGisServable = t.CandidateObjectIdColumn is not null,
            t.Writable,

            // ADR-389: what the table is to an enterprise geodatabase and which of its rows are read, in a few words.
            t.Geodatabase,
        }),
    };

    private static bool TryReadPublication(
        PublishRequest request, out LayerPublication? publication, out string? error)
    {
        publication = null;
        error = null;

        if (string.IsNullOrWhiteSpace(request.Name)
            || string.IsNullOrWhiteSpace(request.SchemaName)
            || string.IsNullOrWhiteSpace(request.TableName)
            || string.IsNullOrWhiteSpace(request.IdentityColumn))
        {
            error = "name, schemaName, tableName and identityColumn are required, and geometryColumn for a layer "
                + "with geometry; without one the table is published as a table.";
            return false;
        }

        // <b>No geometry column is a table — ADR-213.</b> ArcGIS's standalone table: rows with attributes and no shape,
        // queried, edited and related like a layer and drawn by nothing. A geometry type or a reference sent with it
        // would describe a column that is not there, so either is refused rather than ignored.
        if (string.IsNullOrWhiteSpace(request.GeometryColumn))
        {
            if (!string.IsNullOrWhiteSpace(request.GeometryType))
            {
                error = $"geometryType '{request.GeometryType}' was sent without a geometryColumn. A table has no "
                    + "geometry, so it has no geometry type; send both for a layer, or neither for a table.";
                return false;
            }

            return TryReadTable(request, out publication, out error);
        }

        if (request.Srid <= 0)
        {
            error = "srid must be a positive integer.";
            return false;
        }

        // <b>A declared Z or M is read off the name and does not refuse the publish — ADR-074
        // §4.</b> The registration probe reports the column's declared type and the console hands
        // it straight back, so a column typed `geometry(PointZ, 4326)` arrived here as `POINTZ`
        // and was refused with *not one of: Point, MultiPoint, …* — which reads as *this is not a
        // geometry type* rather than as *the elevation is not what will be served*. The layer is
        // published as the two-dimensional kind every surface here answers with, and the response
        // says in words what happens to the ordinate.
        if (!Enum.TryParse(Ordinates.WithoutOrdinates(request.GeometryType), ignoreCase: true, out GeometryKind kind))
        {
            error =
                $"geometryType '{request.GeometryType}' is not one of: "
                + string.Join(", ", Enum.GetNames<GeometryKind>())
                + " — each of which may carry a Z, M or ZM suffix, which is read and reported "
                + "rather than served.";
            return false;
        }

        // Private unless asked otherwise. ADR-018 §3b's default, enforced at the
        // one place a layer comes into existence.
        if (!TryReadScope(request.Sharing ?? "private", out SharingScope scope, out error))
        {
            return false;
        }

        /*
          <b>A symbology carried by the publish is read as `PUT …/symbology` reads one — ADR-054
          condition 2, owner decision 2026-10-13.</b> ADR-057 let a publish carry its appearance, and
          that made this the second writer to `layer.symbology` the condition warned of: the document
          went into the catalogue as it arrived, while the route beside it refused one that did not
          parse, and the difference showed up later as a layer that could not be drawn. What is stored
          is the reader's canonical form, as the route stores it. No columns: the table is not read
          here, and `Read` reports nothing about fields without them, which is the route's own fallback
          when a schema cannot be read. No pictures: the console's publish dialog writes CIM without
          them, and the migration tool keeps a picture by URL through the route, not through this.
        */
        string? symbology = null;

        if (!string.IsNullOrWhiteSpace(request.Symbology))
        {
            try
            {
                symbology = SymbologyConversion.Read(request.Symbology, kind).Canonical;
            }
            catch (SymbologyException e)
            {
                error = $"symbology: {e.Message}";
                return false;
            }
        }

        // <b>These last three used to be missing, and the record's defaults are why
        // nobody noticed.</b> Until 2026-08-16 this call stopped at `scope`;
        // ServiceName, ParentLayerIndex and CacheSeconds all default to null on
        // LayerPublication, so the shorter call compiled and the endpoint accepted
        // three documented fields and discarded them. The catalogue and the SQL
        // beneath it were correct the whole time — `ServiceName ?? Name`, parent
        // and cache are all handled — and PostgresAdminCatalogTests proved that
        // half. Nothing tested the mapping from the request to the record, so the
        // owner's 2026-08-15 correction that *"a service is a combination of
        // layers"* was unreachable through the admin API while the catalogue could
        // do it, and `POST /admin/featureservices` was answering 201 with a note
        // telling the operator to use a parameter that did nothing. D-47.
        publication = new LayerPublication(
            request.Name!,
            request.DataSourceId,
            request.SchemaName!,
            request.TableName!,
            request.GeometryColumn!,
            request.IdentityColumn!,
            string.IsNullOrWhiteSpace(request.ObjectIdColumn) ? null : request.ObjectIdColumn,
            request.Srid,
            kind,
            scope,
            string.IsNullOrWhiteSpace(request.ServiceName) ? null : request.ServiceName.Trim(),
            request.ParentLayerId,
            request.CacheSeconds,
            string.IsNullOrWhiteSpace(request.Folder) ? null : request.Folder.Trim(),
            symbology);

        return true;
    }

    /// <summary>
    /// The publication of a table — ADR-213: the request's names, its sharing and its service, and no geometry, reference
    /// or symbology.
    /// </summary>
    private static bool TryReadTable(PublishRequest request, out LayerPublication? publication, out string? error)
    {
        publication = null;

        if (!TryReadScope(request.Sharing ?? "private", out SharingScope scope, out error))
        {
            return false;
        }

        if (!string.IsNullOrWhiteSpace(request.Symbology))
        {
            error = "symbology was sent for a table. A table has no geometry, so it is not drawn and has no symbology.";
            return false;
        }

        // A table sits in no group: ArcGIS lists tables beside the layer tree, not in it.
        if (request.ParentLayerId is not null)
        {
            error = "parentLayerId was sent for a table. A table sits beside a service's layers, not inside a group layer.";
            return false;
        }

        publication = new LayerPublication(
            request.Name!,
            request.DataSourceId,
            request.SchemaName!,
            request.TableName!,
            GeometryColumn: null,
            request.IdentityColumn!,
            string.IsNullOrWhiteSpace(request.ObjectIdColumn) ? null : request.ObjectIdColumn,
            Graticula.Catalog.LayerDefinition.TableSrid,
            GeometryType: null,
            scope,
            string.IsNullOrWhiteSpace(request.ServiceName) ? null : request.ServiceName.Trim(),
            ParentLayerIndex: null,
            request.CacheSeconds,
            string.IsNullOrWhiteSpace(request.Folder) ? null : request.Folder.Trim());

        return true;
    }

    private static bool TryReadScope(string? value, out SharingScope scope, out string? error)
    {
        scope = SharingScope.Private;
        error = null;

        switch (value?.ToLowerInvariant())
        {
            case "private": scope = SharingScope.Private; return true;
            case "organization": scope = SharingScope.Organization; return true;
            case "allorganizations": scope = SharingScope.AllOrganizations; return true;
            case "public": scope = SharingScope.Public; return true;

            // ADR-036's fourth scope. Which groups is a separate act —
            // PUT /admin/groups/{name}/items/{service} — and the refusal for a group-scoped
            // service shared with nothing says so.
            case "group": scope = SharingScope.Group; return true;
            default:
                error = "sharing must be 'private', 'group', 'organization', 'allorganizations' or 'public'.";
                return false;
        }
    }

    private static string Conflict(PostgresException e, LayerPublication publication) => e.SqlState switch
    {
        "23505" =>
            $"Either a layer named '{publication.Name}' already exists, or this table is already "
            + "published from this data source. A table may be published once per source.",
        "23503" => "That data source id does not exist.",
        _ =>
            $"'{publication.GeometryType}' is not a geometry type the catalogue accepts.",
    };

    /// <summary>
    /// Host and database from a connection string, and nothing else.
    /// </summary>
    /// <remarks>
    /// Built by parsing rather than by trimming, so that a password containing a
    /// semicolon cannot survive into an audit record by accident.
    /// </remarks>
    /// <summary>
    /// A source's connection string with every secret taken out of it.
    /// </summary>
    /// <remarks>
    /// <para>
    /// <b>Because *edit* opened an empty box.</b> The form asked for the whole connection string
    /// and offered nothing to start from — the reasoning being that the stored one is sealed and
    /// cannot be merged into. That is true of the password and of nothing else: the host, the
    /// port, the database, the user and the search path are not secrets, they are the thing being
    /// corrected, and making somebody retype them from memory is how a correction introduces a
    /// second mistake. Found 2026-09-05 by the owner pressing Edit.
    /// </para>
    /// <para>
    /// <b>The password is not returned, and that is the whole security of this route.</b> Keeping
    /// it server-side and letting a caller submit a string without one would let anybody holding
    /// <c>content:registerDataStore</c> repoint a source at a listener of their own and have this
    /// server hand over a credential they were never shown. So the password comes back out and
    /// has to be typed again: saving requires already knowing it.
    /// </para>
    /// </remarks>
    /// <param name="context">The request.</param>
    /// <param name="id">The source.</param>
    /// <param name="catalog">The admin catalogue.</param>
    /// <param name="cancellation">The caller's.</param>
    /// <returns>The task.</returns>
    private static async Task ReadDataSourceConnectionAsync(
        HttpContext context,
        Guid id,
        IAdminCatalog catalog,
        CancellationToken cancellation)
    {
        ArgumentNullException.ThrowIfNull(catalog);

        if (!await Authorize.RequireAsync(context, Privilege.ContentRegisterDataStore)
                .ConfigureAwait(false))
        {
            return;
        }

        RegisteredDataSource? found = null;

        foreach (RegisteredDataSource one in
            await catalog.ListDataSourcesAsync(cancellation).ConfigureAwait(false))
        {
            if (one.Id == id)
            {
                found = one;
                break;
            }
        }

        if (found is null)
        {
            await Refuse(context, 404, $"No data source '{id}'.").ConfigureAwait(false);
            return;
        }

        // <b>The datastore has nothing to edit, so it has nothing to read back either.</b> Same
        // sentence as the update refuses with, because it is the same fact.
        if (string.Equals(
                found.Value.Name,
                PostgresAdminCatalog.DatastoreName,
                StringComparison.Ordinal))
        {
            await Refuse(
                context, 409,
                "That is the datastore. Its connection is read from the "
                + "'Graticula:PlatformStore' setting on every start rather than edited here.")
                .ConfigureAwait(false);

            return;
        }

        string? stored = null;

        try
        {
            stored = await catalog.ConnectionStringOfAsync(id, cancellation).ConfigureAwait(false);
        }
        catch (CryptographicException)
        {
            // <b>Read back the way the listing reads it, and refused the way the listing
            // reports it.</b> A source sealed with a key this build no longer holds cannot be
            // shown and cannot be merged into; the only honest answer is a whole new string.
        }

        if (string.IsNullOrEmpty(stored))
        {
            await Refuse(
                context, 409,
                $"'{found.Value.Name}' was sealed with a key this build does not hold, so its "
                + "connection cannot be read back. Send a whole new one.").ConfigureAwait(false);

            return;
        }

        // <b>The fields as well as the string, and the fields are what the form reads.</b> A
        // browser taking this string apart would be re-implementing Npgsql's quoting from the
        // other side — the same objection that put `Assemble` on this server rather than in the
        // console — and it would be wrong on exactly the values nobody tests with: a database
        // name with a space, a host written with a quoted port. The builder has already parsed
        // this string once to take the password out; naming what it found costs nothing.
        // <b>A DuckDB file's path and reference, or a MotherDuck database's name — never its token.</b>
        if (GeoParquetLocator.IsAttached(stored))
        {
            Graticula.Providers.DuckDb.AttachedDuckDb attached = GeoParquetSources.ParseAttached(stored);

            await Results.Json(new
            {
                name = found.Value.Name,
                kind = attached.IsMotherDuck ? DataSourceKinds.MotherDuck : DataSourceKinds.DuckDb,
                path = attached.File,
                database = attached.MotherDuckDatabase,
                hasToken = attached.Token is { Length: > 0 },
                srid = attached.DeclaredSrid,
            }).ExecuteAsync(context).ConfigureAwait(false);

            return;
        }

        // <b>A remote location's fields, and never its secret — ADR-067 §5.1.6.</b> The form needs
        // to know one is held so it can say so; it never needs the value, and a correction sends a
        // whole new one like a PostgreSQL password.
        if (GeoParquetLocator.IsRemote(stored))
        {
            Graticula.Providers.DuckDb.RemoteGeoParquet remote = RemoteGeoParquetLocations.Parse(stored);

            await Results.Json(new
            {
                name = found.Value.Name,
                kind = DataSourceKinds.GeoParquetRemote,
                url = remote.Location,
                region = remote.Region,
                endpoint = remote.Endpoint,
                // <b>Masked, like the secret is withheld</b> — a security review's M4: the key id is half
                // of the credential, and §5.1.6 says credentials are not returned. Enough is shown to
                // recognise which key is held; a correction types it again with its secret.
                accessKeyHint = remote.AccessKeyId is { Length: > 8 } key
                    ? key[..4] + "…" + key[^4..]
                    : remote.AccessKeyId is { Length: > 0 } ? "…" : null,
                hasKey = remote.AccessKeyId is { Length: > 0 },
                hasSecret = remote.SecretAccessKey is { Length: > 0 },
                urlStyle = remote.UrlStyle,
                useSsl = remote.UseSsl,
            }).ExecuteAsync(context).ConfigureAwait(false);

            return;
        }

        // <b>An Oracle, MySQL or SQL Server database's fields — ADR-205, ADR-208, ADR-210 — and never its password.</b> Its locator is JSON,
        // so the fields are read rather than parsed out of a connection string, and a correction sends the password again.
        if (SqlLocators.Is(stored))
        {
            SqlLocators.Fields sql = SqlLocators.FieldsOf(stored);
            await Results.Json(new
            {
                name = found.Value.Name,
                kind = sql.Kind,
                host = sql.Host,
                port = sql.Port,
                database = sql.Database,
                username = sql.User,
                hasPassword = sql.HasPassword,
                verifyCertificate = sql.Kind == DataSourceKinds.SqlServer ? sql.VerifyCertificate : (bool?)null,
            }).ExecuteAsync(context).ConfigureAwait(false);
            return;
        }

        if (GeoParquetLocator.Is(stored))
        {
            await Results.Json(new
            {
                name = found.Value.Name,
                kind = DataSourceKinds.GeoParquet,
                path = GeoParquetLocator.FolderOf(stored),
            }).ExecuteAsync(context).ConfigureAwait(false);

            return;
        }

        NpgsqlConnectionStringBuilder taken = new(stored);

        await Results.Json(new
        {
            kind = DataSourceKinds.PostGis,
            name = found.Value.Name,
            connection = WithoutSecrets(stored),
            host = taken.Host,
            port = taken.Port,
            database = taken.Database,
            username = taken.Username,
        }).ExecuteAsync(context).ConfigureAwait(false);
    }

    /// <summary>
    /// The connection string a request means, however it was written.
    /// </summary>
    /// <remarks>
    /// <b>One place that turns fields into a string, for all four endpoints that take them.</b>
    /// Test, register, correct and list-databases each receive a <see cref="DataSourceRequest"/>,
    /// and a second copy of this in any one of them is a fifth spelling of the same rule waiting
    /// to drift from the other four.
    /// </remarks>
    /// <param name="request">What the caller sent.</param>
    /// <param name="why">The refusal, when neither form is complete.</param>
    /// <param name="databaseOptional">
    /// True for the listing, which asks a server what databases it has and therefore cannot
    /// require the caller to already know one.
    /// </param>
    /// <param name="geoParquet">
    /// The folder register, which is the only thing that turns a <c>path</c> into a GeoParquet
    /// locator — ADR-066.
    /// </param>
    /// <returns>The connection string, or null when <paramref name="why" /> says what is missing.</returns>
    private static string? Assemble(
        DataSourceRequest request,
        out string? why,
        bool databaseOptional = false,
        GeoParquetSources? geoParquet = null)
    {
        why = null;

        bool hasString = !string.IsNullOrWhiteSpace(request.ConnectionString);
        bool hasFields = !string.IsNullOrWhiteSpace(request.Host);

        // <b>A folder of GeoParquet files — ADR-066 — named by a path and nothing else.</b> The
        // root check is the whole of what makes registering one safe, so it is the only way to
        // produce the locator: a caller cannot hand this endpoint a finished `geoparquet:` string
        // and skip it, which is the refusal just below.
        if (string.Equals(request.Kind, DataSourceKinds.GeoParquet, StringComparison.OrdinalIgnoreCase))
        {
            if (hasString || hasFields)
            {
                why = "A GeoParquet folder is named by `path` alone; a connection string or host "
                    + "fields describe a database.";

                return null;
            }

            if (geoParquet is null)
            {
                why = GeoParquetSources.Off;
                return null;
            }

            if (HasRemoteFields(request))
            {
                why = "`url`, region, endpoint and credentials describe a remote location; send them with "
                    + $"`kind: \"{DataSourceKinds.GeoParquetRemote}\"`.";

                return null;
            }

            return geoParquet.TryLocate(request.Path, out string? located, out why) ? located : null;
        }

        // <b>A DuckDB database file — ADR-067 §5.3 — named by a `path` under the root, and a reference.</b>
        if (string.Equals(request.Kind, DataSourceKinds.DuckDb, StringComparison.OrdinalIgnoreCase))
        {
            if (hasString || hasFields || HasRemoteFields(request) || !string.IsNullOrEmpty(request.Token))
            {
                why = "A DuckDB database file is named by `path` and, for its geometry, `srid`; nothing else describes it.";
                return null;
            }

            if (geoParquet is null)
            {
                why = GeoParquetSources.DuckDbFilesOff;
                return null;
            }

            return geoParquet.TryLocateDuckDb(request.Path, request.Srid, out string? file, out why) ? file : null;
        }

        // <b>MotherDuck — ADR-067 §5.4 — named by `database` and `token`, and a reference.</b> `database` is the
        // PostgreSQL form's field too, and here it is the only one of those fields that is allowed.
        if (string.Equals(request.Kind, DataSourceKinds.MotherDuck, StringComparison.OrdinalIgnoreCase))
        {
            if (hasString || hasFields || HasRemoteFields(request) || !string.IsNullOrWhiteSpace(request.Path)
                || request.Port is not null || !string.IsNullOrEmpty(request.Username) || !string.IsNullOrEmpty(request.Password))
            {
                why = "A MotherDuck database is named by `database`, `token` and, for its geometry, `srid`; nothing else describes it.";
                return null;
            }

            if (geoParquet is null)
            {
                why = GeoParquetSources.MotherDuckOff;
                return null;
            }

            return geoParquet.TryLocateMotherDuck(request.Database, request.Token, request.Srid, out string? database, out why)
                ? database
                : null;
        }

        // <b>An Oracle database — ADR-205 — named by its fields and nothing else.</b> `database` is the service, a
        // pluggable database's included. As with a GeoParquet folder, the locator is produced here and only here: a
        // connection string written by hand would be ODP.NET's syntax arriving at a server that never parses it.
        bool oracle = string.Equals(request.Kind, DataSourceKinds.Oracle, StringComparison.OrdinalIgnoreCase);

        // <b>A MySQL database — ADR-208 — named by its fields as an Oracle one is</b>; `database` is MySQL's database (its
        // schema), whose spatial tables are offered.
        // <b>A SQL Server database — ADR-210 — the same way</b>; its port may be left out where the host names an
        // instance (`host\SQLEXPRESS`, `(localdb)\MSSQLLocalDB`), which the driver finds by name.
        bool sqlServer = string.Equals(request.Kind, DataSourceKinds.SqlServer, StringComparison.OrdinalIgnoreCase);

        // Said rather than ignored: a caller asking for a check this kind does not make would believe it was made.
        if (request.VerifyCertificate == true && !sqlServer)
        {
            why = "`verifyCertificate` is a SQL Server registration's: send it with `kind: \"sqlserver\"`.";
            return null;
        }

        if (oracle || sqlServer || string.Equals(request.Kind, DataSourceKinds.MySql, StringComparison.OrdinalIgnoreCase))
        {
            string engine = oracle ? "An Oracle database" : sqlServer ? "A SQL Server database" : "A MySQL database";

            if (hasString || HasRemoteFields(request) || !string.IsNullOrWhiteSpace(request.Path)
                || !string.IsNullOrEmpty(request.Token) || request.Srid is not null)
            {
                why = $"{engine} is named by `host`, `port`, `database`{(oracle ? " (its service)" : string.Empty)}, "
                    + "`username` and `password`; nothing else describes it.";
                return null;
            }

            if (!hasFields || string.IsNullOrWhiteSpace(request.Username))
            {
                why = $"{engine} needs `host` and `username`.";
                return null;
            }

            if (!databaseOptional && string.IsNullOrWhiteSpace(request.Database))
            {
                why = oracle
                    ? "`database` is required: the service name, such as FREEPDB1 for a pluggable database."
                    : $"`database` is required: the {(sqlServer ? "SQL Server" : "MySQL")} database whose tables are offered.";
                return null;
            }

            int port = request.Port ?? (oracle ? OracleSource.DefaultPort : sqlServer ? SqlServerSource.DefaultPort : MySqlSource.DefaultPort);

            if (port is <= 0 or > 65535)
            {
                why = "`port` is not a port.";
                return null;
            }

            string host = request.Host!.Trim();
            string database = string.IsNullOrWhiteSpace(request.Database) ? string.Empty : request.Database.Trim();
            string user = request.Username!.Trim();
            string? password = string.IsNullOrEmpty(request.Password) ? null : request.Password;

            if (sqlServer)
            {
                // An instance named in the host is found by name; a port beside it is used only when one was sent.
                int? tcp = request.Port is null && host.Contains('\\', StringComparison.Ordinal) ? null : port;
                return SqlServerLocator.For(new SqlServerSource(host, tcp, database, user, password, request.VerifyCertificate == true));
            }

            return oracle
                ? OracleLocator.For(new OracleSource(host, port, database, user, password))
                : MySqlLocator.For(new MySqlSource(host, port, database, user, password));
        }

        if (!string.IsNullOrEmpty(request.Token) || request.Srid is not null)
        {
            why = $"`token` and `srid` describe a DuckDB database; send them with `kind: \"{DataSourceKinds.DuckDb}\"` or `\"{DataSourceKinds.MotherDuck}\"`.";
            return null;
        }

        // <b>GeoParquet over https or S3 — ADR-067 §5.2 — named by a `url` and its S3 fields.</b> As
        // with a folder, the locator is produced here and only here, after every field has passed its
        // own rule and the host has passed the address check.
        if (string.Equals(request.Kind, DataSourceKinds.GeoParquetRemote, StringComparison.OrdinalIgnoreCase))
        {
            if (hasString || hasFields || !string.IsNullOrWhiteSpace(request.Path))
            {
                why = "A remote GeoParquet location is named by `url` (and, for S3, region, endpoint and "
                    + "credentials); a connection string, host fields or a folder path describe something else.";

                return null;
            }

            if (geoParquet is null)
            {
                why = RemoteGeoParquetLocations.Off;
                return null;
            }

            return geoParquet.TryLocateRemote(
                new RemoteLocationRequest(
                    request.Url, request.Region, request.Endpoint, request.AccessKeyId, request.SecretAccessKey,
                    request.UrlStyle, request.UseSsl),
                out string? remote,
                out why)
                ? remote
                : null;
        }

        if (!string.IsNullOrWhiteSpace(request.Kind)
            && !string.Equals(request.Kind, DataSourceKinds.PostGis, StringComparison.OrdinalIgnoreCase))
        {
            why = $"`kind` '{request.Kind}' is not one this server registers: "
                + $"{DataSourceKinds.PostGis}, {DataSourceKinds.GeoParquet}, {DataSourceKinds.GeoParquetRemote}, "
                + $"{DataSourceKinds.DuckDb}, {DataSourceKinds.MotherDuck}, {DataSourceKinds.Oracle}, {DataSourceKinds.MySql} "
                + $"or {DataSourceKinds.SqlServer}.";

            return null;
        }

        if (HasRemoteFields(request))
        {
            why = "`url`, region, endpoint and credentials describe a remote GeoParquet location; send them with "
                + $"`kind: \"{DataSourceKinds.GeoParquetRemote}\"`.";

            return null;
        }

        if (!string.IsNullOrWhiteSpace(request.Path))
        {
            why = "`path` names a GeoParquet folder; send it with `kind: \"geoparquet\"`.";
            return null;
        }

        if (hasString && GeoParquetLocator.Is(request.ConnectionString))
        {
            why = "A GeoParquet folder is registered with `kind: \"geoparquet\"` and a `path`, and a remote "
                + $"location with `kind: \"{DataSourceKinds.GeoParquetRemote}\"` and a `url` — each checked "
                + "before it is stored; a locator written by hand is not.";

            return null;
        }

        if (hasString && hasFields)
        {
            why = "Send either `connectionString` or the separate fields, not both — a request "
                + "carrying each of them describes two different servers and this one will not "
                + "guess which was meant.";

            return null;
        }

        if (hasString)
        {
            return request.ConnectionString;
        }

        if (!hasFields)
        {
            why = "A connection is required: either `connectionString`, or `host` with "
                + "`username` and the database.";

            return null;
        }

        if (string.IsNullOrWhiteSpace(request.Username))
        {
            why = "`username` is required — this server will not connect as whoever it happens "
                + "to be running as.";

            return null;
        }

        if (!databaseOptional && string.IsNullOrWhiteSpace(request.Database))
        {
            why = "`database` is required. A PostgreSQL session is always in one, and which one "
                + "decides what there is to publish.";

            return null;
        }

        try
        {
            NpgsqlConnectionStringBuilder builder = new()
            {
                Host = request.Host!.Trim(),
                Port = request.Port ?? 5432,
                Username = request.Username!.Trim(),
            };

            if (!string.IsNullOrWhiteSpace(request.Database))
            {
                builder.Database = request.Database.Trim();
            }

            // <b>Set only when there is one, and not trimmed.</b> A password is a secret rather
            // than a name: leading and trailing spaces are part of it, and a blank one is a
            // server that authenticates some other way rather than a server with an empty
            // password.
            if (!string.IsNullOrEmpty(request.Password))
            {
                builder.Password = request.Password;
            }

            return builder.ConnectionString;
        }
        catch (ArgumentException e)
        {
            why = $"Those fields do not make a connection: {e.Message}";

            return null;
        }
    }

    /// <summary>
    /// A connection string with the password removed.
    /// </summary>
    /// <remarks>
    /// <b>Rebuilt through the builder rather than edited as text.</b> A regular expression over
    /// the string would have to know every spelling Npgsql accepts for the same keyword — and it
    /// accepts several — so a miss would put a password on the wire while looking like it had
    /// been removed. Parsing and re-emitting cannot miss one: what is not set is not written.
    /// </remarks>
    /// <param name="connectionString">The stored string.</param>
    /// <returns>The same connection with no password in it.</returns>
    private static string WithoutSecrets(string connectionString)
    {
        // A folder's locator carries no secret to take out; a remote one and a database do, and none of it is shown.
        if (GeoParquetLocator.IsRemote(connectionString) || GeoParquetLocator.IsAttached(connectionString))
        {
            return string.Empty;
        }

        // An Oracle or MySQL locator is JSON with the password as one field (ADR-205, ADR-208): left out, never parsed
        // as Npgsql's.
        if (SqlLocators.Is(connectionString))
        {
            try
            {
                return SqlLocators.WithoutSecrets(connectionString);
            }
            catch (ArgumentException)
            {
                return string.Empty;
            }
        }

        if (GeoParquetLocator.Is(connectionString))
        {
            return connectionString;
        }

        try
        {
            NpgsqlConnectionStringBuilder builder = new(connectionString) { Password = null };

            return builder.ConnectionString;
        }
        catch (ArgumentException)
        {
            // <b>Nothing rather than a guess.</b> A string this build cannot parse is one this
            // method cannot promise to have cleaned, and half a redaction is none.
            return string.Empty;
        }
    }

    private static bool HasRemoteFields(DataSourceRequest request) =>
        !string.IsNullOrWhiteSpace(request.Url) || !string.IsNullOrWhiteSpace(request.Region)
        || !string.IsNullOrWhiteSpace(request.Endpoint) || !string.IsNullOrEmpty(request.AccessKeyId)
        || !string.IsNullOrEmpty(request.SecretAccessKey) || !string.IsNullOrWhiteSpace(request.UrlStyle)
        || request.UseSsl is not null;

    /// <summary>
    /// A source's <i>Database Platform</i> and <i>Authentication Type</i>, as ArcGIS Pro's Database Connection dialog
    /// names the two — ADR-055 condition 1.
    /// </summary>
    /// <remarks>
    /// <para>
    /// <b>Undrawn while each had one value, and neither has one now.</b> ADR-055 left both out of the dialog because v1
    /// held PostGIS alone and one way to sign in to it; ADR-066 to ADR-210 added seven more kinds, and a source now
    /// reaches its data as a database user, with a token, with an access key, anonymously or through this server's own
    /// disk. The platform is the kind's, fixed at registration (a correction that changes it is refused). The
    /// authentication is read from what is stored, never from what was asked for, so a bucket registered without keys
    /// says <i>anonymous</i> and one with them says <i>access key</i> — and nothing secret is named.
    /// </para>
    /// </remarks>
    /// <param name="kind">The source's kind, as <c>data_source.kind</c> holds it.</param>
    /// <param name="stored">Its unsealed locator, or null when it could not be opened.</param>
    /// <returns>The platform's name, and the authentication's, or null for the latter when nothing could be read.</returns>
    internal static (string Platform, string? Authentication) Describe(string kind, string? stored)
    {
        string platform = kind switch
        {
            DataSourceKinds.Oracle => "Oracle",
            DataSourceKinds.MySql => "MySQL or MariaDB",
            DataSourceKinds.SqlServer => "SQL Server",
            DataSourceKinds.GeoParquet => "GeoParquet folder",
            DataSourceKinds.GeoParquetRemote => "GeoParquet on the web or in S3",
            DataSourceKinds.DuckDb => "DuckDB file",
            DataSourceKinds.MotherDuck => "MotherDuck",
            _ => "PostgreSQL with PostGIS",
        };

        string? authentication = kind switch
        {
            DataSourceKinds.GeoParquet or DataSourceKinds.DuckDb => "None (files on this server)",
            DataSourceKinds.MotherDuck => "Access token",
            DataSourceKinds.GeoParquetRemote => stored is null ? null : RemoteAuthentication(stored),
            _ => "Database authentication",
        };

        return (platform, authentication);
    }

    private static string? RemoteAuthentication(string stored)
    {
        try
        {
            Graticula.Providers.DuckDb.RemoteGeoParquet remote = RemoteGeoParquetLocations.Parse(stored);

            return remote.AccessKeyId is { Length: > 0 }
                ? "Access key"
                : "Anonymous";
        }
        catch (Exception e) when (e is System.Text.Json.JsonException or InvalidOperationException or ArgumentException)
        {
            return null;
        }
    }

    internal static string Summarise(string connectionString)
    {
        if (SqlLocators.Is(connectionString))
        {
            try
            {
                return SqlLocators.Address(connectionString);
            }
            catch (ArgumentException)
            {
                return "unparseable";
            }
        }

        if (GeoParquetLocator.Is(connectionString))
        {
            try
            {
                return GeoParquetSources.LocationOf(connectionString);
            }
            catch (Exception e) when (e is System.Text.Json.JsonException or InvalidOperationException or ArgumentException)
            {
                return "unparseable";
            }
        }

        try
        {
            NpgsqlConnectionStringBuilder builder = new(connectionString);
            return $"{builder.Host}:{builder.Port}/{builder.Database}";
        }
        catch (ArgumentException)
        {
            return "unparseable";
        }
    }

    private static string Wire(ServiceStatus status) =>
        Platform.Postgres.PostgresAdminCatalog.Wire(status);

    private static string PostgresSharing(SharingScope scope) =>
        Platform.Postgres.PostgresAdminCatalog.Wire(scope);

    internal static string Detail(object value) => JsonSerializer.Serialize(value);

    /// <summary>
    /// A role's stored name for the request's organisation — ADR-204 §5e item 18: a built-in as it is, a custom role of
    /// the default organisation bare, any other organisation's under its key. The store's
    /// <c>graticula_role_named</c> in C#, for the snapshots keyed by stored name.
    /// </summary>
    internal static string StoredRoleName(HttpContext context, string label) =>
        Roles.All.Contains(label, StringComparer.Ordinal)
        || !Graticula.Platform.Tenancy.TenantScope.MultiTenant
        || context.Features.Get<TenantFeature>() is not { Tenant: { IsDefault: false } tenant }
            ? label
            : $"{tenant.Key}\\{label}";

    /// <summary>A stored role name as the request's organisation reads it: its own key taken off.</summary>
    internal static string RoleLabel(HttpContext context, string stored) =>
        context.Features.Get<TenantFeature>() is { Tenant: { IsDefault: false } tenant }
        && stored.StartsWith(tenant.Key + "\\", StringComparison.Ordinal)
            ? stored[(tenant.Key.Length + 1)..]
            : stored;

    /// <summary>
    /// Why a built-in role's privileges may not change here, or null — ADR-204 §5e item 18: while there are several
    /// organisations a built-in role is every one's, so changing it would change every organisation's members. As in
    /// ArcGIS Online, an organisation makes a custom role instead.
    /// </summary>
    internal static string? BuiltInRoleRefusal(string name) =>
        Graticula.Platform.Tenancy.TenantScope.MultiTenant && Roles.All.Contains(name, StringComparer.Ordinal)
            ? $"'{name}' is a built-in role, which every organization on this server shares, so its privileges are not "
                + "changed here. Make a custom role with the privileges you want and give it to your members."
            : null;

    /// <summary>
    /// Why a data source may not be called <paramref name="name"/>, or null — ADR-204 §5e item 15, owner decision
    /// 2026-10-22: *"sistemde tek bir datastore olabilir. herkesin kendi registered database'i olabilir ama datastore
    /// tek."* The managed datastore is every organisation's and is known by its name, so no other source takes it.
    /// </summary>
    internal static string? DatastoreNameRefusal(string? name) =>
        string.Equals(name?.Trim(), PostgresAdminCatalog.DatastoreName, StringComparison.OrdinalIgnoreCase)
            ? $"'{name!.Trim()}' is the name of this server's datastore, the one every organization on it shares. "
                + "Give your own database another name."
            : null;

    internal static Task AuditAsync(
        HttpContext context,
        IAuditLog audit,
        string action,
        string? resource,
        string detail,
        bool succeeded,
        CancellationToken cancellation)
    {
        RequestPrincipal current = context.Features.Get<RequestPrincipal>()!;

        return audit.RecordAsync(
            new AuditEvent(
                current.Principal.Id,
                current.QualifiedName,
                CallerAddress.Of(context)?.ToString(),
                action,
                resource,
                detail,
                succeeded),
            cancellation);
    }

    /// <summary>
    /// Whether the caller may change what this item is; writes the refusal when not — ADR-075.
    /// </summary>
    /// <remarks>
    /// <para>
    /// <b>The owner or an administrator</b> (<see cref="LayerAccess.MayManage"/>). Called by every
    /// <c>/admin/layers/{name}/…</c> and <c>/admin/services/{name}/…</c> handler that changes the
    /// item — sharing, fields, symbology, style, time field, visible range, cache lifetime, group
    /// layers, thumbnail — after its own privilege check and after the item is resolved. Until
    /// 2026-09-16 none of them asked whose item it was, or whether the caller could even read it.
    /// </para>
    /// <para>
    /// <b>404 to a caller who cannot read it, 403 to one who can</b> — the same pair every read
    /// path answers, so an endpoint that manages an item is not a way to learn it exists.
    /// </para>
    /// </remarks>
    /// <param name="context">The request.</param>
    /// <param name="owner">The item's owner.</param>
    /// <param name="sharing">Its sharing scope.</param>
    /// <param name="sharedWith">The groups it is shared with.</param>
    /// <param name="name">Its name, for the refusal.</param>
    /// <param name="what">What was being attempted, for the refusal — "restyle", "share".</param>
    /// <returns>Whether the caller may proceed.</returns>
    internal static async Task<bool> ManagesAsync(
        HttpContext context,
        Guid? owner,
        SharingScope sharing,
        IReadOnlyCollection<Guid>? sharedWith,
        string name,
        string what)
    {
        RequestPrincipal current = context.Features.Get<RequestPrincipal>()!;

        if (LayerAccess.MayManage(owner, current.Principal, current.Authorization))
        {
            return true;
        }

        if (!LayerAccess.Evaluate(sharing, owner, current.Principal, current.Authorization, sharedWith).IsAllowed())
        {
            await Refuse(context, 404, $"No layer or service '{name}'.").ConfigureAwait(false);
            return false;
        }

        await Refuse(
            context, 403,
            $"'{name}' is not yours, so this server does not {what} it for you: an item is changed by "
            + (owner is null
                ? "its owner or an administrator, and this one has no owner — an administrator changes it."
                : "its owner or by an administrator."))
            .ConfigureAwait(false);

        return false;
    }

    /// <summary>
    /// D-614: a change Studio makes to a layer's own definition — its title, visible range, time field, drawing, fields or a view's
    /// query — is the feature service's <c>LayerDefinitionChanged</c> for that layer, as a change to its contingent values has been
    /// since D-599. The payload names the keys of the layer's document that changed, as
    /// <c>FeatureServiceDefinitionChanged</c>'s does (ADR-266 §5.2). Raised only by the routes a person uses to change an existing
    /// layer: a layer being published has no webhook to hear it, and a sweep the server makes of its own is not a person's change.
    /// </summary>
    internal static Task RaiseLayerDefinitionChangedAsync(
        HttpContext context, PublishedLayer layer, CancellationToken cancellation, params string[] keys) =>
        context.RequestServices.GetService<WebhookRaiser>() is { } raiser
            ? raiser.RaiseChangeAsync(
                layer.ServiceId, layer.ServiceName, layer.Folder, layer.LayerIndex, "LayerDefinitionChanged",
                new System.Text.Json.Nodes.JsonObject
                {
                    ["keys"] = new System.Text.Json.Nodes.JsonArray([.. keys.Select(k => System.Text.Json.Nodes.JsonValue.Create(k))]),
                },
                cancellation)
            : Task.CompletedTask;

    /// <summary>The named layer, if the caller may change it; the refusal is written when not.</summary>
    /// <param name="context">The request.</param>
    /// <param name="layers">The catalogue.</param>
    /// <param name="name">The layer's name.</param>
    /// <param name="what">What is being attempted, for the refusal.</param>
    /// <param name="cancellation">The caller's.</param>
    /// <returns>The layer, or null.</returns>
    internal static async Task<PublishedLayer?> ManagedLayerAsync(
        HttpContext context, PostgresLayerCatalog layers, string name, string what, CancellationToken cancellation)
    {
        if (await OneNamedLayerAsync(context, layers, name, cancellation).ConfigureAwait(false) is not { } layer)
        {
            return null;
        }

        return await ManagesAsync(context, layer.Owner, layer.Sharing, layer.SharedWith, layer.Definition.Name, what)
            .ConfigureAwait(false)
            ? layer
            : null;
    }

    /// <summary>The named layer, if the caller may read it; a 404 is written when not.</summary>
    /// <param name="context">The request.</param>
    /// <param name="layers">The catalogue.</param>
    /// <param name="name">The layer's name.</param>
    /// <param name="cancellation">The caller's.</param>
    /// <returns>The layer, or null.</returns>
    internal static async Task<PublishedLayer?> ReadableLayerAsync(
        HttpContext context, PostgresLayerCatalog layers, string name, CancellationToken cancellation)
    {
        if (await OneNamedLayerAsync(context, layers, name, cancellation).ConfigureAwait(false) is not { } layer)
        {
            return null;
        }

        return await ReadsAsync(context, layer).ConfigureAwait(false) ? layer : null;
    }

    /// <summary>Whether the caller may change this service; the refusal is written when not.</summary>
    /// <param name="context">The request.</param>
    /// <param name="layers">The catalogue.</param>
    /// <param name="folder">Its folder, or null.</param>
    /// <param name="name">Its name.</param>
    /// <param name="what">What is being attempted, for the refusal.</param>
    /// <param name="cancellation">The caller's.</param>
    /// <returns>Whether they may.</returns>
    internal static async Task<bool> ManagesServiceAsync(
        HttpContext context, PostgresLayerCatalog layers, string? folder, string name, string what, CancellationToken cancellation)
    {
        if (await layers.FindServiceAsync(folder, name, cancellation).ConfigureAwait(false) is not { } service)
        {
            // <b>An image service is a service too</b> — ADR-124. Its row is in the same table and its sharing is set
            // by the same statement; only this lookup, which reads feature services, did not find it, so an image
            // service's scope could not be changed from its page.
            if (context.RequestServices.GetService(typeof(ICoverageCatalog)) is ICoverageCatalog coverages
                && await coverages.FindAsync(folder, name, cancellation).ConfigureAwait(false) is { } coverage)
            {
                return await ManagesAsync(context, coverage.Owner, coverage.Sharing, coverage.SharedWith, name, what)
                    .ConfigureAwait(false);
            }

            // The folder is named, as every other service refusal names it: a service that exists at
            // the root and was asked for in the wrong folder is the mistake this message is for.
            await Refuse(
                context, 404,
                $"No service '{name}'" + (folder is null ? " at the root." : $" in folder '{folder}'."))
                .ConfigureAwait(false);
            return false;
        }

        return await ManagesAsync(context, service.Owner, service.Sharing, service.SharedWith, name, what)
            .ConfigureAwait(false);
    }

    /// <summary>
    /// Whether the caller may read this item's data through an administrative endpoint; writes a
    /// 404 when not — ADR-018 §3b, which these endpoints did not apply.
    /// </summary>
    /// <remarks>
    /// <b>Sharing governs reading, on this surface too.</b> Classifying a layer, previewing its
    /// symbology or measuring a visible range reads the rows, and until 2026-09-16 those endpoints
    /// asked for <c>content:publishFeatures</c> alone — so a publisher could read the value
    /// distribution of a private layer they could not open. Found in the same sweep as
    /// <see cref="ManagesAsync"/>.
    /// </remarks>
    /// <param name="context">The request.</param>
    /// <param name="layer">The layer.</param>
    /// <returns>Whether the caller may proceed.</returns>
    internal static async Task<bool> ReadsAsync(HttpContext context, PublishedLayer layer)
    {
        RequestPrincipal current = context.Features.Get<RequestPrincipal>()!;

        if (LayerAccess.Evaluate(layer.Sharing, layer.Owner, current.Principal, current.Authorization, layer.SharedWith)
                .IsAllowed())
        {
            return true;
        }

        await Refuse(context, 404, $"No layer '{layer.Definition.Name}'.").ConfigureAwait(false);
        return false;
    }

    /// <summary>The sentence a domain exception was thrown with, without what .NET appends to it.</summary>
    /// <remarks>
    /// <b>An argument exception's <c>Message</c> is its sentence plus <c>(Parameter 'x')</c> and, for an
    /// out-of-range one, <c>Actual value was …</c></b> — written for a developer, and it reached an
    /// administrator's screen as part of a refusal (design review 2026-09-24).
    /// </remarks>
    /// <param name="e">The exception.</param>
    /// <returns>The sentence.</returns>
    private static string Sentence(Exception e)
    {
        string message = e.Message;
        int cut = message.IndexOf(" (Parameter '", StringComparison.Ordinal);

        if (cut < 0)
        {
            cut = message.IndexOf("\nActual value was", StringComparison.Ordinal);
        }

        return (cut < 0 ? message : message[..cut]).TrimEnd('\r', '\n', ' ');
    }

    /// <summary>
    /// Refuses a change that would leave no administrator able to sign in with a password this server holds —
    /// ADR-015 §5b: refused by default, and done when the request says <c>leaveNoLocalAdministrator=true</c>, which
    /// is the request naming the consequence. False when the change may go ahead.
    /// </summary>
    /// <remarks>
    /// <b>Not the last-administrator refusal, which stays and is absolute.</b> This one is about the other
    /// administrators being ones a provider signs in: an organisation may mean to have no local password left, and
    /// may say so; what is refused is doing it by accident.
    /// </remarks>
    private static async Task<bool> RefusedAsLastLocalAdministratorAsync(
        HttpContext context, string name, string act, IIdentityStore identity, CancellationToken cancellation)
    {
        if (string.Equals(context.Request.Query["leaveNoLocalAdministrator"].FirstOrDefault(), "true", StringComparison.OrdinalIgnoreCase)
            || await identity.LocalAdministratorsAsync(null, cancellation).ConfigureAwait(false) == 0
            || await identity.LocalAdministratorsAsync(name, cancellation).ConfigureAwait(false) > 0)
        {
            return false;
        }

        await Results.Json(new
        {
            error = new
            {
                code = 409,
                message = $"'{name}' is the last administrator who signs in with a password this server holds. {act} "
                    + "would leave only administrators who sign in through a provider, and when that provider is down "
                    + "or misconfigured nobody could sign in to fix it. Make another local administrator first — or, "
                    + "if having none is what you mean, send the request again with leaveNoLocalAdministrator=true.",
                details = LastLocalAdministrator,
            },
        }, statusCode: 409).ExecuteAsync(context).ConfigureAwait(false);

        return true;
    }

    /// <summary>What a refusal's details say when sending again with <c>leaveNoLocalAdministrator=true</c> would do it.</summary>
    private static readonly string[] LastLocalAdministrator = ["lastLocalAdministrator"];

    private static Task Refuse(HttpContext context, int status, string message) =>
        Results.Json(new { error = new { code = status, message, details = Array.Empty<string>() } }, statusCode: status)
            .ExecuteAsync(context);
}
