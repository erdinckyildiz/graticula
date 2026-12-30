# ADR-325 — A raster function chain is saved as a new image service

| | |
|---|---|
| **Status** | `ACCEPTED WITH CONDITIONS` |
| **Confidence** | `MEDIUM` — the REST door is Esri's documented `GenerateRaster` and the arithmetic is the server's own (ADR-136, ADR-151, ADR-156); the job model, the limits and the privilege are this ADR's, and the points marked INFERRED (§5.11) are not settled by any document read |
| **Decided** | 2026-12-08, **by owner decision**. Asked how band 2's raster analysis should be met, the owner answered *"Sonucu yeni görüntü servisi olarak yaz"* — write the result as a new image service. **That a raster analysis result is saved as a new hosted image service is the owner's. The function set, the door, the job model, the limits and the privilege are this ADR's.** |
| **Supersedes** | — |
| **Superseded by** | — · **Extended by [ADR-395](ADR-395-a-registered-python-function-is-a-raster-function.md)** (2026-12-30): a chain may also name functions that an organization registered |
| **Reopens** | [ADR-281](ADR-281-owner-decisions-on-what-3d-left-partly-built.md) §5.4's last two sentences: *"A result saved as a new image service is not part of this decision. It would need a raster write path the server does not have."* ADR-281 is amended with a pointer here and is otherwise unchanged. |

> Status values: `DRAFT`, `REQUIRES PROTOTYPE`, `REQUIRES BENCHMARK`,
> `ACCEPTED`, `ACCEPTED WITH CONDITIONS`, `REJECTED`, `DEFERRED`, `REOPENED`.
> Confidence: `HIGH`, `MEDIUM`, `LOW`.

---

## 1. Context

An image service here already answers raster functions on the fly: `renderingRule` on `exportImage`, `identify`,
`getSamples` and the tile routes applies Hillshade, Slope, Aspect (ADR-136), NDVI, BandArithmetic, ExtractBand
(ADR-151), Clip, Remap, Mask, Statistics and Arithmetic (ADR-156), all in `RasterFunction.cs`, one function at a time.
ADR-281 §5.4 put terrain analysis in the scene editor on that, and said in so many words that **keeping** a result was
not decided: there was no raster write path.

ArcGIS Enterprise's answer is the Raster Analysis service: a GPServer at `…/RasterAnalysisTools/GPServer` whose
`GenerateRaster` task takes a raster function chain and writes its output as a new hosted imagery layer. Map Viewer,
ArcGIS Pro's portal tools and the ArcGIS API for Python (`arcgis.raster.analytics.generate_raster`) find it through
`portals/self` → `helperServices.rasterAnalytics`. The [Enterprise 12.2 comparison](../research/enterprise-12-2-gap.md)
lists it in band 2, group 4.

What exists to build on, read in the code on 2026-12-08:

- **The functions** — `RasterFunction.Apply` over a `CoverageWindow`, with the margin each needs (`Margin`), the
  bands its result has (`ResultBandsFor`) and the parser of ArcGIS's argument names (`TryParseRule`), which refuses a
  chain by name rather than half-applying it.
- **A job model** — the Spatial Analysis Service (ADR-222): `IAnalysisStore` runs beside job rows of kind
  `analysis.run`, the documented `submitJob`/`jobs/{id}`/`results`/`inputs`/`cancel` shape in `AnalysisEndpoints`,
  a lease the runner renews, and a reclaim that **fails** a lost run rather than running it again
  (`JobRerun.RefusedByTheStore`).
- **A publish path for a raster the server did not receive by upload** — `CoverageAdminEndpoints.PublishProducedAsync`
  (D-324): a file opened first in the import reader's process (ADR-009), measured, given overviews (ADR-139), registered
  as a private image service of its owner, counted against the organisation's tool-output quota (D-325).
- **A GeoTIFF writer** — `GeoTiffWriter`, one uncompressed strip from an array in memory: fit for an export bounded by
  the request ceiling, not for a 10 000 × 10 000 result.

## 2. Alternatives considered

### Alternative A — `GenerateRaster` on the existing job model, written in blocks (chosen)

A new GPServer at ArcGIS's address with the one task `GenerateRaster`, its parameters as Esri documents them, its job
resources the Spatial Analysis Service's (ADR-222), and its runs carried by the same runner as a task of
`analysis.run` — no new job kind, so no migration. The chain is computed block by block over the first input's grid,
each block read with the margin the chain needs, and written into a tiled, compressed GeoTIFF that is then published
through the D-324 path.

