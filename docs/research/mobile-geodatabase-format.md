# The mobile geodatabase, as ArcGIS clients read it for offline sync

Written 2026-11-10 for [ADR-288](../adr/ADR-288-offline-sync-is-in.md). What a server has to write for ArcGIS Field
Maps and ArcGIS Pro to take a feature service offline, and what it has to read when they bring edits back.

## 0. How this was learned — the disclosure ADR-030 and ADR-286 require

**Esri does not publish this format.** Its public documentation says the mobile geodatabase is SQLite, documents SQL
access through its own ST_Geometry extension, and documents the REST operations that move one (`createReplica`,
`synchronizeReplica`, *Using sync*). The tables, the item definitions and the geometry blob are not in it.

Everything below was therefore **observed**, by owner decision of 2026-11-10 (*"Gözleyerek türet"*, chosen from three
options; ADR-288 §5). The sources, all five of them:

| Source | What it gave | Whose data |
|---|---|---|
| ArcGIS Pro 3.x's `arcpy`, writing geometries **we chose** into a mobile geodatabase it created (`CreateMobileGDB`, `InsertCursor`) | The geometry blob, by comparing known input with the bytes written — 50 geometries, every type, Z and M, parts, holes | Ours |
| ArcGIS Server 12.1 on an organization's production portal, a hosted service **we created** and filled (owner's permission, 2026-11-10: *"test verisi açacaksak [an organization's production portal]'u da kullanabilirsin"*): `createReplica` with `syncModel=none` and `perLayer`, then `synchronizeReplica` downloads after a server-side insert, update, delete and attachment | The snapshot file, the registered replica file and two delta files | Ours |
| Esri's public sample server (`sampleserver6`, `Sync/SaveTheBaySync`), `createReplica` with `syncModel=none` | A first look at the table set, before that service existed; nothing below rests on it alone | Esri's public sample data — **structure read, no content kept** |
| A preplanned map area's package on the same portal, which one of the organization's own users had set up earlier, read 2026-11-12 under the same permission (§5a) | The package item's `properties`, and the file's system tables and replica definitions | The organization's — **system tables read, no rows read, nothing kept in the repository** |
| [FGDB Spec](https://github.com/rouault/dump_gdbtable/wiki/FGDB-Spec), Even Rouault's public reverse-engineered description of the File Geodatabase | That coordinates are integers on a grid, stored as signed variable-length integers delta-coded from the previous point. The exact bit layout below was **measured here**, not taken from it — the spec's revisions describe the sign bit differently | Public |

**Nothing was copied into the repository from any of these files.** The statements that create tables are written
here from what was read; the test vectors are geometries this project chose, with the bytes Pro wrote for them. The
captured files themselves stay outside the repository.

A finding that is a **measurement** is marked *(measured)*; one that is a reading of a single file and could be an
accident of that file is marked *(one sample)*.

## 1. The file

- A SQLite 3 database, UTF-8, page size 4096, `application_id` 1165193833 (`0x45737269`, ASCII *Esri*). *(measured, all files)*
- `GDB_Version` holds one row; ArcGIS Server 12.1 writes `12, 1, 0, 'ArcGIS Server 12.1.0-final - 12.1.0.786', 109504, 93001`,
  the 10.9.1 sample server `10, 9, 1, …, 109102, 93001`. Both are read by Pro 3.x. *(measured)*
- One collation, `ICUFOLDCASE`, is used by an index on `GDB_Items.Name`. A reader without it can still read every
  table; it cannot use that index. *(measured)*
- **Two virtual tables need modules only Esri's library has**: `st_spatial_reference_systems USING VSRS()` and
  `st_vtspindex_interface USING VTSpindex()`. Plain SQLite cannot execute either `CREATE VIRTUAL TABLE`. Written as
  rows of `sqlite_master` (with `writable_schema`), Pro opens, reads and edits the file. *(measured, §6)*
- The spatial index is ordinary SQLite R*Tree: `st_spindex__<table>_<column> USING RTREE (pkid, minx, maxx, miny, maxy)`,
  kept by triggers that call Esri's `InsertIndexEntry` and its siblings. Those functions exist on the device; a writer
  loads rows first and creates the triggers last. *(measured)*

## 2. The geometry blob *(measured — 50 of 50 blobs re-encode byte for byte)*

```text
int32 LE   (srid << 8) | 0x64
int32 LE   number of points, part separators included
byte       type     point 0x04 · multipoint 0x08 · polyline 0x14 · polygon 0x18;  + 2 with Z, + 1 with M
byte       flags    low nibble: 0x1 point or multipoint, 0x4 polyline, 0x8 polygon
                    0x40: more than one part (polyline, polygon) or more than one point (multipoint)
[only when the point count is above 10]
           xmin, ymin, xmax, ymax         signed varints, absolute, on the grid
[only when 0x40 is set and the shape is not a multipoint]
           extra part count, then each extra part's first point index, delta-coded    signed varints
4 bytes    payload length in bytes: a signed varint, zero-padded to four bytes
4 bytes    01, dimension byte (Z 0x01, M 0x02; polygons add 0x10), 00, then 04 for a polygon, else 00
payload    x0 y0 dx dy dx dy …   then z0 dz …   then m0 dm …         signed varints
```

- **The grid.** A coordinate is stored as `round((x − falseX) × xyUnits)`, with the false origin and units of the
  layer's spatial reference — `−400, −400, 10⁹` for WGS 84, `−20037700, −30241100, 10⁴` for Web Mercator; Z and M as
  `round((z + 100000) × 10000)` by default. The grid is declared per feature class, in the `SpatialReference` of its
  `DEFeatureClassInfo` (`XOrigin`, `YOrigin`, `XYScale`, `ZOrigin`, `ZScale`, `MOrigin`, `MScale`), so a writer
  chooses it and says so. *(measured)*
- **The signed varint.** First byte: bit 7 *more follows*, bit 6 *negative*, bits 0–5 the lowest six bits of the
  magnitude; each further byte: bit 7 *more follows*, bits 0–6 the next seven. *(measured)*
- **Parts.** Polyline paths and polygon outer rings are separated by one extra point at grid `(−1, 0)`, which the
  point count includes. **Holes follow their outer ring with no separator**; a reader finds the end of a ring where it
  meets its first point again. *(measured)*
- **Winding is OGC's, the reverse of ArcGIS JSON's**: a shell is stored counter-clockwise and a hole clockwise. Pro,
  given a clockwise shell and a counter-clockwise hole — ArcGIS JSON's convention — wrote both reversed. *(measured)*
- **Z and M** are written after all the XY pairs, each delta-coded on its own. *(measured)*
- **True curves were not sampled.** A layer with them is refused for offline (ADR-288 §5).

## 3. The tables a file holds

| Table | What it is | Written by the server as |
|---|---|---|
| `GDB_Items`, `GDB_ItemTypes`, `GDB_ItemRelationships`, `GDB_ItemRelationshipTypes` | The catalogue: one item per workspace, domain, dataset and (registered) replica, typed by fixed UUIDs, each with an XML definition | Item types and relationship types are fixed rows; items generated per layer |
| `GDB_TableRegistry`, `GDB_ColumnRegistry`, `GDB_Layers`, `GDB_RowidGenerators`, `GDB_Tables_Last_Modified`, `GDB_TablesModified` | Registration of each table, its columns, its layer extent, and the next object id | Generated per layer. Field Maps lets a feature be added offline only inside the `GDB_Layers` box (observed 2026-12-31), so a copy's box covers the area it was taken for |
| `GDB_ServiceItems` | **Each layer's REST JSON, as the service answers it**, plus the service's own | The layer documents this server already writes |
| `GDB_EditingTemplates`, `…Relationships` | Feature templates (12.1 files only) | Empty is read |
| `GDB_ReplicaLog`, `GDB_Metadata`, `GDB_Locators` | — | Empty |
| `st_geometry_columns`, `st_aux_spatial_reference_systems` | The geometry column of each table, its type code (1 point, 4 multipoint, 5 polyline, 6 polygon; + 1000 Z, + 2000 M), dimension and SRID | Generated per layer |
| `<layer>`, `<layer>__ATTACH` | The rows, and attachments as `DATA` blobs keyed by `REL_GLOBALID` | Rows |

Item definitions are the geodatabase's XML (`DEWorkspace`, `DEFeatureClassInfo`, `DETableInfo`, `GPCodedValueDomain2`,
`GPRangeDomain2`, `GPFieldInfoEx`), the schema family Esri publishes for XML workspace documents. *(measured)*

