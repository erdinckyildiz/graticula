# v1 Scope

**Decided by the project owner, 2026-08-13.** This document is the authoritative
statement of what v1 is. Where any other document disagrees, this wins until that
document is amended.

It exists because scope had been added in nine consecutive decisions and never
subtracted, and because
[independent review 3](reviews/independent-review-3-synthesis.md) found — from
three reviewers who could not see each other's work — that *"nothing in the
process converts an honest observation into a cut."* **This is the cut.**

---

## 1. v1 in one sentence

> **A PostGIS-backed GIS server that speaks ArcGIS: feature services, vector tile
> services and a geometry service, over data that is either hosted in our
> datastore or registered in the customer's own PostGIS.**

## 2. In

| | Detail |
|---|---|
| **Database** | **PostGIS only.** Both modes: hosted in our managed datastore (mandatory, Q-69) and **registered** in the customer's existing PostGIS, read/write where rights allow. **2026-08-14: hosted means the datastore holds it**, and there are two ways in — `POST /admin/hosted/import` turns a GeoJSON file into a feature class, `POST /admin/hosted/define` turns a designed schema into an empty one filled through `applyEdits`. **2026-10-01, by owner decision — [ADR-103](adr/ADR-103-a-hosted-layer-is-updated-from-a-file.md): a hosted layer is also *updated* from a file** — `POST /admin/hosted/{layer}/append` adds a file's features, `…/overwrite` replaces them in the same transaction, the layer keeping its id, schema and reference; Studio's *Update data* on the item's Overview. ArcGIS's `FeatureServer/{id}/append` followed the same day over the same engine — [ADR-105](adr/ADR-105-arcgis-clients-append-through-uploads.md), with `uploads/upload`; `upsert` and portal items are not in it. *(Since 2026-11-21, [ADR-310](adr/ADR-310-append-on-the-service-registered-layers-and-addresses.md): the same append on the service with the 12.2 `layers` answer, into a registered layer through its edit writer, JSON Lines, and a CSV or workbook of addresses located by the configured geocoder.)* Hosted services live under **`/rest/services/hosted`** and registered ones at the root; each redirects the other, so the split is a fact rather than a convention. Shapefile is [Q-98](open-questions.md) |
| **ArcGIS FeatureServer** | Query and `applyEdits`, attachments, related records (ADR-013). **The primary API surface** — see §4 |
| **ArcGIS VectorTileServer** | Vector tiles from hosted data (Q-67) — ~~**and, since 2026-09-29 by owner decision, from registered PostGIS databases ([ADR-095](adr/ADR-095-registered-postgis-layers-serve-vector-tiles.md)) and GeoParquet and DuckDB sources (ADR-066 §9); the hosted-only rule below is the one that was enforced until then.**~~ **Hosted data only again since 2026-10-20, by owner decision — [ADR-206](adr/ADR-206-vector-tiles-are-served-from-the-datastore-only.md): a registered PostGIS, Oracle, GeoParquet, DuckDB or MotherDuck layer has no `VectorTileServer` and is drawn through its FeatureServer; the hosted-only rule below is the one enforced.** **Built 2026-08-14** — service document, style, tile endpoint, hosted-only rule enforced, verified by rendering a served tile against its source. Encoding is `ST_AsMVT` ([ADR-021](adr/ADR-021-tile-encoding.md)) after four benchmark rounds |
| **ArcGIS GeometryServer** | Owner: crucial. A thin surface over PROJ and NetTopologySuite — with the caps A11 demands, see §6. **2026-08-14: the linear half is built** ([ADR-022](adr/ADR-022-geometry-server.md)) — `project`, `areasAndLengths`, `lengths`, `labelPoints`, with projection through the datastore's PROJ. **The overlay half is blocked on [Q-97](open-questions.md).** A-042 said caps on vertex count would make it safe and [measurement invalidated that](../benchmarks/geometry-overlay/RESULTS.md) — 6,408 adversarial vertices cost 153 s and 16.7 GB against 312 ms for a real 72,919-vertex outline. The linear-cost operations are unaffected |
| **Symbology** | **Added 2026-08-17 by owner decision** — a service published from a table had no appearance at all, and the server had an opinion about none of its three faces. ~~One canonical MapLibre document per layer~~ — **the canonical document is a CIM renderer from 2026-09-03 by owner decision** ([ADR-052](adr/ADR-052-the-canonical-symbology-document-is-cim.md)); the FeatureServer's `drawingInfo` **and** the tile style's MapLibre both derive from it, and both report what they could not carry; an unstyled layer gets a deterministic generated default that is reported as generated. Authoring is in v1, **SLD is not** ([ADR-033](adr/ADR-033-symbology.md)) — **as a stored style; since 2026-10-03 WMS takes one with a request and answers GetStyles in it** ([ADR-171](adr/ADR-171-sld-at-the-wms-boundary.md)). ~~Not server-side rendering — ADR-004 stays `DEFERRED`~~ — **corrected 2026-09-09, and it had been wrong for three weeks in the document that decides scope.** [ADR-004](adr/ADR-004-rendering-engine.md) has been `ACCEPTED` since 2026-08-20, un-deferred by [ADR-041](adr/ADR-041-the-map-renderer.md), and **server-side rendering is in v1** — the composition preview and the appearance preview both draw through the real renderer ([ADR-051](adr/ADR-051-an-appearance-is-chosen-by-looking-at-it.md), [ADR-057](adr/ADR-057-composing-and-publishing-a-service.md)), which is the whole reason an operator can see what they are publishing. **What stays out is the rendering *faces*** — WMS and ArcGIS MapServer, cut by §3b, which is unchanged and correct: those are built and out of scope, which is not a contradiction |
| **Folders** | **Added 2026-08-17 by owner decision.** A folder was a text column that existed only while something was in it; it is now a register (migration 18), so an empty one can be created and the directory lists what exists rather than two names typed into the host. **Hosted data always lands in `hosted`; a registered table may be published into a named folder** — owner rule: *"turkiye klasoru sadece reference registered olanlar için"* — and the URL follows: `/rest/services/turkiye/tr_il/FeatureServer`. `hosted`, `Utilities` and `System` are reserved |
| **OGC API Features writing** | **Added 2026-08-25 by owner decision** — Q-44. The read surface was already in ([ADR-042](adr/ADR-042-ogc-api-features.md)); the write half is `POST` to a collection's items and `PUT`, `PATCH`, `DELETE` to one item, which is the shape Part 4 defines and the only sensible mapping onto the addresses the read side publishes. **Every edit goes through the writer ArcGIS `applyEdits` uses**, so the two faces share a transaction story rather than each having one. **No Part 4 conformance class is advertised** until somebody checks the surface against the specification — the claim is separable from the capability, and CLAUDE.md §5 makes the specification the citation |
| **The rest of the FeatureServer data model** | **Added 2026-09-09 by owner decision** — [Q-58c](open-questions.md), recorded in [ADR-013](adr/ADR-013-feature-service-data-model.md) §5a. **Domains, subtypes and editor tracking**, which ADR-013 §1 had left in Q-58 and not decided. They are missing in two different ways and the 2026-08-27 inventory is what says which: `domain` is *present and always null* on every field of every layer document, while `subtypeField`, `subtypes`, `types`, `templates` and `editFieldsInfo` are **absent from the document entirely**. **Editor tracking is a repair rather than a feature** — it is the only reason [D-20](architecture-debt.md) exists, where `features:edit` is narrower here than in ArcGIS Portal because *change your own* is unenforceable while the server cannot tell whose feature is whose. Two conditions carry the risk: a domain or subtype the server reports is one it **enforces on write**, and editor tracking discharges by D-20 closing rather than by four columns existing. Like relationships and attachments before them, this **enlarges the first release rather than following it**, and that is recorded rather than absorbed. **Editor tracking BUILT 2026-09-11 — [ADR-064](adr/ADR-064-editor-tracking-and-what-features-edit-means.md) — and D-20 closed with it**: a column given a role through the field overrides, `editFieldsInfo` and `ownershipBasedAccessControlForFeatures` on the layer document, and `features:edit` changing its own features on a tracked layer. ~~**Domains and subtypes are still NOT BUILT.**~~ **Domains and subtypes BUILT 2026-09-12 — [ADR-065](adr/ADR-065-domains-and-subtypes.md) — and ADR-013 condition 5 discharged with them**: a list or a range per column and a layer's subtypes, carried by the field overrides, reported in the layer document as `domain`, `typeIdField`, `subtypeField`, `types` and `subtypes`, refused outside by the writer both editing faces share, set from the Fields page, and carried in from a geodatabase. What is not measured is what an ArcGIS client does with them and an Esri-written archive's subtypes — ADR-065 conditions 2 and 3. ~~**NOT BUILT, measured 2026-09-10**~~ — `subtypeField` and `CodedValue` appear nowhere in `src`, `subtypes` appears once in a comment naming this row, and `editFieldsInfo` appears once as a null on the **ImageServer** document, which is a different surface. So the 2026-08-27 inventory still describes the product exactly, four weeks and one scope decision later *(true on 2026-09-10; since 2026-09-11 `editFieldsInfo` is on the FeatureServer layer document of every tracked layer, and the rest of that sentence still holds)* *(Since 2026-11-22, [ADR-312](adr/ADR-312-a-hosted-layer-keeps-and-serves-contingent-values.md): a hosted layer's contingent values and field groups too — stored, served by `contingentValues` and `queryContingentValues`, written from Studio and `addToDefinition`, and not refused by `applyEdits`, as in ArcGIS.)* *(Since 2026-11-23, [ADR-314](adr/ADR-314-contingent-values-are-served-as-observed.md): also as protobuf — the encoding observed on ArcGIS Online, which Field Maps asks for — with the layer's `fieldGroups` resource, and the JSON in the shape observed there.)* |
| **A field list that can carry labels** | **Added 2026-09-09 by owner decision** — [Q-36](open-questions.md), recorded in [ADR-063](adr/ADR-063-a-field-list-may-differ-from-the-table.md). A layer carries per-column overrides: a **display alias** and a **hidden** flag, and nothing else — **computed fields are refused**, with the reason. The field list is still read from the table and overrides are applied to it afterwards by column name, so an override naming a column that has gone is **inert** rather than broken. **It closes a gap the importer has been documenting**: `Graticula.Import.Reader` already reads `GetAlternativeName()` and `GetDomainName()` from every geodatabase field and drops both, under a comment saying our schema has nowhere to put them, while three writers send `alias = field.Name` to every ArcGIS client — which is not *no alias* but a wrong one. ~~**NOT BUILT, measured 2026-09-10** — `Hidden` and `Alias` appear in no source file; `FieldDescription` is still `(Name, Type, Nullable, MaxLength)` and `LayerDescription.Fields` is still whatever the table has. **All three of [ADR-063](adr/ADR-063-a-field-list-may-differ-from-the-table.md)'s conditions are open**, which is the honest reading: the decision is made and the feature is not~~ **BUILT 2026-09-11** — `layer.field_overrides` (migration 42), applied in one place so every face refuses a hidden column as it refuses an absent one, an admin read and write, and a Fields page in Studio; all three conditions discharged with tests. ~~**What is still missing is the piece this row named first**: the importer reads a geodatabase's aliases and still drops them~~ — **and the piece this row named first is built too**: a geodatabase import now gives the published layer the archive's own field aliases as its labels (ADR-063 §5a) |
| **GeoParquet layers, read in place** | **Added 2026-09-13 on the owner's request** — *"artık duckdb ve geoparquet üzerinde çalışabiliriz … Sen o ilişkiyi kurar mısın?"* — [ADR-066](adr/ADR-066-geoparquet-layers-read-by-duckdb.md). A folder of GeoParquet files inside `Graticula:GeoParquetRoot` is registered like a database, and each file is published as a **read-only** layer that DuckDB reads in place, in the serving process, with its spatial extension never loaded. It answers the FeatureServer query, the layer document, counts, ids, extents, statistics, OGC API Features, WFS and WMS; it refuses editing, attachments, relationships, ~~vector tiles~~ *(tiled since the same day by owner decision, ADR-066 §9 amended — this cell did not follow until 2026-09-29)*, and the spatial relations other than intersects. **The request is the owner's; serving in place rather than converting into the datastore is `INFERRED`** — ADR-066 §11 lists what waits on confirmation. **§3a's deferral of DuckDB is lifted for this and nothing else**: DuckDB is not a second database a customer registers, and the other four engines stay where §3a put them. **Amended the same day by owner decision — [ADR-067](adr/ADR-067-duckdb-sources-beyond-a-local-folder.md)**: *"üçünü de destekleyelim"* — GeoParquet over `https://` and in an `s3://` prefix, a DuckDB database file, and a MotherDuck database, all read-only and each read by its own confined DuckDB; all three built the same day. With the last two, *DuckDB is not a second database a customer registers* stops being true, and this cell says so rather than keeping the sentence. **Since 2026-10-21, by owner decision, the DuckDB file and the MotherDuck database are edited as well** ([ADR-211](adr/ADR-211-attached-duckdb-and-motherduck-tables-are-edited.md)); GeoParquet files stay read only |
| **Feature history** | **Added 2026-09-19 by owner decision**, after the NextGIS Web comparison ([research/nextgis-web-comparison.md](research/nextgis-web-comparison.md)) named it as one of two things a user arriving from NextGIS Web or ArcGIS would miss: *"2. Kapsama alalım"*. [ADR-078](adr/ADR-078-a-hosted-layer-can-keep-its-history.md). **Hosted layers only**, switched on per layer by its owner: a trigger writes every version into `<table>__history`, so an edit made in QGIS or SQL is kept beside one made through this server, each with who made it. Read three ways — ArcGIS `historicMoment` on `query` (with `isDataArchived` on the layer document), the admin API, and a History page in Studio that puts any version back. `historicMoment` was on the ignored list until now, which answered a question about the past with the present; it is refused on a layer that keeps no history. **Opt-in, hosted-only, off-deletes-it and restore-as-an-edit are `INFERRED`** — [Q-155](open-questions.md). Measured: about 1.4× on an update, nothing measurable on an add or a delete ([benchmarks/feature-history](../benchmarks/feature-history/RESULTS.md)) |
| **Web maps** | **Added 2026-09-19 by owner decision**, the same sentence as feature history. [ADR-079](adr/ADR-079-a-web-map-is-a-saved-document.md). A map a user makes from several services, filters, measures on and saves — stored as an **ArcGIS Web Map document** and listed by the portal as a `Web Map` item, so ArcGIS clients open it too — with a viewer at `/studio/webmap.html` whose layout followed NextGIS Web's web map until 2026-11-03 and follows ArcGIS Map Viewer's since ([ADR-259](adr/ADR-259-the-map-viewer-takes-arcgis-map-viewers-shape.md)). It is [ADR-056](adr/ADR-056-an-item-is-its-own-thing-and-a-service-is-one-kind.md)'s first item with no service behind it; ADR-056's item table is still not written, and ADR-079 records that as its cost. **The format, its own table, three sharing scopes and the layout are `INFERRED`** — [Q-156](open-questions.md). `view.html` stays, as the operator's look at one service *(Since 2026-11-22, [ADR-313](adr/ADR-313-a-map-layer-has-a-form-studio-designs-and-runs-it.md): a feature layer in a map has a form — the `formInfo` Field Maps reads — written by the viewer's Forms tool and applied by Studio's own editing card through a clean-room Arcade interpreter in the browser.)* |
| **Several organisations in one deployment** | **Added 2026-10-19 by owner decision** — *"belki ben jv lerin ana portal'e dahil olmasını istemiyorum. multi tenancy eklenebilir mi?"*, and *"evet"* to [Q-181](open-questions.md). [ADR-204](adr/ADR-204-one-deployment-holds-several-organisations.md). A tenant is an organisation — its own members, groups, content, roles, identity providers and administrators — at its own host name, so an ArcGIS client sees it as its own portal; the existing deployment becomes the `default` tenant and nothing about it changes. Tenants share only through a group that admits members of other tenants. A system administrator above all of them holds the Server surface. ~~**NOT BUILT** … with one shared pool … its own roles~~ **BUILT 2026-10-22** on branch `veteran-findings`, as ADR-204 §5e records it: the row-level floor on every organisation's table, a pool per organisation, the deployment's roles (an organisation does not define its own yet, condition 16), each organisation's administrator with its own Server and logs, a share of the managed datastore per organisation, and a GeoParquet folder per organisation. Still owed before a second organisation is in production: ADR-204's open conditions, among them the database role the floor must bind (9) and the shares of the process budget, the tile cache and the pins |
| **Registered Oracle databases** | **Added 2026-10-19 by owner decision** — *"Alıyoruz"*, then *"SDE kurmuyoruz"* and *"Registered database evet. Şu anda öncelik graticula. Ama pro dan bağlanabilirsek tadından yenmez."* [ADR-205](adr/ADR-205-a-registered-oracle-database-is-served-like-postgis.md). A customer's own Oracle, read in place: tables with an `SDO_GEOMETRY` column published, queried and drawn as a registered PostGIS table's are, editing in a second phase, versioning not built until the owner returns to it (all three confirmed, [Q-182](open-questions.md)). **No SDE**: Esri's geodatabase schema and `ST_GEOMETRY` are neither read nor installed. The datastore stays PostGIS. ~~**NOT BUILT**; the driver's licence is read first (condition 1).~~ **Built 2026-10-20 and released in v1.0.445** — reading, editing, relationships, and attachments and history beside the table ([ADR-207](adr/ADR-207-attachments-and-history-on-registered-layers.md)); versioning not built. *(This cell said NOT BUILT for a day after the release, which is [D-130](architecture-debt.md)'s shape; corrected 2026-10-20 when the MySQL row below was added.)* Tested against Oracle AI Database 26ai Free on the VPS, natively on arm64 — SQL Server cannot run there |
| **Registered MySQL databases** | **Added 2026-10-20 by owner decision** — *"mysql kurabiliyor muyuz vps'e"*, *"hepsini yap"*, then *"başla"* — [ADR-208](adr/ADR-208-a-registered-mysql-database-is-served-like-postgis.md). A customer's MySQL 8.0 or later, read in place as a registered Oracle database is: spatial tables with an `SRID` attribute and a spatial index published, queried, edited, related, with attachments and history beside the table. No Z or M (MySQL stores neither); a row's version is a hash of its content. The scope, the version floor and the hash are `INFERRED` and listed in ADR-208 §5 for confirmation. **Built 2026-10-20 and released in v1.0.446.** Tested against MySQL 8.4 on the VPS and in CI |
| **Registered MariaDB databases** | **Added 2026-10-20 by owner decision** — *"mariadb deneyelim"*, then, measured, *"Yap, MySQL'deki kapsamla"*, and its three inferences confirmed (*"evet"*, [Q-186](open-questions.md)) — [ADR-209](adr/ADR-209-mariadb-is-a-dialect-of-the-mysql-provider.md). MariaDB 10.6 or later, served by the MySQL provider as a dialect, registered as a MySQL source and told apart when connected, to MySQL's scope. A publish says validity was not measured (MariaDB has no `ST_IsValid`) and counts rows in another reference than the column's (MariaDB does not enforce it). **Built 2026-10-20 and released in v1.0.447.** Tested against MariaDB 11.8 on the VPS and in CI |
| **Registered SQL Server databases** | **Added 2026-10-21 by owner decision** — *"benim canım sql server denemek istiyor"*, then *"ya ben çalışabildiğini kanıtlamak istiyorum. performans umurumda değil"* — [ADR-210](adr/ADR-210-a-registered-sql-server-database-is-served-to-read.md). A customer's SQL Server, `geometry` and `geography` tables read **and edited** in place — by owner decision the same day, *"Biz bu db leri hem okuma hem yazma için kullanacağız"* ([Q-188](open-questions.md)); attachments, a history and relationships as the other engines have them (ADR-210 condition 5, the last two since 2026-10-31). Tested against SQL Server 2025 Express LocalDB on the development machine; it cannot run on the arm64 VPS, so it is not on the showcase |
| **Scenes** | **Added 2026-11-05 by owner decision** — *"3d maps için ilerleyebilir miyiz. Scenelayers?"*, then *"1+2+3: I3S üretimi"* — [ADR-269](adr/ADR-269-scenes-web-scenes-scene-packages-and-generated-i3s.md). A **web scene** is a portal item Studio opens and saves; a **scene layer package** (`.slpk`) is served as a `SceneServer`; and the server **writes I3S** from a hosted point layer or a polygon layer with a height, as a package it then serves. §3d's *"3D/terrain pipeline … not built"* is amended by this row for scene layers; 3D Tiles stays out. *Added rather than rewritten, so the change stays visible.* **Widened the same night toward ArcGIS Enterprise's level** — *"aynı arcgis enterprise'da olduğu gibi"* — [ADR-270](adr/ADR-270-scene-viewer-to-arcgis-enterprise-parity.md): Scene Viewer's designer (a layer's look, height and pop-up, slides, basemap, ground, legend) and its 3D analysis tools. Which parts of Enterprise that takes in is `INFERRED` there and listed for the owner's confirmation; textures and 3D Tiles are still out. **3D Tiles, `.3tz` and Gaussian splat taken into scope 2026-11-07 by owner decision** — [ADR-272](adr/ADR-272-owner-decisions-on-3d-scope.md) — with 3D editing and partial cache updates; each is owed its own ADR before it is built. **3D Tiles archives built the same day** — [ADR-278](adr/ADR-278-3d-tiles-archives-are-served-and-drawn.md); editing's first step is [ADR-276](adr/ADR-276-editing-in-the-scene.md) and rebuilds are designed in [ADR-277](adr/ADR-277-scene-caches-rebuilt-on-schedule-and-in-part.md). **Amended 2026-11-07 by owner decision** ([ADR-281](adr/ADR-281-owner-decisions-on-what-3d-left-partly-built.md), *"a few tools now"*): the scene offers **hillshade, slope and aspect** of the server's image services, worked out by its existing raster functions and draped as a layer. A raster analysis that writes a new image service is still out. *(Taken in 2026-12-08 by owner decision — [ADR-325](adr/ADR-325-a-raster-function-chain-is-saved-as-a-new-image-service.md); see* Raster analysis results *below.)* The same decision moves the console to **Maps SDK 5.2**, gives the scene its own 3D symbol gallery, and takes mesh editing on with a converter. |
| **Forms** | **Added 2026-11-08 by owner decision.** *"aslında survey123'nin yaptığı işleri graticula'da yapmak istiyorum"*, then **XLSForm** as the definition and **offline from the start** — [ADR-287](adr/ADR-287-a-form-is-an-xlsform-filled-online-or-off.md). A form is an item holding a JSON model that is a lossless copy of an XLSForm's rows (owner decision 2026-11-09); the workbook is how forms come in and go out. Publishing it makes a hosted layer, with choice lists as domains, repeats as related tables and photos as attachments. Graticula's own browser client fills it in, installable to the home screen, and keeps the form, its lists and a basemap on the device, queueing submissions without signal. Studio holds the designer and the results. **Existing records are edited offline too** (owner decision the same day, *"Çevrimdışı da olsun"*), through a form's *Inbox*, with conflicts refused on the server rather than merged. That amends [ADR-082](adr/ADR-082-offline-sync-is-not-in-v1.md) in part; ArcGIS's replica protocol, and with it Field Maps' and Pro's offline editing, stays out. Nothing of it is built yet. |
| **Dashboards** | **Added 2026-11-24 by owner decision** — *"Kendi çalıştırıcımız, ArcGIS JSON'unu okur"*, [ADR-320](adr/ADR-320-graticula-runs-arcgis-dashboards-items.md). A `Dashboard` item ([ADR-264](adr/ADR-264-an-app-or-a-link-is-an-item-and-an-item-keeps-resources.md)) is drawn and designed in Studio at `/studio/dashboard.html`, from the ArcGIS Dashboards JSON itself, derived by observation ([dashboards-item-format.md](research/dashboards-item-format.md)); its widgets read their layers through the layers' own `query` with the viewer's rights. Arcade data expressions run in the page over at most 5,000 records a layer (D-536) |
| **Stream services** | **Added 2026-12-08 by owner decision** — *"StreamServer, HTTP ile beslenir"*, [ADR-324](adr/ADR-324-a-stream-service-is-fed-over-http.md). A *Stream Service* item answers as an ArcGIS `StreamServer` at `/rest/services/hosted/{id}/StreamServer`, is fed by an HTTP `POST` of Esri JSON or GeoJSON to its `broadcast` door, and pushes each observation over a WebSocket to subscribers — the Maps SDK's `StreamLayer` among them — in one process, relayed between a site's nodes by the `NOTIFY` they already hear. ~~No GeoEvent processing~~ **2026-12-29 ([ADR-381](adr/ADR-381-a-stream-reads-feeds-and-applies-its-owners-rules.md)):** a stream may read an address or a socket itself, and compute, filter, raise alerts and keep a history by its owner's rules |
| **Stories and Instant Apps** | **Added 2026-12-29** under the owner's instruction to close what is missing against ArcGIS Enterprise 12.2, [ADR-384](adr/ADR-384-studio-runs-and-builds-stories-and-instant-apps.md). `StoryMap` items and Instant Apps are drawn and made in Studio, from the items' own JSON, derived by observation. |
| **Notebooks** | **Added 2026-12-29** under the same instruction, [ADR-385](adr/ADR-385-a-notebook-runs-on-the-server.md). A `Notebook` item (`.ipynb`) runs on the server in the sandbox of Python toolboxes, as the member who runs it, cell by cell, whole, or on a schedule. It is not ArcGIS's Notebook Server: no containers, and no packages installed from a notebook. **2027-01-01:** they may run on a machine of their own, with packages an administrator adds ([ADR-396](adr/ADR-396-notebooks-may-run-on-a-machine-of-their-own.md)); one on another computer joins with the server's address and a code ([ADR-397](adr/ADR-397-a-machine-for-notebooks-joins-by-the-servers-address.md)). |
| **Sites** | **Added 2026-12-29** under the same instruction, [ADR-386](adr/ADR-386-studio-runs-and-builds-sites.md). ArcGIS Enterprise Sites and Hub site and page items are drawn and made in Studio, at `/sites/{name}`, with a search over the items of their groups, a page for each item, downloads and data feeds (DCAT-US, DCAT-AP, RSS). No events, followers or initiatives. |
| **Workflows** | **Added 2026-12-29** under the same instruction, [ADR-387](adr/ADR-387-a-workflow-moves-jobs-through-steps.md). A `Workflow` item's templates say which steps a job goes through; people do some and the server does others, with the rights of whoever last saved the workflow. Made and worked in Studio, with a page of what waits on each member. The format and the REST interface are Graticula's own: ArcGIS Workflow Manager's items do not open here. No mail, timers or schedules. |
| **Graticula Field** | **Added 2027-01-01 by owner decision** — *"Evet, karar belgesini yaz ve konum paylaşımına başla"*, [ADR-398](adr/ADR-398-graticula-field-starts-with-location-sharing.md). An Android app for work in the field, in three steps. The first is there: members share where they are while they choose to, and only the people an administrator's view names see it, on a map in Studio. Off until an administrator turns it on. The second is there since the same day — *"Evet, harita ve formlarla veri toplamaya başla"*, [ADR-399](adr/ADR-399-graticula-field-opens-maps-and-collects-on-them.md): a web map opens in the app, and features are added, changed, moved and deleted on it with the layer's form or a Graticula Form, and go on without a connection once the map is open. The third began 2027-01-02 — *"Hepsini yapalım"*, [ADR-401](adr/ADR-401-graticula-field-shows-a-persons-tasks.md): the workflow steps and map tasks that wait for a person are a list in the app, and are done there with or without a connection. Since the same day an area of a web map can be taken to the phone, and its maps and tasks open there without a connection: [ADR-402](adr/ADR-402-an-area-of-a-map-is-kept-on-the-phone.md). ArcGIS Field Maps goes on working against this server. |
| **Data quality** | **Added 2027-01-02 by owner decision** — *"Hepsini yapalım"*, [ADR-403](adr/ADR-403-layers-are-checked-against-rules.md). Rules a layer has to keep, eighteen kinds, about values, shapes and other layers. What breaks one is a feature on a map and a task for somebody, in Studio and in Graticula Field. By hand or by the clock. It changes nothing in the layer it looks at, and does not refuse edits |
| **Scheduled reports** | **Added 2027-01-02 by owner decision** — *"Hepsini yapalım"*, [ADR-404](adr/ADR-404-a-report-is-made-by-the-clock-and-sent.md). A PDF of numbers, charts, tables, maps and the outcome of data quality checks, made by hand or by the clock with the rights of whoever saved it, and sent by mail. Addresses outside the organization only where an administrator allows them. The server fetches OpenStreetMap's tiles for its maps |
| **Notifications and mail** | **Added 2027-01-02 by owner decision** — *"Hepsini yapalım"*, [ADR-400](adr/ADR-400-members-are-told-and-the-server-sends-mail.md). A member is told of work that waits for them, of comments on their items, and of new records and alerts they follow: in Studio, on the phone, and by mail where the organization names a mail server. With mail, a member is invited by a link and replaces a forgotten password without an administrator. No push service, no SMS |
| **Knowledge graphs** | **Added 2026-12-30** under the same instruction, [ADR-388](adr/ADR-388-a-knowledge-graph-is-kept-in-postgresql.md). A `Knowledge Graph` item says its types; its entities and relationships are rows of the platform database, asked in a part of openCypher that only reads. Studio draws them as a chart, as tables and on a map, and loads them from a layer or a CSV file. The format and the REST interface are Graticula's own: ArcGIS Knowledge's clients do not open it. |
| **Classes of an enterprise geodatabase, read only** | **Added 2026-12-30** under the same instruction, [ADR-389](adr/ADR-389-a-geodatabase-class-is-read-as-it-stands-now.md). A registered branch-versioned, archived or traditionally versioned class, and one whose shape is Esri's `ST_GEOMETRY`, is answered as ArcGIS shows it now, in PostgreSQL, SQL Server and Oracle. Nothing is made in the geodatabase, and nothing of it is edited. |
| **What a service reads, and who reads a source** | **Added 2026-12-30, ~~INFERRED~~ confirmed by the owner the same day** from the same instruction, [ADR-394](adr/ADR-394-what-a-service-reads-is-said-from-the-catalogue.md). ArcGIS's `GetServiceDatastoreInfo`, a service's `datastores`, the file of all of them, and `find` for a described connection. Read from the catalogue; no connection is said. |
| **Export and import of a group's content** | **Added 2026-12-29** under the same instruction, [ADR-383](adr/ADR-383-a-groups-content-goes-in-one-file.md). A group's items go into one export package (`.epk`), and from it into a group of this or another Graticula server, with ArcGIS's operations and the ArcGIS API for Python's `group.migration`. The file is Graticula's own form: it is not read by ArcGIS, and ArcGIS's is not read here. |
| **Banner, access notices and announcements** | **Added 2026-12-29** under the owner's instruction to close what is missing against ArcGIS Enterprise 12.2, [ADR-382](adr/ADR-382-an-organization-and-the-project-may-say-something-to-whoever-opens-studio.md). An organization shows a banner on every page of Studio and a notice to accept, one for people who are not signed in and one for members, at ArcGIS's `portals/{id}/settings`. The project's own announcements are read once a day under the telemetry switch and shown to whoever runs the server. |
| **Network analysis** | **Added 2026-12-08 by owner decision** — *"İkisi de"*: our own solver first, an adapter second — [ADR-322](adr/ADR-322-a-network-analysis-service-over-a-line-layer.md) and [ADR-323](adr/ADR-323-an-optional-valhalla-adapter-behind-naserver.md). A line layer of streets publishes as a *Network Analysis Service* item answering ArcGIS's `NAServer` — route, service area and closest facility — solved in this process over a graph built from the layer. An optional adapter answers the same surface from a Valhalla the operator runs, absent unless `Graticula:Routing:ValhallaUrl` is set. No turn restrictions, no time windows, no vehicle routing |
| **Raster analysis results** | **Added 2026-12-08 by owner decision** — *"Sonucu yeni görüntü servisi olarak yaz"*, [ADR-325](adr/ADR-325-a-raster-function-chain-is-saved-as-a-new-image-service.md), reopening [ADR-281](adr/ADR-281-owner-decisions-on-what-3d-left-partly-built.md) §5.4. `RasterAnalysisTools/GPServer/GenerateRaster` runs a chain of the server's existing raster functions as a job and writes the result as a new hosted image service in the caller's content. No mosaic inputs, one spatial reference per run |
| **Custom raster functions** | **Added 2026-12-30, ~~INFERRED~~ confirmed by the owner the same day** from the owner's *"Hepsini sırayla yap"* — [ADR-395](adr/ADR-395-a-registered-python-function-is-a-raster-function.md). An organization registers a Python raster function of the shape ArcGIS publishes, and image services answer it by name beside the built-in ones, in a chain and in `GenerateRaster` too. It runs behind the fence of the tools; where tools may not run, neither does it |
| **Locators** | **Added 2026-12-08 by owner decision** — *"Nokta adres bulucu, kendi katmanından"*, [ADR-326](adr/ADR-326-a-point-address-locator-built-from-the-customers-own-layer.md). A customer's point layer of addresses becomes a *Geocoding Service* item answering `GeocodeServer`, with Turkish and English address text matched misspelled or abbreviated. ~~Point addresses only: no street-range interpolation, no intersections.~~ **Since 2026-12-29** also a layer of street lines with house-number ranges, alone or beside the points, and intersections: [ADR-380](adr/ADR-380-a-locator-finds-numbers-along-streets.md) |
| **AI clients over MCP** | **Added 2026-12-11 by owner decision** — *"Okuma + düzenleme + yönetim"* and *"İkisi de"*, [ADR-341](adr/ADR-341-an-ai-client-reaches-graticula-over-mcp.md). An MCP client (Claude Desktop, Claude Code) reads, edits and administers a deployment as its member, through `POST /mcp` or the `Graticula.Mcp.Stdio` program; every tool is a REST call run through the server's own pipeline, so it holds exactly the member's authority. Read tier on by default; edit and administration are an administrator's switch. **A remote connector (claude.ai) signs a member in through OAuth** — an administrator's switch, off by default, no administration tier — [ADR-342](adr/ADR-342-a-remote-mcp-connector-signs-a-member-in-through-oauth.md) |
| **Admin API** | ADR-017's shape. The GIS administrator is the primary user (Q-06a) |
| **TLS, authentication, packaging** | ADR-014, ADR-015, ADR-016 *(Since 2026-11-23, [ADR-318](adr/ADR-318-a-refusing-server-stays-up-and-says-why.md): a server that refuses to serve — an un-migrated store, a missing setting — stays up and answers 503 with the reason, and compose restarts it `unless-stopped`; and [ADR-317](adr/ADR-317-validate-and-restore-through-the-admin-api.md): a backup is validated and restored through the admin API and System › Backups.)* |
| **Migration tooling** | Inventory scan and definition import, free (Q-16) — the reason anyone switches |

