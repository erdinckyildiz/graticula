# ADR-282 — 3D models are converted to glb by Assimp, in a process of its own

| | |
|---|---|
| **Status** | `ACCEPTED` — every condition discharged by 2026-12-09; `ACCEPTED WITH CONDITIONS` until then |
| **Confidence** | `MEDIUM` |
| **Decided** | 2026-11-07. **That a converter is built is the owner's decision** ([ADR-281](ADR-281-owner-decisions-on-what-3d-left-partly-built.md) §5.1, *glb + converter*). The library and how it is run are this ADR's. |
| **Supersedes** | — |
| **Amended by** | [ADR-283](ADR-283-owner-decisions-on-conversion-and-one-writer-per-site.md) §5.2, by owner decision: IFC and USD are to be converted too; DWG stays refused. §5.5 below, by owner decision 2026-11-20: an FBX is converted to metres by its own unit scale. |
| **Superseded by** | — |

> Status values: `DRAFT`, `REQUIRES PROTOTYPE`, `REQUIRES BENCHMARK`,
> `ACCEPTED`, `ACCEPTED WITH CONDITIONS`, `REJECTED`, `DEFERRED`, `REOPENED`.
> Confidence: `HIGH`, `MEDIUM`, `LOW`.

---

## 1. Context

A 3D object layer stores glb ([ADR-280](ADR-280-3d-object-layers-hold-meshes.md)). Scene Viewer's editor uploads
OBJ, FBX, COLLADA, IFC, DWG, USD and glTF, and ArcGIS converts them on the server. Converting a 3D format is geometry
I/O: [build-vs-adopt](../build-vs-adopt-policy.md) **Tier 2**, an established library behind our own port. These
formats have long histories of parser faults, so a malformed or hostile file must not be able to take the server down.

## 2. Alternatives considered

### Alternative A — Assimp's command-line tool, run as a child process per file (chosen)

The Open Asset Import Library imports COLLADA, FBX, OBJ, IFC-STEP, glTF, PLY, STL, 3DS and, in later releases, USD. It
exports glTF 2.0 binary (`assimp export in.x out.glb -fglb2`). Its licence is **BSD-3-Clause** (its `LICENSE` file,
read 2026-11-07). Run as a separate process, it is **not linked** to anything of ours. A crash, a hang or a runaway
allocation ends that process, under a time and memory limit, and the server answers that the file could not be
converted.

### Alternative B — AssimpNet, linked into the server

**Rejected.** It is the same library inside the server's process, where a fault in a parser is a fault in the server.

### Alternative C — one library per format (IfcOpenShell for IFC, OpenUSD for USD, an FBX SDK)

**Not now.** IfcOpenShell is LGPL-3.0. The Autodesk FBX SDK is proprietary and not redistributable here. OpenUSD is
large. Assimp covers most of the list with one permissive library. A format it reads badly is a reason to add one of
these behind the same port.

### Alternative D — write our own readers

**Rejected**: this is Tier 2 work, and each format is a project of its own.

## 3. Counterarguments to the preferred option

- **Assimp's FBX import is experimental**, and Debian's 5.2.5 could not read back the binary FBX it had itself just
  written (§4). Real FBX files from 3ds Max or Revit have not been tried.
- **DWG is not read** by Assimp at all. It is refused, with the reason, rather than converted.
- **IFC import is IFC 2x3 STEP and partial.** A BIM model may lose parts; what is lost has to be said to the uploader.
- **A process per file costs a fork and a start** (milliseconds, against an upload of seconds).

## 4. Evidence

A prototype on 2026-11-07, with Debian bookworm's `assimp-utils` 5.2.5 (arm64) on the build host:

- An OBJ with a material, written by hand (a 10 × 20 × 4 m box in red), was converted to glb. A COLLADA and an ASCII
  FBX written from it by Assimp were also converted. All three glbs were the same 36-index box, with its extent and its
  red base colour.
