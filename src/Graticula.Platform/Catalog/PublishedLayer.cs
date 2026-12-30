using System;
using System.Collections.Immutable;
using System.Collections.Generic;
using Graticula.Catalog;
using Graticula.Geometries;
using Graticula.Platform.Identity;

namespace Graticula.Platform.Catalog;

/// <summary>
/// A layer as the catalogue holds it: its definition, plus how to reach the data.
/// </summary>
/// <remarks>
/// The connection string is separate from <see cref="LayerDefinition"/> because
/// the definition is a Tier 1 domain type that several layers may share a source
/// with, and because a credential should not travel further than it must.
/// </remarks>
public sealed class PublishedLayer
{
    /// <summary>Creates a published layer.</summary>
    public PublishedLayer(
        Guid id,
        LayerDefinition definition,
        string dataSourceName,
        string connectionString,
        GeometryKind? geometryType,
        Guid? owner,
        SharingScope sharing,
        ServiceStatus status,
        long attachmentQuotaBytes = 0,
        Guid serviceId = default,
        int layerIndex = 0,
        string? serviceName = null,
        string? folder = null,
        int? parentIndex = null,
        TimeSpan? cacheLifetime = null,
        ServiceCostCeilings? cost = null,
        string? symbology = null,
        TimeSpan? statementTimeout = null,
        IEnumerable<Guid>? sharedWith = null,
        string? timeField = null,
        IEnumerable<string>? capabilityCeiling = null,
        int? servedSrid = null)
    {
        ArgumentNullException.ThrowIfNull(definition);
        ArgumentException.ThrowIfNullOrWhiteSpace(dataSourceName);
        ArgumentException.ThrowIfNullOrWhiteSpace(connectionString);

        Id = id;
        ServedSrid = servedSrid;
        Cost = cost ?? ServiceCostCeilings.Unset;
        CapabilityCeiling = capabilityCeiling is null ? null : [.. capabilityCeiling];
        StatementTimeout = statementTimeout;
        SharedWith = sharedWith is null ? [] : [.. sharedWith];
        Definition = definition;
        DataSourceName = dataSourceName;
        ConnectionString = connectionString;

        if (geometryType is null != definition.IsTable)
        {
            throw new ArgumentException(
                "A table has no geometry type and a layer must have one (ADR-213).", nameof(geometryType));
        }

        GeometryType = geometryType;
        Owner = owner;
        Sharing = sharing;
        Status = status;
        AttachmentQuotaBytes = attachmentQuotaBytes;
        ServiceId = serviceId;
        LayerIndex = layerIndex;
        ServiceName = serviceName ?? definition.Name;
        Folder = folder;
        ParentIndex = parentIndex;
        CacheLifetime = cacheLifetime;
        Symbology = symbology;
        TimeField = timeField;
    }

    /// <summary>
    /// The column that carries this layer's phenomenon time, or null to derive it.
    /// </summary>
    /// <remarks>
    /// <para>
    /// <b>[Q-129](../../../docs/open-questions.md), and null is the ordinary
    /// answer.</b> With nothing declared the dimension is derived from the schema —
    /// exactly one <c>Date</c> column, or no dimension — which is right for the
    /// layers that have one date and silent for the layers that have several. This
    /// says which one, for the layers where the schema cannot.
    /// </para>
    /// <para>
    /// <b>It is not trusted without looking.</b> A registered table's schema drifts
    /// under us (A-023), so a column declared last month may be gone or may no longer
    /// be a date. The dimension checks the declaration against the fields it was
    /// handed and falls back to the derivation when it does not hold — which is the
    /// same answer the layer had before anything was declared, rather than an error
    /// on a map request nobody can act on.
    /// </para>
    /// </remarks>
    public string? TimeField { get; }

    /// <summary>
    /// The scales this layer draws at, or <see cref="Graticula.Cartography.VisibleScaleRange.Unlimited"/>
    /// when nobody has said — ADR-070.
    /// </summary>
    /// <remarks>
    /// <b>Not in a query's answer.</b> ArcGIS applies a visible range in the client and on a drawn map;
    /// a feature query at any scale returns the same rows, so this changes documents, tiles and images
    /// and never a query.
    /// </remarks>
    public Graticula.Cartography.VisibleScaleRange VisibleRange { get; init; }

