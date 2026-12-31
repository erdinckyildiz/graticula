# ADR-370 — A hosted service may be a utility network or a trace network

| | |
|---|---|
| **Status** | `ACCEPTED WITH CONDITIONS` |
| **Confidence** | `HIGH` on what a trace answers (compared answer by answer, §4) · `MEDIUM` on the choices of §5.8, which are ours |
| **Decided** | 2026-12-28, under the owner's instruction to close every capability missing against ArcGIS Enterprise 12.2 (*"Hepsini sırayla yap"*). The choices of §5.8 are ours; the owner confirmed them on 2026-12-30. |
| **Supersedes** | — |
| **Superseded by** | — |

---

## 1. Context

A utility company asks its map questions that a feature query cannot answer: which customers lose power when this switch
opens, which valves shut this pipe off, what feeds this meter. ArcGIS answers them with the utility network, and with the
trace network, which is the same idea without subnetworks. Both are extensions of a feature service, `UtilityNetworkServer`
and `TraceNetworkServer`, and ArcGIS Pro, Field Maps and the ArcGIS SDKs speak to them through a published REST interface.

ADR-322 gave the server travel over streets. That graph is a cost to get from one place to another; this one is a thing
that is connected or is not, with devices that have sides, containers with contents, and a direction of flow.

## 2. Alternatives considered

### Alternative A — pgRouting, or recursive SQL over the layers

**Argument for.** No graph in the server's memory.

**Argument against.** Terminals, associations, conditions on attributes, subnetworks and filters are not what either knows. A
trace over fourteen thousand features in SQL is seconds, and it would tie the network to one database.

### Alternative B — a graph library behind a port

**Argument for.** Less to write.

**Argument against.** What is hard here is not the walk. It is what stops it, what it includes, and what is an error, and a
library brings none of that.

### Alternative C — a graph of our own, made from the service's layers when the network is validated (chosen)

The features stay ordinary features of an ordinary hosted service. The server keeps a snapshot of them as they were last
validated, builds the graph from it in memory, and answers traces from the graph.

## 3. Counterarguments to the preferred option

- A network is held in memory: about 300 MB for a million features (§4). A server keeps the eight used last.
- Validating reads the network's layers again, whole. An edit in a network of a million features costs a full read at the next validation.
- The rules about what may connect to what are ArcGIS's, and are described only in its public documentation and by its answers.
  Where those are silent we measured, and where we could not measure we chose (§5.8).

## 4. Evidence

**Compared with ArcGIS, 2026-12-28.** Esri's public sample server has an electric distribution network of 15,326 features and
9,499 associations. It was loaded into a hosted service here through the ordinary requests, its data element and rules were
imported (§5.2), and the same traces were asked of both. An answer counts as the same when every element is: feature,
terminal, and the part of a line.

| Traces | The same |
|---|---|
| Every kind of trace from ordinary places | 84 of 88 |
| Conditions, filters, functions and scopes, one by one | 192 of 220 |
| Results of functions (sums, counts, averages) | 18 of 18 |
| Isolation, barriers and combinations | 154 of 160 |

The network has no errors in either server. Its two subnetworks, updated here, gave no sampled line another name, and their
lines have the length ArcGIS wrote: 76,124.4382253 and 128,872.9404201 feet.

**What the differences are.** Two paths of equal cost, where either is right. Barriers and filters that are functions, whose
result depends on the order of the walk. One ring of 31 lines. And one that we do not follow: ArcGIS takes the length of
the line a trace starts on out of a sum even when the function's own condition had left that line out of it.

**Learned from the answers, and in no document.** Two ends are one place within 2√2 tolerances. A place where only lines meet
is never in an answer. A line inside a trace is answered in parts, and a sum takes each part's share. A device whose flow comes both ways is
indeterminate. A trace that reaches controllers of two subnetworks is an error. An isolation that starts at a closed thing
isolates only that. Two lines that a rule joins through a junction may also meet without one.

**Size**, one development machine, the same network repeated side by side:

| Features | Graph made in | Memory | Snapshot | A trace of 14,300 |
|---|---|---|---|---|
| 15,326 | 70 ms | 5 MB | 1 MB in 31 ms | 2–17 ms |
| 153,260 | 385 ms | 48 MB | 11 MB in 0.2 s | 2–6 ms |
| 980,864 | 1.6 s | 303 MB | 73 MB in 0.9 s | 2 ms |

## 5. Decision

### 5.1 Where a network lives

A network belongs to one hosted feature service, and one service has at most one. A utility network and a trace network are
one engine with two faces. Removing a network keeps every layer.

### 5.2 What describes it

One JSON description: which layers take part and as what (device, junction, line, assembly, structure, table), which fields
hold the asset group and type, terminals and their paths, attributes and the fields they are read from, domain networks,
tiers and rules. The owner sets it up with `POST /admin/services/{name}/network`, from a description of ours or from an
ArcGIS network's own `dataElement` with its rules table. A description that names a field or a layer that is not there, or gives a layer
a role that its geometry cannot have, is refused before anything is made.

The server adds what the owner need not know about: GlobalIDs where a layer has none, the fields it writes itself, and its
own layers — associations, subnetworks, dirty areas, rules, and the subnetworks' lines. These are ordinary layers of the service.
Dirty areas and rules are written by the server only, and an edit to them is refused.

### 5.3 Validation

What is dirty is a difference, not a note: the layers as they are now against the snapshot. So an edit by any door is found,
and an edit undone is clean again. Validating takes the chosen area's changes into the snapshot, builds the graph and finds
every error again.

