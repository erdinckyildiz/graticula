# ADR-278 — A 3D Tiles archive is served from its zip and drawn in a scene

| | |
|---|---|
| **Status** | `ACCEPTED` — every condition discharged by 2026-12-10; `ACCEPTED WITH CONDITIONS` until then |
| **Confidence** | `MEDIUM` |
| **Decided** | 2026-11-07. **3D Tiles, `.3tz` and Gaussian splat are in scope by the owner's decision** ([ADR-272](ADR-272-owner-decisions-on-3d-scope.md) §5.5). This is the first step, the archive. The address, the item type and the reading are this ADR's. |
| **Supersedes** | v1-scope's *"3D Tiles stays out"*, as far as archives go (ADR-272 amended the row). |
| **Superseded by** | — |

> Status values: `DRAFT`, `REQUIRES PROTOTYPE`, `REQUIRES BENCHMARK`,
> `ACCEPTED`, `ACCEPTED WITH CONDITIONS`, `REJECTED`, `DEFERRED`, `REOPENED`.
> Confidence: `HIGH`, `MEDIUM`, `LOW`.

---

## 1. Context

OGC 3D Tiles is a tileset (`tileset.json`) and the tiles it names: glTF in 3D Tiles 1.1, and b3dm and its siblings in
1.0. A **3D Tiles archive** (`.3tz`) is those files in one zip, tileset at the root. ArcGIS Online hosts one as a 3D
tiles layer, and the Maps SDK 4.34 draws a tileset with `IntegratedMesh3DTilesLayer` ([ADR-273](ADR-273-the-maps-sdk-is-4-34.md)).
A scene layer package is the same kind of thing for I3S, and this server already keeps one as a document and serves
it by entry from its zip ([ADR-269](ADR-269-scenes-web-scenes-scene-packages-and-generated-i3s.md)).

## 2. Alternatives considered

### Alternative A — the archive as a document, served by path from its zip, as a scene layer package is (chosen)

A `.3tz` (a zip so named) is a document kind. Above the document limit it is a file, as
[ADR-274](ADR-274-scene-packages-above-the-document-limit-are-files.md) keeps a large package. It is listed as a
**`3DTiles Service`** item *(spelled `3D Tiles Service` until 2026-11-07, see §5.1)* whose `url` is `…/rest/services/hosted/{id}/3DTilesServer/tileset.json`. Every path below
`3DTilesServer/` is the archive entry of that path, served as it is: nothing is rewritten, and a path with `..` is
refused. The same reader indexes the zip once and seeks per request. The scene adds it from the list by its kind, or
from an address naming a tileset or a `3DTilesServer`, as the SDK's 3D tiles layer.

### Alternative B — unpack the archive into a folder of tiles

**Rejected.** It doubles the storage and adds a second copy to keep consistent. The zip is already seekable.

### Alternative C — convert 3D Tiles to I3S

**Rejected.** It is a converter, which is Tier 3 territory in spirit and large in fact, and the SDK draws 3D Tiles
directly.

## 3. Counterarguments to the preferred option

- **Only what the SDK's 3D tiles layer draws is drawn.** That is 3D Tiles 1.1 with glTF content; a b3dm-only 1.0
  tileset may load and draw nothing. That is recorded as condition 2 rather than claimed.

## 4. Evidence

`TilesArchiveTests` (console, on the fixture 2026-11-07). The test makes its own archive, one 50 m glTF box placed by
the tileset's east-north-up transform, so nothing of anyone else's is in it.

- The archive is uploaded and listed as `3DTiles Service` with its tileset address.
- `tileset.json` is served, and a `..` path is refused.
- The box is served as `model/gltf-binary`.
- In a scene, the archive is offered among *3D tiles layers*, added, loaded as `integrated-mesh-3dtiles`, and its view
  settles. The server's log shows the SDK fetching `box.glb`. It fetches from a worker, which the page's own timings
  do not list. The box was seen drawn on a screenshot.

