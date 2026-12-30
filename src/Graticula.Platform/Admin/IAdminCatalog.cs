using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using Graticula.Geometries;
using Graticula.Platform.Catalog;
using Graticula.Platform.Identity;

namespace Graticula.Platform.Admin;

/// <summary>A registered data source, as the admin API sees it.</summary>
/// <param name="Id">Its catalogue identity.</param>
/// <param name="Name">Its administrator-chosen name.</param>
/// <param name="Kind">The provider kind. Only <c>postgis</c> in v1.</param>
/// <param name="Summary">
/// Host and database, never the credential — see <see cref="IAdminCatalog"/>.
/// </param>
/// <param name="LayerCount">How many published layers depend on it.</param>
public readonly record struct RegisteredDataSource(
    Guid Id, string Name, string Kind, string Summary, int LayerCount);

/// <summary>What is needed to publish a layer.</summary>
/// <param name="Name">The service name, unique across the server.</param>
/// <param name="DataSourceId">Which registered source it reads from.</param>
/// <param name="SchemaName">The schema.</param>
/// <param name="TableName">The table or view.</param>
/// <param name="GeometryColumn">The geometry column.</param>
/// <param name="IdentityColumn">The declared identity column (Q-57).</param>
/// <param name="ObjectIdColumn">
/// A unique integer column for the ArcGIS surface, or null. ADR-013 §2a: a layer
/// without one is servable natively and not through ArcGIS, and saying so at
/// publish time is better than at the first query.
/// </param>
/// <param name="Srid">Its SRID.</param>
/// <param name="GeometryType">Its declared geometry type.</param>
/// <param name="Sharing">Who may read it.</param>
/// <param name="CacheSeconds">
/// How long this layer's tiles stay fresh, or null for the server default.
/// <b>Asked at publish time because that is when somebody knows.</b> D-25 and
/// A-028: volatility is domain knowledge held by whoever is publishing, and the
/// alternative is that it is never set at all — a default nobody chose, applied
/// to a layer somebody could have described in one number.
/// </param>
/// <param name="ParentLayerIndex">
/// A group layer to nest this layer under, or null to put it at the top level.
/// The index must already name a group in the same service; the database
/// enforces it with a foreign key, so a typo is a refusal rather than a layer
/// hanging off nothing.
/// </param>
/// <param name="ServiceName">
/// The service to publish into, or null to give this layer one of its own.
/// <b>Null is the ordinary case and keeps the old behaviour exactly:</b> a layer
/// published on its own becomes a single-layer service named after it, which is
/// what every layer in this catalogue was before 2026-08-15. Naming an existing
/// service adds the layer to it at the next free index — which is how three
/// related layers become one service, as the owner asked for: <em>"a service is
/// a combination of layers."</em>
/// </param>
/// <param name="Folder">
/// <param name="Symbology">
/// How the layer is drawn, as a canonical document — or null to generate an
/// appearance from the geometry.
/// <para>
/// <b>Chosen while composing, ADR-057 §5g.</b> The Publish screen shows a swatch under
/// each layer and draws its preview with it, so the document travels with the
/// composition — a served layer that looked like something else the moment it was
/// published would make the preview a decoration. Null is what every layer carried
/// before that screen existed, and the generated appearance is allowed to improve.
/// </para>
/// </param>
/// The folder to publish into, or null for the default — <c>hosted</c> for the
/// datastore and the root for a registered source, which is what happened for every
/// publish before 2026-08-17. **A folder that does not exist is created**, at the owner's
/// request, and the caller is told so: implicit creation turns a typo into a folder, and
/// the only defence is saying which one was made.
/// </param>
public sealed record LayerPublication(
    string Name,
    Guid DataSourceId,
    string SchemaName,
    string TableName,
    string? GeometryColumn,
    string IdentityColumn,
    string? ObjectIdColumn,
    int Srid,
    GeometryKind? GeometryType,
    SharingScope Sharing,
    string? ServiceName = null,
    int? ParentLayerIndex = null,
    int? CacheSeconds = null,
    string? Folder = null,
    string? Symbology = null)
{
    /// <summary>How the table is read when it is a class of an enterprise geodatabase — ADR-389 — or null.</summary>
    public Graticula.Catalog.GeodatabaseReading? Geodatabase { get; init; }
}

/// <summary>
/// A publish named a data source this server does not have.
/// </summary>
/// <remarks>
/// <para>
/// <b>[D-147](../../../docs/architecture-debt.md): the publish answered 201 and created
/// nothing.</b> The statement that publishes a layer begins by reading the data source, and every
/// insert in it selects from that read. A source id that matches no row makes the whole statement
/// a no-op — no folder, no service, no layer — and the method returned the address it had
/// computed in memory before asking. The caller was told where its layer was; there was no layer.
/// </para>
/// <para>
/// <b>An exception rather than a nullable return, because five call sites assume success.</b>
/// Four of them publish into a source they have just created or just validated and will never see
/// this; the fifth is the admin endpoint, which turns it into a 404 naming the id. A nullable
/// return would have been four places to forget a null check, which is the shape of the defect
/// being repaired.
/// </para>
/// </remarks>
/// <param name="dataSourceId">The id nothing matched.</param>
public sealed class UnknownDataSourceException(Guid dataSourceId)
    : Exception($"There is no data source with id {dataSourceId}, so nothing was published.")
{
    /// <summary>The id nothing matched.</summary>
    public Guid DataSourceId { get; } = dataSourceId;
}

/// <summary>A publish named a service another member owns, and the publisher does not administer content — D-104.</summary>
/// <param name="service">The service's name, which the publisher gave.</param>
public sealed class ServiceOfAnotherException(string service)
    : Exception(
        $"A service named '{service}' belongs to somebody else, so this layer was not added to it. "
        + "Choose another name, or ask its owner.")
{
    /// <summary>The name that was asked for.</summary>
    public string Service { get; } = service;
}

/// <summary>Where a freshly created group layer lives.</summary>
/// <param name="Id">Its catalogue identity.</param>
/// <param name="LayerIndex">Its number within the service — the URL segment.</param>
public readonly record struct GroupLayerAddress(Guid Id, int LayerIndex);

/// <summary>Where a freshly published layer lives.</summary>
/// <param name="Id">Its catalogue identity.</param>
/// <param name="ServiceName">The service it landed in.</param>
/// <param name="LayerIndex">Its number within that service — the URL segment.</param>
/// <param name="Folder">
/// The folder it actually landed in, or null for the root. <b>Returned because it may not
/// be the one that was asked for:</b> hosted data always goes to <c>hosted</c> whatever a
/// request says (owner rule, 2026-08-17), and a caller told only the service name would
/// build the wrong URL and read the 404 as a failed publish.
/// </param>
public readonly record struct PublishedLayerAddress(
    Guid Id,
    string ServiceName,
    int LayerIndex,
    string? Folder = null);

/// <summary>A published layer, as the admin API sees it.</summary>
/// <remarks>
/// <b>It carries its address, and not carrying it was a recorded gap that cost three
/// defects.</b> [ADR-020](../../../docs/adr/ADR-020-admin-surface.md) §2 already said the
/// listing should report the service and the index; until 2026-08-17 it did not, and the
/// console worked the address out by walking the services directory instead. **A stopped
/// service answers 503 to that walk**, so everything built on it silently lost stopped
/// services: the settings page for one drew from nothing, `Save` refused with *"not in the
/// services directory"*, and the service list could not offer a Start button for the one
/// service somebody most wanted to start. Three symptoms, one missing field.
/// </remarks>
/// <param name="Id">Its catalogue identity.</param>
/// <param name="Name">Its service name.</param>
/// <param name="DataSourceName">Which source it reads from.</param>
/// <param name="Qualified">Schema-qualified table.</param>
/// <param name="Sharing">Who may read it.</param>
/// <param name="Owner">Who owns it, or null.</param>
/// <param name="OwnerName">Their name, or null.</param>
/// <param name="ArcGisServable">Whether it has an integer object id.</param>
/// <param name="Status">Whether it runs.</param>
/// <param name="Hosted">
/// Whether the data lives in the datastore. Derived from
/// the data source rather than read from <c>layer.is_hosted</c>, which was
/// written <c>false</c> by every insert and read by nothing
/// (<see href="../../../docs/architecture-debt.md">D-24</see>) until migration 43
/// dropped it (D-33). It was reported so the console could offer a tile control only
/// where there was a tile service (Q-67); that question is <paramref name="Tileable"/>'s
/// since D-264, and hosted is no longer its answer (ADR-066 §9, ADR-095).
/// </param>
/// <param name="Service">The service it is in, without the folder.</param>
/// <param name="Folder">That service's folder, or null for the root.</param>
/// <param name="LayerIndex">Its number within the service — the last URL segment.</param>
/// <param name="TimeField">The column declared as this layer's time, or null to derive it (Q-129).</param>
/// <param name="CacheSeconds">How long its tiles stay fresh, or null for the server's own figure. <b>Zero is not null</b> — see D-159.</param>
/// <param name="MinScale">The largest scale it draws at, 0 or null for no limit (ADR-070).</param>
/// <param name="MaxScale">The smallest scale it draws at, 0 or null for no limit (ADR-070).</param>
/// <param name="Tileable">
/// Whether the tile face answers for it — [D-264](../../../docs/architecture-debt.md). <b>Not
/// <paramref name="Hosted"/>, and that is the whole point of the field.</b> Tiles came only from the
/// datastore until [ADR-066](../../../docs/adr/ADR-066-geoparquet-layers-read-by-duckdb.md) §9, and a
/// GeoParquet layer is never hosted — so a console asking `hosted` told an operator their layer had no
/// tile cache while its tiles were being cached. <c>VectorTileEndpoints.Tileable</c> is the same rule on
/// the serving side — and since [ADR-095](../../../docs/adr/ADR-095-registered-postgis-layers-serve-vector-tiles.md)
/// both ask <see cref="TileSources.Tiled"/>, so a registered PostGIS layer is tileable here as it is there.
/// </param>
/// <param name="Kind">
/// Its source's kind — <see cref="DataSourceKinds"/>. On the end and defaulted, so every construction written
/// before it keeps compiling; read by the listing to say how closely the layer's tiles follow its data
/// (<see cref="TileSources.CoherenceOf"/>, ADR-010 §6b).
/// </param>
/// <param name="Title">What the OGC faces call it, or null for its name (ADR-179).</param>
/// <param name="DenseTile">The densest tile it was drawn into past its range's measure, or null — D-267.</param>
/// <param name="GeometryType">
/// Its declared geometry kind as <c>layer.geometry_type</c> stores it (<c>Point</c>, <c>Polygon</c>, …), or null for a
/// table — so a caller choosing among point layers reads one listing rather than every layer's document (ADR-326).
/// </param>
public readonly record struct AdminLayer(
    Guid Id,
    string Name,
    string DataSourceName,
    string Qualified,
    SharingScope Sharing,
    Guid? Owner,
    string? OwnerName,
    bool ArcGisServable,
    ServiceStatus Status,
    bool Hosted,
    string Service,
    string? Folder,
    int LayerIndex,
    string? TimeField = null,
    int? CacheSeconds = null,
    double? MinScale = null,
    double? MaxScale = null,
    bool Tileable = false,
    string Kind = DataSourceKinds.PostGis,
    string? Title = null,
    DenseTile? DenseTile = null,
    string? GeometryType = null)
{
    /// <summary>Its address in the services directory, without the host.</summary>
    public string Address =>
        $"/rest/services/{(Folder is null ? "" : Folder + "/")}{Service}/FeatureServer/{LayerIndex}";
}

