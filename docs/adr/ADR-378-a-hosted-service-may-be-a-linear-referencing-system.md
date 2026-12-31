# ADR-378 — A hosted service may be a linear referencing system

| | |
|---|---|
| **Status** | `ACCEPTED WITH CONDITIONS` |
| **Confidence** | `HIGH` on the operations and their parameters (read from ArcGIS's public pages) · `MEDIUM` on the choices of §5.10, which are ours |
| **Decided** | 2026-12-29, under the owner's instruction to close every capability missing against ArcGIS Enterprise 12.2 (*"Hepsini sırayla yap"*). The choices of §5.10 are ours; the owner confirmed them on 2026-12-30. |
| **Supersedes** | — |
| **Superseded by** | — |

---

## 1. Context

Roads, railways and pipelines are described along a route: *D100, kilometre 12.4*. An accident, a speed limit or a pipe
section is an event at a measure or between two. When the road is rebuilt, the route changes, and each event must either keep
its place on the ground or keep its measure. The old route stays as history.

ArcGIS keeps this in a linear referencing system. Its clients (the linear referencing tools of ArcGIS Pro, Event Editor, scripts) use one
extension of a map service, `LRServer`. grapy already held such a system in a file (ADR-252). The server had nothing.

## 2. Alternatives considered

### Alternative A — PostGIS's own functions (`ST_LineLocatePoint`, `ST_AddMeasure`)

**Argument for.** They exist and are fast.

**Argument against.** They answer where a measure is on one line. They have no gaps, no routes made of several centerlines, no
history, no rules for events, and no other database has the same ones.

### Alternative B — ordinary layers, and our own route editor in the core (chosen)

Routes, centerlines, calibration points and events are features of an ordinary hosted service, under ArcGIS's field names. The core holds the
rules, without a database: it reads the rows it needs into a sheet, changes them, and hands back what differs, which is written in one transaction.
The same sheet serves the parcel fabric (ADR-371).

## 3. Counterarguments to the preferred option

- An operation on a whole network reads the whole network. §4 says what that costs.
- Between a route edit and the next `applyEventBehaviors`, events lie on the old shape of their route. It is so in ArcGIS, and the
  screen counts the edits that events do not follow yet.
- The rules for measures, gaps and events are written from public pages. Where a page is silent, we chose (§5.10).

## 4. Evidence

**Read.** The REST pages of the linear referencing service, its layer resources and its operations, and the pages of the tools and event
behaviours of ArcGIS Location Referencing. ADR-252 §5.9 had already settled the measures for a file, and the server follows it.

**Tests.** 47 in the core, over the editor alone, and one conformance test that sets a system up, loads routes, edits them, moves events and takes the
system down, over HTTP.

**Measured on this machine**, on a network of 5,000 routes of 1 km, with ten line events on each:

| | |
|---|---|
| Appending the 5,000 routes, with centerlines, calibration points and log rows | 40 s |
| Appending 50,000 events, each placed on its route | 46 s |
| Finding the 14,800 intersections of the network with itself | 9.3 s |
| Turning 1,000 measures into places, and 1,000 places into measures | 0.7 s and 0.6 s |
| Reversing a route | 0.5 s |
| Moving the events after an edit | 2.3 s |

A load costs about 1 ms for each row that it writes, on the same path as every feature edit, and it is done inside the request.

**Found while building.** A measure rounded beside a corner leaves a piece of a millimetre, so a measure within the tolerance of a vertex is
the vertex. A created route has no event to move, so it is not counted as an edit that events have to follow.

## 5. Decision

### 5.1 Where a system lives

In a hosted feature service, on its own: a service has a linear referencing system, a network or a parcel fabric, not two of them. The
coordinate system is a projected one. A system has up to 20 networks and is set up before the service keeps branch versions.

### 5.2 What describes it

One JSON definition in the catalogue: the networks with their unit, precision, gap rule and way of making route ids; the event layers with a rule for each
kind of edit; the intersection layers; the rules of dominance. The server makes the layers: one for each network, event layer and intersection
layer, and centerlines, calibration points, centerline sequence, redlines and the edit log. Fields have ArcGIS's names in lower case.

A network may stand on lines, as a pipeline does, and another may be derived from it, with one route for each line.

### 5.3 Time

Every route and event has a time from and a time to, and the end is not part of it. An edit holds from its date to the end of the
record that it meets, and leaves later records as they are. What it replaces is ended, not deleted.

### 5.4 Edits

All of `LRServer`'s: create, extend, retire, reassign, realign, reverse and rename a route, split and merge centerlines, change calibration
points, redraw a line for cartography, and add, change, split, merge and retire events. Each `applyEdits` is one transaction in the
caller's version (ADR-369).

### 5.5 The edit log, and how events follow

Every route edit writes a row to the edit log. `applyEventBehaviors` reads the rows that are not processed, and does with each event what its
layer's rule says: stay in place, move with its measure, end, snap to another route, or cover the new part.

### 5.6 Locks

When the owner turns conflict prevention on and the service is branch versioned, an edit of a route needs a lock on it. The lock lasts until the version is
posted or deleted. A version that has not seen the default's edits of a route is told to reconcile first.

### 5.7 Loading, asking and exporting

Routes, events and calibration points are appended from an uploaded file (shapefile, file geodatabase, CSV or JSON). An event that names a
route that is not there yet is kept without a place, and is placed by the edit that brings the route or its measures (`placedEvents`). Queries turn places into measures and
back, translate between networks, overlay event layers, list concurrent routes and check events. A network is exported to a file geodatabase, shapefile or JSON. An
asynchronous request is answered by a job that is already finished.

### 5.8 The other doors to the same layers

A feature edit through `FeatureServer`, WFS or OGC API would break a system unseen. So routes, events and intersections accept only
their other fields there, and calibration points, the sequence, redlines and the log accept nothing. Centerlines may be added and
redrawn, and the routes follow. They are not deleted while a route uses them.

### 5.9 The screen

The item page of a hosted feature service has *Linear referencing* under Settings, Feature layer, and a dialog behind it. It sets a system up and changes it,
adds routes and events from layers that are there already, updates the events, finds the intersections, and finds a place by its route and measure.
Editing a route stays in ArcGIS Pro.

What a load could not place is said by cause, with the rows, and counted on the main page until it is placed. A system that is taken down leaves its
definition behind (`lrs.removed_at`), and setting one up on the same service starts from it: the layers are found by their names, and the
unit and the route ids of a network that has routes cannot be changed then either.

### 5.10 Choices that are ours (~~`INFERRED`~~ confirmed by the owner 2026-12-30)

(a) A date that is left out is today at midnight UTC; a created route without one has always been there. (b) Line order goes in steps of 100. (c) A new
route needs no lock, and a route's lock covers its events. (d) An event that is added off its route is refused by `applyEdits`; an appended one is
kept, with ArcGIS's word for the fault in `locerror`. (e) A split keeps the original on the first half. (f) An equation point starts a new route
on a network with lines and is refused on others. (g) A station such as `12+50` counts hundreds, or thousands when three digits follow the sign.
(h) When a middle route of a line ends, an event that spans it goes on at the next route. (i) A place that a feature names by a referent is answered as that
referent's own. (j) The numbers of units and gap rules in the layer documents are those of ArcGIS's public enumerations as we read them.
(k) Dominance rules are tried in their order. (l) These parameters are ours and marked so in the code: `source` (read a published layer instead of an upload),
`measures` (give the routes their measures in the same request), `issueCount` and the counts `noRoute`, `noMatch`, `partialMatch`, `changedEvents` and `placedEvents` in a job's result, and in the root document `unprocessedEdits`, `userMayEdit` and `userMayManage`.

### 5.11 What it does not do

An event layer of another service cannot be registered: `eventName` is refused. Offsets in degrees are refused, since a system is
in a projected plane. A PBF answer writes 0 for a measure that a route does not have, because its integers have no word for *none*; JSON says `NaN` as ArcGIS does.
Address ranges in a split are accepted and change nothing. Data Reviewer and the field map rules of Event Editor are not part of the service.

## 6. Consequences

**Positive.** A road or pipeline agency keeps its routes, their history and what lies on them in this server.

**Negative.** §3's costs.

**State.** In the catalogue: `lrs` (the definition), `lrs_lock` and `lrs_habit`, what each person has set for their edits (migration 165). In the datastore: five layers and tables, and one for each
network, event layer and intersection layer. Node-local: definitions read last, made again from the catalogue, field names of the layers a door
checks, and exported files for an hour, on the node that made them.

## 7. Assumptions this decision rests on

None in the register. It rests on ADR-369's: a version is read through the same layers as the default.

## 8. Dependencies

ADR-252 (the same system in a file), ADR-369 (branch versions), ADR-371 (the sheet), ADR-257 (layers made from a definition).

## 9. Revisit triggers

- An agency's network does not fit the times of §4.
- Pro refuses a service for a field or a number that is different here.

## 10. Conditions

1. ArcGIS Pro opens a service with a linear referencing system, creates and realigns a route in it, and applies the event behaviours.
   *(2026-12-30: not checked. Pro asks for the Location Referencing licence, which the computer used does not have.)*
2. The Linear referencing dialog passes the interface review (ADR-034). *(Round 1 on 2026-12-29: one critical, seven major and thirty minor findings, all repaired. **DISCHARGED 2026-12-29**: round 2 found the thirty-eight repaired and one major more, that a route added later did not place the events that waited for it. It does now, and the round's minor findings are repaired: 84 waiting events were placed by loading their 84 routes.)*