## 5. Decision

1. Document kind `3tz`, recognised by a zip head and the `.3tz` name, listed as ~~`3D Tiles Service`~~ **`3DTiles Service`**. ~~`INFERRED`: that is
   the name ArcGIS Online gives a hosted 3D tiles layer.~~ *(Corrected 2026-11-07: the inference was wrong. A public
   ArcGIS Online 3D tiles item's type is `3DTiles Service`, with no space, read from the item itself
   ([ADR-281](ADR-281-owner-decisions-on-what-3d-left-partly-built.md) §4). The kind, the scene viewer's list and its test
   now say so.)*
2. `GET /rest/services/hosted/{id}/3DTilesServer/{path}` serves the entry at that path, under the item's sharing.
3. Above the document limit, the archive is a file (ADR-274), checked to hold a `tileset.json`.
4. The scene viewer adds it as `IntegratedMesh3DTilesLayer`. The web scene keeps it as the SDK writes it.

## 6. Consequences

- **State.** None new. It is a document, and a file when it is large.
- The portal's `bbox` search finds an archive by its root's region, box or sphere (§9 condition 4).

## 7. Assumptions this decision rests on

- The SDK 4.34's 3D tiles layer reads tilesets from any origin it may fetch from. Measured for this server.

## 8. Dependencies

ADR-269, ADR-272 §5.5, ADR-273, ADR-274.

**Confirmed by the owner 2026-12-10**, the `INFERRED` items added on the night of 2026-12-10: the archive judged by its first tile; the three-step upgrade recipe (3d-tiles-tools `convert`, `upgrade`, `convert`); *Edit title and details* on every document's item page; the recycle bin recording a scene layer package's and a 3D Tiles archive's ArcGIS type. Asked as one question with the night's other readings: *"Hepsi yazıldığı gibi"*. The marking is kept as the record of how each was decided.

## 9. Conditions