/// <summary>
/// A tile this server drew a layer into with more features than a visible range is measured for — D-267.
/// </summary>
/// <remarks>
/// <b>A suggestion, never a change.</b> Owner decision 2026-10-29: when a layer's data grows past its range, the
/// server says so beside the range and offers the measurement; it does not tighten the range, because an
/// administrator may have chosen to draw it at every scale. <paramref name="Kept"/> is that administrator saying
/// so, and only a tile twice as dense says it again.
/// </remarks>
/// <param name="Level">The tile's level.</param>
/// <param name="X">Its column.</param>
/// <param name="Y">Its row.</param>
/// <param name="Features">How many of the layer's features it held.</param>
/// <param name="Noted">When it was drawn.</param>
/// <param name="Kept">Whether an administrator kept the range as it is after reading it.</param>
public sealed record DenseTile(int Level, int X, int Y, int Features, DateTimeOffset Noted, bool Kept = false);

/// <summary>
/// A folder in the services directory, and what is in it.
/// </summary>
/// <remarks>
/// <b>A folder is a thing, not a string, since migration 18.</b> It was a text column on
/// the service, so it existed only while something was in it — an empty folder could not
/// be made and the last service leaving deleted it. The owner asked for both halves on
/// 2026-08-17: publish into a named folder, and make one first if you want to. <c>hosted</c>
/// is one of these rather than a rule beside them: *"hosted da bir folder."*
/// </remarks>
/// <param name="Name">Its name, in the case somebody typed.</param>
/// <param name="Services">How many feature services are in it.</param>
/// <param name="SystemServices">How many services with no layers — the geometry service.</param>
/// <param name="Layers">How many layers, across those services.</param>
/// <param name="Registered">
/// Whether the register holds a row for it. False means it exists only because a service
/// points at it, which the read path unions in deliberately — migration 18 adds no foreign
/// key yet, and a folder vanishing from the directory because a row is missing would be
/// worse than the inconsistency.
/// </param>
public readonly record struct AdminFolder(
    string Name,
    int Services,
    int SystemServices,
    int Layers,
    bool Registered)
{
    /// <summary>Whether anything is in it, and therefore whether it may be removed.</summary>
    public bool IsEmpty => Services == 0 && SystemServices == 0;
}

/// <summary>
/// A feature layer inside a service, named and numbered.
/// </summary>
/// <remarks>
/// Deliberately not an <see cref="AdminLayer"/>: this answers "which layer, and at what URL
/// segment", and carrying the whole layer would invite a caller to read sharing or status off
/// it — both of which belong to the service now (migration 11), and reading them from a layer
/// is the mistake D-57 was.
/// </remarks>
/// <param name="Name">Its service name, which is what the status endpoints take.</param>
/// <param name="LayerIndex">Its number within the service — the last URL segment.</param>
public readonly record struct AdminServiceCover(string Name, int LayerIndex);

/// <summary>
/// A feature service, and what it holds.
/// </summary>
/// <remarks>
/// <b>The counts are the point.</b> A service is a container, and until 2026-08-17
/// nothing could see an empty one: publishing creates a service implicitly,
/// unpublishing the last layer leaves it behind, and no listing anywhere reported it —
/// <c>/admin/layers</c> lists layers and <c>/admin/services</c> lists the system
/// services, which are a different table. So the ordinary residue of a day's work was
/// invisible, which is half of why <see href="../../../docs/architecture-debt.md">D-48</see>
/// went unnoticed: the missing delete had nothing to be missing from.
/// </remarks>
/// <param name="Id">Its catalogue identity.</param>
/// <param name="Name">Its name within its folder.</param>
/// <param name="Folder">Its folder, or null for the root.</param>
/// <param name="Kind">What it serves — <c>FeatureServer</c> for everything created here.</param>
/// <param name="Sharing">Who may read it.</param>
/// <param name="Status">Started or stopped.</param>
/// <param name="Description">What it is for, or null.</param>
/// <param name="OwnerName">Who owns it, or null when the principal is gone.</param>
/// <param name="Layers">How many feature layers it holds.</param>
/// <param name="Groups">How many group layers it holds.</param>
/// <param name="Cover">
/// One of its feature layers — the lowest-numbered — or null when it holds none.
/// <b>Two things need a member rather than a container.</b> A picture of a service has to be
/// drawn from a layer's data, because a service holds no geometry of its own; and status is
/// still addressed by layer name, which is the residue of the layer-scoped API that
/// <see href="../../../docs/architecture-debt.md">D-57</see> came out of. Reported here so a
/// caller with the listing can do both without walking the services directory to find out
/// what is inside — which is what the console did, and which cannot see a stopped service at
/// all, since a stopped service answers 503 to the walk.
/// </param>
/// <param name="Updated">
/// When it last changed. <b>Optional at the end because it is a listing fact and not an identity
/// one</b> — every caller that had this record before still compiles, and the one that needs to sort
/// *most recently changed first* stops having to ask per service.
/// </param>
/// <param name="Created">When it was published.</param>
public readonly record struct AdminService(
    Guid Id,
    string Name,
    string? Folder,
    string Kind,
    SharingScope Sharing,
    ServiceStatus Status,
    string? Description,
    string? OwnerName,
    int Layers,
    int Groups,
    AdminServiceCover? Cover = null,
    DateTimeOffset Updated = default,
    DateTimeOffset Created = default)
{
    /// <summary>Its address in the directory: <c>folder/name</c>, or just the name.</summary>
    public string Qualified => Folder is null ? Name : $"{Folder}/{Name}";

    /// <summary>
    /// Whether it holds nothing, and may therefore be removed.
    /// </summary>
    /// <remarks>
    /// <para>
    /// <b>An image service holds a coverage and no layers, so counting layers called
    /// every one of them empty.</b> The SQL sweep was taught about coverages on
    /// 2026-08-21 and stopped deleting them; this flag was not, so the console went on
    /// listing them under *remove empty services* — offering a destructive action for
    /// something it would then decline to remove. A button that lists a thing and does
    /// not act on it teaches an operator that the button is unreliable, which is worse
    /// than either behaviour on its own.
    /// </para>
    /// <para>
    /// <b>Decided on the kind rather than on a coverage count.</b> Adding a fourth
    /// number to this record would mean every caller that builds an
    /// <see cref="AdminService"/> has to know how to count coverages, and the one that
    /// forgets writes zero — which is the `is_hosted` mistake `PostgresLayerCatalog`
    /// records at length. The kind is already carried and already true.
    /// </para>
    /// </remarks>
    public bool IsEmpty =>
        Layers == 0
        && Tables == 0
        && Groups == 0
        && !string.Equals(Kind, "ImageServer", StringComparison.OrdinalIgnoreCase);

    /// <summary>
    /// How many tables it holds — ADR-213 — counted apart from <see cref="Layers"/>, which are the ones with geometry.
    /// </summary>
    /// <remarks>
    /// <b>In <see cref="IsEmpty"/> too</b>: a service of tables only holds data, and the sweep of empty services must not
    /// offer to remove it.
    /// </remarks>
    public int Tables { get; init; }
}

/// <summary>
/// Whatever already occupies a folder and a name, for the screen that is about to ask for it.
/// </summary>
/// <remarks>
/// <para>
/// <b>[ADR-057](../../../docs/adr/ADR-057-composing-and-publishing-a-service.md) §5e, and the
/// shape of this record is the whole of that decision.</b> A name already taken by somebody else
/// is refused; a name already taken by <i>you</i> is offered as a replacement <i>naming what is
/// there</i> — so the two facts that turn a refusal into a decision, how many layers it holds
/// and when it was published, are carried here rather than fetched in a second call the screen
/// would have to make while somebody is typing.
/// </para>
/// <para>
/// <b>The owner is a principal id and not a name, because the comparison is an authorization
/// one.</b> <see cref="AdminService"/> carries <c>OwnerName</c>, which is what a listing draws,
/// and two principals may be renamed into each other's display names — matching on that would
/// decide <i>may I overwrite this</i> on a string somebody can change.
/// </para>
/// </remarks>
/// <param name="Id">The service occupying the address.</param>
/// <param name="Name">Its name as it is spelled in the catalogue, which may differ in case.</param>
/// <param name="Folder">Its folder, or null for the root.</param>
/// <param name="Owner">Who owns it, or null when the principal that published it is gone.</param>
/// <param name="OwnerName">Their display name, for the sentence the screen writes.</param>
/// <param name="Layers">How many feature layers it holds.</param>
/// <param name="Groups">How many group layers it holds.</param>
/// <param name="Published">When it was published.</param>
public readonly record struct ServiceAtAddress(
    Guid Id,
    string Name,
    string? Folder,
    Guid? Owner,
    string? OwnerName,
    int Layers,
    int Groups,
    DateTimeOffset Published);

