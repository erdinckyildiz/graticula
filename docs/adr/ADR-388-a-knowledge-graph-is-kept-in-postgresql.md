# ADR-388 — A knowledge graph is kept in PostgreSQL and asked in openCypher

| | |
|---|---|
| **Status** | `ACCEPTED WITH CONDITIONS` |
| **Confidence** | `HIGH` on where it is kept and who may read it (tested) · `MEDIUM` on which part of openCypher is enough · `MEDIUM` on §5.9 |
| **Decided** | 2026-12-30, under the owner's instruction to close every capability missing against ArcGIS Enterprise 12.2 (*"Hepsini sırayla yap"*). The choices of §5.9 are ours; the owner confirmed them on 2026-12-30. |
| **Supersedes** | — |
| **Superseded by** | — |

---

## 1. Context

ArcGIS Knowledge keeps people, things, places and papers with the relationships between them, draws them as a link chart and answers questions about them. Layers and their joins answer *what is here*. They answer poorly *who is tied to this through whom*,
because each step away is one more join that somebody has to write.

## 2. Alternatives considered

### Alternative A — a graph database beside the server

**For.** It is what the product under comparison does, and the query language comes with it. **Against.** A second database to run, back up and secure, for a feature most deployments will not open. CLAUDE.md §6 sets the baseline at one PostgreSQL, and
nothing measured says that it is not enough at 100–1,000 services.

### Alternative B — a graph extension of PostgreSQL

**For.** openCypher inside the database there is. **Against.** It has to be installed in the database server. A managed PostgreSQL often does not allow that, and none of the images this project deploys on carries one.

### Alternative C (chosen) — two tables in the platform database, and a reader of openCypher of our own that writes SQL

**For.** Nothing to install. The rows are under the tenant floor and in the backups with everything else, and what may be asked is exactly what we answer. **Against.** §3.

## 3. Counterarguments to the preferred option

- **A graph database walks faster.** Each step here is an index lookup and not a pointer. So a question has to say how far it goes, ten relationships at most, and is stopped after 30 seconds. §4 has one measurement; it is of a small graph, and
  condition 2 asks for a large one.
- **A language of our own to maintain.** The reader answers a part of openCypher and refuses the rest with a sentence that names it. It never answers a question it only partly understood.
- **ArcGIS's clients do not open it.** ArcGIS Knowledge has a service and a wire format of its own. Neither was read for this decision and neither is claimed.

## 4. Evidence

| Claim | Evidence | Source |
|---|---|---|
| What a question means: what is read, refused and written as SQL | 43 tests | `tests/Graticula.Platform.Tests/KnowledgeTests.cs` |
| Answers, edits, keys, neighbours, the way between two, over a real database | 5 tests over PostgreSQL 16 | `tests/Graticula.Platform.Postgres.Tests/KnowledgeStoreTests.cs` |
| 169 entities and 319 relationships: a pattern with 50 rows in 5–7 ms, two steps in 7 ms | the page's own clock | measured 2026-12-29, one local server |
| **300,000 entities and 1,000,000 relationships**, loaded through `edits` ten thousand at a time: the entities in 21 s, the relationships in 139 s | one local server, one PostgreSQL 16 | measured 2026-12-30 |
| The same graph asked, best of three: one entity by its key 30 ms; one step 30 ms; up to five steps from the root, 363 entities, 18 ms; two steps either way 309 ms; counted by kind 205 ms; every relationship of a type counted 325 ms; the ten most connected entities 1.6 s; a search by name 14 ms; the way between two entities 25–80 ms; the page's own opening read 250 ms | the same | measured 2026-12-30 |
| The pages at 1440, 1024, 900, 390 and 320 px, in English, Turkish, German, Spanish and Arabic, dark and in forced colours, by keyboard both ways, as the owner, as a viewer and signed out | measured | 2026-12-30 |

**The query language** is openCypher as its public specification describes it. **Not read:** the format, the service and the interface of ArcGIS Knowledge. What it does is general knowledge of the product, and no sentence here says that Graticula does a thing
*as* it does.

## 5. Decision

### 5.1 The item

A `Knowledge Graph` item is a JSON document with the graph's types and its saved charts. A **type of entity** has properties, one it is *called by* and one it is *told apart by*. A **type of relationship** says which types it goes between, and may
have properties too. A property is a text, a number, a day, a yes or no, one of a list, an address or a **map location** (a point, a line or an area).

The entities and the relationships are rows of the platform database (migration 173), not part of the item.

**The types are held to.** A value that is not of its property's type is refused, and so is a relationship between types it does not go between. Types with something in them cannot be taken out of the item by changing its text: their entities are deleted
first, in a request of its own.

### 5.2 Who may do what

Whoever may open the item reads everything in it. Whoever may edit the item changes everything in it. There is no finer right, on a type or on an entity. A public graph is read by visitors who have not signed in.

### 5.3 What is answered

