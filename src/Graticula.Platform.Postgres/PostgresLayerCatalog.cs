using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using Graticula.Catalog;
using Graticula.Geometries;
using Graticula.Platform.Catalog;
using Graticula.Platform.Identity;
using Graticula.Platform.Secrets;
using Npgsql;

namespace Graticula.Platform.Postgres;

/// <summary>Reads published layers from the platform store.</summary>
public sealed class PostgresLayerCatalog
{
    private const string Columns = """
        l.id, l.name, l.schema_name, l.table_name, l.geometry_column, l.srid,
        l.identity_column, l.object_id_column,

        -- Derived, never read from l.is_hosted. That column was written false by
        -- every insert since version 1, so anything trusting it concluded that
        -- nothing in the world was hosted — which silently disabled every vector
        -- tile service (Q-67, since reversed for registered PostGIS by ADR-095 — the
        -- tile rule is TileSources.Tiled now). Hosted means the data lives in the datastore, and
        -- the datastore is a registered source flagged as such, so the fact has
        -- exactly one home and cannot drift from the other one.
        d.is_datastore, l.geometry_type,
        d.name, d.connection_secret, d.key_version,

        -- <b>From the service, never from the layer.</b> The layer's own
        -- sharing, status and owner columns survive migration 11 and are read
        -- by nothing: a service holding three layers with three scopes cannot
        -- answer "who may see this service", so the question is asked of the
        -- container. Reading l.sharing here would be the is_hosted mistake a
        -- second time, on the column that decides who sees what.
        -- <b>Owner, scope, description, tags, folder and groups are the item's — ADR-056, migration 87.</b>
        i.owner_principal_id, i.sharing, s.status, l.attachment_quota_bytes,
        s.id, l.layer_index, s.name, s.folder, s.kind, i.description,
        l.parent_layer_index, l.cache_seconds,

        -- The stored style, or null for the generated one (ADR-028).
        s.style,

        -- The configured capability ceiling (ADR-031). All four are null on a
        -- service nobody has configured, which is every service that existed
        -- before migration 16 — so reading them changes no document.
        -- <b>The ceiling as served: the administrator's, narrowed to Query and the edits the owner offers</b>
        -- (migration 66, ADR-102). Null `editing_offered` is no choice made, which is the ceiling alone — except
        -- Extract, which only an owner's choice offers (owner decision 2026-09-30, ADR-106 §5.5): unchosen is off.
        s.serves_features, s.serves_tiles,
        case when s.editing_offered is null then array_remove(s.capability_ceiling, 'Extract')
             else array(select op from unnest(coalesce(s.capability_ceiling,
                          array['Query','Create','Update','Delete','Extract']::text[])) as op
                         where op = 'Query' or op = any (s.editing_offered))
        end as capability_ceiling,
        s.statement_timeout_ms,

        -- What one request may cost this service (Q-113, migration 17). Null
        -- throughout on a service nobody has configured, which is every service
        -- that existed before it.
        -- Ordinal 31 was the default page size until V-70 made the page size one number
        -- (migration 54). The column is no longer read; a null keeps every ordinal after it
        -- where it was, which is the defect the next comment exists to prevent.
        s.max_record_count, null::integer, s.max_response_bytes,
        s.max_request_bytes, s.max_edits_per_transaction,

        -- <b>Appended, and appended deliberately.</b> Every reader below takes its
        -- columns by ordinal, so inserting one in the middle would silently shift
        -- every field after it — the shape of defect that reads a sharing scope as a
        -- status. New columns go on the end (ADR-033, migration 23).
        l.symbology,

        -- On the end, per the rule three lines above, which the first version of this
        -- column broke by sitting beside the other cost ceilings it belongs with. It is
        -- read by name and so was `symbology`, so nothing shifted — but a rule that is
        -- followed only when it happens to be harmless is not being followed.
        s.request_deadline_seconds,

        -- The declared time column (Q-129, migration 35), on the end per the rule
        -- above and read by name below like the three before it.
        l.time_field,

        -- <b>Which groups this service is shared with — ADR-036.</b> Aggregated rather than joined,
        -- for the reason the caller's own groups are: a join would multiply every layer row by every
        -- group and make the reader deduplicate. Empty for all but a `group`-scoped service, and the
        -- read path does not consult it otherwise.
        (select coalesce(array_agg(gi.group_id), '{}')
           from item_group gi where gi.item_id = s.id) as shared_with_groups,

        -- The reference this service is served in, or null for each layer's own
        -- (ADR-057 §5c, migration 39). On the end, per the rule above.
        s.srid as service_srid,
        s.srid_wkt as service_srid_wkt,

        -- What the layer says about its table's columns (ADR-063, migration 42). On the end,
        -- per the rule above, and read by name. A column of a row already selected rather than
        -- a subquery: D-249 measured the platform store as this server's ceiling.
        l.field_overrides::text as field_overrides,

        -- <b>The shared domains those overrides point at — ADR-087.</b> Resolved here rather than by a second
        -- read, for D-249's reason above; and only for a layer whose overrides name an id at all, so the
        -- layers without domains, which are most of them, pay one string test.
        case when l.field_overrides::text like '%"id"%' then (
            select jsonb_object_agg(fd.id::text, fd.definition)::text
              from field_domain fd
             where fd.id::text in (
                   select jsonb_path_query(l.field_overrides, 'lax $[*].domain.id') #>> '{}'
                   union all
                   select jsonb_path_query(l.field_overrides, 'lax $[*].subtypes.types[*].domains.*.id') #>> '{}')
        ) end as field_domains,

        -- The scales the layer draws at (ADR-070, migration 48). On the end, read by name.
        l.min_scale, l.max_scale,

        -- When the service was published and last changed, for a portal item's created and
        -- modified (2026-09-15). On the end, read by name.
        s.created_at as service_created_at, s.updated_at as service_updated_at,

        -- The grid the service's vector tiles are cut on, or null for Web Mercator (ADR-096, migration 63).
        -- On the end, read by name.
        s.tiling_scheme::text as tiling_scheme,

        -- Whether ArcGIS's exportTiles is offered, to whom, and how large (ADR-098, migration 64). On the end, read
        -- by name; false, false and null on every service that existed before it.
        s.export_tiles_allowed, s.export_tiles_anonymous, s.max_export_tiles,

        -- How long past its lifetime a layer's tile may be served while its source refuses, and how much of the
        -- tile cache the service may hold (ADR-010 §5.1a and §3, migration 65). On the end, read by name; null on
        -- every row that existed before it.
        l.stale_seconds, s.tile_cache_quota_mb,

        -- The service's tags (ADR-111, migration 70). On the end, read by name.
        i.tags as service_tags,

        -- ADR-113, migration 71: the source this service is a view of, whether any service is a view of this one,
        -- and the layer's filter as it was written. On the end, read by name.
        s.view_of as service_view_of,
        exists (select 1 from service sv where sv.view_of = s.id or sv.joins_service = s.id) as service_has_views,
        l.view_definition,

        -- ADR-368, migration 158: the service a join view joins, and how. On the end, read by name.
        s.joins_service as service_joins, l.join_definition::text as join_definition,

        -- The layers that show this one's rows under another service — its views', its source's and its sibling
        -- views' layer of the same number — so an edit empties their tiles too (ADR-113).
        -- A join view's tiles go with its joined layer's rows as well (ADR-368).
        array(select vl.id from layer vl join service vs on vs.id = vl.service_id
               where vl.id <> l.id
                 and ((vl.layer_index = l.layer_index
                       and (vs.view_of = s.id or vs.id = s.view_of or (s.view_of is not null and vs.view_of = s.view_of)))
                   or (vs.joins_service = coalesce(s.view_of, s.id) and (vl.join_definition->>'layer')::int = l.layer_index)))
          as view_layers,

        -- ADR-114, migration 72: the owner's content folder the service is in, or null for the root. On the end.
        i.content_folder_id as service_content_folder,

        -- ADR-115, migration 73: whether its editors change only what they added. On the end.
        l.edit_own_only,

        -- ADR-207, migration 96: where a registered layer keeps its attachments, or null. Read by name.
        l.attachments_in,

        -- ADR-179, migration 83: the title a publisher gave it, or null for the composed one. On the end, read by name.
        l.title as layer_title,

        -- ADR-166, migration 79: the OGC faces its owner turned off. On the end, read by name.
        s.ogc_off as service_ogc_off,

        -- ADR-167, migration 80: the fees and access constraints its OGC documents state. On the end, by name.
        s.ogc_fees as service_ogc_fees, s.ogc_access_constraints as service_ogc_access,

        -- ADR-172, migration 82.
        s.ogc_inspire as service_ogc_inspire,

        -- Migration 85: its credits.
        s.copyright_text as service_copyright_text,

        -- ADR-260: the item's title, which is not its service's name — a Portal item's title never was.
        i.title as service_title,

        -- Migration 127: when its data and its fields last changed through this server. On the end, read by name.
        l.data_changed_at, l.schema_changed_at,

        -- ADR-288, migration 138: whether its service is sync-enabled. On the end, read by name.
        s.sync_enabled as service_sync_enabled,

        -- ADR-311, migration 145: whether its service tracks changes. On the end, read by name.
        s.change_tracking as service_change_tracking,
        s.branch_versioned_at as service_branch_versioned_at,

        -- ADR-312, migration 146: its field groups and contingent values, or null. On the end, read by name.
        l.contingent_values::text as contingent_values,

        -- ADR-374, migration 163: what its images are, and where they are read from. On the end, read by name.
        l.oriented_imagery::text as oriented_imagery,
        l.image_store,

        -- ADR-389, migration 174: how the table is read when it is a class of an enterprise geodatabase, or null. On the
        -- end, read by name.
        l.geodatabase::text as geodatabase
        """;