    /// <summary>
    /// This layer's canonical symbology document, or null for the generated one.
    /// </summary>
    /// <remarks>
    /// <b>A CIM renderer, and the only authored artefact for appearance</b>
    /// (ADR-052 §3.1, reversing ADR-033 §5a on 2026-09-03). Every protocol face
    /// derives from it on read, which is what stops them drifting apart: there is
    /// nothing to edit separately. <b>This remark said <i>a MapLibre style</i> for
    /// six days after that stopped being true, and it is the remark a new reader of
    /// this column meets first</b> — the reader most able to act on it wrongly, and
    /// the one place in this sweep where the stale sentence had a plausible path to
    /// a defect. Null is the
    /// ordinary case and a real answer — §5b gives an unstyled layer a generated
    /// appearance that is deterministic from its name.
    /// </remarks>
    public string? Symbology { get; }

    /// <summary>
    /// How long this layer's tiles stay fresh, or null for the server default.
    /// </summary>
    /// <remarks>
    /// <b>Null and zero are different answers.</b> Null is <em>nobody has
    /// said</em>; zero is <em>never cache this</em>, which is what an
    /// administrator wants for a layer that changes continuously. Collapsing
    /// them would make it impossible to ask for the second.
    /// </remarks>
    public TimeSpan? CacheLifetime { get; private set; }

    /// <summary>
    /// How long past <see cref="CacheLifetime"/> this layer's tiles may still be served while its source cannot
    /// build them, or null for the server's own figure (<c>Graticula:TileStaleIfErrorHours</c>).
    /// </summary>
    /// <remarks>
    /// <b>ADR-010 §5.1a, owner decision 2026-09-29 (migration 65).</b> Null and zero differ as they do for the
    /// lifetime: zero is <em>never serve this layer stale</em>, for a layer whose old picture would mislead more
    /// than a blank one.
    /// </remarks>
    public TimeSpan? StaleLimit { get; init; }

    /// <summary>
    /// What one request may cost the service this layer belongs to (Q-113).
    /// </summary>
    /// <remarks>
    /// <b>A service-level fact carried on the layer, as sharing and status already
    /// are.</b> The query path resolves a layer and never the service around it, and
    /// the read that produces this layer already joins the service — so carrying it
    /// costs nothing while asking for the service again would cost a round trip. The
    /// SQL that fills it says the same of sharing: <em>from the service, never from
    /// the layer</em>.
    /// </remarks>
    public ServiceCostCeilings Cost { get; }

    /// <summary>
    /// The capability ceiling of the service this layer belongs to, or null when it has none.
    /// </summary>
    /// <remarks>
    /// <para>
    /// <b>Carried for the same reason <see cref="Cost"/> is, and left behind when it was —
    /// [D-179](../../../docs/architecture-debt.md).</b> The two halves of a service's limits
    /// went down to the layer together in every respect except this one: the cost ceilings
    /// arrived and the capability ceiling did not, so the layer document and the write path had
    /// nothing to consult and neither consulted anything. Setting a service to `Query` was
    /// accepted, persisted, shown on the service document — and edits kept working.
    /// </para>
    /// <para>
    /// <b>Null and empty are different.</b> Null is *no ceiling configured*, which restricts
    /// nothing; empty is *this service offers nothing*, which ADR-031 §2a keeps as a legitimate
    /// state — a service that is running and refusing.
    /// </para>
    /// </remarks>
    public IReadOnlyList<string>? CapabilityCeiling { get; }

    /// <summary>
    /// What this layer's service allows one database statement, or null for the pool's bound.
    /// </summary>
    /// <remarks>
    /// <para>
    /// <b>The service's value on the layer, because the layer is what opens a connection.</b>
    /// The same argument as <see cref="Cost"/>, which the catalogue has read off the service row
    /// since migration 17: a limit belongs to the service and is enforced where the work happens.
    /// </para>
    /// <para>
    /// <b>It was stored, reported and never applied until 2026-08-18.</b> ADR-031 §2a has listed
    /// a per-service statement timeout as configurable since the decision, the admin API accepted
    /// it, the console showed it and the `GET` said it back — and no query path read it. Reporting
    /// a limit that is not enforced is the same fault as advertising a `maxRecordCount` a service
    /// does not honour, which ADR-031 §3a already had to correct once. D-67.
    /// </para>
    /// </remarks>
    public TimeSpan? StatementTimeout { get; }