## 4. A registered replica *(measured, one service)*

`createReplica` with `syncModel=perLayer` returns the same file with, in addition:

- a `GDB_Items` row of type **Sync Replica** (`GPSyncReplica`: name, id, GUID, the server generation of each layer)
  and one of type **Sync Dataset** (`GPSyncDataset`) per table and attachment table;
- **archiving on every table**: two columns, `gdb_from_date` and `gdb_to_date` (Julian days), a view `<table>_evw`
  (and `_evw2`) selecting the open rows, and `INSTEAD OF` triggers that edit through it. An open row ends at
  9999-12-31. An update closes the row (its `gdb_to_date` becomes the edit time) and inserts the new version; a delete
  closes it; an insert opens one. *(measured: Pro's `arcpy.da.Editor` against a rebuilt file, §6)*
- `GDB_TriggerWork`, empty.

The replica name may not contain a hyphen — `Replica name contains invalid character(s)`, from the server's log; the
REST error says only *Error in performing CreateReplica operation*. *(measured)*

## 5. A delta *(measured, two downloads)*

`synchronizeReplica` with `syncDirection=download`, `dataFormat=sqlite` returns a small geodatabase holding only the
change:

- `GDB_DataChanges`: one row — the replica's GUID, and the **new server generation** as text.
- `GDB_DataChangesDatasets`: one row per changed table — name, type (1 table, 2 feature class, 7 attachment table),
  `LayerId`, generation.
- `GDB_DataChangesDeltas`: one row per change table — the registration id of the table that holds the rows, the
  change type (**1 insert, 2 update, 3 delete**), and the dataset.
- `T_<n>_Inserts`, `T_<n>_Updates` with whole rows in the layer's own columns; `T_<n>_Deletes` with `OID` and
  `globalid` only.
- **`RecordsetClassID` is the object id of the change table's own item in `GDB_Items`** (`main.T_<n>_<Kind>`), not
  its registration id: the two downloads number their change-table items 4–7 and register the same tables as 14–17,
  and the deltas row names 4–7. `<n>` is the `GDB_DataChangesDatasets` row the change belongs to. *(measured, two
  downloads)*
- A delta is a whole geodatabase of its own: the system tables without `GDB_ServiceItems` and `GDB_TriggerWork`, the
  five `GDB_DataChanges…` tables registered as 9–13, and each change table registered and catalogued as a table or
  feature class — a feature class change table has its own R*Tree, `st_geometry_columns` and `GDB_Layers` rows. Change
  tables have no `GDB_ColumnRegistry` rows, and their row id generators start at 1 whatever they hold. *(measured, two
  downloads)*

### 5.1 Where the client takes a layer's new generation from *(observed 2026-11-13, Field Maps 26.2.2 on the emulator)*

Only from the delta's `GDB_DataChangesDatasets` row for that layer — the feature class's row or its `__ATTACH` table's
row, either moved it. A delta with no row for a layer leaves the layer's `ReplicaServerGen` in the device's `GPSyncReplica`
where it was, though the job status that delta came with names the new generation in `layerServerGens`, and the device's
next `synchronizeReplica` asks again from the old one. Seen on a preplanned area: through a day of syncs with nothing to
send, every layer stayed at its package's generation; the first sync that carried a changed row moved it, and the next
asked from exactly the generation that delta named. The on-demand replicas on the same device, whose syncs had carried
changes, had moved. ArcGIS Server writes no row for an unchanged layer either (§5's second capture had four layers and rows
for two), so this is the protocol, not a defect of either side; what it means for a server whose own change record
begins later is [ADR-290](../adr/ADR-290-attachments-keep-their-globalid-and-their-changes-are-recorded.md) §11.4.

For a preplanned area the device also keeps the generation in the area's `p13/mobile_map.marea` (JSON written by the
client, not by the server): `currentServerGen`, `originalReplicaID` (the package's), `uploadReplicaID` (the one
`registerExistingData` answered) and `uploadServerGenSyncModelLayer` (`[{id, serverGen}]`).

