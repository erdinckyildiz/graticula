# ADR-366 — graticula.js replaces the ArcGIS Maps SDK in every product page: OpenLayers draws 2D, CesiumJS draws scenes

| | |
|---|---|
| **Status** | `ACCEPTED WITH CONDITIONS` |
| **Confidence** | `HIGH` that Esri's terms do not allow the SDK in Graticula's pages · `MEDIUM` that CesiumJS covers the scene tools the SDK gave, without building some of them ourselves (condition 3) |
| **Decided** | 2026-12-25, **by owner decision.** The owner asked whether using the SDK could cause a licence problem. The answer was §4. The owner then asked whether we could write our own library (*"arcgis.js gibi graticula.js?"*), was offered A (an API of ours over OpenLayers for 2D) and B (the same API over CesiumJS for scenes), and answered *"A'yı ve B'yi al … Tamamını çevir. Ama şu anki repoyu da bir branchte tutalım. Graticula with arcgis diye"*. |
| **Supersedes** | [ADR-253](ADR-253-openlayers-draws-2d-and-the-maps-sdk-draws-scenes.md) (its scene half); reopens and closes [ADR-020](ADR-020-admin-console-and-service-status.md) §4's `VERIFY` |
| **Superseded by** | — |

---

## 1. Context

Graticula's pages loaded the ArcGIS Maps SDK for JavaScript from `js.arcgis.com` in four places on 2026-12-25 (v2.0.21):

| Page | What the SDK drew |
|---|---|
| `index.html` / `console.js` | Server's service preview map (`MapView`, `FeatureLayer`, `VectorTileLayer`) |
| `map.html` / `map.js` | The "ArcGIS SDK" page in Studio's app launcher |
| `scene.html` / `scene.js` | Scene Viewer: 37 SDK modules, the scene tools included |
| `experience.js` | Experience Builder's scene widget and every tool that runs on a scene |

Every other map was already OpenLayers ([ADR-253](ADR-253-openlayers-draws-2d-and-the-maps-sdk-draws-scenes.md)).

Two earlier decisions left the SDK's terms unread on purpose:

- [ADR-020](ADR-020-admin-console-and-service-status.md) §4 reasoned that *"loading the SDK from Esri's CDN is not redistribution"* and marked the SDK's terms `VERIFY`.
- ADR-253 §7 listed *"Esri keeps serving the SDK from `js.arcgis.com` on terms that allow this use"* as unverified.

The first argument is true about copyright and says nothing about **use**. Esri's terms restrict what the SDK may be used for, wherever its files come from. §4 is what those terms say.

## 2. Alternatives considered

### Alternative A — keep the SDK and read the terms generously

**Argument for.** Nothing to build. The SDK is the most capable ArcGIS client there is, and pointing it at this server is the strongest compatibility test available (ADR-020 §4).

**Argument against.** The terms in §4 are not ambiguous enough to read generously. A product whose users are people *"who cannot or will not enter into Esri licensing"* ([product-context.md](../product-context.md)) cannot make every deployment depend on Esri's licence.

### Alternative B — the SDK as an operator's option, off by default

**Argument for.** An operator who holds an Esri licence could switch it on.

**Argument against.** It does not cure B.1(i): the SDK would still be incorporated into a product that competes with Esri's. Footnote 63 also requires the application to be used with another Esri product, which the deployments this product is for do not have.

### Alternative C — ask Esri for written permission

**Argument against.** Graticula exists to replace ArcGIS Enterprise. Asking a competitor to permit that is not a plan.

### Alternative D — our own rendering engines, 2D and 3D

**Argument against.** OpenLayers is BSD-2-Clause and carries no licence problem, so replacing it gains nothing. A 3D globe engine is years of work, and CesiumJS (Apache-2.0) already reads I3S, 3D Tiles and ArcGIS tiled elevation.

### Alternative E — graticula.js: our API, OpenLayers and CesiumJS behind it (chosen)

