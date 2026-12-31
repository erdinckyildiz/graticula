# ADR-368 — A hosted view may join two layers

| | |
|---|---|
| **Status** | `ACCEPTED` |
| **Confidence** | `HIGH` on the relation (measured) · `MEDIUM` on the choices of §5.7, which are ours |
| **Decided** | 2026-12-27, under the owner's instruction to close every capability missing against ArcGIS Enterprise 12.2 (*"Hepsini sırayla yap"*). The choices of §5.7 are ours; the owner confirmed them on 2026-12-30. |
| **Supersedes** | — |
| **Superseded by** | — |

---

## 1. Context

ArcGIS has a *hosted feature layer view with a join*: the features of one hosted layer with the fields of another
layer or table beside them, kept up to date as either changes. ADR-113 gave Graticula views over one layer and named
*"somebody needs a join view"* as a trigger to revisit. The owner's instruction of 2026-12-27 is that trigger.

The case is ordinary: inspections are a table, stations are points, and somebody wants the map coloured by the last
inspection. Without a join view they copy the figure into the layer, and the copy is wrong the next day.

## 2. Alternatives considered

### Alternative A — join in the query engine

**Argument for.** No relation to keep; the join is whatever the catalogue says at that moment.

**Argument against.** Every path that reads a layer (query, statistics, tiles, export, WFS, OGC API) would need to
know how to read two. ADR-113 chose PostgreSQL views for the same reason, and none of those paths changed.

### Alternative B — a table refreshed on a schedule

**Argument for.** Fast for any filter.

**Argument against.** It is the stale copy this feature exists to remove.

### Alternative C — a PostgreSQL view over both tables (chosen)

## 3. Counterarguments to the preferred option

- A filter on a joined figure reads the whole layer, because no index can hold a value worked out at query time (§4).
- PostgreSQL holds the source columns in place: a field of either source cannot be dropped while the view stands. This
  is refused with the view's name instead of PostgreSQL's message.
- A view with a row for each match has no identity of its own, and one had to be made (§5.2).

## 4. Evidence

200,000 points joined to 1,000,000 rows, indexed on the joined field, PostgreSQL 16, 2026-12-27, one development
machine:

| Request | One match | Figures | Every match |
|---|---|---|---|
| A box holding 1,965 features | 27 ms | 15 ms | 58 ms (9,876 rows) |
| One feature by id | 0.4 ms | — | — |
| A filter on a joined value, whole layer | 2.2 s | 1.4 s | — |

What the feature does was checked against a running server on the same day: the three modes, both types, renamed
fields, a filter on a joined field, refused edits, refused deletes of either source, the recycle bin in both
directions, tiles that change when the joined table does, and ArcGIS's own `addToDefinition`.

## 5. Decision

1. **A join view is a hosted view (ADR-113) with a second source.** `service.view_of` names the service whose features
   it shows, `service.joins_service` the joined one, and `layer.join_definition` how the rows meet (migration 158). It
   has one layer.
2. **Three answers to *what when more than one row matches*:**
   - `first`: one row for each feature, with the first match by a chosen order, then by object id;
   - `statistics`: one row for each feature, with `join_count` and the chosen figures;
   - `all`: a row for each match. Its object id is made from the two ids by Szudzik's pairing, so it is stable and
     exact in a JavaScript client while both ids are at most 94,906,264. A larger layer is refused. A global id names
     one feature, so it is left out, and attachments with it.
   `left` keeps a feature without a match and `inner` leaves it out. One to eight pairs of fields are held equal.
3. **Whoever makes it manages both services** and may publish. A join is not a way to read a layer that was only
   shared. A filter may name a joined field. A field hidden in its own layer stays hidden in the view.
4. **It is read only.** It offers `Query`, and a ceiling or an offer that would allow an edit is refused. An edit to
   either source shows in it, and either source's edit empties its tiles.
5. **ArcGIS's definition is accepted and written**: a view service's `addToDefinition` with
   `viewLayerDefinition.table` and one `relatedTables` entry, and the administrative document in the same shape.
   `isMultiServicesView` is said. More than one related table, `topCount` above 1, and an area filter are refused by name.
6. **Studio** offers *Create join view* beside *Create view*, and a join view's page says what it joins and how.
7. ~~**`INFERRED`**~~ — our own choices. Confirmed by the owner 2026-12-30:
   (a) both layers are hosted, and neither is itself a view;
   (b) a statistics join always shows the number of matches, as `join_count`;
   (c) a joined field whose name is taken is given a number (`name_1`), and may be named otherwise when the view is made;
   (d) an index on the joined fields is made with the first view that needs it and is kept afterwards;
   (e) Studio does not guess which fields match, because a wrong pair makes a wrong view without an error.

## 6. Consequences

**Positive.** Every surface that reads a layer reads a join view, with no change to any of them.

**Negative.** Neither source can lose a field, be overwritten or be deleted while the view stands; the refusal names
the view.

An alias sent in ArcGIS's `addToDefinition` or `createService` was dropped without a word until this decision, found
because a joined field had lost its label. It is now kept as the field's label (ADR-063).

**State.** In the catalogue: `service.joins_service` and `layer.join_definition`. In the datastore: one PostgreSQL view
for each join view, and an index on the joined fields. Nothing node-local.

## 7. Assumptions this decision rests on

None in the register. It rests on ADR-113's: a hosted layer's rows are in the datastore this server owns.

## 8. Dependencies

ADR-063 (labels), ADR-113 (views), ADR-203 (recycle bin), ADR-300 (filters that name their reader).

## 9. Revisit triggers

- Somebody needs a registered layer in a join, or three layers in one.
- Filters on joined values are used on layers large enough for §4's seconds to matter; Alternative B then has a case.

## 10. Conditions

None.
