# ADR-389 — A class of an enterprise geodatabase is read as it stands now

| | |
|---|---|
| **Status** | `ACCEPTED WITH CONDITIONS` |
| **Confidence** | `HIGH` on which rows are answered from a table of the documented shape (tested on three engines) · `LOW` that every real geodatabase has that shape (condition 1) · `MEDIUM` on §5.9 |
| **Decided** | 2026-12-30, under the owner's instruction to close every capability missing against ArcGIS Enterprise 12.2 (*"Hepsini sırayla yap"*). The choices of §5.9 are ours; the owner confirmed them on 2026-12-30. |
| **Supersedes** | the refusal of ADR-217 §5, for a class that can be read; and the word *read* in ADR-205 §1a.3 |
| **Superseded by** | — |

---

## 1. Context

A shop that has ArcGIS Enterprise usually keeps its data in an enterprise geodatabase. ADR-217 refuses every class of one that is branch versioned, archived or traditionally versioned, because a plain read of its table answers the wrong rows. An
`ST_GEOMETRY` shape was not read at all. So the shops a migration would start from could register their database and publish almost nothing of it.

On 2026-10-19 the owner ruled *"SDE kurmuyoruz"*, which ADR-205 §1a.3 wrote as *does not install, read or depend on* a geodatabase. The list the owner asked to be closed on 2026-12-27 names *SDE and ST_GEOMETRY*. This decision takes that as leave to
read. Nothing of Esri's is installed, and no part of the server needs a geodatabase (§5.9 (j)).

## 2. Alternatives considered

### Alternative A — keep refusing, and ask for a view

**For.** Nothing can be read wrongly. **Against.** Somebody has to write a view for each class, in a database whose administrator often does not let them, and a view in `ST_GEOMETRY` is still not read.

### Alternative B — read through a view this server makes

**For.** One statement for every engine. **Against.** It needs the right to create in the customer's schema, and leaves things there that nobody asked for.

### Alternative C (chosen) — each statement carries the rows it wants

The class is read as a subquery that keeps the rows ArcGIS would show now. An account that may only select is enough. Nothing is made in the geodatabase.

## 3. Counterarguments to the preferred option

- **It is slower than a table.** The newest row of each object has to be found. The geodatabase's own index on the object id serves that; it has not been measured on a large class (condition 2).
- **The documented names are all we know.** Esri publishes the system tables, the `GDB_` columns and the SQL functions of `ST_GEOMETRY`. Nothing beyond those is read (ADR-013 §3), and a geodatabase that differs from its documentation would be
  refused or, worse, misread. Condition 1 is there for that.
- **A reader may expect to edit.** ADR-217 was asked for because plain writes corrupt such a class. Every layer read this way is read only, and says so.

## 4. Evidence

| Claim | Evidence | Source |
|---|---|---|
| Rows, count, ids, box, extent, tiles and field list of each kind of class | 5 tests on PostgreSQL 16 and PostGIS, over an imitation made of the documented names | `AGeodatabaseClassIsReadAsItStandsNowTests` |
| SQL Server: the same kinds, `geometry` shapes, the whole provider suite | 29 tests, LocalDB | `SqlServerGeodatabaseTests` |
| Oracle: the same kinds and `ST_GEOMETRY` | whole suite of 106, of which two passed only when run again alone: the shared test server had timed out | `OracleGeodatabaseTests`, 2026-12-30 |
| Registered, published, queried, refused for edits, history and attachments; labels, a domain and two subtypes carried | a live server and a database of 40 pipes, 15 valves in `ST_GEOMETRY` and a versioned class of 2 hydrants | 2026-12-30 |
| **Against a geodatabase that ArcGIS made** | **Not measured**: none is available here | condition 1 |

Esri's public pages are the source: *Geodatabase system tables*, *Branch versioning*, *Archiving* and *SQL functions used with ST_Geometry*. No undocumented table or format was read.

## 5. Decision

### 5.1 Which rows

| The class is | Read as |
|---|---|
| branch versioned | the newest row of each object in the default version, and none for one whose newest row says it is deleted. Two rows of one moment are told apart by `GDB_ARCHIVE_OID` |
| archived | the rows whose period is still open |
| traditionally versioned | its versioned view, which shows the default version |
| none of these | the table |

The columns the geodatabase keeps for itself (`GDB_…`, `SDE_STATE_ID`) are not fields of the layer.

### 5.2 `ST_GEOMETRY`