## 3. Out of v1 — deferred, not cancelled

Grouped by what their removal buys, because that is the point.

### 3a. Every database except PostGIS

**Oracle, SQL Server, MySQL, MariaDB, DuckDB.**

> **AMENDED 2026-10-19 — Oracle leaves this list, by owner decision ([ADR-205](adr/ADR-205-a-registered-oracle-database-is-served-like-postgis.md)).** A registered Oracle database is in v1 (§2). The cost this section names — *"an ArcGIS shop running Oracle … cannot use v1 without moving data"* — is what it repays, and the dormant reasoning below is what it is built from. SQL Server, MySQL and MariaDB stay deferred; SQL Server was also measured unable to run on the project's arm64 server. *(MySQL and MariaDB left this list on 2026-10-20 — ADR-208, ADR-209 — and SQL Server, to read, on 2026-10-21 — ADR-210 — each in §2's table.)*

> **AMENDED 2026-10-20 — MySQL leaves this list, by owner decision ([ADR-208](adr/ADR-208-a-registered-mysql-database-is-served-like-postgis.md)).** A registered MySQL 8.0 or later database is in v1 (§2), reached through the same engine seam as Oracle. SQL Server and MariaDB stay deferred: SQL Server cannot run on the project's arm64 server, and MariaDB's spatial support has neither MySQL's SRID-aware axis order nor `ST_GEOMETRY_COLUMNS`.

