# ADR-288 — Offline sync is in: a hosted layer can be taken offline by Field Maps and Pro, and its edits come back

| | |
|---|---|
| **Status** | ~~`REQUIRES PROTOTYPE`~~ `ACCEPTED` — 2026-11-22, when the owner started group 1 of the Enterprise 12.2 plan (*"Başla"*, [enterprise-12-2-gap.md](../research/enterprise-12-2-gap.md) band 2). The prototype this status asked for was run: all seven conditions in §12 are discharged, each on a device or by reading the tree, and the server side has been on main since v1.0.516. What is left is debt rather than prototype, and each item has its own row: ~~the race in [D-401](../architecture-debt.md)~~ (repaid the same day), Pro's basemap export in D-425, and the attachment residue in D-420, D-421 and D-423. |
| **Confidence** | ~~`MEDIUM` that the format can be written (§4: ArcGIS Pro reads and edits a file written without Esri's library) · `LOW` on what Field Maps uploads, which nobody here has seen yet~~ `HIGH` that the format is written and read correctly for the clients measured — Field Maps 26.2.2 on Android (on-demand and preplanned areas, attachments both ways, conflicts) and ArcGIS Pro 3.7 (Download Map and Sync), §12 · `MEDIUM` beyond them: a format derived by observation can change under a client version nobody has run here |
| **Decided** | 2026-11-10, **by owner decision**, in four answers the same evening. Asked whether Field Maps support was partial and told the offline gap was ADR-082's, the owner said *"Çevrimdışını açalım"* ("let's open offline"). Asked how the mobile geodatabase — a format Esri does not publish — should be come by, the owner chose *"Gözleyerek türet"* ("derive it by observing") from three options (§2). Asked what the first version covers, the owner chose **on-demand offline areas and preplanned map areas both** — *"Bir de hazır harita alanları"*. Asked nothing, the owner then widened the test ground: *"test verisi açacaksak [an organization's production portal]'u da kullanabilirsin. sorun yok"*. **Everything in §5 not traced to one of those four sentences is `INFERRED`**, listed in §11 and asked as [Q-233](../open-questions.md). |
| **Supersedes** | [ADR-082](ADR-082-offline-sync-is-not-in-v1.md) — *offline sync is not in v1* |
| **Superseded by** | — |

> Status values: `DRAFT`, `REQUIRES PROTOTYPE`, `REQUIRES BENCHMARK`,
> `ACCEPTED`, `ACCEPTED WITH CONDITIONS`, `REJECTED`, `DEFERRED`, `REOPENED`.
> Confidence: `HIGH`, `MEDIUM`, `LOW`.

> **Built on 2026-11-22 by [ADR-311](ADR-311-extract-changes-on-hosted-layers-that-keep-history.md), owner decision
> (*"Hosted + webhook"*).** This decision said nothing about `extractChanges`. ADR-311 serves it on hosted services with
> `ChangeTracking` on, from this ADR's machinery — the difference of §5.4 (`ChangesAsync`, now split so the two moments'
> rows can be read), the replica filters, the attachment record of ADR-290 and the replica jobs — and stands on D-401's
> race exactly as a download does (ADR-311 §5.9). Nothing in this ADR's protocol changes.

---

## 1. Context

ADR-082 kept offline sync out of v1 on two grounds: it is weeks of work, and *"none of it can be tested without the
clients on a device, which this project does not have today"*. Both of its revisit triggers have since fired. A device
exists — Field Maps 26.2 on an Android emulator signs in, collects and works tasks against this server (ADR-077
condition 5, ADR-286) — and the owner has asked for it.

ArcGIS takes a feature service offline through `createReplica`, `synchronizeReplica` and `unRegisterReplica` on the
service. Field Maps' *offline areas*, both the ones a worker draws on the phone and the *preplanned* ones an owner
defines on the map, and Pro's *Download Map*, are all built on them, and all of them ask for `dataFormat=sqlite`: a
**mobile geodatabase**, a SQLite file whose tables, item definitions and geometry encoding Esri does not document.

That last fact is why this ADR exists rather than a list of routes. A server cannot answer `createReplica` for these
clients without writing that file, and cannot accept their edits without reading what they send back.

## 2. Alternatives considered

The owner was asked how the format should be come by, with the finding that Esri publishes only the REST side.

### Alternative A — Derive the format by observation, and disclose it (chosen by the owner)

**Argument for.** It is the only way the clients the owner named work. The project already does it on the same terms:
ADR-286 learned Field Maps' task configuration from public files and wrote the derivation down, ADR-030 reads a
reference implementation under logged conditions. The observation here uses data this project made — geometries it
chose, written by ArcGIS Pro; a service it created, replicated by ArcGIS Server — so nobody else's content is read.

**Argument against.** It is an undocumented format, written by a server that is not Esri's. A change on Esri's side can
break it without notice, and it is this server, not the client, that would have to follow. §5 of CLAUDE.md forbids
*reproducing* undocumented internals, and a writer of this format reproduces a file layout.

### Alternative B — Serve only `dataFormat=json`

**Argument for.** JSON replicas are documented. Nothing undocumented is written. The ArcGIS API for Python and scripts
could use them.

**Argument against.** Field Maps and Pro do not ask for JSON. The owner's question was about Field Maps, and this answers
a different one.

### Alternative C — Research first, decide later

**Argument for.** Measure how much of the format can be reached from public sources before committing.

**Argument against.** The answer, measured the same evening, is *the varint family and nothing else* (research note §0),
so the decision would have come back to A.

## 3. Counterarguments to the preferred option

**"Reproduce" is the line, and this crosses it.** The strongest case against is CLAUDE.md §5 itself. The answer is the
one ADR-030 drew: the line is copying Esri's code or content, not knowing a file layout a client requires. No Esri
binary is linked or called by the server; no Esri-produced file is shipped; the statements that create the tables are
written here; the test vectors are this project's geometries. The derivation is in the open
([research/mobile-geodatabase-format.md](../research/mobile-geodatabase-format.md) §0) so that a reader can judge the
line for themselves. It is still the most exposed thing this server does, and §9 says what reopens it.

**It is the least tested surface in the server.** ADR-082 said so, and it is still true: no automated test here can run
Field Maps. Condition 1 makes the device measurement the gate, not the unit tests.

**Preplanned map areas double it.** They need map area items, packaging jobs and a registration path that on-demand
areas do not (§5.6), and the owner chose them anyway. The order in §5.7 puts them after the on-demand path works,
because they reuse every part of it.

## 4. Evidence

| Claim | Evidence | Source |
|---|---|---|
| Field Maps and Pro ask for `dataFormat=sqlite`; JSON is the other format | Esri REST API, *Create Replica*, *Synchronize Replica*, *Using sync* — "Runtime clients are designed to work where the data format is set to SQLite" | developers.arcgis.com (public), read 2026-11-10 |
| The geometry encoding is known exactly | 50 of 50 blobs — 47 written by ArcGIS Pro from input chosen here, 3 by ArcGIS Server 12.1 — decoded and re-encoded byte for byte by a disposable encoder | [research note](../research/mobile-geodatabase-format.md) §2 |
| A file written without Esri's library is read and edited by ArcGIS | Two captured files rebuilt with plain SQLite (Esri-module virtual tables written as schema rows, every geometry re-encoded); Pro listed every table, read every geometry, then inserted, updated and deleted, archiving included | research note §6 |
| A registered replica is archiving, the same shape ADR-078 keeps | `gdb_from_date`/`gdb_to_date` on every table; update closes and reopens; delete closes | research note §4; [ADR-078](ADR-078-a-hosted-layer-can-keep-its-history.md) §5.2 |
| A download delta is three kinds of row table under one change record | Two `synchronizeReplica` downloads after a server insert, update, delete and attachment | research note §5 |
| What Field Maps uploads | **Not measured.** It arrives at this server once `createReplica` is answered | — condition 1 |
| Enterprise hosted services refuse `perReplica` | *"Enterprise hosted feature services do not support replicas of type 'perReplica'"* — the service's own answer | The organization's production portal, 2026-11-10 |

## 5. Decision

1. **Offline sync is in** (owner). [ADR-082](ADR-082-offline-sync-is-not-in-v1.md) is superseded and v1-scope §3d is
   amended. A hosted feature service can be sync-enabled; one that is says `Sync` in its capabilities,
   `syncEnabled: true`, `syncCapabilities`, and `supportsDisconnectedEditing: true` on its layers.
2. **The mobile geodatabase is written by this server, from a derivation disclosed in the research note** (owner). The
   server never links, loads or calls Esri's library.
3. **Sync turns on the layer's history** *(INFERRED — §11.1)*. `createReplica` needs *what changed since generation G*,
   and [ADR-078](ADR-078-a-hosted-layer-can-keep-its-history.md)'s `<table>__history` answers it; ArcGIS turns on
   archiving when sync is enabled for the same reason. A server generation is epoch milliseconds, as ArcGIS's are.
4. **The first version answers** `createReplica` (`syncModel=perLayer` and `none`, `dataFormat=sqlite`, sync and async),
   `synchronizeReplica` (upload, download, bidirectional; `editsUploadID` from the service's uploads), `unRegisterReplica`,
   `replicas` and `replicas/{id}`. `perReplica` is refused as Enterprise refuses it. ~~`dataFormat=json` is a later step
   *(INFERRED — §11.2)*.~~ **`dataFormat=json` is built, in full** (owner, 2026-11-12, §11a): `createReplica` answers ArcGIS's
   JSON replica — `replicaName`, `replicaID`, `targetType`, `transportType`, `responseType`, `syncModel`,
   `layerServerGens` and `layers` of `features` (geometry and attributes as a query answers them, in the layer's
   reference, Z and M kept, dates epoch milliseconds) and `attachments` — sync and async, `none` and `perLayer`, with and
   without `returnAttachments`; a `perLayer` one is registered by the same call a mobile geodatabase is, so
   `synchronizeReplica`, `replicas` and `unRegisterReplica` see no difference. **Two choices, both `INFERRED`:**
   an attachment's `url` is the layer's own attachment route (`…/FeatureServer/{layer}/{object id}/attachments/{id}`),
   which serves the bytes to whoever may read the layer, where ArcGIS writes the bytes into its job directory; and
   `transportType=esriTransportTypeEmbedded` answers the JSON in the response when the request is not `async` and is
   refused by name when it is. `synchronizeReplica` with `dataFormat=json` is a download of `edits` per layer
   (`features {adds, updates, deleteIds}`, and `attachments {adds, updates, deleteIds}` since 2026-11-15 — [ADR-290](ADR-290-attachments-keep-their-globalid-and-their-changes-are-recorded.md) §12.6, [D-426](../architecture-debt.md); **in the mobile geodatabase download they do, since 2026-11-13: [ADR-290](ADR-290-attachments-keep-their-globalid-and-their-changes-are-recorded.md) — attachment inserts, updates and deletes read from the database's own record of changes, and an attachment keeps the GlobalID a device gave it**); `deleteIds` are object ids (`INFERRED`). An upload as JSON
   (`edits`, the public reference's shape) is applied **since 2026-11-15** by the path a geodatabase upload takes, under §5.5's rule
   (ADR-290 §12.6, [D-426](../architecture-debt.md)); `editsUploadFormat=json` for an uploaded *file* is still refused by name.
5. **Conflicts: the last edit to reach the server wins**, per row, as ArcGIS's hosted services resolve them
   *(INFERRED — §11.3)*. A row deleted on the server and edited offline stays deleted.
6. **Preplanned map areas** (owner) — map area items related to the web map, packaged on the server as registered
   geodatabases and tile packages (the VTPK of ADR-098), downloaded by Field Maps and registered on first sync. Their
   exact REST shape is not yet measured and is condition 3.
7. **Order.** (a) the writer, tested against Pro; (b) `createReplica`/`unRegisterReplica` and the sync-enabled
   documents; (c) Field Maps on-demand download on the emulator — **condition 1 begins here**; (d) `synchronizeReplica`
   download, then upload, read from what Field Maps sends; (e) attachments both ways; (f) Pro *Download Map* and *Sync*;
   (g) preplanned areas; (h) Studio: *Enable sync* on a layer's settings, the replicas list, unregister.
8. **Hosted layers only** *(INFERRED — §11.4)*, as ADR-078's history is. A registered or file-based layer says
   `syncEnabled: false`.
9. **True curves and layers with more than one geometry column are refused** at `createReplica`, with a reason, until
   a sample says how they are written.

> **2026-11-10 — the server side of step (b) and (d) is built, on branch `offline-sync-server`; no condition is met by
> it, all of them need a device.** The routes are in `src/Graticula.Host/OfflineReplicaEndpoints.cs`: `createReplica`,
> `synchronizeReplica`, `unRegisterReplica`, `replicas`, `replicas/{id}`, `jobs/{id}` (the status URL) and
> `replicafiles/{id}` (the result, to its requester only), under every FeatureServer prefix; the writer is resolved from
> DI and a server without one answers 501 by name. Sync is switched by `POST /admin/services/{name}/sync` and by
> `updateDefinition`'s `syncEnabled` (or `Sync` in its capabilities); enabling turns on each layer's history, disabling
> unregisters the replicas, and turning a layer's history off turns its service's sync off (§11.1). Migration 138 adds
> `service.sync_enabled` and the `replica` registry (`PostgresOfflineSyncStore`). The documents say `syncEnabled`,
> `syncCapabilities` and `Sync` through `Graticula.Api.ArcGis/Offline/SyncDocument.cs`. A registered copy is the layer
> as it was at its generation (`historicMoment`); a download is the layer at the old and the new generation compared;
> an upload goes through the service's own `applyEdits` with `useGlobalIds=true`, the last edit winning and a server
> delete standing (§5.5). §5.9's refusal of true curves and of several geometry columns is **not** built: nothing here
> can detect a curve yet. What is left owing is ~~D-399 (attachment changes are not downloaded)~~ (built 2026-11-13, [ADR-290](ADR-290-attachments-keep-their-globalid-and-their-changes-are-recorded.md); its device measurement is owing), D-400 (replica jobs
> live in one process) and D-401 (a generation is a moment; an upload-only sync is echoed).

## 6. Consequences

**Positive.** The first question a field organisation asks has a yes. Field Maps' offline areas, preplanned areas and
Pro's Download Map can work against a Graticula server, and README's *No offline editing* limit can go when condition 1
is met.

**Negative.**

- An undocumented format is now this server's to keep up with. A Field Maps or Pro release can change what it accepts.
  §9's first trigger watches for it.
- History becomes mandatory for a sync-enabled layer, with ADR-078's write cost (measured there) on every edit.
- A new dependency: the writer needs SQLite with R*Tree, and nothing in the solution has it managed today
  *(INFERRED — §11.5)*.
- Replicas are durable state: a device that never syncs again leaves a registration and holds history back from
  being trimmed.

**Ports created.** The geometry blob is pure code and lives in the ArcGIS adapter (`Graticula.Api.ArcGis`,
`Offline/MobileGeodatabaseGeometry`), which keeps its rule of no package references. The file — tables, items,
rows — is written and read behind `IMobileGeodatabaseWriter` / `IMobileGeodatabaseReader`, declared in the adapter and
implemented in a new project, `Graticula.Offline.Sqlite`, the only one that references the SQLite library; no SQLite
type appears in a Tier 1 signature.

**State.** A replica registry in the catalogue (id, GUID, name, owner, layers and their server generations, created
and last synced), and the history tables of ADR-078. Migration number at implementation.

## 7. Assumptions this decision rests on

| ID | Assumption | Status |
|---|---|---|
| — | Field Maps accepts a mobile geodatabase written by a server other than ArcGIS's, as Pro does | **Unvalidated** — condition 1 |
| — | What Field Maps uploads has the delta shape of §5 of the research note | **Unvalidated** — condition 2 |

## 8. Dependencies

**Depends on:** [ADR-078](ADR-078-a-hosted-layer-can-keep-its-history.md) (history), [ADR-098](ADR-098-vector-tiles-can-be-exported-as-a-package.md)
(offline basemaps), [ADR-077](ADR-077-z-and-m-ride-beside-x-and-y.md) (Z and M), [ADR-286](ADR-286-field-maps-tasks-are-turned-on-in-studio.md)
(Field Maps on a device), [ADR-030](ADR-030-reading-the-reference-implementation.md) (disclosure).

**Depended on by:** —

## 9. Revisit triggers

- A Field Maps or Pro release refuses a file this server writes that the previous release accepted.
- Esri publishes the mobile geodatabase format — then the citation moves to it and §2A's argument against goes.
- The replica registry holds a replica unsynced for longer than the history it needs is kept.

## 10. Dissent

None recorded. ADR-082's reviewer called offline *"the first question a field organisation asks"*; this is the answer.

## 11. INFERRED — asked as [Q-233](../open-questions.md), answered 2026-11-10

> **Answered by the owner the same night:** items 1–5 *"Beşini de onaylıyorum"* (all five confirmed); a web map's `Offline`
> following its services *"Otomatik kalsın"* (confirmed); and the device's upload, parsed in-process by native SQLite,
> *"Ayrı sürece taşı"* — moved behind the reader process before this reaches main (condition 7, D-402).

1. **Sync turns history on, and turning history off unregisters the layer's replicas** (§5.3).
2. **`perLayer` and `none` first; `dataFormat=json` later** (§5.4).
3. **Last edit wins, per row**; a server delete beats an offline edit (§5.5).
4. **Hosted layers only** (§5.8).
5. **SQLite through `Microsoft.Data.Sqlite` with the `e_sqlite3` bundle** (MIT and Apache-2.0, public-domain SQLite
   with R*Tree), confined to a new `Graticula.Offline.Sqlite` by an architecture test as DuckDB is to its provider —
   rather than GDAL's SQLite in the reader process, which would put a writer behind a process built to read untrusted
   input. `Graticula.Api.ArcGis` keeps its rule of no package references.

### 11a. INFERRED — preplanned map areas, decided the night of 2026-11-12 while the owner slept; asked as [Q-234](../open-questions.md)

> **Answered by the owner the next morning:** *"Beşini de onaylıyorum"* — all five confirmed (Q-234).
>
> **Two changed by the owner the same morning, after the device test** (research note §5a, *measured 2026-11-12*):
> - **Item 2 is reversed: an area also packages its basemap.** Field Maps failed the whole download of a map with a
>   basemap and no tile package for it. Asked with that evidence, the owner chose *"Altlık paketi de üretilsin"*: a
>   map's vector tile basemap is packaged as a VTPK with the existing exporter (ADR-098) and related to the area by
>   `Area2Package`.
> - **§5.4's "`dataFormat=json` later" is brought forward, in full.** After downloading a package, Field Maps registers
>   it with `createReplica` and `dataFormat=json`. Offered a registration-only JSON replica or the whole JSON format,
>   the owner chose *"Tam JSON replika"*: `createReplica` answers `dataFormat=json` with data, as ArcGIS does.

What an Enterprise portal does was read in the research note (§5a): a `Map Area` item is related to its web map by
`Map2Area`, and to one `SQLite Geodatabase` package per feature service by `Area2Package`. Each package is a replica
registered when the area is packaged, and the item's `properties` describe it. The decisions below are how Graticula
serves the same shape. None was stated by the owner.

1. **An area is made by one Graticula route, not by the packaging service.** The map's owner, or an administrator,
   sends `POST /admin/maps/{id}/areas` with a title and an extent. That one call creates the area and packages it,
   which ArcGIS splits into `CreateMapArea` and `SetupMapArea`. An `OfflinePackaging` GP service that ArcGIS Pro and
   Map Viewer can call is later work, recorded as a debt. Studio gets a control for the route in the same piece of work.
2. ~~**Feature services only, no basemap package, in the first version.** Field Maps takes an area without a basemap.
   A vector tile package from the existing exporter (ADR-098) is later work, recorded as a debt.~~ **Reversed
   2026-11-12 by the owner** (see above): the basemap is packaged too.
3. **One registered `perLayer` replica per package, owned by the area's creator, written once.** Every device that
   downloads the package shares it, as on Enterprise. *Refresh* is a route that writes a new package and unregisters
   the old replica. A scheduled refresh (`packageRefreshSchedule`) is not built.
4. **An area and its packages are items of their own** in the `item` table, with kinds `map area` and
   `map area package`. A package's file is kept on disk beside the scene packages (ADR-274), not in the database. The
   items take the map's sharing, and deleting the map deletes its areas, their packages and their replicas.
5. **Item `properties` are emitted for these two kinds only**, in the shape §5a read. No general `properties` store is
   added.
6. **How the basemap is packaged** *(built the same day; the choices below are `INFERRED`, none stated by the owner)*.
   Each vector tile service of this server that the web map's `baseMap` names (`baseMapLayers` and `referenceLayers`, by
   `layerType` `VectorTileLayer` or a `/VectorTileServer` address on this host) and that the caller may read and
   export is written as a VTPK of the area's extent, by the exporter's walk and package writer (ADR-098), in the
   request that makes the area; levels are the ones an ArcGIS client's `exportTiles` keeps — those the service has, down
   to the deepest that fits the service's tile cap. It is a row of `map_area_package` (migration 140: `replica_id`
   nullable, `format` of `sqlite` or `vtpk`), an item of type `Vector Tile Package` with type keywords `MapAreaPackage`,
   `Package`, `ReferenceURL#<the layer's address as the map states it>`, `Vector Tile Package` and `vtpk` (the last two are
   what this server's own VTPK carries; Enterprise's keywords for a *vector* map-area tile package were not read, only a
   raster `Tile Package`'s, §5a), related by `Area2Package`, whose `/data` is the file. Any other basemap layer — an
   OpenStreetMap layer, an Esri tiled service, a vector tile service on another host, a service the caller may not read or
   export — is named under `skipped` in the area's answer and has no item, because an item that pretended would be found
   out on the device. A package that is ours and fails to write fails the whole area, as a feature package's failure
   does. Refresh and delete treat it as any other package; refresh rewrites the packages the area has.

7. **Putting packages away, and what restoring brings back** *(2026-11-15, D-407; `INFERRED`, none stated by the owner)*.
   A package's file and replica are put away wherever its row goes: with a map (`DeleteWebMapAsync`), with a service
   (`RecycleBinService.RecycleServiceAsync`, which also covers a member's delete-owned removal), with a member's maps
   (`RemoveMemberAsync`), and when a service's sync is turned off, where the package items stay (a device may hold one)
   and the files and replicas go. An orphan sweep (`MapAreaPackageFileSweep`) removes a day-old file no row names, and
   `Backups` copies the folder. **Restoring from the recycle bin marks, it does not rebuild:** the areas of a restored map or
   service take the status `needs refresh`, their packages answer that the file is no longer held, and refreshing writes
   them. Rebuilding on restore would need a caller to own the new replicas and to be able to read every service the map
   names, and a restore that failed halfway for either reason must not undo the restore. The word `needs refresh` is ours;
   the portal item presents it as `failed`, the nearest of the three words an Enterprise portal uses (research note §5a.1).

8. **A basemap's package is an export job, and the tolerant `layerQueries` is kept** *(2026-11-15, D-427; `INFERRED`, none stated
   by the owner)*. Item 6's "in the request that makes the area" is superseded: the VTPK is written by the export job machinery
   (ADR-098), not beside it. The area's request starts the job and returns with the package `processing`; the job's last step
   moves the file into `map-area-package-files/` and completes the package, so the file leaves the export directory (where it
   would expire in a day) and the package row counts against the export budget in its place. A package says `processing`,
   `failed` or `complete` (on the package's own `items/{id}/status` as `processing`, `failed`, `completed`, the portal's
   words, and as the area's `properties.status`); a package without a file answers `/data` with 404 and says why; a refresh
   serves the old file until the new one is written. **Unmeasured:** what an Enterprise portal answers at `/data` for a
   package still being written, and whether it shows an area as `processing` while a package is. The JSON path's reading of
   `layerQueries` accepts what the public reference describes and the shape of a registration-only request
   (`queryOption: none`, `layers` named only there). That tolerance is **kept on purpose** for clients that send it, not owed
   as debt: Field Maps' own registration is `registerExistingData` and is built (item 3 above).

9. **A scheduled refresh, the tile scale, and the shape of a Map Area item** *(2026-11-15, D-405 and D-408; `INFERRED` where marked)*.
   An area stores ArcGIS's own properties (migration 143) and is refreshed by `MapAreaRefreshScheduler` once a run of its Quartz
   cron has passed since its packages were last written. The server has no scheduler library; its scheduled work is a hosted
   service that looks once a minute under a once-per-site lock, and this is the same, with `QuartzCron` reading the expressions.
   **INFERRED:** the refresh runs as the area's creator with the capabilities they have at that moment (a creator who is gone or
   disabled stops it, with a log line), from the address the area was last reached at; only a weekly schedule (one day a week at
   one time) is accepted, because it is the only shape of `mapAreaRefreshParams` that was read; `scheduledUpdatesEnabled`
   defaults to on when a schedule is sent; a refresh also adds packages for feature layers and a vector tile basemap the map
   gained; `mapAreaTileScale` bounds the VTPK's levels. The Map Area item follows the structure read on an Enterprise 12.1
   portal (research note §5a.1): empty `extent`, `properties` of `extent`, `packageRefreshSchedule` and `status`, the words
   `complete`, `processing` and `failed`, and `/data` as the `mapAreas` object. **The documents a package carries are built
   without a request** (`PackagingCaller`), but the helpers that build them still take an `HttpContext`, which a background run
   supplies as a carrier of its services, caller and address; that is not a request and was chosen over changing a dozen helpers
   every endpoint shares.

10. **The offline packaging service** *(2026-11-15, D-404; the shape is read, the content of the values is `INFERRED`)*.
   `Utilities/OfflinePackaging/GPServer` serves the three tasks research note §5a measured on an Enterprise 12.1 portal.
   **The public REST reference does not document them.** Fetched with WebFetch on 2026-11-15, all answering *Page not found*:
   `https://developers.arcgis.com/rest/services-reference/enterprise/create-map-area/`, `…/create-map-area.htm`,
   `…/setup-map-area.htm`, `…/refresh-map-area-package.htm`, `…/offline-packaging-service/`, `…/offline-packaging-service.htm`,
   `…/offline-packaging.htm`, `…/offline-packaging/`, `…/utility-services.htm` and `…/gp-service/`'s navigation, which
   names no packaging page. **The tasks' descriptions were then read, read-only, on an Enterprise 12.1 portal, and this service
   answers in exactly that shape** (*read 2026-11-15 on an Enterprise 12.1 portal*): every task is
   `esriExecutionTypeAsynchronous` and every parameter a `GPString`; `CreateMapArea` takes `mapItemId` (required) and
   `bookmark`, `extent`, `areaType` (choices `BOOKMARK`, `ENVELOPE`, `POLYGON`, default `BOOKMARK`), `area` and `outputName`
   (optional), and answers the derived `mapAreaItemId`; `SetupMapArea` takes `mapAreaItemId` (required) and `mapLayersToIgnore`,
   `tileServices` and `featureServices` (optional), and answers the derived `packages`; `RefreshMapAreaPackage` takes
   `packages` (required) and answers the derived `result`; and `helperServices.packaging` in `portals/self` is `{url}` only.
   **What each value holds was not read and stays `INFERRED`:** `extent` as an envelope `{xmin, ymin, xmax, ymax,
   spatialReference}`; `area` as a polygon `{rings, spatialReference}` whose bounds are taken (or an envelope); `bookmark` as the
   name of one of the web map document's `bookmarks`, whose `extent` the public Web Map specification describes; `areaType`
   inferred from what was sent when it is empty; `outputName` as the area's title (the bookmark's name, or "Map area", when
   empty); `packages` as the JSON `SetupMapArea` answers, or an array of package item ids, or one id. `mapLayersToIgnore`,
   `tileServices` and `featureServices` are accepted and **not used**: this server packages every sync-enabled feature service
   of the map and every vector tile basemap of its own, and does not choose among them. **Mapped onto the Graticula route's
   code with one difference ArcGIS makes and this server does not:** ArcGIS splits making an area from packaging it; here an
   area is never without packages, so `CreateMapArea` makes and packages, and `SetupMapArea` writes what is missing and
   refreshes the rest (`MapAreaPackaging.RefreshAsync`); a package alone has no refresh, so `RefreshMapAreaPackage` refreshes the area
   its packages belong to. The task takes no schedule or scale: those are set on the area afterwards (`PUT .../settings`).
   The tasks run before `submitJob` answers, as the print service does; the caller is the map's owner or an administrator.

11. **A generation waits only for its own layers' writers, and for young ones elsewhere** *(2026-12-11, [D-498](../architecture-debt.md); `INFERRED`, none stated by the owner)*.
   D-401 closed a generation at the oldest transaction still writing **anywhere in the database**, so an hour-long import
   into another table, or a session left idle in a transaction, widened every replica's next window back to its start.
   Now, for each layer of the replica (and for `extractChanges`, which closes its *now* the same way), a transaction
   counts when it holds a lock stronger than `AccessShareLock` on the layer's table or its history (`pg_locks`, written
   or not), or when it has written anywhere and began less than **a minute** ago — it may still reach the layer, and its
   rows would be stamped with its start (`PostGisFeatureHistory.OldestOpenWriteSql`, `OfflineReplicaEndpoints.OtherWritersFor`).
   This server's own edits across several layers take `ROW EXCLUSIVE` on every table they will write as their first
   statement (`LayerConnections.LockEveryTableAsync`), so each of those layers counts them from their start.
   **INFERRED:** the minute, and that it is a constant rather than a setting. **What it gives up, said rather than
   hidden:** a transaction from outside this server that writes elsewhere for longer than a minute and only then writes
   a replica's layer stamps rows before a generation already handed out, and no window carries them — the same kind of
   gap D-401 always left for a transaction of another role, which `pg_stat_activity` does not show. Measured on the
   local PostgreSQL 16 (26 sessions, 60 locks): the scoped query runs in 0.66 ms against the old one's 0.92 ms.
   `Only_this_layers_writers_and_young_ones_elsewhere_close_its_generation`,
   `A_transaction_across_layers_closes_each_of_their_generations_from_its_first_statement`.

## 12. Conditions

1. **Field Maps takes an on-demand offline area of a Graticula map on the emulator**, collects offline with the network
   off, and syncs it back: rows, Z, attachments, and a server-side edit made meanwhile arriving on the phone. **PARTLY DISCHARGED 2026-11-10**, on dev.graticula.com with Field Maps 26.2.2 on the Android emulator, as the
   probe member: *Add offline area* offered, the area downloaded (`createReplica` → `jobs/{id}` → `replicafiles/{id}`,
   415 kB, three PointZ rows), a point collected with the network off, then *Sync now*: `uploads/upload` →
   `synchronizeReplica` → `jobs` → `replicafiles`. The offline point reached the server with its GlobalID and position, and
   a point added on the server meanwhile appeared on the phone with its attributes. **Measured the same afternoon:** a basemap — a Graticula vector tile service, exported to a 7.8 MB VTPK once D-403 was
   repaired — and a photo taken offline, which reached the server as `Photo 1.jpg` (45 KB, `image/jpeg`) on the collected
   row. **Open:** ~~an attachment added on the server after the area was taken does not reach the phone (D-399)~~ — built 2026-11-13 (ADR-290: attachment inserts, updates and deletes in the download, and a GlobalID the device gave kept); **not yet seen on the emulator** (ADR-290 §12.1) — **seen 2026-11-13**, ADR-290 §12.1 (a)–(e): added, replaced and deleted on the server and on the phone, both ways. **DISCHARGED 2026-11-15** on that evidence: rows, Z, attachments both ways and a server edit reaching the phone have each been seen on the device; what is left of attachments is ADR-290's and D-423, not this condition; the offline point's Z arrived as 5 because it was collected before the emulator was given an
   altitude; points collected after `geo fix … 15` arrived with Z 15. Two things had to
   change for Field Maps to offer the area at all: the listing it reads carried no `Offline` (D-392, closed), and a map
   item said no `itemControl`; with both, the option appeared after a fresh sign-in.
2. **What Field Maps uploads is recorded** in the research note, from the file it sent, before the upload reader is
   written against it. **DISCHARGED 2026-11-10**: research note §5b, from an upload Field Maps 26.2.2 sent after an offline
   insert, update and delete; the reader written against the download's shape read it, and all three were applied.
3. **Preplanned map areas** are measured on an Enterprise portal (their items, relationships and packaging), then
   served and downloaded by Field Maps. **DISCHARGED 2026-11-12**, end to end on the device (last paragraph). *Measured:* research note §5a — the items, the
   relationships, the replica behind a package and the properties that describe it, read on one Enterprise portal.
   *Built* (§11a, branch `offline-preplanned`, migration 139): `POST /admin/maps/{id}/areas` writes an area and one registered
   `perLayer` replica per sync-enabled feature service of the map, inside the area, as items of type `Map Area` and
   `SQLite Geodatabase` with the type keywords and `properties` §5a read; `relatedItems` answers `Map2Area` and `Area2Package`
   both ways; a package's `/data` streams its file with ranges; refresh and delete put the old replica and file away; the
   items are seen exactly when the map is. **Not yet measured: that Field Maps lists such an area, downloads its package and
   syncs it on a device** — nothing in this repository has watched it do so, and what the packaging service's own items hold
   beyond §5a (the Map Area's `/data`, the `status` words, the extent's shape in `properties`) is `INFERRED` where it is not
   in the note ([D-408](../architecture-debt.md)). The packaging GP service, a basemap package, a scheduled refresh, and a
   member other than the packager syncing a shared package are [D-404 to D-407](../architecture-debt.md).
   **Built the same day on the same branch after the device test (migration 140):** the two things that test found missing.
   A map's basemap that is a vector tile service of this server is packaged with the area as a VTPK (the levels
   `exportTiles`' ArcGIS-origin export keeps), an item of type `Vector Tile Package` related by `Area2Package`; a basemap
   layer that is not ours is named under `skipped` and has no item. And `createReplica` answers `dataFormat=json`
   (§5.4), which is what Field Maps registers a downloaded package with. **Still not measured on the device:** that Field
   Maps then completes the download of an area with both. **Registration read 2026-11-12:** Field Maps registers a
   downloaded package with `createReplica` carrying only `replicaOptions={"registerExistingData":{"refReplicaId":…}}`
   (research note §5a). The server now registers a new `perLayer` replica of the *caller's* with the reference replica's
   layers and generations, and no data is written, which also lifts [D-406](../architecture-debt.md): each device syncs
   its own replica. `INFERRED`: the JSON shape of the answer (empty `features`/`attachments`), that other parameters sent
   beside `registerExistingData` are ignored, and that a layer starts at the lesser of its stored generation and the
   reference's creation moment (a package is the data as of then, even if its packager has synced since). An upload names
   no replica id the server checks; it matches rows by layer and GlobalID. [D-427](../architecture-debt.md) keeps the rest. **Measured end to end on the device the same morning** (research note §5a): Field Maps 26.2.2 downloaded the area with its geodatabase and its VTPK. It registered its own replica and synced, collected a point with the network off that reached the server, and received a point added on the server. Two more repairs were needed on the way: the area's extent is stated in its map's reference, and a tile package's `fullExtent` is grown to cover the area it was exported for.
4. **ArcGIS Pro's Download Map and Sync** work against a Graticula map.
   *(Progress 2026-11-12.)* Pro's *Download Map* with *Include basemap & tile layers* fetched twelve tiles and hung in
   "Exporting Vector Tile Cache"; Field Maps 26.2.2 skipped its download-size estimate. Both ask
   `VectorTileServer/tilemap?f=json` with no block, which was a 404 (measured). The root tilemap is now served — Esri's
   *Vector Tilemap* quadtree, bounded at 20,000 entries — and a VTPK carries one at `p12/tilemap/root.json`
   (`VectorTilemapIndex`). Not yet re-measured in Pro, so this condition stays open; [D-404](../architecture-debt.md) is the open row beside it.
   *(Progress 2026-11-13.)* Two further runs. The first found the feature half failing: Pro asks `createReplica` with
   `async=true`, and the job resolved services from the request's provider after it was disposed — Pro's
   `ProReplicaActivityLog.dat` read *"The replica could not be written: Cannot access a disposed object"* (fixed in
   2f2bdedb: a job runs in its own scope; an async `createReplica` on dev then completed and its file downloaded). The
   second run, on that fix: Pro asked the root tilemap, then a `tilemap/{z}/{row}/{col}/8/8` block and one tile at each
   level from 3 to 12, and `createReplica`, all answered 200 — and then asked nothing more, at 1:18,056 (level 15), with
   *Preparing to take map offline* still open and the replica's file not fetched. The level-12 block names one tile and
   the level-13 block under it none; whether Pro waits for a level it expected, or for something else, was not seen: the
   run was stopped because the screen was in use, and Pro closed (owner, 2026-11-13). Next: the same run with nobody at
   the screen, Pro's own log beside the server's.
   ~~**PARTLY DISCHARGED 2026-11-15**~~, with nobody at the screen, on dev with ArcGIS Pro 3.7. *Without the basemap* — *Download Map* with *Include basemap & tile layers* off — Pro asked `createReplica` (async), the job and the replica file, and closed *Preparing to take map offline* within seconds. A point written into the offline copy with `arcpy.da.InsertCursor` was uploaded by the ribbon's *Sync* (`uploads/upload`, `synchronizeReplica` bidirectional, job, file) and arrived on the server with its GlobalID. A point added on the server inside the area arrived in Pro's copy on the next *Sync*. (A first server point lay outside the area, because a test offset of 15 was read as degrees, and was rightly not sent.) **With the basemap**, Pro asked the root tilemap and then nothing at all for more than ten minutes: no tile, no resource, no open connection, its CPU idle. Its managed side waited in `OfflineMappingUtils.TakeMapOffline` (from `dotnet-stack`; Pro's binaries were not opened), and *Cancel* did not end it. The replica's file was downloaded in that run too. The tilemap Pro read is consistent with the tiles: levels 11 to 15 over the data are marked present and answer 200. What the client-side export waits for is not known: [D-425](../architecture-debt.md). The feature half of this condition is met; the basemap half is that debt.
   **DISCHARGED 2026-11-15**, later the same evening: the basemap half is not this server's. A control with nothing of Graticula in the path but the web map item — Esri's public sync-enabled sample service as the feature layer and Esri's World_Basemap_v2 as the basemap — stops in Pro 3.7 at the same place, *Exporting Vector Tile Cache* open after the replica is taken and the editor activated, with the same *CSharedQueue Stall timeout* lines in its log. Download Map and Sync work against a Graticula map; *Include basemap & tile layers* fails in Pro with any server. [D-425](../architecture-debt.md).
5. **Conflicts** — the same row edited on the server and offline — resolve as §5.5 says, measured on the device.
   **DISCHARGED 2026-11-12**, Field Maps 26.2.2 on the emulator against dev. Both of §5.5's cases were measured. On
   2026-11-10, a row edited on the server and on the phone kept the edit that reached the server last. On 2026-11-12, p2
   was edited on the phone with the network off and deleted on the server meanwhile. After *Sync now*, p2 stayed
   deleted on the server and was gone from the phone. Before commit 3cf9ab74, the phone kept such a row, because the
   download left out the client's own edit even though that edit was dropped.
   *(2026-12-31, Field Maps 26.3.2: **a layer nobody has put a row in could be downloaded and not opened** — "Geodatabase
   invalid XML". Such a layer states no extent, the file's reference was read from the extent, and a Web Mercator layer's
   file said 4326 beside Web Mercator's WKT. The file, the JSON replica and the reading of an upload now take the
   reference the rows are read in. `OfflineReplicaTests.A_layer_with_no_rows_yet_keeps_its_reference_in_the_file`.
   The reference was one half: an area with no feature of a layer in it — an empty layer or an empty corner of a full
   one — also left the layer's extent out of its definition, and that alone is refused. It is written as nothing now:
   `MobileGeodatabaseWriterTests.A_layer_with_no_rows_says_its_extent_is_nothing`.)*
   *(2026-12-31, the same evening's third fault: **a point could be added offline only inside the box around the rows
   already there.** Field Maps answered "The location is outside the map area" everywhere in an area with one feature.
   It reads that limit from the layer's `GDB_Layers` box — changing that row alone in the downloaded file moved the
   limit, and changing the definition's extent or the item's shape did not. The box now covers the area the copy was
   taken for as well as its rows, in the layer's reference.
   `MobileGeodatabaseWriterTests.A_layer_reaches_as_far_as_the_area_it_was_taken_for`.)*
6. **The writer's test vectors are this project's geometries**, and no file Esri wrote is committed. **DISCHARGED
   2026-11-15**, by reading the tree. `git ls-files` lists no `.geodatabase`, `.vtpk`, `.tpk`, `.mmpk` or `.mspk`, and the
   only binary test inputs are three `.sd` files of an earlier ADR, which are made by hand for the import reader's escapes.
   `MobileGeodatabaseGeometryTests` pairs each geometry this project chose with the blob ArcGIS Pro wrote for it, a hex
   string recorded as the measurement (research note §2). The writer's and reader's tests in `Graticula.Offline.Sqlite.Tests`
   and `Graticula.Host.Tests` build every geodatabase they read from those geometries at test time (`OfflineFixture`). The
   captures that the format was derived from stay outside the repository.
7. **A client's upload is parsed behind the reader process, not in the host** — owner decision 2026-11-10 (*"Ayrı sürece
   taşı"*), ADR-009's line for untrusted files. Until then offline sync stays off main (D-402). **DISCHARGED
   2026-11-12**: `Graticula.Offline.Reader` is a child process the host starts once per upload, with the import
   reader's bounds — a deadline, a heap ceiling, a working-set ceiling polled from outside, a lower priority. Reading is
   its own port, `IOfflineDeltaReader`; the host's implementation only starts the child, and `NativeDependencyTests`
   fails the build if the host's source names the in-process reader. Writing stays in the host, because it starts from
   rows the server already holds. The child also decodes an upload's geometry on the grid of the client-local SRID the
   file defines (research note §5b). Tested in-process and through the child. **Measured 2026-11-12 on dev:** a Field
   Maps upload carrying an offline update was read by the child and applied. The build that served it has no
   in-process reader, so the child is the only path the read could take. The update was the conflict of condition 5.