**For.** Every client that knows ArcGIS's raster analysis can find it and call it; the job semantics (status words,
cancel, owner-only, restart fails the job) are already tested; the functions are the ones the image service already
draws, so a saved result and a drawn one cannot disagree.

**Against.** It shares the analysis runner's one-at-a-time queue: a long raster job delays a buffer.

### Alternative B — a Studio-only "save as" that writes the current `exportImage` answer

**For.** Small: the export already writes a GeoTIFF.

**Against.** Bounded by the export ceiling (an image of a few thousand pixels), not callable by any ArcGIS client, and
a second door for the same act. Rejected.

### Alternative C — a raster job kind of its own (migration) with its own runner

**For.** A raster job would not wait behind a feature analysis, and could have its own concurrency.

**Against.** A migration, a sixth job kind's re-run declaration and a second poller for a queue nobody has measured
contending (ADR-011's own warning against building the queue before the evidence). Recorded as the revisit trigger.

### Alternative D — GDAL (`gdal_calc`, `gdaldem`) in the import reader's process

**For.** Battle-tested numerics, every format.

**Against.** Surface derivatives and the calculator are cartographic logic (Tier 1, CLAUDE.md §4), and the server
already computes them; a second implementation would answer a saved slope differently from a drawn one. Rejected.

## 3. Counterarguments to the preferred option

- **A function chain is more than the image service accepts.** `TryParseRule` refuses Hillshade over Mask, and here a
  chain is the point (Remap over Slope is *the* classic suitability step). The chain is assembled here from one-function
  rules, each parsed by `TryParseRule` with its `Raster` argument taken out, so every function's arguments are read by
  the one parser — but the chain's own semantics (margins add up; a surface over a derived band) are new code.
- **Sharing the analysis queue** means a 10 000 × 10 000 slope holds the server's only analysis slot for its duration.
  §4 measures how long that is.
- **The first input's grid** is ArcGIS's `FirstOf` default for `RasterCalculator`'s `ExtentType` and `CellsizeType`;
  `IntersectionOf`/`UnionOf` are refused, not approximated.

## 4. Evidence

| Claim | Evidence | Source |
|---|---|---|
| `GenerateRaster`'s URL, parameters (`rasterFunction`, `functionArguments`, `outputName`, `outputRasterProperties`, `context`, `f`) and its result `outRaster` `{itemId, url}` | Esri's page, read 2026-12-08 | [Generate Raster](https://developers.arcgis.com/rest/services-reference/enterprise/generate-raster/) |
| `outputName` forms: `{"serviceProperties":{"name":…},"itemProperties":{"folderId":…}}`, `{"itemId":…}`, `{"url":…}` | the same page | ibid. |
| The service URL is read from `portals/self` → `helperServices.rasterAnalytics.url` | Esri's page, read 2026-12-08 via search result text (the developers.arcgis.com copy of the overview answered 404 to the fetch; the text is mirrored on Esri-hosted help copies) | [Raster analysis introduction](https://developers.arcgis.com/documentation/spatial-analysis-services/raster-analysis/introduction/) |
| Running raster analysis takes *create, update and delete content*, *publish hosted features* and publisher privileges | Esri's page, read 2026-12-08 | [Get started with the Raster Analysis service](https://developers.arcgis.com/rest/services-reference/enterprise/get-started-with-the-raster-analysis-service/) |
| A chain is a function object in another's `Raster` argument; `RasterCalculator` takes `InputNames`, `Expression`, `Rasters`, `ExtentType`, `CellsizeType` | Esri's page, read 2026-12-08 | [Raster function objects](https://developers.arcgis.com/rest/services-reference/enterprise/raster-function-objects/) |
| The job resources and status words | as ADR-222 read them | [docs/research/gp-research.md](../research/gp-research.md) |
| Peak memory and time on a 10 000 × 10 000 DEM | **Measured 2026-12-08** on the development machine (Windows 11, Debug build, the fixture's PostgreSQL on the same disk) over a generated Float32 DEM in EPSG:3857, 10 m cells, uncompressed and tiled 512 × 512 (419 MB), uploaded through `/admin/coverages/upload` (19 s). Each figure is the whole job — submit to `esriJobSucceeded`, so it includes the overviews and the registration — with the server's working set sampled every 100 ms: **Slope 92.1 s, working set 191 → 263 MB (+72 MB), private bytes +83 MB**; Hillshade 70.4 s, +18 MB; RasterCalculator `a * 2 - 100` 53.3 s, +49 MB. The slope at three cells matched the analytic slope of the generating surface to four decimals (1.8758°, 3.2651°, 2.1292°). The result file is 388 MB with a 91 MB overview file: deflate does little for a float slope. Memory is bounded by the block, as §5.5 intends; time is about 1 µs a cell. | scratchpad `bench.py`, `ident.py`; the DEM is `D:\temp\g4r-bench\dem10k.tif` (`makedem.py`) |
| The ArcGIS API for Python's `generate_raster` asks the portal's `createService` with `outputType=imageService` first, reads and titles the item it is answered, passes its id as `outputName.itemProperties.itemId`, and after the job updates that item's `properties` and deletes its placeholder | Observed 2026-12-08 against the fixture, every request logged by patching `requests` in the client (no source read): `arcgis` in `D:\temp\arcgis-env` | §5.12, D-523 |
| **Why the Python API's bookkeeping arrived without a token (D-523)**: it did not leave without one. Its `EsriBuiltInAuth` — the handler a password sign-in to a portal installs (`gis/_impl/_con/_connection.py` 614) — adds `X-Esri-Authorization` to every request (`auth/_auth/_token.py` 856–858), and its response hook `handle_401` (883–917) answers **any HTTP status from 400 to 499** by sending the same request again with the header removed and the address remembered in `_no_go_token`. The tokenless `update`, `portals/self/roles`, `items/{id}/data` and layer-form `submitJob` seen on 2026-12-08 were each that resend, after this server had refused the signed-in request with a 4xx status: `update` 400 *Item does not exist* (an image service's item was not one the portal update could reach), `roles` 404 (no route), `data` 400 (a promised id unknown to it), `submitJob` 400 (the function refused). Nothing this server advertised made the client drop the token | Observed 2026-12-10 with every request logged at `HTTPAdapter.send`, both attempts visible: each refused signed-in request is followed by the same request with no token; the client source read in `D:\temp\arcgis-env` (`arcgis` 2.4.3) | §5.13, D-523 |
| After §5.13, the dictionary form (`generate_raster({...}, function_arguments={"Raster": {"url": …}})`) and the layer form `remap(slope(layer)).save(name)` both run end to end and return the image service's `Item`, with **no request leaving without the token** after sign-in. `generate_raster(layer)` with a layer rather than a function is not a layer form: the client sends `str(layer)` under the task's `GPString` and then reads `resp["jobId"]` without looking for an error (`geoprocessing/_tool.py` 826–831), so any refused submission raises `KeyError: 'jobId'` there, from ArcGIS as from here | Observed 2026-12-10 against the fixture | §5.13, condition 4 |
| The Maps SDK for JavaScript's `ImageryLayer` draws a result | Observed 2026-12-08, SDK 4.31 in headless Chrome (swiftshader): the layer loaded (`pixelType` f32, wkid 3857), asked `/`, `keyProperties`, `histograms`, `rasterFunctionInfos`, `exportImage` (LERC) and `identify`; its pixel block was 700 × 700 valid cells from 0.0155 to 3.435 degrees, and `identify` at cell (5000, 5000) answered 1.875761866569519 — the analytic 1.8758 | scratchpad `sdkimagery.py`, `D:\temp\g4r-bench\sdk-slope.png` |
| A server stopped mid-run fails the job | Observed 2026-12-08: a 10k slope submitted, the fixture stopped 12 s in while `esriJobExecuting`, started again; the job read `esriJobFailed` 61 s later, the lease's reclaim. Its half-written 129 MB file stayed among the tool outputs under a finished file's name — repaired (§5.6) | scratchpad `restart.py` |

## 5. Decision

1. **The service.** `GET|POST /rest/services/System/RasterAnalysisTools/GPServer`, one task, `GenerateRaster`,
   asynchronous only; `execute` says so. Any other task name ArcGIS's service has (`CalculateDensity`, `Classify`, …)
   is 404 naming the one task here. `portals/self` names it in `helperServices.rasterAnalytics` (`{url}`), added beside
   the other helper entries.
2. **The parameters, as documented.**
   - `rasterFunction` — required. A keyword (`Slope`) or a JSON function object, possibly a chain. The contents of an
     `.rft.xml` file are **refused by name**.
   - `functionArguments` — with a keyword, the function's own arguments, `Raster` (and `Rasters` for the calculator)
     naming its input; with a function object, only the variables its leaves name (`"$$"` is `Raster`); anything else
     is refused by name.
   - `outputName` — required: `serviceProperties.name` (the image service's name, letters, digits, `_` and `-`, up to
     40; spaces become `_`, as ADR-222 §5.8), and `itemProperties.folderId`, which must be one of the caller's folders.
     `{"itemId":…}` and `{"url":…}` — writing into an existing item or service — are **refused by name**.
   - `context` — `extent`, in the first input's own reference, trims the output grid to the whole cells it covers
     (*corrected 2026-12-08 while building it: this said WGS 84 was accepted too; it is not — an extent in any other
     reference is refused by name, D-521*); `outSR` is accepted only when it is the input's own reference, otherwise refused by
     name; `cellSize`, `snapRaster`, `mask` and any other key are refused by name. `parallelProcessingFactor` and
     `processorType` are accepted and do nothing, since they change how fast, not what (INFERRED).
     *(Amended 2026-12-10, D-521 repaid: `context` is read as Esri's raster analysis environment pages define it —
     [extent](https://developers.arcgis.com/rest/services-reference/enterprise/extent-ra/),
     [outSR](https://developers.arcgis.com/rest/services-reference/enterprise/output-spatial-reference/),
     [cellSize](https://developers.arcgis.com/rest/services-reference/enterprise/cell-size/),
     [snapRaster](https://developers.arcgis.com/rest/services-reference/enterprise/snap-raster/) and
     [resamplingMethod](https://developers.arcgis.com/rest/services-reference/enterprise/resampling-method/), read
     2026-12-10. `extent` may be in any reference and is carried into the result's; `outSR` is any reference the
     projection engine knows; `cellSize` is a number of the result's units, `"MAXOF"`, or `{"url"}` naming an image
     service whose cell is taken; `snapRaster` is `{"url"}`; `resamplingMethod` is `NEAREST`, `BILINEAR` or `CUBIC`, each
     refused by name otherwise. `mask` and any other key are still refused by name.)*
   - `outputRasterProperties` — refused by name when it is not empty: the server keeps no key properties on an image.
   - A request input is one of this server's image services the caller may read: `{"url": ".../ImageServer"}`, the
     bare URL, or `{"itemId": …}`. ~~A mosaic of several images is refused for now (D-520).~~ *(Amended 2026-12-10, D-520 repaid: a mosaic is read as its service draws it with no `mosaicRule` and no `time` — its own order, ZOrder first — through the reader its exports use; the cell limit applies to the mosaic's grid. GenerateRaster takes no rule of its own for an input (INFERRED).)*
3. **The functions.** Everything `RasterFunction.cs` computes — **Slope** (degrees, percent), **Aspect**,
   **Hillshade**, **Remap**, **Clip**, **Mask**, **Arithmetic**, **BandArithmetic**, **NDVI**, **ExtractBand**,
   **Statistics** — read by `RasterFunction.TryParseRule`, and **RasterCalculator** (map algebra over one or more
   inputs, `InputNames` + `Expression` + `Rasters`), whose expression is read by `BandExpression` with each input name
   standing for a band: numbers, the four operations, unary minus and parentheses. No function is implemented a second
   time. A chain nests through `Raster`; the calculator's `Rasters` may themselves be chains. Clipping by extent is
   `context.extent`; by polygon is `Clip`.
4. **The output grid** is the first input's own, at full resolution, trimmed by `context.extent` when given. Every
   other calculator input ~~must be in the same reference (refused by name otherwise, D-521) and~~ is sampled at each output
   cell's centre, nearest neighbour; outside it the cell has no value. `ExtentType`/`CellsizeType` other than `0`
   (`FirstOf`) are refused by name. *(Amended 2026-12-10, D-521 narrowed: an input in another reference is no longer
   refused. Each block's cell centres are carried into that input's reference through a control grid of about one point
   per 64 cells, projected by `IProjector` in one batch per block and interpolated between — `CoverageWarp`, whose error
   ADR-043 condition 2 measured — and sampled there, nearest neighbour (`WarpedGridSource`). An image with no reference is
   still refused beside one with a reference. Nearest neighbour is kept for the reason `CoverageWarp` gives: the file
   does not say whether a surface is continuous or classified (INFERRED). `outSR`, an extent in another reference,
   bilinear or cubic resampling, `cellSize` and `snapRaster` remain D-521.)* *(Amended again 2026-12-10, D-521 repaid:)*
   **When `context` names no `outSR` other than the first input's, no `cellSize` and no `snapRaster`**, the grid is the
   first input's as above — every run written before keeps its grid. **Otherwise the result has a grid of its own**:
   its reference `outSR` (the first input's when not given); its cell `cellSize`, or the first input's carried into
   that reference — the square that keeps the image's count of cells over its ground carried across (INFERRED, the size
   GDAL's warp suggests), `MAXOF` the largest of the inputs' cells so carried; its extent `extent` carried into that
   reference, or the first input's; with a `snapRaster` (which must be in the result's reference, refused by name
   otherwise — INFERRED) the extent's edges moved outward onto the snap raster's cell corners, as its page says, and
   without one its lower-left corner the extent's (INFERRED from Esri's analysis-environment help). Every input, the
   first included, is then read onto that grid: in the same reference by its cell positions, in another through the
   warp above, **sampled by `resamplingMethod`** — nearest; bilinear, the four nearest centres weighted by distance; or
   cubic convolution over sixteen, Keys' kernel with a = −0.5 (INFERRED: the page says *"a smooth curve through the 16
   nearest input cell centres"*), one sampler for all (`GridSampler`). A cell with no value is never averaged in: a
   position whose kernel would take one takes the nearest cell's value instead (INFERRED). **A grid at least two of an
   input's cells coarse reads that input's coarsest overview no coarser than a grid cell**, as an image service draws a
   small-scale request, so a far finer input is no longer read whole under each block (INFERRED; an input with no
   overviews still is). Nearest stays the default, as the page says. ~~**The default cell is still the first input's**,
   where Esri's cell-size page says *"the largest cell size of all the input rasters"*: kept so that no run submitted
   before changes its answer, with `MAXOF` there for a caller who wants the documented default (INFERRED, for the
   owner).~~ *(Amended 2026-12-11 by owner decision, answering item n below: "Esri gibi MAXOF".)* **With no `cellSize`
   the cell is the largest of the inputs' cells, each carried as above** — Esri's documented default, `MAXOF`. The first
   input's own grid is still kept when that largest cell is the first input's own (one input, or inputs of one cell
   size in its reference) and nothing else asks for a grid; a run whose inputs differ in cell size now gets the coarser
   grid, which is the answer a run submitted before this day does not reproduce.
5. **Running.** A submission is checked at once (inputs readable, the chain parsed and fitted to each input's bands,
   the name free, the size within the limit) and written as a run of task `GenerateRaster` in job kind
   `analysis.run`; the Spatial Analysis runner hands it to the raster runner. *(Amended 2026-12-10, D-524 repaid: the
   runner has two slots, one for GenerateRaster runs and one for every other analysis, each claimed by the subject of
   the job (`JobSubjectFilter`), so a member's buffer no longer waits behind another member's raster, nor the other way
   round; two of the same kind still run one at a time per server. A feature analysis is a statement in the datastore
   and a raster run is bounded by its block, so the second slot adds no budget of its own: measured on the fixture, the
   server's peak private bytes were 142 MiB with a 6144² slope running alone and 127 MiB with that slope and a
   `CreateBuffers` running together. `A_spatial_analysis_is_not_queued_behind_raster_runs` submits two slopes and then a
   buffer, which finishes while the second slope is unfinished; with one slot (the control, run by hand) the buffer
   waited 41 s behind both.)* The chain is computed in blocks of
   512 × 512 output cells, each read with the margin the whole chain needs (the sum of each step's `Margin`), so memory
   is bounded by the block, not the raster. Progress is written as the blocks pass; cancellation is read between
   blocks and the half-written file removed. A restart is the store's reclaim: the lease lapses and the run is failed
   with the reclaim's sentence, never forgotten and never run twice (`JobRerun.RefusedByTheStore`, ADR-222).
6. **The file** is a tiled (512 × 512) GeoTIFF, deflate-compressed, written by this server (`TiledGeoTiffWriter`,
   beside `GeoTiffWriter`, for the same reason: what is written is small and fixed). Its bands are the chain's result
   bands: 32-bit floats for every function that derives values; the input's own sample type and no-data value for
   Clip, Mask and ExtractBand. *(Corrected 2026-12-08: a float result's no value is written as `float.MinValue`, not
   NaN, because the image service's document carries `noDataValue` as a JSON number and JSON has no NaN — an output
   with NaN answered its own document 500, which is D-522 for every other NaN-nodata GeoTIFF.)* **The file is written
   under `<name>.tif.writing` and renamed when whole**, so a server stopped mid-write leaves a file nothing mistakes for
   a finished one; a later run removes such a file once it is a day old.
7. **Publishing** is D-324's path, split so it takes a file the server wrote itself: under the tool-outputs directory
   (so it counts against the organisation's tool-output quota, D-325), opened first in the import reader's process,
   given overviews, registered as `hosted/<name>`, **private, owned by the caller**, its item moved into `folderId`
   when one was given, audited as `coverage.raster-analysis`. The result parameter is `outRaster`,
   `{"itemId": …, "url": ".../ImageServer"}`, as Esri's page shows it.
8. **Limits.** An output of at most **250 000 000 cells** (a 15 800-pixel square) — refused at submission with the
   size, never silently shrunk; each input image within the same ceiling; a chain of at most 8 functions and 8
   calculator inputs; **at most 2 unfinished `GenerateRaster` runs per member**, the third refused with the count; one
   run at a time per server (the analysis runner's). Cancellation by `jobs/{id}/cancel`, as ADR-222.
9. **Who may run it**: a signed-in member whose role may publish (`content:publishFeatures`), the privilege uploading
   an image service already takes. ArcGIS's own raster analysis privilege is not in this server's role model
   (INFERRED, §5.11).
10. **Studio.** An image service's page offers **Save as new layer**: a function (Slope, Aspect, Hillshade, Remap,
    Calculate), its arguments, a name; it submits `GenerateRaster`, shows the job's status in a live region and links
    to the new item when it succeeds. *(Built as `raster-save.js`; "Arithmetic" became the calculator over this layer,
    `r`, which is the same arithmetic with one input.)*
11. **INFERRED** — not settled by the owner's answer, Esri's documentation or an earlier ADR:
    a. The privilege (§5.9): `content:publishFeatures`, not a raster analysis privilege of its own.
    b. Sharing the analysis runner's queue and its one-at-a-time (§5.5), and the per-member cap of 2 (§5.8).
    c. The ceilings: 250 million cells, 8 functions, 8 inputs (§5.8).
    d. `parallelProcessingFactor` and `processorType` accepted and ignored (§5.2).
    e. `"$$"` as the only leaf variable of a function object, bound to `functionArguments.Raster` (§5.2).
    f. The output's folder `hosted` and private sharing, as every analysis and upload here starts (§5.7).
    g. Nearest-neighbour sampling of a calculator's second and later inputs (§5.4).
    h. Holding `createService`'s promise in memory, for an hour, at most 20 per member (§5.12): a restart forgets it,
       and the client then asks again.
    i. Naming `premium:publisher:rasteranalysis` in the caller's `privileges` beside `premium:user:spatialanalysis`
       for whoever may publish, because the Python API reads it before it offers the tools (§5.9).
    j. `outRaster.itemId` is the promised item's id when `outputName` named one, and an update or delete of that id
       reaches the image service's own item (§5.12): the Python API reads, updates and then deletes "its" item, which
       on ArcGIS only makes sense if the promised item *is* the result. Not documented; inferred from the client's flow.
12. **The portal's empty image service** *(added 2026-12-08, when the Python API was observed — §4)*. The portal's
    `content/users/{me}/createService` with `outputType=imageService` and `createParameters.name` promises that name
    to the caller: it answers in the shape a created service is answered (`itemId`, `serviceurl`, `type` *Image
    Service*), and **nothing is made** — a name already an image service is 409, a 21st promise is 429. The promised
    item reads as an image service item with nothing in it; `update` takes its own title and its summary, description
    and tags (kept, and given to the image service when it is written) and refuses any other key by name; `delete`
    withdraws the promise. A `GenerateRaster` whose `outputName` carries `itemProperties.itemId` must name a live
    promise of the caller's for the same name, else it is refused by name; the run writes the image service, and the
    promised id then reads as its item. The promise is held in memory (INFERRED h): nothing is written to the database
    for a thing that may never exist.

13. **What the Python API reads and writes around a run is answered to the signed-in member** *(added 2026-12-10, D-523 —
    §4)*. An image service's item is reachable by the portal's item `update` as its service's: its summary, description,
    tags, credits, terms and categories are written as a feature service's are, `properties` is passed over as every item
    update here passes it over, and a title other than its name is refused by name, because the item is titled with its
    name and a title kept on the service would never be read back. `items/{id}/data` of a promised id is an image service
    item's, `{}`. `portals/{id}/roles` lists the organisation's roles. A refusal of a signed-in member's `submitJob` is the
    GP error shape with HTTP 200; one with no identity keeps 401. `functionArguments` sent as JSON `null` is no arguments,
    and a layer printed as text is refused naming `save()`. **No write is accepted without an identity**: every change is
    the client's own signed-in request, answered.
14. **INFERRED** (2026-12-10, not settled by a document read; for the owner to confirm):
    k. HTTP 200 for a signed-in member's refused submission (§5.13). Esri's pages do not state a status; the client's
       `handle_401` resends every 4xx without its token, which is a design only a client written against servers that
       answer a refused parameter with 200 can afford. *(2026-12-10: measured — ArcGIS's portal and a public ArcGIS
       Server answer their refusals with HTTP 200, anonymously; the rule is now every ArcGIS JSON face's for a caller
       signed in by `X-Esri-Authorization`, [ADR-329](ADR-329-a-signed-in-arcgis-clients-refusal-is-an-http-200.md), D-563.)*
    l. Which roles `portals/self/roles` lists: `viewer`, `data_editor` and every role an administrator made, not `user`,
       `publisher` or `administrator`. Esri's page says the resource "lists the organization's custom roles" and its
       example names Viewer and Data Editor, which ArcGIS calls pre-built custom roles; its three built-in roles are
       read as `org_user`, `org_publisher` and `org_admin`, as this server reports its own three. A role's id is its name,
       `created` and `modified` are left out because no role keeps them, `returnPrivileges=true` is refused by name, and
       a caller with no identity is refused.
    m. An image service item's title refused rather than written (§5.13), and `properties` passed over, not kept.
15. **INFERRED** (2026-12-10, D-521; not settled by a document read; for the owner to confirm):
    n. ~~The default cell size the first input's, not the largest of the inputs' as Esri's cell-size page says (§5.4).~~
       *(Reversed 2026-12-11 by owner decision: the default is MAXOF, as Esri's page says — §5.4.)*
    o. A cell carried into another reference as the square that keeps the image's count of cells over its ground.
    p. A snap raster only in the result's reference; without one, the extent's lower-left corner anchors the grid.
    q. Cubic convolution with a = −0.5; a cell with no value never averaged in, the nearest cell's value taken instead.
    r. A grid two or more input cells coarse read from the input's overview, for every method.

**Confirmed by the owner 2026-12-08**, as a whole, in answer to a question that named the content:publishFeatures privilege, one run at a time on the server and at most two unfinished runs per member among the band's choices: *"Onaylıyorum"*. The items marked `INFERRED` above stand as decided; the marking is kept as the record of how each was reached.

**Confirmed by the owner 2026-12-09** (*"Hepsi yazıldığı gibi"*), the night's further INFERRED choices, made while
narrowing D-524 and repaying D-531 and D-522: a job is finished as Cancelled only when its kind is `analysis.run` or
`tool.run`, so a seed or an export sent that state is left unchanged; a GenerateRaster job reports its percent as the
documented step progressor, `{type: "step", message: "N% done", percent: N}`; an image whose no-data value is NaN or
infinite leaves `noDataValue` out of its service document rather than failing it.

**Confirmed by the owner 2026-12-10** (*"Hepsi yazıldığı gibi"*), §5.14 (k)–(m), asked with what each is: a signed-in member's refused GenerateRaster submission answered with HTTP 200 and the code in the body, a caller with no identity still 401; `portals/self/roles` listing only the custom roles, a role's id its name, `returnPrivileges` refused; an image service item's title refused rather than written, and `properties` passed over. The marking is kept as the record of how each was decided.

## Conditions

1. **The chain's values checked by hand.** Unit tests over a small known raster: slope, aspect, hillshade, remap over
   slope, the calculator over two inputs, clip, and a chain whose margin is two — each value worked out on paper. **DISCHARGED
   2026-12-08** — `RasterChainTests` (Graticula.Core.Tests): slope 45° inside a 10 m plane rising 10 a cell and
   atan(0.5) on its edge, aspect 270, hillshade 255 · cos 45°, remap over slope, `a + b` over a coarser second grid,
   no value through the calculator, clip, blocks equal to the whole for a chain of reach two, the refusals; and
   `TiledGeoTiffWriterTests` reads what the writer wrote back through the server's own TIFF reader.
2. **The door end to end.** A conformance test: `submitJob` → the job succeeds → `outRaster` names a new image service
   that answers `exportImage` (`format=tiff`) and `identify` with the computed values; a refused parameter answers by
   name; another member cannot read the job. **DISCHARGED 2026-12-08** — `GenerateRasterConformanceTests`: Remap over
   Slope identifies 1/2/1 at the hand-worked cells, `exportImage` answers a TIFF, `dem * 2 - 100` trimmed by
   `context.extent` is 4 × 4 and identifies 200 and 240, five refusals each name what they refuse, and the
   createService promise of §5.12 is read, titled, refused for another name and fulfilled. *The last clause was tested
   as "no job under the Spatial Analysis Service's address, nor to someone signed out"*, which is what the shared job
   routes guard; another member's read is `OwnRunAsync`'s, as ADR-222's tests have it.
3. **Measured.** Peak working set and elapsed time for a slope over a generated 10 000 × 10 000 Float32 DEM, written
   into §4. **DISCHARGED 2026-12-08** — 92.1 s, +72 MB working set (§4).
4. **A real client: the ArcGIS API for Python.** `arcgis.raster.analytics.generate_raster` against a fixture makes the
   new imagery layer. ~~**PARTLY DISCHARGED 2026-12-08** — with the dictionary form of the function the API's request
   sequence runs here end to end (§5.12): the job succeeds and the image service is made, in the caller's content.
   The client then sends its own `item.update(properties=…)` with no token and raises when it is refused, and the
   layer form `generate_raster(remap(slope(layer)))` is sent as `str(layer)`: [D-523](../architecture-debt.md).~~
   **DISCHARGED 2026-12-10** — `arcgis` 2.4.3's `generate_raster` with the dictionary form, and the layer form
   `remap(slope(layer)).save(name)`, each make the image service and return its `Item` (type *Image Service*) without
   raising, every request after sign-in carrying the token. The "unauthenticated" requests were the client's own resend
   of a request this server had refused with a 4xx status (§4, §5.13); each refusal is now an answer.
   `GenerateRasterConformanceTests` asserts what the client sends afterwards: the `properties` update under the promised
   id, its tags read back, a title refused, `data`, `roles`, and refusals answered 200 with their code.
5. **A real client: the Maps SDK.** An `ImageryLayer` on the result draws in a headless browser. **DISCHARGED
   2026-12-08** — SDK 4.31, the 10k slope drawn and identified (§4).
6. **The Studio screen** at phone (390 px) and desktop width, reviewed by the ux-designer agent. **DISCHARGED
   2026-12-08** — the first review rejected it (a decimal keypad on the expression, errors indistinguishable from
   progress, a live line repeating itself every two seconds, a redraw losing what was typed); each was repaired and
   driven again in headless Chrome at 1280 and 390 px, the error state included. ~~Cancel while running is not offered.~~ *Amended 2026-12-09 (D-524):* the panel offers **Cancel run** while the server knows the job and it is unfinished (`jobs/{id}/cancel`, busy with `aria-disabled` once asked, focus handed to *Run and save* when it goes), and a full reload finds the reader's own unfinished run again from `GET /admin/jobs?running=true&mine=true` and the job's `inputs/rasterFunction` or `inputs/functionArguments` — no browser storage, so another browser or device finds it too. Driven in headless Chrome at 1366, 390 and 320 px: run, reload, found, cancelled, no page errors. Pressing Cancel on a running analysis stopped the server until the same day ([D-531](../architecture-debt.md)).
7. **A restart fails the job.** A run whose worker stops is reclaimed as failed, with its sentence on the job.
   **DISCHARGED 2026-12-08** — observed (§4): failed 61 s after the restart. The reclaim's sentence was on the job row
   and not in the job's `messages`, for every analysis run; the job document now adds it (`AnalysisEndpoints`).

## 6. Consequences

- **State.** No migration. A run is an `analysis.run` job and its parameters; a result is an image service, its file
  under the tool-outputs directory.
- A raster job holds the analysis slot for its duration (condition 3 says how long).
- `GenerateRaster` is the second writer of hosted image services after upload, and the third after user tools (D-324):
  the publish path is split, not copied, so a check added there is a check at all three.

## 7. Assumptions this decision rests on

- Clients read `helperServices.rasterAnalytics.url` and call the task by its documented name. INFERRED from Esri's
  page; condition 4 checks one client.

## 8. Dependencies

ADR-009, ADR-136, ADR-139, ADR-151, ADR-156, ADR-170, ADR-222, ADR-281, D-324, D-325.

## 9. Revisit triggers

- Raster jobs seen waiting behind feature analyses, or the reverse: Alternative C, a kind of its own.
- A client sending `itemId`/`url` output or `.rft.xml` functions in practice.
- Evidence of the HTTP status ArcGIS gives a refused `submitJob` (§5.14 k), from a real ArcGIS Enterprise.
- An owner decision on a raster analysis privilege of its own.