## 5b. What Field Maps uploads *(measured 2026-11-10, one upload)*

ArcGIS Field Maps 26.2.2 on Android, after an offline insert, update and delete on a replica this server wrote, uploaded
through the FeatureServer's `uploads/upload` a 196 KB mobile geodatabase, kept on dev with
`Graticula:Offline:KeepUploadsIn`. It has the download delta's shape (§5) with these differences:

- `GDB_Version` says `10, 2, 2, '10.2.2 geodatabase'` — the client library's, not the server's.
- The change tables are named in lower case — `T_1_inserts`, `T_1_updates`, `T_1_deletes` — where the server's download
  wrote `T_1_Inserts`. A reader matches them without regard to case.
- `GDB_DataChanges.ServerGen` is `'0'`; the layer's generation is on its `GDB_DataChangesDatasets` row.
- `GDB_DataChangesEditResults` is present and empty.
- Inserts and updates carry the layer's own columns only, with the geometry; deletes carry `objectid` and `globalid`.
  `GDB_DataChangesDeltas` names them 1, 2, 3 as the download does.
- **The geometry of the change tables is written in SRID 300001**, a client-local reference that
  `st_aux_spatial_reference_systems` defines as EPSG 4326 with the grid `−400, −400, 10⁹` — the layer's own. A reader that
  decodes with the layer's grid read it right here; one that meets a client-local SRID whose grid differs from the layer's
  must take the grid from that row.