- **Our reader had to change.** Assimp writes `FB_ngon_encoding` on every primitive, and `GltfTriangles` skipped any
  primitive with an extension. It now refuses only extensions that store the geometry another way (Draco, meshopt,
  quantization, splats). `SceneModelTests` covers both kinds.
- A binary FBX failed (*block offset is out of range*), as did a file of garbage named `.fbx`. Each failure exited
  with code 10 and a message, and nothing else was affected.

## 5. Decision

1. **A port**, `IModelConverter`: bytes and a format code (`3D_obj`, `3D_fbx`, `3D_dae`, `3D_ifc`, `3D_usd`, …) in;
   glb bytes or a refusal with its reason out. Nothing of Assimp's appears in its signature.
2. **The adapter runs `assimp export`** in a scratch directory per file, with a time limit and a memory limit, and
   reads the glb back with `GltfTriangles` before accepting it. An OBJ whose material file or textures come separately
   is uploaded as a zip, as Scene Viewer asks for, and unpacked into that directory with the same limits on entries and expanded size the server's other zip uploads have.
3. **The formats offered** are the ones measured to convert. Each other is refused with what to do instead (export to
   glb or OBJ).
4. **The server's image carries `assimp-utils`** (Debian's package, BSD-3), recorded in
   [DEPENDENCY-LICENSES.md](../../DEPENDENCY-LICENSES.md).
