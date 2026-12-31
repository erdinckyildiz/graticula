# ADR-376 — The analysis tasks ArcGIS has are run here

| | |
|---|---|
| **Status** | `ACCEPTED WITH CONDITIONS` |
| **Confidence** | `MEDIUM` |
| **Decided** | 2026-12-29 |
| **Supersedes** | — |
| **Superseded by** | — |

---

## 1. Context

ADR-222 gave eight analysis tools, each one statement over the database, and ADR-325 gave `GenerateRaster`. ArcGIS
Enterprise publishes about 120 tasks in its spatial and raster analysis services. A script or an app that calls one of the
others got *404*. The product owner asked for every capability that is missing (2026-12-27). Most of the computation
already existed: grapy (ADR-224 and the decisions after it) has the same tools for scripts.

## 2. Alternatives considered

### Alternative A — each task in C#, as the first eight

**Argument for.** No second process. **Rejected:** kriging, flow routing, change detection and neural networks would be
written a second time, beside the Python that already has them and is already compared with ArcGIS Pro.

### Alternative B — a published toolbox that holds them

**Argument for.** Nothing new in the server: ADR-223 runs toolboxes. **Rejected:** a toolbox's parameters and addresses are
not those of ArcGIS's analysis services, so no ArcGIS client would find them, and Studio could not show them as its own.

### Alternative C — ArcGIS's task names and parameters, answered by grapy in the toolbox process

**Argument for.** One implementation of each computation, the sandbox and its limits as they are, and the public names.
**Selected.**

## 3. Requirements

A task has the name, the parameters and the result names of the public REST reference. The caller's rights decide what a run
may read; the run itself has no credentials and no network. A parameter the server does not act on is said, never dropped in
silence. A task that is missing is refused with a sentence that says so.

## 4. Decision

**The server offers 112 more analysis tasks under ArcGIS's names. The door resolves every layer, image and item as the caller
and hands the run files; grapy computes in the toolbox process; the server keeps what the run wrote. One catalogue file
describes the tasks to the services, to the door and to Studio's forms.**

## 5. What was built

1. **The tasks.** 23 at the spatial analysis service — patterns, finding places, proximity and travel, terrain, tessellations,
   extract — and 89 at the raster analysis service: terrain, hydrology, distance, zones and summaries, classification,
   regression, spectra, multidimensional images, image collections and deep learning.
2. **The catalogue.** `hosted-tasks.json` has each task's name, parameters, choices, defaults, results and words. The two
   GPServer descriptions, the door's checks and the forms are read from it, and a test compares it with the Python.
3. **The door.** A layer, a filtered layer, a feature collection, an image service or an item is found, and its sharing
   asked, while the request is the caller's. An input holds at most 200,000 features, and a run reads at most as many cells
   as grapy's own limit. One member has at most five runs that wait or run.
4. **The run.** One directory, files in and files out, in the process, the sandbox and the time limit of ADR-223. It answers
   with what it wrote. The server decides the names, checks the sizes and publishes them.
5. **What is kept.** A hosted feature layer, a table, an image service, a file item, a route layer item or a value. The kept
   kind follows what the run wrote. All of it belongs to the caller and is private. If one result cannot be kept, none is.
6. **Travel.** The run cannot reach the network, so it asks: it stops with a question — a matrix, routes, areas or streets —
   the server asks the organization's routing service or the server's routing engine as the caller, and the run goes on.
7. **Elevation.** The manager of an image service marks it as elevation (ADR-182). A terrain task that is given none reads the finest
   one that covers the places and that the caller may read.
8. **Images.** A result may be several images in one service, with variables and dimensions. A task that changes a service
   replaces its files after the new ones are complete; a reader sees the old or the new, never half.
9. **The server's own.** Image collections, their statistics, overviews and fields, and the list of deep learning models are
   records of the platform, so twelve tasks run in the server. Only an Arcade expression over image records goes to grapy.
10. **How a result is drawn.** By the field the task exists to compute, in the usual colours: red to blue for hot spots, one
    colour for each class, graduated colours for a measure.
11. **Studio.** *Analyze* on a feature layer or an image, in Content, in Map Viewer and in Scene Viewer, lists the tools under
    twelve headings with a search. Each form is drawn from the catalogue: a layer is chosen from a list, a field from its
    layer's fields, a date from a calendar. What few people change is under *More options*. An answer that is not a layer
    is shown under the questions. While another run is going, the form says that it waits.
    A question that depends on an answer appears with that answer. The search also reads other names of a tool, such as
    *heat map*. A number is read as the person's language writes it: `1,5` is one and a half in Turkish. A number that can
    be read two ways, such as `1.250`, is not guessed: the form says so and shows both. A refusal of the server is shown in the person's
    language where it has a translation, beside the question it is about. One without a translation stays in English, whole.