/// <summary>
/// What happened, or did not, when something was asked to be deleted.
/// </summary>
/// <remarks>
/// <b>Three outcomes rather than a bool, because two of them are refusals with
/// different answers.</b> Absent is a 404 and the caller may have the wrong name;
/// occupied is a 409 and the caller has to empty it first. Collapsing them would tell
/// an operator their service does not exist when it does, which sends them looking in
/// the wrong place.
/// </remarks>
public enum Removal
{
    /// <summary>There is no such service, group, or folder.</summary>
    Absent,

    /// <summary>It still holds something, and deleting it would take that with it.</summary>
    Occupied,

    /// <summary>Gone.</summary>
    Removed,
}

/// <summary>
/// A layer and the symbology stored against it.
/// </summary>
/// <remarks>
/// <b>The geometry travels with it because the conversion needs it.</b> A paint
/// property means different things on a fill and on a circle, so ADR-033's reader
/// refuses a style authored for the wrong geometry — and it can only do that if
/// whoever reads the layer also reads what shape it holds.
/// </remarks>
/// <param name="Name">The layer name.</param>
/// <param name="ServiceName">The service holding it, for the URL a caller builds.</param>
/// <param name="Geometry">What it holds, which decides what a paint property means.</param>
/// <param name="Symbology">The canonical document, or null for the generated appearance.</param>
/// <param name="ServiceFolder">
/// The service's folder, or null for the root, so a caller that goes on to the service's own
/// routes can address it: the name alone reaches every folder's service of that name
/// ([D-275](../../../docs/architecture-debt.md)).
/// </param>
public readonly record struct SymbolisedLayer(
    string Name,
    string ServiceName,
    GeometryKind Geometry,
    string? Symbology,
    string? ServiceFolder = null);

/// <summary>
/// A service and the style stored against it.
/// </summary>
/// <param name="Name">Its name.</param>
/// <param name="Folder">Its folder, or null for the root.</param>
/// <param name="SourceLayers">The layer names a style may draw.</param>
/// <param name="Style">The stored default style, or null for the generated one.</param>
/// <param name="Id">
/// Its catalogue id, which every write after the ownership check addresses — D-276's rule, that a check
/// and the write it guards name one row.
/// </param>
/// <param name="StyleName">
/// What the default style is called — ADR-094 — or null when there is no stored default. A default
/// stored through the <c>/style</c> route, which has no name, is called <c>default</c>.
/// </param>
public readonly record struct StyledService(
    string Name,
    string? Folder,
    IReadOnlyList<string> SourceLayers,
    string? Style,
    Guid Id = default,
    string? StyleName = null);

/// <summary>
/// One of a service's named styles, as stored — ADR-094.
/// </summary>
/// <param name="Name">Its name, spelled as it was first stored.</param>
/// <param name="Style">The document, byte for byte.</param>
/// <param name="IsDefault">Whether it is the one <c>resources/styles/root.json</c> serves.</param>
/// <param name="UpdatedAt">When it was last written, when the store knows.</param>
public sealed record StoredStyle(string Name, string Style, bool IsDefault, DateTimeOffset? UpdatedAt);

/// <summary>What storing a named style did — ADR-094.</summary>
public enum StyleWrite
{
    /// <summary>The service is gone.</summary>
    NoService,

    /// <summary>A new style would pass the per-service bound; nothing was written.</summary>
    TooMany,

    /// <summary>A new style, beside the default.</summary>
    Added,

    /// <summary>A new style, which became the default because the service had none.</summary>
    AddedAsDefault,

    /// <summary>A style of that name was there and was replaced.</summary>
    Replaced,

    /// <summary>
    /// A style of that name was there, not as the default, and the service had no default, so it became one.
    /// </summary>
    ReplacedAsDefault,
}

/// <summary>What choosing a service's default style did — ADR-094.</summary>
public enum DefaultStyleChange
{
    /// <summary>The service is gone.</summary>
    NoService,

    /// <summary>No style of that name is stored.</summary>
    NoSuchStyle,

    /// <summary>It already was the default; nothing moved.</summary>
    Unchanged,

    /// <summary>The default is now the named style, or the generated one.</summary>
    Changed,
}

/// <summary>
/// One of a service's sprite sheets, as stored — ADR-092.
/// </summary>
/// <param name="PixelRatio">1, or 2 for the <c>@2x</c> sheet.</param>
/// <param name="Index">The index as it was uploaded, byte for byte.</param>
/// <param name="Image">The picture, or null when the read did not ask for it.</param>
/// <param name="ImageBytes">How large the picture is, whether or not it was read.</param>
/// <param name="Width">The picture's width in pixels, from its header.</param>
/// <param name="Height">The picture's height in pixels, from its header.</param>
/// <param name="UpdatedAt">When it was last uploaded.</param>
/// <remarks>
/// <b>The picture is optional because only one route draws it.</b> The index answers every other
/// question — which icons exist, for the style check and the admin read-back — and the picture is up
/// to eight megabytes; a read that does not need it does not carry it. The size comes from the
/// header the validator already read, so the read-back can say it without the bytes.
/// </remarks>
public sealed record StoredSprite(
    int PixelRatio,
    string Index,
    byte[]? Image,
    int ImageBytes,
    int Width,
    int Height,
    DateTimeOffset UpdatedAt);

/// <summary>One table a published layer depends on.</summary>
/// <param name="Layer">The layer's name, for a message a person reads.</param>
/// <param name="Schema">Its schema.</param>
/// <param name="Table">Its table.</param>
/// <remarks>
/// <b>Not <c>SourceTable</c>, which is taken</b> — that one is what a probe found in a database, with
/// a geometry column and an object-id candidate. This is the other direction: what a layer we have
/// already published needs to be there.
/// </remarks>
public readonly record struct LayerTable(string Layer, string Schema, string Table)
{
    /// <summary>Schema and table, in the form the probe reports.</summary>
    public string Qualified => $"{Schema}.{Table}";
}

/// <summary>
/// The write side of the catalogue.
/// </summary>
/// <remarks>
/// <para>
/// Separate from <c>PostgresLayerCatalog</c>, which the request path uses to
/// read. ADR-019 §4 keeps a seam between the catalogue domain and the runtime
/// domain, and the first thing that erodes such a seam is one interface that
/// both serving and administration reach for.
/// </para>
/// <para>
/// <b>A connection string never leaves here in the clear, and never enters an
/// audit record.</b> Registering a data source is the one operation that carries
/// a credential, and <see cref="RegisteredDataSource.Summary"/> exists so that
/// listing sources shows host and database without showing the password. An
/// audit log that leaks what it audits is a new place to steal from.
/// </para>
/// </remarks>
public interface IAdminCatalog
{
    /// <summary>Registers a data source, sealing its credential.</summary>
    /// <param name="name">An administrator-chosen name.</param>
    /// <param name="kind">The provider kind.</param>
    /// <param name="connectionString">The credential, in the clear. Sealed before it is stored.</param>
    /// <param name="cancellationToken">Cancellation.</param>
    /// <returns>The new source's id.</returns>
    Task<Guid> RegisterDataSourceAsync(
        string name, string kind, string connectionString, CancellationToken cancellationToken);

    /// <summary>
    /// Replaces a registered source's connection string, and optionally its name.
    /// </summary>
    /// <param name="id">Which source.</param>
    /// <param name="name">A new name, or null to keep the current one.</param>
    /// <param name="connectionString">The new connection, in the clear.</param>
    /// <param name="cancellationToken">Cancellation.</param>
    /// <returns>True when a row was updated; false when there is no such source.</returns>
    /// <remarks>
    /// <para>
    /// <b>This did not exist until 2026-08-19, and its absence was found by the owner trying to use
    /// it.</b> A registered database could be created and listed and never corrected: a moved host, a
    /// new port, a rotated password all meant registering a second source and republishing every layer
    /// on the first. The connection string is the one field a deployment is *certain* to have to change
    /// eventually, and it was the one field with no way to change it.
    /// </para>
    /// <para>
    /// <b>Re-sealed with the current key, not re-encrypted with the old one.</b> The row carries its
    /// own <c>key_version</c>, so an update is also the one moment a source's secret can migrate
    /// forward to a rotated key — and writing it under the old version would leave a row that has been
    /// touched and still depends on a key somebody is retiring.
    /// </para>
    /// <para>
    /// <b>The kind is not a parameter.</b> A PostGIS source cannot become something else: every layer
    /// on it carries SQL this provider wrote. Changing that is deleting the source and registering
    /// another, which the caller can do and which makes what happens to the layers visible.
    /// </para>
    /// </remarks>
    Task<bool> UpdateDataSourceAsync(
        Guid id, string? name, string connectionString, CancellationToken cancellationToken);

    /// <summary>
    /// Removes a registered source, but only while nothing is published on it.
    /// </summary>
    /// <param name="id">Which source.</param>
    /// <param name="cancellationToken">Cancellation.</param>
    /// <returns>True when a row was removed; false when there is no such source.</returns>
    /// <remarks>
    /// <b>Refused while it holds layers, by the database rather than by politeness.</b> `layer` has a
    /// foreign key to `data_source`, so a delete with layers on it raises `23503` — and that is the
    /// right place for the rule to live, because it holds against any route to the table. The caller
    /// turns it into a sentence; nothing here cascades. Unpublishing a layer has consequences of its
    /// own (it purges tiles and forgets a remembered shape) and they should not happen as a side effect
    /// of tidying a list.
    /// </remarks>
    Task<bool> RemoveDataSourceAsync(Guid id, CancellationToken cancellationToken);

