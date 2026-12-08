# ADR-325 — A raster function chain is saved as a new image service

| | |
|---|---|
| **Status** | `ACCEPTED WITH CONDITIONS` |
| **Confidence** | `MEDIUM` — the REST door is Esri's documented `GenerateRaster` and the arithmetic is the server's own (ADR-136, ADR-151, ADR-156); the job model, the limits and the privilege are this ADR's, and the points marked INFERRED (§5.11) are not settled by any document read |
| **Decided** | 2026-12-08, **by owner decision**. Asked how band 2's raster analysis should be met, the owner answered *"Sonucu yeni görüntü servisi olarak yaz"* — write the result as a new image service. **That a raster analysis result is saved as a new hosted image service is the owner's. The function set, the door, the job model, the limits and the privilege are this ADR's.** |
| **Supersedes** | — |
| **Superseded by** | — |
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
| Peak memory and time on a 10 000 × 10 000 DEM | **to be measured** — condition 3 | — |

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
   - `context` — `extent` (in the first input's reference, or WGS 84 when it says `wkid` 4326) trims the output grid to
     the whole cells it covers; `outSR` is accepted only when it is the input's own reference, otherwise refused by
     name; `cellSize`, `snapRaster`, `mask` and any other key are refused by name. `parallelProcessingFactor` and
     `processorType` are accepted and do nothing, since they change how fast, not what (INFERRED).
   - `outputRasterProperties` — refused by name when it is not empty: the server keeps no key properties on an image.
   - A request input is one of this server's image services the caller may read: `{"url": ".../ImageServer"}`, the
     bare URL, or `{"itemId": …}`. A mosaic of several images is refused for now (D-520).
3. **The functions.** Everything `RasterFunction.cs` computes — **Slope** (degrees, percent), **Aspect**,
   **Hillshade**, **Remap**, **Clip**, **Mask**, **Arithmetic**, **BandArithmetic**, **NDVI**, **ExtractBand**,
   **Statistics** — read by `RasterFunction.TryParseRule`, and **RasterCalculator** (map algebra over one or more
   inputs, `InputNames` + `Expression` + `Rasters`), whose expression is read by `BandExpression` with each input name
   standing for a band: numbers, the four operations, unary minus and parentheses. No function is implemented a second
   time. A chain nests through `Raster`; the calculator's `Rasters` may themselves be chains. Clipping by extent is
   `context.extent`; by polygon is `Clip`.
4. **The output grid** is the first input's own, at full resolution, trimmed by `context.extent` when given. Every
   other calculator input must be in the same reference (refused by name otherwise, D-521) and is sampled at each output
   cell's centre, nearest neighbour; outside it the cell has no value. `ExtentType`/`CellsizeType` other than `0`
   (`FirstOf`) are refused by name.
5. **Running.** A submission is checked at once (inputs readable, the chain parsed and fitted to each input's bands,
   the name free, the size within the limit) and written as a run of task `GenerateRaster` in job kind
   `analysis.run`; the Spatial Analysis runner hands it to the raster runner. The chain is computed in blocks of
   512 × 512 output cells, each read with the margin the whole chain needs (the sum of each step's `Margin`), so memory
   is bounded by the block, not the raster. Progress is written as the blocks pass; cancellation is read between
   blocks and the half-written file removed. A restart is the store's reclaim: the lease lapses and the run is failed
   with the reclaim's sentence, never forgotten and never run twice (`JobRerun.RefusedByTheStore`, ADR-222).
6. **The file** is a tiled (512 × 512) GeoTIFF, deflate-compressed, written by this server (`TiledGeoTiffWriter`,
   beside `GeoTiffWriter`, for the same reason: what is written is small and fixed). Its bands are the chain's result
   bands: 32-bit floats with NaN for no value for every function that derives values; the input's own sample type and
   no-data value for Clip, Mask and ExtractBand.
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
    Arithmetic), its arguments, a name; it submits `GenerateRaster`, shows the job's status in a live region and links
    to the new item when it succeeds.
11. **INFERRED** — not settled by the owner's answer, Esri's documentation or an earlier ADR:
    a. The privilege (§5.9): `content:publishFeatures`, not a raster analysis privilege of its own.
    b. Sharing the analysis runner's queue and its one-at-a-time (§5.5), and the per-member cap of 2 (§5.8).
    c. The ceilings: 250 million cells, 8 functions, 8 inputs (§5.8).
    d. `parallelProcessingFactor` and `processorType` accepted and ignored (§5.2).
    e. `"$$"` as the only leaf variable of a function object, bound to `functionArguments.Raster` (§5.2).
    f. The output's folder `hosted` and private sharing, as every analysis and upload here starts (§5.7).
    g. Nearest-neighbour sampling of a calculator's second and later inputs (§5.4).

## Conditions

1. **The chain's values checked by hand.** Unit tests over a small known raster: slope, aspect, hillshade, remap over
   slope, the calculator over two inputs, clip, and a chain whose margin is two — each value worked out on paper.
2. **The door end to end.** A conformance test: `submitJob` → the job succeeds → `outRaster` names a new image service
   that answers `exportImage` (`format=tiff`) and `identify` with the computed values; a refused parameter answers by
   name; another member cannot read the job.
3. **Measured.** Peak working set and elapsed time for a slope over a generated 10 000 × 10 000 Float32 DEM, written
   into §4.
4. **A real client: the ArcGIS API for Python.** `arcgis.raster.analytics.generate_raster` against a fixture makes the
   new imagery layer.
5. **A real client: the Maps SDK.** An `ImageryLayer` on the result draws in a headless browser.
6. **The Studio screen** at phone (390 px) and desktop width, reviewed by the ux-designer agent.
7. **A restart fails the job.** A run whose worker stops is reclaimed as failed, with its sentence on the job.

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
- An owner decision on a raster analysis privilege of its own.