> **AMENDED 2026-10-20, the same day — MariaDB leaves this list too, by owner decision ([ADR-209](adr/ADR-209-mariadb-is-a-dialect-of-the-mysql-provider.md)).** The two differences the sentence above names were measured and turned out to be a dialect rather than a reason: MariaDB is served by the MySQL provider. SQL Server alone stays deferred.

> **AMENDED 2026-08-18 — this is a deferral, and this section was written as a
> removal.** Owner decision, in their words: *"Şimdilik postgis ile gideceğiz. Sonra
> diğer db'ler eklenecek. V1'de sadece Postgis olarak kalabiliriz."* — PostGIS for now,
> the other databases added afterwards, and v1 may stay PostGIS only.
>
> **What changes: nothing about v1, and one thing about everything else.** The scope
> below stands exactly as written. What was wrong was the *tense* the consequences were
> written in. This section says *"A-043 dies"*, *"Q-20 dies"*, *"ADR-008's per-dialect
> pushdown table dissolves"* — and a reader repairing the ADRs against it would delete
> the multi-engine reasoning as obsolete. It is not obsolete; it is **dormant**, and it
> is what the second engine will be built from. Every assumption, question and design
> in that list sleeps until the engine that needs it arrives, and it wakes with it.
>
> **One bullet below is now wrong rather than merely mis-tensed**, and it is the one
> that matters most. *"ADR-008 condition 1a and review finding P10 dissolve — the
> second-dialect compiler was a forcing function against PostGIS-shaped assumptions.
> With one dialect by decision rather than by drift, there is nothing to force."* That
> argument holds only if there is never a second dialect. There will be one. So the
> forcing function was not made unnecessary, it was **switched off while the thing it
> guards against carries on happening** — and it has already happened once, visibly:
> [ADR-008](adr/ADR-008-query-engine.md) §4a-i records `FeatureQuery.Where` carrying
> ready-made SQL text into the domain model, which §4.1 forbids precisely so that a
> non-database provider stays possible. §4a-i's own reasoning for recording it rather
> than repairing it was that *"the only consumer is hypothetical"*. After this decision
> the consumer is **scheduled**, which is a different word. It is still not urgent —
> §82's question is what concrete problem an abstraction solves *today* — but the
> revisit trigger is now a date on somebody's plan rather than a hypothesis, and the
> cost of every further PostGIS-shaped assumption is paid later by whoever adds Oracle.
>
> **This is the missing decision [D-27](architecture-debt.md) was waiting for.** That
> debt says twelve of twenty-two ADRs still describe a three-database product and that
> it is *"not repairable by a sweep: some of those paragraphs are deferred rather than
> wrong, and deciding which is which per paragraph is the owner's."* The rule is now
> decided and it is a default: **deferred unless it claims to be current.** A paragraph
> that designs for several engines stays and says when it applies; a paragraph that
> tells the reader v1 serves Oracle today is corrected.