12. ~~**`INFERRED`**~~ — our own choices. Confirmed by the owner 2026-12-30:
    (a) a parameter that is known but has no effect here is named in the job's messages, and the run goes on;
    (b) five unfinished runs for one member, 200,000 features for one input, 1,000 places for travel areas;
    (c) elevation is chosen by coverage first and then by cell size;
    (d) `DeleteImageCollection` moves the service to the recycle bin and does not remove it;
    (e) a deep learning model is one that this server's training wrote, or one in a form that ADR-248 reads; no code inside a
    package is run;
    (f) `ExtractData` needs the right to export each layer (ADR-106), not only the right to read it;
    (g) an approximate method says that it is an equivalent, with its source, as grapy's tools do;
    (h) a result layer leaves out its input's own GlobalID;
    (i) the raster form of a spectral library or a trained classifier is the JSON the training task answered.

13. **ArcGIS's own Python library.** It builds its functions from the documents of the services, so it found differences that a
    person reading them did not:
    - a default value has the type of its parameter: `true`, not `"true"`; a parameter lists every choice the library reads;
    - a parameter that the library spells in another way than Esri's REST pages is taken under both names;
    - a bare feature set is taken where a feature collection is;
    - a result that the run did not make is still listed, with no value, as a geoprocessing service lists all its outputs;
    - `processInfo` is a result of `FindHotSpots`, `FindOutliers` and `FindSimilarLocations`: what the tool said as it ran.
      Each entry has a `message`; Esri's message codes are not used;
    - the member may make the result's service first, empty, with `createService`. The result becomes its layer. A run that
      fails leaves that service empty and does not delete it;
    - a feature or image service item has a summary of its own (migration 164). Until one is written, the summary is the
      description, as before;
    - a route service lists its travel modes, by time and by distance, and answers `retrieveTravelModes`.

## 6. Consequences

**Positive.** A script that uses ArcGIS's analysis services finds the task under the same name. A person without a script
has the same tools in Studio.

**Negative — what it does not do.**
- `EnrichLayer` and `CreateThresholdAreas` need Esri's demographic data. `ComputeSeamlines`, `BuildFootprints`,
  `ConvertRasterFunctionTemplate` and `PublishDeepLearningModel` are refused by name.
- `BuildMultidimensionalTranspose` answers that nothing is needed: the images are read by slice already.
- Esri's trained models and `.ecd` files do not run: the formats are not published. An ENVI spectral library is read, `.esl`
  is not.
- Training is on the processor. One run at a time per server (ADR-223): a long training makes the others wait.
- `usePixelSpace`, a rendering rule on an input, a file path on the server and adding an image by its web address are refused.
- Numbers may differ from ArcGIS's where its method is not published.

**Older faults found and repaired on the way.** An import with a hidden column could leak that column's name in a collection's
answer. A zip declared as a CSV Collection was refused. A multidimensional tool failed on a single slice.

**State.** Jobs are rows of the platform database. A run's directory is node-local and is removed when the run ends; a run
whose server stopped is taken again from its row. Results are in the hosted store and in the files of ADR-009.

## 7. Assumptions this decision rests on

None in the register.

## 8. Dependencies

ADR-222 (analysis services), ADR-223 (the process and its limits), ADR-224 and ADR-248 (grapy), ADR-322 (routing), ADR-325
(raster analysis). `h3` is a new dependency of the server image (Apache-2.0).

## 9. Revisit triggers

- Somebody waits behind another person's training: give long runs a runner of their own.
- An input of more than 200,000 features is needed.

## 10. Conditions

1. **DISCHARGED 2026-12-29.** The tools' forms pass the interface review (ADR-034). Two rounds; the second asked for four
   repairs and for no further round when they measure clean. They were measured in English, Turkish, German and Arabic, at
   1440 and 390 pixels.
2. **DISCHARGED 2026-12-29.** The ArcGIS API for Python runs one task of each kind of result against this server, by its own
   functions. A layer (`find_hot_spots`, `find_outliers`, `find_point_clusters`), a layer that is not kept, a table
   (`zonal_statistics_as_table`, `zonal_geometry_as_table`), an image (`calculate_density`, `interpolate_points`,
   `derive_continuous_flow`), a file (`extract_data`), routes (`plan_routes`) and a value (`train_classifier`).
3. The image built from `deploy/server.Dockerfile` runs one task of each Python module, so that a missing package is found
   before a release.
   **DISCHARGED 2026-12-31.** `test_hosted_modules.py` runs one task of each of the nine modules to its answer, training a small
   model included. It passed in the released image 2.0.24 on arm64, whose Dockerfile this branch has not changed, without a network
   and with nothing but the tests brought in: 9 tests, 12 s. One test fails when a module is added that the file does not know.
   `tools/quickstart-rehearsal.sh` now runs the file inside the image it has just built. The release workflow runs that script before
   it publishes anything, so a missing package stops the release.