**Argument for.** No Esri code in any product page. One place for what ArcGIS documents mean: a renderer, a popup, a web map, a web scene. The engines stay behind our API, which is [build-vs-adopt-policy.md](../build-vs-adopt-policy.md)'s tier-2 rule: no OpenLayers or Cesium type in graticula.js's signatures.

## 3. Counterarguments to the preferred option

- **The SDK found real defects.** It found four refused parameters the first time it was pointed here (ADR-020 §4), and it has kept finding them. ~~Losing it from the product does not lose it as a test: it stays in `tools/sdk-probe`, which is not shipped (condition 5).~~ It is lost as a test too, by the owner's decision of the same day (§7, INFERRED (b)): its probes are kept on branch `graticula-with-arcgis`, and compatibility with Esri's clients is checked from now on with the clients a customer runs outside this repository — ArcGIS Pro, ArcGIS API for Python, Field Maps — not with Esri code inside it.
- **Scene Viewer loses tools until they are rebuilt.** The SDK gave widgets for measurement, slice, shadow, line of sight, viewshed, elevation profile, volume, dimension, building explorer and weather. Cesium gives the primitives (clipping planes, shadow maps, `sampleHeight`, I3S filters); the widgets are ours to write. That is condition 3, and it is the largest cost of this decision.
- **CesiumJS is large.** The built library is tens of megabytes with its workers and assets. It is vendored rather than loaded from a CDN, for the reason ADR-020 §4b gave for OpenLayers: an air-gapped deployment works, and nobody outside learns that the server exists.
- **Cesium has its own service, Cesium ion.** Its default token, imagery and terrain come from Cesium's servers and their terms. graticula.js sets no ion token and asks Cesium for no default imagery, terrain or geocoder (condition 4).
- **ADR-253 offered *"Sahne için açık motor"* on 2026-10-31, and the owner chose the SDK.** That choice was made without §4. This ADR records the reversal; it does not pretend the earlier choice was not made.

## 4. Evidence

Read 2026-12-25 from Esri's own documents. The quotes are exact.

