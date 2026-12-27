using System;
using System.Collections.Generic;
using System.Collections.Immutable;
using System.Linq;
using Graticula.Platform.Identity;

namespace Graticula.Platform.Catalog;

/// <summary>A group layer: a name with layers under it, and no data of its own.</summary>
/// <param name="Id">Its catalogue identity.</param>
/// <param name="Index">Its number within the service — the URL segment.</param>
/// <param name="Name">What it is called.</param>
/// <param name="ParentIndex">The group above it, or null at the top.</param>
/// <remarks>
/// <b>It holds no data, which is why it is not a <see cref="PublishedLayer"/>.</b>
/// A group layer is organisation: it has no table, no geometry, no fields and
/// nothing to query. Modelling it as a layer with all of that nulled out would
/// make five guaranteed columns optional everywhere, to store a name and a
/// parent.
/// </remarks>
public readonly record struct GroupLayer(Guid Id, int Index, string Name, int? ParentIndex);

/// <summary>
/// A service: a named, shared, startable container of layers.
/// </summary>
/// <remarks>
/// <para>
/// <b>Owner correction, 2026-08-15: "a service is a combination of layers
/// actually. so multiple layers can be shown as a service."</b> Before this
/// type, one published layer <em>was</em> one service, and the assumption was
/// visible in the URLs — every route ended in <c>/0</c> because there could
/// never be a layer 1.
/// </para>
/// <para>
/// <b>This is where sharing, status, folder and owner live, and only here.</b>
/// A service holding three layers with three different sharing scopes has no
/// answer to <em>who may see this service</em>, so the question has to be asked
/// of the container. <see cref="PublishedLayer"/> still exposes
/// <c>Sharing</c> and <c>Status</c>, and they are its service's — copied on
/// read, never stored twice.
/// </para>
/// <para>
/// <b>Layers are ordered by their index, which is the number in the URL.</b>
/// Not by name: <c>/FeatureServer/2</c> must keep meaning the same layer after
/// somebody renames layer 0, or every saved web map breaks quietly.
/// </para>
/// </remarks>
public sealed class PublishedService
{
    /// <summary>Creates a service.</summary>
    /// <param name="id">Its catalogue identity.</param>
    /// <param name="name">Its name within its folder.</param>
    /// <param name="folder">Its folder, or null for the root.</param>
    /// <param name="kind">The ArcGIS service type.</param>
    /// <param name="description">What it is for, or null.</param>
    /// <param name="owner">Who owns it, or null.</param>
    /// <param name="sharing">Who may read it.</param>
    /// <param name="status">Whether it is served.</param>
    /// <param name="layers">
    /// Its layers and its tables, in any order — a table is told from a layer by having no geometry, and lands in
    /// <see cref="Tables"/> (ADR-213).
    /// </param>
    /// <param name="groups">Its group layers, in any order.</param>
    /// <param name="style">
    /// The cartographic style somebody wrote for it, or null to keep the
    /// generated default. Held as the text it was stored as, because a style is
    /// a document an author reads again and normalising it would return
    /// something they did not write.
    /// </param>
    /// <param name="limits">
    /// What this service has been configured to offer, or null for nothing
    /// configured — which is the same as <see cref="ServiceCapabilityLimits.Unset"/>
    /// and is how every service behaved before ADR-031.
    /// </param>
    /// <param name="sharedWith">
    /// Which groups this service is shared with — ADR-036. Empty unless the scope is `group`.
    /// </param>
    /// <param name="srid">The reference to serve in, or null for each layer's own.</param>
    public PublishedService(
        Guid id,
        string name,
        string? folder,
        string kind,
        string? description,
        Guid? owner,
        SharingScope sharing,
        ServiceStatus status,
        IEnumerable<PublishedLayer> layers,
        IEnumerable<GroupLayer>? groups = null,
        string? style = null,
        ServiceCapabilityLimits? limits = null,
        IEnumerable<Guid>? sharedWith = null,
        int? srid = null)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(name);
        ArgumentException.ThrowIfNullOrWhiteSpace(kind);
        ArgumentNullException.ThrowIfNull(layers);

