# ADR-371 — A hosted service may be a parcel fabric

| | |
|---|---|
| **Status** | `ACCEPTED WITH CONDITIONS` |
| **Confidence** | `HIGH` on the format, the limits and the rules (read from a fabric that ArcGIS Pro made, §4) · `MEDIUM` on the choices of §5.9, which are ours |
| **Decided** | 2026-12-28, under the owner's instruction to close every capability missing against ArcGIS Enterprise 12.2 (*"Hepsini sırayla yap"*). The choices of §5.9 are ours; the owner confirmed them on 2026-12-30. |
| **Supersedes** | — |
| **Superseded by** | — |

---

## 1. Context

A cadastre is more than a layer of polygons. A lot has boundary lines with dimensions that a surveyor measured, corners that
its neighbours share, and a plan or a deed that made it. When a lot is divided, the old one stays as history, with the
record that retired it. ArcGIS keeps this in a parcel fabric. Clients reach it through two extensions of a feature service,
`ParcelFabricServer` for the operations and `ValidationServer` for the topology.

## 2. Alternatives considered

### Alternative A — a topology in PostGIS

**Argument for.** Faces and edges that are shared by construction, kept by the database.

**Argument against.** Clients see ordinary layers and edit them one by one, so the shared edge would have to be guessed back
at every edit. Overlapping kinds of parcel, history and measured dimensions have no place in it, and it binds the fabric to one database.

### Alternative B — ordinary layers, and rules that find what does not fit (chosen)

Parcels, lines, corners and records stay features of an ordinary hosted service, as in ArcGIS. An operation changes them
together in one transaction. A validation compares what is there with what was validated last, and writes what breaks a rule to error layers.

## 3. Counterarguments to the preferred option

- Nothing stops an edit from breaking the fabric. It is seen at the next validation, as in ArcGIS.
- A validation reads the marks of every feature of the fabric: 8.5 s for 160,000 features, 0.6 s when nothing changed (§4).
- The least squares adjustment is our own. ArcGIS uses DynAdjust. §4 says how far the two are apart.

## 4. Evidence

**Read from ArcGIS, 2026-12-28.** ArcGIS Pro made a parcel fabric in a file geodatabase and wrote its description as XML.
The layers, their fields, the parcel type's properties, the relation classes and the limits were taken from it: 1,000 parcels for a build
and for a validation, 2,000 for a record's shape. The rule numbers come from the public enumeration of topology rules: 10, 21, 34, 37, 39, 40 and 42.

**Adjustment, the same network in both.** A consistency check gives the same coordinates within 0.2 mm. A weighted
adjustment gives them within 5.5 mm. The rest is a difference in the weight of a control point's longitude: ours is metres on the ground.

**Measured on this machine**, with 40,000 lots of 25 m made from another service's polygons:

| | |
|---|---|
| Loading them, with lines and corners | 61 s: 80,400 lines and 40,401 corners, none twice, no error |
| Validating all of it | 8.5 s |
| Validating when nothing changed | 0.6 s |
| Merging two lots | 0.17 s |
| Adjusting 400 lots | 1.5 to 2.3 s |

**Found while testing, and corrected.** A corner that an adjustment moves may lie on a neighbour's side where the neighbour has no vertex: the
neighbour gets one, or a gap opens. A load in parts must not judge the corners at the edge of a part, or it makes them twice.

## 5. Decision

### 5.1 Where a fabric lives

In a hosted feature service, on its own: a service has a parcel fabric or a network, not both. The coordinate system is a projected one.

### 5.2 What describes it

One JSON definition in the catalogue: the layers of records, points, connections, adjustment results, dirty areas and errors, and up to 50
parcel types, each with a polygon layer and a line layer. A type can be administrative (its parcels cover others) or strata
(its parcels lie above each other). The layers carry ArcGIS's field names in lower case, its aliases and its coded domains.

### 5.3 Operations

All of `ParcelFabricServer`'s: build, create seeds, reconstruct from seeds, shrink to seeds, merge, clip, divide, duplicate, change parcel type, delete, copy lines,
transfer, assign and reassign to a record, update history, merge points, set label positions, analyse and apply an adjustment. Each works on the caller's
version (ADR-369), in one transaction, and answers its edits when they are asked for. `async` answers a job.

### 5.4 Measures

Areas and misclosure come from the lines' dimensions, circular arcs included, on the grid or on the ground. The least squares adjustment is the
textbook's: directions as angles from the first at a point, distances, weighted control, solved in rounds, fifteen at most. It
writes adjusted places, residuals and error ellipses to its own layers, and changes the fabric only when it is applied.