> **AMENDED 2026-09-13 — DuckDB returns, for one job.** The owner asked to work on DuckDB and
> GeoParquet, and [ADR-066](adr/ADR-066-geoparquet-layers-read-by-duckdb.md) builds it as the file-format query engine
> [Q-81](open-questions.md) described: read-only GeoParquet layers, read in place. **It is not a
> second database in the sense this section defers** — nobody registers a DuckDB, and nothing is
> written to one — so Oracle, SQL Server, MySQL and MariaDB stay deferred and the bullets below
> stay dormant for them. **Two of the bullets woke with it, and each brought its guard.** *Q-20
> dies* was already corrected to *two engines*; a GeoParquet layer's `intersects` is a third, and it
> is checked against PostGIS rather than trusted. *There is nothing to force* about a second dialect
> was already corrected above; the forcing function fired, and [D-162](architecture-debt.md)'s seam
> — the parsed tree travelling with the where clause — is what it produced.

This is the largest single simplification available to the project, and it
removes more unresolved risk than everything else on this list combined:

- **A-043 dies** — six geometry engines disagreeing at the edges on validity,
  precision, `touches` and empty geometries. With one engine there is nothing to
  disagree.
- **Q-20 dies** with it.
- **A-047 shrinks from five engines to one** — the RLS principal-to-database-role
  mapping that had different naming rules, length limits and case behaviour per
  vendor.