    /// <summary>
    /// Which tables the layers on one data source depend on.
    /// </summary>
    /// <param name="dataSourceId">Which source.</param>
    /// <param name="cancellationToken">Cancellation.</param>
    /// <returns>One entry per layer, with the table it reads.</returns>
    /// <remarks>
    /// <b>For the one caller that has to know before it writes:</b> replacing a connection string
    /// points every layer on that source at a different database, and the honest check is whether
    /// their tables are in it. <see cref="AdminLayer"/> deliberately does not carry the schema and
    /// table — it is a listing for a screen — so this asks the question directly rather than widening
    /// a record that thirty callers already use.
    /// </remarks>
    Task<IReadOnlyList<LayerTable>> TablesOnAsync(
        Guid dataSourceId, CancellationToken cancellationToken);

    /// <summary>
    /// Makes sure the datastore is registered as a source, and returns it.
    /// </summary>
    /// <param name="connectionString">The datastore's connection, in the clear.</param>
    /// <param name="cancellationToken">Cancellation.</param>
    /// <returns>The datastore source's id.</returns>
    /// <remarks>
    /// <para>
    /// <b>Registered by the server at startup, not by an administrator.</b>
    /// [ADR-019](../../../docs/adr/ADR-019-portal-server-split.md) fuses the
    /// datastore into the product and [Q-69] makes it mandatory, so it is not a
    /// thing somebody chooses to add — it is already there, and asking them to
    /// register it would be asking them to re-enter a credential the server
    /// already holds.
    /// </para>
    /// <para>
    /// <b>Idempotent, and it re-seals the credential each time.</b> The
    /// connection can change between restarts — a new password, a new host in a
    /// container rebuild — and a datastore row pointing at yesterday's address
    /// would make every hosted layer unreadable while looking correctly
    /// registered.
    /// </para>
    /// </remarks>
    Task<Guid> EnsureDatastoreAsync(string connectionString, CancellationToken cancellationToken);

    /// <summary>Lists registered data sources, without their credentials.</summary>
    Task<IReadOnlyList<RegisteredDataSource>> ListDataSourcesAsync(
        CancellationToken cancellationToken);

    /// <summary>Reads back a source's connection string, for probing it.</summary>
    /// <remarks>
    /// Deliberately explicit rather than folded into the listing. Decrypting a
    /// credential is a thing a caller should have to ask for by name, so that
    /// every place it happens is greppable.
    /// </remarks>
    Task<string?> ConnectionStringOfAsync(Guid dataSourceId, CancellationToken cancellationToken);

    /// <summary>Publishes a layer, owned by the given principal.</summary>
    /// <remarks>
    /// <b>Returns the address, not just the id.</b> The caller needs to tell
    /// somebody where the layer now is, and since a service is a container of
    /// layers that address is a service name plus an index — neither of which
    /// the caller can compute, because the index depends on what was already in
    /// the service when this ran.
    /// </remarks>
    /// <param name="publication">What to publish.</param>
    /// <param name="owner">Who will own it.</param>
    /// <param name="cancellationToken">Cancellation.</param>
    /// <returns>Where the layer landed.</returns>
    Task<PublishedLayerAddress> PublishLayerAsync(
        LayerPublication publication, Guid owner, CancellationToken cancellationToken);

    /// <summary>Sets how long a layer's tiles stay fresh.</summary>
    /// <param name="layerId">The layer, by catalogue id.</param>
    /// <param name="seconds">Seconds, or null to fall back to the server default.</param>
    /// <param name="cancellationToken">Cancellation.</param>
    /// <returns>Whether the layer existed.</returns>
    /// <remarks>
    /// <para>
    /// <b>No purge afterwards, deliberately.</b> Changing how long a tile stays
    /// fresh does not make any cached byte wrong — it changes when the next read
    /// decides an entry is stale. Purging would throw away a seeded pyramid to
    /// apply a number that does not affect content, which is the same reasoning
    /// [ADR-010](../../../docs/adr/ADR-010-caching.md) §5.1 gets right for
    /// sharing changes and would get wrong here.
    /// </para>
    /// <para>
    /// <b>By id since [D-276](../../../docs/architecture-debt.md).</b> It took the layer's name, and a
    /// name is not unique ([D-109](../../../docs/architecture-debt.md)): the endpoint resolved one
    /// layer — <c>?service=</c> chooses among several — asked whether the caller owned <em>that</em>
    /// one, and this then wrote every layer of the name in every service.
    /// </para>
    /// </remarks>
    Task<bool> SetCacheLifetimeAsync(
        Guid layerId, int? seconds, CancellationToken cancellationToken);

    /// <summary>
    /// Sets how long past its lifetime a layer's tile may be served while its source cannot build it —
    /// ADR-010 §5.1a, owner decision 2026-09-29.
    /// </summary>
    /// <param name="layerId">The layer, by catalogue id — D-276.</param>
    /// <param name="seconds">Seconds, zero for never, or null for the server's own limit.</param>
    /// <param name="cancellationToken">Cancellation.</param>
    /// <returns>Whether the layer existed.</returns>
    /// <remarks>
    /// <b>No purge, for <see cref="SetCacheLifetimeAsync"/>'s reason:</b> how long an old tile may stand in for a
    /// new one changes nothing a cached byte says.
    /// </remarks>
    Task<bool> SetStaleLimitAsync(
        Guid layerId, int? seconds, CancellationToken cancellationToken);

    /// <summary>
    /// Sets how many megabytes of the tile cache a service may hold — ADR-010 §3, owner decision 2026-09-29.
    /// </summary>
    /// <param name="serviceId">The service, by catalogue id — D-275: the endpoint resolved it by folder and name.</param>
    /// <param name="megabytes">The quota, or null for none.</param>
    /// <param name="cancellationToken">Cancellation.</param>
    /// <returns>Whether the service existed.</returns>
    /// <remarks>
    /// <b>Nothing is evicted by setting it.</b> The quota is applied as the service's next tile is written, which
    /// is when a service can go over it; an administrator who lowers it sees the service's tiles fall to 90% of
    /// it as the map is used, not in one sweep that races the requests.
    /// </remarks>
    Task<bool> SetTileCacheQuotaAsync(
        Guid serviceId, int? megabytes, CancellationToken cancellationToken);

    /// <summary>Declares which column carries a layer's time, or clears the declaration.</summary>
    /// <param name="layerId">The layer, by catalogue id.</param>
    /// <param name="field">The column, or null to go back to deriving it.</param>
    /// <param name="cancellationToken">Cancellation.</param>
    /// <returns>Whether the layer was found.</returns>
    /// <remarks>
    /// <para>
    /// <b>[Q-129](../../../docs/open-questions.md), and the column is not checked
    /// here.</b> A registered table's schema drifts under us (A-023), so a
    /// declaration that is valid at the moment it is written can stop being valid
    /// without anybody touching this row. The endpoint checks it against the layer's
    /// fields and says so; the dimension checks it again on every read and falls back
    /// to the derivation. Storing it unchecked is what lets a publisher declare a
    /// column ahead of a schema change instead of after it.
    /// </para>
    /// <para>
    /// <b>By id since [D-276](../../../docs/architecture-debt.md).</b> It took the layer's name, and a
    /// name is not unique ([D-109](../../../docs/architecture-debt.md)): the endpoint resolved one
    /// layer — <c>?service=</c> chooses among several — asked whether the caller owned <em>that</em>
    /// one, and this then wrote every layer of the name in every service.
    /// </para>
    /// </remarks>
    Task<bool> SetTimeFieldAsync(
        Guid layerId, string? field, CancellationToken cancellationToken);

    /// <summary>Stores the title a layer is shown by, or clears it — ADR-179.</summary>
    /// <param name="id">The layer — by id, because a name may belong to layers in several services.</param>
    /// <param name="title">The title, already trimmed and checked, or null to show the composed one again.</param>
    /// <param name="cancellationToken">Cancellation.</param>
    /// <returns>Whether the layer was found.</returns>
    Task<bool> SetLayerTitleAsync(Guid id, string? title, CancellationToken cancellationToken);

    /// <summary>Stores the scales a layer draws at — ADR-070.</summary>
    /// <param name="id">The layer — by id, because a name may belong to layers in several services.</param>
    /// <param name="minScale">The largest scale it draws at, 0 for no limit.</param>
    /// <param name="maxScale">The smallest scale it draws at, 0 for no limit.</param>
    /// <param name="cancellationToken">Cancellation.</param>
    /// <returns>Whether the layer was found.</returns>
    Task<bool> SetVisibleRangeAsync(
        Guid id, double minScale, double maxScale, CancellationToken cancellationToken);

    /// <summary>
    /// Notes a tile drawn denser than a visible range is measured for — D-267. Stored only when the layer has no
    /// note, a sparser one, or one an administrator kept that this tile at least doubles; setting the range clears it.
    /// </summary>
    /// <param name="id">The layer.</param>
    /// <param name="tile">What was drawn.</param>
    /// <param name="cancellationToken">Cancellation.</param>
    /// <returns>Whether the note was stored.</returns>
    Task<bool> NoteDenseTileAsync(Guid id, DenseTile tile, CancellationToken cancellationToken);

    /// <summary>Records that an administrator read the note and kept the range as it is — D-267.</summary>
    /// <param name="id">The layer.</param>
    /// <param name="cancellationToken">Cancellation.</param>
    /// <returns>Whether the layer had a note to keep.</returns>
    Task<bool> KeepVisibleRangeAsync(Guid id, CancellationToken cancellationToken);

    /// <summary>Records how a layer's table is read when it is a class of an enterprise geodatabase — ADR-389.</summary>
    /// <param name="layerId">The layer.</param>
    /// <param name="reading">How, or null for a plain table.</param>
    /// <param name="cancellationToken">Cancels the write.</param>
    /// <returns>Whether a layer was updated.</returns>
    Task<bool> SetGeodatabaseAsync(
        Guid layerId, Graticula.Catalog.GeodatabaseReading? reading, CancellationToken cancellationToken);

