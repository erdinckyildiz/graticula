# ADR-401 — Graticula Field shows a person's tasks: steps of workflows and tasks of maps in one list, each done with the app's own form

| | |
|---|---|
| **Status** | `ACCEPTED WITH CONDITIONS` |
| **Confidence** | `MEDIUM` |
| **Decided** | 2027-01-02 |
| **Supersedes** | — |
| **Superseded by** | — |

---

## 1. Context

Tasks are the first half of the third step of [ADR-398](ADR-398-graticula-field-starts-with-location-sharing.md); offline areas are the other half. The owner asked for everything on the list of 2027-01-02 (*"Hepsini yapalım"*), and tasks are on it.

The server already had work for people in two places. A workflow's job goes through steps, and a step waits for a member, a group or anyone ([ADR-387](ADR-387-a-workflow-moves-jobs-through-steps.md)). A web map can have a task layer whose rows are given to people, as ArcGIS Field Maps defines it ([ADR-286](ADR-286-field-maps-tasks-are-turned-on-in-studio.md)). The first could be done only in a browser and the second only in Esri's app. Neither could be done without a connection in an app of ours.

## 2. Alternatives considered

### Alternative A — a third kind of task, made for the app

**For.** One shape for the phone to read. **Against.** A third place for work to be kept, which neither Workflows nor Field Maps would know of.

### Alternative B — the job's page of Studio inside the app

**For.** No code for the phone. **Against.** It needs a connection, and the camera, a draft and sending later are what the app is for.

### Alternative C (chosen) — both kinds read into one list, each done with the app's form filler

**For.** Nothing new is stored on the server. Drafts, required answers, photos, the queue and refusals are there already ([ADR-399](ADR-399-graticula-field-opens-maps-and-collects-on-them.md) §5.2). **Against.** §3.

## 3. Counterarguments to the preferred option

- **Two kinds of task behave differently and look the same.** They do. A step asks for what its job needs; a map's task has a start, notes and photos. The screen shows what the kind has and no more.
- **A step finished without a connection may have been finished by somebody else.** It may. The phone then says so and keeps what was entered until the person gives it up (§5.4).
- **The list asks each map for its tasks.** It reads every map the person may open that has tasks turned on. An organization with hundreds of such maps would notice.

## 4. Evidence

Measured 2027-01-02 on the Android emulator (Android 15) against the dev server, signed in as a member who is no administrator, with a workflow of three templates and a map whose layer has tasks.

| Claim | Evidence |
|---|---|
| Both kinds are in one list, late ones first | ten tasks of two sources, the overdue ones at the top, and what anybody may take under its own heading |
| A map's task is done on the phone | started, a photo from the camera and a note added, finished: the row is *Completed* with its note and attachment |
| A step is done without a connection | its required answer and photo given in aeroplane mode; connected again, the job had both and was at its next step within 12 s, once |
| Somebody else was first | the same step finished at the desk meanwhile: the phone says the job is no longer there and offers to give the entry up |
| A step for anyone is taken and given back | both seen in the job |
| What is taken without a connection is the person's | the row had their name once connected |
| A notification opens the step the job is at | the step changed after the phone last read its list; the new step opened |
| A member who may not edit the layer | the task is there to be read, asks nothing, and names whom to ask |
| A person is told of a map's task once | on a test server: two told, an edit does not repeat it, and giving it to another, finishing or deleting it takes the notice away |

Unit tests: `TasksTest`.

## 5. Decision

### 5.1 What a task is

Two things are tasks: a step of a job that waits for the person or may be taken by them, and a row of a map's task layer that is theirs or nobody's and is not completed. Whose turn it is, and what a step needs, is decided by the server as it is in the browser. The codes of a task layer are read from the map's own `tasks-configuration.json`, so a map set up in ArcGIS works as one set up in Studio.

`GET /content/workflows/work?full=true` answers a person's steps with their jobs whole, at most 200, so that the phone has what it may need before it loses the connection. Without `full` the endpoint is as it was.

A task layer on another server is left out: the person's sign-in is not sent there.

### 5.2 The list

**Tasks** is a tab with the number that waits for the person. Their own come first, then what anyone may take. What is late is at the top, then what is due today, then what weighs more, then what is due sooner; or what is nearest first, by the last position the phone knows. Nothing is switched on to know it.