On PostgreSQL and Oracle the shape is read with the geodatabase's own `ST_AsBinary`, its reference is looked up in the geodatabase's table of references, and a box is asked with `ST_EnvIntersects`, which uses the geodatabase's index. SQL Server keeps shapes
in its own type.

### 5.3 What is refused

- A versioned class whose view is not there or may not be read. The sentence names the view and Pro's *Create Versioned View* tool.
- A branch-versioned class of which the account cannot see the deciding columns.
- A history column named as the feature's identity: it changes with every edit.

`SDEBINARY`, the old binary storage, keeps its shapes in a table beside the class. Such a class is listed as a table without a shape.

### 5.4 Read only

A layer read this way takes no edits, no added fields, no attachments, no history and no editor tracking. Each refuses with one sentence that says why and what to do: edit it with ArcGIS, or import it.

### 5.5 What comes with it

Field labels, domains and subtypes are read from the geodatabase's items table and put on the layer, as an administrator could have typed them. What could not be carried is named in the publish's answer. Contingent values are not carried: they decide what may be
written, and nothing is.

### 5.6 What changes later

How a class is read is kept with the layer. Somebody may version it afterwards. So each registered layer is asked again thirty seconds after start and then daily; a different answer is stored, and the layer's tiles are emptied. A class that can no longer be read
is named in the log and stays published. A source that does not answer is passed over.

### 5.7 The list of a source's tables

A class says how it is read. Its versioned view is not listed beside it. The geodatabase's own tables — system tables, and the numbered tables of adds and deletes — are not listed.

### 5.8 What this does not do

Editing; versions other than the default; attachments and relationship classes of the geodatabase; archive moments (`historicMoment`); topologies, networks and other datasets that are more than tables; MySQL, which has no enterprise geodatabase.

### 5.9 ~~INFERRED, for the owner to confirm~~ Confirmed by the owner 2026-12-30

(a) reading rather than refusing, which reverses ADR-217 §5; (b) read only, on every kind; (c) the default version and no choice of another; (d) no view made by us; (e) labels, domains and subtypes carried without being asked for; (f) contingent values left behind;
(g) the daily question, and that its answer changes a published layer by itself; (h) a class that cannot be read any more stays published and is logged; (i) the geodatabase's own tables hidden from the list; (j) that the instruction of 2026-12-27 reopens what *"SDE kurmuyoruz"* had closed, for reading only.

## 6. Consequences

**Positive.** A shop's geodatabase can be registered and read as it is, with an account that may only select.

**Negative.** §3's. Whoever wants to edit still needs ArcGIS or an import.

**State.** `layer.geodatabase`, a JSON column (migration 174) that says how the class is read. Nothing in the source.

## 7. Assumptions this decision rests on

| ID | Assumption | Status |
|---|---|---|
| — | Esri's documented system-table names, `GDB_` columns and SQL functions are what a geodatabase of Enterprise 11.x or 12.x carries (ADR-217 §7) | INFERRED, unmeasured |

## 8. Dependencies

ADR-217 (how such a class is recognised), ADR-205 (Oracle), ADR-210 (SQL Server), ADR-063 (labels, domains and subtypes beside the table).

## 9. Revisit triggers

- A real geodatabase is available: condition 1.
- Somebody needs to edit a versioned class from here.

## 10. Conditions

1. A branch-versioned, an archived, a traditionally versioned and an `ST_GEOMETRY` class made by ArcGIS are published and compared with what ArcGIS answers.
2. A branch-versioned class of a million rows is timed: its count, its extent and a query by box.
   **DISCHARGED 2026-12-31.** A class of 1,000,000 polygons with 1,130,000 states: a tenth of them edited once, 10,000 deleted and
   20,000 rows of other versions. PostgreSQL 16 on a desktop computer, asked through the feature service. The count was 990,000,
   as it should be, in every run.

   | Question | With an index on object, branch and moment | Without it |
   |---|---|---|
   | count of all | 0.80 s | 0.70 s |
   | extent and count | 0.92 s | 1.22 s |
   | features in a box of about 200 | 0.03 s | 0.21 s |
   | first page of a box of 20,000 | 0.09 s | 0.16 s |
   | count in a box of 20,000 | 0.07 s | 0.14 s |
   | one object by its id | 0.02 s | 0.17 s |

   These are medians of 5 to 20 questions; publishing the class took 6.4 s. The table is an imitation by the documented names, as in §4.
   A geodatabase that ArcGIS made is condition 1.

## 11. Dissent

None recorded.