    /// <summary>
    /// Replaces a layer's per-column overrides — ADR-063.
    /// </summary>
    /// <param name="layerId">The layer, by identity.</param>
    /// <param name="fieldOverrides">The whole list; entries that say nothing are not stored.</param>
    /// <param name="cancellationToken">Cancels the write.</param>
    /// <returns>Whether a layer was updated.</returns>
    /// <remarks>
    /// <b>By identity rather than by name</b>, because a layer's name is not unique across
    /// services since migration 40 — one table may be published into several — and a write
    /// keyed by name would relabel every one of them. The caller has already resolved which
    /// layer it means; this does not guess again.
    /// </remarks>
    Task<bool> SetFieldOverridesAsync(
        Guid layerId,
        IReadOnlyList<Graticula.Catalog.FieldOverride> fieldOverrides,
        CancellationToken cancellationToken);

    /// <summary>
    /// Replaces a layer's field groups and contingent values — ADR-312 — or removes them with null or an empty one.
    /// </summary>
    /// <param name="layerId">The layer, by identity.</param>
    /// <param name="values">The whole definition; the caller has checked it against the layer's columns.</param>
    /// <param name="cancellationToken">Cancels the write.</param>
    /// <returns>Whether a layer was updated.</returns>
    Task<bool> SetContingentValuesAsync(
        Guid layerId,
        Graticula.Catalog.ContingentValues? values,
        CancellationToken cancellationToken);

    /// <summary>Makes a layer an oriented imagery layer, changes what it says of its images, or makes it ordinary again — ADR-374.</summary>
    /// <param name="layerId">The layer.</param>
    /// <param name="properties">ArcGIS's <c>orientedImageryProperties</c>, checked by the caller, or null.</param>
    /// <param name="imageStore">The registered data store its images are read from, or null.</param>
    /// <param name="cancellationToken">Cancels the write.</param>
    /// <returns>Whether a layer was updated.</returns>
    Task<bool> SetOrientedImageryAsync(
        Guid layerId, string? properties, Guid? imageStore, CancellationToken cancellationToken);

    /// <summary>
    /// Creates a feature service with no layers, and its item — ADR-257 §11: the portal's <c>createService</c>, which
    /// ArcGIS clients fill afterwards with <c>addToDefinition</c>.
    /// </summary>
    /// <param name="name">Its name within the folder.</param>
    /// <param name="folder">Its folder; <c>hosted</c> for every service this is called for.</param>
    /// <param name="owner">Who owns it.</param>
    /// <param name="cancellationToken">Cancellation.</param>
    /// <returns>Its id, or null when a service of that name is already there.</returns>
    /// <remarks>
    /// <b>Back, with one caller, by owner decision of 2026-11-02</b> (<i>"Boş servise izin ver"</i>). It went on
    /// 2026-09-06 with ADR-057 condition 4 because a method that makes an empty service and has no caller is that
    /// rule with a longer fuse; it returns because the ArcGIS API for Python's <c>create_service</c> and
    /// <c>create_view</c> make the service first and its layers second, and refusing the first refused both.
    /// It is private, as everything new is, and the item is written in the same statement (ADR-056 §6).
    /// </remarks>
    Task<Guid?> CreateEmptyServiceAsync(
        string name,
        string folder,
        Guid owner,
        CancellationToken cancellationToken);

    /// <summary>Creates a group layer inside a service.</summary>
    /// <param name="folder">The service's folder, or null for the root.</param>
    /// <param name="serviceName">The service's name.</param>
    /// <param name="name">What to call the group.</param>
    /// <param name="parentLayerIndex">A group to nest it under, or null.</param>
    /// <param name="cancellationToken">Cancellation.</param>
    /// <returns>Where it landed, or null when there is no such service.</returns>
    /// <remarks>
    /// <b>A group holds no data, so creating one is metadata and nothing else.</b>
    /// It cannot fail partway: there is no table to make and none to clean up if
    /// the catalogue write is refused.
    /// </remarks>
    Task<GroupLayerAddress?> CreateGroupLayerAsync(
        string? folder,
        string serviceName,
        string name,
        int? parentLayerIndex,
        CancellationToken cancellationToken);

    /// <summary>Lists published layers.</summary>
    Task<IReadOnlyList<AdminLayer>> ListLayersAsync(CancellationToken cancellationToken);

    /// <summary>Finds a service and the layer names a style may draw.</summary>
    /// <param name="folder">Its folder, or null for the root.</param>
    /// <param name="name">The service name within that folder.</param>
    /// <param name="cancellationToken">Cancellation.</param>
    /// <returns>The service, or null.</returns>
    /// <remarks>
    /// <b>[D-275](../../../docs/architecture-debt.md): addressed by folder and name, because a name
    /// alone is not an address.</b> <c>service_name_in_folder_ci</c> makes a name unique within its
    /// folder and nowhere else, and this lookup and the writes below it matched the name alone — so
    /// with <c>a/roads</c> and <c>b/roads</c> both published, the handler checked who owned the
    /// first row it was given and the write then touched both. Null means the root, never *any
    /// folder*: a lookup that searched every folder is the defect, not a convenience.
    /// </remarks>
    Task<StyledService?> FindServiceForStyleAsync(
        string? folder, string name, CancellationToken cancellationToken);

    /// <summary>
    /// Stores a style against a service, or clears it.
    /// </summary>
    /// <remarks>
    /// <b>Validated before it gets here.</b> This writes what it is given; the
    /// checks live in <c>StyleDocument</c> where the caller can be told which
    /// line is wrong.
    /// </remarks>
    /// <param name="folder">The service's folder, or null for the root.</param>
    /// <param name="name">The service name within that folder.</param>
    /// <param name="style">The document, or null to go back to the default.</param>
    /// <param name="cancellationToken">Cancellation.</param>
    /// <returns>True when a service was found and written.</returns>
    Task<bool> SetStyleAsync(
        string? folder, string name, string? style, CancellationToken cancellationToken);

    /// <summary>
    /// Every style a service carries, the default first — ADR-094.
    /// </summary>
    /// <param name="serviceId">The service's id, from <see cref="FindServiceForStyleAsync"/>.</param>
    /// <param name="cancellationToken">Cancellation.</param>
    /// <returns>The styles; empty when there are none.</returns>
    Task<IReadOnlyList<StoredStyle>> ListStylesAsync(Guid serviceId, CancellationToken cancellationToken);

    /// <summary>
    /// Stores a named style, replacing one of that name — ADR-094.
    /// </summary>
    /// <param name="serviceId">The service's id, after the ownership check asked about it.</param>
    /// <param name="name">The name, already checked by <c>StyleNames</c>.</param>
    /// <param name="style">The document, already checked by <c>StyleDocument</c>.</param>
    /// <param name="most">How many styles, the default among them, the service may carry after the write.</param>
    /// <param name="cancellationToken">Cancellation.</param>
    /// <returns>What happened.</returns>
    /// <remarks>
    /// <b>A service with no default takes the first style stored as its default</b>, whatever it is
    /// called — which is what the <c>/style</c> route always did, and what keeps that route an alias
    /// for "the default style" rather than a second meaning.
    /// </remarks>
    Task<StyleWrite> SetNamedStyleAsync(
        Guid serviceId, string name, string style, int most, CancellationToken cancellationToken);

    /// <summary>Removes a named style, the default included — ADR-094.</summary>
    /// <param name="serviceId">The service's id.</param>
    /// <param name="name">The name, compared without case.</param>
    /// <param name="cancellationToken">Cancellation.</param>
    /// <returns>True when a style was removed.</returns>
    /// <remarks>
    /// <b>Removing the default promotes nothing.</b> <c>root.json</c> goes back to the generated style,
    /// as it did before there were names, and the other styles stay where they are; choosing which of
    /// them is the new default is a decision, and this does not make it on the caller's behalf.
    /// </remarks>
    Task<bool> DeleteNamedStyleAsync(Guid serviceId, string name, CancellationToken cancellationToken);

    /// <summary>
    /// Makes a stored style the default, or makes the generated style the default again — ADR-094.
    /// </summary>
    /// <param name="serviceId">The service's id.</param>
    /// <param name="name">The style to serve at <c>root.json</c>, or null for the generated one.</param>
    /// <param name="cancellationToken">Cancellation.</param>
    /// <returns>What happened.</returns>
    /// <remarks>
    /// <b>A swap, in one transaction.</b> The chosen document moves into <c>service.style</c> and the old
    /// default moves out to its own row under its own name, so no style is lost and no instant has two
    /// defaults or a default a reader cannot find.
    /// </remarks>
    Task<DefaultStyleChange> SetDefaultStyleAsync(
        Guid serviceId, string? name, CancellationToken cancellationToken);

    /// <summary>
    /// A service's sprite sheets, without their pictures — ADR-092.
    /// </summary>
    /// <param name="folder">The service's folder, or null for the root.</param>
    /// <param name="name">The service name, matched as <see cref="FindServiceForStyleAsync"/> matches it.</param>
    /// <param name="cancellationToken">Cancellation.</param>
    /// <returns>Each stored sheet, ratio 1 first; empty when there are none or no such service.</returns>
    Task<IReadOnlyList<StoredSprite>> ListSpritesAsync(
        string? folder, string name, CancellationToken cancellationToken);

    /// <summary>
    /// The stored symbology of each of a service's layers that has one — ADR-099.
    /// </summary>
    /// <param name="serviceId">The service.</param>
    /// <param name="cancellationToken">Cancellation.</param>
    /// <returns>The documents, in layer order; a layer with none is left out.</returns>
    /// <remarks>
    /// <b>For the style check, which has to know the icons the served sprite sheet carries.</b> Since ADR-099
    /// that is the uploaded sheet's icons and the pictures the layers draw, and the second half is in these
    /// documents.
    /// </remarks>
    Task<IReadOnlyList<string>> ListLayerSymbologiesAsync(Guid serviceId, CancellationToken cancellationToken);

