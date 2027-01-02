# ADR-387 — A workflow moves jobs through steps

| | |
|---|---|
| **Status** | `ACCEPTED WITH CONDITIONS` |
| **Confidence** | `HIGH` on the engine and the rights it runs with (tested, and walked) · `MEDIUM` on whether the kinds of step are the right ones · `MEDIUM` on §5.9 |
| **Decided** | 2026-12-29, under the owner's instruction to close every capability missing against ArcGIS Enterprise 12.2 (*"Hepsini sırayla yap"*). The choices of §5.9 are ours; the owner confirmed them on 2026-12-30. |
| **Supersedes** | — |
| **Superseded by** | — |

---

## 1. Context

ArcGIS Workflow Manager moves jobs through steps: somebody goes to a place, somebody checks, the server runs a tool, and everybody sees where a job stands. Graticula had the forms, the tools, the notebooks and the maps such steps use, and nothing to say
whose turn it is.

## 2. Alternatives considered

### Alternative A — a hosted table and a dashboard

**For.** Nothing to build: a column says the status. **Against.** Nothing says who may move a row to what, nothing is done by itself, and no one is told what waits on them.

### Alternative B — a workflow engine beside the server

**For.** They are mature. **Against.** Another product and database (CLAUDE.md §6). It knows nothing of the members, groups and items of this one, and draws no map.

### Alternative C (chosen) — an item that holds the steps, and an engine of our own over the platform database

## 3. Counterarguments to the preferred option

- **ArcGIS's clients do not open it.** Workflow Manager has an item and a REST interface of its own. Neither was read for this decision and neither is claimed. A workflow made here is Graticula's, and one made there does not open here.
- **An engine is a product of its own.** So it stays small: nine kinds of step, conditions on one value, no loops over data, no timers.
- **The server acts for somebody who is not there.** §5.4 is the whole of the answer.

## 4. Evidence

| Claim | Evidence | Source |
|---|---|---|
| Ways that split, meet, return and end; a rule with no answer; who may do what | 29 tests over the engine, which has no database in it | `tests/Graticula.Platform.Tests/WorkflowEngineTests.cs` |
| A job goes from its creation to its end, with a webhook, a tool, a notebook, a job of a job | walked over REST and in Chrome on a local server, as its owner and as a viewer | measured 2026-12-29 |
| The pages at 1440, 1100, 390 and 320 px, in English, Turkish, German and Arabic, dark and in forced colours, by keyboard both ways | measured | 2026-12-29 |

**Not read:** the format and the REST interface of ArcGIS Workflow Manager. What it does is general knowledge of the product. No sentence here says that Graticula does a thing *as* it does.

## 5. Decision

### 5.1 The item

A `Workflow` item is a JSON document: templates, and the groups that manage and create jobs. A **template** has fields, steps and the ways between them. It says its jobs' priority, how many days they have, and whether one has a place.

A **job** is a row in the platform database (migration 172). It keeps the template it was created from, so changing the workflow changes no job under way.

### 5.2 The kinds of step

| Who | Steps |
|---|---|
| **A person** | something to do · a question whose answer chooses the way · an address to open (a map, a form) · the job's place to set |
| **The server** | decide by a rule · set values · call an address · run an analysis tool · run a notebook · create another job |

A step names who does it: anyone who may open the workflow, a member, a group, whoever created the job, whoever has it. It may need fields filled in, or a file. Several ways may leave a step at once, and a step may wait until all of them have come.

A way with no step at its end ends the job, once nothing else is under way.

### 5.3 Who may do what

| | Create | Do a step | Hold, cancel, give the job | Skip, move, remove | Change the design |
|---|---|---|---|---|---|
| Whoever may open the item | ✓, unless groups are named | the steps that are theirs or anyone's | | | |
| Whoever created or has the job | | ✓ | ✓ | | |
| Managers (named groups) and whoever may edit the item | ✓ | ✓ | ✓ | ✓ | editors only |

**A job is shown to signed-in members only**, for a public item too: it names people and says what they did.

**A job or a step is given only to somebody who may open the workflow.** The server refuses the rest and says that the item has to be shared first. A design is saved all the same, since it is often written before it is shared; what cannot be reached is then said.

### 5.4 Whose rights the server acts with

**Those of whoever last saved the workflow**, never of whoever moved the job. Otherwise a member could write a step that calls an address or runs a tool, and wait for an administrator to press *Done*.