`MATCH`, `OPTIONAL MATCH`, `WHERE`, `WITH`, `UNWIND`, `RETURN` with `DISTINCT`, `ORDER BY`, `SKIP` and `LIMIT`; relationships either way and of any length up to ten; `CASE`, lists and maps; the counting functions and the common functions of texts, numbers, lists and
days. Beside them is one of our own, `inBox`, for places in a rectangle.

**A question only reads.** It runs in a transaction that cannot write. `CREATE`, `SET`, `MERGE` and `DELETE` are refused with a sentence that says where a graph is changed.

A type or a property that the graph does not have is not a fault in openCypher, so the answer is empty. It is nearly always a misspelling, so **the answer says so beside itself**.

### 5.4 Limits

| | |
|---|---|
| A question | 30 seconds, 10,000 rows, ten relationships in a pattern of any length |
| Questions at a time | four on each node, two of them for visitors who have not signed in |
| One request of edits | 10,000 things, all or none |
| A graph | 200 types of each kind, 200 properties in a type |

### 5.5 Loading and matching

An edit may ask to be *matched*: an entity whose key is there already is changed instead of added. Studio loads the records of a layer or of a CSV file so, as entities of a new type, of a type there is, or as relationships between entities named by their keys.
Loading the same table again therefore adds nothing twice. A row that is refused is named with the reason, and the others go in.

What is loaded is a copy. The graph does not follow the layer.

### 5.6 The pages

`/studio/knowledge.html?id=` has four parts. **Chart**: entities and what ties them, found by their words, opened one step at a time, with the shortest way between two; a list beside it says the same. **Entities**: a table of a type and a map of it.
**Questions**: openCypher, with what the graph has and examples made from its own types. **Types**: the design. *New item › Knowledge graph* begins with nothing, with people and organizations, or with a network of assets.

A relationship is reached from the list of either entity as well as from the picture. An entity with more ties than are listed says how many it has of each type, and its ties are put on the chart three hundred at a time. The table of a type is downloaded whole, written by the server as it is read.
A CSV file that is not in UTF-8 is read in the encoding of the reader's language, shown before it is loaded, and another can be chosen.

A chart can be saved in the item and opened by everybody who may open the graph.

### 5.7 REST

Under `/content/knowledge/{id}`: the types and counts, `query`, `find`, `entities`, `entities.csv`, `neighbours`, `path`, `edits` and `types/{type}`. The names are ours.

### 5.8 What it does not do

- `*` with no end, `shortestPath` in a question (the page and `path` find it), `CALL`, `UNION`, pattern comprehensions and spatial functions beyond `inBox`.
- No history of an entity beyond who made it and who changed it last. No papers attached to an entity: a property can hold an address.
- **A copy of the item, and a collaboration, carry the types and not the entities.** They are not in the item, and nothing carries them yet.
- No layers made from a graph: its places are drawn on its own page.

### 5.9 Choices that are ours (~~`INFERRED`~~ confirmed by the owner 2026-12-30)

(a) **The item type is `Knowledge Graph`**, not ArcGIS's `Knowledge Graph Service` or `Knowledge Studio Project`: a program that finds those would expect that product's interface.

(b) **No finer right than the item's.** A graph with something in it that only some may see is two graphs.

(c) **Deleting an entity deletes its relationships.** The dialog says how many.

(d) **Two people changing one entity are not merged**: the second is told that somebody else changed it.

(e) **A chart holds 500 entities.** Beyond that a table or a question says more than a picture.

(f) **An empty item opens on its types**, a filled one on the entity that has the most relationships.

(g) **Words are found without regard to case or marks**, so that *ozturk* finds *Öztürk*, and what is called by the words comes before what only has them in it.

(h) **A visitor who has not signed in may ask questions of a public graph**, in the two turns of §5.4.

## 6. Consequences

**Positive.** What ties things together can be asked and drawn, on the database there is.

**Negative.** §3's. The part of openCypher that is answered will be found too small by somebody who knows the language well.

**State.** `knowledge_entity` and `knowledge_relation`, under the tenant floor, with functions named `kg_…` in the platform schema. Removing the item removes both.

## 7. Assumptions this decision rests on

None in the register.

## 8. Dependencies

ADR-264 (a document whose content is JSON).

## 9. Revisit triggers

- A question somebody needs is refused by §5.8.
- A graph is large enough that §5.4's 30 seconds stop ordinary questions.
- Somebody needs a graph of ArcGIS Knowledge to open here.

## 10. Conditions

1. The screens pass the interface review (ADR-034). **DISCHARGED 2026-12-30** — two rounds. The second said no-ship for one major
   finding, that an answer put on the chart was partly out of sight, and that the screens ship once it is repaired and measured
   again, with no further round. It was repaired the same day; whoever repaired it did the measuring, not the reviewer.
2. A graph of a million relationships is loaded and asked, and the times stand in §4. **DISCHARGED 2026-12-30** — they do.