    /// <summary>
    /// Which groups this layer's *service* is shared with — ADR-036.
    /// </summary>
    /// <remarks>
    /// <b>The service's, like <see cref="Sharing"/> and for the same reason.</b> Migration 11 moved
    /// the scope onto the service and `layer.sharing` is vestigial; group shares were never on the
    /// layer at all. A layer carrying its service's answer is what lets the read path decide without
    /// a second lookup.
    /// </remarks>
    public ImmutableArray<Guid> SharedWith { get; }

    /// <summary>The group layer above it, or null when it sits at the top.</summary>
    public int? ParentIndex { get; }

    /// <summary>The service that contains it.</summary>
    public Guid ServiceId { get; }

    /// <summary>
    /// Its number within that service — the <c>{id}</c> in the URL.
    /// </summary>
    /// <remarks>
    /// <b>Assigned once and never reused.</b> A saved web map stores this number,
    /// so renumbering after a layer is removed would silently repoint somebody's
    /// map at different data. Gaps in the sequence are correct.
    /// </remarks>
    public int LayerIndex { get; }

    /// <summary>
    /// The service's name, which is the address — not the layer's own.
    /// </summary>
    /// <remarks>
    /// These were the same string until 2026-08-15, when a service became a
    /// container of layers. They are now different concepts that happen to
    /// coincide for a single-layer service, which is the most common kind, which
    /// is exactly why the distinction needs a name.
    /// </remarks>
    public string ServiceName { get; }

    /// <summary>The service's folder, or null for the root.</summary>
    public string? Folder { get; }

    /// <summary>
    /// The reference the owning service is served in, or null for this layer's own.
    /// </summary>
    /// <remarks>
    /// <b>Carried from the service, for the reason the capability ceiling is — D-179.</b> A
    /// reader holding only a layer has no service to ask, and the served reference decides what
    /// a query with no <c>outSR</c> answers in. One row holds both facts, so both travel; the
    /// ceiling was the case where only one did, and the layer document then advertised something
    /// the write path did not enforce.
    /// <para>
    /// <b>Null is the meaning.</b> It is *this layer's own*, which is what every service did
    /// before migration 39 and what every service still does until somebody chooses otherwise.
    /// </para>
    /// </remarks>
    public int? ServedSrid { get; }

    /// <summary>
    /// The reference this layer is published in: the service's when it named one by code,
    /// and this layer's own otherwise.
    /// </summary>
    /// <remarks>
    /// <para>
    /// <b>The expression [ADR-057](../../../docs/adr/ADR-057-composing-and-publishing-a-service.md)
    /// §5c names, written once.</b> The owner, 2026-09-09: *"wms ve wfs map'in projeksiyonunda
    /// yayınlanacak."* Both map faces were computing it for themselves and both got it wrong the
    /// same way — WFS wrote each feature type's <c>DefaultCRS</c> from the table, WMS wrote a
    /// fixed three regardless of what the service names — which is
    /// [D-179](../../../docs/architecture-debt.md) again from the other side: one fact, two
    /// readers, and neither of them the row.
    /// </para>
    /// <para>
    /// <b>It is not the reprojection decision and must not be used as one.</b> Whether a query
    /// has to transform is a question about where the data *is*, so it is answered against
    /// <see cref="LayerDefinition.Srid"/>; this answers what the server said it would publish
    /// in. The two coincide for every service that has not chosen, which is why the difference
    /// stayed invisible until one did.
    /// </para>
    /// <para>
    /// <b>A written definition falls back to the table's code, deliberately.</b> A service may
    /// name its reference as text rather than as a number (§5m, <see cref="ServedWkt"/>), and
    /// neither <c>wfs:DefaultCRS</c> nor a WMS <c>CRS</c> element has anywhere to put one — both
    /// are authority codes. A document that answered with some other code would be advertising a
    /// reference the service does not serve in, so these two faces publish the one thing they can
    /// still prove. The ArcGIS faces do carry the definition, because a
    /// <c>spatialReference</c> object has a <c>wkt</c> member.
    /// </para>
    /// </remarks>
    public int PublishedSrid => ServedSrid ?? Definition.Srid;

