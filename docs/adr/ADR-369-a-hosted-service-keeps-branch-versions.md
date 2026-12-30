# ADR-369 — A hosted service keeps branch versions

| | |
|---|---|
| **Status** | `ACCEPTED WITH CONDITIONS` |
| **Confidence** | `HIGH` on what a version holds and how it is merged (measured, §4) · `MEDIUM` on the choices of §5.9, which are ours |
| **Decided** | 2026-12-27, under the owner's instruction to close every capability missing against ArcGIS Enterprise 12.2 (*"Hepsini sırayla yap"*). The choices of §5.9 are ours; the owner confirmed them on 2026-12-30. |
| **Supersedes** | — |
| **Superseded by** | — |

---

## 1. Context

ArcGIS lets several people edit one feature service apart from one another: each in a *branch version*, reconciled with
the default version and then posted to it, through `VersionManagementServer` and `gdbVersion` on the service's own
requests. The utility network and the parcel fabric are built on it. ADR-078 gave hosted layers a history and named
branch versioning as *"a new ADR, not an extension of this one"*. This is that ADR.

ADR-205 §5d is a different question: versions on a customer's own registered tables. The owner put that off, and it
stays put off. ADR-217 still refuses to misread a class that ArcGIS itself versioned.

## 2. Alternatives considered

### Alternative A — copy the table for every version

**Argument for.** Nothing to work out at read time.

**Argument against.** A version of a million features that changes three costs a million rows, and the merge has to find
the three by comparing everything.

### Alternative B — ArcGIS's own storage: every state of every row in one table

**Argument for.** One table, one rule.

**Argument against.** Every reader of the default version, tiles included, pays for versions it never asks about, on every
request. The table's own keys and indexes stop meaning what they say.

### Alternative C — the changes beside the table, over its history (chosen)