    /// <summary>
    /// One of a service's sprite sheets, with or without its picture — ADR-092.
    /// </summary>
    /// <param name="folder">The service's folder, or null for the root.</param>
    /// <param name="name">The service name.</param>
    /// <param name="pixelRatio">1, or 2 for the <c>@2x</c> sheet.</param>
    /// <param name="withImage">Whether to read the picture's bytes.</param>
    /// <param name="cancellationToken">Cancellation.</param>
    /// <returns>The sheet, or null when that ratio is not stored.</returns>
    Task<StoredSprite?> FindSpriteAsync(
        string? folder, string name, int pixelRatio, bool withImage, CancellationToken cancellationToken);

    /// <summary>
    /// Stores one of a service's sprite sheets, replacing that ratio's if there is one.
    /// </summary>
    /// <remarks>
    /// <b>Validated before it gets here</b>, as a style is: the checks live in <c>SpriteSheet</c>,
    /// where the caller can be told which icon is wrong. The table's constraints repeat the bounds.
    /// </remarks>
    /// <param name="folder">The service's folder, or null for the root.</param>
    /// <param name="name">The service name.</param>
    /// <param name="pixelRatio">1, or 2 for the <c>@2x</c> sheet.</param>
    /// <param name="index">The index, as it was uploaded.</param>
    /// <param name="image">The picture.</param>
    /// <param name="cancellationToken">Cancellation.</param>
    /// <returns>True when a service was found and written.</returns>
    Task<bool> SetSpriteAsync(
        string? folder,
        string name,
        int pixelRatio,
        string index,
        byte[] image,
        CancellationToken cancellationToken);

    /// <summary>Removes every sprite sheet a service has.</summary>
    /// <param name="folder">The service's folder, or null for the root.</param>
    /// <param name="name">The service name.</param>
    /// <param name="cancellationToken">Cancellation.</param>
    /// <returns>How many sheets were removed.</returns>
    Task<int> DeleteSpritesAsync(string? folder, string name, CancellationToken cancellationToken);

    /// <summary>
    /// Removes every service that holds nothing, and reports which.
    /// </summary>
    /// <remarks>
    /// <para>
    /// <b>D-54's cheaper half, and the half that needs no new fact.</b> Publishing a
    /// layer creates the service that holds it, and unpublishing the last layer leaves
    /// that service behind — so an estate accumulates empty containers advertised in
    /// the directory as feature services with no layers. The row rejected automatic
    /// removal for a good reason: a service created by a publish and one created
    /// deliberately were the same row, and nothing records which, so deleting on unpublish
    /// would either take away a container somebody made on purpose or need a column that
    /// exists to support a convenience. <b>Nothing creates one deliberately since
    /// 2026-09-06</b> — ADR-057 condition 4 retired <c>POST /admin/featureservices</c> — so
    /// every empty service is now residue by construction. That does not make automatic
    /// removal right: an estate migrated from before that day still holds containers
    /// somebody meant, and a sweep that asks is correct either way. <b>Since 2026-11-02 the
    /// portal's <c>createService</c> makes one deliberately again</b> (ADR-257 §11), and
    /// an ArcGIS client fills it with <c>addToDefinition</c> a moment later — so an empty
    /// service is residue or a service waiting for its layers, and the sweep's
    /// asking-first is what keeps the second from being taken for the first.
    /// </para>
    /// <para>
    /// <b>An operator-initiated sweep guesses about neither.</b> It says what it will
    /// remove, the operator decides, and a container somebody meant to keep is kept by
    /// not pressing the button. That is why the names come back rather than a count.
    /// </para>
    /// <para>
    /// <b>The geometry service cannot be swept, and not because this remembers to
    /// exclude it.</b> It holds no layers by design, so a sweep that counted layers
    /// would be exactly wrong about it — but it lives in <c>system_service</c>, a
    /// different table, and this deletes from <c>service</c>. The safety is structural
    /// rather than a condition somebody has to keep writing, which is the difference
    /// between a rule and a habit.
    /// </para>
    /// </remarks>
    /// <param name="cancellationToken">Cancellation.</param>
    /// <returns>The qualified names of the services removed, in order.</returns>
    Task<IReadOnlyList<string>> SweepEmptyServicesAsync(CancellationToken cancellationToken);

    /// <summary>Finds a layer and the symbology stored against it.</summary>
    /// <param name="layerId">The layer, by catalogue id — resolved from its name first, where an
    /// ambiguous name is refused rather than guessed (D-109).</param>
    /// <param name="cancellationToken">Cancellation.</param>
    /// <returns>The layer, or null.</returns>
    Task<SymbolisedLayer?> FindLayerForSymbologyAsync(
        Guid layerId, CancellationToken cancellationToken);

    /// <summary>
    /// Stores a canonical symbology document against a layer, or clears it.
    /// </summary>
    /// <remarks>
    /// <para>
    /// <b>Normalised and validated before it gets here</b>, by
    /// <c>SymbologyConversion.Read</c> — which is also where the losses are collected,
    /// because the caller is the only one who can be told about them. This writes what
    /// it is given, byte for byte, so that what comes back out is what went in.
    /// </para>
    /// <para>
    /// <b>By id since [D-276](../../../docs/architecture-debt.md).</b> It took the layer's name, and a
    /// name is not unique ([D-109](../../../docs/architecture-debt.md)): the endpoint resolved one
    /// layer — <c>?service=</c> chooses among several — asked whether the caller owned <em>that</em>
    /// one, and this then wrote every layer of the name in every service.
    /// </para>
    /// </remarks>
    /// <param name="layerId">The layer, by catalogue id.</param>
    /// <param name="canonical">The document, or null for the generated appearance.</param>
    /// <param name="cancellationToken">Cancellation.</param>
    /// <returns>True when a layer was found and written.</returns>
    Task<bool> SetSymbologyAsync(
        Guid layerId, string? canonical, CancellationToken cancellationToken);

    /// <summary>
    /// Stores what a service is configured to offer — a ceiling, never a grant.
    /// </summary>
    /// <remarks>
    /// <b>Writes all four fields, including the nulls.</b> ADR-031 makes null mean
    /// *unset*, so a partial write would leave a service in a state the caller did
    /// not ask for and could not see: an operator clearing the ceiling expects the
    /// column cleared, not left as it was. The whole set is replaced.
    /// </remarks>
    /// <param name="name">The service name within its folder.</param>
    /// <param name="folder">Its folder, or null for the root.</param>
    /// <param name="limits">The configuration to store.</param>
    /// <param name="cancellationToken">Cancellation.</param>
    /// <returns>True when a service was found and written.</returns>
    Task<bool> SetServiceCapabilitiesAsync(
        string name,
        string? folder,
        ServiceCapabilityLimits limits,
        CancellationToken cancellationToken);

    /// <summary>
    /// Reads back what a service is configured to offer.
    /// </summary>
    /// <remarks>
    /// <para>
    /// <b>Added 2026-08-17, because the write had no read and the console was
    /// pretending otherwise.</b> Every settings control was drawn from nothing and
    /// then explained itself in prose; the one thing an operator needs to know before
    /// changing a ceiling is what the ceiling is now. There was no route that could
    /// say, so the console asked <c>GET …/capabilities</c>, got <c>405</c>, and
    /// reported it in a corner.
    /// </para>
    /// <para>
    /// Null is returned for a service that does not exist, which is different from a
    /// service with nothing configured — that one answers with every field unset, and
    /// the distinction is what lets the caller tell "not found" from "no ceiling".
    /// </para>
    /// </remarks>
    /// <param name="name">The service name within its folder.</param>
    /// <param name="folder">Its folder, or null for the root.</param>
    /// <param name="cancellationToken">Cancellation.</param>
    /// <returns>What is stored, or null when there is no such service.</returns>
    Task<ServiceCapabilityLimits?> FindServiceCapabilitiesAsync(
        string name,
        string? folder,
        CancellationToken cancellationToken);

    /// <summary>Every folder, from the register and from what services point at.</summary>
    /// <param name="cancellationToken">Cancellation.</param>
    /// <returns>The folders, ordered by name.</returns>
    Task<IReadOnlyList<AdminFolder>> ListFoldersAsync(CancellationToken cancellationToken);

    /// <summary>
    /// Makes a folder, so something can be published into it later.
    /// </summary>
    /// <remarks>
    /// <b>Idempotent by name, case-insensitively</b>, because that is how every folder
    /// lookup resolves and because a publish that creates its folder on the way must not
    /// race a person creating the same one. The answer says whether this call made it.
    /// </remarks>
    /// <param name="name">What to call it.</param>
    /// <param name="owner">Who made it, or null.</param>
    /// <param name="cancellationToken">Cancellation.</param>
    /// <returns>True when this call created it; false when it was already there.</returns>
    Task<bool> CreateFolderAsync(string name, Guid? owner, CancellationToken cancellationToken);

    /// <summary>
    /// Deletes a folder, but only while nothing is in it.
    /// </summary>
    /// <remarks>
    /// <b>Both tables count.</b> A folder holding only the geometry service looks empty to
    /// a query over <c>service</c> alone, and deleting it would take the folder out from
    /// under a URL that still answers. The same argument as a service that holds only a
    /// group layer.
    /// </remarks>
    /// <param name="name">The folder.</param>
    /// <param name="cancellationToken">Cancellation.</param>
    /// <returns>What happened, and what is in the way if it was refused.</returns>
    Task<(Removal Outcome, int Services, int SystemServices)> DeleteFolderAsync(
        string name,
        CancellationToken cancellationToken);

    /// <summary>Every feature service, with what each one holds.</summary>
    /// <param name="cancellationToken">Cancellation.</param>
    /// <returns>The services, ordered by folder then name.</returns>
    Task<IReadOnlyList<AdminService>> ListServicesAsync(CancellationToken cancellationToken);

