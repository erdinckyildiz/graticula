# ADR-383 — A group's content goes in one file, and comes out of it in another group

| | |
|---|---|
| **Status** | `ACCEPTED WITH CONDITIONS` |
| **Confidence** | `HIGH` on the addresses and the round trip (measured) · `MEDIUM` on §5.7 |
| **Decided** | 2026-12-29, under the owner's instruction to close every capability missing against ArcGIS Enterprise 12.2 (*"Hepsini sırayla yap"*). The choices of §5.7 are ours; the owner confirmed them on 2026-12-30. |
| **Supersedes** | — |
| **Superseded by** | — |

---

## 1. Context

ArcGIS Enterprise writes the content of a group into an export package (`.epk`), and puts such a package into a group of another portal. It is how a
map, its layers and its app go from a test system to a live one, or to a place with no network. Here the only way between two servers was a
collaboration ([ADR-372](ADR-372-deployments-may-collaborate.md)), which needs both to reach each other.

## 2. Alternatives considered

### Alternative A — read and write Esri's `.epk`

**For.** A package would go between ArcGIS and Graticula. **Against.** Esri publishes the operations and not the inside of the file. Working it out from
the files of a product we do not own is what [CLAUDE.md](../../CLAUDE.md) §5 excludes.

### Alternative B — the backup

**For.** It holds everything already. **Against.** It is the whole server's, it is an administrator's, and it replaces what is there.

### Alternative C (chosen) — ArcGIS's operations, over the item packages a collaboration already writes

## 3. Counterarguments to the preferred option

- **Two products write `.epk` and neither reads the other's.** A person may expect it to work. The refusal says why, by name, before anything is written.
- **An id that two servers share is not proof of the same item.** *Already here* is decided by the id alone. Replacing is therefore asked for, and an item that is not
  its caller's to change is refused as any edit of it would be.
- **A package is a copy of data outside the server's rules.** Whoever holds the file holds the rows. That is true of ArcGIS's too; §5.2 says who may make one.

## 4. Evidence

| Claim | Evidence | Source |
|---|---|---|
| The operations, their parameters and limits | `community/groups/{id}/export`, `import`, `importPreview/{itemId}`, `portals/{id}/jobs/{jobId}` | Esri's REST API reference, *Export Group Content* and *Import Group Content* |
| The ArcGIS API for Python works with it | `group.migration.create()`, `.inspect()` and `.load()` with the released library, against this server | measured 2026-12-29 |
| Nothing is lost on the way | A service of two layers and a table with a relationship, a drawing, change tracking and editor tracking, and a scene, form, experience and story with files of their own, were exported, deleted for good and imported. Rows, field lists, tracking values, relationships, ids, files and texts compared: no difference | measured 2026-12-29 |
| Between two servers | Six items from one deployment to another: same ids, addresses rewritten to the second server's in the map, the dashboard and a link | measured 2026-12-29 |

## 5. Decision

### 5.1 The operations are ArcGIS's

`export`, `import` and `importPreview` under `community/groups/{id}`, with ArcGIS's parameters and its rule for `async`: a job, or the file itself for `f=html`. The
job is read at `portals/{id}/jobs/{jobId}` with the key it was given, by whoever has the key. A job is a row in the store, so any node does it and any node answers for it.

### 5.2 Who

The group's owner, and an administrator who may manage all content. Every item is read and written **as that member, through the doors a client uses**: a package holds
nothing they could not have copied, and an import makes nothing they could not have made. A layer of another member's goes only where its owner lets
its data be exported (*Extract*).

### 5.3 What goes, and what does not

Hosted layers with their rows, attachments, relationships, drawing and settings; maps, scenes, apps, forms and their files; documents; scene layers. An item that only links
to a service goes as its address, which is rewritten where the service it names went too. Left out, each with its reason: a layer read from a registered
database, a layer view, a utility network, a parcel fabric, a 3D object layer, and a package inside a package.

An item keeps its id where the id is free, so that what names it still does. Where it is taken, the item has a new one and the items of the package that name it are changed.

### 5.4 The file

A zip: `manifest.json`, and for each item the package a collaboration would have sent. One item is at most 1 GB, a package 5 GB or what this server's upload limit
allows, and one file inside it 256 MB. It is an item of type *Export Package*, private to its maker.

### 5.5 One service, one owner

An import makes layers for a member who is not an administrator, and that showed that a layer could be added to a service of another member's by most of the ways a
layer is made. D-104 had closed one of them. The rule is now in the statement that writes the layer, for all of them; an administrator still may.

### 5.6 In Studio

*Export content* and *Import content* on the group's Content tab. Export lists the items with a box each, and why the rest is left out. Import reads a package from Content or from
this device and says what is already here before anything is changed. Closing the window does not stop the work; its end is said wherever the person then is.

### 5.7 Choices that are ours (~~`INFERRED`~~ confirmed by the owner 2026-12-30)

(a) A group's managers may not, as in ArcGIS, which names its owner and administrators. (b) The file is our own form. (c) Studio leaves what is already here as it is unless told otherwise. (d) A
package whose import failed for an item is kept even when it was to be deleted. (e) An export goes into a folder named *Exports*, as in ArcGIS; an import from Studio goes into no folder. (f) An
import does not bring sharing: the items are private and shared with the one group. (g) Ownership does not come over either: the items are the importing member's, or, for an administrator, of the member
named by `folderOwnerUsername`. (h) Three jobs for one member at a time.

## 6. Consequences

**Positive.** Content goes to a server with no network path to the first one. It is also a copy that can be put back item by item.

**Negative.** §3's. A large package needs its size again on the disk of the node that works on it.

**State.** The job in the store (migration 169, the kind `group.package`). The package is a document item. While it works a node writes files in `group-packages` under its state path, and removes what a stopped node of
the same machine left.

## 7. Assumptions this decision rests on

None in the register.

## 8. Dependencies

ADR-372 (the item package), ADR-274 (large files kept on disk), ADR-011 (jobs).

## 9. Revisit triggers

- Esri publishes the inside of an `.epk`.
- Somebody needs a view or a registered layer carried.

## 10. Conditions

1. The dialogs pass the interface review (ADR-034). ***(Discharged 2026-12-29.)*** The review (1440 en, 390 tr, 320 by
   256 ar) said *rework* with twelve findings, three of them major, and every one is fixed and measured again: rows as
   tall as their text (a two-line title had been printed over the next row on a phone); the dialog's head no longer
   covers the control the keyboard reaches at 400% zoom, in every dialog, because the phone bar's rule had also matched
   dialog heads; and a job that ends while its dialog is closed says how many items were not done, is shown at the next
   opening, and is asked after again when the page is loaded again. An import that would change nothing says so before it
   is started; a lost connection is told apart from a failure.
2. A package of more than 1 GB is made on one machine and imported on another.
   **DISCHARGED 2026-12-31.** A group of 28 items — a feature service, its tile service, a map and 25 files — was exported
   on one machine (Windows, x64) in 44 seconds into a package of 1,244,178,939 bytes, downloaded whole, sent to another
   (Linux, arm64, over the internet) with `addItem` in one request, previewed there and imported in 86 seconds: 28 items of
   28, and six of the files read back have the hash of the originals. Everything made for it was deleted on both. **Two
   faults stood in the way and are repaired:** an item's `data` answered a large package with nothing, and `addItem`
   refused one that Studio's own upload took. `AGroupsContentGoesInOneFileTests` holds both.