### 5.5 Validation

The server keeps a mark of each current feature as it was last validated, for each version. What differs is a dirty area. `evaluate` with `topologyRules`
checks the rules where something differs, clears what is right and writes what is not. Beside the rules that ArcGIS's fabric has, parcels of one
type must not overlap (its code 3), unless the type is strata: a layer loaded twice is the commonest fault of a first load, and no rule about
boundaries sees it. Each pair is one error, on the smaller parcel. A parcel is historic here when a record retired it or when `IsRetired` says so by itself. Gaps are not looked for, since a road between lots is one, and the screen says so. An error that is made an exception stays one while it is in the same place.

### 5.6 What a client sees

The service document names layer 500000, type *Parcel Layer*. `queryDataElements` answers `esriDTParcelDataset`, and the element of every
layer says which part it has in the fabric. The dirty area and error layers are the server's: an edit there is refused, but for `isexception`.

### 5.7 Polygons that are there become parcels

The owner names a parcel type, a record and a polygon layer of any service they may read, with the fields of the names and the stated areas.
The load runs in the background in parts of 400 parcels, and can be stopped. When it is stopped or fails, what it made is taken away again.
Edits are refused meanwhile. ArcGIS does this in Pro, by appending to the layers and building.

### 5.8 The screens

The item page of a hosted feature service has a Parcels block under Settings, Feature layer, and a dialog behind it. The dialog sets the fabric
up and changes its parcel types, adds parcels, shows how far a load is, validates, and lists the errors with a link to each on the map. An
editor makes an error an exception there. A service without layers has the block too, since the fabric brings its layers.
Drawing, dividing and adjusting stay in ArcGIS Pro, as they do with ArcGIS Enterprise.

### 5.9 Choices that are ours (~~`INFERRED`~~ confirmed by the owner 2026-12-30)

(a) The rules look at current features only. (b) The names of the system layers in layer 500000's document are ours: no public page shows it.
(c) Administrative types take part in an operation when the operation names them, or when their boundary is touched. (d) `isretired` is a field
of ours, so that a client without the relation classes can draw current parcels alone. (e) A record of more than 2,000 parcels has their
box as its shape. (f) A load is undone as a whole. (g) A fabric cannot be set up while the service keeps branch versions; versions are turned on
after it. (h) Taking the fabric away leaves every layer and feature.

### 5.10 What it does not do

Heights in the fabric's layers; attribute rules in `evaluate`; `writeErrors`; the `ValidationStatus` field, since the dirty areas say it.
Each is refused or absent, and none is accepted and ignored.

## 6. Consequences

**Positive.** A cadastre keeps its parcels, history and dimensions in this server, and works on them with Pro's parcel tools.

**Negative.** §3's costs.

**State.** In the catalogue: `parcel_fabric`, its definition and the validated marks of each version (migration 161). In the datastore: ten layers and two
for each parcel type. Node-local: the definitions and marks used last, made again from the catalogue, the load that is under way,
and finished `async` answers, for an hour. A load that a restart cuts off leaves its parcels under its record, and `deleteParcels` or a new load is the way on.

## 7. Assumptions this decision rests on

None in the register. It rests on ADR-369's: a version is read through the same layers as the default.

## 8. Dependencies

ADR-369 (branch versions), ADR-370 (the description of a controller dataset, and its helpers), ADR-257 (layers made from a definition).

## 9. Revisit triggers

- A fabric of more than a million parcels: the marks are held whole then.
- An owner needs heights, or Pro refuses a service for a field that is absent here.

## 10. Conditions

1. ArcGIS Pro opens a service with a parcel fabric, builds and merges parcels in it, and validates. **PARTLY DISCHARGED
   2026-12-30**: Pro 3.7 knows the fabric, draws it and shows its parcel ribbon. Its tools Build Parcel Fabric, Validate Parcel
   Fabric, Analyze and Apply Parcel Least Squares Adjustment, Create Parcel Records, Create Parcel Seeds and Delete Parcels run
   on this server. Duplicate Parcels stopped in the tool's own check (ERROR 000584); the cause is not known. Create
   Record and Merge in Pro's window ask for Esri's Advanced Editing user type extension (ADR-285), so merging was not tried.
2. The Parcels dialog passes the interface review (ADR-034). **DISCHARGED 2026-12-28.** *First round: fifteen findings, all repaired. Second round, the same day: the fifteen hold; one serious finding (a refused set-up said as done when the dialog was closed meanwhile) and four minor, all repaired, and each run again as the reviewer had, with the answers held back.*