    /// <summary>Whether an item has this id, whoever may see it and whatever kind it is.</summary>
    /// <param name="id">The id.</param>
    /// <param name="cancellationToken">Cancellation.</param>
    /// <returns>Whether it is in use among the items this organization's connection reads.</returns>
    Task<bool> IsItemIdUsedAsync(Guid id, CancellationToken cancellationToken);

    /// <summary>Moves a service's change stamp, without changing anything else.</summary>
    /// <param name="serviceId">The service, by catalogue id.</param>
    /// <param name="cancellationToken">Cancellation.</param>
    /// <returns>Whether the service was found.</returns>
    /// <remarks>
    /// <para>
    /// <b>[ADR-058](../../../docs/adr/ADR-058-the-datastore-schema-is-edited-from-the-screen.md)
    /// §5g.</b> A hosted layer's schema changes in the datastore and nothing in the catalogue
    /// describes its shape — §5f — so there is no row to update and, without this, no sign
    /// anywhere that the service is not what it was. ArcGIS moves a timestamp on the item for
    /// exactly this reason; here the service row's <c>updated_at</c> is already what a listing
    /// reads, so nothing new is stored.
    /// </para>
    /// <para>
    /// <b>Its own method rather than a flag on something else.</b> Every other write here moves
    /// the stamp as a side effect of changing a column; this is the one act whose whole content
    /// is *something about this service is different now*, and hiding it inside an unrelated
    /// update would make the next reader look for the change it made.
    /// </para>
    /// <para>
    /// <b>By id since [D-275](../../../docs/architecture-debt.md).</b> It took a bare name and
    /// stamped every service of that name in every folder, so changing one hosted layer's schema
    /// marked a same-named service elsewhere as changed too. The one caller holds the layer, and the
    /// layer carries its service's id — the shape [D-109](../../../docs/architecture-debt.md) gave
    /// <see cref="UnpublishLayerAsync"/> for the same reason.
    /// </para>
    /// </remarks>
    Task<bool> TouchServiceAsync(Guid serviceId, CancellationToken cancellationToken);

    /// <summary>
    /// Records that these layers' data, schema or both changed now, through this server — what a layer document states as
    /// ArcGIS's <c>editingInfo</c> (the ArcGIS veteran's review of 2026-11-03).
    /// </summary>
    /// <param name="layerIds">The layers, a view's included.</param>
    /// <param name="data">Whether their rows changed.</param>
    /// <param name="schema">Whether their fields changed.</param>
    /// <param name="cancellationToken">Cancellation.</param>
    /// <returns>The work.</returns>
    Task MarkLayersChangedAsync(IReadOnlyCollection<Guid> layerIds, bool data, bool schema, CancellationToken cancellationToken);

    /// <summary>What already occupies a folder and a name, or null when nothing does.</summary>
    /// <param name="folder">The folder, or null for the root.</param>
    /// <param name="name">The name being asked about.</param>
    /// <param name="cancellationToken">Cancellation.</param>
    /// <returns>The service at that address, or null.</returns>
    /// <remarks>
    /// <para>
    /// <b>One query rather than a listing, and [ADR-057](../../../docs/adr/ADR-057-composing-and-publishing-a-service.md)
    /// condition 1 is why it is written this way before anybody has measured it.</b> §5e asks for
    /// a check while somebody types, and the two implementations of that are a request per
    /// keystroke against an index and <see cref="ListServicesAsync"/> filtered in the browser.
    /// The second is free to write and gets slower with every service a deployment publishes —
    /// on a full server it carries every row of the catalogue to answer a question about one.
    /// </para>
    /// <para>
    /// <b>Matched the way the index is built.</b> <c>service_name_in_folder_ci</c> is on
    /// <c>(coalesce(lower(folder), ''), lower(name))</c>, so this predicate is that expression
    /// and nothing else — a lookup shaped differently from the constraint it is predicting can
    /// answer *free* about a name the insert will then refuse, which is the worst of the three
    /// possible answers because it is discovered after the composition is finished.
    /// </para>
    /// </remarks>
    Task<ServiceAtAddress?> FindServiceAtAsync(
        string? folder, string name, CancellationToken cancellationToken);

    /// <summary>
    /// Deletes a service, but only while it is empty.
    /// </summary>
    /// <remarks>
    /// <para>
    /// <b>Refused while it holds layers or groups, rather than cascading.</b> A cascade
    /// here would unpublish layers as a side effect of a call about their container —
    /// and unpublishing has consequences of its own: it purges tiles and forgets a
    /// remembered shape. An operator who wants that should ask for it per layer, where
    /// the response tells them the table was not touched.
    /// </para>
    /// <para>
    /// The common case is the empty one, and it is why this exists: publishing creates
    /// a service implicitly and unpublishing the last layer leaves it behind, so a
    /// working estate accumulates empty services that nothing could remove
    /// (<see href="../../../docs/architecture-debt.md">D-48</see>).
    /// </para>
    /// </remarks>
    /// <param name="name">The service name within its folder.</param>
    /// <param name="folder">Its folder, or null for the root.</param>
    /// <param name="cancellationToken">Cancellation.</param>
    /// <returns>What happened, and what it still holds if it was refused.</returns>
    Task<(Removal Outcome, int Layers, int Groups)> DeleteServiceAsync(
        string name,
        string? folder,
        CancellationToken cancellationToken);

    /// <summary>
    /// Deletes a group layer, but only while nothing is nested under it.
    /// </summary>
    /// <remarks>
    /// <b>Children are not reparented, and that is the same argument as above.</b>
    /// Moving a layer to the root as a side effect of deleting the group above it
    /// changes where a saved web map finds it, silently. The refusal names how many
    /// children there are so the operator can move them deliberately.
    /// </remarks>
    /// <param name="name">The service name.</param>
    /// <param name="folder">Its folder, or null for the root.</param>
    /// <param name="index">The group's layer index — the number in the URL.</param>
    /// <param name="cancellationToken">Cancellation.</param>
    /// <returns>What happened, and how many children if it was refused.</returns>
    Task<(Removal Outcome, int Children)> DeleteGroupLayerAsync(
        string name,
        string? folder,
        int index,
        CancellationToken cancellationToken);

    /// <summary>
    /// Sets a service's sharing scope, and says what it was.
    /// </summary>
    /// <param name="serviceName">The service.</param>
    /// <param name="folder">Its folder, or null for the root.</param>
    /// <param name="sharing">The new scope.</param>
    /// <param name="cancellationToken">Cancellation.</param>
    /// <returns>The scope it had, or null when there is no such service.</returns>
    /// <remarks>
    /// <para>
    /// <b>The service is the thing that has a sharing scope, and until 2026-08-18 there was no way
    /// to say so.</b> <see cref="SetSharingAsync"/> takes a <em>layer</em> name and writes the
    /// owning service's scope — correct since migration 11, and reachable only through a layer.
    /// So a service with three layers had three routes to one setting, which is
    /// <see href="../architecture-debt.md">D-61</see>'s shape; and a service with **no** layers had
    /// none at all. Server creates empty services, so Server could create a private thing whose
    /// scope nothing could change. Found by trying it.
    /// </para>
    /// <para>
    /// <b>Folder-qualified, because a name is not unique.</b> Two folders may each hold a service
    /// called <c>parcels</c>, and the layer route sidestepped that only because layer names are
    /// unique. This one cannot.
    /// </para>
    /// </remarks>
    Task<SharingScope?> SetServiceSharingAsync(
        string serviceName,
        string? folder,
        SharingScope sharing,
        CancellationToken cancellationToken);

    /// <summary>What a service's owner has set for it: the edits it offers and whether it is protected from deletion.</summary>
    /// <param name="serviceName">The service.</param>
    /// <param name="folder">Its folder, or null for the root.</param>
    /// <param name="cancellationToken">Cancellation.</param>
    /// <returns>The owner's choices and the administrator's ceiling beside them, or null when there is no such service.</returns>
    Task<ServiceStewardship?> FindStewardshipAsync(string serviceName, string? folder, CancellationToken cancellationToken);

    /// <summary>Sets the edits a service offers, inside its ceiling; null returns to the ceiling alone (ADR-102).</summary>
    /// <returns>True when the service exists.</returns>
    Task<bool> SetEditingOfferedAsync(string serviceName, string? folder, IReadOnlyList<string>? operations, CancellationToken cancellationToken);

    /// <summary>Protects a service from deletion, or stops protecting it (ADR-102).</summary>
    /// <returns>True when the service exists.</returns>
    Task<bool> SetDeleteProtectedAsync(string serviceName, string? folder, bool protectedFromDeletion, CancellationToken cancellationToken);

    /// <summary>Sets the OGC faces a service has turned off (ADR-166).</summary>
    /// <returns>True when the service exists.</returns>
    Task<bool> SetOgcOffAsync(string serviceName, string? folder, IReadOnlyList<string> off, CancellationToken cancellationToken);

    /// <summary>Sets the fees and access constraints a service's OGC documents state; null states none (ADR-167).</summary>
    /// <returns>True when the service exists.</returns>
    Task<bool> SetOgcTermsAsync(string serviceName, string? folder, string? fees, string? accessConstraints, CancellationToken cancellationToken);

    /// <summary>Sets a service's INSPIRE settings as stored JSON; null makes it not an INSPIRE service (ADR-172).</summary>
    /// <returns>True when the service exists.</returns>
    Task<bool> SetOgcInspireAsync(string serviceName, string? folder, string? settings, CancellationToken cancellationToken);

    /// <summary>
    /// Makes a freshly published service a view of another — ADR-113: records its source, gives each of its layers the
    /// source layer's number, and keeps each filter as it was written.
    /// </summary>
    /// <param name="viewServiceId">The view's service.</param>
    /// <param name="sourceServiceId">The source's service.</param>
    /// <param name="layers">Each view layer: its id, the source layer's index it takes, and its filter or null.</param>
    /// <param name="cancellationToken">Cancellation.</param>
    /// <param name="join">For a join view (ADR-368), the joined service and how the rows meet; null otherwise.</param>
    Task MakeViewAsync(
        Guid viewServiceId,
        Guid sourceServiceId,
        IReadOnlyList<(Guid LayerId, int LayerIndex, string? Definition)> layers,
        CancellationToken cancellationToken,
        (Guid ServiceId, JoinDefinition Definition)? join = null);

