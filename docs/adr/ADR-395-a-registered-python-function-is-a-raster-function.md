# ADR-395 — A registered Python function is a raster function

| | |
|---|---|
| **Status** | `ACCEPTED WITH CONDITIONS` |
| **Confidence** | `HIGH` on how a function is called (measured in ArcGIS Pro, §4) · `MEDIUM` on what it costs a busy server (condition 1) · `MEDIUM` on §5.6 |
| **Decided** | 2026-12-30, under the owner's instruction to close every capability missing against ArcGIS Enterprise 12.2 (*"Hepsini sırayla yap"*). The choices of §5.6 are ours; the owner confirmed them on 2026-12-30. |
| **Supersedes** | the fixed list of raster functions in ADR-043 and ADR-325, which others may now add to |
| **Superseded by** | — |

---

## 1. Context

An image service answers a fixed list of raster functions, and `GenerateRaster` runs chains of the same list. Somebody whose method is not on it had to compute the image elsewhere and upload the result again for every change. ArcGIS Enterprise 12.x lets an administrator register a
Python raster function with the server: a class of a published shape, in a zip, that is then named in a `renderingRule` like any other.

The server already runs Python that people wrote: a toolbox's tools, in a process of their own behind a fence (ADR-223). A raster function differs in two ways. A map asks for a dozen windows at once and expects them in a second. And the person who asks need not be the person who
wrote it.

## 2. Alternatives considered

### Alternative A — a tool that writes an image

**For.** It exists. **Against.** The result is a copy that goes stale, and nothing can be drawn while somebody turns a parameter.

### Alternative B — an expression language of our own

**For.** Nothing foreign runs. **Against.** `BandArithmetic` covers what an expression can say. The functions people already have are classes in Python, and none of them would run.

### Alternative C (chosen) — the published Python shape, in a process that stays

A function written for ArcGIS runs unchanged where it uses numpy alone. It runs as a tool does, behind the same fence, except that its process stays for the next window.

## 3. Counterarguments to the preferred option

- **A reader sets somebody's code running.** Anyone who may see an image may name the function. What limits it is the fence, four processes at once, sixty seconds an answer, and that registering takes the right to publish tools.
- **It is slower than the built-in functions.** Every window crosses to another process and back, and the first one also waits for Python to start.
- **A function may need the whole raster.** It is told only of the window it computes (§5.6 (c)). One that normalises by the raster's own statistics gives different answers in different windows; in `GenerateRaster` blocks of 1,024 cells would show seams.

## 4. Evidence

Esri's page of the function's shape leaves several things open. They were measured with functions of our own, which wrote down what they were given, run by `arcpy.ia.Apply` in ArcGIS Pro 3.7 on 2026-12-30:

| Question | What ArcGIS does |
|---|---|
| Names of the arguments in `getConfiguration` and `updateRasterInfo` | lower case, whatever `getParameterInfo` says |
| Shape of a block of one band | three dimensions, `(1, rows, columns)` |
| Padding | the input is larger by it on every side; the output is asked without it |
| Cells beyond the image | value 0 and mask 0; the edge is not repeated |
| `tlc` | `(0.0, 0.0)`, in cells |
| No `output_mask` in the answer | a cell without a value in the input has none in the output |
| A two-dimensional output for one band | accepted |
| An optional raster that nobody gave | `updateRasterInfo` gets no `<name>_info` for it |

On this server, over an image of 2,500 by 2,500 cells whose values are a plane, so that every answer is known:

| Claim | Evidence |
|---|---|
| Correct everywhere, block borders included | a slope with padding 1: every inner cell 40, and no value along the edge; other arguments, 30 as expected |
| Works in a chain and in `GenerateRaster` | one function over another: 830, as expected |
| Under load | 60 windows asked together, all correct, in 1.8 s; the first whole image, start of Python included, 3.2 s |
| A function that raises, exits, prints, answers the wrong shape or asks too much memory | a sentence with the file and the line; the next question works |
| A function that does not end | stopped at 60 s; the next question works |
| Behind the fence on Linux, in the image this project deploys | opening a connection, reading `/etc/passwd` and taking 3 GB are refused, and a child process cannot list `/`; the same plane is drawn correctly, 40 windows at once in 3.2 s |
| Who may | a member without the privilege 403, no session refused, another organization's row not visible to a role bound by row security |

`CustomRasterFunctionTests` (17) and `test_rasterfn.py` (3) hold the parts that need no server; `ARegisteredRasterFunctionIsDrawnTests` registers, applies and deletes one on a running server.

**Sources.** ArcGIS REST API: *Custom raster functions*, *Register custom raster function*, *Find custom raster function*. Esri's wiki page *PythonRasterFunction*. No source code was read.

## 5. Decision

### 5.1 What it is