- **ADR-008's per-dialect pushdown table dissolves.** One dialect, and it is the
  one with `ST_AsMVT`, `ST_ClipByBox2D` and `ST_Simplify`.
- **A-027 shrinks** from three transaction models and three definitions of a
  conflict to one.
- **D-05 closes.** The debt was that the feature path is unmeasured on SQL Server
  and Oracle. There is no SQL Server or Oracle.
- **ADR-008 condition 1a and review finding P10 dissolve** — the second-dialect
  compiler was a forcing function against PostGIS-shaped assumptions. With one
  dialect by decision rather than by drift, there is nothing to force.
- **Review finding A9 dissolves** — ADR-003 and ADR-008 no longer schedule the
  same event on opposite sides of a gate.
- **Half the CI matrix**, and the Testcontainers work D-05 had queued.

**What it costs, stated plainly:** an ArcGIS shop running Oracle — which is many
of them — cannot use v1 without moving data. That is the migration story
narrowed to PostGIS estates, and it is the price of shipping.

### 3b. Rendering, and everything that needed it

**WMS, ArcGIS MapServer, ImageServer, OGC API Maps and Coverages, WCS.**

> **ImageServer, 2026-10-01 — [ADR-123](adr/ADR-123-imagery-comes-into-studio.md).** Already served beside v1 by
> ADR-043; bringing its publishing, styling and Map Viewer into Studio was inferred from the owner's *"Başlayalım"* and
> **confirmed by the owner 2026-10-01** ([Q-158](open-questions.md)): imagery is in scope, its raw export with it
> ([ADR-127](adr/ADR-127-an-image-service-exports-its-values.md)).