    /// <summary>Sets whether a layer's editors change only the features they added — ADR-115.</summary>
    /// <param name="layerId">The layer.</param>
    /// <param name="editOwnOnly">On or off.</param>
    /// <param name="cancellationToken">Cancellation.</param>
    /// <returns>Whether the layer exists.</returns>
    Task<bool> SetEditOwnOnlyAsync(Guid layerId, bool editOwnOnly, CancellationToken cancellationToken);

    /// <summary>Sets where a registered layer keeps its attachments, or null for none — ADR-207.</summary>
    /// <param name="layerId">The layer.</param>
    /// <param name="place">A word of <c>AttachmentPlaces</c>, or null.</param>
    /// <param name="cancellationToken">Cancellation.</param>
    /// <returns>Whether the layer exists.</returns>
    Task<bool> SetAttachmentsInAsync(Guid layerId, string? place, CancellationToken cancellationToken);

    /// <summary>Replaces one view layer's filter as written — ADR-113. The PostgreSQL view is the host's to remake.</summary>
    /// <param name="layerId">The view layer.</param>
    /// <param name="definition">The filter, or null for every row.</param>
    /// <param name="cancellationToken">Cancellation.</param>
    /// <returns>Whether the layer exists.</returns>
    Task<bool> SetViewDefinitionAsync(Guid layerId, string? definition, CancellationToken cancellationToken);

    /// <summary>Replaces a service's tags — ADR-111.</summary>
    /// <param name="serviceName">The service.</param>
    /// <param name="folder">Its folder, or null.</param>
    /// <param name="tags">The tags, already normalised.</param>
    /// <param name="cancellationToken">Cancellation.</param>
    /// <returns>Whether the service exists.</returns>
    Task<bool> SetServiceTagsAsync(string serviceName, string? folder, IReadOnlyList<string> tags, CancellationToken cancellationToken);

    /// <summary>Gives one service to another member — Portal's *Change owner* for one item.</summary>
    /// <param name="serviceName">The service.</param>
    /// <param name="folder">Its folder, or null.</param>
    /// <param name="receiver">The member who receives it, by name.</param>
    /// <param name="cancellationToken">Cancellation.</param>
    /// <returns>What happened.</returns>
    Task<Graticula.Platform.Catalog.OwnerChange> ChangeServiceOwnerAsync(
        string serviceName, string? folder, string receiver, CancellationToken cancellationToken);

    /// <summary>Replaces a service's description, addressed by folder and name.</summary>
    /// <param name="serviceName">The service.</param>
    /// <param name="folder">Its folder, or null for the root.</param>
    /// <param name="description">The new text, or null to clear it.</param>
    /// <param name="cancellationToken">Cancellation.</param>
    /// <returns>True when the service exists and was changed.</returns>
    /// <remarks>
    /// <b>2026-09-30: the column existed and nothing wrote it after publishing.</b> The item page said
    /// <i>No description. A service with one is easier to find</i> and offered no way to give it one; the
    /// only writer was the publish composition. Portal edits an item's summary and description from its
    /// page, and so does Studio now.
    /// </remarks>
    Task<bool> SetServiceDescriptionAsync(
        string serviceName,
        string? folder,
        string? description,
        CancellationToken cancellationToken);

    /// <summary>Replaces a service item's title, addressed by folder and name (ADR-260).</summary>
    /// <param name="serviceName">The service.</param>
    /// <param name="folder">Its folder, or null for the root.</param>
    /// <param name="title">The new title, already checked: not blank, at most a web map title's length.</param>
    /// <param name="cancellationToken">Cancellation.</param>
    /// <returns>True when the service exists and was changed.</returns>
    /// <remarks>
    /// <b>The item's, never the service's name.</b> The name is the service's address — every URL, every web map and
    /// every client that saved one holds it — and a Portal item's title was never that address.
    /// </remarks>
    Task<bool> SetServiceTitleAsync(
        string serviceName,
        string? folder,
        string title,
        CancellationToken cancellationToken);

    /// <summary>Replaces a service's credits — ArcGIS's <c>copyrightText</c> — addressed by folder and name.</summary>
    /// <param name="serviceName">The service.</param>
    /// <param name="folder">Its folder, or null for the root.</param>
    /// <param name="credits">The new text, or null to clear it.</param>
    /// <param name="cancellationToken">Cancellation.</param>
    /// <returns>True when the service exists and was changed.</returns>
    Task<bool> SetServiceCreditsAsync(
        string serviceName,
        string? folder,
        string? credits,
        CancellationToken cancellationToken);

    /// <summary>Changes a service's sharing scope, addressed by one of its layers.</summary>
    /// <param name="layerId">A layer in the service, by catalogue id.</param>
    /// <param name="sharing">The new scope.</param>
    /// <param name="cancellationToken">Cancellation.</param>
    /// <returns>The layer as it was before, or null if there is no such layer.</returns>
    /// <remarks>
    /// <para>
    /// <b>By id since [D-276](../../../docs/architecture-debt.md).</b> It took the layer's name, and a
    /// name is not unique ([D-109](../../../docs/architecture-debt.md)): the endpoint resolved one
    /// layer — <c>?service=</c> chooses among several — asked whether the caller owned <em>that</em>
    /// one, and this then wrote every layer of the name in every service.
    /// </para>
    /// <para>
    /// <b>This one was the dangerous member of the family</b>, because what it writes is who may
    /// read: a publisher owning <c>a/roads</c> could name it with <c>?service=</c> and publish
    /// every other service holding a layer called <c>roads</c>.
    /// </para>
    /// </remarks>
    Task<AdminLayer?> SetSharingAsync(
        Guid layerId, SharingScope sharing, CancellationToken cancellationToken);

    /// <summary>Starts or stops a service (ADR-020 §3).</summary>
    /// <param name="layerId">A layer in the service, by catalogue id.</param>
    /// <param name="status">The new status.</param>
    /// <param name="cancellationToken">Cancellation.</param>
    /// <returns>The status it had before, or null if there is no such layer.</returns>
    /// <remarks>
    /// <para>
    /// <b>By id since [D-276](../../../docs/architecture-debt.md).</b> It took the layer's name, and a
    /// name is not unique ([D-109](../../../docs/architecture-debt.md)): the endpoint resolved one
    /// layer — <c>?service=</c> chooses among several — asked whether the caller owned <em>that</em>
    /// one, and this then wrote every layer of the name in every service.
    /// </para>
    /// </remarks>
    Task<ServiceStatus?> SetStatusAsync(
        Guid layerId, ServiceStatus status, CancellationToken cancellationToken);

    /// <summary>Removes a published layer. The data is untouched.</summary>
    /// <param name="layerId">
    /// Which layer, by catalogue id rather than by name.
    /// <b>[D-109](../../../docs/architecture-debt.md): a bare layer name is not unique</b>, and
    /// this statement used to delete every row carrying it while the caller purged the tiles of
    /// one. Every caller holds the layer already.
    /// </param>
    /// <param name="cancellationToken">Cancellation.</param>
    /// <returns>Whether a layer was removed.</returns>
    Task<bool> UnpublishLayerAsync(Guid layerId, CancellationToken cancellationToken);

    /// <summary>
    /// How large the datastore is, and whose hosted layers fill it — D-237.
    /// </summary>
    /// <param name="cancellationToken">Cancellation.</param>
    /// <returns>The database's size and each owner's share of the hosted tables.</returns>
    /// <remarks>
    /// <para>
    /// <b>Read from PostgreSQL rather than counted here, so it cannot drift.</b> A number this
    /// server accumulated as uploads arrived would be wrong the first time somebody dropped a
    /// table by hand or a vacuum returned space; `pg_total_relation_size` is the table's own
    /// answer, indexes and TOAST included.
    /// </para>
    /// <para>
    /// <b>Hosted layers only.</b> A registered source is somebody else's database, and the
    /// connection this server was given there may not be granted the read. Attachments are
    /// counted with the layer they belong to — the companion table and its chunks — because that
    /// is where ADR-013's uploads land and they are the likelier of the two to fill a disk.
    /// </para>
    /// <para>
    /// <b>A table two services share is charged to both owners</b>, and to the store once. That
    /// is rare for hosted data — the Publish screen does not offer the datastore's tables — and
    /// charging it to neither would hide it.
    /// </para>
    /// </remarks>
    Task<DatastoreUsage> DatastoreUsageAsync(CancellationToken cancellationToken);
}

/// <summary>What one owner's hosted layers occupy in the datastore — D-237.</summary>
/// <param name="Owner">The owning principal, or null for services nobody owns.</param>
/// <param name="OwnerName">Their name, or null.</param>
/// <param name="Tables">How many distinct tables their hosted layers read.</param>
/// <param name="FeatureBytes">Those tables, with their indexes and TOAST.</param>
/// <param name="AttachmentBytes">Their attachment tables and chunks.</param>
public sealed record DatastoreOwnerUsage(
    Guid? Owner, string? OwnerName, int Tables, long FeatureBytes, long AttachmentBytes);

/// <summary>The datastore's size, and who is filling it — D-237.</summary>
/// <param name="DatabaseBytes">
/// The whole database the datastore lives in — which also holds the platform store, and any
/// other schema somebody put there. It is the figure the disk sees.
/// </param>
/// <param name="HostedBytes">Every distinct hosted table and its attachments, counted once.</param>
/// <param name="Owners">Each owner's share, largest first.</param>
public sealed record DatastoreUsage(
    long DatabaseBytes, long HostedBytes, IReadOnlyList<DatastoreOwnerUsage> Owners);
