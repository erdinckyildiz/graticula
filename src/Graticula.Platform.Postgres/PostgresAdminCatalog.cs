using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using Graticula.Geometries;
using Graticula.Platform.Admin;
using Graticula.Platform.Catalog;
using Graticula.Platform.Identity;
using Graticula.Platform.Secrets;
using Npgsql;
using NpgsqlTypes;

namespace Graticula.Platform.Postgres;

/// <summary><see cref="IAdminCatalog"/> over the platform store.</summary>
public sealed class PostgresAdminCatalog : IAdminCatalog
{
    private readonly NpgsqlDataSource _root;

    /// <summary>The tenant's connections where the deployment holds several (ADR-204), otherwise the store's own.</summary>
    private TenantSource _dataSource => TenantDataSources.Route(_root);
    private readonly SecretProtector _secrets;

    /// <summary>Creates a whole service and everything in it, or none of it.</summary>
    /// <param name="composition">The service, its groups and its layers, in draw order.</param>
    /// <param name="owner">Who is publishing.</param>
    /// <param name="cancellationToken">Cancellation.</param>
    /// <returns>What was made, and the index each part answers at.</returns>
    /// <remarks>
    /// <para>
    /// <b>[ADR-057](../../../docs/adr/ADR-057-composing-and-publishing-a-service.md) §5h: one
    /// act.</b> A service is not composed without layers, so there is no empty container to make
    /// first — the portal's <c>createService</c> for an ArcGIS client is the one empty service, ADR-257 §11 —
    /// and a half-published service, a container whose layers failed, is exactly the
    /// residue that decision refuses to create deliberately. It must not be created by accident
    /// either, which is what the transaction is for.
    /// </para>
    /// <para>
    /// <b>Indices are decided here, over the whole tree, before anything is inserted.</b> A
    /// group and a layer share one numbered space — `subLayerIds` addresses one list — and the
    /// two live in different tables, so nothing in the schema stops them colliding. Numbering
    /// in draw order also means the number a client sees is the position the operator put the
    /// thing in, rather than an artefact of insertion order.
    /// </para>
    /// <para>
    /// <b>The folder is created by naming it</b>, per §5d, and only for a registered source:
    /// hosted data is always in `hosted`, which is the rule `PublishLayerAsync` already keeps
    /// and the reason that decision is not re-derived here.
    /// </para>
    /// </remarks>
    public async Task<PublishedComposition> PublishCompositionAsync(
        ServiceComposition composition, Guid owner, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(composition);

        if (composition.Nodes.Count == 0)
        {
            throw new ArgumentException(
                "A service is not created without layers — ADR-057 §5h. The composition has "
                + "nothing in it.",
                nameof(composition));
        }

        await using NpgsqlConnection connection =
            await _dataSource.OpenConnectionAsync(cancellationToken).ConfigureAwait(false);

        await using NpgsqlTransaction transaction =
            await connection.BeginTransactionAsync(cancellationToken).ConfigureAwait(false);

        Guid serviceId = composition.Replacing ?? ItemIds.Next();
        string? folder = string.IsNullOrWhiteSpace(composition.Folder)
            ? null
            : composition.Folder.Trim();

        /*
          <b>§5e's replacement, and it is inside this transaction for the reason §5h gives about
          creation.</b> Emptying a service and refilling it in two calls has a window in which
          the address exists and serves nothing — the empty residue that decision refuses to
          create on purpose, reached by accident instead. One transaction means the composition
          that was there is what answers until the new one does.

          <b>The old layer ids are read before they are deleted</b>, because the caller has
          caches keyed by them and nothing else can tell it which ones to drop.
        */
        List<Guid> replaced = [];

        if (composition.Replacing is { } standing)
        {
            await using (NpgsqlCommand were = new(
                "select id from layer where service_id = @service", connection, transaction))
            {
                were.Parameters.AddWithValue("service", standing);

                await using NpgsqlDataReader reader =
                    await were.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);

                while (await reader.ReadAsync(cancellationToken).ConfigureAwait(false))
                {
                    replaced.Add(reader.GetGuid(0));
                }
            }

            await using (NpgsqlCommand clear = new(
                """
                delete from layer where service_id = @service;
                delete from group_layer where service_id = @service;
                """,
                connection,
                transaction))
            {
                clear.Parameters.AddWithValue("service", standing);
                await clear.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
            }
        }

        if (folder is not null)
        {
            await using NpgsqlCommand known = new(
                "insert into folder (name) values (@name) on conflict do nothing",
                connection,
                transaction);

            known.Parameters.AddWithValue("name", folder);
            await known.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
        }

        // <b>Counted before anything is written, so a group's index is known when the layers
        // that name it are inserted.</b>
        int next = 0;
        List<(string Name, int Index)> groups = [];
        List<(string Name, int Index, LayerPublication Layer, int? Parent)> layers = [];

        foreach (CompositionNode node in composition.Nodes)
        {
            if (node.IsGroup)
            {
                int at = next++;
                groups.Add((node.GroupName!, at));

                foreach (LayerPublication child in node.Children ?? [])
                {
                    layers.Add((child.Name, next++, child, at));
                }

                continue;
            }

            if (node.Layer is { } alone)
            {
                layers.Add((alone.Name, next++, alone, null));
            }
        }

        if (layers.Count == 0)
        {
            throw new ArgumentException(
                "Every node in this composition is an empty group, so the service would have no "
                + "layers — ADR-057 §5h.",
                nameof(composition));
        }

        /*
          <b>An update when replacing, and every column the composition carries is written.</b>
          Leaving one out would make *replace* mean *replace the layers and keep whatever the
          description said last time*, which is a rule nobody could predict from the screen: the
          dialog asks for all of them and shows what it will send.

          <b>Three columns are deliberately not in the update.</b> `owner_principal_id`, because
          only the owner may replace (§5e) and writing it would be a no-op that looks like a
          transfer; `created_at`, because it says when this address was first published and a
          replacement is not a first publication; and `id`, which is the point of the whole
          branch — the item is the service, and keeping the id is what makes a shared link
          survive.

          <b>`status` is set to started, which is §5f.</b> Publishing means serving, so replacing
          a stopped service starts it. That is a real change of state and it is the same one the
          create branch makes; a replacement that silently stayed stopped would answer 503 to
          somebody who had just watched it publish.
        */
        await using (NpgsqlCommand service = new(
            composition.Replacing is null
                ? """
                  insert into service
                      (id, name, folder, kind, status,
                       srid, srid_wkt, next_layer_index, serves_features, serves_tiles,
                       capability_ceiling)
                  values (@id, @name, @folder, 'FeatureServer',
                          'started', @srid, @sridwkt, @next, @features, @tiles, @ceiling::text[]);

                  -- Its item in the same act — ADR-056 §6: a service with no item is invisible in Studio.
                  insert into item (id, kind, title, description, owner_principal_id, sharing, service_id)
                  values (@id, 'service', @name, @description, @owner, @sharing, @id)
                  """
                : """
                  update item
                     set description = @description,
                         sharing = @sharing
                   where id = @id;

                  update service
                     set name = @name,
                         folder = @folder,
                         status = 'started',
                         srid = @srid,
                         srid_wkt = @sridwkt,
                         next_layer_index = @next,
                         serves_features = @features,
                         serves_tiles = @tiles,
                         capability_ceiling = @ceiling::text[],
                         updated_at = now()
                   where id = @id
                  """,
            connection,
            transaction))
        {
            service.Parameters.AddWithValue("id", serviceId);
            service.Parameters.AddWithValue("name", composition.Name);
            service.Parameters.AddWithValue("folder", (object?)folder ?? DBNull.Value);
            service.Parameters.AddWithValue(
                "description", (object?)composition.Description ?? DBNull.Value);
            service.Parameters.AddWithValue("owner", owner);
            service.Parameters.AddWithValue("sharing", composition.Sharing);
            service.Parameters.AddWithValue("srid", (object?)composition.Srid ?? DBNull.Value);

            // <b>One or the other, and the schema is what says so.</b> Migration 41's constraint
            // refuses a row with both, so this passes whichever it was given and lets the
            // database be the authority — a check here would be a second opinion that can drift.
            service.Parameters.AddWithValue(
                "sridwkt", (object?)composition.SridWkt ?? DBNull.Value);
            service.Parameters.AddWithValue("next", next);

            // <b>Null is unset and means *whatever this server serves*, which is not the same as
            // false.</b> A composition that says nothing about its faces publishes what every
            // service published before ADR-057 §5g existed; one that says `false` closes an
            // address. `SetServiceCapabilitiesAsync` writes the same three columns with the same
            // rule, and the two must not disagree about what a null means.
            service.Parameters.AddWithValue(
                "features", (object?)composition.ServesFeatures ?? DBNull.Value);

            service.Parameters.AddWithValue(
                "tiles", (object?)composition.ServesTiles ?? DBNull.Value);

            service.Parameters.AddWithValue(
                "ceiling",
                composition.Capabilities is { Count: > 0 } ceiling
                    ? System.Linq.Enumerable.ToArray(ceiling)
                    : (object)DBNull.Value);

            await service.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
        }

        foreach ((string name, int at) in groups)
        {
            await using NpgsqlCommand group = new(
                """
                insert into group_layer (id, service_id, layer_index, name, parent_layer_index)
                values (gen_random_uuid(), @service, @index, @name, null)
                """,
                connection,
                transaction);

            group.Parameters.AddWithValue("service", serviceId);
            group.Parameters.AddWithValue("index", at);
            group.Parameters.AddWithValue("name", name);

            await group.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
        }

        foreach ((string _, int at, LayerPublication layer, int? parent) in layers)
        {
            await using NpgsqlCommand insert = new(
                """
                insert into layer
                  (id, data_source_id, name, schema_name, table_name, geometry_column,
                   identity_column, object_id_column, srid, geometry_type,
                   service_id, layer_index, parent_layer_index, cache_seconds,
                   symbology, symbology_updated_at, geodatabase)
                values
                  (gen_random_uuid(), @source, @name, @schema, @table, @geometry,
                   @identity, @objectid, @srid, @type,
                   @service, @index, @parent, @cache,
                   @symbology::text,
                   case when @symbology::text is null then null else now() end, @geodatabase::jsonb)
                """,
                connection,
                transaction);

            insert.Parameters.AddWithValue("source", layer.DataSourceId);
            insert.Parameters.AddWithValue("name", layer.Name);
            insert.Parameters.AddWithValue("schema", layer.SchemaName);
            insert.Parameters.AddWithValue("table", layer.TableName);
            insert.Parameters.Add(new NpgsqlParameter("geometry", NpgsqlDbType.Text)
            {
                // Null for a table (ADR-213); a typed parameter, because an untyped null tells PostgreSQL nothing.
                Value = (object?)layer.GeometryColumn ?? DBNull.Value,
            });
            insert.Parameters.AddWithValue("identity", layer.IdentityColumn);

            // <b>Stamped only when there is a document, which is what the column means.</b>
            // `symbology_updated_at` beside a null symbology would say somebody chose the
            // generated appearance — and choosing it and never being asked are different
            // states, one of which the layer's own screen reports.
            insert.Parameters.AddWithValue(
                "symbology", (object?)layer.Symbology ?? DBNull.Value);
            insert.Parameters.AddWithValue(
                "objectid", (object?)layer.ObjectIdColumn ?? DBNull.Value);
            insert.Parameters.AddWithValue("srid", layer.Srid);
            // <b>`ToString()`, like `PublishLayerAsync` two hundred lines below.</b> The column
            // is text and `GeometryType` is an enum; Npgsql refuses to write one without being
            // told a type, and the refusal is a 500 rather than a mistranslation — which is the
            // better failure, and is how this was found on the first live composition.
            insert.Parameters.Add(new NpgsqlParameter("type", NpgsqlDbType.Text)
            {
                // Null for a table (ADR-213). Not ToString() on the nullable, which answers "" for null and would write a
                // geometry type that is neither a type nor its absence.
                Value = layer.GeometryType is { } kind ? kind.ToString() : DBNull.Value,
            });
            insert.Parameters.AddWithValue(
                "geodatabase", (object?)GeodatabaseClasses.Write(layer.Geodatabase) ?? DBNull.Value);
            insert.Parameters.AddWithValue("service", serviceId);
            insert.Parameters.AddWithValue("index", at);
            insert.Parameters.AddWithValue("parent", (object?)parent ?? DBNull.Value);
            insert.Parameters.AddWithValue(
                "cache", (object?)layer.CacheSeconds ?? DBNull.Value);

            await insert.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
        }

        await transaction.CommitAsync(cancellationToken).ConfigureAwait(false);