### 5.3 One task

A task is a form of the app's own filler. What the step needs is asked first and is required. A photo and a comment may always be added, and the job's other fields follow. Above it stand what it is about, when it is due, its instructions, the last three comments and the job's photos, with **Directions**, which opens the phone's own map app, and **Show on the map**. A half-filled task is a draft and goes on where it was left. What is nobody's is taken before it can be finished, so that one press does not end a job that a colleague may be on the way to; a step is not finished with nothing entered without a question. Where a job was planned is offered as the answer to *where is it* and never filled in. An instruction that names a field still empty says the field's label.

A job that names no map is shown on the one that was open last.

### 5.4 What is sent

*Finish* sends by itself, or waits under **Collected** and is sent when there is a connection. A task that waits is done on the phone: it leaves the list, and can be changed or undone until it is sent. Only what the person changed is written, so an answer given at the desk meanwhile stays.

A job's answers, photos and comment go before the step is finished, and each that arrived is remembered: a sending cut off goes on from there. The step is looked at first. If the job has left it, nothing is written and the phone says so. If it left because this phone finished it and lost the answer, it counts as sent.

Taking or giving back a step needs a connection, because two people could take one. Taking, starting or giving back a map's task does not: its row is written like any other edit, and the last one stands, as in Field Maps.

### 5.5 Who may

Nothing new. A step is done by whom the workflow names. A map's task is a row of a layer, and is changed by those who may edit that layer ([ADR-075](ADR-075-a-layer-is-edited-by-its-owner.md)). Studio already says which assignees may not.

### 5.6 Choices that were ours — INFERRED, for the owner to confirm

(a) Steps of workflows and tasks of maps are in one list, not two.

(b) What anyone may take is shown under the person's own, and is not counted on the tab.

(c) A photo and a comment may be added to any task, whether or not it asks for them.

(d) Two people who take one map task without a connection: the last one stands, and nobody is asked.

(e) A map's task can be finished without having been started.

(f) Making a task is not offered in the app. Work is given out at the desk, in Studio or Map Viewer.

### 5.7 Being told

A row of a task layer that an edit gives to somebody tells them, as a step that waits does ([ADR-400](ADR-400-members-are-told-and-the-server-sends-mail.md)): in Studio, on the phone and by mail, as they chose. It is told once. The notice goes when the task is finished, given to somebody else or deleted. One edit reads at most 200 such rows. On the phone it opens the task in the app.

### 5.8 Not done

- Making a task, or giving one to somebody else, in the app.
- Steps the server does by itself, and steps that failed. They are a manager's.
- Files other than photos added to a job from the phone.
- A route through several tasks.
- ~~Opening the map of a task without a connection. It is the other half of step 3.~~ Done the same day where an area of that map is on the phone: [ADR-402](ADR-402-an-area-of-a-map-is-kept-on-the-phone.md).
- iOS (ADR-398 §5.7).

## 6. Consequences

**Positive.** Work given out in Studio reaches the person who does it, and comes back with its evidence. Work made for Field Maps can be done in either app.

**Negative.** The phone has to keep up with two models the server may change.

**State.** No migration and no new setting. One parameter on one endpoint, and one more kind of notice in a table that was there. On the phone, in the app's own storage: the list as it was last read, with the jobs' fields, comments and file names. Signing out deletes it; what waits to be sent stays, as in ADR-399.

## 7. Assumptions this decision rests on

None in the register.

## 8. Dependencies

ADR-286 (tasks of a map), ADR-387 (workflows), ADR-398 and ADR-399 (the app), ADR-400 (notices).

## 9. Revisit triggers

- Somebody asks to give out work from the phone.
- An organization with so many maps with tasks that the list is slow to read.

## 10. Conditions

1. A step and a map's task finished without a connection arrive once each, with their photos. **DISCHARGED 2027-01-02** on the emulator (§4).
2. A design review of the list and of one task, in Turkish, Arabic and at twice the letter size, with no serious finding open. **DISCHARGED 2027-01-02:** four serious and seven minor findings, none critical; all eleven were corrected the same day and seen on the emulator.
3. A working day's tasks on a real phone. Needs the owner's phone, as ADR-399 condition 4 does.
4. The owner confirms §5.6.