    /// <summary>
    /// The written reference this layer's service is served in, when it named one.
    /// </summary>
    /// <remarks>
    /// <b>Set with <see cref="ServedSrid"/> and never beside it.</b> A service names its
    /// reference by code or by definition — the schema refuses both (migration 41) — so a layer
    /// carrying two would be reporting a row that cannot exist.
    /// </remarks>
    public string? ServedWkt { get; init; }

    /// <summary>
    /// What this layer says about its table's columns that the table does not say — ADR-063.
    /// </summary>
    /// <remarks>
    /// <para>
    /// <b>Empty for almost every layer, and that is the case the read path is written for.</b>
    /// A layer with nothing to say about its columns describes exactly what its table
    /// describes, and <see cref="Graticula.Features.FieldOverrides.Apply"/> returns the
    /// description it was given rather than rebuilding it.
    /// </para>
    /// <para>
    /// <b>Carried on the layer rather than fetched beside it</b>, because the describe cache
    /// already holds a layer's shape for its lifetime and a second lookup would give the two
    /// halves different ages — a field list from one moment labelled by overrides from
    /// another. ADR-063 §6 says these travel with the layer definition and expire with it.
    /// </para>
    /// <para>
    /// <b>An entry naming a column the table does not have is kept, not dropped.</b> It is
    /// inert by design and visible by condition 3: an operator who renamed a column in the
    /// database and lost a label has to be able to find out why, and a read that quietly
    /// discarded the orphan would leave the admin surface nothing to report.
    /// </para>
    /// </remarks>
    public ImmutableArray<FieldOverride> FieldOverrides { get; init; } =
        ImmutableArray<FieldOverride>.Empty;

    /// <summary>
    /// The service this layer's service is a view of, or null — ADR-113. A view layer's table is a PostgreSQL view
    /// over its source layer's, so every read and write already obeys the filter; this says whose rows they are.
    /// </summary>
    public Guid? ViewOf { get; init; }

    /// <summary>A view layer's filter as it was written, or null for none — ADR-113. Enforced by the database.</summary>
    public string? ViewDefinition { get; init; }

    /// <summary>What a join view's layer joins, or null for a layer that joins nothing — ADR-368.</summary>
    public JoinDefinition? Join { get; init; }

    /// <summary>What a view filter writes to name its reader — ADR-300 §5.2, Survey123's spelling.</summary>
    public const string ReaderVariable = "${username}";

    /// <summary>
    /// Whether this is a view whose filter names its reader, so that each reader sees their own rows of it — a
    /// <i>per-reader view</i>, ADR-300 §5.4. Every face that does not read the view per caller — tiles, the cached extent,
    /// thumbnails, HTTP caching, export and analysis — is closed for such a layer.
    /// </summary>
    /// <remarks>
    /// Derived from the recorded filter rather than kept as a flag, so the record and the rule cannot disagree: the
    /// filter text is what the database's view was made from. A repeat's Inbox layer records the filter it was made with
    /// too — the rows whose parent its parent's Inbox shows, to <c>${username}</c> — for the same reason.
    /// </remarks>
    public bool IsPerReader =>
        ViewOf is not null && ViewDefinition is { } filter && filter.Contains(ReaderVariable, StringComparison.Ordinal);

    /// <summary>Whether another service is a view of this layer's service — ADR-113.</summary>
    public bool HasViews { get; init; }

    /// <summary>
    /// The layers that show this one's rows under another service — its views', its source's, its sibling views' —
    /// whose tiles an edit here also empties (ADR-113). Empty for almost every layer.
    /// </summary>
    public ImmutableArray<Guid> ViewLayers { get; init; } = ImmutableArray<Guid>.Empty;

    /// <summary>
    /// Whether its editors may update and delete only the features they added — ADR-115, Portal's ownership-based
    /// access control. The layer's owner and administrators are not bound by it; it needs the creator recorded.
    /// </summary>
    public bool EditOwnOnly { get; init; }