Each branch version (ADR-369) is validated apart. A new version begins with the default's snapshot. What a reconcile or a
post brings over was validated where it came from and is not dirty.

### 5.4 Traces

Connected, subnetwork, subnetwork controllers, upstream, downstream, loops, shortest path, isolation and path; with
starting points, barriers and stopping points, conditions on attributes and categories, function barriers, filters,
propagators, functions, output filters, and containers, content and structures. Results as elements, features, one geometry,
connectivity, associations, paths and controllers. Traces kept by name.

### 5.5 Subnetworks

A device's terminal is made a controller. Updating a subnetwork traces it, writes its name on every feature it reaches, draws
its line and writes its sums. Exporting one writes it to a file, and with the acknowledgement forgets its deleted controllers.

### 5.6 What a client sees

The service document names the network's layer, which has the id 500000 and holds no features; that layer's document says where the system layers
are; `queryDataElements` answers the description in ArcGIS's form. An association's type is taken in words or as a number,
and `deleteAssociations` as ArcGIS 12.0 sends it.

### 5.7 Who may do what

Whoever may read the service may trace it. Whoever may edit it may validate, and make and update subnetworks. Enabling and disabling the
topology, and setting the network up, are the owner's and an administrator's.

### 5.8 Choices that are ours (~~`INFERRED`~~ confirmed by the owner 2026-12-30)

(a) No rules of a kind means that everything of that kind may connect; ArcGIS connects nothing then. (b) An asynchronous request is
carried out at once and its job is finished when it is answered. (c) `forceRebuild` does what a validation does, because every validation finds all errors again. (d) A trace at a
`moment` before the last validation is refused, since the earlier graph is not kept. (e) An export with an acknowledgement needs
a clean subnetwork in the default version. (f) An invalid association is accepted when it is written and is an error when the
network is validated; ArcGIS refuses it unless the client asks for that. (g) The network's layer is numbered 500000. (h) A network cannot be set up while the
service keeps branch versions: its own layers have to be added first.

(i) The distance at which two ends are one place is a millimetre in the unit of the layers' coordinate system when the set-up
says none; ArcGIS takes it from the network's own spatial reference. (j) Saving a change of the set-up turns the network off.
ArcGIS asks for that before the change.

### 5.9 What it does not do

Telecom circuits and unit identifiers; network diagrams; propagator substitution and resetters; connectivity inference;
Arcade expression barriers; related records in a result; answers in protocol buffers. The root document says so in its capabilities.

### 5.10 The screens

The item page of a hosted feature service has a Network block, under Settings, Feature layer, and a Network dialog behind it. The dialog sets a network up
by naming each layer's role, or imports ArcGIS's description. It turns the network on, validates it, and lists each error with
the feature's number and a link that shows it on the map. It lists the subnetworks and updates them. A reader sees the
same page without what they may not do.

Map Viewer has a Trace tool when a layer of the map belongs to a network: starting points and barriers from the map by pointer or
by keyboard, every trace of §5.4 but path, conditions, sums, named traces, a result per layer with CSV, and a device made or unmade a
controller.

What supports them, and is anybody's to use:

- `webmap.html?service=…&feature=layer,objectid` goes to one feature and marks it, and `network=open` on the item page's address opens the dialog.
- The server draws its own layers when it makes them: dirty areas as outlines, a subnetwork's line as a wide pale band. The
  service document says `defaultVisibility: false` for both, and Map Viewer now follows that word in any service.
- The setup's answer says the unit of the layers' coordinate system, its length in metres and the default distance.
- A box the size of the world, asked of a layer in a projected reference system, folded up and found nothing, so a
  network in a state plane was empty at low zooms. The features are moved to the box now, not the box to the features.

## 6. Consequences

**Positive.** A utility can move its network's description over, trace it from the same clients, and keep it in versions.

**Negative.** §3's costs.

**State.** In the catalogue: `utility_network`, its validated snapshot for each version, its moments and its named traces
(migration 160). In the datastore: up to five more layers in the service. Node-local: the graphs of the networks used last,
made again from the snapshot, whose stamp is asked on each request; and the finished answers of `async` operations, for an hour.

## 7. Assumptions this decision rests on

None in the register. It rests on ADR-369's: a version is read through the same layers as the default.

## 8. Dependencies

ADR-369 (branch versions), ADR-257 (layers made from a definition), ADR-322 (`NAServer`, which is a different network).

## 9. Revisit triggers

- A network of more than two million features.
- An owner needs telecom circuits or network diagrams.
- Validation of a large network is waited for: read only the changed rows then.

## 10. Conditions

1. ArcGIS Pro opens a service with a network, traces it and validates an edit. **PARTLY DISCHARGED 2026-12-30**: Pro 3.7 opens
   the service and `Describe` calls it a `UtilityNetwork`; the data element had to say its `properties` first, without which Pro
   stopped working. Pro refuses to validate, to add trace locations and so to trace (ERROR 003322): it asks for Esri's
   Advanced Editing user type extension, which only Esri's portal gives and this product does not imitate (ADR-285). The rest needs
   an account that has it.
2. The set-up and the trace panel pass the interface review (ADR-034). **DISCHARGED 2026-12-28.** *First round 2026-12-28: two critical and thirteen serious findings, all repaired. Second round, the same day: two critical, five serious and eight minor, all repaired. Third, narrow round: no critical, three serious and five minor, all repaired and each step that showed one run again; the reviewer confirmed all eight the same day, and its one leftover, a sentence said only behind another service's dialog, is now said in that dialog too.*