| Claim | Evidence | Source |
|---|---|---|
| The SDK is governed by Esri's product-specific terms | *"is subject to the terms outlined in the product-specific terms of use"* | [developers.arcgis.com/javascript/latest/licensing](https://developers.arcgis.com/javascript/latest/licensing/) |
| The SDK's E300 entry | *"ArcGIS Maps SDK for JavaScript (16; 63; 64)"* | [E300](https://www.esri.com/content/dam/esrisites/en-us/media/legal/product-specific-terms-of-use/e300.pdf), dated November 10, 2026 |
| A web application built with it must be used with an Esri product | 63: *"Value-Added Application for web deployment must be used in conjunction with other Esri Products."* 64: *"Third-party technologies may be used in conjunction with Value-Added Applications as long as the Value-Added Applications are always used in conjunction with other Esri Product(s)."* | E300, footnotes 63 and 64 |
| What a Value-Added Application is | *"an application developed by Customer for use in conjunction with the authorized use of any Software, Data, or Online Services."* | [E204CW](https://www.esri.com/content/dam/esrisites/en-us/media/legal/ma-translations/english.pdf), Attachment A, revised August 14, 2026 |
| No Esri code in a competing product | B.1(i): Customer will not *"Incorporate any portion of Esri Offerings into a product or service for third-party use that competes with the Esri Offerings"* | E204CW, Article B.1 |
| No revenue through an application that gives access to Esri software | B.1(l): *"Generate revenue by providing access to Software or Online Services through a Value-Added Application."* | E204CW, Article B.1 |
| Attribution is owed even without a map | *"Attribution is required for applications that either contain a map or do not contain a map."* | [developers.arcgis.com/javascript/latest/attribution](https://developers.arcgis.com/javascript/latest/attribution/) |
| No Esri basemap, key or hosted service was in use | `git grep` over `src/` for `arcgisonline.com`, `basemaps-api.arcgis`, `basemapstyles`, `services.arcgis.com`: no match | v2.0.21 |
| OpenLayers carries no such term | BSD-2-Clause, vendored since 2026-08-16 | [DEPENDENCY-LICENSES.md](../../DEPENDENCY-LICENSES.md) |
| CesiumJS carries no such term | npm `cesium` 1.148.1: `"license": "Apache-2.0"` | registry.npmjs.org/cesium/latest, 2026-12-25 |

This is a reading of Esri's text, not legal advice. The text leaves little room, and the decision does not depend on a finer reading of it.

## 5. Decision

1. **No product page loads the ArcGIS Maps SDK.** Product pages are everything served from `wwwroot` that a user of a deployment reaches.
2. **graticula.js** is a set of Studio's classic scripts under one global, `Graticula`. It reads ArcGIS documents (layer, renderer, label, popup, web map, web scene) and draws them:
   - **2D on OpenLayers.** It builds on what Studio already shares: `esri-symbols.js` (D-502), `vector-tiles.js` (D-605), and the ground rule in `ground.js`.
   - **Scenes on CesiumJS**, vendored under `wwwroot/cesium/`, with no ion token and no default imagery, terrain or geocoder.
   - Neither engine's types appear in graticula.js's API.
3. ~~**The SDK stays as a test tool.** It remains in `tools/sdk-probe` and in tests that check compatibility with Esri clients. These are not shipped.~~ **The SDK leaves the repository.** Owner, 2026-12-25: *"tools ve testlerden de kaldır."* The SDK's probe pages under `tools/sdk-probe` and their drivers are deleted, and the three console tests that placed a model through the SDK's `Mesh` are removed. Comments that cite a removed probe as the evidence for a measurement say that it is kept on branch `graticula-with-arcgis`, where it can still be read and run.
4. **`map.html` leaves Studio**, and the launcher no longer offers it. ~~It moves to `tools/sdk-probe/`.~~ It is not kept in the repository (point 3).
5. **`Graticula:MapSdkUrl` is no longer read.** A deployment that still sets it starts as before, because a key nobody reads is ignored: ADR-032 §5's promise that no deployment has to be reconfigured to start holds without keeping a dead setting. The Content-Security-Policy names no SDK origin.
6. **The snapshot branch `graticula-with-arcgis`** keeps v2.0.21, the last version with the SDK in its pages, at the owner's request.

## 6. Consequences

**Positive.**
- A deployment makes no request to Esri. Scenes work air-gapped.
- What an ArcGIS renderer or popup means is written once, for 2D and for scenes. **Made true for Studio's other 2D maps on 2026-12-25:** a web map's basemap rule (`basemapLayers`), OpenStreetMap's tiles (`osmLayer`) and a renderer with its legend rows (`rendererLook`) are graticula.js's, and dashboard.js — which wrote the basemap rule out three times — and experience.js call them, with the exb session's agreement. The dashboard and experience map widgets drew pixel for pixel as before. Two look alike and are not copies, so they stay: webmap.js's own OpenStreetMap layer, which carries a linked credit and its own stacking, and view.js's ground, which mutes Natural Earth by scale where `groundLayers` does not.

**Negative.**
- Scene tools must be rebuilt (condition 3).
- The image grows by Cesium's size.
- Two engines must be kept looking alike, which ADR-253 already accepted.
- **Found after v2.0.22 (2026-12-25), changed in v2.0.23.** A symbol is data, and Cesium draws what it is given.
  A saved scene on dev gave a 3D line a size of 20000, so each line was about 26,000 px wide on the ground. The GPU
  took seconds to draw each frame, and the tab froze on every drag. graticula-scene.js now caps pixel sizes: 64 px
  for a line, 256 px for a point or an icon. Sizes in metres are not capped. Cesium also returns an I3S building as
  its tile's content, not as a feature, so the building's pop-up reads its attributes with
  `getFieldsForPickedPosition`, as Cesium's own I3S picking does. Until this change no I3S pop-up opened in a scene.
- **Found after v2.0.23 (2026-12-26), not yet released.** An empty integer in an I3S building's attributes is
  stored as -2147483648 (or -32768), and the pop-up showed that number. It now shows an empty value, as ArcGIS does.
  A feature layer in a scene was read with one query, so it stopped at the server's `maxRecordCount`: dev's `tr_il`
  has 5,433 lines and the scene drew 1,000. The layer is now read page by page with `resultOffset`, ordered by its
  object id, up to 20,000 features. Past that it reports `truncated`, because a scene drawn as entities stops
  answering the mouse. A web tile layer asked for levels up to 22 whatever its tiles were. It now stops at its own
  `tileInfo`'s last level, or at 19 for OpenStreetMap, which answers z20 with a 404 that has no CORS header.

**State.** None. graticula.js is code in the browser; it stores nothing in the catalogue and holds nothing on the server. What a page draws is the web map or web scene document it already saved.

**Ports created.** `Graticula.MapView` and `Graticula.SceneView` are the seams. OpenLayers and Cesium objects stay inside them and inside the layer builders; a page that needs the engine object for something the API does not yet offer asks for it through `view.engine` and says so in a comment. Each such use is a gap in the API, not a licence.

## 7. Assumptions this decision rests on

| ID | Assumption | Status |
|---|---|---|
| — | ~~**INFERRED (a):** graticula.js is for Graticula's own pages for now. Whether third parties may build apps on it, and under what licence (the Graticula Community License forbids building on the product without permission, [ADR-180](ADR-180-the-outbound-licence-is-the-community-licence.md)), was asked and not yet answered.~~ **Decided 2026-12-25 by the owner: graticula.js is used inside Graticula** (*"graticula içinde kullanılacak"*). It is not offered to third parties as an SDK, so it has no public API to keep stable, no documentation owed beyond its own comments, and no licence of its own: it is part of the product and under the product's licence (ADR-180). | Confirmed |
| — | ~~**INFERRED (b):** the SDK in `tools/` and in tests is outside §4's terms because nothing there is deployed or given to third parties.~~ **Decided 2026-12-25 by the owner: the SDK leaves `tools/` and the tests too** (*"tools ve testlerden de kaldır"*, §5.3). | Confirmed |
| — | **INFERRED (c):** *"the SDK"* in that answer is the ArcGIS Maps SDK for JavaScript, which the question named. The probes in `tools/sdk-probe` that drive ArcGIS API for Python against this server, and the ArcGIS Pro harnesses, are clients a customer installs and runs, are not Esri code in this repository, and stay. | **Confirmed 2026-12-25 by the owner:** *"Kalsın arcgis python betikleri"* |
| — | CesiumJS reads this server's I3S, 3D Tiles and tiled elevation (LERC, [ADR-137](ADR-137-an-image-service-answers-lerc.md), [ADR-182](ADR-182-an-image-service-can-be-an-elevation-surface.md)) closely enough to draw them | **Measured 2026-12-25, after four corrections** (condition 2) |

## 8. Dependencies

**Depends on:** [ADR-020](ADR-020-admin-console-and-service-status.md), [ADR-180](ADR-180-the-outbound-licence-is-the-community-licence.md), [ADR-253](ADR-253-openlayers-draws-2d-and-the-maps-sdk-draws-scenes.md), [ADR-269](ADR-269-scenes-web-scenes-scene-packages-and-generated-i3s.md), [ADR-270](ADR-270-scene-viewer-to-arcgis-enterprise-parity.md), [ADR-361](ADR-361-studio-runs-and-builds-web-experiences.md).

**Depended on by:** —

## 9. Conditions

1. **No product page loads the SDK.** A test fails the build if `js.arcgis.com`, `esri/` module names or `surface.js` reappear under `wwwroot`. The only exception is a comment that explains why the SDK is gone. **DISCHARGED 2026-12-25:** `NoPageLoadsTheMapSdkTests` is that test, and a search of every served `.js` and `.html` outside `vendor/` for `js.arcgis.com`, `surface.js` and `esri/` module names finds nothing; nothing in `src` reads `Graticula:MapSdkUrl`. The test runs with the suite at release, not before (ADR-365 §5.6).
2. **Every layer type Scene Viewer opened with the SDK opens on Cesium**: scene layer (I3S), integrated mesh (3D Tiles), feature, imagery, elevation, GeoJSON, CSV, group, web tile. Each type is measured against this server. A type that cannot be drawn is named here with the reason. **DISCHARGED 2026-12-25:** every one of the nine is drawn — each alone in its own scene and all together in one, in Chrome against the fixture, the elevation service as the ground. None is named as undrawable. Getting there took four corrections, each recorded where it lives: Cesium sent no token with a scene layer's node pages (a change to `Cesium.js`); its elevation reader looped without end on a tilemap block not all one value, and built a Web Mercator service's level 0 from the service's extent, so a service smaller than the world drew nothing past its edge and nothing fine inside it (two more changes to `Cesium.js`); a masked-out height decoded as -3.4e38 and hid the whole globe (a change to its heightmap worker) — all four in [DEPENDENCY-LICENSES.md](../../DEPENDENCY-LICENSES.md); and this server's ImageServer `tilemap` refused the 128 by 128 block Cesium asks for from the seventh level, its ceiling now 16384 rather than 4096. A service published as a picture rather than as heights is refused as the ground and said so on the page, rather than stopping the scene.
3. **Every scene tool the SDK gave is rebuilt on Cesium or recorded here as not built, with the reason**: distance and area measurement, elevation profile, line of sight, slice, daylight and shadow cast, weather, viewshed, dimension, volume, building explorer, editor, time slider, Gaussian splat. This applies to Scene Viewer and to Experience Builder's scene widget. **Scene Viewer's half, 2026-12-25.** `graticula-scene-tools.js` (fb6b3f16) rebuilds distance and area, elevation profile, line of sight, slice, daylight and shadows, weather, viewshed, dimension, volume, building explorer, the editor's attribute and geometry edits, time, location and search on CesiumJS; each was driven in Chrome against the fixture's buildings. A Gaussian splat layer is drawn by Cesium's own 3D Tiles splat support, not by a tool. **Not built, and why:** *ShadowCast's accumulated hours of shadow* — Cesium draws the shadow of one moment, and summing them over a day is a renderer of its own; the daylight tool shows shadows at any chosen time instead. *Placing and moving a 3D object model from the browser* — that was the SDK's `Mesh`; the server still takes models by upload (ADR-280), and the three console tests that placed one were skipped with this reason and are now removed (§5.3). *Voxel layers* — Cesium's voxel primitive reads its own tileset format, not I3S voxels. **Experience Builder's half, 2026-12-25:** its scene widget, 3D Toolbox (Daylight, Shadow cast, Line of sight, Weather, Slice), Building Explorer, Elevation Profile, Fly controller, Select, Draw, Measurement, Legend, Layer List, Basemap Gallery, Search, overview and the Map widget's own tools are drawn by `graticula-scene-widgets.js` over the same tools (3eed01d5, ux round 93 c0616b80), each driven in Chrome against two test experiences on the fixture. The three skipped console tests are removed (§5.3). **DISCHARGED 2026-12-25.**
4. **No request leaves the deployment for Cesium's sake.** No ion token, no default base layer, terrain or geocoder. The CSP gains only what Cesium's workers need from the same origin. **DISCHARGED 2026-12-25:** every request the all-kinds scene made in Chrome went to the deployment itself or to `tile.openstreetmap.org`, the scene's own basemap — none to Cesium ion or any other Cesium address.
5. ~~**The SDK appears only in `tools/` and `tests/`.**~~ **The SDK appears in no file of the repository** but in comments that explain why it is gone and in `NoPageLoadsTheMapSdkTests`' list of what must not come back (§5.3). [DEPENDENCY-LICENSES.md](../../DEPENDENCY-LICENSES.md) says so, and the stale sentence that said the SDK was used only on a probe page is corrected. **DISCHARGED 2026-12-25** — `git grep` for `js.arcgis.com`, `@arcgis/core` and `esri/` module names over `src/`, `tools/` and `tests/` matches only those.
6. **The owner answers INFERRED (a) and (b).** **DISCHARGED 2026-12-25** — (a): inside Graticula only; (b): out of `tools/` and the tests too (§7). INFERRED (c), which reading (b) raised, is listed for confirmation and is not part of this condition.