- Its new rows carry the object id the client gave them (7), and the server kept the GlobalID.

Applied through `applyEdits` by GlobalID, all three arrived: the insert at its position with Z 15, the update's new value,
the delete.

## 5a. What a map needs before Field Maps offers to take it offline *(one portal, read only)*

Read on an organization's production portal (Enterprise 12.1) on 2026-11-10, item metadata only:

- **An offline-enabled web map carries the type keyword `Offline`** — Map Viewer's *Enable offline* switch. Its data
  has no `applicationProperties.offline`; the keyword is the whole mark. Two of two maps read.
- Its basemap is a tiled service a client can export from (`ArcGISTiledMapServiceLayer`). Graticula's vector tile
  services can be (ADR-098).
- **A preplanned map area is an item of type `Map Area`** (type keywords `Map`, `Map Area`), related to its web map by
  `Map2Area`, whose data holds `mapAreas` (`mapAreaTileScale`, `mapAreaRefreshParams`, `mapAreasScheduledUpdatesEnabled`)
  and whose `properties` hold the area's `extent` and a `status`. It is related by `Area2Package` to **one package per
  source**: an item of type `SQLite Geodatabase` per feature service, with type keywords `Bidirectional`, `Data`,
  `MapAreaPackage`, `Package`, `ReferenceURL#<the FeatureServer address>`, `Replica`, `SQLite Geodatabase`, `Syncable`;
  and a `Tile Package` (`tpk`) for the basemap, `ReferenceURL#` its source. What Field Maps calls to register such a
  package on first sync is not yet measured (ADR-288 condition 3).

**A package, read 2026-11-12** (one map area on the same portal, packaged by ArcGIS Server 11.2 in 2024; system tables
only, no row read):

- **The package is a replica registered on the feature service when the area is packaged.** It is `perLayer` and
  bidirectional, its name is `SDS_FS_<milliseconds>`, and its owner is the account that set up the area. The server's
  `replicas/{id}` still answers for it, with a `lastSyncDate` two years after its creation. So one registered replica
  stands behind every copy of the package, and refreshes or devices sync it.
- **The package item's `properties` describe the replica:** `url`, `layers`, `extent`, `layerQueries`, `replicaID`,
  `layerServerGens` (`[{serverGen, id}]`), `returnAttachments`, `attachmentsSyncDirection`, `syncModel`,
  `useSyncForRefresh`, `hasUtilityNetworkLayer`, and `packageRefreshJobId`. The map area item's `properties` add
  `packageRefreshSchedule`, a Quartz cron expression (`17 56 17 ? * FRI`), beside `extent` and `status`.
- **The file is an ordinary registered replica** (§4). `GPSyncReplica` has role `esriReplicaRoleChild`, a
  `LastSyncDate` of 1970-01-01T00:00:01, and the area's envelope as its query geometry. Each `GPSyncDataset` carries
  the server generation and client generations of 1000 (download, upload, acknowledge). The file also has a
  `GDB_ReplicaLog` table, which an on-demand replica captured on 2026-11-10 did not.