        Id = id;
        Name = name;
        Folder = folder;
        Kind = kind;
        Description = description;
        Owner = owner;
        Sharing = sharing;
        SharedWith = sharedWith is null ? [] : [.. sharedWith];
        Status = status;
        Srid = srid;
        Style = style;
        List<PublishedLayer> all = [.. layers.OrderBy(l => l.LayerIndex)];
        Layers = [.. all.Where(l => !l.IsTable)];
        Tables = [.. all.Where(l => l.IsTable)];
        LayersAndTables = all;
        Groups = [.. (groups ?? []).OrderBy(g => g.Index)];
        Limits = limits ?? ServiceCapabilityLimits.Unset;
    }

    /// <summary>The catalogue identity.</summary>
    public Guid Id { get; }

    /// <summary>
    /// What this service is configured to offer — a ceiling, never a grant.
    /// </summary>
    /// <remarks>
    /// Never null: an unconfigured service carries
    /// <see cref="ServiceCapabilityLimits.Unset"/>, so no caller has to decide what
    /// absent means. ADR-031.
    /// </remarks>
    public ServiceCapabilityLimits Limits { get; }

    /// <summary>
    /// The stored style, or null when this service still uses the generated one.
    /// </summary>
    /// <remarks>
    /// <b>Text rather than a parsed document.</b> Nothing in the serving path
    /// needs to look inside it — it was checked when it was written — and
    /// reparsing it per request to serialise it again would be work whose only
    /// effect is to reformat somebody's file.
    /// </remarks>
    public string? Style { get; }

    /// <summary>Its name within its folder.</summary>
    public string Name { get; }

    /// <summary>Its item's title: what a person calls it, which its name — its address — need not be (ADR-260).</summary>
    /// <remarks>
    /// <b>The name until somebody gives it another</b>, which every service published before ADR-260 still is: an item
    /// has always been created with its service's name as its title. A reader that does not say one gets the name.
    /// </remarks>
    public string Title { get => _title ?? Name; init => _title = string.IsNullOrWhiteSpace(value) ? null : value; }

    private readonly string? _title;

    /// <summary>Its folder, or null for the root.</summary>
    public string? Folder { get; }

    /// <summary>The ArcGIS service type — <c>FeatureServer</c> in v1.</summary>
    public string Kind { get; }

    /// <summary>The reference this service is served in, or null for each layer's own.</summary>
    /// <remarks>
    /// <b>Null is the meaning, not a missing value.</b> A service composed before
    /// [ADR-057](../../../docs/adr/ADR-057-composing-and-publishing-a-service.md) §5c — and any
    /// service whose author never chose — answers in whatever its tables are stored in, which is
    /// what every service did before migration 39. A number says *serve in this whatever the
    /// table says*, and the reprojection is the one the query and drawing paths already do.
    /// </remarks>
    public int? Srid { get; }

    /// <summary>
    /// The written reference this service is served in, when it named one instead of a code.
    /// </summary>
    /// <remarks>
    /// <b>Never beside <see cref="Srid"/>.</b> Migration 41's constraint refuses a row carrying
    /// both, so a service reporting two would be reporting something that cannot exist.
    /// </remarks>
    public string? SridWkt { get; init; }

    /// <summary>
    /// The grid this service's vector tiles are cut on — Web Mercator unless somebody chose another
    /// (ADR-096, migration 63).
    /// </summary>
    /// <remarks>
    /// <b>Not <see cref="Srid"/>, and deliberately separate from it.</b> That one is the reference a
    /// query answers in (ADR-057 §5c); this is the grid a tile is cut on. A service answering queries in
    /// TUREF / TM30 and drawn over a Mercator basemap is the ordinary case, and tying the two would have
    /// moved every such service's tiles the day this shipped.
    /// </remarks>
    public Graticula.Tiles.VectorTileScheme TileScheme { get; init; } = Graticula.Tiles.VectorTileScheme.WebMercator;

    /// <summary>Why the stored tiling scheme could not be read, or null — the tile face refuses rather than guessing a grid.</summary>
    public string? TileSchemeUnreadable { get; init; }

    /// <summary>
    /// How many megabytes of the tile cache this service's tiles may hold, or null for no quota of its own —
    /// only the cache's budget applies, as it did before there were quotas.
    /// </summary>
    /// <remarks>
    /// <b>ADR-010 §3's per-service quota, owner decision 2026-09-29 (migration 65).</b> Over it, the service's
    /// own tiles are evicted in the cache's order down to 90% of it; a write is never refused for it. Per
    /// service rather than per layer because a tile is the service's — every layer's part of one address is
    /// one map tile — and a seed, which a quota is measured against, is a service's.
    /// </remarks>
    public int? TileCacheQuotaMegabytes { get; init; }

    /// <summary>The quota in bytes, or null for none.</summary>
    public long? TileCacheQuotaBytes => TileCacheQuotaMegabytes is { } megabytes ? megabytes * 1024L * 1024L : null;

    /// <summary>When the service was first published, or null where the reader did not say.</summary>
    /// <remarks>A portal item reports it as <c>created</c>; ArcGIS clients sort <i>My Content</i> by it.</remarks>
    public DateTimeOffset? Created { get; init; }

    /// <summary>When the service last changed, or null where the reader did not say.</summary>
    /// <remarks>The service row's <c>updated_at</c>, which a publish, a schema change and a
    /// settings change all move; reported as a portal item's <c>modified</c>.</remarks>
    public DateTimeOffset? Modified { get; init; }

    /// <summary>What it is for, or null.</summary>
    public string? Description { get; }

    /// <summary>The words the service is found by — ADR-111. Empty until somebody tags it.</summary>
    public IReadOnlyList<string> Tags { get; init; } = [];

    /// <summary>The service this one is a view of, or null — ADR-113.</summary>
    public Guid? ViewOf { get; init; }

    /// <summary>Whether another service is a view of this one — ADR-113 — or joins one of its layers — ADR-368.</summary>
    public bool HasViews { get; init; }

    /// <summary>For a join view, the service whose fields it puts beside its source's, which may be the source — ADR-368.</summary>
    public Guid? Joins { get; init; }

    /// <summary>Whether this service is a view that reads another's rows, as its source or as what it joins.</summary>
    /// <param name="service">The other service.</param>
    /// <returns>Whether the other must stay for this one to work.</returns>
    public bool Reads(Guid service) => ViewOf == service || Joins == service;

    /// <summary>The owner's content folder it is in, or null for the root — ADR-114. Not in its URL.</summary>
    public Guid? ContentFolder { get; init; }

    /// <summary>The OGC faces its owner turned off — <c>WMS</c>, <c>WFS</c>, <c>OGCFeatures</c>, <c>KML</c> (ADR-166).</summary>
    public IReadOnlyList<string> OgcOff { get; init; } = [];

    /// <summary>
    /// Its credits — the copyright and attribution its data asks for, ArcGIS's <c>copyrightText</c> — or null.
    /// </summary>
    public string? CopyrightText { get; init; }

    /// <summary>What using its OGC faces costs, as its owner states it, or null (ADR-167).</summary>
    public string? OgcFees { get; init; }

    /// <summary>Who may use its OGC faces and how, as its owner states it, or null (ADR-167).</summary>
    public string? OgcAccessConstraints { get; init; }

    /// <summary>Its INSPIRE settings, or null when it is not an INSPIRE service (ADR-172).</summary>
    public Graticula.Catalog.InspireSettings? Inspire { get; init; }

    /// <summary>
    /// Whether its owner turned offline sync on — ADR-288, migration 138. Only a hosted service's is ever on.
    /// </summary>
    public bool SyncEnabled { get; init; }

    /// <summary>
    /// Whether its owner turned change tracking on — ADR-311, migration 145. Only a hosted service's is honoured, and only
    /// while every layer keeps its history; <c>extractChanges</c> is served while it is.
    /// </summary>
    public bool ChangeTracking { get; init; }

    /// <summary>Since when the service keeps branch versions, or null when it does not — ADR-369.</summary>
    public DateTimeOffset? BranchVersionedAt { get; init; }

    /// <summary>The service as a named version has it.</summary>
    /// <param name="version">Each layer and table's own version of itself.</param>
    /// <returns>A copy; this service is unchanged.</returns>
    public PublishedService InVersion(Func<PublishedLayer, PublishedLayer> version)
    {
        ArgumentNullException.ThrowIfNull(version);
        PublishedService copy = (PublishedService)MemberwiseClone();
        copy.LayersAndTables = [.. LayersAndTables.Select(version)];
        copy.Layers = [.. copy.LayersAndTables.Where(l => !l.IsTable)];
        copy.Tables = [.. copy.LayersAndTables.Where(l => l.IsTable)];
        return copy;
    }

    /// <summary>Whether an OGC face answers for this service — ADR-166.</summary>
    /// <param name="face">The face.</param>
    /// <returns>True unless its owner turned it off.</returns>
    public bool OffersOgc(string face) => !OgcOff.Contains(face, StringComparer.OrdinalIgnoreCase);

    /// <summary>Who owns it, or null.</summary>
    public Guid? Owner { get; }

    /// <summary>Who may read it (ADR-018 §3b).</summary>
    public SharingScope Sharing { get; }

    /// <summary>
    /// Which groups this service is shared with — ADR-036, and empty unless the scope is `group`.
    /// </summary>
    /// <remarks>
    /// <b>`SharedWith` rather than `Groups`, because this class already has a `Groups`.</b> That one
    /// is group *layers* — the folders inside a service document — and the collision is the same
    /// ambiguity ADR-015 §6c had to settle in the owner's word *grup*. A property whose name means
    /// two things in one class is a property somebody reads wrong once and then trusts.
    /// </remarks>
    public ImmutableArray<Guid> SharedWith { get; }

    /// <summary>Whether it is served (ADR-020 §3).</summary>
    public ServiceStatus Status { get; }

    /// <summary>Its layers — the ones with geometry — ordered by index.</summary>
    /// <remarks>
    /// <b>Tables are not here, and that is the point of the split (ADR-213).</b> ArcGIS lists a service's
    /// <c>layers</c> and its <c>tables</c> apart, and every face that draws — a map, a tile, WMS, WFS, KML, a legend —
    /// reads this list and has nothing to do with a table. Keeping them out here keeps them out of every one of those
    /// at once, instead of asking each of a hundred loops to remember.
    /// </remarks>
    public IReadOnlyList<PublishedLayer> Layers { get; private set; }

    /// <summary>Its tables — layers with no geometry, ArcGIS's standalone tables — ordered by index (ADR-213).</summary>
    /// <remarks>They share the index space with <see cref="Layers"/>, as ArcGIS's do: <c>/FeatureServer/2</c> is one or the other.</remarks>
    public IReadOnlyList<PublishedLayer> Tables { get; private set; }

    /// <summary>
    /// Its layers and its tables together, ordered by index — for whatever is about the data rather than about drawing
    /// it: ownership, sharing, deletion, history, attachments, relationships.
    /// </summary>
    public IReadOnlyList<PublishedLayer> LayersAndTables { get; private set; }

    /// <summary>Its group layers, ordered by index.</summary>
    public IReadOnlyList<GroupLayer> Groups { get; }

    /// <summary>The group at this index, or null.</summary>
    /// <param name="index">The number from the URL.</param>
    /// <returns>The group, or null if the index is not a group.</returns>
    public GroupLayer? Group(int index)
    {
        foreach (GroupLayer group in Groups)
        {
            if (group.Index == index)
            {
                return group;
            }
        }

        return null;
    }

    /// <summary>
    /// The indices directly under a group, or under the root when null.
    /// </summary>
    /// <param name="parent">The group's index, or null for the top level.</param>
    /// <returns>The children, in index order.</returns>
    /// <remarks>
    /// <b>Direct children only.</b> ArcGIS's <c>subLayerIds</c> is one level: a
    /// nested group appears in its parent's list, and its own children appear in
    /// its own. Flattening the tree here would list a grandchild twice and draw
    /// it under both.
    /// </remarks>
    public IReadOnlyList<int> ChildrenOf(int? parent)
    {
        List<int> children = [];

        foreach (GroupLayer group in Groups)
        {
            if (group.ParentIndex == parent)
            {
                children.Add(group.Index);
            }
        }

        foreach (PublishedLayer layer in Layers)
        {
            if (layer.ParentIndex == parent)
            {
                children.Add(layer.LayerIndex);
            }
        }

        children.Sort();
        return children;
    }

    /// <summary>Whether requests for it should be served.</summary>
    public bool IsRunning => Status == ServiceStatus.Started;

    /// <summary>The address a client builds, without the type segment.</summary>
    public string QualifiedName => Folder is null ? Name : $"{Folder}/{Name}";

    /// <summary>The layer with this index, or null — a table is not a layer here (ADR-213).</summary>
    /// <param name="index">The number from the URL.</param>
    /// <returns>The layer, or null if the service has no such layer.</returns>
    public PublishedLayer? Layer(int index) => Find(Layers, index);

    /// <summary>The layer or the table with this index, or null — the feature face's question (ADR-213).</summary>
    /// <param name="index">The number from the URL.</param>
    /// <returns>The layer or table, or null if the service has neither at that index.</returns>
    public PublishedLayer? LayerOrTable(int index) => Find(LayersAndTables, index);

    private static PublishedLayer? Find(IReadOnlyList<PublishedLayer> layers, int index)
    {
        foreach (PublishedLayer layer in layers)
        {
            if (layer.LayerIndex == index)
            {
                return layer;
            }
        }

        return null;
    }
}