1. **A real-world archive** (a city's photogrammetry exported as `.3tz`) is drawn, and its size and node count are
   recorded. *(Open.)* *(Still open 2026-11-20, for the owner: **no public city photogrammetry archive in `.3tz` under a
   licence that allows use was found.** Searched: the format's own pages (Maxar's 3TZ specification, its IANA media
   type, the Library of Congress's format description), Cesium's samples, and city open-data portals. What exists is
   other formats: the City of Melbourne's textured mesh, 2018 and 2020, is CC BY as OBJ tiles and as SLPK
   ([data.vic.gov.au](https://discover.data.vic.gov.au/dataset/city-of-melbourne-3d-textured-mesh-photomesh-2020));
   Ordnance Survey's 3D Mesh sample is 3D Tiles under a trial licence for internal evaluation only. Converting
   Melbourne's mesh to a `.3tz` here would measure our own conversion, not an archive a photogrammetry tool wrote, which
   is what this condition asks. **For the owner**: an archive from a customer or a vendor trial that may be used for a
   test, or a decision that a converted open mesh is enough.)*
   **PARTLY DISCHARGED 2026-12-09: a city's photogrammetry is served from a `.3tz` and drawn, after its tiles were
   upgraded by an open tool; no archive written as `.3tz` by a photogrammetry tool has been found, and the city's own
   tiles are not drawn as published.**
   - **The source.** The Métropole de Lyon publishes its 2023 photomesh (aerial imagery of 27 July to 18 August 2023,
     5.5 cm pixels, the whole metropolis) as 3D Tiles under the Licence Ouverte 2.0, which allows reuse with attribution:
     [data.gouv.fr dataset 6752312729bbdda4ba8f637f](https://www.data.gouv.fr/datasets/6752312729bbdda4ba8f637f),
     tileset `https://data.grandlyon.com/files/grandlyon/2023/mesh/tileset.json`. Searched besides, and not usable: the
     format's own pages and Cesium's samples (no city archive), Melbourne (OBJ and SLPK, not 3D Tiles), Ordnance
     Survey's sample (evaluation licence). The 2026-11-20 search above did not reach Lyon.
   - **The archive.** The whole tileset is 46,864 nodes (12,052 b3dm to depth 8, then 34,812 external tilesets). The
     part over Place Bellecour (4.8290-4.8330 E, 45.7570-45.7595 N) was kept as published — every tileset JSON on the
     way down with only the children whose region meets that box, every tile they name, unmodified, at the same paths
     (`D:\temp\n1209-3d-tools\tiles_subset.py`) — and packaged by CesiumGS's `3d-tiles-tools` 0.5.4 (Apache-2.0)
     `convert`, which writes the 3TZ index: **560,944,386 bytes, 916 nodes, 906 b3dm and 11 tileset JSONs.** Kept
     outside the repository (`D:\temp\n1209-3d-files\lyon`).
   - **Served.** Uploaded to the local fixture, it was kept as a file above the document limit (ADR-274), listed as
     `3DTiles Service`, found by the portal's `bbox` search around Lyon (condition 4), and `3DTilesServer/` served its
     tileset, its external tilesets and its tiles, 200 each.
   - **Not drawn as published.** In Studio's scene viewer on SDK 5.2 (headless Chrome, SwiftShader) it loaded as
     `integrated-mesh-3dtiles` and its view settled, but nothing was drawn and no error was raised; the SDK asked for two
     b3dm and stopped. Lyon's b3dm hold **glTF 1.0** (`KHR_binary_glTF`, `CESIUM_RTC`) with an empty feature table, the
     older form condition 2's box was not. Upgrading only the glTF to 2.0 inside the b3dm (`3d-tiles-tools upgrade
     --targetVersion 1.0`) drew nothing either. Nothing tells the person who added it ([D-546](../architecture-debt.md)).
   - **Drawn as 3D Tiles 1.1.** `3d-tiles-tools upgrade --targetVersion 1.1` (each b3dm to a glb, glTF 2.0, the RTC
     centre made a node translation), packaged the same way: 571,352,881 bytes, the same 916 nodes as 906 glb. Drawn:
     Place Bellecour, its façades and the Saône bank, textured, seen from 60° (screenshot outside the repository); to
     settle at that view the SDK asked for 25 entries (6 tileset JSONs, 19 glb, 33.4 MB).
   - **Still open, for the owner:** whether an archive packaged here from a city's published tileset, drawn after an
     open tool's upgrade, is what this condition asks — or an archive a photogrammetry tool itself wrote as `.3tz`
     is still owed (ArcGIS Pro's *Package 3D Tiles* writes one to the 3TZ specification,
     [Pro 3.4](https://pro.arcgis.com/ar/pro-app/3.4/tool-reference/data-management/package-3d-tiles.htm); which other
     tools do was not checked).
   - **Said where it is met, 2026-12-10 ([D-546](../architecture-debt.md) repaid).** An archive whose tiles hold glTF
     1.0 is still kept and served as it is; the server now reads its tileset and first tile (`TilesContent`: a glb's
     header version, a b3dm's or i3dm's embedded glb, a cmpt's first tile, a `.gltf`'s `asset.version`, following
     external tilesets as Lyon's root does) and says that the SDK will not draw it and that 3d-tiles-tools'
     `upgrade --targetVersion 1.1` then `convert` is what does — in the upload's answer (`contentWarning`), on the item
     page in Studio (which a 3D Tiles archive did not have until now: it said *"Studio has no page for yet"*), and on
     the scene viewer's layer row and status line, for a layer added or a saved scene reopened. Evidence:
     `TilesContentTests` (Host, 7) and `ATilesArchiveOfGltfOneSaysSoTests` (conformance), on b3dm the tests write.
     **This does not change the condition's state**: what is still open is the owner's question above, and Lyon's
     upgraded archive drawn on 2026-12-09 is already its partial evidence. A tileset added by an address elsewhere is
     not looked inside (the viewer cannot read another origin's tiles without its CORS), and a tileset of mixed content
     is judged by its first tile (`INFERRED`).
   **DISCHARGED 2026-12-10 — by the owner's decision** that the Lyon archive is enough (*"Lyon yeterli, kapat"*), asked with what it is: a city's photogrammetry, published openly as 3D Tiles, upgraded and packed into a `.3tz` by an open tool (3d-tiles-tools) rather than written as `.3tz` by a photogrammetry tool, which no public archive is (searched 2026-11-20). An archive from a customer or a vendor's trial is still the better test the day one arrives.
2. **3D Tiles 1.0 content** (b3dm): measured whether the SDK draws it, and the answer said where a 1.0 archive is
   added. *(Discharged 2026-11-07: an archive of the same box as b3dm in a 1.0 tileset was kept, served and loaded, and
   SDK 4.34 created no layer view for it. 1.0 content is not drawn, and adding one now says so. Drawing it is a
   conversion to glTF, or an SDK that draws b3dm.)*
   *(Answered again 2026-11-07 on SDK 5.2 ([ADR-281](ADR-281-owner-decisions-on-what-3d-left-partly-built.md) §4): the
   same archive is drawn. 1.0 content is drawn as 1.1 is.)*
3. **Gaussian splat**: the SDK 4.34 has `GaussianSplatLayer`. What it reads, and whether this server can host it the
   same way, needs its own measurement. *(Measured 2026-11-07: 4.34's published typings have no `GaussianSplatLayer`;
   a module of that name is on the CDN but not public API. Gaussian splat waits on the move to SDK 5.x, ADR-273's
   revisit trigger. ~~Deferred with that decision.~~)* *(Taken up again 2026-11-07, ADR-281 §5.2: on 5.2 the scene viewer adds a splat tileset as a
   splat layer, and Esri's sample is drawn. A splat archive of our own is refused, and is ADR-281 condition 2's rest.)* **DISCHARGED 2026-11-20**: the
   rest was done the same night, and this condition was not told. ADR-281 condition 2 is discharged:
   `GaussianSplatArchiveTests.A_splat_archive_is_served_and_drawn_as_a_splat_layer` uploads an SPZ archive this server
   wrote, serves it from `3DTilesServer` and draws it as a splat layer on SDK 5.2; it passed again on 2026-11-20 against
   the local fixture, with `TilesArchiveTests` beside it. **4.34 will not gain it**: checked 2026-11-20 on npm, the last
   4.34 release is `@arcgis/core@4.34.8` (2025-11-14), whose package holds `layers/GaussianSplatLayer.js` but no
   `GaussianSplatLayer.d.ts`, so the class is still not public API there; `5.2.7` (2026-11-19, the `latest` tag) has
   both. 4.34 stays what an address naming 4.x loads, without splats (ADR-281 §5.2).
4. **An archive's extent** from its root bounding volume, for the portal's `bbox` search. *(Discharged 2026-11-07 for a
   root `region`: `TilesetExtentAsync`, and `TilesArchiveTests` finds the archive by a box around it and not by one far
   away. A root bounded by a box or a sphere still has no extent, since placing it needs the root's transform.)*
   *(Discharged in full 2026-11-07: a box or a sphere has its eight corners placed by the root's transform, read in
   earth-centred coordinates as WGS 84 longitude and latitude; a volume whose corners are not near the earth's surface
   has no place and no extent, and corners across the antimeridian take the whole width.
   `ATilesetsExtentIsReadFromItsRootTests`: an east-north-up box at 29°E 41°N, a sphere in earth-centred metres at New
   York, a box with no place, and a region. The extent is the corners' and so a little larger than the volume, which
   for a search box is the right side to err on.)*
