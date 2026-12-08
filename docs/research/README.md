# Research Notes

**Status:** STUB — not written
**Required by:** §4, §16

---

Raw research output. Findings live here before they are distilled into
[../architecture-assessment.md](../architecture-assessment.md).

Planned topics, in priority order:

| File | Topic |
|---|---|
| `arcgis-som-soc.md` | ArcGIS Server SOM/SOC/ArcSOC runtime model (§16) — **written, first pass** |
| `runtime-models-compared.md` | GeoServer, MapServer, QGIS Server, GeoServer Cloud runtime models — **written, first pass** |
| `geoserver.md` | GeoServer beyond the runtime model: catalog, styling, extensions |
| `mapserver-qgis.md` | MapServer and QGIS Server beyond the runtime model |
| `postgis-thin-servers.md` | pg_tileserv, pg_featureserv, Martin, Tegola, TiTiler — **written, first pass** |
| `cloud-native-formats.md` | COG, STAC, PMTiles, FlatGeobuf, GeoParquet |
| `client-side-platforms.md` | GeoLibre and the serverless GIS argument — see below |
| ~~the peer server's research file~~ | ~~The closest direct peer found — **written, first pass.**~~ **Removed 2026-08-16** by the change that opened reading the reference ([ADR-030](../adr/ADR-030-reading-the-reference-implementation.md)), which rewrote the citations that leaned on it so they stand without it. This row said *written* for nine days after the file stopped existing. Its successors — the reading log and the capability comparison — were themselves kept out of this repository on 2026-08-25; see the placeholders at [reference-reading-log.md](reference-reading-log.md) and [peer-capability-comparison.md](peer-capability-comparison.md) for what that cost and why |
| `dependency-thread-safety.md` | GDAL, GEOS, PROJ threading rules — **written, resolves A-013** |
| `geometry-projection-libs.md` | GEOS, JTS, NTS, PROJ — maturity, binding quality — **written, first pass** |
| `duckdb-geoparquet.md` | DuckDB as a compute layer, GeoParquet as a provider format — **written**; the compute-layer proposal is deferred by ADR-008 §4.3, not rejected |
| `multi-database-consequences.md` | PostgreSQL, SQL Server, Oracle as first-class — **written**, analysis of an owner decision |
| `hosted-datastore-and-tiles.md` | Own MVT encoder, cache as the equaliser, optional managed datastore — **written**, proposal |
| `runtime-schema-evolution.md` | How ArcGIS changes a live layer's schema, and what it costs — **written**, first pass |
| `arcgis-datastore-model.md` | ArcGIS Data Store and reference-registered data — **written**, and it corrects two earlier notes |
| `enterprise-12-2-gap.md` | Graticula against ArcGIS Enterprise 12.2, item by item, and the three planning bands the owner accepted on 2026-11-21 — **written** |
| `spatial-dialects.md` | PostGIS vs SQL Server Spatial vs Oracle Spatial: function coverage, indexing, SRID handling, validity semantics — **not started, now high priority** |
| `rendering-engines.md` | Skia, Cairo, MapLibre Native — **written, first pass, deliberately thin** |

Every topic answers the three questions from §4:

1. What problem was this design solving?
2. Is that problem still relevant today?
3. Solved from first principles today, what would it look like?

## Note on `client-side-platforms.md`

This topic is not a peer comparison — it is an adversarial one.

**GeoLibre** (opengeos, MIT) is a lightweight cloud-native GIS platform built on
Tauri v2, React, TypeScript, MapLibre GL JS, DuckDB-WASM Spatial and deck.gl. It
runs in the browser, on desktop, on Android and inside Jupyter. It streams
remote GeoParquet, builds vector tiles on demand, and runs its geoprocessing
entirely in WebAssembly — its own description is "no server, no install, and no
data ever leaving your machine".

Architecturally it is close to the opposite of this project: single-user and
local-first, with no service model, no publishing, no multi-user administration
and no server-side runtime. Its nearest counterpart is QGIS Desktop, not ArcGIS
Server. It does not belong in the comparison set alongside GeoServer.

It is worth researching for two reasons:

1. **Format-first architecture as working proof.** Remote GeoParquet streaming,
   on-demand tiling, lazy DuckDB spatial loading, PMTiles and COG over HTTP
   range requests — evidence for how far cloud-native formats have come, and
   directly relevant to §33 and §35.
2. **It is the strongest available argument that we may not be needed.** For a
   large class of published-data workloads, a static object store plus a capable
   client is the correct architecture. This is §82 pointed at the product
   itself, and it feeds Q-18 and the standing challenge in
   [../product-context.md](../product-context.md).

Research output should answer: for which workload classes does the client-side
model genuinely win, and what is the honest boundary where a server starts
earning its cost?

Sources: <https://github.com/opengeos/GeoLibre>, <https://geolibre.app/>

**Clean-room constraint (§5):** publicly documented behaviour and published
architectural reasoning only. Cite sources. Do not reproduce proprietary source
or undocumented internals.

## Written

- [file-geodatabase-readers.md](file-geodatabase-readers.md) — how to read a `.gdb`, what writing our
  own would cost, and why the answer became *adopt `pyogrio` in a Python worker* once GDAL and
  non-.NET were both allowed. Answers [Q-108](../open-questions.md), opens
  [Q-120](../open-questions.md).
- [dashboards-item-format.md](dashboards-item-format.md) — the ArcGIS Dashboards item JSON, two families, read from
  real items in our own words and examples, for [ADR-320](../adr/ADR-320-graticula-runs-arcgis-dashboards-items.md).