The server records who saved, with a digest of what was saved. Where the content is not what that member saved — a synchronising collaboration wrote it, or the record is missing — the step **fails with a sentence** and does nothing. It fails too when the
member may no longer sign in. The design page says whose rights are used, before it is saved.

The other limits:

- An address is called through the guard of every webhook ([ADR-266](ADR-266-a-webhook-tells-another-system-what-changed.md) §4): it cannot reach what that one may not. A value of a job cannot stand in the host part, and is escaped elsewhere.
- Jobs that create jobs go ten deep. A job that would go round without a person's step is stopped.
- A job's file is always sent as a download, never opened on this origin.

### 5.5 When a step of the server fails

An address is tried three times. Then the step stands as *failed*, with its reason, and the job waits on the workflow's managers and on whoever has the job, or created it when nobody has: they try again, or a manager skips it. It stands in their *My work* and in the row's label. What a tool or a notebook runs is one of this server's own jobs, and its
messages are where those are.

One node does the server's steps at a time. After a restart the ones under way go on.

### 5.6 The pages

`/studio/workflow.html?id=` lists the jobs, with a map of them, and opens one: what waits on the reader is first, then the fields, the place, the files, a drawing of the way, and the comments and history. With no `id` it is **My work**: every job that waits on
the reader, in any workflow. `#design` changes the templates, as a list and as a drawing that say the same.

*New item › Workflow* begins with an inspection, a data review or two steps. **Workflows** is one of Studio's apps.

### 5.7 REST

Under `/rest/content/workflows/{id}`: the workflow, its jobs with their filters, one job, and one request for each thing that can be done to it. `/rest/content/workflows/work` is *My work*. The names are ours.

### 5.8 What it does not do

~~No mail: the server sends none, and a step that calls an address may tell a system that does.~~ Since 2027-01-02 the member a step waits for is told, in Studio, on the phone and by mail ([ADR-400](ADR-400-members-are-told-and-the-server-sends-mail.md)). No timers or schedules, no loops over the records of a layer, no reports over jobs beyond their list. No step for desktop programs.

### 5.9 Choices that are ours (~~`INFERRED`~~ confirmed by the owner 2026-12-30)

(a) **The item type is `Workflow`**, not ArcGIS's `Workflow Manager Service`: a program that finds that type would expect that product's interface.

(b) **A workflow with no groups named lets everybody who may open it create jobs.**

(c) **A step of a group is anyone's of the group** until one takes it. Then only that member, or a manager, does it or gives it back.

(d) **A manager can skip any step.** The history says so.

(e) **A cancelled job can be opened again where it stood**; one that is done, only at a step a manager chooses.

(f) **Removing a job removes its history.** Cancelling keeps it. The dialog says both.

(g) **Saving the design takes over its rights at once**, for jobs created from then on. A job under way keeps the rights it began with.

(h) **The addresses in a design are read by everybody who may read the item.** The page says so where one is written.

(i) **Two people changing a design at once are asked**, not merged.

## 6. Consequences

**Positive.** An organisation can give out work, see where it stands and let the server do the middle, on one server and one database.

**Negative.** §3's. A template with a mistake keeps it in the jobs already created; a manager moves them past it.

**State.** `workflow_author`, `workflow_job`, `workflow_event` and `workflow_file`, all under the tenant floor. Files are in the database, up to 25 MB each and 100 for a job. Removing the item removes its jobs.

## 7. Assumptions this decision rests on

None in the register.

## 8. Dependencies

ADR-266 (where webhooks may go), ADR-264 (a document whose content is JSON), ADR-385 (notebooks run), ADR-376 (analysis tools).

## 9. Revisit triggers

- Somebody needs a job made in ArcGIS Workflow Manager to go on here.
- The server learns to send mail.
- A step is wanted at a time, not after another.

## 10. Conditions

1. The screens pass the interface review (ADR-034). **DISCHARGED 2026-12-29:** two rounds. The first gave 27 findings. The second confirmed 25 of the repairs and gave two larger and six small findings, with the word that they need no third round; all eight were repaired and measured in three languages from 1440 to 320 pixels.
2. A workflow with a tool, a notebook and an address runs from its creation to its end in the published server image.
   **DISCHARGED 2026-12-30** on the showcase, which runs the published v2.0.24 image: a toolbox's tool (21 made 42), a notebook and
   an address each wrote what the job keeps, and the job ended done.