    /// <summary>The joins a layer read needs: a layer, its source, its service.</summary>
    private const string From =
        "from layer l "
        + "join data_source d on d.id = l.data_source_id "
        + "join service s on s.id = l.service_id "
        + "join item i on i.service_id = s.id";

    /// <remarks>
    /// <b>Left, and it matters the moment somebody creates a service before
    /// adding layers to it.</b> An inner join makes that service invisible — the
    /// administrator who just created it sees nothing in the catalogue and
    /// reasonably concludes the creation failed.
    /// </remarks>
    private const string ServiceFrom =
        "from service s "
        + "join item i on i.service_id = s.id "
        + "left join layer l on l.service_id = s.id "
        + "left join data_source d on d.id = l.data_source_id "

        ;

    /// <summary>
    /// The predicate that keeps an image service out of a face that has layers.
    /// </summary>
    /// <remarks>
    /// <para>
    /// <b>An image service is not a feature service with nothing in it.</b> The left join
    /// above exists so a service an administrator has just created appears before its first
    /// layer does — which is right, and it also let every ImageServer through as a layerless
    /// FeatureServer the day coverages arrived. The directory listed one, a client followed it
    /// to <c>/FeatureServer/0</c>, and got a 404 that reads as a broken service rather than as
    /// one of another kind.
    /// </para>
    /// <para>
    /// <b>It lived in the join until 2026-09-05, and the join has two callers asking different
    /// questions.</b> <c>FindServiceAsync</c> resolves an address for the faces that serve
    /// layers, and wants this. <c>ListServicesAsync</c> is what <i>My content</i> enumerates,
    /// and did not — so a coverage somebody published was absent from their own content, with
    /// no error and nothing on the screen to ask about. Measured on the owner's own server the
    /// day it was found: <b>three image services, none of them listed</b>.
    /// </para>
    /// <para>
    /// <b>So the filter moved to the question rather than being duplicated at it.</b>
    /// <c>CatalogFallback</c> keeps one remembered listing on the stated grounds that
    /// <c>ListServicesAsync</c> takes no arguments — <i>every face that enumerates asks for the
    /// same thing and then filters it by who is asking</i> — and a parameter here would have
    /// given that one slot two answers. Kind is now filtered the way sharing already is: in the
    /// face, against a listing that holds everything.
    /// </para>
    /// </remarks>
    private const string NotImagery = "where s.kind is distinct from 'ImageServer'";

    private readonly NpgsqlDataSource _root;

    /// <summary>The tenant's connections where the deployment holds several (ADR-204), otherwise the store's own.</summary>
    private TenantSource _dataSource => TenantDataSources.Route(_root);

    /// <summary>The sources this process has failed to open, by name.</summary>
    private readonly System.Collections.Concurrent.ConcurrentDictionary<string, byte>
        _unopenableSources = new(StringComparer.Ordinal);
    private readonly SecretProtector _secrets;

    /// <summary>Creates a catalogue reader.</summary>
    public PostgresLayerCatalog(NpgsqlDataSource dataSource, SecretProtector secrets)
    {
        ArgumentNullException.ThrowIfNull(dataSource);
        ArgumentNullException.ThrowIfNull(secrets);

        _root = dataSource;
        _secrets = secrets;
    }

    /// <summary>Every published layer.</summary>
    /// <summary>Whether anything published on this server is readable by somebody else.</summary>
    /// <param name="cancellationToken">Cancellation.</param>
    /// <returns>
    /// True when there is nothing published at all, or when at least one layer's service is
    /// shared beyond its owner. False only when there are layers and every one is private.
    /// </returns>
    /// <remarks>
    /// <para>
    /// <b>Counted rather than listed, and that is the whole point —
    /// [D-152](../../docs/architecture-debt.md).</b> Startup asked this by calling
    /// <see cref="ListAsync"/>, which maps every layer, which decrypts every registered data
    /// source's connection string. So a store holding one credential sealed with a key this
    /// process does not have made <c>SecretProtectionException</c> escape <c>Main</c>: no
    /// listener, no refusal document, a stack trace and exit — **for a check whose entire
    /// purpose is deciding whether one sentence is worth printing**.
    /// </para>
    /// <para>
    /// <b>The failure was total and the cause was partial.</b> Layers on the other sources were
    /// fine and public layers need no credential at all; the server would have served every one
    /// of them. It also put the repair out of reach, because the admin API that fixes a
    /// credential lives inside the server that would not start.
    /// </para>
    /// <para>
    /// <b>Two counts rather than one query per layer.</b> Sharing has been the service's column
    /// since migration 11, so the question is answerable from <c>service</c> alone once the
    /// layer count is known — and neither count touches <c>data_source</c>, which is where the
    /// credential is.
    /// </para>
    /// </remarks>
    public async Task<bool> AnythingSharedAsync(CancellationToken cancellationToken)
    {
        await using NpgsqlCommand command = _dataSource.CreateCommand(
            "select count(*), count(*) filter (where i.sharing <> 'private') "
            + "from layer l join item i on i.service_id = l.service_id");

        await using NpgsqlDataReader reader =
            await command.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);

        if (!await reader.ReadAsync(cancellationToken).ConfigureAwait(false))
        {
            return true;
        }

        long layers = reader.GetInt64(0);
        long shared = reader.GetInt64(1);