- **The packaging service on Enterprise 12.1** (`Utilities/OfflinePackaging/GPServer`) has three tasks: `CreateMapArea`,
  `SetupMapArea` and `RefreshMapAreaPackage`. Creating an area by REST was not achieved: every combination of
  `areaType`, `area`, `bookmark` and `extent` tried failed. Each failure was either a JSON parse of an empty value or
  `OffPkg_ 24` *"Parameter Area is invalid or exceeded limit"*, even for a 5 km box. The documentation pages answered
  404 the same night.

**What Field Maps does with a preplanned area, measured 2026-11-12** (Field Maps 26.2.2 on the emulator, against
dev.graticula.com serving an area the way §11a of ADR-288 describes). The server's request log and Field Maps' own
log (*Profile › Troubleshooting › View logs*, verbose) were read:

- **It lists the area without being asked.** The map's area list showed "Probe area, 442 kB" under *Not downloaded*.
  To build that list it read the map's `relatedItems?relationshipType=Map2Area`, then each area's
  `relatedItems?relationshipType=Area2Package`.
- **Download fetches the package, then registers it with `createReplica`.** After `GET …/items/{package}/data`, Field
  Maps posted `createReplica` to the feature service with **`dataFormat=json`**. So a device registers its own replica
  for the package it downloaded, and this is the call that makes the copy syncable. The package's own replica is not
  synced by the device. **Measured 2026-11-12** (Field Maps 26.2.2, read from its log through our refusal, which echoes what it received), the
  whole request is:

  ```
  POST …/FeatureServer/createReplica
  async=true; f=json; transportType=esriTransportTypeUrl;
  replicaOptions={"registerExistingData":{"refReplicaId":"{75f74eb9-c9aa-4e16-9857-d605b8d3d270}"}}
  ```

  No `layers`, `dataFormat`, `geometry`, `syncModel` or `replicaName`. `refReplicaId` is the replica id of the package
  the device downloaded (braced, lower case). The *answer* ArcGIS gives was not captured. Graticula answers a new
  `perLayer` replica of the caller's (a new id, the reference's layers and generations) as a JSON replica with empty
  `features` and `attachments`, which is `INFERRED` (ADR-288 condition 3). An earlier attempt, which Graticula refused
  as `dataFormat=json` with no layers, was the same request read before its parameters were known.
- **A basemap without a package fails the whole download.** The map's basemap was a Graticula vector tile layer. Field
  Maps logged *"Layer: probe tiles - Error: Not found. Missing preplanned vector tile package"* and then *"The map
  download contains one or more errors"*. The area was marked *Download failed*. A map with a basemap therefore needs
  a tile package related by `Area2Package` for it.
- **End to end, the same morning, once the server answered all of the above.** The area (a 442 kB geodatabase and a
  6.2 MB VTPK) downloaded. Registration answered 200, and the device then asked `replicas/{its new id}` and ran a first
  `synchronizeReplica`. With the network off, a point collected on the phone reached the server at the next *Sync
  now*, and a point added on the server meanwhile appeared on the phone.
- **Two more things the device needed, found on the way:**
  - **The area's extent is stated in its map's reference.** An extent kept in degrees for a Web Mercator map made
    Field Maps refuse every location in the area (*"The location is outside the map area"*).
  - **The tile package's `fullExtent` must cover the area.** Field Maps confines locations to the basemap package's
    full extent. Graticula's package kept the service's, which is the extent of its data (a few kilometres), so a
    location inside the area but outside the data was refused. The same location inside the data was taken.

### 5a.1 What a Map Area item holds *(read 2026-11-15 on an Enterprise 12.1 portal, read only, structure and words only)*

Twelve items of type `Map Area` existed and six were read; no host is named and no value is kept beyond scales and dates.

- **The item.** `typeKeywords` are `["Map", "Map Area"]`. The item's own `extent` is `[]` and its `spatialReference` is null, on
  every one. Its `properties` keys are `extent`, `packageRefreshSchedule` and `status`, and on some `area`. `extent` is an
  envelope `{"spatialReference": {"latestWkid": 3857, "wkid": 102100}, "xmin", "ymin", "xmax", "ymax"}`; all six used 102100.
  `packageRefreshSchedule` is a Quartz cron string (for example `"41 2 15 ? * TUE"`) or null. `status` uses the words
  `complete`, `processing` and `failed`. `area`, when present, is `{"resource": "areas/geometry-<epoch ms>.json"}`, sometimes
  with `"itemId"` set to the area's own id. `size` was 160 to 218, the size of the `/data` text.