A registered raster function belongs to an organization and has a name that no built-in and no other registered function has. It is asked for by that name wherever a raster function may be: `exportImage`, `identify` and the other operations that take a `renderingRule`, inside a chain, in
`GenerateRaster`, and in a web map's layer. `rasterFunctionInfos` lists it when it needs nothing but the image.

### 5.2 What is registered

A zip of files that lie beside each other: a Python file with a class of its name, and anything it reads. A function template beside it, as ArcGIS Server's `register` takes one, gives the name and the description; a JSON template also gives the arguments their values. A template may be left out.

The function is run before it is kept. One that does not load, or does not say what it takes, is refused with the line that is wrong. Limits: 2 MB zipped, 8 MB unpacked, 20 files.

### 5.3 How it runs

In a process of its own, as a tool runs and behind the same fence, but kept for the next window and ended after a minute without one. Four run at once and 256 questions wait. Two organizations never share a process, nor do two revisions. A server on which tools may not run runs no functions either.

It computes in blocks of 1,024 cells and is told what §4 found. Padding may be 0 to 256 cells, and a function makes 1 to 64 bands. Its result is kept as 32-bit floats. A result it calls bytes is drawn as it is; any other is stretched, by the statistics it gives when it gives them.

### 5.4 Where it is managed

- ArcGIS's doors: `/arcgis/admin/services/types/customrasterfunctions`, with `register` and `find`.
- This server's: `/content/rasterfunctions`. A replaced function takes effect at once here, and within five seconds on another node.
- Studio's page **Raster functions**, which *New item* and a row in Content for each function also lead to. The map viewer lists registered functions under *Shown as*, and tries one before it applies it.

Registering takes the privilege to publish tools. Replacing and deleting are its owner's and an administrator's. Each is written to the audit trail.

### 5.5 What this does not do

Functions that import `arcpy` or anything the tools' Python lacks; multidimensional input; key metadata, `selectRasters`; colour maps and attribute tables made by a function; running a function across several servers.

### 5.6 ~~INFERRED, for the owner to confirm~~ Confirmed by the owner 2026-12-30

(a) whoever may see an image may run the organization's functions on it; (b) a function that needs only an image is listed in every image service's `rasterFunctionInfos`; (c) a window, or a block of 1,024 cells, is told to the function as if it were the whole raster; (d) results are 32-bit floats, and
bytes are drawn unstretched; (e) of an XML template only the name and the description are read, and whoever registers it is told so; (f) a registered function cannot be an image service's own default look; (g) a template is optional, and a typed name wins over its name; (h) registering takes
the privilege to publish tools, and deleting is final, with no recycle bin; (i) the limits of §5.2 and §5.3.

## 6. Consequences

**Positive.** A method written once is drawn live over any image, by a class that also runs in ArcGIS where it uses numpy alone.

**Negative.** §3's. A map that names a deleted function shows that layer as failed until somebody chooses another.

**State.** The table `raster_function` (migration 175): the zip, what the function takes, its owner and its revision. On disk, one directory for each process that runs, removed when it ends.

## 7. Assumptions this decision rests on

| ID | Assumption | Status |
|---|---|---|
| — | What ArcGIS Pro 3.7 tells a function is what ArcGIS Server tells it | INFERRED, unmeasured |

## 8. Dependencies

ADR-043 (image services), ADR-325 (`GenerateRaster`), ADR-223 (tools written in Python, and the fence they run behind).

## 9. Revisit triggers

- Somebody needs a function that has to know the whole raster.
- Maps with registered functions wait for a free process.

## 10. Conditions

1. A published image service with a registered function is drawn by twenty people at once on the deployment this project runs, and the time of the built-in functions beside it is measured.
   **DISCHARGED 2026-12-31.** Measured on the development deployment, a server of 6 cores that other systems share, over an elevation
   image service of 7,200 by 9,500 cells. Each person asked for one map window of 1,000 by 750 cells after another, at a random place
   and one of three scales, for 30 s. Every answer was an image. Times are what the client waited, the network included.

   | Who draws | Function | Drawn | Median | 95th percentile |
   |---|---|---|---|---|
   | 1 | registered | 9 | 0.90 s | 3.43 s, the start of Python |
   | 1 | built-in `Hillshade` | 13 | 0.89 s | 1.31 s |
   | 20 | registered | 311 | 1.89 s | 3.35 s |
   | 5 | built-in, nobody else | 154 | 0.97 s | 1.84 s |
   | 5 of 25 | built-in, beside 20 who draw a built-in one | 57 | 2.72 s | 4.54 s |
   | 5 of 25 | built-in, beside 20 who draw the registered one | 65 | 2.20 s | 5.05 s |

   Twenty people with a registered function slow the built-in ones as much as twenty more people with a built-in one do, and not more:
   four processes at once keep the rest of the server free. The first drawing of a function took 3.9 s.
2. A function written by somebody else for ArcGIS Server is registered unchanged and its result compared with ArcGIS's.

## 11. Dissent

None recorded.