5. **An FBX is converted to metres by its own unit scale.** *Owner decision 2026-11-20*, answering the question
   condition 2's run left open (a centimetre FBX was placed a hundred times too large): apply the file's unit scale.
   FBX records its unit in `GlobalSettings` as `UnitScaleFactor`, centimetres per unit (1 is centimetres, 100 metres).
   The FBX route of `ModelConverters` runs `assimp export <in> <out> -fglb2 -gs`. Nothing new is linked or installed:
   - `-gs` / `--global-scale` is the command-line tool's switch for the `aiProcess_GlobalScale` post-processing step
     (assimp's `tools/assimp_cmd/Main.cpp` at v5.3.1, read 2026-11-20 as the release Ubuntu noble's `assimp-utils` is
     built from (not checked against the package itself tonight: packages.ubuntu.com did not answer):
     <https://github.com/assimp/assimp/blob/v5.3.1/tools/assimp_cmd/Main.cpp>). The step's own documentation, at
     `aiProcess_GlobalScale` in `include/assimp/postprocess.h`
     (<https://github.com/assimp/assimp/blob/v5.3.1/include/assimp/postprocess.h>): *"This step will perform a global
     scale of the model. Some importers are providing a mechanism to define a scaling unit for the model. This post
     processing step can be used to do so. You need to get the global scaling from your importer settings like in
     FBX."*
   - How it gets the file's unit, read in the same release's source: the step's factor
     (`AI_CONFIG_GLOBAL_SCALE_FACTOR_KEY`, 1 when not set, and the command-line tool does not set it) is multiplied by
     `AI_CONFIG_APP_SCALE_KEY` (`code/PostProcessing/ScaleProcess.cpp`), which `BaseImporter::UpdateImporterScale` sets
     after every import to the scale the importer read from the file (`code/Common/BaseImporter.cpp`). The FBX importer
     reads it from `GlobalSettings`: `SetFileScale(size_relative_to_cm * 0.01f)`, `size_relative_to_cm` being
     `UnitScaleFactor` (`code/AssetLib/FBX/FBXImporter.cpp`). So the glb is in metres. The step scales vertices, node
     translations and animation positions.
   - **Only FBX.** OBJ declares no unit. COLLADA's other importer path was not measured under `-gs`, so it is not given
     the switch; IFC and USD go through other converters that already honour their files' units (ADR-283 condition 3).
   - **What it changes.** Assimp's own FBX writer declares `UnitScaleFactor` 1 whatever its numbers were, so an FBX
     Assimp wrote from a model in metres now converts a hundred times smaller. That is what the file says; the
     corpus box (`box-ascii.fbx`) is such a file, and `corpus/README.md` says so.
   - **Measured 2026-11-20** with Assimp 6.0.6's Windows library through its C API, the same import flags plus
     `aiProcess_GlobalScale`: `box-ascii.fbx` (declares 1) 10 × 20 × 4 → 0.1 × 0.2 × 0.04; `box-ascii-metres.fbx`
     (the same file declaring 100) 10 × 20 × 4 unchanged; `spider.fbx` (declares 1) 15,059 × 7,974 × 19,338 →
     150.6 × 79.7 × 193.4; `maxPbrMaterial_metalRough.fbx` (declares 100) unchanged at 17.8 × 16.8 × 22.0. Test:
     `AnFbxIsConvertedToMetresTests` (Host.Tests, `Needs=ModelConverter`), two tests through `ModelConverters` itself,
     run in CI's `conformance` job where Ubuntu's `assimp-utils` is installed, and passing locally on 6.0.6 behind a
     stand-in `assimp` script. **Not yet run on the image's packaged Assimp** (5.3.1 on noble): the source read above
     says it takes the same path, and the first CI run of this test and of `tools/real-models.py` (whose spider row now
     expects 150-250 m, so a converter that ignored the scale fails) is the measurement.

## 6. Consequences

- **State.** None. Conversion is a request's work in a scratch directory, removed afterwards.
- One more native binary in the image, and its security updates are Debian's.

## 7. Assumptions this decision rests on

- Assimp's glTF 2.0 exporter writes plain float positions and indices. Measured for three files.

## 8. Dependencies

ADR-254 (no GPL linked), ADR-280, ADR-281 §5.1, build-vs-adopt Tier 2.

## 9. Conditions

1. **The port and the adapter**, with the limits, and a test per format offered. *(Partly discharged 2026-11-07:
   `IModelConverter` (Core) and `AssimpModelConverter` (Host) give 90 seconds, 2 GB of address space and a scratch
   directory per file. A zip is unpacked flat, with no path from it followed, within 512 MB. The glb is read back by
   `GltfTriangles` before it is accepted. When the tool is absent, nothing is offered. Tested end to end for OBJ, and
   for an unreadable FBX refused with its reason
   (`SceneLayerSourceTests.A_3d_object_layer_converts_an_obj_model_and_refuses_one_it_cannot_read`). COLLADA and FBX
   are converted by the same path and measured only in the prototype (§4); a test each is owed.)* *(Discharged the same
   night: the test, renamed `…converts_obj_collada_and_fbx_models_and_refuses_one_it_cannot_read`, converts the same box
   as COLLADA and as ASCII FBX from `tests/Graticula.Console.Tests/corpus/`, each kept under its own hash.)*
2. **Real files**: an FBX from a modelling tool, an IFC from a BIM tool and a USD, each converted or refused with its
   reason. *(Open.)* **PARTLY DISCHARGED 2026-11-20: each converted or refused, on Windows; the same run on the image's
   own tools is written and has not run yet.** `tools/real-models.py` fetches five public models at pinned commits,
   checks each by SHA-256, converts it by `ModelConverters`' own command line, and reads the glb back (triangles and
   the box it fills). Nothing of them is committed. Measured on this machine:

   | model | made by | licence | result |
   |---|---|---|---|
   | `maxPbrMaterial_metalRough.fbx` (Assimp's test models) | 3ds Max 2021, FBX SDK 2020 (ASCII FBX 7.7) | BSD-3-Clause | 12 triangles, 17.8 x 16.8 x 22.0, 4 ms |
   | `spider.fbx` (Assimp's test models) | Blender 2.76 (binary FBX) | BSD-3-Clause | 1,368 triangles, 15,059 x 7,974 x 19,338 in the file's own units, 8 ms; 150.6 x 79.7 x 193.4 m since §5.5 |
   | `HHS Office/construction.ifc` (opensourceBIM/IFC-files) | Revit Architecture 2010 (IFC2x3) | CC BY-ND 4.0 | 63,624 triangles, 65.9 x 11.1 x 53.9 m, 10-13 s |
   | `CarbonFrameBike.usdz` (usd-wg/assets) | a production model for AR Quick Look | CC BY-SA 4.0 | 135,648 triangles, 1.93 x 1.22 x 0.61 m, 2-3 s |
   | `McUsd.usdz` (usd-wg/assets) | Mineways | CC BY-NC-SA 4.0 | **refused**: *"The file is not a USD stage this converter reads: Failed to parse USDA"* (tinyusdz requires `doubleSided` to be `uniform`) |

   - **With which tools.** IFC by IfcConvert 0.9.0post1's `win64` build without its CGAL kernels, and USD by `usd2glb`
     built here from the pinned tinyusdz commit: the shipped versions, on another platform. **FBX by Assimp 6.0.6's
     Windows library** through its C API (`aiImportFile`, then `aiExportScene` as `glb2`), because the Windows release
     ships no command-line tool. **That is not the image's Assimp**, which is Ubuntu's packaged `assimp-utils`, and
     §4 saw Debian's 5.2.5 fail on a binary FBX. So the FBX rows say what Assimp can do, not yet what the image does.
   - **What the server said.** The refused USDZ showed that the server's reason would have been a tinyusdz source path,
     not usd2glb's sentence: `ModelConverters.Reason` now takes the converter's own sentence first
     (`AModelConverterSaysWhyTests`, three tests).
   - **The spider's size** is in its file's units, scaled by nothing. A model in centimetres would be placed a hundred
     times too large. Whether to apply FBX's unit scale is for a real upload to show, not this run. *(Superseded
     2026-11-20 by owner decision: the unit scale is applied, §5.5. The spider declares centimetres and now converts to
     150.6 x 79.7 x 193.4 m.)*
   - **Owed**: CI's new step *real 3D models through the converters* runs the same script on the image's tools (amd64)
     on the next push. The FBX rows accept either answer there, converted or refused with a reason, and print which;
     its output is to be written here, and then this condition is discharged.

   **DISCHARGED 2026-12-09: the owed run is read and written here, and the table is three files a format and more,
   converted or refused with a reason that names what is not read, through the server itself.**
   - **The image's tools, amd64.** CI's step ran on every push since; read in the `conformance (suites)` job of run
     48122579750 (v1.0.534, 259173cd, 2026-12-08), with Ubuntu noble's packaged `assimp-utils` (the image's package),
     IfcConvert 0.9.0post1 laid out by `tools/ifcconvert-fetch.sh` and `usd2glb` from the pinned tinyusdz: all five rows
     `ok`. **The image's Assimp converts both FBX files**: `maxPbrMaterial_metalRough.fbx` 12 triangles, 17.82 x 16.79 x
     21.96; `spider.fbx` (binary) 1,368 triangles, 150.59 x 79.74 x 193.38 m, so §5.5's unit scale is applied by the
     packaged 5.3.1 as the source read said. `construction.ifc` 63,624 triangles in 2.2 s; `CarbonFrameBike.usdz`
     135,648 triangles; `McUsd.usdz` refused with its reason.
   - **Nineteen real files and three more, measured 2026-12-09** by `tools/real-models.py` (now nineteen rows at pinned commits, with each
     conversion's peak memory and its glb's nodes; under `ulimit -v 2097152` on Linux as `ModelConverters` runs it).
     On Windows x64: IfcConvert's `win64` build, `usd2glb` built here from the pinned tinyusdz, and Assimp 6.0.6's
     library behind a stand-in, which is **not** the image's Assimp. Kept outside the repository, one folder per source
     with its URL and licence (`D:\temp\n1209-3d-files`).

     | file | made by | result | in → glb | time, peak | nodes, triangles | box (m) |
     |---|---|---|---|---|---|---|
     | `maxPbrMaterial_metalRough.fbx` | 3ds Max 2021 (ASCII) | converted | 20 KB → 3 KB | 90 ms, 15 MB | 4, 12 | 17.8 x 16.8 x 22.0 |
     | `spider.fbx` | Blender 2.76 (binary) | converted | 123 KB → 65 KB | 80 ms, 16 MB | 22, 1,368 | 150.6 x 79.7 x 193.4 |
     | `huesitos.fbx` | Blender 2.79 (binary, skinned) | converted | 112 KB → 48 KB | 111 ms, 15 MB | 16, 120 | 5.36 x 5.44 x 3.22 |
     | `animation_with_skeleton.fbx` | Blender 2.90.1 (binary) | converted | 195 KB → 206 KB | 86 ms, 17 MB | 21, 2,112 | 71.2 x 1.83 x 1.83 |
     | `cubes_with_names.fbx` | Maya, FBX SDK 2018.1.1 (ASCII) | converted | 88 KB → 34 KB | 152 ms, 16 MB | 5, 420 | 0.21 x 0.21 x 0.33 |
     | `transparentTest.fbx` | Maya, FBX SDK 2017.1 (binary) | **refused**: *ERROR: FBX-Tokenize (offset 0x23) block offset is out of range* | 390 KB | 102 ms, 14 MB | | |
     | `HHS Office/construction.ifc` | Revit Architecture 2010 (IFC2x3) | converted | 3.9 MB → 3.1 MB | 8.1 s, 67 MB | 339, 63,624 | 65.9 x 11.1 x 53.9 |
     | `HHS Office/architect.ifc` | Revit Architecture 2010 (IFC2x3) | converted | 13.1 MB → 6.6 MB | 21.9 s, 158 MB | 2,527, 423,466 | 66.9 x 10.7 x 55.6 |
     | `Schultz_Residence.ifc` | Revit 2014, exporter 3.2 (IFC2x3) | converted | 22.5 MB → 12.8 MB | 59.3 s, 300 MB | 847, 255,389 | 60.3 x 14.2 x 18.5 |
     | `AC20-FZK-Haus.ifc` | ArchiCAD 20 (IFC4) | converted | 2.5 MB → 1.2 MB | 7.7 s, 62 MB | 83, 21,668 | 18.0 x 7.3 x 16.0 |
     | `Building-Architecture.ifc` (buildingSMART) | SketchUp 2026, IFC Manager 5.6 (IFC4) | converted | 142 KB → 108 KB | 0.5 s, 33 MB | 12, 1,127 | 38.5 x 7.0 x 24.3 |
     | `Infra-Bridge.ifc` (buildingSMART) | SketchUp 2026, IFC Manager 5.6 (IFC4) | converted | 1.7 MB → 1.2 MB | 4.6 s, 70 MB | 48, 13,240 | 45.4 x 11.3 x 57.8 |
     | `Infra-Road.ifc` (buildingSMART) | SketchUp 2026, IFC Manager 5.6 (IFC4X3_ADD2) | converted | 264 KB → 281 KB | 1.3 s, 35 MB | 65, 2,580 | 72.2 x 0.59 x 48.4 |
     | `CarbonFrameBike.usdz` | AR Quick Look production model | converted | 27.5 MB → 3.9 MB | 2.0 s, 86 MB | 1, 135,648 | 1.93 x 1.22 x 0.61 |
     | `McUsd.usdz` | Mineways | **refused**: *Failed to parse USDA: Failed to reconstruct Mesh Prim: Parsing attribute `doubleSided` failed. Error: Attribute `doubleSided` must be `uniform` variability* | 4.7 MB | 13 ms, 6 MB | | |
     | `UsdCookie.usdz` | a scan (usd-wg) | converted | 66.0 MB → 4.5 MB | 0.7 s, 131 MB | 1, 237,906 | 0.73 x 0.77 x 0.24 |
     | `SoC-ElephantWithMonochord.usdc` | A.MUSE (binary USD) | converted | 851 KB → 59 KB | 62 ms, 22 MB | 1, 2,762 | 0.0010 x 0.0012 x 0.0007 |
     | `StandardShaderBall/…/triangulated.usda` | usd-wg (text USD) | converted | 4.9 MB → 0.8 MB | 0.3 s, 32 MB | 1, 46,704 | 0.089 x 0.078 x 0.089 |
     | `Vehicles/…/formulaGeo.usda` | USD Mini Car Kit (text USD) | converted | 37 KB → 6 KB | 14 ms, 6 MB | 1, 268 | 6.15 x 3.62 x 12.66 |
     | three Apple Quick Look USDZ (measured, named in no script: Apple's site terms give no licence to redistribute) | Apple's tools | two converted (`toy_biplane_realistic` 26,496 triangles, `robot` 42,212); `pancakes_photogrammetry` **refused**: *it is binary USD (crate) version 0.10.0, newer than the 0.9.0 this converter reads* | 11-32 MB | ≤ 95 ms, ≤ 21 MB | | |

     Licences: Assimp's test models BSD-3-Clause; opensourceBIM CC BY-ND 4.0; buildingSMART's samples CC BY 4.0; the
     FZK-Haus in IfcOpenShell's repository (LGPL-3.0, the model's own terms KIT's); usd-wg assets per asset (CC BY-SA
     4.0, CC BY-NC-SA 4.0, CC BY 4.0, CC0, and the repository's Apache-2.0 for the cookie).
   - **Checked against OpenUSD.** Every converted USD file's meshes were compared one by one with OpenUSD 0.26.11
     (`usd-core`), each mesh's points through its world transform in metres: the same box within 1 mm for all of them
     (two of the robot's feet are mirror twins matched by count). The elephant's millimetres and the car's 12.7 m are what
     the stages say. One difference: the shader ball's mesh sits under an `over`, which OpenUSD does not compose into a
     drawn prim on its own and tinyusdz converts; it is kept as converted.
   - **Through the server.** The same files, and `UtahTeapot.usd`, uploaded to a 3D object layer on the local fixture
     by `uploadAssets` (`D:\temp\n1209-3d-tools\server_probe.py`), as upload items the way the Editor sends them and three
     of them inline: every converted file above was kept, and every refusal came back as the uploader's reason.
     `Schultz_Residence.ifc` took 52.6 s, inside the 90 s limit; `UsdCookie.usdz` (66.0 MB) was kept.
   - **What this run fixed.**
     - *A model between 22 and 64 MB was cut off.* Inline base64 above Kestrel's default request body (30,000,000
       bytes), or a file above it sent whole as an upload item, ended in an unhandled exception and a dropped
       connection, although the layer says a model may be 64 MB. `uploadAssets`, `uploads/upload` and `uploadPart` now
       allow the document limit (as base64 for `uploadAssets`) and answer 413 above it.
       `SceneLayerSourceTests.A_model_above_the_default_request_body_is_kept_inline_and_as_an_upload_item` (a 32 MB glb
       both ways) passes on the fixture.
     - *A newer binary USD was refused with garbage.* tinyusdz prints a crate's version bytes as characters, so crate
       0.10.0 (what Apple's current tools write) arrived as "Unsupported version", a NUL and a cut-off line; `usd2glb`
       now reads the version from the file's header and says it. Its other refusals lose tinyusdz's source paths and
       keep the reason's second line, which is where tinyusdz says what is not read (`McUsd`'s `doubleSided`). CI's
       converter step refuses a crate 0.10.0 header and checks the sentence.
     - *A reason quoted twice ended in two full stops* (`ModelConverters.Reason`; `AModelConverterSaysWhyTests`).
     - *A format that is not offered was told to come as base64*, though it came as an upload item: the two refusals
       are now separate. `.usd` is not offered, as ArcGIS Pro's list of 3D object formats names `.usdc` and `.usdz`
       and not `.usd` ([Pro 3.6](https://pro.arcgis.com/en/pro-app/3.6/help/data/3d-objects/what-is-a-3d-object-feature-class-.htm));
       a `.usd` file is renamed to what it holds.
     - *The image's `usd2glb` read a binary USD's `metersPerUnit` as zero.* On the arm64 image the elephant converted
       to 0.097 x 0.124 x 0.072 m, a hundred times what Windows and OpenUSD read; a debug build said the stage's
       `metersPerUnit` was authored and read as 0, so taken as 1, while the text USD files read 0.01 and 0.0254.
       tinyusdz v0.9.1 reads a crate's double through a `uint64_t` pointer into a zero-initialised `double`
       (`StreamReader::read_double`), which strict aliasing lets GCC's `-O2` answer with the zero; `-fsigned-char` made
       no difference, clang's Windows build read it right. `tools/usd2glb/CMakeLists.txt` now builds with
       `-fno-strict-aliasing`, rather than tinyusdz being patched: the same arm64 build then reads the elephant at
       0.000972 x 0.001236 x 0.000721 m. Every GCC build of `usd2glb` had this, CI's amd64 one and the image's
       included; the elephant row is what found it.
     - *The script's peak memory on Linux was the script's own.* A process forked from Python keeps the peak of the
       address space it was forked from, so after the 66 MB cookie every converter read 162 MB. A small Python now
       forks the converter and reports its account; the arm64 peaks below are the converters' own.
   - **The image's own converters on arm64**, 2026-12-09: `ghcr.io/erdinckyildiz/graticula:1.0.534` on the arm64 VPS
     (`assimp-utils` 5.3.1+ds-2build1, the image's IfcConvert), in a container with no network, with `usd2glb` rebuilt
     from this branch with `-fno-strict-aliasing` (`D:\temp\n1209-3d-files\results-image-arm64.txt`). **All nineteen
     rows as expected**, and the same nodes, triangles and boxes as the table above for every converted file:

     | file | time, peak (arm64) |
     |---|---|
     | the five FBX that convert | 43-117 ms, 9-11 MB |
     | `transparentTest.fbx` | **refused** by Assimp 5.3.1 as by 6.0.6: *FBX-Tokenize (offset 0x23) block offset is out of range*; 62 ms, 8 MB |
     | `construction.ifc` / `architect.ifc` | 8.1 s, 80 MB / 22.4 s, 168 MB |
     | `Schultz_Residence.ifc` | 53.1 s, 307 MB |
     | `AC20-FZK-Haus.ifc` | 8.9 s, 83 MB |
     | buildingSMART's three | 0.8-5.3 s, 50-97 MB |
     | `CarbonFrameBike.usdz` / `UsdCookie.usdz` | 1.7 s, 91 MB / 0.7 s, 145 MB |
     | `McUsd.usdz` | **refused** with the `doubleSided` reason; 57 ms, 9 MB |
     | the elephant, the shader ball, the car | 184 ms, 22 MB / 0.6 s, 35 MB / 57 ms, 8 MB |
3. **The image and the licence register** carry `assimp-utils`. *(Discharged 2026-11-07: `deploy/server.Dockerfile`,
   the CI job with a server, and [DEPENDENCY-LICENSES.md](../../DEPENDENCY-LICENSES.md) §Assimp.)*
4. **Behind the mesh layer's `uploadAssets`** (ADR-280), a non-glb asset type is converted there. *(Discharged
   2026-11-07: converted, and kept under the hash of what was uploaded, which is the hash the client's asset map names.
   The layer's `editFormats` lists what the converter takes.)*