> **WCS, 2026-10-03 — [ADR-170](adr/ADR-170-image-services-are-wcs-coverages.md).** Image services are WCS 2.0.1
> coverages over their raw export, by owner decision (*"Yap"*).

> **WMS and ArcGIS MapServer are built and served beside v1, 2026-10-17.** The ArcGIS gap review read this section as
> saying they are absent, while every hosted layer answers a MapServer and lists a *Map Service* item in the portal.
> Both are [ADR-041](adr/ADR-041-the-map-renderer.md)'s two faces of the map renderer, built and served; *out of v1*
> here means v1 does not promise them, as with ImageServer above, not that a client finds nothing. What a MapServer
> does not do — ~~`find`,~~ a cached raster tile layer — the README now says by name. *(`find` was built afterwards
> and answers; struck 2026-10-22, the ArcGIS veteran's B5.)*

- **Q-85 dissolves.** ~~ADR-004 stays `DEFERRED`~~ and no longer contradicts an
  in-scope capability, which was review finding S2/A7.
- **ADR-009 can re-close.** ImageServer was what reopened it; the near-free
  operations (`identify`, histograms, footprint query) go with the rest and
  return when the raster engine does.
- **Q-77 defers** — the Tier 1 line between assembling pixels and colouring them.

### 3c. User-supplied code

**GPServer, the Python SDK, the sandbox, the curated wheel set.**

- **Q-17b, Q-74, Q-75, Q-76 all defer.**
- **ADR-006 can re-close** — the plugin model was reopened by exactly this.
- **Review finding O3 leaves v1** — arbitrary code execution against a server
  holding the organisation's spatial data, with no sandbox and a publisher role
  that Q-59 has not defined.
- ~~The job-worker image loses the Python runtime, which shrinks the air-gapped
  bundle and Q-76's maintenance burden.~~

**Amended 2026-08-18 by owner decision, and only this last bullet moves.** Asked
whether File Geodatabase import was worth the cost, the owner said *"gdb import
önemli. o yüzden yığın büyüyecekse büyüyebilir."* ~~So **the Python runtime returns
to the job-worker image — for our own code**, because
[ADR-037](adr/ADR-037-job-workers-come-in-two-kinds.md) puts `pyogrio` there and
[Q-108](open-questions.md) established there is nothing GDAL-free to adopt for
.NET and that writing our own reader is the wrong project.~~

**Corrected 2026-09-09, and the scope decision is untouched — only how it is built.**
The owner's *gdb import is important* stands and is what this bullet records.
[ADR-037](adr/ADR-037-job-workers-come-in-two-kinds.md) §5a **reversed the Python
worker within a day of this amendment being written**: there is **one kind of worker,
a .NET child process**, and GDAL is linked into it through `MaxRev.Gdal.Core` rather
than reached through Python — *"the Python runtime returns to being what v1-scope §3c
cut it as"*, in that ADR's own words about this very sentence. So the bullet above is
**not** struck after all: the runtime did not come back. Q-108's finding still holds —
nothing GDAL-free exists to adopt for .NET — and it was answered by linking GDAL
rather than by shipping an interpreter. **This document is the authoritative scope
(CLAUDE.md §1) and it described a reversed decision for twenty-two days**, which is
[D-130](architecture-debt.md)'s propagation shape in the worst possible file.

***Amended 2026-10-29 by [ADR-222](adr/ADR-222-geoprocessing-is-built-in-analysis-tools.md):*** *a GPServer comes back, for tools this server writes — ArcGIS's Spatial Analysis Service shape, no user code. ~~The scope is INFERRED ([Q-192](open-questions.md)); everything else below stands.~~*

***Amended again the same day by owner decision** ([Q-192](open-questions.md)): *"Kullanıcı araçları da gelsin"* — **user-supplied tools come back into scope.** The paragraph below is therefore no longer the scope: Q-75 and Q-74 are live again and ADR-006 reopens by the route Q-17b took on 2026-08-13. The decision that designs them — sandbox, SDK, who publishes — is [ADR-223](adr/ADR-223-user-tools-run-sandboxed-on-grapy.md), on the owner's four answers of the same day, and **until its fence is built and measured, nothing user-supplied runs**: O3's finding is the reason that sentence exists and it has not been answered, only scheduled.*

**Everything else in this section stays cut, and the line is one sentence wide.**
GPServer, the Python SDK, the sandbox and the *user* wheel set remain out;
[Q-75](open-questions.md) — how user-supplied Python is sandboxed, *"the largest
security surface in the product by a wide margin"* — is not reopened, and neither
is Q-76. **Our script against our pinned wheels is a packaging cost; their tool
against our server is arbitrary code execution.** ADR-037 condition 3 makes that
a build-time check rather than a sentence, because a sentence is not a guard.

**The cost this concedes, stated rather than absorbed:** the air-gapped bundle
grows again, the wheel set becomes ours earlier than
[ADR-016](adr/ADR-016-packaging-deployment-upgrade.md) §7 planned, and
[A-049](architecture-assumptions.md) — that a curated set can cover realistic
work without pip at runtime — is `UNVALIDATED` and now load-bearing sooner. That
is the bullet above being given up on purpose, not overlooked.

### 3d. The rest of the protocol surface

~~**OGC API Features**~~ ~~**Tiles**~~ ~~**Styles, Records, Processes,**~~ **EDR · WFS ·** ~~**WMTS**~~ **· WPS ·
SensorThings · OData · gRPC · MCP · STAC · PMTiles · 3D Tiles · Terrain-RGB ·
geocoding.**

> **OGC API Styles, Records and Processes struck 2026-10-06, with OGC API Maps beside them — owner decision.**
> The owner asked to finish the OGC faces (*"hadi ogc yi de bitirelim"*) and, offered the measured gaps alone or
> those and the four OGC APIs not yet served, took all four. They are in, each read-only or bounded to what the
> server already does: **Processes** at `/ogc/processes/v1` is the geometry service's operations
> ([ADR-174](adr/ADR-174-ogc-api-processes-over-the-geometry-service.md)); **Maps** at `/ogc/maps/v1` is WMS's layers
> drawn by WMS ([ADR-175](adr/ADR-175-ogc-api-maps-over-the-wms-renderer.md)) — it never had a line here, as TileJSON
> had none; **Styles** at `/ogc/styles/v1` is the styles the tile faces serve ([ADR-176](adr/ADR-176-ogc-api-styles.md));
> **Records** at `/ogc/records/v1` is the portal's items as a catalogue ([ADR-177](adr/ADR-177-ogc-api-records.md)).
> The same answer added **WCS 1.0.0** beside 2.0.1 ([ADR-173](adr/ADR-173-wcs-1-0-0-for-qgis.md), [Q-162](open-questions.md)).
> **WPS stays on this list**: Processes is its successor and is what was asked for. *Struck rather than deleted, so
> the change of mind stays visible.*

> **OGC API Tiles and WMTS struck 2026-09-29, with TileJSON beside them — owner decision,
> [ADR-097](adr/ADR-097-vector-tiles-through-ogc-api-tiles-tilejson-and-wmts.md).** The owner asked for the vector tiles to be served through the
> other standards, and named three: **OGC API Tiles** at `/ogc/tiles/v1`, **TileJSON** as the Web
> Mercator tileset's alternate, and **WMTS** at `/wmts` — each serving the tiles the VectorTileServer
> face serves, through the same tile path. They are in. TileJSON never had a line of its own here;
> it was the *MVT + TileJSON* of [protocol-surface.md](protocol-surface.md)'s tile row, and it is in
> with the other two. **PMTiles stays on this list, and not for the old reason**: the owner moved it
> to item 11 of the vector tile list, where it is built with offline packages (VTPK) as an
> *export* of tiles already cut, not as a served face — **and it was built so on the same day,
> [ADR-098](adr/ADR-098-vector-tiles-can-be-exported-as-a-package.md)**, which is why it stays on this list: an archive is written and downloaded, never served. *Struck rather than deleted, so the change of
> mind stays visible.* Unlike WFS on 2026-08-19 (ADR-039, which kept this list as it was), this is an
> amendment of the cut, because the owner asked for it to be one.

> **OGC API Features struck 2026-09-09: it is in v1, and this file said so in §2 and
> the opposite here.** §2's own row records the read surface as *already in* and the
> owner adding the write half on 2026-08-25 (Q-44), and the server serves
> `/ogc/features/v1` with [ADR-042](adr/ADR-042-ogc-api-features.md)'s five conditions
> all discharged. **This document is the authority** — [CLAUDE.md](../CLAUDE.md) §1 says
> *where any other document disagrees, v1-scope wins* — so a contradiction **inside** it
> is worse than a stale sentence in a document that loses: it could be quoted to support
> either answer, and the rule that settles disagreements has nothing to settle them
> against. *Corrected rather than deleted, so the change of mind stays visible.*
> [D-130](architecture-debt.md).

> **Amended 2026-08-19, and v1 does not change.** Owner decision: **WFS is the first surface built after v1** ([ADR-039](adr/ADR-039-wfs-is-the-first-surface-after-v1.md)), ahead of OGC API Features, which [Q-94](open-questions.md) had recommended for that place. **It is not moved into v1 and this section is not amended to include it.** The list above stands exactly as written; what is now known is the order things leave it in, and the first one is leaving while v1's own carried debts are open. That ordering is the owner's and is recorded in ADR-039 §1 rather than by editing the cut — because this document is the only one in the repository that ever subtracted anything, and *working outside v1* must not become *widening v1* by the same edit.

- **Q-79 is answered by omission**: SensorThings and 3D Tiles were swept in by
  pointing at a list, and they are out. The observation store and the 3D/terrain
  pipeline — the two engines `protocol-surface.md` said *"do not exist in any
  form"* — are not built.
- **Q-84 defers** with the geocoder, including the reference-data question. **Amended 2026-11-02 — owner decision on [Q-226](open-questions.md), [ADR-258](adr/ADR-258-an-optional-photon-adapter-behind-geocodeserver.md):** *geocoding* stays on the list above as an engine of ours — Q-84's locator over a customer's address data is still deferred — **and an optional GeocodeServer over a Photon the operator runs is in.** It is off unless `Graticula:Geocoding:PhotonUrl` is set, and then it answers `findAddressCandidates`, `suggest` and `reverseGeocode` at `Utilities/Geocode/GeocodeServer` from OpenStreetMap data. The baseline deployment — `graticula → PostgreSQL/PostGIS` — does not change: a server without the key has no route and no directory entry for it. *Added rather than rewritten, so the deferral and the change stay visible.* **Amended again 2026-12-08 — owner decision, [ADR-326](adr/ADR-326-a-point-address-locator-built-from-the-customers-own-layer.md):** Q-84's locator over the customer's own data is no longer deferred. A point layer of addresses becomes a `GeocodeServer` of ours, listed beside Photon in `helperServices.geocode`; the reference data is the customer's, as Q-84 recommended. Street-range interpolation stays out.
- ~~**Offline sync is out — [ADR-082](adr/ADR-082-offline-sync-is-not-in-v1.md), owner decision
  2026-09-23.** `createReplica`, `synchronizeReplica`, `unRegisterReplica` and `extractChanges`
  are not served, and every layer says `supportsDisconnectedEditing: false`. **Offline tiles are in since
  2026-09-29 — [ADR-098](adr/ADR-098-vector-tiles-can-be-exported-as-a-package.md), owner decision:** a vector tile service may offer
  `exportTiles` (off until its owner turns it on), and packages its tiles as a VTPK or a PMTiles archive.~~
  **Offline sync is in since 2026-11-10 — [ADR-288](adr/ADR-288-offline-sync-is-in.md), owner decision
  (*"Çevrimdışını açalım"*):** a sync-enabled hosted layer answers `createReplica`, `synchronizeReplica` and
  `unRegisterReplica` with a mobile geodatabase, for Field Maps' on-demand and preplanned offline areas and Pro's
  Download Map. Offline tiles stay as ADR-098 made them. **Not served until ADR-288's conditions say so** — the line
  above is struck because the decision changed, not because the routes exist yet.
  **Graticula's own forms collect offline since 2026-11-08 — [ADR-287](adr/ADR-287-a-form-is-an-xlsform-filled-online-or-off.md),
  owner decision:** a queue of new records, sent when the signal returns. The *Inbox* — downloaded records edited
  offline, with conflicts refused on the server — is decided by the same ADR and **not built yet**. That is Graticula's
  own client and server, beside the replica protocol above, not a use of it. *Added rather than rewritten.*
  **`extractChanges` is in since 2026-11-22 — [ADR-311](adr/ADR-311-extract-changes-on-hosted-layers-that-keep-history.md),
  owner decision (*"Hosted + webhook"*):** a hosted feature service with `ChangeTracking` on — turned on through
  `updateDefinition` or `createService` (and, since 2026-12-10, Studio's Settings › Feature layer, which sends `updateDefinition`), which starts each layer's history — answers `extractChanges` from that history,
  and a feature service webhook's payload carries ArcGIS's `changesUrl`. The struck line above named it among what was
  not served; it was the last of the four to stay out. *Added rather than rewritten.*
- **Q-86's §82 debt shrinks to the handful of things actually in v1.**

### 3e. Formats

Import narrows to what a PostGIS-backed product needs on day one. **File
Geodatabase stays in scope for migration** — it is the format an Esri estate's
data arrives in, ~~and A-038 established there is no managed .NET reader, so GDAL
stays in the job worker.~~

**Amended 2026-08-16.** The conclusion stands and its stated reason does not:
[A-038](architecture-assumptions.md) is `INVALIDATED` — a managed .NET File
Geodatabase reader demonstrably can exist, because a peer has one and declares no
GDAL dependency anywhere in its solution. So GDAL stays in the job worker **by
decision rather than by necessity**: writing our own reader is possible and is not
v1 work ([Q-108](open-questions.md)). The practical position is unchanged; what
changed is that it is now a cost trade with a recorded recommendation instead of a
constraint nobody could question.

**Surveyed 2026-08-18**, and the library question has an answer: GDAL's
`OpenFileGDB` driver, which carries **no proprietary dependency**, reads ArcGIS
9.x, and writes 10+ since GDAL 3.6 — with relationships, domains, curves and
raster layers. No public managed .NET reader was found; the two .NET routes that
exist depend on Esri's closed SDK or are commercial. Details and the two format
limits — **SDC and CDF compressed geodatabases cannot be read at all** — are in
[Q-108](open-questions.md).

~~**What is still missing is one sentence in the product**, not a decision: a
`.gdb.zip` uploaded today is sniffed as a ZIP, enters the shapefile path, and is
refused with *"no shapefile in this archive"*. The refusal is correct and the
sentence is wrong — nothing says *this format is not imported yet*.~~

**Built 2026-08-19.** A `.gdb.zip` is now recognised, kept, read by a separate
process, and published: one archive becomes **one service holding N layers**, which
is [ADR-038](adr/ADR-038-how-a-geodatabase-becomes-a-service.md) and the owner's
rule — *"servis ve katman ayrı şeyler. bir serviste n katman olabilir."* All three
of the owner's archives round-tripped into PostGIS the same day; the numbers, and
the two layers that were refused for reasons in the data, are in
[file-geodatabase-readers.md](research/file-geodatabase-readers.md) §8g. What is
**not** built is anything past import: no writing a geodatabase, no SDC or CDF
(unreadable by any open route), no schema-only publish of an empty feature class
(D-106), and the 2.5D geometries these archives are full of are stored as 2D with
the loss counted rather than carried (D-107).

---

## 4. The consequence that needs its own section: this inverts ADR-005

[ADR-005](adr/ADR-005-api-architecture.md) decided **OGC API Features 1+2+3 as
the native surface, with legacy protocols in a compatibility layer outside the
core domain.** ~~v1 ships **ArcGIS only**, with OGC API Features in v2.~~

**Amended 2026-09-09, and the inversion is smaller than this section said.** v1 ships
ArcGIS **and OGC API Features, read and write** — §2 carries both, the second added by
owner decision on 2026-08-25. What v1 does not ship is **Part 3**, the filtering half,
which is [ADR-005](adr/ADR-005-api-architecture.md) condition 1's subject and still
live. **Amended 2026-10-03: Part 3 ships at Basic CQL2 text** —
[ADR-165](adr/ADR-165-ogc-api-features-filters-in-basic-cql2.md), following the owner's *"Sonra da OGC tarafına
geç"* (confirmed by the owner 2026-10-03, [Q-161](open-questions.md)). So the inversion is of *primacy* rather than of presence: ADR-005 made OGC API
Features the native surface and ArcGIS the compatibility layer, and v1 builds both with
ArcGIS first. **ADR-005 stays `REOPENED`** — that has not changed and is not this
correction's to change.

**That is an inversion, not an amendment.** ADR-005 is `REOPENED`.

Three things follow, and the third is the uncomfortable one.

**It resolves review finding A10 by choosing it.** A10 observed that the
compatibility layer had become more capable than the product it wraps — by
accretion, in four places, without a decision. It is now the product surface **by
decision**, which is a defensible position and a much better one than drift.
§51's *outside the core domain* boundary must be amended to match, or deleted for
v1.

**It is consistent with why the product exists.** Q-49's answer is *the ArcGIS
Server exit path*. If that is the thesis, then speaking ArcGIS natively is the
thesis executed, not a compromise of it. `VERIFY`: implementing a publicly
documented REST API is ordinarily permissible, and this is the same clean-room
position the compatibility layer already held — making it primary changes
emphasis, not legality. CLAUDE.md §5 still forbids reproducing proprietary
source or undocumented internals.

**And it makes ADR-005's protocol-neutral internal interface speculative.** The
interface was justified by carrying many faces; §3.2a said six faces would be
*"the hardest available test"* of whether it is genuinely neutral. **v1 has one
face.** An abstraction exercised by a single implementation is not an abstraction
— ADR-005's own words, about a different subject. So either:

- build the ArcGIS surface directly and extract the interface when OGC arrives in
  v2, accepting a refactor; or
- build the interface now on faith, which is §82's *what concrete problem does
  this solve?* answered with *a problem we will have later*.

**Recommendation: the first.** Recorded as **Q-89** rather than decided here,
because it is ADR-005's to answer when it re-closes. **A-026 stops being
load-bearing** either way, since v1 no longer asks whether OGC API Features can
express §28.

---

## 5. What survives that people might expect to have gone

- **Registered sources.** Data may live in the customer's own PostGIS. So A-017
  (foreign, possibly read-only sources), schema drift detection (A-023), quiesce
  discipline (ADR-007 §5b) and the connection budget (Q-04) are all still real
  problems — for one dialect. **Q-08's per-layer lifecycle test survives intact.**
- **Editing.** `applyEdits`, attachments and related records are in (ADR-013), so
  A-027's concurrency-against-unseen-writes remains load-bearing.
- **The datastore is still mandatory** (Q-69), so PostgreSQL is still a hard
  dependency (Q-70).
- **GDAL** stays in the job worker for File Geodatabase import (A-038, A-016).

## 6. What this scope does *not* fix

Cutting scope does not discharge the review's findings about v1 itself. Still
open and still owed:

| | |
|---|---|
| **O1, O2** | ADR-016's version handshake contradicts its own rollback, and backup has no design. Both apply to a PostGIS-only product exactly as written |
| **O4, O5, O6, O7** | Break-glass gated on attacker-inducible state; no data-plane rate limiting; revocation cached in pinned service contexts; the secret-encryption key missing from the state inventory. All in v1 |
| **A11, A-042** | GeometryServer is in, so the caps it names and never numbers are on the critical path |
| **A1, P7** | ADR-001's status honesty is unaffected by scope |
| **A2, A5, A6, P11, P14** | The propagation debt. Cutting scope does not un-stale a document |
| **P4** | Dissolving Q-49's criterion removed the validation path for A-003 and five others — **and that half is still true and still owed.** ~~A-003 is the load-bearing assumption under ADR-007, and ADR-007 is in v1~~ — **corrected 2026-08-24: A-003 was downgraded to informational on 2026-08-15**, when [ADR-029](adr/ADR-029-affinity-routing-is-not-the-default.md) took affinity routing out of the default. It holds nothing up, so a missing validation route for it costs nothing today and costs everything the day affinity is reconsidered. **What the dissolution really left exposed is the other five**, which this row names and does not list |

## 7. Why this is the right shape

Not because it is smaller. Because it is **one database, one API family, one
tenant model**, and every remaining hard problem is a problem we can actually
measure on a machine we have. The three-round tile benchmark already ran against
this exact configuration.

The reviewers' verdict on the previous scope was that it was unachievable and
that no document said who would build it. That objection does not disappear here
— it becomes answerable.