    /// <summary>
    /// Its field groups and contingent values — ADR-312 — or null for none. Kept whole, groups naming a column the table
    /// no longer has included; <see cref="Graticula.Catalog.ContingentValues.Served"/> narrows what a client is given.
    /// </summary>
    public Graticula.Catalog.ContingentValues? ContingentValues { get; init; }

    /// <summary>What the images of this layer of camera points are, as JSON, or null for an ordinary layer — ADR-374.</summary>
    public string? OrientedImagery { get; init; }

    /// <summary>The registered data store the images are read from, or null when they are addresses or attachments.</summary>
    public Guid? ImageStore { get; init; }

    /// <summary>
    /// Where a registered layer keeps its attachments — ADR-207: <see cref="AttachmentPlaces.Source"/> beside its table
    /// in its own database, <see cref="AttachmentPlaces.Datastore"/> in Graticula's, or null for none. A hosted layer
    /// keeps them beside its table whatever this says.
    /// </summary>
    public string? AttachmentsIn { get; init; }

    /// <summary>Whether this layer answers attachments: a hosted one always, a registered one where they were switched on.</summary>
    public bool KeepsAttachments =>
        (Definition.IsHosted || AttachmentsIn is not null) && Join is not { Mode: JoinDefinition.All };

    /// <summary>
    /// The title its publisher gave it, or null — ADR-179. The OGC faces show it in place of the title they compose from
    /// the service's and the layer's names; nothing addresses a layer by it.
    /// </summary>
    public string? Title { get; init; }

    /// <summary>
    /// What the ArcGIS faces call the layer, 2026-10-18: its <see cref="Title"/> when it has one, else its catalogue
    /// name. ArcGIS's layer has a name and no title, and clients address it by index, so the title is the name a person
    /// gave it (Pro's table-of-contents name for a layer Pro published, ADR-191 section 5.7). <b>A label, never an
    /// address</b>: the documents carry the catalogue name beside it as <c>catalogName</c>, and this console's calls
    /// to <c>/admin/layers/{name}</c> use that.
    /// </summary>
    public string DisplayName => Title is { Length: > 0 } title ? title : Definition.Name;

    /// <summary>
    /// Its service's credits — ArcGIS's <c>copyrightText</c> — or null. Carried on the layer because a layer's document is
    /// answered without its service, and an ArcGIS client takes a layer's attribution from the layer's own document.
    /// </summary>
    public string? ServiceCopyrightText { get; init; }

    /// <summary>
    /// Whether its service is sync-enabled — ADR-288, migration 138. Carried on the layer for the reason
    /// <see cref="ServiceCopyrightText"/> is: a layer's document is answered without its service, and says
    /// <c>Sync</c> in its capabilities when the service does.
    /// </summary>
    public bool ServiceSyncEnabled { get; init; }

    /// <summary>
    /// Whether its service's owner turned change tracking on — ADR-311, migration 145. Carried for the same reason as
    /// <see cref="ServiceSyncEnabled"/>: a layer's document says <c>ChangeTracking</c>, and an edit's webhook event carries a
    /// <c>changesUrl</c>, when its service does.
    /// </summary>
    public bool ServiceChangeTracking { get; init; }

    /// <summary>
    /// When its rows last changed through this server — an edit, an append, an overwrite, a truncate, a restore — or null
    /// where nothing has recorded it (migration 127). Not an edit made in the database directly.
    /// </summary>
    public DateTimeOffset? DataChangedAt { get => _dataChangedAt; init => _dataChangedAt = value; }

    private DateTimeOffset? _dataChangedAt;

    /// <summary>Whether the layer's service keeps branch versions — ADR-369.</summary>
    public bool ServiceBranchVersioned { get; init; }

    /// <summary>The layer in the default version, when this one is a named version's; null for every layer read otherwise.</summary>
    public PublishedLayer? DefaultVersion { get; private set; }

    /// <summary>The version this layer is read in, when it is not the default.</summary>
    public Guid? VersionId { get; private set; }