        return layers == 0 || shared > 0;
    }

    /// <summary>
    /// The same joins driven from the service, so an empty one is still a service.
    /// </summary>
    public async Task<IReadOnlyList<PublishedLayer>> ListAsync(CancellationToken cancellationToken)
    {
        (IReadOnlyList<PublishedLayer> layers, _) =
            await ListWhatCanBeReadAsync(cancellationToken).ConfigureAwait(false);

        return layers;
    }

    /// <summary>Every layer whose credential this process can open, and how many it could not.</summary>
    /// <param name="cancellationToken">Cancellation.</param>
    /// <returns>The readable layers, and the names of the data sources that could not be opened.</returns>
    /// <remarks>
    /// <para>
    /// <b>[D-154](../../docs/architecture-debt.md): one unopenable credential took the whole
    /// directory with it.</b> Listing decrypts every layer's connection string on its way to a
    /// <see cref="PublishedLayer"/>, so a single source sealed with a key this process does not
    /// hold made <c>/rest/services</c> answer 503 — while every layer on every other source was
    /// servable and the directory that would let a client find them was the thing that refused.
    /// A key rotation, a restored backup, or a source registered by another install all produce
    /// exactly that state.
    /// </para>
    /// <para>
    /// <b>Omitted rather than tolerated, and counted rather than skipped quietly.</b> A layer
    /// whose credential cannot be opened cannot be served, so listing it would advertise
    /// something that answers 503 — the <em>capability report</em> problem in miniature. But an
    /// omission nobody can see is how a directory comes to disagree with the catalogue, so the
    /// sources are named and returned, and the caller decides what to do with that: the log
    /// says it, and an operator reading <c>/admin/health</c> can be told, while an anonymous
    /// client is told nothing it could not already infer from the layer being absent.
    /// </para>
    /// <para>
    /// <b>Only this failure is caught.</b> Anything else is a bug and propagates, which is the
    /// same rule <see href="../../docs/adr/ADR-026-serving-through-a-platform-store-outage.md">
    /// ADR-026</see> applies to its own blind path.
    /// </para>
    /// </remarks>
    public async Task<(IReadOnlyList<PublishedLayer> Layers, IReadOnlyList<string> Unopenable)>
        ListWhatCanBeReadAsync(CancellationToken cancellationToken)
    {
        await using NpgsqlCommand command = _dataSource.CreateCommand(
            $"select {Columns} {From} order by s.name, l.layer_index");

        List<PublishedLayer> layers = [];
        SortedSet<string> unopenable = new(StringComparer.Ordinal);

        await using NpgsqlDataReader reader =
            await command.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);

        while (await reader.ReadAsync(cancellationToken).ConfigureAwait(false))
        {
            try
            {
                layers.Add(Map(reader));
            }
            catch (SecretProtectionException)
            {
                // <b>Column 10 is `d.name` and it is not sealed</b>, so a listing can still
                // say which registration needs attention without opening anything. Counted
                // once per source rather than once per layer: an operator fixes a credential,
                // not a hundred layers.
                unopenable.Add(reader.GetString(10));
                _unopenableSources.TryAdd(reader.GetString(10), 0);
            }
        }

        return (layers, [.. unopenable]);
    }

    /// <summary>Every layer published under this name.</summary>
    /// <param name="name">The bare layer name.</param>
    /// <param name="cancellationToken">Cancellation.</param>
    /// <returns>All of them, in the order <see cref="FindAsync"/> would have chosen from.</returns>
    /// <remarks>
    /// <para>
    /// <b>[D-109](../../../docs/architecture-debt.md): a bare layer name is not unique, and
    /// nothing said so.</b> <see cref="FindAsync"/> answers `order by s.name limit 1`, so two
    /// layers of one name in different services resolve to whichever service sorts first —
    /// silently. The `limit 1` is not the defect; it stops a duplicate throwing. The silence is.
    /// </para>
    /// <para>
    /// <b>So a caller that is about to act on a named layer asks this instead.</b> One row is
    /// the ordinary case and costs the same query; more than one is a question for the operator,
    /// and the answer they need is *which service*, which is why the whole row comes back rather
    /// than a count.
    /// </para>
    /// <para>
    /// <b>One archive publishes fifty-five layers under names their owner chose</b>, and an Esri
    /// estate has `Segment_Boundary` in three of them. Before the geodatabase import a collision
    /// needed two deliberate publishes; now it needs one upload.
    /// </para>
    /// </remarks>
    public async Task<IReadOnlyList<PublishedLayer>> NamedAsync(
        string name, CancellationToken cancellationToken)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(name);

        await using NpgsqlCommand command = _dataSource.CreateCommand(
            $"select {Columns} {From} where l.name = @name order by s.name");
        command.Parameters.AddWithValue("name", name);

        await using NpgsqlDataReader reader =
            await command.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);

        List<PublishedLayer> found = [];

        while (await reader.ReadAsync(cancellationToken).ConfigureAwait(false))
        {
            found.Add(Map(reader));
        }

        return found;
    }

    /// <summary>One layer by published name, or <see langword="null"/>.</summary>
    /// <remarks>
    /// <b>Ambiguous by construction, and <see cref="NamedAsync"/> is what a writer should use.</b>
    /// [D-109](../../../docs/architecture-debt.md): the name is not unique and this takes the
    /// first. That is the right answer for a read that only needs *a* layer of this name — a
    /// cache eviction, a shape lookup — and the wrong one for anything that changes something.
    /// </remarks>
    public async Task<PublishedLayer?> FindAsync(string name, CancellationToken cancellationToken)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(name);

        await using NpgsqlCommand command = _dataSource.CreateCommand(
            $"select {Columns} {From} where l.name = @name order by s.name limit 1");
        command.Parameters.AddWithValue("name", name);

        await using NpgsqlDataReader reader =
            await command.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);

        return await reader.ReadAsync(cancellationToken).ConfigureAwait(false) ? Map(reader) : null;
    }

    /// <summary>One layer by its catalogue id, or null.</summary>
    /// <param name="id">Its id.</param>
    /// <param name="cancellationToken">Cancellation.</param>
    /// <returns>The layer, or null.</returns>
    /// <remarks>
    /// Relationships name layers by id rather than by name, because a service
    /// can be renamed and a declaration that pointed at a name would then point
    /// at nothing — or worse, at whatever took the name next.
    /// </remarks>
    public async Task<PublishedLayer?> FindByIdAsync(Guid id, CancellationToken cancellationToken)
    {
        await using NpgsqlCommand command = _dataSource.CreateCommand(
            $"select {Columns} {From} where l.id = @id");

        command.Parameters.AddWithValue("id", id);

        await using NpgsqlDataReader reader =
            await command.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);

        return await reader.ReadAsync(cancellationToken).ConfigureAwait(false) ? Map(reader) : null;
    }

    /// <summary>A nullable text column by name, for the columns added since.</summary>
    private static string? Nullable(NpgsqlDataReader reader, string column)
    {
        int ordinal = reader.GetOrdinal(column);
        return reader.IsDBNull(ordinal) ? null : reader.GetString(ordinal);
    }

    /// <summary>
    /// A geometry type this build does not know. The column has a check constraint, so this means the constraint and
    /// <see cref="GeometryKind"/> have drifted apart — a schema change that forgot its code.
    /// </summary>
    private static InvalidOperationException Diverged(string layerName, string declared) => new(
        $"Layer '{layerName}' declares geometry type '{declared}', which this "
        + "build does not know. The schema's check constraint and GeometryKind have "
        + "diverged.");

    private PublishedLayer Map(NpgsqlDataReader reader)
    {
        string layerName = reader.GetString(1);

        LayerDefinition definition = new(
            name: layerName,
            schemaName: reader.GetString(2),
            tableName: reader.GetString(3),
            // Null for a table, which has no geometry (ADR-213, migration 99).
            geometryColumn: reader.IsDBNull(4) ? null : reader.GetString(4),
            srid: reader.GetInt32(5),
            identityColumn: reader.GetString(6),
            integerIdentityColumn: reader.IsDBNull(7) ? null : reader.GetString(7),
            isHosted: reader.GetBoolean(8))
        {
            Geodatabase = Graticula.Platform.Admin.GeodatabaseClasses.Read(Nullable(reader, "geodatabase")),
        };

        GeometryKind? geometryType = null;

        if (!reader.IsDBNull(9))
        {
            geometryType = Enum.TryParse(reader.GetString(9), out GeometryKind declared)
                ? declared
                : throw Diverged(layerName, reader.GetString(9));
        }

        // Decrypted here rather than carried around sealed: the connection
        // string exists to be used, and passing a ciphertext plus a protector to
        // whoever needs it just spreads the key further.
        string connectionString = _secrets.Unprotect(
            reader.GetFieldValue<byte[]>(11), reader.GetInt32(12));

        return new PublishedLayer(
            reader.GetGuid(0),
            definition,
            reader.GetString(10),
            connectionString,
            geometryType,
            reader.IsDBNull(13) ? null : reader.GetGuid(13),
            ParseSharing(reader.GetString(14)),
            ParseStatus(reader.GetString(15)),
            reader.GetInt64(16),
            reader.GetGuid(17),
            reader.GetInt32(18),
            reader.GetString(19),
            reader.IsDBNull(20) ? null : reader.GetString(20),
            reader.IsDBNull(23) ? null : reader.GetInt32(23),
            reader.IsDBNull(24) ? null : TimeSpan.FromSeconds(reader.GetInt32(24)),

            // The service's cost ceilings, carried on the layer for the reason
            // PublishedLayer.Cost documents: the query path resolves a layer and
            // never the service, and this read already joined it.
            ReadCost(reader),

            // <b>By name, not by ordinal, and that is a correction rather than a
            // style preference.</b> Every read above counts columns by hand, which
            // works because those ordinals were written with the query and have not
            // moved. This one was hand-counted twice and got 34 and 35 — the wrong
            // one first, which served a stored symbology as *generated* on the public
            // document while the admin endpoint derived it correctly, so the two
            // faces disagreed and neither looked broken. Npgsql caches the lookup, so
            // the cost is a dictionary hit and the benefit is that adding a column
            // cannot silently shift this one.
            Nullable(reader, "symbology"),

            // By name, like the two columns above it, and for the same reason.
            reader.IsDBNull(reader.GetOrdinal("statement_timeout_ms"))
                ? null
                : TimeSpan.FromMilliseconds(
                    reader.GetInt32(reader.GetOrdinal("statement_timeout_ms"))),

            // ADR-036: the owning service's group shares, so the read path decides in one place.
            reader.GetFieldValue<Guid[]>(reader.GetOrdinal("shared_with_groups")),

            // Q-129, by name for the reason `symbology` is read by name.
            Nullable(reader, "time_field"),

            // <b>The service's capability ceiling, beside its cost ceilings and for the same
            // reason — D-179.</b> The cost half was carried onto the layer and this half was
            // not, so every reader holding only a layer had no ceiling to apply: the layer
            // document advertised the full privileged set and the write path enforced nothing,
            // while the service document — the one place that resolves a service — got it
            // right. One row, two facts, and only one of them travelled.
            reader.IsDBNull(reader.GetOrdinal("capability_ceiling"))
                ? null
                : reader.GetFieldValue<string[]>(reader.GetOrdinal("capability_ceiling")),

            // <b>The service's reference, travelling for the same reason the ceiling above
            // does.</b> The query handler resolves a layer and never the service over it, so a
            // service that names its own reference would be ignored by the one path that
            // decides what a query answers in — the D-179 shape a second time, on the column
            // that decides which coordinates a client gets.
            reader.IsDBNull(reader.GetOrdinal("service_srid"))
                ? null
                : reader.GetInt32(reader.GetOrdinal("service_srid")))
        {
            // <b>The other half of the same column, and it travels or it does not exist.</b>
            // A service may name its reference by writing it out (migration 41), and a layer
            // that carried only the code would answer in its own reference while the service
            // document said otherwise — which is what D-179 was.
            ServedWkt = reader.IsDBNull(reader.GetOrdinal("service_srid_wkt"))
                ? null
                : reader.GetString(reader.GetOrdinal("service_srid_wkt")),

            // <b>Kept whole, orphans included.</b> An override naming a column the table no
            // longer has is inert by design and reported by condition 3 of ADR-063; dropping
            // it here would leave the admin surface nothing to report.
            FieldOverrides = FieldOverrideJson.Read(
                reader.IsDBNull(reader.GetOrdinal("field_overrides"))
                    ? null
                    : reader.GetString(reader.GetOrdinal("field_overrides")),
                FieldOverrideJson.SharedDomains(
                    reader.IsDBNull(reader.GetOrdinal("field_domains"))
                        ? null
                        : reader.GetString(reader.GetOrdinal("field_domains")))),

            // ADR-070: null on either side is no limit on that side, which is every layer from before it.
            VisibleRange = new Graticula.Cartography.VisibleScaleRange(
                reader.IsDBNull(reader.GetOrdinal("min_scale")) ? 0 : reader.GetDouble(reader.GetOrdinal("min_scale")),
                reader.IsDBNull(reader.GetOrdinal("max_scale")) ? 0 : reader.GetDouble(reader.GetOrdinal("max_scale"))),

            // ADR-010 §5.1a: null is the server's own limit, zero is never stale.
            StaleLimit = reader.IsDBNull(reader.GetOrdinal("stale_seconds"))
                ? null
                : TimeSpan.FromSeconds(reader.GetInt32(reader.GetOrdinal("stale_seconds"))),

            // ADR-113: a view's source and filter, and whether this layer's service has views.
            ViewOf = reader.IsDBNull(reader.GetOrdinal("service_view_of"))
                ? null
                : reader.GetGuid(reader.GetOrdinal("service_view_of")),
            ViewDefinition = Nullable(reader, "view_definition"),
            Join = JoinDefinition.Read(Nullable(reader, "join_definition")),
            HasViews = reader.GetBoolean(reader.GetOrdinal("service_has_views")),
            ViewLayers = [.. reader.GetFieldValue<Guid[]>(reader.GetOrdinal("view_layers"))],

            // ADR-115.
            EditOwnOnly = reader.GetBoolean(reader.GetOrdinal("edit_own_only")),

            // ADR-312: kept whole; what a client is served is narrowed against the columns where it is served.
            ContingentValues = ContingentValueJson.Read(Nullable(reader, "contingent_values")),

            // ADR-374.
            OrientedImagery = Nullable(reader, "oriented_imagery"),
            ImageStore = reader.IsDBNull(reader.GetOrdinal("image_store")) ? null : reader.GetGuid(reader.GetOrdinal("image_store")),

            // ADR-207.
            AttachmentsIn = Nullable(reader, "attachments_in"),

            // ADR-179.
            Title = Nullable(reader, "layer_title"),

            // Migration 85: its service's credits, which a layer's own document states as an ArcGIS layer's does.
            ServiceCopyrightText = Nullable(reader, "service_copyright_text"),

            // ADR-288, migration 138.
            ServiceSyncEnabled = reader.GetBoolean(reader.GetOrdinal("service_sync_enabled")),
            ServiceChangeTracking = reader.GetBoolean(reader.GetOrdinal("service_change_tracking")),
            ServiceBranchVersioned = !reader.IsDBNull(reader.GetOrdinal("service_branch_versioned_at")),

            // Migration 127.
            DataChangedAt = reader.IsDBNull(reader.GetOrdinal("data_changed_at"))
                ? null
                : reader.GetFieldValue<DateTimeOffset>(reader.GetOrdinal("data_changed_at")),
            SchemaChangedAt = reader.IsDBNull(reader.GetOrdinal("schema_changed_at"))
                ? null
                : reader.GetFieldValue<DateTimeOffset>(reader.GetOrdinal("schema_changed_at")),
        };
    }

    /// <summary>The group layers held by the services named.</summary>
    /// <remarks>
    /// <para>
    /// <b>A second query rather than a third join.</b> Group layers and feature
    /// layers are different tables with no relationship to each other beyond
    /// their service, so joining both would multiply the rows: three layers and
    /// two groups would come back as six rows and the layers would be read
    /// twice. Two queries and a dictionary is the honest shape.
    /// </para>
    /// <para>
    /// <b>Filtered by the services the caller actually found, and it was not.</b>
    /// <c>FindServiceAsync</c> passed null, which meant no <c>where</c> clause at
    /// all — so resolving one service for one feature request read <em>every</em>
    /// group layer in the catalogue and threw all but one away. Correct, and
    /// O(all services) on the most-used path in the product against a stated
    /// scale target of 100 to 1,000 services. Found by instrumenting the query
    /// path for D-30: the catalogue read was 1.8 ms where the data query beside
    /// it was 0.7 ms, and this was one of the reasons.
    /// </para>
    /// <para>
    /// <b>No services means no query.</b> A lookup that found nothing used to
    /// run this anyway, so a 404 cost two round trips to establish that the
    /// second one had nothing to say.
    /// </para>
    /// </remarks>
    private async Task<Dictionary<Guid, List<GroupLayer>>> GroupsAsync(
        List<Guid> serviceIds, CancellationToken cancellationToken)
    {
        Dictionary<Guid, List<GroupLayer>> groups = [];

        if (serviceIds.Count == 0)
        {
            return groups;
        }

        await using NpgsqlCommand command = _dataSource.CreateCommand(
            "select id, service_id, layer_index, name, parent_layer_index from group_layer "
            + "where service_id = any(@services) order by layer_index");

        // <b>An array parameter rather than a built-up IN list.</b> One
        // statement shape whatever the count, so the plan cache is not defeated
        // by the number of services a caller happens to be reading.
        command.Parameters.AddWithValue("services", serviceIds);

        await using NpgsqlDataReader reader =
            await command.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);

        while (await reader.ReadAsync(cancellationToken).ConfigureAwait(false))
        {
            Guid service = reader.GetGuid(1);

            if (!groups.TryGetValue(service, out List<GroupLayer>? list))
            {
                list = [];
                groups[service] = list;
            }

            list.Add(new GroupLayer(
                reader.GetGuid(0),
                reader.GetInt32(2),
                reader.GetString(3),
                reader.IsDBNull(4) ? null : reader.GetInt32(4)));
        }

        return groups;
    }

    /// <summary>
    /// The folder register's names, for the directory's folder list.
    /// </summary>
    /// <remarks>
    /// <b>On the serving catalogue rather than the admin one, and it is the smallest read in
    /// this class.</b> The root directory is a public surface answered on every browse, so it
    /// takes names and nothing else — no counts, no ownership, no join. The admin API's
    /// richer listing is a different question asked by a different caller.
    /// </remarks>
    /// <param name="cancellationToken">Cancellation.</param>
    /// <returns>Folder names, in the case they were created with.</returns>
    public async Task<IReadOnlyList<string>> ListFolderNamesAsync(
        CancellationToken cancellationToken)
    {
        await using NpgsqlCommand command =
            _dataSource.CreateCommand("select name from folder order by lower(name)");

        await using NpgsqlDataReader reader =
            await command.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);

        List<string> names = [];

        while (await reader.ReadAsync(cancellationToken).ConfigureAwait(false))
        {
            names.Add(reader.GetString(0));
        }

        return names;
    }
    /// <summary>Data sources whose credential this process could not open while listing.</summary>
    /// <remarks>
    /// <b>[D-154](../../docs/architecture-debt.md).</b> Written by the listing rather than
    /// returned by it, because the listing's callers are a fallback and a directory and neither
    /// wants a second return value — and because an operator fixes a credential rather than a
    /// hundred layers, so the interesting thing is the set of source names and not a count of
    /// what each one hid. It accumulates rather than resetting: a source that failed once is
    /// worth naming until somebody looks, and the set is small by construction.
    /// </remarks>
    public IReadOnlyCollection<string> UnopenableSources => [.. _unopenableSources.Keys];


    /// <summary>Every service, with its layers.</summary>
    /// <param name="cancellationToken">Cancellation.</param>
    /// <returns>The services, ordered by name.</returns>
    /// <remarks>
    /// <b>One query, then grouped in memory.</b> A query per service would be
    /// the N+1 the catalogue endpoint cannot afford — it runs on every
    /// <c>/rest/services</c> — and the join returns one row per layer, which at
    /// the 100–1,000 services this product targets is a few thousand rows.
    /// <para>
    /// <b>Faces that serve layers only.</b> <see cref="NotImagery"/> keeps image services out,
    /// for the reason written there; <see cref="ListEveryKindAsync"/> is the door for the
    /// caller that wants them.
    /// </para>
    /// </remarks>
    public async Task<IReadOnlyList<PublishedService>> ListServicesAsync(
        CancellationToken cancellationToken)
    {
        await using NpgsqlCommand command = _dataSource.CreateCommand(
            $"select {Columns} {ServiceFrom} {NotImagery} order by s.name, l.layer_index");

        return await ReadServicesAsync(command, cancellationToken).ConfigureAwait(false);
    }

    /// <summary>Every service, including the kinds that serve no layers.</summary>
    /// <param name="cancellationToken">Cancellation.</param>
    /// <returns>The services, ordered by name.</returns>
    /// <remarks>
    /// <para>
    /// <b>A second door because there is a second question, and only one caller asks it.</b>
    /// <see cref="ListServicesAsync"/> answers *what can this face serve*, and every face that
    /// serves layers is right to be handed a listing with no image services in it — that filter
    /// is <see cref="NotImagery"/> and the 404 it prevents is written there. *My content* asks
    /// something else: *what does this person own*. A coverage is content, and until 2026-09-05
    /// it was absent from the answer with no error and nothing on screen to ask about. Measured
    /// on the owner's own server the day it was found: <b>three image services, none listed</b>.
    /// </para>
    /// <para>
    /// <b>Not a parameter on the other one, deliberately.</b>
    /// <c>CatalogFallback</c> remembers a single listing on the stated grounds that
    /// <see cref="ListServicesAsync"/> takes no arguments — *every face that enumerates asks for
    /// the same thing and then filters it by who is asking* — so a flag there would give one
    /// cache slot two answers. This method has no cache in front of it and no face behind it:
    /// the two content endpoints call the catalogue directly.
    /// </para>
    /// <para>
    /// <b>An image service comes back with no layers, because it has none.</b> A caller that
    /// counts them must not read that as *empty*; a coverage has a raster in it.
    /// </para>
    /// </remarks>
    public async Task<IReadOnlyList<PublishedService>> ListEveryKindAsync(
        CancellationToken cancellationToken)
    {
        await using NpgsqlCommand command = _dataSource.CreateCommand(
            $"select {Columns} {ServiceFrom} order by s.name, l.layer_index");

        return await ReadServicesAsync(command, cancellationToken).ConfigureAwait(false);
    }

    /// <summary>One service by folder and name, or null.</summary>
    /// <param name="folder">Its folder, or null for the root.</param>
    /// <param name="name">Its name.</param>
    /// <param name="cancellationToken">Cancellation.</param>
    /// <returns>The service, or null.</returns>
    /// <remarks>
    /// <b>Matched case-insensitively</b>, because ArcGIS writes its own folder
    /// as <c>Hosted</c> and a client copying that convention must not meet a 404
    /// over a capital letter.
    /// </remarks>
    public async Task<PublishedService?> FindServiceAsync(
        string? folder, string name, CancellationToken cancellationToken)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(name);

        await using NpgsqlCommand command = _dataSource.CreateCommand(
            $"select {Columns} {ServiceFrom} "
            // <b>Written to match the index, expression for expression.</b>
            // Migration 15's unique index is on
            // (coalesce(lower(folder), ''), lower(name)); a predicate that says
            // the same thing in different words cannot use it, and this one used
            // to — the folder half was coalesce-then-lower against an index that
            // was lower-then-coalesce, so the whole index was unusable and the
            // lookup scanned every service on every request.
            // `NotImagery` opens the clause, so these are `and`. This resolver answers for
            // the faces that serve layers, which is the caller the filter was written for.
            //
            // <b>And then to a stored key, because the index above stopped being usable (migration 116).</b> Under
            // ADR-204's floor PostgreSQL may not evaluate `lower(s.name)` — not leakproof — before the policy, so the
            // expression index could not serve the lookup and every request scanned every service. `lookup_key` is
            // the same expression kept by a trigger, compared with `=`, and `lower` now applies to the parameters only.
            + NotImagery
            + "  and s.lookup_key = coalesce(lower(@folder), '') || chr(31) || lower(@name) "
            + "order by l.layer_index");

        command.Parameters.AddWithValue("name", name);
        command.Parameters.AddWithValue(
            "folder", (object?)folder ?? DBNull.Value);

        IReadOnlyList<PublishedService> services =
            await ReadServicesAsync(command, cancellationToken).ConfigureAwait(false);

        return services.Count == 0 ? null : services[0];
    }

    /// <summary>
    /// The sprite sheet a vector tile client asked for, or the nearest one below it — ADR-092.
    /// </summary>
    /// <param name="serviceId">The service, already resolved and authorised by the caller.</param>
    /// <param name="pixelRatio">The ratio asked for: 1, or 2 for <c>@2x</c>.</param>
    /// <param name="withImage">Whether to read the picture's bytes; only the image route needs them.</param>
    /// <param name="cancellationToken">Cancellation.</param>
    /// <returns>The sheet, or null when the service has none at or below that ratio.</returns>
    /// <remarks>
    /// <para>
    /// <b>Beside the service read rather than inside it</b>, because the service row is read on every
    /// request every face answers and the sheet only on four routes. The style rides the service row;
    /// eight megabytes of picture would not have been a reasonable passenger.
    /// </para>
    /// <para>
    /// <b>At or below, highest first, so <c>@2x</c> falls back to 1x in the same statement.</b> A
    /// MapLibre client on a high-density screen asks only for <c>@2x</c>; a service that uploaded
    /// only the 1x sheet still draws its icons there, softer, because the 1x index states its ratio.
    /// </para>
    /// </remarks>
    public async Task<Graticula.Platform.Admin.StoredSprite?> FindSpriteAsync(
        Guid serviceId, int pixelRatio, bool withImage, CancellationToken cancellationToken)
    {
        await using NpgsqlCommand command = _dataSource.CreateCommand(
            $"select {PostgresAdminCatalog.SpriteColumns(withImage)} "
            + "from service_sprite sp "
            + "where sp.service_id = @service and sp.pixel_ratio <= @ratio "
            + "order by sp.pixel_ratio desc limit 1");

        command.Parameters.AddWithValue("service", serviceId);
        command.Parameters.AddWithValue("ratio", (short)pixelRatio);

        await using NpgsqlDataReader reader =
            await command.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);

        return await reader.ReadAsync(cancellationToken).ConfigureAwait(false)
            ? PostgresAdminCatalog.ReadSprite(reader)
            : null;
    }

    /// <summary>
    /// One of a service's styles by name, for <c>resources/styles/{name}.json</c> — ADR-094.
    /// </summary>
    /// <param name="serviceId">The service.</param>
    /// <param name="name">The style's name, compared without case.</param>
    /// <param name="cancellationToken">Cancellation.</param>
    /// <returns>The document, and whether it is the default; null when no style has that name.</returns>
    /// <remarks>
    /// <b>Straight from the store, like the sprite sheet.</b> The service read that the rest of the face
    /// uses carries the default only; the others are read here on each request, and there is no
    /// remembered copy to fall back on, so while the store is unreachable this fails rather than
    /// answering with another style.
    /// </remarks>
    public async Task<(string Style, bool IsDefault)?> FindNamedStyleAsync(
        Guid serviceId, string name, CancellationToken cancellationToken)
    {
        await using NpgsqlCommand command = _dataSource.CreateCommand("""
            select s.style, true
              from service s
             where s.id = @service and s.style is not null
               and lower(coalesce(s.style_name, 'default')) = lower(@name)
            union all
            select st.style, false
              from service_style st
             where st.service_id = @service and lower(st.name) = lower(@name)
            limit 1
            """);

        command.Parameters.AddWithValue("service", serviceId);
        command.Parameters.AddWithValue("name", name);

        await using NpgsqlDataReader reader =
            await command.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);

        return await reader.ReadAsync(cancellationToken).ConfigureAwait(false)
            ? (reader.GetString(0), reader.GetBoolean(1))
            : null;
    }

    /// <summary>
    /// The names of the styles some services carry, without their documents — for OGC API Styles' list (ADR-176).
    /// </summary>
    /// <param name="serviceIds">The services.</param>
    /// <param name="cancellationToken">Cancellation.</param>
    /// <returns>Each style once: its service, its name, whether it is the default, and when it was last written.</returns>
    /// <remarks>
    /// <para>
    /// <b>The two places a style lives, read as <c>PostgresAdminCatalog.ListStylesAsync</c> reads them</b> — the
    /// default in <c>service.style</c>, named <c>default</c> when it was stored without a name, and the rest in
    /// <c>service_style</c> (migration 62) — so the names this answers are the names <see cref="FindNamedStyleAsync"/>
    /// finds.
    /// </para>
    /// <para>
    /// <b>Names only, and every service in one statement.</b> A list of styles across a few hundred services would
    /// otherwise read up to twenty megabyte-sized documents per service to print their names, one round trip each.
    /// </para>
    /// </remarks>
    public async Task<IReadOnlyList<(Guid ServiceId, string Name, bool IsDefault, DateTimeOffset? UpdatedAt)>> ListStyleNamesAsync(
        IReadOnlyCollection<Guid> serviceIds, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(serviceIds);

        if (serviceIds.Count == 0)
        {
            return [];
        }

        await using NpgsqlCommand command = _dataSource.CreateCommand("""
            select service_id, name, is_default, updated_at
              from (
                select s.id as service_id, coalesce(s.style_name, 'default') as name, true as is_default,
                       s.style_updated_at as updated_at, 0 as rank
                  from service s
                 where s.id = any(@services) and s.style is not null
                union all
                select st.service_id, st.name, false, st.updated_at, 1
                  from service_style st
                 where st.service_id = any(@services)
              ) styles
             order by service_id, rank, lower(name) collate "C", name collate "C"
            """);

        Guid[] ids = [.. serviceIds];
        command.Parameters.AddWithValue("services", ids);

        await using NpgsqlDataReader reader =
            await command.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);

        List<(Guid, string, bool, DateTimeOffset?)> styles = [];

        while (await reader.ReadAsync(cancellationToken).ConfigureAwait(false))
        {
            styles.Add((
                reader.GetGuid(0),
                reader.GetString(1),
                reader.GetBoolean(2),
                reader.IsDBNull(3) ? null : reader.GetFieldValue<DateTimeOffset>(3)));
        }

        return styles;
    }

    private async Task<IReadOnlyList<PublishedService>> ReadServicesAsync(
        NpgsqlCommand command, CancellationToken cancellationToken)
    {
        Dictionary<Guid, List<PublishedLayer>> byService = [];

        // <b>Services that had layers and lost all of them — D-154, the same day.</b> Omitting
        // an unreadable layer leaves its service behind with nothing in it, and the first
        // version of this listed those: two empty `FeatureServer` documents with `layers: []`
        // and names that lead nowhere, which is exactly the *advertise something that cannot be
        // served* the omission was meant to prevent. **An empty service is a real state** — one
        // is created empty and filled later — so the distinction is not emptiness but how it
        // arrived: this set names the services whose layers existed and could not be opened.
        HashSet<Guid> hidden = [];
        Dictionary<Guid, (string Name, string? Folder, string Kind, string? Description,
            Guid? Owner, SharingScope Sharing, ServiceStatus Status, string? Style,
            ServiceCapabilityLimits Limits, Guid[] SharedWith, int? Srid,
            string? SridWkt, DateTimeOffset Created, DateTimeOffset Modified, string? TilingScheme,
            int? TileCacheQuota, string[] Tags, Guid? ViewOf, bool HasViews, Guid? ContentFolder)> heads = [];
        List<Guid> order = [];
        Dictionary<Guid, string[]> ogcOff = [];
        Dictionary<Guid, (string? Fees, string? Access)> ogcTerms = [];
        Dictionary<Guid, string?> credits = [];
        Dictionary<Guid, bool> syncs = [];
        Dictionary<Guid, bool> tracking = [];
        Dictionary<Guid, DateTimeOffset> versioned = [];
        Dictionary<Guid, Guid> joined = [];
        Dictionary<Guid, string> titles = [];
        Dictionary<Guid, Graticula.Catalog.InspireSettings?> ogcInspire = [];

        // <b>Its own scope, so the reader is closed before the group query
        // runs.</b> Disposing it by hand and letting `await using` dispose it
        // again put the connector in a state Npgsql reports as "Received
        // backend message BindComplete while expecting ReadyForQueryMessage.
        // Please file a bug" — which is a real bug, in this file, and the
        // message sends you looking in the wrong place.
        {
            await using NpgsqlDataReader reader =
                await command.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);

            while (await reader.ReadAsync(cancellationToken).ConfigureAwait(false))
            {
                Guid owning = reader.GetGuid(17);

                if (!byService.TryGetValue(owning, out List<PublishedLayer>? layers))
                {
                    layers = [];
                    byService[owning] = layers;
                    order.Add(owning);

                    heads[owning] = (
                        reader.GetString(19),
                        reader.IsDBNull(20) ? null : reader.GetString(20),
                        reader.GetString(21),
                        reader.IsDBNull(22) ? null : reader.GetString(22),
                        reader.IsDBNull(13) ? null : reader.GetGuid(13),
                        ParseSharing(reader.GetString(14)),
                        ParseStatus(reader.GetString(15)),
                        reader.IsDBNull(25) ? null : reader.GetString(25),
                        ReadLimits(reader),

                        // <b>By name, like the two columns before it.</b> Appended after every
                        // ordinal above was written, and hand-counting the last index is what
                        // served a stored symbology as *generated* (ADR-033 §5i).
                        reader.GetFieldValue<Guid[]>(
                            reader.GetOrdinal("shared_with_groups")),

                        // <b>By name, like the two above it.</b> Ordinals past the
                        // capability block are a trap the comment on `Columns` names, and
                        // this one is on the end for the same reason.
                        reader.IsDBNull(reader.GetOrdinal("service_srid"))
                            ? null
                            : reader.GetInt32(reader.GetOrdinal("service_srid")),

                        // <b>The other half of the same choice.</b> A service names its
                        // reference by code or by writing it out (migration 41), and a head
                        // that carried only the code would describe a service whose layers
                        // answer in something else — D-179 again, on the column that decides
                        // which coordinates a client gets.
                        reader.IsDBNull(reader.GetOrdinal("service_srid_wkt"))
                            ? null
                            : reader.GetString(reader.GetOrdinal("service_srid_wkt")),
                        reader.GetFieldValue<DateTimeOffset>(reader.GetOrdinal("service_created_at")),
                        reader.GetFieldValue<DateTimeOffset>(reader.GetOrdinal("service_updated_at")),

                        // ADR-096: the stored grid, parsed where the service is made.
                        Nullable(reader, "tiling_scheme"),

                        // ADR-010 §3: the service's tile cache quota, by name like the rest.
                        reader.IsDBNull(reader.GetOrdinal("tile_cache_quota_mb"))
                            ? null
                            : reader.GetInt32(reader.GetOrdinal("tile_cache_quota_mb")),

                        // ADR-111: its tags, by name.
                        reader.IsDBNull(reader.GetOrdinal("service_tags"))
                            ? []
                            : reader.GetFieldValue<string[]>(reader.GetOrdinal("service_tags")),

                        // ADR-113: whose view it is, and whether it has views.
                        reader.IsDBNull(reader.GetOrdinal("service_view_of"))
                            ? null
                            : reader.GetGuid(reader.GetOrdinal("service_view_of")),
                        reader.GetBoolean(reader.GetOrdinal("service_has_views")),

                        // ADR-114: the content folder it is in.
                        reader.IsDBNull(reader.GetOrdinal("service_content_folder"))
                            ? null
                            : reader.GetGuid(reader.GetOrdinal("service_content_folder")));

                    // ADR-166: beside the head rather than in it, which is a tuple every reader would have to widen.
                    ogcOff[owning] = reader.GetFieldValue<string[]>(reader.GetOrdinal("service_ogc_off"));
                    ogcTerms[owning] = (Nullable(reader, "service_ogc_fees"), Nullable(reader, "service_ogc_access"));
                    ogcInspire[owning] = Graticula.Catalog.InspireSettings.Parse(Nullable(reader, "service_ogc_inspire"));
                    credits[owning] = Nullable(reader, "service_copyright_text");
                    syncs[owning] = reader.GetBoolean(reader.GetOrdinal("service_sync_enabled"));
                    tracking[owning] = reader.GetBoolean(reader.GetOrdinal("service_change_tracking"));

                    if (!reader.IsDBNull(reader.GetOrdinal("service_branch_versioned_at")))
                    {
                        versioned[owning] = reader.GetFieldValue<DateTimeOffset>(reader.GetOrdinal("service_branch_versioned_at"));
                    }

                    if (!reader.IsDBNull(reader.GetOrdinal("service_joins")))
                    {
                        joined[owning] = reader.GetGuid(reader.GetOrdinal("service_joins"));
                    }
                    titles[owning] = reader.GetString(reader.GetOrdinal("service_title"));
                }

                // A left join, so a service with no layers arrives as one row of
                // nulls. That is a service, not a broken row.
                if (!reader.IsDBNull(0))
                {
                    // <b>A layer whose credential cannot be opened is left out of the
                    // service rather than taking the whole listing down — D-154.</b> One
                    // source sealed with a key this process does not hold made
                    // `/rest/services` answer 503 while every layer on every other source was
                    // servable. It cannot be served, so listing it would advertise something
                    // that answers 503; it is omitted, and the source is named in
                    // `UnopenableSources` so an operator learns which registration needs
                    // attention. Only this failure is caught — anything else is a bug and
                    // propagates, the same rule ADR-026 applies to its own blind path.
                    try
                    {
                        layers.Add(Map(reader));
                    }
                    catch (SecretProtectionException)
                    {
                        _unopenableSources.TryAdd(reader.GetString(10), 0);
                        hidden.Add(owning);
                    }
                }
            }
        }

        // The services the first query actually returned, which is what the
        // group query needs to be about.
        Dictionary<Guid, List<GroupLayer>> groups =
            await GroupsAsync(order, cancellationToken).ConfigureAwait(false);

        List<PublishedService> services = [];

        foreach (Guid id in order)
        {
            // <b>A service emptied by omission is not listed — D-154.</b> Its layers exist and
            // this process cannot open their credential, so it can serve nothing; listing it
            // gives a client a `FeatureServer` document with `layers: []` and a name that leads
            // nowhere, which is the thing omitting the layers was meant to prevent. **A service
            // that is empty because nobody has published into it yet is untouched** — it never
            // had a layer to lose, so it is not in `hidden`.
            if (hidden.Contains(id) && byService[id].Count == 0)
            {
                continue;
            }

            var head = heads[id];

            // <b>An unreadable grid is carried as a refusal, not replaced by Web Mercator</b> — ADR-096. A
            // service somebody set to TUREF and quietly served in Mercator would draw every tile in the
            // wrong place for a client holding the other grid's tileInfo; the tile face says why instead.
            string? unreadable = Graticula.Tiles.VectorTileScheme.Parse(
                head.TilingScheme, out Graticula.Tiles.VectorTileScheme scheme);

            services.Add(new PublishedService(
                id, head.Name, head.Folder, head.Kind, head.Description,
                head.Owner, head.Sharing, head.Status, byService[id],
                groups.TryGetValue(id, out List<GroupLayer>? mine) ? mine : [],
                head.Style,
                head.Limits,
                head.SharedWith,
                head.Srid)
            {
                SridWkt = head.SridWkt,
                Created = head.Created,
                Modified = head.Modified,
                TileScheme = scheme,
                TileSchemeUnreadable = unreadable,
                TileCacheQuotaMegabytes = head.TileCacheQuota,
                Tags = head.Tags,
                ViewOf = head.ViewOf,
                HasViews = head.HasViews,
                Joins = joined.TryGetValue(id, out Guid joins) ? joins : null,
                ContentFolder = head.ContentFolder,
                OgcOff = ogcOff.TryGetValue(id, out string[]? off) ? off : [],
                OgcFees = ogcTerms.TryGetValue(id, out var terms) ? terms.Fees : null,
                OgcAccessConstraints = terms.Access,
                Inspire = ogcInspire.GetValueOrDefault(id),
                CopyrightText = credits.GetValueOrDefault(id),
                SyncEnabled = syncs.GetValueOrDefault(id),
                ChangeTracking = tracking.GetValueOrDefault(id),
                BranchVersionedAt = versioned.TryGetValue(id, out DateTimeOffset since) ? since : null,
                Title = titles.GetValueOrDefault(id) ?? head.Name,
            });
        }

        return services;
    }

    /// <summary>Reads a service's configured capability ceiling (ADR-031).</summary>
    /// <remarks>
    /// <b>All four columns null is the ordinary case and must stay cheap.</b> Every
    /// service that existed before migration 16 reads this way, and
    /// <see cref="ServiceCapabilityLimits.Unset"/> is a singleton, so the common path
    /// allocates nothing.
    /// </remarks>
    private static ServiceCapabilityLimits ReadLimits(NpgsqlDataReader reader)
    {
        bool? features = reader.IsDBNull(26) ? null : reader.GetBoolean(26);
        bool? tiles = reader.IsDBNull(27) ? null : reader.GetBoolean(27);
        string[]? ceiling = reader.IsDBNull(28) ? null : reader.GetFieldValue<string[]>(28);
        int? timeout = reader.IsDBNull(29) ? null : reader.GetInt32(29);

        ServiceCostCeilings cost = ReadCost(reader);

        // <b>ADR-098's export policy, read before the shortcut for the reason the cost is.</b> It is its own axis:
        // a service may offer exports and configure nothing else.
        TileExportPolicy export = ReadExport(reader);

        // <b>Cost is read before the shortcut, and getting that order wrong was a
        // real bug for the length of one edit.</b> The two axes are independent: a
        // service may bound what a request costs without configuring any capability,
        // so returning `Unset` on the capability columns alone would silently discard
        // every cost ceiling on that service.
        if (features is null && tiles is null && ceiling is null && timeout is null)
        {
            ServiceCapabilityLimits unset = cost.IsUnset
                ? ServiceCapabilityLimits.Unset
                : ServiceCapabilityLimits.Unset.With(cost);

            return ReferenceEquals(export, TileExportPolicy.Off) ? unset : unset.With(export);
        }

        return new ServiceCapabilityLimits(
            features,
            tiles,
            ceiling,
            timeout is { } ms ? TimeSpan.FromMilliseconds(ms) : null)
            .With(cost)
            .With(export);
    }

    /// <summary>Reads a service's export policy (ADR-098, migration 64), by name.</summary>
    /// <remarks>
    /// <b>The shared <see cref="TileExportPolicy.Off"/> for the ordinary case</b>, so a catalogue of services
    /// nobody has offered exports on allocates nothing more than it did.
    /// </remarks>
    internal static TileExportPolicy ReadExport(NpgsqlDataReader reader)
    {
        bool allowed = reader.GetBoolean(reader.GetOrdinal("export_tiles_allowed"));
        bool anonymous = reader.GetBoolean(reader.GetOrdinal("export_tiles_anonymous"));
        int most = reader.GetOrdinal("max_export_tiles");
        int? maximum = reader.IsDBNull(most) ? null : reader.GetInt32(most);

        return !allowed && !anonymous && maximum is null
            ? TileExportPolicy.Off
            : new TileExportPolicy(allowed, anonymous, maximum);
    }

    /// <summary>Reads a service's cost ceilings (Q-113, migration 17).</summary>
    /// <remarks>
    /// Read unconditionally rather than behind the same all-null shortcut as the
    /// capability set, because a service may configure cost and not capability — the
    /// two are separate axes and the shortcut above already returned for the case
    /// where neither is set.
    /// </remarks>
    private static ServiceCostCeilings ReadCost(NpgsqlDataReader reader)
    {
        int? maxRows = reader.IsDBNull(30) ? null : reader.GetInt32(30);
        long? responseBytes = reader.IsDBNull(32) ? null : reader.GetInt64(32);
        long? requestBytes = reader.IsDBNull(33) ? null : reader.GetInt64(33);
        int? edits = reader.IsDBNull(34) ? null : reader.GetInt32(34);

        // <b>By name, for the reason `symbology` is read by name.</b> Every ordinal above was
        // written with the query and has not moved; this one was appended after them, and
        // hand-counting the last index is what served a stored symbology as *generated* while the
        // admin endpoint reported it correctly (ADR-033 §5i).
        int deadlineOrdinal = reader.GetOrdinal("request_deadline_seconds");

        TimeSpan? deadline = reader.IsDBNull(deadlineOrdinal)
            ? null
            : TimeSpan.FromSeconds(reader.GetInt32(deadlineOrdinal));

        return maxRows is null && responseBytes is null
            && requestBytes is null && edits is null && deadline is null
            ? ServiceCostCeilings.Unset
            : new ServiceCostCeilings(
                maximumRecordCount: maxRows,
                maximumResponseBytes: responseBytes,
                maximumRequestBytes: requestBytes,
                maximumEditsPerTransaction: edits,
                requestDeadline: deadline);
    }

    /// <summary>Reads the sharing scope, refusing an unknown one.</summary>
    /// <remarks>
    /// <b>Throws rather than defaulting.</b> The column has a check constraint
    /// listing exactly three values, so an unknown one means the store was
    /// written by a different version. Defaulting to <c>Private</c> would be the
    /// safe direction for that row and would hide a store we do not understand;
    /// defaulting to anything else would publish data. Refusing is the only
    /// option that is neither silent nor dangerous.
    /// </remarks>
    /// <summary>Reads the status, refusing an unknown one.</summary>
    /// <remarks>
    /// Throws for the same reason <see cref="ParseSharing"/> does: the column
    /// has a check constraint listing exactly two values, so a third means the
    /// store was written by a version this one does not understand. Defaulting
    /// to started would serve a service somebody deliberately stopped.
    /// </remarks>
    private static ServiceStatus ParseStatus(string status) => status switch
    {
        "started" => ServiceStatus.Started,
        "stopped" => ServiceStatus.Stopped,
        _ => throw new InvalidOperationException(
            $"The service status '{status}' is not one this build knows. The platform store has "
            + "been written by a different version of the server."),
    };

    private static SharingScope ParseSharing(string sharing) => sharing switch
    {
        "private" => SharingScope.Private,
        "organization" => SharingScope.Organization,
        "allorganizations" => SharingScope.AllOrganizations,
        "public" => SharingScope.Public,
        "group" => SharingScope.Group,
        _ => throw new InvalidOperationException(
            $"The sharing scope '{sharing}' is not one this build knows. The platform store has "
            + "been written by a different version of the server."),
    };
}