- **`/data`.** `{"mapAreas": {"mapAreaTileScale": {"minScale": n, "maxScale": n}, "mapAreaRefreshParams": {...},
  "mapAreasScheduledUpdatesEnabled": false}}`. With no refresh, `mapAreaRefreshParams` is `{"type": "never"}`; with one it is
  `{"startDate": "<ISO 8601 UTC>", "type": "weekly", "nthDay": 1, "dayOfWeek": 2}`. The cron `41 2 15 ? * TUE` went with
  `type weekly, dayOfWeek 2, nthDay 1`, so `dayOfWeek` counts Monday as 1. Scales seen: 147914382 and 20000; 750000 and
  20000; 4804.879013 and 70.5310735.
- **`items/{id}/status`** (owner endpoint) answered `{"status": "null", "statusMessage": "Item status doesn't exist", "itemId"}`
  on items the reader owned and 403 on the others.
- **Packages.** A `SQLite Geodatabase` item's `properties` hold `url`, `layers`, `extent`, `layerQueries` (`{}` or
  `{"0": {"where": "..."}}`), `replicaID` (upper-case GUID without braces), `layerServerGens` (`[{"serverGen": n}]`) and
  optionally `area`. A basemap that is a map service gave a `Tile Package` with type keywords `ArcGlobe, ArcMap, Data,
  MapAreaPackage, Package, ReferenceURL#<url>, Tile Package, tpk` and properties `url`, `levels` (a string such as
  `"10,11,12"`), `compressionQuality` (-1), `area` and `extent`. A package's `/status` answered
  `{"status": "completed", "statusMessage": "completed"}` on newer packages and "Item status doesn't exist" on older ones.

## 5c. A JSON replica *(measured 2026-11-12, one service)*

`createReplica` with `dataFormat=json`, `syncModel=perLayer`, `async=true` and `returnAttachments=true` on that organization's
test service (ArcGIS Server 12.1, our own data). The job answered like a SQLite one (`statusUrl`, then `replicaID`,
`replicaName`, `layerServerGens`, `responseType`, `targetType`, `transportType` and `resultUrl`). The file at
`resultUrl` is one JSON object:

- `replicaName`, `replicaID`, `targetType` (`client`), `transportType` (`esriTransportTypeUrl`), `responseType`
  (`esriReplicaResponseTypeData`), `syncModel` (`perLayer`), and `layerServerGens` (`[{id, serverGen}]`).
- `layers`: one object per layer, `{id, features, attachments}`.
  - A feature is `{geometry, attributes}`, as in a query answer: Z included, dates as epoch milliseconds, the
    object id and GlobalID among the attributes.
  - An attachment is `{attachmentId, globalId, parentGlobalId, contentType, size, name, url}`. The `url` points at
    a file the server wrote into its job directory, so the bytes are fetched separately rather than embedded.

A registration-only request (`layerQueries` with `queryOption: none` and no attachments) was also sent. Its job had
not finished when it was read, and it left no replica registered. What Field Maps itself sends to register a package
is still to be read from the device.

## 6. The test that matters: a file written without Esri's library

A probe rebuilt two of the captured files using plain SQLite only — schema statements replayed, the two Esri-module
virtual tables written into `sqlite_master`, triggers last, **every geometry re-encoded by our encoder** — and ArcGIS
Pro read every table and geometry and then **inserted, updated and deleted** through its own editor, archiving
included. That is the evidence that a server can write this format; it is not yet evidence that Field Maps accepts it.

**The production writer, 2026-11-10.** `Graticula.Offline.Sqlite`, written fresh in C# from `writer_proto.py`, wrote a
four-layer fixture (points with Z and attachments, lines, an area with a hole, a table, a coded and a range domain) as
a snapshot, a registered replica and a download delta. Pro listed every table of all three and read every geometry,
and through `arcpy.da.Editor` inserted, updated and deleted in the registered one: the update closed the old row and
opened a new one, the delete closed its row, the insert took its object id from the generator the writer set. The
same writer's reader read a download delta ArcGIS Server wrote back into its rows, attachment and table insert.
*(measured)*