    /// <summary>The layer as a named version has it: the same layer, read from and written to another relation.</summary>
    /// <param name="version">The version.</param>
    /// <param name="definition">The version's relation.</param>
    /// <returns>A copy; this layer is unchanged.</returns>
    /// <remarks>
    /// <b>Its answers are kept by nobody and its age is not said</b>: the layer's lifetime and its last edit are the default
    /// version's, and either would let a client keep one version's rows as another's.
    /// </remarks>
    public PublishedLayer InVersion(Guid version, LayerDefinition definition)
    {
        ArgumentNullException.ThrowIfNull(definition);
        PublishedLayer copy = (PublishedLayer)MemberwiseClone();
        copy.DefaultVersion = this;
        copy.VersionId = version;
        copy.Definition = definition;
        copy.CacheLifetime = TimeSpan.Zero;
        copy._dataChangedAt = null;
        return copy;
    }

    /// <summary>When its fields last changed through this server, or null where nothing has recorded it (migration 127).</summary>
    public DateTimeOffset? SchemaChangedAt { get; init; }

    /// <summary>The catalogue identity.</summary>
    public Guid Id { get; }

    /// <summary>What a provider needs to read it.</summary>
    public LayerDefinition Definition { get; private set; }

    /// <summary>The registered source it came from, for diagnostics.</summary>
    public string DataSourceName { get; }

    /// <summary>The decrypted connection string.</summary>
    public string ConnectionString { get; }

    /// <summary>
    /// The layer's declared geometry type.
    /// </summary>
    /// <remarks>
    /// Declared rather than inferred from the first row, because ArcGIS puts it
    /// in the response header before any feature has been read — and a layer
    /// whose query matches nothing still has a type.
    /// <b>Null for a table</b>, which has no geometry to type — ADR-213; always null exactly when
    /// <see cref="LayerDefinition.GeometryColumn"/> is.
    /// </remarks>
    public GeometryKind? GeometryType { get; }

    /// <summary>Whether this is a table with no geometry — ADR-213.</summary>
    public bool IsTable => Definition.IsTable;

    /// <summary>The geometry type, for a face that draws or serves only layers with geometry.</summary>
    /// <exception cref="InvalidOperationException">This is a table.</exception>
    /// <remarks>
    /// <b>Beside <see cref="LayerDefinition.RequireGeometryColumn()"/> and for the same places</b>: WMS, WFS, the map and
    /// tile faces leave tables out of what they list, so a table reaching one of them is a defect, and this names it
    /// rather than drawing nothing (ADR-213).
    /// </remarks>
    /// <returns>The geometry type.</returns>
    public GeometryKind RequireGeometryType() => GeometryType ?? throw new InvalidOperationException(
        $"'{Definition.Name}' is a table and has no geometry type; it cannot be drawn or served as features with a shape (ADR-213).");

    /// <summary>
    /// Who owns it, or null for a layer registered before ownership existed.
    /// </summary>
    /// <remarks>
    /// Null rather than a default owner. An owner nobody chose is a fact the
    /// audit trail would then repeat, and a private layer with a wrong owner is
    /// readable by the wrong person.
    /// </remarks>
    public Guid? Owner { get; }

    /// <summary>
    /// Who may read it (ADR-018 §3b) — its service's scope, not its own.
    /// </summary>
    /// <remarks>
    /// <b>A layer has no sharing of its own and must not grow one.</b> A service
    /// with three layers and three scopes cannot answer "who may see this
    /// service", and the client asks about the service. Copied from the service
    /// on read so that call sites which reason about a single layer keep working;
    /// the database has one column, on <c>service</c>.
    /// </remarks>
    public SharingScope Sharing { get; }

    /// <summary>Whether it runs at all (ADR-020 §3) — again, its service's.</summary>
    public ServiceStatus Status { get; }

    /// <summary>
    /// How many bytes of attachments this layer may hold.
    /// </summary>
    /// <remarks>
    /// <b>Per layer, and it exists because attachments could not ship without
    /// it</b> — [ADR-013](../../../docs/adr/ADR-013-feature-service-data-model.md)
    /// §4e. The datastore is mandatory and is about to contain arbitrary user
    /// binaries, so its backup size stops being a function of feature count.
    /// One layer must not be able to consume the appliance.
    /// </remarks>
    public long AttachmentQuotaBytes { get; }

    /// <summary>Whether requests for it should be served.</summary>
    public bool IsRunning => Status == ServiceStatus.Started;
}
