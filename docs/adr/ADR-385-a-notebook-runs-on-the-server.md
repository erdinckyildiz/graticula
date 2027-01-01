# ADR-385 — A notebook runs on the server, as the member who runs it

| | |
|---|---|
| **Status** | `ACCEPTED WITH CONDITIONS` |
| **Confidence** | `HIGH` on running cells (measured on a local server) · `MEDIUM` on the ArcGIS side of it, which no ArcGIS client has used · `MEDIUM` on §5.9 |
| **Decided** | 2026-12-29, under the owner's instruction to close every capability missing against ArcGIS Enterprise 12.2 (*"Hepsini sırayla yap"*). The choices of §5.9 are ours; the owner confirmed them on 2026-12-30. |
| **Supersedes** | — |
| **Superseded by** | — (amended by [ADR-396](ADR-396-notebooks-may-run-on-a-machine-of-their-own.md): a machine for notebooks, and packages an administrator adds) |

---

## 1. Context

ArcGIS Enterprise has a Notebook Server: a member writes Python in the browser, the server runs it beside the data, and a finished notebook runs on a schedule. Graticula runs Python already: a toolbox is
published and each run is a fenced process with grapy in it ([ADR-223](ADR-223-user-tools-run-sandboxed-on-grapy.md)). What was missing is everything between two runs: a process that stays, cells, and the page.

## 2. Alternatives considered

### Alternative A — Jupyter Server beside Graticula

**For.** It is what everybody knows, with its extensions. **Against.** It is another service to run, secure and give a login to; its kernels reach the machine they run on; and a second product in the baseline
(`graticula → PostgreSQL`) needs a reason this does not have (CLAUDE.md §6).

### Alternative B — Python in the browser (Pyodide)

**For.** The server runs nothing. **Against.** GDAL, rasterio and grapy's native parts do not come with it whole, a layer has to travel to the browser to be read, and nothing runs when the page is closed.

### Alternative C (chosen) — a kernel of our own, in the sandbox that runs tools

## 3. Counterarguments to the preferred option

- **A kernel is a thing others have written.** `ipykernel` was looked at: it opens ports, and the fence closes the network. What is needed of it is small, one namespace, the last value of a cell, and its outputs in the
  file's form, and it is in one file (`_kernel.py`).
- **A process that waits costs memory.** §5.3 bounds how many wait and for how long.
- **Somebody else's notebook runs with the rights of the reader.** That is so in ArcGIS too. §5.4 closes what must never be reached from one, and the page asks first.

## 4. Evidence

| Claim | Evidence | Source |
|---|---|---|
| The file is a public format | Jupyter's *nbformat* 4 specification and its JSON schema | nbformat.readthedocs.io |
| Values given to a run go after the cell tagged `parameters` | the convention of Papermill, which ArcGIS's notebooks also name | papermill.readthedocs.io |
| The names of a task's fields (`createTask`, `cronSchedule`, `maxOccurrences`, `taskState`, `ExecuteNotebook`) | Esri's released Python library, `arcgis.gis.tasks` (Apache 2.0) | read 2026-12-28 |
| Cells run, stop, print, fail, draw tables, pictures and maps; the page finds its session again after a reload | walked in Chrome on a local server, at 1440, 390 and 320 px, in English, Turkish and Arabic | measured 2026-12-29 |
| A cell in a sleep of 40 s stops in under a second | `tests/test_kernel.py`. `_thread.interrupt_main` did not wake it on Windows; the C library's signal does | measured 2026-12-29 |

**Not read:** Esri's documentation of its Notebook Server administration. The endpoints of §5.5 are therefore ours and are not said to be compatible with it.

## 5. Decision

### 5.1 The item