## 7. Contingent values in a mobile and a file geodatabase *(measured 2026-12-10, D-472 and D-473)*

**Sources**, added to §0's table by the same rules — structure and bytes read, **nothing kept in the repository**; the
files stay in `D:\temp\ecv-evidence\`:

| Source | What it gave | Whose data |
|---|---|---|
| Esri's public sample data *Contingent Values Bird Nests* (ArcGIS Online item `e12b54ea799f4606a2712157cf9f6e41`, owner `ArcGISRuntimeSDK`, the data of the Maps SDK samples *Add features with contingent values*), a mobile geodatabase written by 10.9.1-era software | Where the definition is kept: two coded text fields, one integer range, three plus three values | Esri's — **read, no content kept** |
| ArcGIS Pro 3.7's geoprocessing tools through `arcpy` (`CreateMobileGDB`, `CreateFileGDB`, `CreateFieldGroup`, `AddContingentValue`), on definitions **we chose**: every entry kind on SmallInteger, Integer, BigInteger, Single, Double, Text and Date fields, whole and fractional ranges, a retired value | The bytes Pro writes for each kind | Ours |
| ArcGIS Pro 3.7's `arcpy.da.ListContingentValues`, reading files this server's writer wrote | Whether Pro's geodatabase engine reads them | Ours |
| GDAL 3.12's OpenFileGDB driver (as bundled with Pro 3.7), `LIST_ALL_TABLES=YES`, on the file geodatabase Pro wrote | Whether a file geodatabase's catalogue hands the same two things to a reader that is not Esri's | Ours |

**Where.** A dataset's **field groups** are in its item's `Definition` XML, between `FilteredFieldNames` and
`ReplicaTracked`:
`<FieldGroups xsi:type='typens:ArrayOfFieldGroup'><FieldGroup xsi:type='typens:FieldGroup'><Name>…</Name><Fields xsi:type='typens:Names'><Name>…</Name>…</Fields><IsEditingRestrictive>true|false</IsEditingRestrictive></FieldGroup>…</FieldGroups>`.
Its **values** are in the same item's `GDB_Items.ContingentValues` blob, the column every file already declares and
this writer left null. Nothing else in the file names them — no relationship, no item type. *(measured: the sample, three
files Pro wrote, and a file geodatabase, whose `GDB_Items` has the same `ContingentValues` column and GDAL reads it as a
Binary field)*

**What the blob is.** The `Definition` message of the `contingentValues?f=pbf` answer
([contingent-values-pbf.md](contingent-values-pbf.md) §2): groups (1: name, 2: values), each value (1 id, 2 subtype
zigzag, 3 retired = 1, 4 one entry per group field), and the string table (2). **The entries differ from ArcGIS
Online's answer for ranges, and add three codes the answer was never seen with:**

| Entry member | In the file Pro writes | In ArcGIS Online's answer |
|---|---|---|
| *(none)* | Any | Any |
| 1, empty | Null | Null |
| 2 `{1 min, 2 max}` zigzag | a range whose bounds are **both whole and within 32 bits**, on any number or date field (a date in **OLE Automation days**) | a range on a SmallInteger or Integer field |
| 3 `{1 min, 2 max}` doubles | **any other range** — fractional bounds, or whole ones past 32 bits — dates in OLE days | a date range, in **milliseconds** |
| 4 / 5 zigzag | SmallInteger / Integer code | the same |
| 6 float | **Single** code | not observed |
| 7 double | **Double** code, whole or not | not observed |
| 8 double | Date code, OLE days | the same |
| 10 varint | Text code, an index into the string table | the same |
| 11 zigzag | **BigInteger** code | not observed |
| 12 `{1, 2}` zigzag | **not written**; a file this server wrote with it was read back by Pro as two denormal numbers | a whole Double range |

The rule for 2 against 3 is **INFERRED** from eleven ranges: `100..500`, `-7..0`, `-3..10` and `-5..70000` on Double,
Integer and BigInteger fields and two whole-day date ranges went to 2; `1.5..4.25`, `0.5..1`, `-0.25..0`, a half-day
date range and `0..1e12` went to 3. A bound of 0 is left out of either message, as proto3 leaves a default out. The
string table's order differs between the sample (sorted) and Pro 3.7 (first use); both are read by index, so the
order is not significant.

**Read back.** A four-layer file this server wrote with two groups and seven values — every member above but 6 and 11
— was read by `arcpy.da.ListContingentValues` with every value, entry, range bound, code and retirement as written;
the same values read from Pro's own file print identically. The dataset's `RequiredGeodatabaseClientVersion` was left
at this writer's 10.2 (the sample says 12.3, Pro 3.7 13.2) and Pro read it; **whether Field Maps needs it raised is not
known** — no device was driven.
*(Corrected 2026-12-31, measured on a device: Pro reads the values whatever that version says, and ArcGIS Field Maps 26.3.2
does not. The same file, on the device, offered every value of a list offline at `10.2` and narrowed it at `12.3`, the
version Esri's sample carries; nothing else was changed. A dataset with field groups is now written `12.3`. The same day:
a feature class with no rows writes `<Extent xsi:nil='true'/>`, as the server's files do; without the element Field Maps
refuses the file.)*

**Read in (D-473, 2026-12-11).** The geodatabase reader takes both from a file geodatabase's catalogue: the
`FieldGroups` element of the table's definition, and `GDB_Items.ContingentValues`, which GDAL's C# binding (3.13) has no
binary getter for and hands over as hexadecimal text through `GetFieldAsString`. **GDAL's own writer makes `GDB_Items`
without the column** (measured, 3.12): the reader's test fixture adds it, appends `<FieldGroups>` to a table's
definition and writes a message by this table's rules, and `arcpy.da.ListContingentValues` read that fixture with every
value as written — five values over members 1, 2, 3, 5, 7, 8 and 10 and Any, a retired one, a date range and a date code
in OLE days.

**Subtypes (D-600, 2026-12-11).** *(measured)* Two more mobile geodatabases ArcGIS Pro 3.7 wrote through `arcpy` on
definitions we chose (`SetSubtypeField`, `AddSubtype`, `SetDefaultSubtype`, `AssignDomainToField` and
`AssignDefaultToField` per subtype, `AddContingentValue` with `subtype`), kept outside the repository in
`D:\temp\fcv-evidence\`. A dataset's subtypes are in its definition XML between `ExtensionProperties` and
`ControllerMemberships`:
`<SubtypeFieldName>kind</SubtypeFieldName><DefaultSubtypeCode>2</DefaultSubtypeCode><Subtypes xsi:type='typens:ArrayOfSubtype'><Subtype xsi:type='typens:Subtype'><SubtypeName>…</SubtypeName><SubtypeCode>1</SubtypeCode><FieldInfos xsi:type='typens:ArrayOfSubtypeFieldInfo'><SubtypeFieldInfo xsi:type='typens:SubtypeFieldInfo'><FieldName>…</FieldName><DomainName>…</DomainName><DefaultValue xsi:type='xs:int'>150</DefaultValue></SubtypeFieldInfo>…</FieldInfos></Subtype>…</Subtypes>`.
A `SubtypeFieldInfo` is written for each field the subtype gives a domain (its own, or the field's) or a default, and
none for the rest — a subtype that says nothing has an empty `FieldInfos`. A default's `xsi:type` follows the field:
`xs:short` (SmallInteger), `xs:int` (Integer), `xs:long` (BigInteger), `xs:float` (Single), `xs:double` (Double),
`xs:string` (Text) and `xs:dateTime` (Date, `2020-01-02T00:00:00`). Pro wrote an empty `<DomainName></DomainName>` on
fields without a domain and none on the date field; this writer writes none, and Pro reads it. Each domain a subtype
names is an item related to the dataset by `DomainInDataset`, as a field's is. The values' subtype codes are member 2,
zigzag, as for the REST answer. **Read back:** a file this server wrote with two subtypes (one inheriting a field's
range domain with a Double default, one with its own range domain, a text default and a date default) and seven values
under them was read by `arcpy.da.ListSubtypes` and `arcpy.da.ListContingentValues` with every subtype, default, domain
and value as written.

**What is not known.** How Field Maps on a device takes it (no device here); ~~a layer with subtypes, because this
writer gives the file's dataset no subtypes for its values to name (D-600);~~ a code on a GUID or date-only field.