        return new PublishedComposition(
            serviceId,
            composition.Name,
            folder,
            [.. layers.ConvertAll(l => (l.Name, l.Index))],
            groups,
            replaced);
    }

    /// <summary>Creates the catalogue.</summary>
    /// <param name="dataSource">The platform store pool.</param>
    /// <param name="secrets">Seals and opens data source credentials.</param>
    public PostgresAdminCatalog(NpgsqlDataSource dataSource, SecretProtector secrets)
    {
        ArgumentNullException.ThrowIfNull(dataSource);
        ArgumentNullException.ThrowIfNull(secrets);

        _root = dataSource;
        _secrets = secrets;
    }

    /// <inheritdoc/>
    public async Task<Guid> RegisterDataSourceAsync(
        string name, string kind, string connectionString, CancellationToken cancellationToken)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(name);
        ArgumentException.ThrowIfNullOrWhiteSpace(connectionString);

        Guid id = Guid.NewGuid();

        // Sealed here, inside the process, with the key the server already
        // holds. This is the whole point of D-09: before the admin API existed,
        // registering meant an operator running AES-GCM outside the server and
        // pasting hex into an insert — and getting the port wrong in that step
        // surfaced as an authentication failure at query time, days later.
        const string Sql = """
            insert into data_source (id, name, kind, connection_secret, key_version)
            values (@id, @name, @kind, @secret, @version)
            """;

        await using NpgsqlCommand command = _dataSource.CreateCommand(Sql);
        command.Parameters.AddWithValue("id", id);
        command.Parameters.AddWithValue("name", name);
        command.Parameters.AddWithValue("kind", kind);
        command.Parameters.AddWithValue(
            "secret", NpgsqlDbType.Bytea, _secrets.Protect(connectionString));
        command.Parameters.AddWithValue("version", _secrets.KeyVersion);

        await command.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
        return id;
    }

    /// <inheritdoc/>
    public async Task<bool> UpdateDataSourceAsync(
        Guid id, string? name, string connectionString, CancellationToken cancellationToken)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(connectionString);

        // <b>`coalesce` on the name, so one statement serves both shapes.</b> A caller changing only
        // the connection sends no name, and a two-statement version would have a window where the row
        // holds the new secret and the old name.
        const string Sql = """
            update data_source
            set name = coalesce(nullif(trim(@name), ''), name),
                connection_secret = @secret,
                key_version = @version
            where id = @id
            """;

        await using NpgsqlCommand command = _dataSource.CreateCommand(Sql);
        command.Parameters.AddWithValue("id", id);
        command.Parameters.AddWithValue("name", (object?)name ?? DBNull.Value);
        command.Parameters.AddWithValue(
            "secret", NpgsqlDbType.Bytea, _secrets.Protect(connectionString));
        command.Parameters.AddWithValue("version", _secrets.KeyVersion);

        return await command.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false) == 1;
    }

    /// <inheritdoc/>
    public async Task<bool> RemoveDataSourceAsync(Guid id, CancellationToken cancellationToken)
    {
        await using NpgsqlCommand command =
            _dataSource.CreateCommand("delete from data_source where id = @id");

        command.Parameters.AddWithValue("id", id);

        return await command.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false) == 1;
    }

    /// <inheritdoc/>
    public async Task<IReadOnlyList<LayerTable>> TablesOnAsync(
        Guid dataSourceId, CancellationToken cancellationToken)
    {
        const string Sql = """
            select name, schema_name, table_name
            from layer
            where data_source_id = @source
            order by name
            """;

        await using NpgsqlCommand command = _dataSource.CreateCommand(Sql);
        command.Parameters.AddWithValue("source", dataSourceId);

        await using NpgsqlDataReader reader =
            await command.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);

        List<LayerTable> tables = [];

        while (await reader.ReadAsync(cancellationToken).ConfigureAwait(false))
        {
            tables.Add(
                new LayerTable(reader.GetString(0), reader.GetString(1), reader.GetString(2)));
        }

        return tables;
    }

    /// <inheritdoc/>
    public async Task<IReadOnlyList<RegisteredDataSource>> ListDataSourcesAsync(
        CancellationToken cancellationToken)
    {
        const string Sql = """
            select d.id, d.name, d.kind, count(l.id)
            from data_source d
            left join layer l on l.data_source_id = d.id
            group by d.id, d.name, d.kind
            order by d.name
            """;

        await using NpgsqlCommand command = _dataSource.CreateCommand(Sql);
        await using NpgsqlDataReader reader =
            await command.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);

        List<RegisteredDataSource> sources = [];

        while (await reader.ReadAsync(cancellationToken).ConfigureAwait(false))
        {
            sources.Add(new RegisteredDataSource(
                reader.GetGuid(0),
                reader.GetString(1),
                reader.GetString(2),

                // Summary is filled by the caller, which holds the protector.
                // Decrypting every credential to render a list would be a lot of
                // key use for a cosmetic column.
                string.Empty,
                (int)reader.GetInt64(3)));
        }

        return sources;
    }

    /// <summary>
    /// Each registered source's publisher address — the <c>host</c> or <c>host,port</c> its publishers reach the database at
    /// when that is not the address this server uses (ADR-299, migration 137). Sources without one are absent.
    /// </summary>
    /// <param name="cancellationToken">Cancellation.</param>
    /// <returns>The addresses by source id.</returns>
    public async Task<IReadOnlyDictionary<Guid, string>> PublisherAddressesAsync(CancellationToken cancellationToken)
    {
        await using NpgsqlCommand command = _dataSource.CreateCommand(
            "select id, publisher_address from data_source where publisher_address is not null");
        await using NpgsqlDataReader reader =
            await command.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);

        Dictionary<Guid, string> addresses = [];

        while (await reader.ReadAsync(cancellationToken).ConfigureAwait(false))
        {
            addresses[reader.GetGuid(0)] = reader.GetString(1);
        }

        return addresses;
    }

    /// <summary>Sets or clears a source's publisher address (ADR-299).</summary>
    /// <param name="dataSourceId">The source.</param>
    /// <param name="address"><c>host</c> or <c>host,port</c>, or null to clear it.</param>
    /// <param name="cancellationToken">Cancellation.</param>
    /// <returns>Whether the source exists.</returns>
    public async Task<bool> SetPublisherAddressAsync(Guid dataSourceId, string? address, CancellationToken cancellationToken)
    {
        await using NpgsqlCommand command = _dataSource.CreateCommand(
            "update data_source set publisher_address = @address where id = @id");
        command.Parameters.AddWithValue("id", dataSourceId);
        command.Parameters.AddWithValue("address", (object?)address ?? DBNull.Value);

        return await command.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false) == 1;
    }

    /// <inheritdoc/>
    public async Task<string?> ConnectionStringOfAsync(
        Guid dataSourceId, CancellationToken cancellationToken)
    {
        await using NpgsqlCommand command = _dataSource.CreateCommand(
            "select connection_secret, key_version from data_source where id = @id");
        command.Parameters.AddWithValue("id", dataSourceId);

        await using NpgsqlDataReader reader =
            await command.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);

        if (!await reader.ReadAsync(cancellationToken).ConfigureAwait(false))
        {
            return null;
        }

        return _secrets.Unprotect(reader.GetFieldValue<byte[]>(0), reader.GetInt32(1));
    }

    /// <inheritdoc/>
    public async Task<PublishedLayerAddress> PublishLayerAsync(
        LayerPublication publication, Guid owner, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(publication);

        Guid id = Guid.NewGuid();

        // <b>One statement, because the service, its index and the layer must
        // arrive together or not at all.</b> Two round trips would leave a
        // window where a second publisher reads the same max(layer_index) and
        // both write layer 1 — the unique constraint on (service_id,
        // layer_index) would then reject one of them <em>after</em> its service
        // row existed. The CTE makes the whole thing one transaction with no
        // application-side read to race on.
        //
        // <b>An existing service keeps its own sharing.</b> The scope belongs to
        // the container (ADR-018 §3b-i), so adding a layer to a public service
        // must not quietly reset it to whatever this request asked for — that
        // would be a privilege change disguised as a publish.
        //
        // <b>And a service somebody else owns takes no layer from this owner — D-104, 2026-12-29.</b> The rule stood at
        // `POST /admin/layers` alone while nine other callers published through here, so it is asked where the
        // layer is written: `barred` leaves `chosen` empty, and with it the whole statement. An administrator's own
        // publish passes, and a service nobody owns is left alone, as they do at that door.
        const string Sql = """
            with wanted as (
                -- <b>Hosted data is always in 'hosted'; a registered table may be put in a
                -- folder.</b> Owner rule, 2026-08-17: *"turkiye klasoru sadece reference
                -- registered olanlar için. hosted olanların tamamı hosted'a gidecek."* So the
                -- requested folder is honoured for a registered source and ignored for the
                -- datastore, rather than the folder being derived for both as it was until
                -- today. A datastore publish that named a folder is told where it actually
                -- landed — the caller asked for something this server will not do, and
                -- answering 201 without saying so is the silent kind of refusal.
                select case
                         when d.is_datastore then 'hosted'
                         else nullif(trim(@folder), '')
                       end as name,
                       d.is_datastore
                from data_source d where d.id = @source
            ),
            barred as (
                select 1 from service s join item i on i.service_id = s.id, wanted w
                where lower(s.name) = lower(@service)
                  and coalesce(lower(s.folder), '') = coalesce(lower(w.name), '')
                  and i.owner_principal_id is not null and i.owner_principal_id <> @owner
                  and not exists (
                      select 1 from principal_role r join role_privilege p on p.role_name = r.role_name
                      where r.principal_id = @owner and p.privilege = 'admin:manageAllContent')
            ),
            chosen as (
                select w.name, w.is_datastore from wanted w where not exists (select 1 from barred)
            ),
            -- The register gains the folder a registered layer was published into, so the
            -- directory lists it and it survives the last service leaving. Nothing to do for
            -- 'hosted', which migration 18 seeded.
            registered as (
                insert into folder (name)
                select c.name from chosen c where c.name is not null and not c.is_datastore
                on conflict do nothing
                returning name
            ),
            existing as (
                select s.id from service s, chosen c
                where lower(s.name) = lower(@service)
                  and coalesce(lower(s.folder), '') = coalesce(lower(c.name), '')
            ),
            created as (
                -- next_layer_index starts at 1 because this statement is about
                -- to put a layer at 0. See `slot` for why it cannot be bumped
                -- afterwards.
                insert into service
                    (id, name, folder, kind, next_layer_index)
                select @new_service, @service, c.name, 'FeatureServer', 1
                from chosen c
                where not exists (select 1 from existing)
                returning id, 0 as layer_index
            ),
            created_item as (
                -- Its item in the same statement — ADR-056 §6. The reference is checked when the statement ends,
                -- by which time `created` has written the service it names.
                insert into item (id, kind, title, owner_principal_id, sharing, service_id)
                select id, 'service', @service, @owner, @sharing, id from created
                returning 1
            ),
            bumped as (
                -- <b>The index comes from a counter on the service row, not from
                -- max(index) + 1.</b> Group layers and feature layers live in
                -- different tables and cannot share a unique constraint, so a
                -- maximum computed across both races: two concurrent publishes
                -- read the same number and both succeed, and /FeatureServer/3
                -- becomes ambiguous. This update takes the service's row lock,
                -- which serialises allocation — and the counter never goes
                -- backwards, so an index freed by a removal is never handed out
                -- again to something new.
                update service
                set next_layer_index = next_layer_index + 1, updated_at = now()
                where id = (select id from existing)
                returning id, next_layer_index - 1 as layer_index
            ),
            slot as (
                -- <b>Two branches, because one statement cannot update a row it
                -- just inserted.</b> Every data-modifying CTE sees the same
                -- snapshot, so an `update service` that targeted the row
                -- `created` had produced matched nothing — and the layer insert,
                -- selecting from an empty slot, inserted nothing. The result was
                -- a service created with no layers and a 201 saying it worked,
                -- which is exactly what publishing into a brand-new service did
                -- from the moment the counter was introduced. It went unnoticed
                -- because every test afterwards published into a service that
                -- already existed.
                select id, layer_index from bumped
                union all
                select id, layer_index from created
            )
            -- <b>Two dead columns are no longer written — D-24.</b> `owner_principal_id`
            -- and `sharing` moved onto the service in migration 11 and nothing has read
            -- the layer's copies since. Writing them anyway is what made D-24 dangerous
            -- rather than merely untidy: a plausible value in a column nobody reads is
            -- what the next reader finds and believes. `owner_principal_id` is nullable
            -- and `sharing` defaults to 'private', so both simply stop being mentioned.
            --
            -- <b>And `is_hosted` stopped too, on 2026-08-24.</b> It was `not null` with no
            -- default, so omitting it failed the insert — the one writer that could not be
            -- removed by an edit. Migration 34 gives it a default, which is an expand and
            -- moves no reader version: the column still exists and still holds `false`,
            -- and nothing has to say so. **Migration 43 dropped all four on 2026-09-11 —
            -- D-33** — so naming one here now fails the insert rather than writing a lie.
            insert into layer
              (id, data_source_id, name, schema_name, table_name, geometry_column,
               identity_column, object_id_column, srid, geometry_type,
               service_id, layer_index, parent_layer_index, cache_seconds,
               symbology, symbology_updated_at, geodatabase)
            select
               @id, @source, @name, @schema, @table, @geometry,
               @identity, @objectid, @srid, @type,
               slot.id, slot.layer_index, @parent, @cache,
               -- <b>The drawing it was given, which this statement dropped until 2026-10-29</b>: LayerPublication
               -- carried a Symbology that only the composing publish read, so an analysis's drawn result arrived
               -- in one flat colour. Stamped only when there is one, as the composing publish stamps it.
               @symbology::text, case when @symbology::text is null then null else now() end,
               @geodatabase::jsonb
            from slot
            -- <b>The folder comes back with the index</b>, because the caller may have asked
            -- for one it did not get: a datastore publish naming 'turkiye' lands in 'hosted',
            -- and the response has to be able to say so rather than leave them to discover it
            -- from a 404 at the URL they expected.
            returning layer_index, (select name from chosen)
            """;

        await using NpgsqlCommand command = _dataSource.CreateCommand(Sql);
        command.Parameters.AddWithValue("id", id);
        command.Parameters.AddWithValue("new_service", ItemIds.Next());
        command.Parameters.AddWithValue("service", publication.ServiceName ?? publication.Name);
        command.Parameters.AddWithValue(
            "parent", (object?)publication.ParentLayerIndex ?? DBNull.Value);
        command.Parameters.AddWithValue(
            "cache", (object?)publication.CacheSeconds ?? DBNull.Value);
        command.Parameters.AddWithValue("source", publication.DataSourceId);
        command.Parameters.AddWithValue(
            "folder", (object?)publication.Folder?.Trim() ?? DBNull.Value);
        command.Parameters.AddWithValue("name", publication.Name);
        command.Parameters.AddWithValue("schema", publication.SchemaName);
        command.Parameters.AddWithValue("table", publication.TableName);
        command.Parameters.Add(new NpgsqlParameter("geometry", NpgsqlDbType.Text)
        {
            // Null for a table (ADR-213); a typed parameter, because an untyped null tells PostgreSQL nothing.
            Value = (object?)publication.GeometryColumn ?? DBNull.Value,
        });
        command.Parameters.AddWithValue("identity", publication.IdentityColumn);
        command.Parameters.AddWithValue(
            "geodatabase", (object?)GeodatabaseClasses.Write(publication.Geodatabase) ?? DBNull.Value);
        command.Parameters.AddWithValue("srid", publication.Srid);
        command.Parameters.Add(new NpgsqlParameter("type", NpgsqlDbType.Text)
        {
            // Null for a table (ADR-213). Not ToString() on the nullable, which answers "" for null and would write a
            // geometry type that is neither a type nor its absence.
            Value = publication.GeometryType is { } kind ? kind.ToString() : DBNull.Value,
        });
        command.Parameters.AddWithValue("owner", owner);
        command.Parameters.AddWithValue("sharing", Wire(publication.Sharing));
        command.Parameters.Add(new NpgsqlParameter("symbology", NpgsqlDbType.Text) { Value = (object?)publication.Symbology ?? DBNull.Value });
        command.Parameters.Add(new NpgsqlParameter("objectid", NpgsqlDbType.Text)
        {
            Value = (object?)publication.ObjectIdColumn ?? DBNull.Value,
        });

        int at = 0;
        string? landed = null;
        bool published = false;

        await using (NpgsqlDataReader reader =
            await command.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false))
        {
            if (await reader.ReadAsync(cancellationToken).ConfigureAwait(false))
            {
                published = true;
                at = reader.GetInt32(0);
                landed = reader.IsDBNull(1) ? null : reader.GetString(1);
            }
        }

        /*
          <b>No row means nothing was written, and until 2026-08-23 this said nothing.</b>
          [D-147](../../../docs/architecture-debt.md): `chosen` reads the data source, and every
          insert below selects from it, so an id that matches no row makes the entire statement a
          no-op. `at` stayed 0, `landed` stayed null, and the address returned below was the one
          computed in memory before the statement ran — so `POST /admin/layers` with a data
          source that does not exist answered **201 Created** with an id, a service name and a
          URL, and the store had fourteen layers before and after.

          <b>The comment on `slot` above records the same class of defect from June</b> — a
          service created with no layers and a 201 saying it worked — which is the argument for
          checking the row count rather than for reading the CTE more carefully next time.

          <b>Two things lead here, and the source is asked about to tell them apart.</b> Every other
          failure in this statement raises: a duplicate name is 23505, a missing service is 23503, a
          bad enum is 23514. Zero rows is a source nothing matches, or a service somebody else owns.
        */
        if (!published)
        {
            await using NpgsqlCommand known = _dataSource.CreateCommand("select 1 from data_source where id = @source");
            known.Parameters.AddWithValue("source", publication.DataSourceId);

            if (await known.ExecuteScalarAsync(cancellationToken).ConfigureAwait(false) is not null)
            {
                throw new ServiceOfAnotherException(publication.ServiceName ?? publication.Name);
            }

            throw new UnknownDataSourceException(publication.DataSourceId);
        }

        return new PublishedLayerAddress(
            id,
            publication.ServiceName ?? publication.Name,
            at,
            landed);
    }

    /// <inheritdoc/>
    public async Task<bool> IsItemIdUsedAsync(Guid id, CancellationToken cancellationToken)
    {
        await using NpgsqlCommand command = _dataSource.CreateCommand(
            "select exists (select 1 from item where id = @id) or exists (select 1 from service where id = @id)");
        command.Parameters.AddWithValue("id", id);
        return await command.ExecuteScalarAsync(cancellationToken).ConfigureAwait(false) is true;
    }

    /// <inheritdoc/>
    public async Task<bool> SetCacheLifetimeAsync(
        Guid layerId, int? seconds, CancellationToken cancellationToken)
    {
        await using NpgsqlCommand command = _dataSource.CreateCommand(
            "update layer set cache_seconds = @seconds, updated_at = now() where id = @id");

        command.Parameters.AddWithValue("id", layerId);
        command.Parameters.AddWithValue("seconds", (object?)seconds ?? DBNull.Value);

        return await command.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false) > 0;
    }

    /// <inheritdoc/>
    public async Task<bool> SetStaleLimitAsync(
        Guid layerId, int? seconds, CancellationToken cancellationToken)
    {
        await using NpgsqlCommand command = _dataSource.CreateCommand(
            "update layer set stale_seconds = @seconds, updated_at = now() where id = @id");

        command.Parameters.AddWithValue("id", layerId);
        command.Parameters.Add(new NpgsqlParameter("seconds", NpgsqlDbType.Integer) { Value = (object?)seconds ?? DBNull.Value });

        return await command.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false) > 0;
    }

    /// <inheritdoc/>
    public async Task<bool> SetTileCacheQuotaAsync(
        Guid serviceId, int? megabytes, CancellationToken cancellationToken)
    {
        await using NpgsqlCommand command = _dataSource.CreateCommand(
            "update service set tile_cache_quota_mb = @megabytes, updated_at = now() where id = @id");

        command.Parameters.AddWithValue("id", serviceId);
        command.Parameters.Add(new NpgsqlParameter("megabytes", NpgsqlDbType.Integer) { Value = (object?)megabytes ?? DBNull.Value });

        return await command.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false) > 0;
    }

    /// <inheritdoc/>
    public async Task<bool> SetLayerTitleAsync(Guid id, string? title, CancellationToken cancellationToken)
    {
        await using NpgsqlCommand command = _dataSource.CreateCommand(
            "update layer set title = @title, updated_at = now() where id = @id");

        command.Parameters.AddWithValue("id", id);
        command.Parameters.Add(new NpgsqlParameter("title", NpgsqlDbType.Text) { Value = (object?)title ?? DBNull.Value });

        return await command.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false) > 0;
    }

    /// <inheritdoc/>
    public async Task<bool> SetVisibleRangeAsync(
        Guid id, double minScale, double maxScale, CancellationToken cancellationToken)
    {
        await using NpgsqlCommand command = _dataSource.CreateCommand(
            // A range set is an answer to the dense tile's note, whatever it says (D-267).
            "update layer set min_scale = @min, max_scale = @max, dense_tile = null, updated_at = now() where id = @id");

        command.Parameters.AddWithValue("id", id);
        command.Parameters.AddWithValue("min", minScale);
        command.Parameters.AddWithValue("max", maxScale);

        return await command.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false) > 0;
    }

    /// <inheritdoc/>
    /// <remarks>
    /// <b>The condition is in the statement</b>, so several nodes drawing dense tiles of one layer write it a few
    /// times at most rather than once per tile, and a kept note comes back only for a tile twice as dense. Not
    /// <c>updated_at</c>: nothing about the layer changed, only what was seen of it.
    /// </remarks>
    public async Task<bool> NoteDenseTileAsync(Guid id, DenseTile tile, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(tile);

        await using NpgsqlCommand command = _dataSource.CreateCommand(
            """
            update layer set dense_tile = jsonb_build_object(
                    'level', @level, 'x', @x, 'y', @y, 'features', @features, 'noted', @noted, 'kept', false)
             where id = @id
               and (dense_tile is null
                    or (not coalesce((dense_tile ->> 'kept')::boolean, false)
                        and (dense_tile ->> 'features')::integer < @features)
                    or (coalesce((dense_tile ->> 'kept')::boolean, false)
                        and (dense_tile ->> 'features')::integer * 2 <= @features))
            """);

        command.Parameters.AddWithValue("id", id);
        command.Parameters.AddWithValue("level", tile.Level);
        command.Parameters.AddWithValue("x", tile.X);
        command.Parameters.AddWithValue("y", tile.Y);
        command.Parameters.AddWithValue("features", tile.Features);
        command.Parameters.AddWithValue("noted", tile.Noted.UtcDateTime.ToString("O", CultureInfo.InvariantCulture));

        return await command.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false) > 0;
    }

    /// <inheritdoc/>
    public async Task<bool> KeepVisibleRangeAsync(Guid id, CancellationToken cancellationToken)
    {
        await using NpgsqlCommand command = _dataSource.CreateCommand(
            "update layer set dense_tile = dense_tile || '{\"kept\": true}'::jsonb where id = @id and dense_tile is not null");

        command.Parameters.AddWithValue("id", id);

        return await command.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false) > 0;
    }

    /// <inheritdoc/>
    public async Task<bool> SetTimeFieldAsync(
        Guid layerId, string? field, CancellationToken cancellationToken)
    {
        await using NpgsqlCommand command = _dataSource.CreateCommand(
            "update layer set time_field = @field, updated_at = now() where id = @id");

        command.Parameters.AddWithValue("id", layerId);
        command.Parameters.AddWithValue("field", (object?)field ?? DBNull.Value);

        return await command.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false) > 0;
    }

    /// <inheritdoc/>
    public async Task<bool> SetGeodatabaseAsync(
        Guid layerId, Graticula.Catalog.GeodatabaseReading? reading, CancellationToken cancellationToken)
    {
        await using NpgsqlCommand command = _dataSource.CreateCommand(
            "update layer set geodatabase = @reading::jsonb, updated_at = now() where id = @id");

        command.Parameters.AddWithValue("id", layerId);
        command.Parameters.AddWithValue(
            "reading", NpgsqlTypes.NpgsqlDbType.Text, (object?)GeodatabaseClasses.Write(reading) ?? DBNull.Value);

        return await command.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false) > 0;
    }

    /// <inheritdoc/>
    public async Task<bool> SetFieldOverridesAsync(
        Guid layerId,
        IReadOnlyList<Graticula.Catalog.FieldOverride> fieldOverrides,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(fieldOverrides);

        await using NpgsqlCommand command = _dataSource.CreateCommand(
            "update layer set field_overrides = @overrides::jsonb, updated_at = now() "
            + "where id = @id");

        command.Parameters.AddWithValue("id", layerId);
        command.Parameters.AddWithValue("overrides", FieldOverrideJson.Write(fieldOverrides));

        return await command.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false) > 0;
    }

    /// <inheritdoc/>
    public async Task<bool> SetContingentValuesAsync(
        Guid layerId,
        Graticula.Catalog.ContingentValues? values,
        CancellationToken cancellationToken)
    {
        await using NpgsqlCommand command = _dataSource.CreateCommand(
            "update layer set contingent_values = @values::jsonb, updated_at = now() where id = @id");

        command.Parameters.AddWithValue("id", layerId);
        command.Parameters.AddWithValue(
            "values", NpgsqlTypes.NpgsqlDbType.Text, (object?)ContingentValueJson.Serialize(values) ?? DBNull.Value);

        return await command.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false) > 0;
    }

    /// <inheritdoc/>
    public async Task<bool> SetOrientedImageryAsync(
        Guid layerId, string? properties, Guid? imageStore, CancellationToken cancellationToken)
    {
        await using NpgsqlCommand command = _dataSource.CreateCommand(
            "update layer set oriented_imagery = @properties::jsonb, image_store = @store, updated_at = now() where id = @id");

        command.Parameters.AddWithValue("id", layerId);
        command.Parameters.AddWithValue("properties", NpgsqlTypes.NpgsqlDbType.Text, (object?)properties ?? DBNull.Value);
        command.Parameters.AddWithValue(
            "store", NpgsqlTypes.NpgsqlDbType.Uuid, properties is null || imageStore is null ? DBNull.Value : imageStore.Value);

        return await command.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false) > 0;
    }

    /// <inheritdoc/>
    public async Task<Guid?> CreateEmptyServiceAsync(
        string name, string folder, Guid owner, CancellationToken cancellationToken)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(name);
        ArgumentException.ThrowIfNullOrWhiteSpace(folder);

        // One statement, so the service and its item arrive together (ADR-056 §6). `on conflict do nothing` against
        // the name's unique index makes a repeated create a null — the caller's 409 — rather than an exception, and
        // the item insert then selects from nothing.
        const string Sql = """
            with created as (
                insert into service (id, name, folder, kind, status, next_layer_index)
                values (@id, @name, @folder, 'FeatureServer', 'started', 0)
                on conflict do nothing
                returning id
            )
            insert into item (id, kind, title, owner_principal_id, sharing, service_id)
            select id, 'service', @name, @owner, 'private', id from created
            returning service_id
            """;

        await using NpgsqlCommand command = _dataSource.CreateCommand(Sql);
        command.Parameters.AddWithValue("id", ItemIds.Next());
        command.Parameters.AddWithValue("name", name.Trim());
        command.Parameters.AddWithValue("folder", folder.Trim());
        command.Parameters.AddWithValue("owner", owner);

        return await command.ExecuteScalarAsync(cancellationToken).ConfigureAwait(false) is Guid id ? id : null;
    }

    /// <inheritdoc/>
    public async Task<GroupLayerAddress?> CreateGroupLayerAsync(
        string? folder,
        string serviceName,
        string name,
        int? parentLayerIndex,
        CancellationToken cancellationToken)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(serviceName);
        ArgumentException.ThrowIfNullOrWhiteSpace(name);

        Guid id = Guid.NewGuid();

        // Same counter, same row lock, same guarantee as publishing a layer:
        // one index, allocated once, never reused.
        const string Sql = """
            with target as (
                select id from service
                where lower(name) = lower(@service)
                  and coalesce(lower(folder), '') = coalesce(lower(@folder), '')
            ),
            slot as (
                update service
                set next_layer_index = next_layer_index + 1, updated_at = now()
                where id = (select id from target)
                returning id, next_layer_index - 1 as layer_index
            )
            insert into group_layer (id, service_id, layer_index, name, parent_layer_index)
            select @id, slot.id, slot.layer_index, @name, @parent
            from slot
            returning layer_index
            """;

        await using NpgsqlCommand command = _dataSource.CreateCommand(Sql);
        command.Parameters.AddWithValue("id", id);
        command.Parameters.AddWithValue("service", serviceName);
        command.Parameters.AddWithValue("folder", (object?)folder ?? DBNull.Value);
        command.Parameters.AddWithValue("name", name);
        command.Parameters.AddWithValue("parent", (object?)parentLayerIndex ?? DBNull.Value);

        object? index = await command.ExecuteScalarAsync(cancellationToken).ConfigureAwait(false);

        // No rows means no such service. The foreign key covers a parent that is
        // not a group; this covers a service that is not there at all.
        return index is int at ? new GroupLayerAddress(id, at) : null;
    }

    /// <inheritdoc/>
    public async Task<Guid> EnsureDatastoreAsync(
        string connectionString, CancellationToken cancellationToken)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(connectionString);

        // The partial unique index on (true) where is_datastore is what makes
        // the conflict target work: at most one row can ever carry the flag, so
        // "insert the datastore" and "update the datastore" are the same
        // statement and cannot race into two.
        const string Sql = """
            insert into data_source (id, name, kind, connection_secret, key_version, is_datastore)
            values (@id, @name, 'postgis', @secret, @version, true)
            on conflict ((true)) where is_datastore do update
              set connection_secret = excluded.connection_secret,
                  key_version       = excluded.key_version,
                  updated_at        = now()
            returning id
            """;

        await using NpgsqlCommand command = _dataSource.CreateCommand(Sql);
        command.Parameters.AddWithValue("id", Guid.NewGuid());
        command.Parameters.AddWithValue("name", DatastoreName);
        command.Parameters.AddWithValue(
            "secret", NpgsqlDbType.Bytea, _secrets.Protect(connectionString));
        command.Parameters.AddWithValue("version", _secrets.KeyVersion);

        return (Guid)(await command.ExecuteScalarAsync(cancellationToken).ConfigureAwait(false))!;
    }

    /// <summary>Sets the reference a service is served in, or clears it.</summary>
    /// <param name="folder">The service's folder, or null for the root.</param>
    /// <param name="name">The service within that folder.</param>
    /// <param name="srid">The reference, or null for each layer's own.</param>
    /// <param name="cancellationToken">Cancellation.</param>
    /// <returns>True when the service was found.</returns>
    /// <remarks>
    /// <para>
    /// <b>Null clears rather than leaves alone, and the caller has to be able to say so.</b>
    /// A service that has chosen a reference and wants to stop having one is a real request —
    /// the tables are the answer again — and an API where null means *no change* has no way to
    /// express it. ADR-057 §5c, migration 39.
    /// </para>
    /// <para>
    /// <b>Folder and name, and the folder half was missing until
    /// [D-275](../../docs/architecture-debt.md).</b> The statement matched the name alone, so
    /// setting a reference on <c>a/roads</c> set it on <c>b/roads</c> as well. The predicate is
    /// <c>service_name_in_folder_ci</c>'s own expression, as <see cref="FindServiceAtAsync"/>'s is.
    /// </para>
    /// </remarks>
    public async Task<bool> SetServiceSridAsync(
        string? folder, string name, int? srid, CancellationToken cancellationToken)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(name);

        const string Sql = """
            update service set srid = @srid
             where lower(name) = lower(@name)
               and coalesce(lower(folder), '') = coalesce(lower(@folder), '')
            """;

        await using NpgsqlCommand command = _dataSource.CreateCommand(Sql);
        command.Parameters.AddWithValue("name", name);
        command.Parameters.AddWithValue("folder", (object?)folder ?? DBNull.Value);
        command.Parameters.AddWithValue("srid", (object?)srid ?? DBNull.Value);

        return await command.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false) > 0;
    }

    /// <summary>Sets the grid a service's vector tiles are cut on, or clears it back to Web Mercator — ADR-096.</summary>
    /// <param name="folder">The service's folder, or null for the root.</param>
    /// <param name="name">The service within that folder.</param>
    /// <param name="scheme">The grid as <c>VectorTileScheme.ToJson</c> writes it, or null for Web Mercator.</param>
    /// <param name="cancellationToken">Cancellation.</param>
    /// <returns>True when the service was found.</returns>
    /// <remarks>
    /// <b>By folder and name, as <see cref="SetServiceSridAsync"/> is since D-275</b>, with the same
    /// predicate — so a grid set on <c>a/roads</c> is not set on <c>b/roads</c>.
    /// </remarks>
    public async Task<bool> SetServiceTilingSchemeAsync(
        string? folder, string name, string? scheme, CancellationToken cancellationToken)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(name);

        const string Sql = """
            update service set tiling_scheme = @scheme::jsonb
             where lower(name) = lower(@name)
               and coalesce(lower(folder), '') = coalesce(lower(@folder), '')
            """;

        await using NpgsqlCommand command = _dataSource.CreateCommand(Sql);
        command.Parameters.AddWithValue("name", name);
        command.Parameters.AddWithValue("folder", (object?)folder ?? DBNull.Value);
        command.Parameters.Add(new NpgsqlParameter("scheme", NpgsqlDbType.Text) { Value = (object?)scheme ?? DBNull.Value });

        return await command.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false) > 0;
    }

    /// <summary>
    /// The reserved name of the datastore source.
    /// </summary>
    /// <remarks>
    /// Reserved so an administrator cannot register an unrelated database under
    /// the same name and have it appear, in every listing, to be the datastore.
    /// </remarks>
    public const string DatastoreName = "datastore";

    /// <inheritdoc/>
    public async Task<IReadOnlyList<AdminLayer>> ListLayersAsync(CancellationToken cancellationToken)
    {
        // <b>Sharing and status from the service, not from the layer.</b> Migration 11 moved
        // both onto the container and this listing kept reading the layer's copies, so it
        // reported a sharing scope and a status that nothing enforces — and disagreed with
        // /admin/featureservices about the same service. Found 2026-08-17 by stopping a layer
        // and watching it keep serving.
        const string Sql = """
            select l.id, l.name, d.name, l.schema_name, l.table_name, i.sharing,
                   i.owner_principal_id, p.name, l.object_id_column, s.status,
                   d.is_datastore, s.name, s.folder, l.layer_index,

                   -- Q-129, on the end: the console shows a declaration that is set and
                   -- a control that shows nothing is a control nobody trusts.
                   l.time_field,

                   -- <b>D-159, and the same sentence turned out to be literally true one
                   -- column along.</b> The console has read `l.cacheSeconds` off this
                   -- listing since the tile-cache control was written, and this listing
                   -- has never selected it — so the box was blank for every layer, and
                   -- pressing Set with a blank box sent 0, which means *never cache*.
                   l.cache_seconds,

                   -- ADR-070: the scales it draws at, so the console shows what is set.
                   l.min_scale, l.max_scale,

                   -- <b>The source's kind, and whether the tile face answers is decided from it in C#.</b>
                   -- D-264 moved the tile question off `is_datastore` and into a `kind in (...)` list
                   -- here, which was a second copy of `VectorTileEndpoints.Tileable`; `TileSources.Tiled`
                   -- is the one place the rule lives, asked by this listing and by the tile face alike.
                   -- Since ADR-206 it asks `is_datastore` alone; the kind is still read for the lifetime.
                   d.kind,

                   -- ADR-179: the title the OGC faces show, so Studio shows what is set.
                   l.title,

                   -- D-267: the densest tile drawn past the range's measure, so the range is suggested again.
                   l.dense_tile::text,

                   -- ADR-326: the declared geometry kind, so New item › Locator lists point layers from this one read.
                   l.geometry_type
            from layer l
            join data_source d on d.id = l.data_source_id
            join service s on s.id = l.service_id
            join item i on i.service_id = s.id
            left join principal p on p.id = i.owner_principal_id
            order by l.name
            """;

        await using NpgsqlCommand command = _dataSource.CreateCommand(Sql);
        await using NpgsqlDataReader reader =
            await command.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);

        List<AdminLayer> layers = [];

        while (await reader.ReadAsync(cancellationToken).ConfigureAwait(false))
        {
            layers.Add(new AdminLayer(
                reader.GetGuid(0),
                reader.GetString(1),
                reader.GetString(2),
                $"{reader.GetString(3)}.{reader.GetString(4)}",
                Parse(reader.GetString(5)),
                reader.IsDBNull(6) ? null : reader.GetGuid(6),
                reader.IsDBNull(7) ? null : reader.GetString(7),
                !reader.IsDBNull(8),
                ParseStatus(reader.GetString(9)),
                reader.GetBoolean(10),
                reader.GetString(11),
                reader.IsDBNull(12) ? null : reader.GetString(12),
                reader.GetInt32(13),
                reader.IsDBNull(14) ? null : reader.GetString(14),
                reader.IsDBNull(15) ? null : reader.GetInt32(15),
                reader.IsDBNull(16) ? null : reader.GetDouble(16),
                reader.IsDBNull(17) ? null : reader.GetDouble(17),
                TileSources.Tiled(reader.GetBoolean(10)),
                reader.GetString(18),
                reader.IsDBNull(19) ? null : reader.GetString(19),
                reader.IsDBNull(20) ? null : DenseTileOf(reader.GetString(20)),
                reader.IsDBNull(21) ? null : reader.GetString(21)));
        }

        return layers;
    }

    /// <summary>Reads <c>layer.dense_tile</c> as <see cref="NoteDenseTileAsync"/> wrote it.</summary>
    /// <param name="json">The column.</param>
    /// <returns>The note.</returns>
    private static DenseTile DenseTileOf(string json)
    {
        using JsonDocument document = JsonDocument.Parse(json);
        JsonElement r = document.RootElement;

        return new DenseTile(
            r.GetProperty("level").GetInt32(),
            r.GetProperty("x").GetInt32(),
            r.GetProperty("y").GetInt32(),
            r.GetProperty("features").GetInt32(),
            DateTimeOffset.Parse(r.GetProperty("noted").GetString()!, CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal),
            r.TryGetProperty("kept", out JsonElement kept) && kept.ValueKind == JsonValueKind.True);
    }

    /// <inheritdoc/>
    /// <remarks>
    /// <b>A union, and the reason is in the type's own comment.</b> The register is the
    /// source of truth for a folder's *existence*, and <c>service.folder</c> is still where
    /// membership lives with no foreign key between them (migration 18, expand only). So a
    /// folder that a service points at and the register does not hold is reported anyway,
    /// marked as unregistered — the alternative is a folder that answers at its URL and is
    /// absent from the list of folders, which is the fault this whole change is fixing.
    /// </remarks>
    public async Task<IReadOnlyList<AdminFolder>> ListFoldersAsync(
        CancellationToken cancellationToken)
    {
        const string Sql = """
            with names as (
                select name, true as registered from folder
                union
                select distinct folder, false from service
                 where folder is not null and folder <> ''
                union
                select distinct folder, false from system_service
                 where folder is not null and folder <> ''
            ),
            folded as (
                select lower(name) as key,
                       min(name) as name,
                       bool_or(registered) as registered
                  from names group by lower(name)
            )
            select f.name,
                   (select count(*) from service s
                     where lower(coalesce(s.folder, '')) = f.key),
                   (select count(*) from system_service y
                     where lower(coalesce(y.folder, '')) = f.key),
                   (select count(*) from layer l
                     join service s2 on s2.id = l.service_id
                     where lower(coalesce(s2.folder, '')) = f.key),
                   f.registered
              from folded f
             order by lower(f.name)
            """;

        await using NpgsqlCommand command = _dataSource.CreateCommand(Sql);
        await using NpgsqlDataReader reader =
            await command.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);

        List<AdminFolder> folders = [];

        while (await reader.ReadAsync(cancellationToken).ConfigureAwait(false))
        {
            folders.Add(new AdminFolder(
                reader.GetString(0),
                (int)reader.GetInt64(1),
                (int)reader.GetInt64(2),
                (int)reader.GetInt64(3),
                reader.GetBoolean(4)));
        }

        return folders;
    }

    /// <inheritdoc/>
    public async Task<bool> CreateFolderAsync(
        string name, Guid? owner, CancellationToken cancellationToken)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(name);

        // The unique index is on lower(name), so this is what makes the call idempotent
        // rather than a 23505 the caller has to interpret.
        const string Sql = """
            insert into folder (name, owner_principal_id)
            values (@name, @owner)
            on conflict do nothing
            returning name
            """;

        await using NpgsqlCommand command = _dataSource.CreateCommand(Sql);
        command.Parameters.AddWithValue("name", name.Trim());
        command.Parameters.AddWithValue("owner", (object?)owner ?? DBNull.Value);

        return await command.ExecuteScalarAsync(cancellationToken).ConfigureAwait(false) is not null;
    }

    /// <inheritdoc/>
    /// <remarks>
    /// <b>Emptiness is part of the statement</b>, for the same reason a service delete puts
    /// it there: a check followed by a delete leaves a window in which something is
    /// published into the folder between the two.
    /// </remarks>
    public async Task<(Removal Outcome, int Services, int SystemServices)> DeleteFolderAsync(
        string name, CancellationToken cancellationToken)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(name);

        const string Delete = """
            delete from folder f
             where lower(f.name) = lower(@name)
               and not exists (
                     select 1 from service s
                      where lower(coalesce(s.folder, '')) = lower(f.name))
               and not exists (
                     select 1 from system_service y
                      where lower(coalesce(y.folder, '')) = lower(f.name))
            """;

        await using NpgsqlCommand delete = _dataSource.CreateCommand(Delete);
        delete.Parameters.AddWithValue("name", name);

        if (await delete.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false) > 0)
        {
            return (Removal.Removed, 0, 0);
        }

        const string Holds = """
            select (select count(*) from service s
                     where lower(coalesce(s.folder, '')) = lower(@name)),
                   (select count(*) from system_service y
                     where lower(coalesce(y.folder, '')) = lower(@name)),
                   exists (select 1 from folder f where lower(f.name) = lower(@name))
            """;

        await using NpgsqlCommand holds = _dataSource.CreateCommand(Holds);
        holds.Parameters.AddWithValue("name", name);

        await using NpgsqlDataReader reader =
            await holds.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);

        await reader.ReadAsync(cancellationToken).ConfigureAwait(false);

        int services = (int)reader.GetInt64(0);
        int system = (int)reader.GetInt64(1);
        bool registered = reader.GetBoolean(2);

        // Not in the register and nothing points at it: there is no such folder. Not in the
        // register but something does point at it is *occupied*, not absent — the folder is
        // real enough to serve a URL, and saying "no such folder" would be a lie the
        // directory contradicts.
        return (services + system == 0 && !registered ? Removal.Absent : Removal.Occupied,
                services, system);
    }

    /// <inheritdoc/>
    /// <remarks>
    /// <b>Counted in the query rather than by reading the rows.</b> A service holding
    /// three thousand layers is a legitimate shape and the console only wants the
    /// number; two correlated subqueries answer it without carrying the layers back.
    /// </remarks>
    public async Task<IReadOnlyList<AdminService>> ListServicesAsync(
        CancellationToken cancellationToken)
    {
        // The cover is the lowest-numbered layer, which is layer 0 for everything published
        // here and the first surviving one after a delete. Ordered rather than assumed: index
        // 0 is not reserved, and a service whose first layer was unpublished still has a
        // member to draw and to address. <b>A layer with geometry — ADR-213</b>: a table has no picture,
        // and a service of tables only has no cover. Layers and tables are counted apart.
        const string Sql = """
            select s.id, s.name, s.folder, s.kind, i.sharing, s.status, i.description, p.name,
                   (select count(*) from layer l where l.service_id = s.id and l.geometry_column is not null),
                   (select count(*) from group_layer g where g.service_id = s.id),
                   (select l.name from layer l
                     where l.service_id = s.id and l.geometry_column is not null order by l.layer_index limit 1),
                   (select l.layer_index from layer l
                     where l.service_id = s.id and l.geometry_column is not null order by l.layer_index limit 1),
                   s.updated_at, s.created_at,
                   (select count(*) from layer l where l.service_id = s.id and l.geometry_column is null)
            from service s
            join item i on i.service_id = s.id
            left join principal p on p.id = i.owner_principal_id
            order by coalesce(s.folder, ''), lower(s.name)
            """;

        await using NpgsqlCommand command = _dataSource.CreateCommand(Sql);
        await using NpgsqlDataReader reader =
            await command.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);

        List<AdminService> services = [];

        while (await reader.ReadAsync(cancellationToken).ConfigureAwait(false))
        {
            services.Add(new AdminService(
                reader.GetGuid(0),
                reader.GetString(1),
                reader.IsDBNull(2) ? null : reader.GetString(2),
                reader.GetString(3),
                Parse(reader.GetString(4)),
                ParseStatus(reader.GetString(5)),
                reader.IsDBNull(6) ? null : reader.GetString(6),
                reader.IsDBNull(7) ? null : reader.GetString(7),
                (int)reader.GetInt64(8),
                (int)reader.GetInt64(9),
                reader.IsDBNull(10)
                    ? null
                    : new AdminServiceCover(reader.GetString(10), reader.GetInt32(11)),
                reader.GetFieldValue<DateTimeOffset>(12),
                reader.GetFieldValue<DateTimeOffset>(13))
            {
                Tables = (int)reader.GetInt64(14),
            });
        }

        return services;
    }

    /// <inheritdoc/>
    public async Task<bool> TouchServiceAsync(Guid serviceId, CancellationToken cancellationToken)
    {
        await using NpgsqlCommand command = _dataSource.CreateCommand(
            "update service set updated_at = now() where id = @id");

        command.Parameters.AddWithValue("id", serviceId);

        return await command.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false) > 0;
    }

    /// <inheritdoc/>
    public async Task MarkLayersChangedAsync(
        IReadOnlyCollection<Guid> layerIds, bool data, bool schema, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(layerIds);

        if (layerIds.Count == 0 || !(data || schema))
        {
            return;
        }

        await using NpgsqlCommand command = _dataSource.CreateCommand(
            "update layer set data_changed_at = case when @data then now() else data_changed_at end, "
            + "schema_changed_at = case when @schema then now() else schema_changed_at end where id = any(@ids)");

        command.Parameters.AddWithValue("ids", layerIds.ToArray());
        command.Parameters.AddWithValue("data", data);
        command.Parameters.AddWithValue("schema", schema);

        await command.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
    }

    /// <inheritdoc/>
    public async Task<ServiceAtAddress?> FindServiceAtAsync(
        string? folder, string name, CancellationToken cancellationToken)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(name);

        // <b>The index's own expression, not a lookalike.</b> `service_name_in_folder_ci` is on
        // `(coalesce(lower(folder), ''), lower(name))`; writing `s.folder = @folder` here would
        // agree with it for every name anybody has typed so far and disagree the first time two
        // folders differ only in case — and it would disagree in the direction that answers
        // *free* about a name the insert then refuses, which is the one answer of the three that
        // is not discovered until the composition is finished.
        const string Sql = """
            select s.id, s.name, s.folder, i.owner_principal_id, p.name,
                   (select count(*) from layer l where l.service_id = s.id),
                   (select count(*) from group_layer g where g.service_id = s.id),
                   s.created_at
              from service s
              join item i on i.service_id = s.id
              left join principal p on p.id = i.owner_principal_id
             where coalesce(lower(s.folder), '') = coalesce(lower(@folder), '')
               and lower(s.name) = lower(@name)
            """;

        await using NpgsqlCommand command = _dataSource.CreateCommand(Sql);
        command.Parameters.AddWithValue("name", name);
        command.Parameters.AddWithValue("folder", (object?)folder ?? DBNull.Value);

        await using NpgsqlDataReader reader =
            await command.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);

        if (!await reader.ReadAsync(cancellationToken).ConfigureAwait(false))
        {
            return null;
        }

        return new ServiceAtAddress(
            reader.GetGuid(0),
            reader.GetString(1),
            reader.IsDBNull(2) ? null : reader.GetString(2),
            reader.IsDBNull(3) ? null : reader.GetGuid(3),
            reader.IsDBNull(4) ? null : reader.GetString(4),
            (int)reader.GetInt64(5),
            (int)reader.GetInt64(6),
            reader.GetFieldValue<DateTimeOffset>(7));
    }

    /// <inheritdoc/>
    /// <remarks>
    /// <para>
    /// <b>One statement, and the emptiness is part of the <c>where</c>.</b> Checking
    /// first and deleting second would leave a window in which a layer is published
    /// into the service between the two — and the delete would then take it along,
    /// because <c>layer.service_id</c> cascades. Making the condition part of the delete
    /// hands that race to the database instead of losing it here.
    /// </para>
    /// <para>
    /// The counts come from a second read, taken only when nothing was deleted, so the
    /// refusal can say what is in the way. Reading them afterwards is sound: whatever
    /// they are now, they were not zero at the moment that mattered.
    /// </para>
    /// </remarks>
    public async Task<(Removal Outcome, int Layers, int Groups)> DeleteServiceAsync(
        string name,
        string? folder,
        CancellationToken cancellationToken)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(name);

        const string Delete = """
            delete from service s
             where lower(s.name) = lower(@name)
               and coalesce(lower(s.folder), '') = coalesce(lower(@folder), '')
               and not exists (select 1 from layer l where l.service_id = s.id)
               and not exists (select 1 from group_layer g where g.service_id = s.id)
            """;

        await using NpgsqlCommand delete = _dataSource.CreateCommand(Delete);
        delete.Parameters.AddWithValue("name", name);
        delete.Parameters.AddWithValue("folder", (object?)folder ?? DBNull.Value);

        if (await delete.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false) > 0)
        {
            return (Removal.Removed, 0, 0);
        }

        const string Holds = """
            select (select count(*) from layer l where l.service_id = s.id),
                   (select count(*) from group_layer g where g.service_id = s.id)
              from service s
             where lower(s.name) = lower(@name)
               and coalesce(lower(s.folder), '') = coalesce(lower(@folder), '')
            """;

        await using NpgsqlCommand holds = _dataSource.CreateCommand(Holds);
        holds.Parameters.AddWithValue("name", name);
        holds.Parameters.AddWithValue("folder", (object?)folder ?? DBNull.Value);

        await using NpgsqlDataReader reader =
            await holds.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);

        if (!await reader.ReadAsync(cancellationToken).ConfigureAwait(false))
        {
            return (Removal.Absent, 0, 0);
        }

        return (Removal.Occupied, (int)reader.GetInt64(0), (int)reader.GetInt64(1));
    }

    /// <inheritdoc/>
    /// <remarks>
    /// <b>The same shape, and the children are counted from both tables.</b> A group may
    /// hold feature layers and other groups, and migration 12's foreign keys mean the
    /// database would refuse this anyway — but it would refuse with a constraint name,
    /// and an operator reading <c>layer_parent_is_a_group</c> learns nothing about which
    /// layers to move.
    /// </remarks>
    public async Task<(Removal Outcome, int Children)> DeleteGroupLayerAsync(
        string name,
        string? folder,
        int index,
        CancellationToken cancellationToken)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(name);

        const string Delete = """
            delete from group_layer g
             using service s
             where g.service_id = s.id
               and g.layer_index = @index
               and lower(s.name) = lower(@name)
               and coalesce(lower(s.folder), '') = coalesce(lower(@folder), '')
               and not exists (
                     select 1 from layer l
                      where l.service_id = s.id and l.parent_layer_index = g.layer_index)
               and not exists (
                     select 1 from group_layer c
                      where c.service_id = s.id and c.parent_layer_index = g.layer_index)
            """;

        await using NpgsqlCommand delete = _dataSource.CreateCommand(Delete);
        delete.Parameters.AddWithValue("name", name);
        delete.Parameters.AddWithValue("folder", (object?)folder ?? DBNull.Value);
        delete.Parameters.AddWithValue("index", index);

        if (await delete.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false) > 0)
        {
            return (Removal.Removed, 0);
        }

        const string Holds = """
            select (select count(*) from layer l
                     where l.service_id = s.id and l.parent_layer_index = g.layer_index)
                 + (select count(*) from group_layer c
                     where c.service_id = s.id and c.parent_layer_index = g.layer_index)
              from group_layer g
              join service s on s.id = g.service_id
             where g.layer_index = @index
               and lower(s.name) = lower(@name)
               and coalesce(lower(s.folder), '') = coalesce(lower(@folder), '')
            """;

        await using NpgsqlCommand holds = _dataSource.CreateCommand(Holds);
        holds.Parameters.AddWithValue("name", name);
        holds.Parameters.AddWithValue("folder", (object?)folder ?? DBNull.Value);
        holds.Parameters.AddWithValue("index", index);

        await using NpgsqlDataReader reader =
            await holds.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);

        if (!await reader.ReadAsync(cancellationToken).ConfigureAwait(false))
        {
            return (Removal.Absent, 0);
        }

        return (Removal.Occupied, (int)reader.GetInt64(0));
    }

    /// <inheritdoc/>
    /// <remarks>
    /// <b>The first row of several was the answer until
    /// [D-275](../../docs/architecture-debt.md).</b> With no folder in the predicate, two
    /// same-named services in two folders both matched and the reader took whichever came first —
    /// so the handler authorised against one service and the name-only write that followed changed
    /// both. The folder half is the unique index's expression, so at most one row can answer.
    /// </remarks>
    public async Task<StyledService?> FindServiceForStyleAsync(
        string? folder, string name, CancellationToken cancellationToken)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(name);

        const string Sql = """
            select s.name, s.folder, s.style,
                   coalesce(array_agg(l.name) filter (where l.name is not null), '{}'),
                   s.id,
                   case when s.style is null then null else coalesce(s.style_name, 'default') end
            from service s
            left join layer l on l.service_id = s.id
            where lower(s.name) = lower(@name)
              and coalesce(lower(s.folder), '') = coalesce(lower(@folder), '')
            group by s.id, s.name, s.folder, s.style, s.style_name
            """;

        await using NpgsqlCommand command = _dataSource.CreateCommand(Sql);
        command.Parameters.AddWithValue("name", name);
        command.Parameters.AddWithValue("folder", (object?)folder ?? DBNull.Value);

        await using NpgsqlDataReader reader =
            await command.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);

        if (!await reader.ReadAsync(cancellationToken).ConfigureAwait(false))
        {
            return null;
        }

        return new StyledService(
            reader.GetString(0),
            reader.IsDBNull(1) ? null : reader.GetString(1),
            reader.GetFieldValue<string[]>(3),
            reader.IsDBNull(2) ? null : reader.GetString(2),
            reader.GetGuid(4),
            reader.IsDBNull(5) ? null : reader.GetString(5));
    }

    /// <inheritdoc/>
    public async Task<IReadOnlyList<string>> SweepEmptyServicesAsync(
        CancellationToken cancellationToken)
    {
        // <b>One statement, and it returns what it did.</b> Selecting the empty ones and
        // then deleting them by name is two round trips with a gap in the middle, and a
        // layer published into one of them during that gap would be unpublished by a
        // sweep that had already decided. `delete ... returning` cannot be raced.
        //
        // <b>`group_layer` counts as holding something.</b> A service with no feature
        // layers and a group layer is not empty — the group is a container the operator
        // made, and it is exactly the sort of thing this must not take away.
        //
        // <b>And so does `coverage`, added 2026-08-21 the day image services arrived.</b>
        // An ImageServer holds a registered raster and no layers at all, so before this
        // line every one of them looked empty: pressing *remove empty services* deleted
        // the lot, and `on delete cascade` took the registrations with them. Found by
        // registering a coverage, running the suite, and finding the coverage gone.
        //
        // **The general shape is what to keep.** This query decides emptiness by listing
        // the kinds of thing a service can hold, so every new kind has to be added here
        // or it is silently destroyed by a button labelled harmless. That is
        // [ADR-043](../../../docs/adr/ADR-043-imageserver-and-the-raster-face.md) §4's
        // stated consequence arriving, and it is the third list in this repository that
        // had to grow when a face did — after `AdminEndpoints.Served` and the viewers.
        const string Sql = """
            delete from service s
             where not exists (select 1 from layer l where l.service_id = s.id)
               and not exists (select 1 from group_layer g where g.service_id = s.id)
               and not exists (select 1 from coverage c where c.service_id = s.id)
            returning coalesce(nullif(s.folder, '') || '/', '') || s.name
            """;

        await using NpgsqlCommand command = _dataSource.CreateCommand(Sql);

        List<string> removed = [];

        await using NpgsqlDataReader reader =
            await command.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);

        while (await reader.ReadAsync(cancellationToken).ConfigureAwait(false))
        {
            removed.Add(reader.GetString(0));
        }

        return removed;
    }

    /// <inheritdoc/>
    public async Task<SymbolisedLayer?> FindLayerForSymbologyAsync(
        Guid layerId, CancellationToken cancellationToken)
    {
        const string Sql = """
            select l.name, coalesce(s.name, l.name), l.geometry_type, l.symbology, s.folder
            from layer l
            left join service s on s.id = l.service_id
            where l.id = @id
            """;

        await using NpgsqlCommand command = _dataSource.CreateCommand(Sql);
        command.Parameters.AddWithValue("id", layerId);

        await using NpgsqlDataReader reader =
            await command.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);

        if (!await reader.ReadAsync(cancellationToken).ConfigureAwait(false))
        {
            return null;
        }

        // A table has no geometry type and nothing to symbolise (ADR-213); the endpoints refuse it before asking.
        if (await reader.IsDBNullAsync(2, cancellationToken).ConfigureAwait(false))
        {
            return null;
        }

        // <b>Parsed from text, not cast from an integer.</b> `geometry_type` is a text
        // column with a check constraint, which is how PostgresLayerCatalog reads it —
        // and the first version of this cast an int and answered 500 on every request.
        // A failure here means the constraint and the enum have drifted apart.
        string kind = reader.GetString(2);

        if (!Enum.TryParse(kind, out GeometryKind geometry))
        {
            throw new InvalidOperationException(
                $"Layer '{reader.GetString(0)}' declares geometry type '{kind}', which this build "
                + "does not know. The schema's check constraint and GeometryKind have diverged.");
        }

        return new SymbolisedLayer(
            reader.GetString(0),
            reader.GetString(1),
            geometry,
            reader.IsDBNull(3) ? null : reader.GetString(3),
            reader.IsDBNull(4) ? null : reader.GetString(4));
    }

    /// <inheritdoc/>
    public async Task<bool> SetSymbologyAsync(
        Guid layerId, string? canonical, CancellationToken cancellationToken)
    {
        // <b>By id, because the check in front of this resolved one layer and a name is not
        // one.</b> [D-275](../../docs/architecture-debt.md): this matched `lower(name)`, so a
        // publisher who named their own `roads` with `?service=` — which is how D-109 lets an
        // ambiguous name be chosen — passed the ownership check for that layer and then restyled
        // every layer called `roads`, in every service, whoever owned them. Case made it worse:
        // the check matches the name exactly and this matched it without case.
        //
        // <b>The timestamp moves with the document, including to null.</b> Clearing the
        // symbology is a decision as much as setting one is, and a stamp left behind
        // would say a layer was styled at a time when it was un-styled.
        //
        // <b>And the parameter is cast, because clearing is what found this.</b> A bare
        // `@document` inside a `case when ... is null` gives Postgres nothing to infer a
        // type from — *42P08: could not determine data type of parameter $1* — and the
        // failure only appears on the clear, where the value is null. Setting a document
        // worked, so the defect was one code path deep in a pair that looks symmetrical.
        await using NpgsqlCommand command = _dataSource.CreateCommand("""
            update layer
               set symbology = @document::text,
                   symbology_updated_at =
                     case when @document::text is null then null else now() end,
                   updated_at = now()
             where id = @id
            """);

        command.Parameters.AddWithValue("id", layerId);
        command.Parameters.AddWithValue("document", (object?)canonical ?? DBNull.Value);

        return await command.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false) > 0;
    }

    /// <inheritdoc/>
    public async Task<bool> SetStyleAsync(
        string? folder, string name, string? style, CancellationToken cancellationToken)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(name);

        // <b>Folder and name — [D-275](../../docs/architecture-debt.md).</b> The name alone restyled
        // every service of that name in every folder, after the handler had asked who owned one of
        // them. This is the index's expression, so it can match one row and no more.
        //

        // <b>style_updated_at moves with the style and is cleared with it</b>, so
        // "when was this styled" cannot outlive the style itself.
        //
        // <b>The cast is load-bearing.</b> Without ::text the clear path fails
        // with 42P08, could not determine data type of parameter $1: a null
        // parameter inside a CASE gives Postgres nothing to infer from, and the
        // set-a-style path works fine while the clear-it path 500s.
        const string Sql = """
            update service
               set style = @style::text,
                   style_updated_at =
                     case when @style::text is null then null else now() end,
                   style_name = case when @style::text is null then null else style_name end
             where lower(name) = lower(@name)
               and coalesce(lower(folder), '') = coalesce(lower(@folder), '')
            """;

        await using NpgsqlCommand command = _dataSource.CreateCommand(Sql);
        command.Parameters.AddWithValue("name", name);
        command.Parameters.AddWithValue("folder", (object?)folder ?? DBNull.Value);
        command.Parameters.AddWithValue("style", (object?)style ?? DBNull.Value);

        return await command.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false) > 0;
    }

    /// <inheritdoc/>
    /// <remarks>
    /// <b>The default from <c>service.style</c>, the rest from <c>service_style</c> — migration 62.</b>
    /// One statement, so a default being swapped while this reads is either before or after the swap,
    /// never half of it.
    /// </remarks>
    public async Task<IReadOnlyList<StoredStyle>> ListStylesAsync(Guid serviceId, CancellationToken cancellationToken)
    {
        // <b>Ordered by the name without its case, in the "C" collation</b> — the default first, then the
        // rest. Left to the database's collation, the order was whatever its locale said (dark before
        // Light on the fixture, the reverse under C), so a list read twice on two servers could disagree.
        await using NpgsqlCommand command = _dataSource.CreateCommand("""
            select name, style, is_default, updated_at
              from (
                select coalesce(s.style_name, 'default') as name, s.style, true as is_default,
                       s.style_updated_at as updated_at, 0 as rank
                  from service s
                 where s.id = @service and s.style is not null
                union all
                select st.name, st.style, false, st.updated_at, 1
                  from service_style st
                 where st.service_id = @service
              ) styles
             order by rank, lower(name) collate "C", name collate "C"
            """);

        command.Parameters.AddWithValue("service", serviceId);

        await using NpgsqlDataReader reader =
            await command.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);

        List<StoredStyle> styles = [];

        while (await reader.ReadAsync(cancellationToken).ConfigureAwait(false))
        {
            styles.Add(new StoredStyle(
                reader.GetString(0),
                reader.GetString(1),
                reader.GetBoolean(2),
                reader.IsDBNull(3) ? null : reader.GetFieldValue<DateTimeOffset>(3)));
        }

        return styles;
    }

    /// <summary>
    /// Locks a service's row for the rest of a transaction and reads its default style's name.
    /// </summary>
    /// <returns>
    /// Whether the service exists, and the default's name — null when it has no stored default.
    /// </returns>
    /// <remarks>
    /// <b>The lock is what the missing constraint would have been.</b> A non-default style may not take
    /// the default's name, and the two live in two tables; two writers each checking and then writing
    /// could otherwise both pass. Every writer of a service's styles takes this lock first, so they run
    /// one at a time per service and never across services.
    /// </remarks>
    private static async Task<(bool Found, string? DefaultName, string? DefaultStyle, DateTimeOffset? DefaultAt)> LockStylesAsync(
        NpgsqlConnection connection, NpgsqlTransaction transaction, Guid serviceId, CancellationToken cancellationToken)
    {
        await using NpgsqlCommand command = new(
            """
            select style is not null, coalesce(style_name, 'default'), style, style_updated_at
              from service where id = @service for update
            """,
            connection,
            transaction);

        command.Parameters.AddWithValue("service", serviceId);

        await using NpgsqlDataReader reader =
            await command.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);

        if (!await reader.ReadAsync(cancellationToken).ConfigureAwait(false))
        {
            return (false, null, null, null);
        }

        return reader.GetBoolean(0)
            ? (true, reader.GetString(1), reader.GetString(2), reader.IsDBNull(3) ? null : reader.GetFieldValue<DateTimeOffset>(3))
            : (true, null, null, null);
    }

    /// <inheritdoc/>
    public async Task<StyleWrite> SetNamedStyleAsync(
        Guid serviceId, string name, string style, int most, CancellationToken cancellationToken)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(name);
        ArgumentNullException.ThrowIfNull(style);

        await using NpgsqlConnection connection =
            await _dataSource.OpenConnectionAsync(cancellationToken).ConfigureAwait(false);

        await using NpgsqlTransaction transaction =
            await connection.BeginTransactionAsync(cancellationToken).ConfigureAwait(false);

        (bool found, string? defaultName, _, _) =
            await LockStylesAsync(connection, transaction, serviceId, cancellationToken).ConfigureAwait(false);

        if (!found)
        {
            return StyleWrite.NoService;
        }

        StyleWrite outcome;

        if (defaultName is not null && string.Equals(defaultName, name, StringComparison.OrdinalIgnoreCase))
        {
            // The default, by its name: the column the ArcGIS address and every older build read.
            await using NpgsqlCommand command = new(
                "update service set style = @style, style_updated_at = now() where id = @service",
                connection,
                transaction);

            command.Parameters.AddWithValue("service", serviceId);
            command.Parameters.AddWithValue("style", style);
            await command.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);

            await transaction.CommitAsync(cancellationToken).ConfigureAwait(false);
            return StyleWrite.Replaced;
        }

        bool exists;

        await using (NpgsqlCommand count = new(
            """
            select count(*) filter (where lower(name) = lower(@name)), count(*)
              from service_style where service_id = @service
            """,
            connection,
            transaction))
        {
            count.Parameters.AddWithValue("service", serviceId);
            count.Parameters.AddWithValue("name", name);

            await using NpgsqlDataReader reader =
                await count.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);

            await reader.ReadAsync(cancellationToken).ConfigureAwait(false);

            exists = reader.GetInt64(0) > 0;

            // Every style counts against the bound, the default among them.
            long after = reader.GetInt64(1) + (defaultName is null ? 0 : 1) + (exists ? 0 : 1);

            if (after > most)
            {
                return StyleWrite.TooMany;
            }
        }

        if (defaultName is null)
        {
            // <b>No default: this becomes it</b>, and a row of the same name — left there by a default made
            // generated again, or by an older build clearing the column — is what it replaces, so the name
            // stays one style.
            await using (NpgsqlCommand gone = new(
                "delete from service_style where service_id = @service and lower(name) = lower(@name)",
                connection,
                transaction))
            {
                gone.Parameters.AddWithValue("service", serviceId);
                gone.Parameters.AddWithValue("name", name);
                await gone.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
            }

            await using NpgsqlCommand command = new(
                """
                update service
                   set style = @style, style_updated_at = now(),
                       style_name = case when @name::text = 'default' then null else @name::text end
                 where id = @service
                """,
                connection,
                transaction);

            command.Parameters.AddWithValue("service", serviceId);
            command.Parameters.AddWithValue("style", style);
            command.Parameters.AddWithValue("name", name);
            await command.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);

            outcome = exists ? StyleWrite.ReplacedAsDefault : StyleWrite.AddedAsDefault;
        }
        else
        {
            await using NpgsqlCommand command = new(
                """
                insert into service_style (service_id, name, style) values (@service, @name, @style)
                on conflict (service_id, lower(name)) do update
                   set style = excluded.style, updated_at = now()
                """,
                connection,
                transaction);

            command.Parameters.AddWithValue("service", serviceId);
            command.Parameters.AddWithValue("name", name);
            command.Parameters.AddWithValue("style", style);
            await command.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);

            outcome = exists ? StyleWrite.Replaced : StyleWrite.Added;
        }

        await transaction.CommitAsync(cancellationToken).ConfigureAwait(false);
        return outcome;
    }

    /// <inheritdoc/>
    public async Task<bool> DeleteNamedStyleAsync(Guid serviceId, string name, CancellationToken cancellationToken)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(name);

        await using NpgsqlConnection connection =
            await _dataSource.OpenConnectionAsync(cancellationToken).ConfigureAwait(false);

        await using NpgsqlTransaction transaction =
            await connection.BeginTransactionAsync(cancellationToken).ConfigureAwait(false);

        (bool found, string? defaultName, _, _) =
            await LockStylesAsync(connection, transaction, serviceId, cancellationToken).ConfigureAwait(false);

        if (!found)
        {
            return false;
        }

        int removed;

        if (defaultName is not null && string.Equals(defaultName, name, StringComparison.OrdinalIgnoreCase))
        {
            // <b>The name goes with the document</b>, so a default stored later through `/style` is called
            // `default` again rather than inheriting the name of one that is gone.
            await using NpgsqlCommand command = new(
                "update service set style = null, style_updated_at = null, style_name = null where id = @service",
                connection,
                transaction);

            command.Parameters.AddWithValue("service", serviceId);
            removed = await command.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
        }
        else
        {
            await using NpgsqlCommand command = new(
                "delete from service_style where service_id = @service and lower(name) = lower(@name)",
                connection,
                transaction);

            command.Parameters.AddWithValue("service", serviceId);
            command.Parameters.AddWithValue("name", name);
            removed = await command.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
        }

        await transaction.CommitAsync(cancellationToken).ConfigureAwait(false);
        return removed > 0;
    }

    /// <inheritdoc/>
    public async Task<DefaultStyleChange> SetDefaultStyleAsync(
        Guid serviceId, string? name, CancellationToken cancellationToken)
    {
        await using NpgsqlConnection connection =
            await _dataSource.OpenConnectionAsync(cancellationToken).ConfigureAwait(false);

        await using NpgsqlTransaction transaction =
            await connection.BeginTransactionAsync(cancellationToken).ConfigureAwait(false);

        (bool found, string? defaultName, string? defaultStyle, DateTimeOffset? defaultAt) =
            await LockStylesAsync(connection, transaction, serviceId, cancellationToken).ConfigureAwait(false);

        if (!found)
        {
            return DefaultStyleChange.NoService;
        }

        if (name is null ? defaultName is null : string.Equals(defaultName, name, StringComparison.OrdinalIgnoreCase))
        {
            return DefaultStyleChange.Unchanged;
        }

        (string Name, string Style, DateTimeOffset At)? chosen = null;

        if (name is not null)
        {
            await using NpgsqlCommand take = new(
                """
                delete from service_style where service_id = @service and lower(name) = lower(@name)
                returning name, style, updated_at
                """,
                connection,
                transaction);

            take.Parameters.AddWithValue("service", serviceId);
            take.Parameters.AddWithValue("name", name);

            await using NpgsqlDataReader reader =
                await take.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);

            if (!await reader.ReadAsync(cancellationToken).ConfigureAwait(false))
            {
                return DefaultStyleChange.NoSuchStyle;
            }

            chosen = (reader.GetString(0), reader.GetString(1), reader.GetFieldValue<DateTimeOffset>(2));
        }

        // The old default keeps its name and its date as an ordinary style: nothing is lost by the swap.
        if (defaultName is not null)
        {
            await using NpgsqlCommand keep = new(
                """
                insert into service_style (service_id, name, style, updated_at)
                values (@service, @name, @style, coalesce(@at::timestamptz, now()))
                """,
                connection,
                transaction);

            keep.Parameters.AddWithValue("service", serviceId);
            keep.Parameters.AddWithValue("name", defaultName);
            keep.Parameters.AddWithValue("style", defaultStyle!);
            keep.Parameters.AddWithValue("at", (object?)defaultAt ?? DBNull.Value);
            await keep.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
        }

        await using (NpgsqlCommand set = new(
            """
            update service
               set style = @style::text,
                   style_updated_at = @at::timestamptz,
                   style_name = case when @name::text = 'default' then null else @name::text end
             where id = @service
            """,
            connection,
            transaction))
        {
            set.Parameters.AddWithValue("service", serviceId);
            set.Parameters.AddWithValue("style", (object?)chosen?.Style ?? DBNull.Value);
            set.Parameters.AddWithValue("at", (object?)chosen?.At ?? DBNull.Value);
            set.Parameters.AddWithValue("name", (object?)chosen?.Name ?? DBNull.Value);
            await set.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
        }

        await transaction.CommitAsync(cancellationToken).ConfigureAwait(false);
        return DefaultStyleChange.Changed;
    }

    /// <summary>
    /// The columns a sprite read returns, with the picture's bytes only when asked for.
    /// </summary>
    /// <remarks>
    /// <b>The size is read out of the stored header rather than stored twice.</b> Bytes 16 to 23 of a
    /// PNG are its width and height, big-endian, and nothing reaches this table without
    /// <c>SpriteSheet</c> having checked that they are there; <c>get_byte</c> reads them without
    /// carrying the rest of the picture out of the database.
    /// </remarks>
    internal static string SpriteColumns(bool withImage) =>
        "sp.pixel_ratio, sp.index_json, "
        + (withImage ? "sp.image" : "null::bytea")
        + ", octet_length(sp.image), "
        + "(get_byte(sp.image, 16)::bigint << 24) + (get_byte(sp.image, 17) << 16) "
        + "  + (get_byte(sp.image, 18) << 8) + get_byte(sp.image, 19), "
        + "(get_byte(sp.image, 20)::bigint << 24) + (get_byte(sp.image, 21) << 16) "
        + "  + (get_byte(sp.image, 22) << 8) + get_byte(sp.image, 23), "
        + "sp.updated_at";

    /// <summary>Reads one row of <see cref="SpriteColumns"/>.</summary>
    internal static StoredSprite ReadSprite(NpgsqlDataReader reader) =>
        new(
            reader.GetInt16(0),
            reader.GetString(1),
            reader.IsDBNull(2) ? null : reader.GetFieldValue<byte[]>(2),
            reader.GetInt32(3),
            (int)reader.GetInt64(4),
            (int)reader.GetInt64(5),
            reader.GetFieldValue<DateTimeOffset>(6));

    /// <inheritdoc/>
    public async Task<IReadOnlyList<StoredSprite>> ListSpritesAsync(
        string? folder, string name, CancellationToken cancellationToken)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(name);

        await using NpgsqlCommand command = _dataSource.CreateCommand(
            $"select {SpriteColumns(withImage: false)} "
            + "from service_sprite sp join service s on s.id = sp.service_id "
            + "where lower(s.name) = lower(@name) "
            + "  and coalesce(lower(s.folder), '') = coalesce(lower(@folder), '') "
            + "order by sp.pixel_ratio");

        command.Parameters.AddWithValue("name", name);
        command.Parameters.AddWithValue("folder", (object?)folder ?? DBNull.Value);

        await using NpgsqlDataReader reader =
            await command.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);

        List<StoredSprite> sprites = [];

        while (await reader.ReadAsync(cancellationToken).ConfigureAwait(false))
        {
            sprites.Add(ReadSprite(reader));
        }

        return sprites;
    }

    /// <inheritdoc/>
    public async Task<IReadOnlyList<string>> ListLayerSymbologiesAsync(
        Guid serviceId, CancellationToken cancellationToken)
    {
        await using NpgsqlCommand command = _dataSource.CreateCommand(
            "select l.symbology from layer l "
            + "where l.service_id = @service and l.symbology is not null "
            + "order by l.layer_index, l.name");

        command.Parameters.AddWithValue("service", serviceId);

        await using NpgsqlDataReader reader =
            await command.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);

        List<string> documents = [];

        while (await reader.ReadAsync(cancellationToken).ConfigureAwait(false))
        {
            documents.Add(reader.GetString(0));
        }

        return documents;
    }

    /// <inheritdoc/>
    public async Task<StoredSprite?> FindSpriteAsync(
        string? folder, string name, int pixelRatio, bool withImage, CancellationToken cancellationToken)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(name);

        await using NpgsqlCommand command = _dataSource.CreateCommand(
            $"select {SpriteColumns(withImage)} "
            + "from service_sprite sp join service s on s.id = sp.service_id "
            + "where lower(s.name) = lower(@name) "
            + "  and coalesce(lower(s.folder), '') = coalesce(lower(@folder), '') "
            + "  and sp.pixel_ratio = @ratio");

        command.Parameters.AddWithValue("name", name);
        command.Parameters.AddWithValue("folder", (object?)folder ?? DBNull.Value);
        command.Parameters.AddWithValue("ratio", (short)pixelRatio);

        await using NpgsqlDataReader reader =
            await command.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);

        return await reader.ReadAsync(cancellationToken).ConfigureAwait(false) ? ReadSprite(reader) : null;
    }

    /// <inheritdoc/>
    public async Task<bool> SetSpriteAsync(
        string? folder,
        string name,
        int pixelRatio,
        string index,
        byte[] image,
        CancellationToken cancellationToken)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(name);
        ArgumentNullException.ThrowIfNull(index);
        ArgumentNullException.ThrowIfNull(image);

        // <b>One statement, so a replacement is never half a sheet.</b> The index and the picture it
        // indexes are written together or not at all; a client reading between two writes would cut
        // the old rectangles out of the new picture.
        //
        // <b>And one service, by folder and name — [D-275](../../docs/architecture-debt.md).</b> The
        // select matched the name alone, so it produced a row per same-named service and the sheet was
        // written into every one of them: ADR-092 copied the style routes' lookup, and with it their
        // defect.
        const string Sql = """
            insert into service_sprite (service_id, pixel_ratio, index_json, image)
            select s.id, @ratio, @index, @image
              from service s
             where lower(s.name) = lower(@name)
               and coalesce(lower(s.folder), '') = coalesce(lower(@folder), '')
            on conflict (service_id, pixel_ratio) do update
               set index_json = excluded.index_json,
                   image      = excluded.image,
                   updated_at = now()
            """;

        await using NpgsqlCommand command = _dataSource.CreateCommand(Sql);
        command.Parameters.AddWithValue("name", name);
        command.Parameters.AddWithValue("folder", (object?)folder ?? DBNull.Value);
        command.Parameters.AddWithValue("ratio", (short)pixelRatio);
        command.Parameters.AddWithValue("index", index);
        command.Parameters.Add(new NpgsqlParameter("image", NpgsqlDbType.Bytea) { Value = image });

        return await command.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false) > 0;
    }

    /// <inheritdoc/>
    public async Task<int> DeleteSpritesAsync(
        string? folder, string name, CancellationToken cancellationToken)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(name);

        await using NpgsqlCommand command = _dataSource.CreateCommand("""
            delete from service_sprite
             where service_id in (
                   select id from service
                    where lower(name) = lower(@name)
                      and coalesce(lower(folder), '') = coalesce(lower(@folder), ''))
            """);

        command.Parameters.AddWithValue("name", name);
        command.Parameters.AddWithValue("folder", (object?)folder ?? DBNull.Value);

        return await command.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
    }

    /// <inheritdoc/>
    /// <remarks>
    /// <para>
    /// <b>Addressed by name and folder, matched case-insensitively</b>, the way
    /// every other service lookup in this catalogue is since migration 15 — a
    /// setter that matched case-sensitively would fail to find the service the read
    /// path finds.
    /// </para>
    /// <para>
    /// <b>All four columns are written, nulls included.</b> ADR-031 makes null mean
    /// *unset*; a partial write would leave a service configured in a way its
    /// operator did not ask for and cannot see from the screen they used.
    /// </para>
    /// <para>
    /// <b>The database checks the values as well.</b> Migration 16 constrains the
    /// ceiling to known names and the timeout to a positive bound, and
    /// <see cref="ServiceCapabilityLimits"/> refuses both in the domain. Two checks
    /// for one rule is deliberate here: the constraint is what stops a value that
    /// arrived by any other route — a migration, a script, a future endpoint — from
    /// becoming a service that looks configured and is not.
    /// </para>
    /// </remarks>
    public async Task<bool> SetServiceCapabilitiesAsync(
        string name,
        string? folder,
        ServiceCapabilityLimits limits,
        CancellationToken cancellationToken)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(name);
        ArgumentNullException.ThrowIfNull(limits);

        const string Sql = """
            update service
               set serves_features     = @features,
                   serves_tiles        = @tiles,
                   capability_ceiling  = @ceiling::text[],
                   statement_timeout_ms = @timeout,
                   max_record_count     = @maxRows,
                   max_response_bytes   = @responseBytes,
                   max_request_bytes    = @requestBytes,
                   max_edits_per_transaction = @edits,
                   request_deadline_seconds  = @deadline,
                   updated_at          = now()
             where lower(name) = lower(@name)
               and coalesce(lower(folder), '') = coalesce(lower(@folder), '')
            """;

        await using NpgsqlCommand command = _dataSource.CreateCommand(Sql);
        command.Parameters.AddWithValue("name", name);
        command.Parameters.AddWithValue("folder", (object?)folder ?? DBNull.Value);
        command.Parameters.AddWithValue("features", (object?)limits.ServesFeatures ?? DBNull.Value);
        command.Parameters.AddWithValue("tiles", (object?)limits.ServesTiles ?? DBNull.Value);

        command.Parameters.Add(new NpgsqlParameter("ceiling", NpgsqlDbType.Array | NpgsqlDbType.Text)
        {
            Value = limits.Ceiling is null ? DBNull.Value : new List<string>(limits.Ceiling).ToArray(),
        });

        command.Parameters.AddWithValue(
            "timeout",
            limits.StatementTimeout is { } span
                ? (object)(int)span.TotalMilliseconds
                : DBNull.Value);

        command.Parameters.AddWithValue(
            "maxRows", (object?)limits.Cost.MaximumRecordCount ?? DBNull.Value);
        command.Parameters.AddWithValue(
            "responseBytes", (object?)limits.Cost.MaximumResponseBytes ?? DBNull.Value);
        command.Parameters.AddWithValue(
            "requestBytes", (object?)limits.Cost.MaximumRequestBytes ?? DBNull.Value);
        command.Parameters.AddWithValue(
            "edits", (object?)limits.Cost.MaximumEditsPerTransaction ?? DBNull.Value);

        // <b>Seconds, and a whole number of them.</b> The column is an integer because a
        // sub-second bound on a whole request is not something an operator means, and because a
        // fractional value in a settings page is a value somebody has to be told how to write.
        // Rounding up rather than truncating: a half-second must not be stored as nought, which
        // the check constraint refuses anyway.
        command.Parameters.AddWithValue(
            "deadline",
            limits.Cost.RequestDeadline is { } deadline
                ? (object)(int)Math.Ceiling(deadline.TotalSeconds)
                : DBNull.Value);

        return await command.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false) > 0;
    }

    /// <inheritdoc/>
    /// <remarks>
    /// <b>The same nine columns the setter writes, read the same way.</b> A read that
    /// selected a subset would produce a screen that saves fields it never showed,
    /// which is how a ceiling gets cleared by somebody who never saw it.
    /// </remarks>
    public async Task<ServiceCapabilityLimits?> FindServiceCapabilitiesAsync(
        string name,
        string? folder,
        CancellationToken cancellationToken)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(name);

        const string Sql = """
            select serves_features,
                   serves_tiles,
                   capability_ceiling,
                   statement_timeout_ms,
                   max_record_count,
                   max_response_bytes,
                   max_request_bytes,
                   max_edits_per_transaction,
                   request_deadline_seconds,
                   export_tiles_allowed,
                   export_tiles_anonymous,
                   max_export_tiles
              from service
             where lower(name) = lower(@name)
               and coalesce(lower(folder), '') = coalesce(lower(@folder), '')
             limit 1
            """;

        await using NpgsqlCommand command = _dataSource.CreateCommand(Sql);
        command.Parameters.AddWithValue("name", name);
        command.Parameters.AddWithValue("folder", (object?)folder ?? DBNull.Value);

        await using NpgsqlDataReader reader = await command
            .ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);

        if (!await reader.ReadAsync(cancellationToken).ConfigureAwait(false))
        {
            return null;
        }

        bool? features = reader.IsDBNull(0) ? null : reader.GetBoolean(0);
        bool? tiles = reader.IsDBNull(1) ? null : reader.GetBoolean(1);
        IReadOnlyList<string>? ceiling = reader.IsDBNull(2)
            ? null
            : reader.GetFieldValue<string[]>(2);
        TimeSpan? timeout = reader.IsDBNull(3)
            ? null
            : TimeSpan.FromMilliseconds(reader.GetInt32(3));

        int? Number(int ordinal) => reader.IsDBNull(ordinal) ? null : reader.GetInt32(ordinal);
        long? Bytes(int ordinal) => reader.IsDBNull(ordinal) ? null : reader.GetInt64(ordinal);

        return new ServiceCapabilityLimits(features, tiles, ceiling, timeout)
            .With(new ServiceCostCeilings(
                maximumRecordCount: Number(4),
                maximumResponseBytes: Bytes(5),
                maximumRequestBytes: Bytes(6),
                maximumEditsPerTransaction: Number(7),
                requestDeadline: Number(8) is { } seconds ? TimeSpan.FromSeconds(seconds) : null))

            // ADR-098: read so the settings page can show it; written only by its own route.
            .With(PostgresLayerCatalog.ReadExport(reader));
    }

    /// <inheritdoc/>
    /// <remarks>
    /// <b>One statement, returning the old value.</b> ADR-017 §5d wants before and after in the
    /// audit record, and the only moment the *before* is knowable without a race is inside the
    /// statement that replaces it — the same reason <see cref="SetSharingAsync"/> is written this
    /// way.
    /// </remarks>
    public async Task<ServiceStewardship?> FindStewardshipAsync(
        string serviceName, string? folder, CancellationToken cancellationToken)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(serviceName);

        const string Sql = """
            select s.editing_offered, i.delete_protected, s.capability_ceiling, s.ogc_off, s.ogc_fees,
                   s.ogc_access_constraints, s.ogc_inspire
              from service s
              join item i on i.service_id = s.id
             where lower(s.name) = lower(@name)
               and coalesce(lower(s.folder), '') = coalesce(lower(@folder), '')
             limit 1
            """;

        await using NpgsqlCommand command = _dataSource.CreateCommand(Sql);
        command.Parameters.AddWithValue("name", serviceName);
        command.Parameters.AddWithValue("folder", (object?)folder ?? DBNull.Value);

        await using NpgsqlDataReader reader = await command.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);

        if (!await reader.ReadAsync(cancellationToken).ConfigureAwait(false))
        {
            return null;
        }

        return new ServiceStewardship(
            reader.IsDBNull(0) ? null : reader.GetFieldValue<string[]>(0),
            reader.GetBoolean(1),
            reader.IsDBNull(2) ? null : reader.GetFieldValue<string[]>(2),
            reader.GetFieldValue<string[]>(3),
            reader.IsDBNull(4) ? null : reader.GetString(4),
            reader.IsDBNull(5) ? null : reader.GetString(5),
            reader.IsDBNull(6) ? null : reader.GetString(6));
    }

    /// <inheritdoc/>
    public async Task<bool> SetEditingOfferedAsync(
        string serviceName, string? folder, IReadOnlyList<string>? operations, CancellationToken cancellationToken)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(serviceName);

        const string Sql = """
            update service
               set editing_offered = @offered::text[], updated_at = now()
             where lower(name) = lower(@name)
               and coalesce(lower(folder), '') = coalesce(lower(@folder), '')
            """;

        await using NpgsqlCommand command = _dataSource.CreateCommand(Sql);
        command.Parameters.AddWithValue("name", serviceName);
        command.Parameters.AddWithValue("folder", (object?)folder ?? DBNull.Value);
        command.Parameters.AddWithValue("offered", operations is null ? DBNull.Value : (object)new List<string>(operations).ToArray());

        return await command.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false) > 0;
    }

    /// <inheritdoc/>
    public async Task<bool> SetOgcTermsAsync(
        string serviceName, string? folder, string? fees, string? accessConstraints, CancellationToken cancellationToken)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(serviceName);

        const string Sql = """
            update service
               set ogc_fees = @fees, ogc_access_constraints = @access, updated_at = now()
             where lower(name) = lower(@name)
               and coalesce(lower(folder), '') = coalesce(lower(@folder), '')
            """;

        await using NpgsqlCommand command = _dataSource.CreateCommand(Sql);
        command.Parameters.AddWithValue("name", serviceName);
        command.Parameters.AddWithValue("folder", (object?)folder ?? DBNull.Value);
        command.Parameters.AddWithValue("fees", (object?)fees ?? DBNull.Value);
        command.Parameters.AddWithValue("access", (object?)accessConstraints ?? DBNull.Value);

        return await command.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false) > 0;
    }

    /// <inheritdoc/>
    public async Task<bool> SetOgcInspireAsync(
        string serviceName, string? folder, string? settings, CancellationToken cancellationToken)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(serviceName);

        const string Sql = """
            update service
               set ogc_inspire = @inspire, updated_at = now()
             where lower(name) = lower(@name)
               and coalesce(lower(folder), '') = coalesce(lower(@folder), '')
            """;

        await using NpgsqlCommand command = _dataSource.CreateCommand(Sql);
        command.Parameters.AddWithValue("name", serviceName);
        command.Parameters.AddWithValue("folder", (object?)folder ?? DBNull.Value);
        command.Parameters.AddWithValue("inspire", (object?)settings ?? DBNull.Value);

        return await command.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false) > 0;
    }

    /// <inheritdoc/>
    public async Task<bool> SetOgcOffAsync(
        string serviceName, string? folder, IReadOnlyList<string> off, CancellationToken cancellationToken)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(serviceName);
        ArgumentNullException.ThrowIfNull(off);

        const string Sql = """
            update service
               set ogc_off = @off::text[], updated_at = now()
             where lower(name) = lower(@name)
               and coalesce(lower(folder), '') = coalesce(lower(@folder), '')
            """;

        await using NpgsqlCommand command = _dataSource.CreateCommand(Sql);
        command.Parameters.AddWithValue("name", serviceName);
        command.Parameters.AddWithValue("folder", (object?)folder ?? DBNull.Value);
        command.Parameters.AddWithValue("off", new List<string>(off).ToArray());

        return await command.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false) > 0;
    }

    /// <inheritdoc/>
    public async Task<bool> SetDeleteProtectedAsync(
        string serviceName, string? folder, bool protectedFromDeletion, CancellationToken cancellationToken)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(serviceName);

        const string Sql = """
            with touched as (update service set updated_at = now()
                               where lower(name) = lower(@name)
                                 and coalesce(lower(folder), '') = coalesce(lower(@folder), '')
                             returning id)
            update item set delete_protected = @protected where id in (select id from touched)
            """;

        await using NpgsqlCommand command = _dataSource.CreateCommand(Sql);
        command.Parameters.AddWithValue("name", serviceName);
        command.Parameters.AddWithValue("folder", (object?)folder ?? DBNull.Value);
        command.Parameters.AddWithValue("protected", protectedFromDeletion);

        return await command.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false) > 0;
    }

    /// <inheritdoc/>
    public async Task MakeViewAsync(
        Guid viewServiceId,
        Guid sourceServiceId,
        IReadOnlyList<(Guid LayerId, int LayerIndex, string? Definition)> layers,
        CancellationToken cancellationToken,
        (Guid ServiceId, JoinDefinition Definition)? join = null)
    {
        ArgumentNullException.ThrowIfNull(layers);

        await using NpgsqlConnection connection =
            await _dataSource.OpenConnectionAsync(cancellationToken).ConfigureAwait(false);
        await using NpgsqlTransaction transaction =
            await connection.BeginTransactionAsync(cancellationToken).ConfigureAwait(false);

        // <b>Two steps, because the index is unique within a service</b> and the numbers the view was published
        // with and the source's overlap: first out of the way (negative, which no layer uses), then into place.
        Guid[] ids = [.. layers.Select(l => l.LayerId)];
        int[] indices = [.. layers.Select(l => l.LayerIndex)];
        string?[] definitions = [.. layers.Select(l => l.Definition)];

        await using (NpgsqlCommand aside = new(
            "update layer set layer_index = -1 - layer_index where id = any(@ids)", connection, transaction))
        {
            aside.Parameters.AddWithValue("ids", ids);
            await aside.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
        }

        await using (NpgsqlCommand place = new("""
            update layer l set layer_index = p.idx, view_definition = p.def
              from unnest(@ids, @indices, @definitions) as p(id, idx, def)
             where l.id = p.id
            """, connection, transaction))
        {
            place.Parameters.AddWithValue("ids", ids);
            place.Parameters.AddWithValue("indices", indices);
            place.Parameters.Add(new NpgsqlParameter("definitions", NpgsqlTypes.NpgsqlDbType.Array | NpgsqlTypes.NpgsqlDbType.Text)
            {
                Value = definitions.Select(d => (object?)d ?? DBNull.Value).ToArray(),
            });
            await place.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
        }

        await using (NpgsqlCommand link = new("""
            update service set view_of = @source,
                   next_layer_index = greatest(next_layer_index,
                     (select coalesce(max(layer_index), -1) + 1 from layer where service_id = @view)),
                   updated_at = now()
             where id = @view
            """, connection, transaction))
        {
            link.Parameters.AddWithValue("source", sourceServiceId);
            link.Parameters.AddWithValue("view", viewServiceId);
            await link.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
        }

        // ADR-368: a join view's joined service, and how the rows meet, in the same transaction as its source.
        if (join is { } joined)
        {
            await using NpgsqlCommand joins = new("""
                with told as (update service set joins_service = @joined where id = @view)
                update layer set join_definition = @definition::jsonb where id = any(@ids)
                """, connection, transaction);
            joins.Parameters.AddWithValue("joined", joined.ServiceId);
            joins.Parameters.AddWithValue("view", viewServiceId);
            joins.Parameters.AddWithValue("definition", joined.Definition.ToJson());
            joins.Parameters.AddWithValue("ids", ids);
            await joins.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
        }

        await transaction.CommitAsync(cancellationToken).ConfigureAwait(false);
    }

    /// <inheritdoc/>
    public async Task<bool> SetEditOwnOnlyAsync(Guid layerId, bool editOwnOnly, CancellationToken cancellationToken)
    {
        await using NpgsqlCommand command = _dataSource.CreateCommand("update layer set edit_own_only = @on where id = @id");
        command.Parameters.AddWithValue("id", layerId);
        command.Parameters.AddWithValue("on", editOwnOnly);

        return await command.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false) > 0;
    }

    /// <inheritdoc/>
    public async Task<bool> SetAttachmentsInAsync(Guid layerId, string? place, CancellationToken cancellationToken)
    {
        await using NpgsqlCommand command = _dataSource.CreateCommand("update layer set attachments_in = @place where id = @id");
        command.Parameters.AddWithValue("id", layerId);
        command.Parameters.AddWithValue("place", (object?)place ?? DBNull.Value);

        return await command.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false) > 0;
    }

    /// <inheritdoc/>
    public async Task<bool> SetViewDefinitionAsync(Guid layerId, string? definition, CancellationToken cancellationToken)
    {
        await using NpgsqlCommand command = _dataSource.CreateCommand(
            "update layer set view_definition = @definition where id = @id");
        command.Parameters.AddWithValue("id", layerId);
        command.Parameters.AddWithValue("definition", (object?)definition ?? DBNull.Value);

        return await command.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false) > 0;
    }

    /// <inheritdoc/>
    public async Task<bool> SetServiceTagsAsync(
        string serviceName, string? folder, IReadOnlyList<string> tags, CancellationToken cancellationToken)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(serviceName);
        ArgumentNullException.ThrowIfNull(tags);

        await using NpgsqlCommand command = _dataSource.CreateCommand("""
            with touched as (update service set updated_at = now()
                               where lower(name) = lower(@name)
                                 and coalesce(lower(folder), '') = coalesce(lower(@folder), '')
                             returning id)
            update item set tags = @tags where id in (select id from touched)
            """);
        command.Parameters.AddWithValue("name", serviceName);
        command.Parameters.AddWithValue("folder", (object?)folder ?? DBNull.Value);
        command.Parameters.AddWithValue("tags", System.Linq.Enumerable.ToArray(tags));

        return await command.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false) > 0;
    }

    /// <inheritdoc/>
    /// <remarks>
    /// <b>The service's owner is its layers' owner</b> (migration 11, D-24), so one row moves the item; its sharing,
    /// its groups and every URL a client holds are untouched — the member transfer's rule, for one item.
    /// </remarks>
    public async Task<Graticula.Platform.Catalog.OwnerChange> ChangeServiceOwnerAsync(
        string serviceName, string? folder, string receiver, CancellationToken cancellationToken)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(serviceName);
        ArgumentException.ThrowIfNullOrWhiteSpace(receiver);

        const string Sql = """
            with taker as (select id from principal where id = graticula_principal_named(@receiver)),
                 moved as (update item i set owner_principal_id = (select id from taker), content_folder_id = null
                             from service s
                            where i.service_id = s.id
                              and lower(s.name) = lower(@name)
                              and coalesce(lower(s.folder), '') = coalesce(lower(@folder), '')
                              and exists (select 1 from taker)
                           returning i.id),
                 touched as (update service set updated_at = now() where id in (select id from moved) returning 1)
            select (select count(*) from taker), (select count(*) from moved)
            """;

        await using NpgsqlCommand command = _dataSource.CreateCommand(Sql);
        command.Parameters.AddWithValue("name", serviceName);
        command.Parameters.AddWithValue("folder", (object?)folder ?? DBNull.Value);
        command.Parameters.AddWithValue("receiver", receiver);

        await using NpgsqlDataReader row = await command.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);
        await row.ReadAsync(cancellationToken).ConfigureAwait(false);

        return row.GetInt64(0) == 0 ? Graticula.Platform.Catalog.OwnerChange.NoMember
            : row.GetInt64(1) == 0 ? Graticula.Platform.Catalog.OwnerChange.NoItem
            : Graticula.Platform.Catalog.OwnerChange.Changed;
    }

    /// <inheritdoc/>
    public async Task<bool> SetServiceDescriptionAsync(
        string serviceName,
        string? folder,
        string? description,
        CancellationToken cancellationToken)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(serviceName);

        // Matched as SetServiceSharingAsync matches: case-insensitive, the folder through `coalesce`.
        const string Sql = """
            with touched as (update service set updated_at = now()
                               where lower(name) = lower(@name)
                                 and coalesce(lower(folder), '') = coalesce(lower(@folder), '')
                             returning id)
            update item set description = @description where id in (select id from touched)
            """;

        await using NpgsqlCommand command = _dataSource.CreateCommand(Sql);
        command.Parameters.AddWithValue("name", serviceName);
        command.Parameters.AddWithValue("folder", (object?)folder ?? DBNull.Value);
        command.Parameters.AddWithValue("description", (object?)description ?? DBNull.Value);

        return await command.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false) > 0;
    }

    /// <inheritdoc/>
    public async Task<bool> SetServiceTitleAsync(
        string serviceName,
        string? folder,
        string title,
        CancellationToken cancellationToken)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(serviceName);
        ArgumentException.ThrowIfNullOrWhiteSpace(title);

        // The service's updated_at moves, as a description's change moves it: it is what tells the catalogue to read again.
        const string Sql = """
            with touched as (update service set updated_at = now()
                               where lower(name) = lower(@name)
                                 and coalesce(lower(folder), '') = coalesce(lower(@folder), '')
                             returning id)
            update item set title = @title where id in (select id from touched)
            """;

        await using NpgsqlCommand command = _dataSource.CreateCommand(Sql);
        command.Parameters.AddWithValue("name", serviceName);
        command.Parameters.AddWithValue("folder", (object?)folder ?? DBNull.Value);
        command.Parameters.AddWithValue("title", title);

        return await command.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false) > 0;
    }

    /// <inheritdoc/>
    public async Task<bool> SetServiceCreditsAsync(
        string serviceName,
        string? folder,
        string? credits,
        CancellationToken cancellationToken)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(serviceName);

        const string Sql = """
            update service
               set copyright_text = @credits, updated_at = now()
             where lower(name) = lower(@name)
               and coalesce(lower(folder), '') = coalesce(lower(@folder), '')
            """;

        await using NpgsqlCommand command = _dataSource.CreateCommand(Sql);
        command.Parameters.AddWithValue("name", serviceName);
        command.Parameters.AddWithValue("folder", (object?)folder ?? DBNull.Value);
        command.Parameters.AddWithValue("credits", (object?)credits ?? DBNull.Value);

        return await command.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false) > 0;
    }

    /// <inheritdoc/>
    public async Task<SharingScope?> SetServiceSharingAsync(
        string serviceName,
        string? folder,
        SharingScope sharing,
        CancellationToken cancellationToken)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(serviceName);

        // <b>Case-insensitive on both, and the folder compared through `coalesce`.</b> The rest of
        // this class matches services this way; a lookup that differed here would find a service
        // the catalogue does not, or miss one it does — which is the defect two services differing
        // only in the case of their folder already caused once.
        // <b>The old value comes from a `from` subquery, not from `returning` alone.</b>
        // `returning` yields the *updated* row, so it cannot report what the scope was. Joining
        // against a subquery over the same table does: it is evaluated on the statement's snapshot,
        // which is the state before the update.
        const string Sql = """
            with touched as (update service set updated_at = now()
                              where lower(name) = lower(@name)
                                and coalesce(lower(folder), '') = coalesce(lower(@folder), '')
                             returning id)
            update item i
               set sharing = @sharing
              from (select id, sharing from item where id in (select id from touched)) was
             where i.id = was.id
            returning was.sharing
            """;

        await using NpgsqlCommand command = _dataSource.CreateCommand(Sql);
        command.Parameters.AddWithValue("name", serviceName);
        command.Parameters.AddWithValue("folder", (object?)folder ?? DBNull.Value);
        command.Parameters.AddWithValue("sharing", Wire(sharing));

        object? was = await command.ExecuteScalarAsync(cancellationToken).ConfigureAwait(false);

        return was is string old ? Parse(old) : null;
    }

    /// <inheritdoc/>
    /// <remarks>
    /// <para>
    /// <b>Writes the service's scope, not the layer's, and that was a shipped
    /// defect until 2026-08-15.</b> This statement said
    /// <c>update layer set sharing</c>, and <c>layer.sharing</c> is read by
    /// nothing: since migration 11 the serving path takes sharing from the
    /// owning service, because a service holding three layers with three scopes
    /// cannot answer <em>who may see this service</em>.
    /// </para>
    /// <para>
    /// So an administrator making a layer private got <c>200</c> and
    /// <c>{"from":"public","to":"private"}</c> back, the column changed, and the
    /// layer stayed readable by anybody. It was found while testing something
    /// else entirely (Q-95): a service that had just been made private answered
    /// a request it should have refused, and the register said the service was
    /// still public.
    /// </para>
    /// <para>
    /// <b>The dead column is left alone rather than kept in step.</b> Writing
    /// both is how the fact acquires two homes and they drift — which is the
    /// <c>is_hosted</c> mistake, on the column that decides who sees what.
    /// <see href="../../docs/architecture-debt.md">D-24</see> covers dropping
    /// it.
    /// </para>
    /// </remarks>
    public async Task<AdminLayer?> SetSharingAsync(
        Guid layerId, SharingScope sharing, CancellationToken cancellationToken)
    {

        // Returns the row as it was. ADR-017 §5d wants before and after in the
        // audit record, and the only moment the "before" is knowable is inside
        // the statement that replaces it.
        const string Sql = """
            update item i set sharing = @sharing
            from layer l
            where l.service_id = i.service_id and l.id = @id
            returning l.id, l.name, i.sharing, i.owner_principal_id,
                      l.object_id_column, l.schema_name, l.table_name
            """;

        await using NpgsqlCommand command = _dataSource.CreateCommand(Sql);
        command.Parameters.AddWithValue("id", layerId);
        command.Parameters.AddWithValue("sharing", Wire(sharing));

        await using NpgsqlDataReader reader =
            await command.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);

        if (!await reader.ReadAsync(cancellationToken).ConfigureAwait(false))
        {
            return null;
        }

        // The scope reported here is the NEW one, because `returning` in an
        // update yields the updated row. The caller supplied the new value and
        // knows the old only if it read first — which is why the endpoint reads
        // the list before calling this, and why that is written down rather than
        // left as a puzzle.
        return new AdminLayer(
            reader.GetGuid(0),
            reader.GetString(1),
            string.Empty,
            $"{reader.GetString(5)}.{reader.GetString(6)}",
            Parse(reader.GetString(2)),
            reader.IsDBNull(3) ? null : reader.GetGuid(3),
            null,
            !reader.IsDBNull(4),
            ServiceStatus.Started,

            // Not read back by this statement and not used by its caller, which
            // only reports the new sharing scope. False and empty rather than a guess: a
            // value invented here would be indistinguishable from a real one.
            Hosted: false,
            Service: string.Empty,
            Folder: null,
            LayerIndex: 0);
    }

    /// <inheritdoc/>
    public async Task<bool> UnpublishLayerAsync(Guid layerId, CancellationToken cancellationToken)
    {
        /*
          <b>By id, and until 2026-08-24 this was `delete from layer where name = @name`.</b>
          [D-109](../../../docs/architecture-debt.md) records that a bare layer name is not
          unique — `FindAsync` answers `limit 1` and the one whose service sorts first wins.
          The row describes that as the wrong layer being *edited*. This statement was worse: with
          two layers of one name it deleted **both**, and the caller purged the tiles of one of
          them.

          <b>Every caller already had the layer.</b> All three read it before calling — for
          the tile purge, for the cache eviction, for the audit line — so taking the id
          costs nothing and removes the ambiguity at the only place it could destroy something.

          <b>Only the registration.</b> The table in the customer's database is not ours to drop,
          and a delete endpoint that removed data would be the single most dangerous thing in this
          API.
        */
        await using NpgsqlCommand command =
            _dataSource.CreateCommand("delete from layer where id = @id");
        command.Parameters.AddWithValue("id", layerId);

        return await command.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false) > 0;
    }

    /// <inheritdoc/>
    /// <remarks>
    /// <para>
    /// <b>Writes the <em>service's</em> status, and until 2026-08-17 it wrote the layer's —
    /// which meant stopping a service did nothing at all.</b> Migration 11 moved status and
    /// sharing onto the service, and the read path was moved with it: the serving catalogue
    /// takes <c>s.status</c> and its comment says why. This setter was left behind, so
    /// <c>POST /admin/layers/{name}/stop</c> answered 200 with *"Requests for this service now
    /// answer 503"*, wrote a column nothing reads, and the layer kept serving.
    /// </para>
    /// <para>
    /// <b>Measured, not inferred:</b> after stopping <c>tr_kara</c> the layer document answered
    /// 200 and a count query returned 2 rows, while <c>/admin/layers</c> said *stopped* and
    /// <c>/admin/featureservices</c> said *started* about the same service.
    /// </para>
    /// <para>
    /// <b>It is the sharing defect a second time, one method away.</b> The same mistake on
    /// <c>l.sharing</c> was found and repaired on 2026-08-15 — the paragraph below is its
    /// record — and the status setter beside it was not looked at. Two facts moved in one
    /// migration; one setter was fixed.
    /// </para>
    /// </remarks>
    public async Task<ServiceStatus?> SetStatusAsync(
        Guid layerId, ServiceStatus status, CancellationToken cancellationToken)
    {

        // A CTE captures the old value before the update overwrites it, so the
        // audit record can say what changed rather than only what it is now —
        // which anybody can read. `returning` alone would yield the new value.
        const string Sql = """
            with before as (
                select s.id, s.status
                  from service s join layer l on l.service_id = s.id
                 where l.id = @id
            )
            update service set status = @status
            from before
            where service.id = before.id
            returning before.status
            """;

        await using NpgsqlCommand command = _dataSource.CreateCommand(Sql);
        command.Parameters.AddWithValue("id", layerId);
        command.Parameters.AddWithValue("status", Wire(status));

        object? previous = await command.ExecuteScalarAsync(cancellationToken).ConfigureAwait(false);

        return previous is string text ? ParseStatus(text) : null;
    }

    /// <inheritdoc/>
    /// <remarks>
    /// <para>
    /// <b>One statement against the platform store's own connection</b>, which works because
    /// the datastore is the same database by construction — `Program.DatastoreConnection` is the
    /// platform store's connection string with the search path cleared. So `layer` and the
    /// tables it names are both visible here, and `pg_total_relation_size` is PostgreSQL
    /// answering for the files rather than this server remembering what it wrote.
    /// </para>
    /// <para>
    /// <b>`to_regclass`, so a table somebody dropped by hand is zero rather than an error.</b>
    /// A layer whose table is gone is already a broken layer and says so elsewhere; failing the
    /// whole report over it would hide every other owner's figure behind one missing file.
    /// </para>
    /// <para>
    /// <b>Measured 2026-09-11</b>: 37 ms over eight hosted tables and 81 ms over thirteen, plus
    /// 35–45 ms for `pg_database_size` — which is why the host holds the answer for a minute
    /// rather than asking on every five-second sample the Operations screen takes.
    /// </para>
    /// </remarks>
    public async Task<DatastoreUsage> DatastoreUsageAsync(CancellationToken cancellationToken)
    {
        // <b>Distinct by owner and table, then summed</b>, so a layer published twice from one
        // table is one table — and the store-wide figure is a second sum over distinct tables,
        // so a table two owners share is counted once for the disk.
        const string Sql = """
            with hosted as (
                select distinct i.owner_principal_id as owner, l.schema_name, l.table_name
                  from layer l
                  join data_source d on d.id = l.data_source_id
                  join item i on i.service_id = l.service_id
                 where d.is_datastore
            ),
            sized as (
                select h.owner, h.schema_name, h.table_name,
                       coalesce(pg_total_relation_size(
                           to_regclass(format('%I.%I', h.schema_name, h.table_name))), 0)
                           as features,
                       coalesce(pg_total_relation_size(
                           to_regclass(format('%I.%I', h.schema_name, h.table_name || '__attach'))), 0)
                     + coalesce(pg_total_relation_size(
                           to_regclass(format('%I.%I', h.schema_name, h.table_name || '__attach_chunk'))), 0)
                           as attachments
                  from hosted h
            )
            select z.owner, p.name, count(*)::int,
                   sum(z.features)::bigint, sum(z.attachments)::bigint,
                   (select coalesce(sum(t.features + t.attachments), 0)::bigint
                      from (select distinct schema_name, table_name, features, attachments
                              from sized) t) as hosted,
                   pg_database_size(current_database()) as database
              from sized z
              left join principal p on p.id = z.owner
             group by z.owner, p.name
             order by sum(z.features + z.attachments) desc, p.name
            """;

        await using NpgsqlCommand command = _dataSource.CreateCommand(Sql);
        await using NpgsqlDataReader reader =
            await command.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);

        List<DatastoreOwnerUsage> owners = [];
        long hosted = 0;
        long database = -1;

        while (await reader.ReadAsync(cancellationToken).ConfigureAwait(false))
        {
            owners.Add(new DatastoreOwnerUsage(
                reader.IsDBNull(0) ? null : reader.GetGuid(0),
                reader.IsDBNull(1) ? null : reader.GetString(1),
                reader.GetInt32(2),
                reader.GetInt64(3),
                reader.GetInt64(4)));

            hosted = reader.GetInt64(5);
            database = reader.GetInt64(6);
        }

        await reader.DisposeAsync().ConfigureAwait(false);

        // <b>No hosted layer at all is an answer, not an absence.</b> The grouped statement
        // returns no row then, so the database's size is asked for on its own — a new
        // deployment's store is still on a disk.
        if (database < 0)
        {
            await using NpgsqlCommand size = _dataSource.CreateCommand(
                "select pg_database_size(current_database())");

            database = (long)(await size.ExecuteScalarAsync(cancellationToken).ConfigureAwait(false)
                ?? 0L);
        }

        return new DatastoreUsage(database, hosted, owners);
    }

    /// <summary>The wire form of a service status.</summary>
    public static string Wire(ServiceStatus status) =>
        status == ServiceStatus.Started ? "started" : "stopped";

    /// <summary>Parses the wire form, or refuses.</summary>
    public static ServiceStatus ParseStatus(string status) => status switch
    {
        "started" => ServiceStatus.Started,
        "stopped" => ServiceStatus.Stopped,
        _ => throw new InvalidOperationException(
            $"The service status '{status}' is not one this build knows."),
    };

    /// <summary>The wire form of a sharing scope.</summary>
    public static string Wire(SharingScope scope) => scope switch
    {
        SharingScope.Private => "private",
        SharingScope.Organization => "organization",
        SharingScope.AllOrganizations => "allorganizations",
        SharingScope.Group => "group",
        SharingScope.Public => "public",
        _ => throw new ArgumentOutOfRangeException(nameof(scope), scope, null),
    };

    /// <summary>Parses the wire form, or refuses.</summary>
    public static SharingScope Parse(string scope) => scope switch
    {
        "private" => SharingScope.Private,
        "organization" => SharingScope.Organization,
        "allorganizations" => SharingScope.AllOrganizations,
        "public" => SharingScope.Public,
        "group" => SharingScope.Group,
        _ => throw new InvalidOperationException(
            $"The sharing scope '{scope}' is not one this build knows."),
    };
}