A notebook is a `Notebook` item whose content is the `.ipynb` file. It is added, read, changed, shared, copied and exported as every document is. What the file has that Studio does not know (a widget's state, another
language's metadata) stays in it. A file of a format before 4 is refused, with the way to bring it up to date.

### 5.2 A session is a job

Opening one for a member writes a session and a job; a server with room claims the job and holds the process. Cells and what they answered are rows. So any node answers a request about any session, a page that was
closed finds its session as it was, and a server that stops ends its sessions saying so. What the cells had named is in the process alone and is lost with it.

### 5.3 The process

It is started as a tool's run is: the same fence (no network, its own directory, the system read-only), the same memory limit and a clean environment. It is spoken to over its standard input and output, one line of JSON at a time.

| Setting | Default | |
|---|---|---|
| `Graticula:Notebooks:Sessions` | 3 | processes a server holds at once; the next one waits |
| `Graticula:Notebooks:IdleMinutes` | 30 | an open notebook that runs nothing is ended |
| `Graticula:Notebooks:RunMinutes` | 120 | the longest whole run |
| `Graticula:Notebooks:CpuSeconds` | 7200 | processor time of one process |

A member has at most four open. *Stop* interrupts the running cell and keeps what was named. A cell that does not stop is ended with its process.

### 5.4 What a cell reaches

The process has no network. `graticula` (a module in it) asks the server through the same pipe, and the server asks its own pipeline as the member, as the assistant and MCP do. Read and written are `/rest/services`, content, and the search; the
administration of the server, members, sign-in and tokens are refused **whatever the member may do**. The member is looked up again each time, so a member who is disabled, or loses a privilege, loses it here at once.

`graticula.layer()` gives a GeoDataFrame, `feature_class()` and `raster()` a file for grapy, `publish()` makes a layer or an image service of the member's, `map()` draws one under the cell, `rest()` asks for anything
else that is open.

### 5.5 Endpoints

`/content/notebooks/{id}/session` (open, read, end), `/session/cells` (send cells, read what changed since a version), `/session/stop`, `/session/complete`, `/runs` and `/runs/{run}`. `GET /content/notebooks` says whether the caller may run one, and why not.

A **whole run** starts a new process, runs every cell of the saved notebook in order and stops at the first that fails. It may be given values for the names in the cell tagged `parameters`, and it may write its outputs into the
notebook.

### 5.6 Tasks

`/sharing/rest/community/users/{user}/tasks`, with ArcGIS's operations, keeps schedules of whole runs in UTC, at most every 15 minutes, 50 for each member. A run that was missed while the server was down runs once. A task runs as its
member; an administrator may pause and remove it and cannot change what it runs. One node of a site starts them.

### 5.7 The page

`/studio/notebook.html?id=` shows cells of words and code, runs them, saves, and has the whole runs and the schedule. Its keys are the ones notebooks have. *Tab* sets lines in and *Escape* leaves the field, and the page says so.
An output of HTML is cleaned as a member's words are; a script in it never runs. A map is drawn by the page's own library.

A notebook that is not the reader's asks once, before it first runs. The question says that another member wrote it and not who: a caller is told an owner's name only where Q-127 allows it. Who may not save is told that their changes are not kept, and is asked before the page is left. Saving compares with the item as it was read, and says so when somebody else changed it.

### 5.8 Who

Reading a notebook is the item's sharing. **Running** one takes the privilege to publish Python toolboxes (`content:publishTools`): it is the privilege to run Python on this server, and there is no weaker form of that.

### 5.9 Choices that are ours (~~`INFERRED`~~ confirmed by the owner 2026-12-30)

(a) `content:publishTools` is used again, not a new privilege.

(b) `supportsHostedNotebooks` stays `false` in the portal's own answer. A client that reads `true` looks for ArcGIS's Notebook Server and its containers, which are not here.

(c) Nothing is installed from a notebook: the packages are the image's (numpy, pandas, geopandas, rasterio, scipy, matplotlib, PyTorch and grapy among them). There is no `%pip`, no shell and no internet.

(d) A session's files go with it. What is to stay is published or added as an item.

(e) Four sessions for each member, three for each server, 30 minutes idle.

(f) `$…$` mathematics is shown as it is written.

(g) A deleted notebook takes its schedule with it; one brought back from the recycle bin has to be scheduled again.

(h) Runs are kept for 30 days.

## 6. Consequences

**Positive.** Analysis beside the data, on a closed network, with nothing more to install; and the schedule ArcGIS's administrators use notebooks for.

**Negative.** A kernel of our own to keep. A server that lets members run Python must have the memory for it: up to three processes at the tool memory limit, beside the tools' own.

**State.** Migration 171: sessions, cells and tasks in PostgreSQL. A process is on the node that holds the job, and nothing else of a session is.

## 7. Assumptions this decision rests on

None in the register.

## 8. Dependencies

ADR-223 (the sandbox and its fence), ADR-264 (a document whose content is JSON), ADR-341 (the pipeline asked as a member), ADR-324 (site-wide work done by one node).

## 9. Revisit triggers

- Somebody needs a package the image does not have.
- An ArcGIS client is found that runs notebooks of a portal that says `supportsHostedNotebooks: false`.
- Members ask for a notebook that may read the internet.

## 10. Conditions

1. The page passes the interface review (ADR-034). **DISCHARGED 2026-12-29**: a second round found every repair of the first holding.
2. A notebook runs in the published server image, behind the fence, with matplotlib in it. **DISCHARGED 2026-12-30** on the showcase, which runs the published v2.0.24 image: a run with a parameter drew a chart with
   matplotlib 3.11.2 and was kept in the notebook, and the fence refused `/etc/hostname`, `/tmp` and the network.