The default version is the table as it always was. A version is the default as it was at one moment (ADR-078's history),
with the version's own changes over it, read through one PostgreSQL view for each version.

## 3. Counterarguments to the preferred option

- A read in a version costs more than one in the default, most for a whole-table count or sort (§4).
- A layer's history cannot be turned off or pruned past a version's moment while versions stand.
- A version makes objects in the datastore: a companion table for each layer, and a view for each version of each layer.

## 4. Evidence

200,000 points, PostgreSQL 16, 2026-12-27, one development machine, medians, a version holding 2,000 edits while the
default had taken 1,000 more:

| Request | Default | Version |
|---|---|---|
| A box | 11.6 ms | 18.1 ms |
| One feature by id | 9.6 ms | 11.4 ms |
| An attribute filter | 43 ms | 55 ms |
| Count of the layer | 22.7 ms | 68 ms |
| An ordered page of 1,000 | 14 ms | 81 ms |

Reconcile 0.19 s; about 1,000 conflicts read whole 1.17 s; post 0.42 s; 2,000 edits in a version 2.9 s. The first form of the
view took 14.3 s for those edits, because PostgreSQL rebuilt every kept row for each one; the view now takes a row's id and
shape from the kept row's own columns, and an index holds them.

What the feature does was checked against a running server on the same day, with two accounts: every operation of §5.3, the
four access levels, locks taken, replaced, expired and ended, a field added and deleted with versions standing, related
records, the recycle bin in both directions, a member removed, and every face that takes `gdbVersion`.

**ArcGIS Pro 3.7, driven through arcpy on 2026-12-28**, with Esri's own public branch-versioned sample service as the
control: list, create, change version, insert, update, delete, reconcile, abort on a conflict, post, rename and delete all
do what they say, and the default version shows the posted edits. What Pro sends, read off the wire, set three rules
here: it looks for no versions on a service in a folder called `hosted` (§5.11); it puts `historicMoment` beside
`gdbVersion` on every read (§5.12); and its *Reconcile Versions* tool calls neither `startEditing` nor `stopEditing` (§5.6).
An `arcpy.da.Editor` over a feature service sends each edit at once and without a session, so discarding it undoes nothing
on this server: there is nothing in the requests that says so.

## 5. Decision

1. **Versions belong to a hosted feature service**, turned on and off by whoever manages it (Studio, or
   `POST /admin/services/{name}/versioning`). Turning them on starts every layer's history. Turning them off with versions
   standing is refused unless the caller says to discard them. Views, and services with a registered layer, are refused with
   the reason.
2. **A version is a moment and its changes.** The moment is the *common ancestor*; the changes are kept beside the table. On
   a versioned table no edit is stamped at or before a version's moment, so what the version reads does not move under it.
   What a version's moments need of the history is kept while it stands. A deleted member's versions of somebody else's
   service go to the service's owner.
3. **`VersionManagementServer` as Esri's public REST reference describes it**: `versions`, `versionInfos`, `lockInfos`,
   `create`, `delete`, `purgeLock`, and on one version `alter`, `startReading`, `startEditing`, `stopReading`, `stopEditing`,
   `reconcile`, `post`, `partialPost`, `conflicts`, `inspectConflicts`, `differences`, `restoreRows`, `deleteForwardEdits`,
   with `async`. `gdbVersion` and `sessionId` are read where a service is looked up, so a query, related records, an
   export and an edit reach a version without knowing there are any. A version has its table's fields.
4. **Reconcile** brings the default's changes in, by feature or by attribute, and keeps the version's side of a conflict until
   somebody chooses. **A conflict that nobody has inspected stands through another reconcile**: the default has not changed
   again, so the second one would find nothing, say so, and let a post write over the other side unseen. A change
   in the columns the server stamps is not a conflict.
5. **Post** needs a reconcile in the same session, and is refused when the default changed one of the version's features
   since, or while somebody else edits the default. `partialPost` reconciles by itself and stops at a conflict.
6. **Locks** are ArcGIS's: many readers, one writer, and after a reconcile nobody else until the post. An edit in a version
   without a session is accepted when nobody holds it, as ArcGIS accepts it. A `reconcile` or `partialPost` from a session
   that is not editing takes the version for its own length, and a reconcile leaves that session the right to post. Until
   it posts, the version is closed to others and not to the same person's own edits.
7. **Attachments** are kept as features are: a version shows the default version's with its own added, replaced and removed
   ones over them, in `{table}__batt`. A new one takes its id from the default's own sequence, so it keeps the id when it is
   posted. A session undoes them with its other edits, and they count against the layer's quota. On a service with versions
   an upload is first read whole, past 30 KB into a temporary file, because the version it names may come after the file.
   A service without versions still streams it (ADR-013 §4a).
8. **Tiles, webhooks, replicas and `extractChanges` are the default version's.** An edit in a named version changes none of
   them; its post does. `append` to a named version, and a replica of one, are refused.
9. ~~**`INFERRED`**~~ — our own choices. Confirmed by the owner 2026-12-30:
   (a) whoever may edit the service may create a version of it;
   (b) private and hidden versions are seen by their owner, the service's owner and administrators; protected ones are
   edited by the same people; a public one by whoever may edit the service;
   (c) a lock stands for 3,600 seconds and each use of its session renews it;
   (d) an expired session's edits are kept as if saved; a session that is ended or replaced loses what it had not saved;
   (e) stopping an edit session on the default version has nothing to undo;
   (f) with `async` the work is done before the answer, and the job is found completed;
   (g) §5.12's answer to a moment that nothing was kept for;
   (h) a layer added later appears in an older version, as it is in the default;
   (i) conflicts and differences are answered whole for at most 10,000 features of a layer;
   (j) §5.4's standing conflicts;
   (k) a feature whose attachments alone changed is listed as an updated feature, and its post raises the feature's event;
   (l) an attachment changed in both versions is no conflict: the version's is the one posted;
   (m) the `VersionManagementServer` document says `userMayEdit`, which ArcGIS's does not have;
   (n) §5.11's second address, and its name.
10. **Studio** has the switch under Settings › Feature layer and a *Versions* dialog, opened from there and from the service's
    page by whoever is signed in: what versions there are, a new one, and one version's changes, reconcile, conflicts, post,
    name, access and owner. The dialog uses the same operations as ArcGIS Pro. It never takes over a session that the same
    person has open in another program. Taking the default's side of one conflict can be undone while the page is open;
    doing so for all of them, or deleting a feature here too, asks first.

11. **A hosted service is also answered in the folder `hosted-versioned`**, because ArcGIS Pro never asks a service in
    `hosted` for versions. It is the same service, rewritten before routing, and the name is reserved. The portal gives Pro
    that address in the item of a service with versions, everybody else the service's own, and the *Versions* dialog
    shows it to copy. Whatever reads a service's name out of a URL reads both.
12. **`historicMoment` beside `gdbVersion`.** At or after the version's last change it is the version as it is now. While
    somebody has the version open for editing, a moment from before their session reads what was saved then, through a
    second view. Any other moment since the version last took the default's changes reads it as it is now, since nothing
    older is kept; an earlier one is refused. `modifiedDate` is therefore the datastore's own clock, and renaming a version
    does not move it.

## 6. Consequences

**Positive.** Planned work can be edited beside the live data and brought in as one step. The services that ArcGIS builds on
branch versions have a base here.

**Negative.** §3's costs. A service with versions cannot turn its history off.

**State.** In the catalogue: `service.branch_versioned_at`, `branch_version` and `branch_version_lock` (migration 159). In the
datastore: a companion table for each layer, two more once an attachment is changed in a version, and a view for each version of a layer, two while somebody reads it from before an open edit session. Node-local: the finished answers of
`async` operations, for an hour; behind several nodes a client that asks another node for its job is told there is none.

## 7. Assumptions this decision rests on

None in the register. It rests on ADR-078's: every edit of a hosted layer passes through its history trigger, whoever makes it.

## 8. Dependencies

ADR-078 (history), ADR-113 (views), ADR-203 (recycle bin), ADR-311 (change tracking).

## 9. Revisit triggers

- The owner returns to versions on registered tables (ADR-205 §5d).
- A layer is edited in so many versions that the default's own edits slow down.
- A deployment runs several nodes and uses `async`.

## 10. Conditions

1. ArcGIS Pro opens a service with versions, changes version, edits, reconciles, reviews a conflict and posts.
   **DISCHARGED 2026-12-30.** On 2026-12-28 with Pro 3.7's own tools, §4. On 2026-12-30 in its windows, against the development
   server: Reconcile found three conflicts, the Conflicts view showed them, one was replaced with the target's, one was
   marked as reviewed with a note, and Post finished.
