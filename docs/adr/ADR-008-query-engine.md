# ADR-008 — Query Engine

| | |
|---|---|
| **Status** | `ACCEPTED WITH CONDITIONS` |
| **Confidence** | `MEDIUM` |
| **Decided** | 2026-08-12 |

---

> **Scope note, 2026-08-18 — v1 serves PostGIS only, and the other engines are
> deferred rather than cut.** This decision reasons about several database engines.
> Owner decision: *"Şimdilik postgis ile gideceğiz. Sonra diğer db'ler eklenecek. V1'de
> sadece Postgis olarak kalabiliriz."* — [v1-scope](../v1-scope.md) §3a, which is the one
> place that says what the deferral means.
>
> **The multi-engine reasoning here is kept on purpose**, because it is what the second
> engine will be built from and because deleting it would make it be re-derived later
> from nothing. What it is not is a description of what v1 does. Where a sentence below
> reads as *the server supports Oracle today*, it has been corrected; where it reads as
> *this is how several engines would be supported*, it stands and waits.
>
> [D-27](../architecture-debt.md).

## 1. Context

Features first ([product-context.md](../product-context.md)), so this is the
day-one engine. It must serve:

- three first-class spatial dialects — PostGIS, SQL Server Spatial, Oracle
  Spatial — of unequal capability;
- file providers with far less capability again: GeoPackage, FlatGeobuf,
  Shapefile, GeoParquet;
- both hosted and registered layers ([data-model.md](../data-model.md));
- the vector tile path, since `ST_AsMVT` exists only in PostGIS;
- millions of features, streamed, never materialised (§47).

It must never concatenate untrusted input into SQL (§29), and it must push
computation down *intelligently* rather than blindly (§30).

**Correction, 2026-08-12.** An earlier version of this ADR said editing was out
of scope. That was a wrong inference — the owner's statement about editing
happening in the database concerned **table structure**, not feature data.

**Feature data editing is in scope** (Q-42). This ADR is written around the read
path, which is right for the day-one workload, but the write path belongs to the
same engine and brings back what the earlier version dismissed:
provider-dependent transaction semantics, isolation levels, locking behaviour
and what a conflict looks like across PostGIS, SQL Server and Oracle.

Those differences produce provider-dependent *bugs* rather than
provider-dependent features, so they must be designed against explicitly rather
than discovered. **The write path is a gap in this ADR and needs its own pass**
before implementation, covering transactions, batch edits, and the concurrency
rule in [ADR-005](ADR-005-api-architecture.md) §3.8 — that optimistic
concurrency is built on database-maintained state, never on our own record.

**Confirmed unavoidable 2026-08-12 (Q-50a).** The owner chose full read/write
providers over read-only providers, which was the option that would have deleted
this gap entirely. So three transaction semantics, three isolation models and
three definitions of a conflict are now committed work rather than a risk to be
avoided, and this pass is a precondition for implementation rather than a
nice-to-have.

## 2. The organising principle

> **Never degrade silently.**

A query engine spanning providers of unequal capability has three possible
behaviours when a provider cannot do something:

1. **Hide it** — pull the data back and do the work in-process, transparently.
2. **Refuse it** — fail with a clear explanation.
3. **Announce it** — declare per-layer what is supported, and refuse the rest.

Option 1 is how these systems earn a reputation for being unpredictably slow. A
filter that pushes down against PostGIS and silently drags a million rows across
the network against Oracle is the same API with a thousand-fold difference in
cost, and nothing tells the operator which they got.

**We choose 3, with a narrow, explicitly bounded amount of 1.** This is also the
answer to Q-31, which asked whether we expose provider capability differences:
we expose them, by publishing a capability report per layer and by failing
loudly rather than degrading quietly.

### 2a. Amended after adversarial review (F3) — the default is per surface

The principle above is a good greenfield policy and **a hostile migration
policy**, and displacing GeoServer and ArcGIS Server is a confirmed goal.

The capability report is no help to a migration. The client was written three
years ago against a server that answered the query. It migrates, it breaks, and
the error explains — correctly and uselessly — that the report was available.

So the principle survives and the default changes:

| Surface | Default | Reasoning |
|---|---|---|
| **Native API** | **Refuse** | The client is being written now. Honest limits produce better software. |
| **Compatibility layer** | **Best effort** | The client cannot be changed. Slow-but-working beats broken. |

Under best effort the residual executes in-process where it can, and **every
degradation is logged, counted as a metric, and surfaced in a warning header.**
The cost stays visible to the operator even though it is paid rather than
refused — which preserves what §2 was actually protecting.

The mode is a per-service policy with a documented default per surface, so an
administrator can force refusal on a compatibility service that is being abused,
or force best-effort on a native service during a transition.

**This is a genuine weakening of §2, recorded as such.** The principle was
written before the migration requirement was fully absorbed, and it was too pure
to survive it.

> **Narrowed again 2026-10-22 by [ADR-215](ADR-215-what-arcgis-ignores-is-not-refused.md)**
> (the ArcGIS veteran's N3): on the ArcGIS query surface, parameter names match in
> any case, cache-busters and the caller's language are accepted and ignored, and a
> parameter sent at ArcGIS's own default is accepted. A value that would change the
> answer, and a parameter nobody has named, are still refused — §2 holds for those.

## 3. Alternatives considered

### Alternative A — Query AST compiled per provider, with capability negotiation

**For.** One domain model, many backends. Capability differences become explicit
data rather than scattered conditionals. Parameterisation is structural rather
than a discipline. New providers are additive.

**Against.** An abstraction is a place where capability goes to be lost. It risks
becoming a lowest common denominator that wastes PostGIS.

### Alternative B — Direct provider-specific query construction

**Excluded 2026-08-12.** With three spatial dialects plus file providers this
means N implementations of every feature, each drifting. Q-21 answered: the AST
targets multiple dialects from day one.

### Alternative C — Adopt an existing query or expression framework

**For.** Less code.

**Against.** General-purpose frameworks do not model spatial capability
negotiation, which is the actual problem. We would fight it at exactly the point
that matters. Rejected — but the *parser* for CQL2 is a different question and
adoption there is reasonable.

## 4. Decision

**Alternative A**, with the following shape.

### 4.1 The AST is a domain model, not a SQL builder

The query model is expressed in GIS terms: collection, attribute filter, spatial
predicate, bbox, CRS, field selection, sort, pagination, aggregation, tile
envelope.

**It must contain no SQL concepts.** The moment it does, it stops being able to
target GeoParquet, FlatGeobuf, or anything that is not a database — and those
are on the provider list (§27).

> **One member breaks this rule, deliberately, and §4a-i is where that was
> argued — amended here 2026-08-26, closing [D-40](../architecture-debt.md).**
> `FeatureQuery.Where` is a `ParsedWhere(string Sql, …)`: the attribute filter
> enters the model already compiled. §4a-i records why, what it costs, and that
> it is the *only* exception; `SqlStaysOutOfTheQueryModelTests` fails the build
> if a second one appears. **The pointer is here rather than only there**
> because a reader who arrives at §4.1 and stops has otherwise read an
> unqualified rule that this ADR documents breaking, which is what D-40 was
> about — and a reconciliation only the reader who keeps going can find is half
> a reconciliation.

### 4.2 Plan, negotiate, split

```text
Query AST
   ↓  plan
Logical plan
   ↓  negotiate with the provider
┌──────────────────────┬──────────────────────┐
│ pushed-down fragment │ residual             │
│ executes in the      │ executes in-process,  │
│ provider             │ or is refused         │
└──────────────────────┴──────────────────────┘
```

The provider answers a **capability query**, not a yes/no: which predicates,
which spatial operations, which aggregations, what sort and pagination
semantics, what write and DDL rights ([data-model.md](../data-model.md) §2).

### 4.3 The residual is deliberately small

In-process residual execution is limited to operations that are cheap on a
stream: attribute filters on already-fetched rows, projection, limit, and simple
ordering on bounded result sets.

**The list, as of 2026-08-27 — condition 2, and for v1 it is empty.** Nothing in the
query path executes in process. `PostGisFeatureSource.ReadAsync` streams what the SQL
returned and decodes it; there is no filter, no ordering, no limit and no aggregate
applied after a row has arrived. Every `where`, `orderByFields`, `resultRecordCount`,
`resultOffset`, `outStatistics` and `groupByFieldsForStatistics` this server accepts is
compiled into the statement, and everything it cannot compile is **refused by name**
rather than fetched and finished here.

**Empty is a stronger position than the paragraph above describes**, and the paragraph is
kept because it is the boundary this decision would allow rather than the one it has. What
the list is for is that moving it must be a decision: adding one `.Where(` to the read loop
would work, would be one line, and would move the boundary without anybody choosing to.
`SuiteStabilityTests.The_feature_read_loop_filters_nothing_after_the_rows_arrive` reads
that method's body — scoped by its braces, because the same operators are legitimate
elsewhere in the same file — and fails if one appears. **Falsified** by adding a filter to
the loop: the check names the operator and the condition.

**The two things that do execute in process are not this.** The geometry service runs
operations on geometry that arrived *in the request*, which is
[ADR-022](ADR-022-geometry-server.md)'s surface and has nothing to push down to; and the
tile encoder turns rows into MVT, which is a serialisation rather than a query operation.
Neither changes what a query means, which is what this boundary is about.

**Anything else is refused with an explanatory error** naming the provider, the
unsupported operation, and — where one exists — the alternative.

This is the anti-overengineering position (§82). We are not building a
distributed query executor because we have not been asked for one, and building
one would hide exactly the cost differences operators need to see.

**Q-19 (DuckDB as a general compute layer) is deferred, not rejected.** It
becomes justified only when we can point at real refused queries that users
actually need. That evidence does not exist yet, and adopting a compute engine
at the centre of the architecture on the strength of a plausible argument is the
kind of decision §10 warns is hardest to reverse.

### 4.4 Streaming is mandatory, and cancellation is part of it

Results stream from the provider to the response body. Nothing materialises.

Per dialect: server-side cursors or the nearest equivalent. Backpressure must
propagate from the HTTP client through to the database read, so a slow consumer
slows the read rather than filling a buffer.

**Cancellation is a correctness requirement, not tidiness.** When a client
disconnects, the database query is cancelled. An abandoned query holds locks,
and a held lock is precisely what blocks the DBA's DDL
([ADR-007](ADR-007-service-runtime.md) §5b). A query engine that leaks abandoned
queries recreates the problem the runtime discipline exists to prevent.

### 4.5 Pagination is keyset, behind an opaque token

Offset pagination is O(n) at depth and unstable when rows change underneath.
Keyset pagination is stable and cheap but requires a total order.

- Next-page links carry an **opaque cursor token**. Clients do not construct it.
- OGC API Features' `offset` is supported for spec conformance and documented as
  degrading with depth.
- The token encodes the sort key, the plan fingerprint and the layer's schema
  fingerprint. **If the schema drifts under a paging client
  ([data-model.md](../data-model.md) §3), the token is rejected with a clear
  error rather than silently returning incoherent pages.**

> **None of that is built, and this note is here because §4a-i's lesson applies
> twice in one ADR — added 2026-08-26.** Measured: the OGC face's `next` link is
> `?limit=5&offset=5`, constructed by this server, and the ArcGIS face pages by
> `resultOffset`, which its protocol mandates. **There is no opaque token
> anywhere in `src`** — the only `Cursor` in the repository reads WKB bytes. So
> the second bullet is what shipped and the first and third are a design.
>
> **This is not drift and nothing was violated behind anybody's back.** Offset
> paging was built because the ArcGIS Maps SDK pages by offset and refusing it
> refuses the client, and because v1 is one provider. What was skipped is the
> paragraph saying so, which is exactly the omission
> [D-40](../architecture-debt.md) recorded about §4.1 and §4a — repaired there on
> the same day this was found here.
>
> **The consequence has a row and the decision did not.**
> [D-21](../architecture-debt.md) records that offset paging over a changing
> layer skips and repeats features. What it did not say, until this note, is that
> a cursor is not an open design question: it is decided, here, and unbuilt. A
> reader arriving at §4.5 and stopping would believe this server issues tokens.

### 4.5a Lossy on read means not writable

From [geometry-crs-policy.md](../geometry-crs-policy.md), which found the same
problem in five places and resolved it once.

> **Any representation that discarded information on read must not be the basis
> of a write.**

Z and M dropped by a 2D format. A curve linearised for GeoJSON or MVT.
Coordinate precision lost to tile quantisation. In each case a client does
something entirely reasonable - read a feature, change an attribute, save it -
and destroys geometry it never knew was there.

**The write path enforces this, rather than trusting clients.** A write is
refused when the geometry it carries came from a lossy representation, unless
the client supplies the full-fidelity geometry. Concretely: geometry that
arrived via a tile is never a write source, and a client that read 2D must not
write back over 3D.

This is the geometry counterpart of [ADR-005](ADR-005-api-architecture.md)
§3.8's rule that optimistic concurrency rests on database-maintained state
rather than on what we remember - both are cases where trusting the client
produces silent data loss.

### 4.6 Safety

- **Parameterise everything.** Values never reach SQL as text.
- **Identifiers are whitelisted, never passed through.** Table, schema and column
  names come from the service definition, matched by identity. A user-supplied
  string is never used as an identifier, even after escaping.
- **The filter parser is an attack surface.** CQL2 parsing is bounded: maximum
  nesting depth, maximum term count, maximum literal size. A parser without
  limits is a denial-of-service primitive.
- **Geometry input is an attack surface.** Filter geometries are bounded by
  vertex count and extent before they reach a provider. Geometry bombs are named
  explicitly in §54.

### 4.7 Governance is planned, not policed

Per-service limits (§49) — maximum features, maximum response bytes, statement
timeout, maximum filter geometry complexity — are enforced **in the plan**,
pushed down as `LIMIT` and statement timeouts wherever the provider supports
them.

Enforcing a limit after the work has been done protects the client and not the
server, which is the wrong way round.

**Refined 2026-08-12 (Q-56).** A single response-size limit is the wrong
granularity when one feature is enormous - a national coastline as one polygon
makes the *layer* unusable rather than failing one call. Three tiers instead:

| Situation | Behaviour |
|---|---|
| Over the limit because of many features | Paginate, as designed |
| Over the limit because of **one** feature | Return that feature alone with a warning header. The limit protects the server; a single feature the user asked for is not an attack. |
| One feature over the absolute cap | Refuse **that feature**, identified by id - not the query |

### 4.8 The tile path is a specialisation, not a separate engine

A tile request is a query with a tile envelope: bbox filter, clip, simplify,
transform to tile space, encode.

- Filter, clip and simplify push down where the dialect supports them
  ([research/hosted-datastore-and-tiles.md](../research/hosted-datastore-and-tiles.md)
  §2). All three spatial dialects do, with different function names and
  different semantics.
- Tile-space transform and protobuf encoding are ours in every case.
- `ST_AsMVT` is an optional PostGIS fast path, adopted only if
  `benchmarks/mvt-generation/` shows the gain justifies a second code path, and
  only behind a conformance test proving the two produce equivalent tiles.


**Measured 2026-08-12** —
[benchmarks/mvt-generation/RESULTS.md](../../benchmarks/mvt-generation/RESULTS.md).
In-process encoding costs **94 ms against `ST_AsMVT`'s 62 ms** on a dense z14
tile of 4,863 features, so the fallback path is viable and the multi-database
promise holds. Two things the measurement changed:

- **Clipping must be ours, not the geometry engine's.** `NTS.Intersection` was
  79% of the whole request; a rectangle clipper made it 1.6%, a 63x reduction on
  that stage. Point 2 above therefore understates the split: it is not only
  filter/clip/simplify pushdown that matters, it is that where we *cannot* push
  down, the clip must still not be a general overlay.
- **The equivalence requirement in point 4 is met for polygons on PostGIS.** The
  two paths produced output 18 bytes apart across 4,854 features, both decoding
  with zero malformed geometries.

**Run 3, 2026-08-12 — pushdown is structural, not tuning.** A z16 tile with 327
features and 12 KB of output was reading **201,580 vertices to emit 2,080**. Four
administrative polygons — Türkiye at 72,919 points, Marmara Denizi at 52,455,
and two protection zones — overlap every tile in the city, so every tile in
Istanbul was paying for the outline of Turkey. `ST_Simplify` + `ST_ClipByBox2D`
in the database: **13x on latency and 15x on allocation** at z16, and parity with
`ST_AsMVT` at z12.

Two consequences for this ADR:

- **§4.8's tile path requires pushdown of clip; it is not an optimisation.**
  Without it the fallback path reads two orders of magnitude more geometry than
  it emits, and no amount of in-process work recovers that.
- **The per-dialect pushdown table is now load-bearing.** The question for SQL
  Server and Oracle is no longer *is in-process encoding fast enough* — run 1
  answered that — but *can clip be pushed down at all, cheaply, without
  mangling geometry*. `.STIntersection()` and `SDO_GEOM.SDO_INTERSECTION` are
  the candidates and neither has been measured. Recorded as **A-039**.

### Amendment, 2026-08-13 — Q-80, Q-81: the dialect count doubles

MySQL, MariaDB and DuckDB are in scope as providers. Counting properly, the
Query AST now targets **six** SQL dialects rather than the three Q-21 settled:
PostGIS, SQL Server, Oracle, MySQL 8, MariaDB, DuckDB.

**Two corrections to how they arrived.** MySQL and MariaDB were listed as one
row on the capability matrix; they are **two providers**. MySQL 8's spatial
support is Boost.Geometry-backed with a reasonably complete OGC surface, while
MariaDB's diverged and covers less. One capability declaration for both would
have one of them claiming the other's abilities. And DuckDB is **not a
registered-source provider** — see Q-81; it is the file-format query engine, and
placing it there avoids pointing concurrent request traffic at a single-writer
embedded OLAP engine.

**What six dialects actually costs**, per engine and none of it optional:

- SQL generation from the AST, and a **capability declaration** — which is what
  §2's refusal model consumes. Six engines with different function coverage
  means the capability report is doing far more work than it was designed for.
- Type and SRID mapping. **MySQL 8 honours the SRS definition's axis order**, so
  EPSG:4326 is latitude-first — a well-known footgun, and a direct concern for
  [geometry-crs-policy.md](../geometry-crs-policy.md).
- A CI entry running against the **real engine**, not a mock. Testcontainers
  covers MySQL and MariaDB, and a peer runs the same packages for MsSql, Oracle,
  MySQL, PostgreSQL and Redis
  ([reference-reading-log.md](../research/reference-reading-log.md)), so the
  route is in use rather than merely available.
- If writable (Q-82): a transaction model, a concurrency model and a definition
  of a conflict, all under A-027.

**And the cost that is not per-engine but global — Q-20.** Six providers means
**six geometry implementations** evaluating our predicates: PostGIS's GEOS,
DuckDB's GEOS, MySQL's Boost.Geometry, MariaDB's, SQL Server's, Oracle's
SDO_GEOM, plus NetTopologySuite in our own process. They disagree at the edges
on validity, precision, what *touches*, and empty-geometry results.

**§2's never-degrade-silently principle does not cover this.** Refusing an
unsupported operation is honest. Quietly returning a *different answer* on a
different provider is not, and no capability report catches it, because every
engine claims to support `intersects`.

**Answered for the two engines v1 has, and still owed by the four it does not —
[Q-20](../open-questions.md), closed 2026-09-09.** The paragraph above is a cost of the
six-provider product these decisions would create, and it stays here because that is
what this section is about. What is no longer open is the part v1 can reach: PostGIS's
GEOS and NetTopologySuite agree on **1,134 comparisons** — 27 cases, 14 comparisons,
three orders of coordinate magnitude — and the agreement is held by a test that fails the
build rather than by this paragraph's intention. The one metric predicate, `st_dwithin`,
is bounded instead of exact at 1×10⁻⁷ relative, and the one topological divergence is a
refusal on an empty geometry that a shared reader rejects before either engine sees it.
**So the risk named here is real and is a property of the deferred providers**, not of
what is shipped — and whichever decision brings the first of them in inherits this
paragraph together with the oracle that would have to be extended.

### Amendment, 2026-08-12 — Q-67: tiles come only from hosted data

> **For Oracle, no longer — [ADR-205](ADR-205-a-registered-oracle-database-is-served-like-postgis.md), 2026-10-19.** A registered Oracle layer is tiled through the PostGIS datastore, as a DuckDB-read layer is: rows through the feature source, `ST_AsMVT` in the datastore. The in-process encoder whose cost made this amendment is not on that route. Whether the route is affordable for Oracle is ADR-205 condition 4.

**Owner decision, taken after run 3 rather than before it.** Vector tiles are
served only from data hosted in the datastore. Registered Oracle, SQL Server and
foreign PostGIS layers serve features — including full ArcGIS FeatureServer
edits — and never tiles.

Since the datastore is PostGIS-only (Q-32), **every tile source now has
`ST_AsMVT`, `ST_AsMVTGeom` and `ST_ClipByBox2D` available**. That collapses most
of this section:

- The three-dialect tile path is gone. A-039 is `SUPERSEDED`; the tile half of
  A-021 is closed.
- A-019 stays true and stops being load-bearing. Whether we keep our own encoder
  at all is now **Q-68**, to be settled by measuring read-once-encode-many
  against repeated `ST_AsMVT` calls — the seeding case — rather than by citing
  the Tier 1 rule.
- The measured cost of the decision is the difference between the two paths
  under load: 96.3 req/s at 0.1 MB per request, against 28.3 req/s at 20 MB and
  80.9% GC pause.

**What does not collapse.** Filter and predicate pushdown on all three dialects
is untouched and remains this ADR's core problem — it belongs to the feature
path, which Q-06b makes the day-one workload. And finding 11's giant-geometry
floor still applies to bbox feature queries on every engine, where it is
semantically correct rather than waste: the user asked for features intersecting
the box, and Turkiye does intersect it. That case is governed by
[geometry-crs-policy.md](../geometry-crs-policy.md) §6's three tiers, not by
clipping.

**The capability report carries this.** ADR-008 §2's principle — never degrade
silently — already provides the mechanism: a registered layer's capability
report states that tiles are unavailable and why, rather than a tile endpoint
existing and failing.

## 4a. The query AST exists — 2026-08-15

**Owner request: *"I wanted something similar to this, with all capabilities."***
Building ArcGIS's query page meant listing which parameters to offer, and the
answer was embarrassing: `where` accepted the literal `1=1` and nothing else.
The most used capability of the whole API was a text box that refused every
value a person would type into it.

**The refusal was correct and the reason had a shelf life.** §4.6 said parsing
SQL fragments from a request is how injection happens, and that the answer was
the AST this ADR describes. That was true. It stayed true for as long as the AST
did not exist, and the cost was not neutral: a server whose `where` does not work
is not a FeatureServer with a gap, it is a FeatureServer nobody can use.

**`WhereClause` is that AST, narrowed to what ArcGIS's parameter needs.**
Recursive descent over comparisons, `LIKE`, `IN`, `BETWEEN`, `IS NULL`,
`AND`/`OR`/`NOT` and parentheses. What matters is what it does with the result:

- **Nothing the caller wrote reaches SQL as text.** Identifiers are *matched*
  against the layer's real columns and the emitted name is the one we already
  had; operators come from a fixed table; every literal is a bound parameter.
  The emitted string is ours.
- **What is absent is absent by construction**, not by a blocklist. There is no
  grammar rule for `;`, comments, subqueries, function calls, arithmetic or
  column-to-column comparison — so none of them can arrive by an escape nobody
  thought of. *(Amended 2026-09-15: two function names and one arithmetic shape now
  have rules — `UPPER(field)`/`LOWER(field)` on the left of `=`, `<>`, `LIKE`, `IN`, and
  `CURRENT_DATE`/`CURRENT_TIMESTAMP` ± days or an `INTERVAL`, plus `DATE '…'` and
  `TIMESTAMP '…'` literals — because ArcGIS clients write them. Neither reaches SQL as
  written: a case function becomes the model's case-insensitive comparison and a date
  expression is evaluated by the parser into a bound value. Everything else in this list
  is still absent. `WhereClause`'s remarks carry the detail.)* Twelve real injection techniques are asserted refused, and the
  conformance suite checks the refusal is a **400 from us** rather than a 500
  from PostgreSQL, because a 500 would mean the parser had already failed.
- **Two limits are denial-of-service controls rather than tidiness.** Clause
  length is capped, and so is parenthesis depth: recursive descent recurses once
  per bracket, and a stack overflow in .NET cannot be caught and takes the
  process down.

~~**What is still not in the grammar, and would be safe to add:** arithmetic and
scalar functions. Both are shapes rather than holes. They are absent because
nobody has asked, and adding either is a deliberate act with its own tests.~~
**Added 2026-09-23 by owner decision — [ADR-083](ADR-083-the-where-clause-evaluates-arcgis-standard-functions.md).**
Somebody asked: the fourth ArcGIS review found `CAST`, `SUBSTRING` and arithmetic refused, and the owner
chose ArcGIS's standardized list. They were shapes rather than holes, as this paragraph said, and were
added the way it said — as typed nodes the emitter spells, with their own tests and an agreement test
against both datastores. Column against column came with them, because arithmetic between fields is a
comparison of fields; **a test that names no field is still absent**, for the reason the bullet above
gives.

### 4a-i. §4.1 and §4a do not agree, and §4a is the one that shipped — 2026-08-16

**§4.1 defines the model by an exclusion: "It must contain no SQL concepts. The
moment it does, it stops being able to target GeoParquet, FlatGeobuf, or anything
that is not a database."** §4a then says the AST exists and describes what it
emits: parameterised SQL text that is ours rather than the caller's. Both
sentences are in this ADR, and they cannot both be describing the same artefact.

What the code has is the §4a version. `FeatureQuery` carries the whole model §4.1
lists — spatial predicate, bbox, CRS, field selection, sort, pagination,
aggregation, precision, output SRID — with one member out of family:

```csharp
public ParsedWhere? Where { get; }          // FeatureQuery
public readonly record struct ParsedWhere(string Sql, IReadOnlyList<object?> Parameters);
```

So the attribute filter enters the domain model already compiled. **This was not
drift and nothing was violated behind anybody's back** — §4a is a deliberate,
argued decision from 2026-08-15, taken because a FeatureServer whose `where`
refuses every real value is unusable, and because refusing to parse was only
correct while the AST did not exist. The defect is that §4a did not come back and
reconcile itself with §4.1, so the ADR now states a rule it also documents
breaking, and the cost §4.1 predicted went unrecorded.

**Recording it, and not repairing it.** §82 asks what concrete problem a new
abstraction solves. A separate expression tree between `WhereClause` and the
provider would solve exactly one: handing a `FeatureQuery` to something that is
not a database. v1 is PostGIS only ([v1-scope.md](../v1-scope.md)), so that
problem does not exist yet, and building the seam now would be an abstraction
whose only consumer is hypothetical.

**Amended 2026-08-18 — the consumer is no longer hypothetical, it is scheduled, and
the word matters more than the timing.** Owner decision: *"Sonra diğer db'ler
eklenecek"* — the other databases are added after v1 ([v1-scope](../v1-scope.md) §3a).
Three things follow, and only the third is a change of plan:

- **The decision not to build the AST now stands unchanged.** §82's question is what
  concrete problem an abstraction solves *today*, and the answer is still none. A seam
  built now would be designed against an imagined second dialect, which is a worse
  design than one built against a real one.
- **The revisit trigger stops being conditional.** It read *"the first non-database
  provider"*, which sounded like something that might never happen. It is now *"the
  second engine, which is planned"*, and a trigger nobody expects to fire is a trigger
  nobody watches.
- **What has actually changed is the cost of the interval.** v1-scope §3a argued that
  ADR-008 condition 1a — the second-dialect compiler as a forcing function against
  PostGIS-shaped assumptions — *dissolved* with the cut, on the grounds that with one
  dialect by decision there is nothing to force. That argument required the cut to be
  permanent. It is not, so **the forcing function was switched off while the thing it
  guards against carries on happening**, and every PostGIS-shaped assumption written
  between now and the second engine is paid for by whoever adds it. `ParsedWhere` is
  the first one and it is recorded; the point of this amendment is that it will not be
  the last, and the architecture test that fails the build on a *second* SQL-shaped
  member in the query model is now the only thing watching.

**Amended 2026-08-19 — the expression tree now exists, and it was built for the
other reason.** [ADR-039](ADR-039-wfs-is-the-first-surface-after-v1.md) §5 split
`PredicateSql` out of `WhereClause`, so a predicate is parsed into an
`AttributePredicate` and the statement is emitted from that. **This does not repay
[D-40](../architecture-debt.md), and it is not the seam §4a-i declined to build.**
The declined seam runs between the *query model* and the *provider* —
`FeatureQuery.Where` would have to stop being a `ParsedWhere` — and it has not
moved. A non-database provider still cannot consume a `FeatureQuery`, which is
§4.1's cost arriving exactly as predicted.

What changed is *why* a tree exists at all. This section reasoned about a second
**back end** and correctly found none; the tree was built for a second **front
end**, which arrived first — Filter Encoding 2.0 over WFS, needing somewhere to
put a parsed predicate that is not SQL text. **So the consequence for D-40 is a
cost, not a status:** paying it is now changing one member's type and emitting one
layer lower, rather than designing and building a tree from nothing. The decision
not to pay it stands, unchanged and for the unchanged reason — §82 asks what
problem the abstraction solves today, and no non-database provider exists today.

What is true instead, stated plainly so nobody has to rediscover it:

- **`ParsedWhere` is the single permitted SQL-shaped member of the query model.**
  Not a precedent. A second one is a change to this ADR, and
  `Tier1ProjectFileTests`' sibling in `Graticula.Architecture.Tests` fails the
  build if one appears.
- **No non-database provider can consume a `FeatureQuery` as it stands.** That is
  §4.1's predicted cost, arriving as predicted. Q-52's GeoParquet and FlatGeobuf
  and Q-81's DuckDB all sit on the far side of it.
- **§4.1's rule stays as written** rather than being softened to match the code,
  because it is the rule that makes the cost visible. A rule edited to fit what
  was built stops being able to tell anybody anything.

Recorded as [D-40](../architecture-debt.md). The debt is the disagreement, not
the missing abstraction.

### 4a-ii. The second SQL-shaped member was an injection — 2026-08-16

Writing §4a-i turned up a member the ADR had never mentioned. `FeatureQuery` also
carried `Having`, a plain `string?`, documented in its own parameter list as *"a
filter over the aggregates, in SQL"* — and `PostGisFeatureSource.StatisticsAsync`
appended it to the statement unchanged:

```csharp
if (!string.IsNullOrWhiteSpace(query.Having))
    sql.Append(" having ").Append(query.Having);
```

The value came from ArcGIS's `havingClause` parameter, checked only for
emptiness. `/query` is governed by service sharing, so on a layer shared to public
the caller is anonymous. **This was SQL injection, and §4.1's rule is exactly what
would have caught it** — a raw SQL string in the query model, which the rule
forbids for a reason that turned out to be the smaller of two.

**The comment above it is the finding.** It said the clause got *"the same
treatment as `where`, which this server also passes through, so it is no wider a
door; it is the same door."* §4a of this ADR says the opposite in as many words:
*"Nothing the caller wrote reaches SQL as text… The emitted string is ours."* Two
sections of one ADR, and a comment asserting they were equivalent. The §66
security gate had tested the where-clause parser the day before and it held; the
parameter beside it was never tested, because the comment had already answered the
question.

Closed the day it was found — [D-41](../architecture-debt.md). The clause is
refused, `supportsHavingClause` is `false`, `FeatureQuery` throws on one,
`SqlStaysOutOfTheQueryModelTests` fails the build if any query-model member
carries SQL again, and the parsed version is [Q-109](../open-questions.md).

**What this says about §4.1 is worth more than the fix.** The rule was written for
portability — targeting GeoParquet and FlatGeobuf — and its portability cost has
still not been paid by anybody. Its *security* value was immediate and nobody had
noticed it was there. A rule justified on one ground and load-bearing on another
is a rule to keep as written even when its stated reason looks distant.

### 4a-iii. The having clause comes back parsed — Q-109, 2026-10-17

The ArcGIS gap review of 2026-10-17 asked for `havingClause`, and this is the parsed version §4a-ii waited for.
**`FeatureQuery.Having` is a second permitted exception to §4.1, on the same ground as `Where` (§4a-i)**: it is a
`ParsedWhere` built by `HavingClause`, never the caller's text. Each aggregate call — `COUNT(field)`, `COUNT(*)`,
`SUM`, `MIN`, `MAX`, `AVG`, `STDDEV`, `VAR` — is found outside quoted strings, its field checked against the layer's,
and replaced by a name of the parser's own; the rest is parsed by the where grammar, every literal bound under its own
`@h` placeholders, and the names are turned back into aggregates only when the SQL is written, from the parser's own
table. §4a-ii's payload — an aggregate predicate followed by a subquery — is refused by the grammar, and a test keeps
it so. The string parameter `having` still throws, so nothing can carry the clause as text again.
`SqlStaysOutOfTheQueryModelTests` permits `FeatureQuery.Having` and treats `HavingClause` as part of the sanctioned
boundary beside `WhereClause` and `PredicateSql`. `supportsHavingClause` is true where the source answers it (PostGIS)
and false on GeoParquet layers, which refuse it in their own words.

### 4a-iv. A statistic may be computed over an expression — the ArcGIS gap review, 2026-10-18

`supportsSqlExpression` was false, and Esri's layer reference ties it to an expression in `outStatistics`, `groupBy`
or `orderBy`, with `onStatisticField` as `str_angle*100` its only example ([ADR-197](ADR-197-the-arcgis-gap-review-s-second-half.md) §2).
**`StatisticRequest.Expression` is a third permitted exception to §4.1, on the same ground as §4a-i and §4a-iii**: a
`BoundExpression` built by `StatisticExpression`, never the caller's text. The expression is handed to the where
grammar as `(<text>) IS NULL`, and the tree that comes back must be exactly that one test — a parenthesis that
smuggles in an `OR` or a second statement leaves a different tree and is refused — then only the operand is written,
through `PredicateSql`, with columns resolved against the layer's and every literal bound under its statistic's own
`@s{n}_` placeholders. An expression needs an `outStatisticFieldName`, and only `count`, `min` and `max` take one
that is not a number. **`groupByFieldsForStatistics` takes one as well** (D-301, repaid the same day), answered as `ExprN` as
Esri's server answers it and carried as `FeatureQuery.GroupExpressions` under this same permission; **`orderByFields`
refuses one**, as Esri's server does ([D-301](../architecture-debt.md)). `SqlStaysOutOfTheQueryModelTests` permits the member and
treats `BoundExpression` as carrying SQL wherever else it appears. True on PostGIS, false on GeoParquet.

*Amended 2026-12-10 ([D-430](../architecture-debt.md)):* the grouped expression is answered as **`EXPR_1`, `EXPR_2`…**,
as ArcGIS Online's and ArcGIS Enterprise 11.3's hosted layers answer it (both measured that day), not sampleserver6's
`Expr1`. `StatisticExpression.GroupName` is the one place the name is written. INFERRED for registered layers, whose name
in ArcGIS depends on the database.

### 4b. Everything else the query operation documents

The same pass implemented the rest of the parameters, each against PostGIS:

| Parameter | How |
|---|---|
| `objectIds` | `= any(@ids)`, bound as an array, capped at 10,000 |
| `spatialRel` × 9 | the PostGIS predicate, always behind an explicit `&&` — `ST_Relate` has no built-in index test and would otherwise scan the table. **Corrected 2026-09-23 (V-68): ArcGIS reads a relation from the query geometry's side** — `esriSpatialRelEnum` defines *Contains* as *Query Geometry Contains Target Geometry* — so `esriSpatialRelContains` is the features inside the filter and compiles to `ST_Within(feature, filter)`, and `esriSpatialRelWithin` the reverse. This row's first version mapped each to the predicate of its own name, and every selection by shape came back as the other set with a 200. The exchange is made where the ArcGIS parameter is read; `SpatialRelation` keeps the feature on the left for WFS and OGC, which mean it that way |
| `relationParam` | `ST_Relate` with a checked nine-character DE-9IM pattern, **transposed** from the query geometry's side to the feature's (V-68) |
| `geometryType` × 5 | ArcGIS geometry JSON through the existing reader; the comma syntax only for envelopes and points, which is all it is defined for |
| `distance` + `units` | `ST_DWithin` on the **filter**, six units converted to metres |
| `returnIdsOnly` | ids of the whole answer set, deliberately not capped by the page size — capping it defeats the only reason to ask |
| `returnExtentOnly` | `ST_Extent` and `count(*)` in **one** statement, so the box and the number describe the same set |
| `returnDistinctValues` | `distinct on` the requested fields, with the identity excluded — including it would make every row distinct and the parameter a no-op that looked like it worked |
| `outStatistics`, `groupByFieldsForStatistics`, `havingClause` | aggregates from an enum, never from caller text; output names restricted to plain identifiers |
| `geometryPrecision` | `ST_ReducePrecision` |
| `maxAllowableOffset` | `ST_SimplifyPreserveTopology` — the plain simplifier can produce a self-intersecting polygon, and the caller asked for a smaller shape, not an invalid one |
| `outSR` / `defaultSR` | `ST_Transform` in the select, **and the response reports the reference it is actually in** |

**Transform, then generalise, then round.** `maxAllowableOffset` is specified in
the *output* reference, so simplifying before transforming applies a tolerance
in degrees to metres and is wrong by a factor of a hundred thousand.

**`inSR` is still refused when it differs from the layer**, and the asymmetry
with `outSR` is the point. Output reprojection is a transform applied to the
answer. Input reprojection would mean comparing a filter in one reference
against data in another, and skipping it produces **no error and no features** —
the boxes never meet. That is the defect that made every 4326 tile silently
empty (Q-96), and it is not one to reintroduce on the query path.

**One defect this found in itself.** The first implementation bound the filter
geometry as plain WKB, which carries no spatial reference, so PostGIS refused
every real predicate with *"Operation on mixed SRID geometries"*. The `&&`
operator does **not** check the SRID — so the index-only relations answered
happily while `within`, `touches`, `overlaps`, `crosses`, `relate` and
`dwithin` all errored. A partial implementation that looked complete, and the
reason `Every_spatial_relationship_is_answered_rather_than_refused` walks all
nine rather than sampling.

**What is refused, and none of it for effort:** ~~`time` (no layer declares
`timeInfo`)~~, `fullText` (needs a tsvector column and an index on somebody
else's table), `gdbVersion` (no version tree), `historicMoment` (no history),
`returnZ`/`returnM` (geometry is stored without them), `quantizationParameters`,
and `uniqueIds`. *(Amended 2026-09-15: `time` is answered on a layer with a time field — the
one WMS already used, now reported as `timeInfo` — and refused on a layer without one;
`returnZ`/`returnM` are accepted when false; `gdbVersion` and `historicMoment` are ignored with
a reason, as they had been for a while. `quantizationParameters` is honoured for `f=pbf` and ignored with a
reason for json — [ADR-073](ADR-073-query-answers-in-pbf.md). Amended again 2026-09-16:
`returnZ`/`returnM` are answered on a layer whose column declares them, in `f=json` and, since
2026-09-17, `f=pbf`, and M is refused with a generalization —
[ADR-077](ADR-077-z-and-m-ride-beside-x-and-y.md) §8–§9. Amended 2026-11-21, [ADR-309](ADR-309-the-12-2-query-gaps-are-closed-where-the-public-reference-says-how.md): `gdbVersion` is no longer ignored — a version other than `sde.DEFAULT` is refused, on the query and on every edit operation — and `outDistance`, new at 12.2, is refused by name. Amended again 2026-09-19: `historicMoment` is answered on a hosted layer that keeps its history and **refused**, no longer ignored, on every other — ignoring it answered a question about the past with the present, which is the silent substitution this section forbids — [ADR-078](ADR-078-a-hosted-layer-can-keep-its-history.md).)*

**Percentile statistics left that list on 2026-09-04** and are now served:
`PERCENTILE_CONT` and `PERCENTILE_DISC`, with the fraction in
`statisticParameters.value` and an optional `orderBy`, through PostgreSQL's
ordered-set aggregates. The reason it moved is
[ADR-052](ADR-052-the-canonical-symbology-document-is-cim.md) §3.11 — quantile
classification needs a statistic none of the other seven can produce, and the
old entry's stated reason, *needs an ordered-set aggregate*, described a
PostgreSQL feature this server had always been able to call.
Each appears on the query page **present and disabled with its reason**, rather
than missing.

## 4b. The capability report is checked against the server — 2026-08-25

**[Q-101](../open-questions.md) asked whether the report is a vocabulary somebody
maintains or something derived from the code that implements the keys.** It named the
failure exactly: *a hand-maintained vocabulary drifts from the provider it describes and
then lies in exactly the situation it exists to prevent.*

**It had already drifted, and this repository recorded that in its own comments.**
`supportsPagination` and `supportsOrderBy` sat `false` for weeks while both worked, and
the rule adopted afterwards was *changing a flag and changing the parser are the same
commit* — a rule enforced by memory. `QueryCapabilityConformanceTests` exercises every
parameter and reads none of the flags, so a flag flipped in either direction passed the
whole suite.

**Generated is the right shape and checked is what this earns today.**
`AdvertisedCapabilityTests` reads each published flag and drives the request it
describes, in both directions: a `true` flag whose parameter is refused is an
over-claim — a button that returns an error — and a `false` flag whose parameter works is
an under-claim, which is quieter and not harmless, because a client reading
`supportsPagination=false` asks for the whole layer at once or gives up on the large
ones. Falsified by flipping `supportsPagination` to `false`: the suite failed and named
it.

**Nine keys are driven and three are not, and the three are listed with their
reasons.** A second test fails when a key appears in the document and in neither list, so
the loop cannot quietly stop being closed — which is the same defect one level up.

**Generation is not foreclosed and is not owed yet.** v1 has one provider
([v1-scope](../v1-scope.md) §3a), so a vocabulary whose value is comparing providers has
nothing to compare; the value that exists today is a client knowing what it may send, and
that is what the check defends. When a second provider arrives, generating the report
from the code that implements the keys becomes the cheaper answer and this section is
where to start.

## 5. Counterarguments to this decision

- **Refusing queries is a worse user experience than answering them slowly.**
  True, and it is a deliberate trade. The mitigation is that the capability
  report tells a client what will be refused *before* it asks, so refusal is
  predictable rather than a surprise. If that mitigation is not built, this
  decision becomes user-hostile.
- **The residual boundary will be relitigated constantly.** Every refused query
  is a feature request. The boundary needs to be written down and defended, or
  it will drift outward until we have built the distributed executor we declined
  to build.
- **Keyset pagination is harder than it looks** with arbitrary sorts, nullable
  columns, and no guaranteed unique key. Some layers may have no usable total
  order, and those fall back to offset with its known weaknesses.
- **A domain AST with no SQL concepts is easy to state and hard to hold.** The
  first time a provider needs something the model cannot express, the pressure
  will be to leak SQL into it.

## 6. Evidence

| Claim | Evidence | Source |
|---|---|---|
| Filter, clip, simplify push down on all three dialects | — | `VERIFY` — A-021, table in hosted-datastore-and-tiles §2 |
| In-process MVT encoding meets latency targets | — | `experiments/lang-slice` endpoint C, A-019 |
| `ST_AsMVT` gain justifies a second path | — | `benchmarks/mvt-generation/` |
| Streaming holds at millions of features per dialect | — | `benchmarks/feature-query/` |

Status is `ACCEPTED WITH CONDITIONS` rather than `ACCEPTED` because these rows
are empty. The **structure** is decided; the **numbers** are not.

## 7. Consequences

**Positive.** One query model over unequal providers. Capability differences are
visible instead of hidden. Injection is prevented structurally. The tile path
reuses the query path rather than duplicating it. Cancellation discipline
supports the runtime's obligation not to block a DBA.

**Negative.** Some queries that a naive engine would answer are refused. The
residual boundary needs continuous defence. Three dialect compilers to write and
test, plus file providers. Keyset pagination is genuinely harder than offset.

**Ports created.** The **provider port**: capability description, plan
compilation, streaming execution, cancellation. Every provider implements it,
including the datastore — which is a provider we own rather than a special case.

## 8. Assumptions

| ID | Assumption | Status |
|---|---|---|
| A-019 | In-process MVT encoding meets latency targets | `VALIDATED` *(from [the register](../architecture-assumptions.md), which is where an assumption's status lives; this cell said `UNVALIDATED` until 2026-09-09)* — critical |
| A-021 | Filter, clip and simplify push down usefully on all three dialects | `VALIDATED` *(from [the register](../architecture-assumptions.md), which is where an assumption's status lives; this cell said `UNVALIDATED` until 2026-09-09)* |
| A-024 | A small residual executor plus explicit refusal is acceptable to real users, given a capability report | `UNVALIDATED` |

## 9. Dependencies

**Depends on:** ADR-002 (where state lives), [data-model.md](../data-model.md)
(layer modes, write capability). **Not** ADR-001 — the structure here is
language-independent, which is why it could be decided first.

**Depended on by:** ADR-005 (API), ADR-010 (cache keys derive from plan
identity), ADR-011 (long queries become jobs), tile pipeline, feature services
(§28).

## 10. Conditions

1. **The capability report must ship with the first refusal.** Refusing without
   telling clients in advance what will be refused makes §2's choice
   indefensible.
1a. **A second dialect compiler exists from Phase 1** and runs in CI (adversarial
   review F1). No query engine feature is complete until it compiles on two
   dialects. An abstraction with one implementation is a wrapper, and this ADR
   says so itself — the condition makes that statement testable rather than
   aspirational.
   ***(DISCHARGED 2026-09-09 for condition 1 itself; see below for 1a.)*** The report ships
   per layer, the refusals ship by name, and a test binds the two in **both** directions.
   `FeatureServerMetadataWriter` writes `advancedQueryCapabilities` under a comment stating
   the tie — *every `true` names a parameter `FeatureServerQueryParameters` honours today,
   and every `false` names one it refuses by name with a reason* — and
   `FeatureServerQueryParameters` refuses rather than ignores, because *answering a
   different question than the one asked would be worse than saying so*.
   `AdvertisedCapabilityTests` reads each published flag off a live layer and drives the
   request it names, failing on an **over-claim** (`claimed && status != 200`) and on an
   **under-claim** (`!claimed && status == 200`); a second test fails if a published key is
   in neither the driven nor the excused list, and if a covered key stops being published.
   §4b already wrote the finding — *generated is the right shape and checked is what this
   earns today* — and never came back to mark the condition.

   **1a is NOT discharged with it, and would vanish silently otherwise.** `conditions.py`
   parses top-level `n.` items, so *a second dialect compiler exists from Phase 1* sits
   inside this body and inherits any marker put here. It is **switched off, not met**:
   [v1-scope](../v1-scope.md) §3a's 2026-08-18 amendment says the forcing function *was
   switched off while the thing it guards against carries on happening*. One implementation
   is still one implementation.
2. **The residual boundary is written down** — an explicit list of what executes
   in-process — and changes to it are ADR amendments, not implementation
   choices.
   *(Discharged 2026-08-27 — §4.3 now carries the list, and **it is empty**. Nothing in
   the query path executes in process: `PostGisFeatureSource.ReadAsync` streams what the
   SQL returned and decodes it, with no filter, ordering, limit or aggregate applied after
   a row has arrived. Everything this server accepts is compiled into the statement and
   everything else is refused by name.
   **Empty is stronger than the boundary §4.3 would allow**, and it is also easier to lose:
   one `.Where(` in that loop would work, would be one line, and would move the boundary
   without anybody deciding to — which is exactly the *implementation choice* this
   condition forbids. So
   `SuiteStabilityTests.The_feature_read_loop_filters_nothing_after_the_rows_arrive` reads
   the method's body, scoped by its braces because the same operators are legitimate
   elsewhere in the file, and fails if one appears — pointing at §4.3 rather than at
   itself. **Falsified** by adding a filter to the loop: the check names the operator and
   the condition.)*
3. **A-021 must be verified** before the tile path is implemented. If the three
   dialects' `simplify` differ enough to produce visibly different tiles, §4.8
   needs rethinking.
   ***(DISCHARGED 2026-09-09 — the premise was removed rather than met, by this ADR.)***
   §4.8's Q-67 amendment records it: *"the three-dialect tile path is gone. A-039 is
   `SUPERSEDED`; the tile half of A-021 is closed."* Only PostGIS serves tiles, so there
   are no three dialects whose `simplify` could differ, and
   [A-021](../architecture-assumptions.md) is `VALIDATED` on PostGIS with
   `benchmarks/mvt-generation` behind it. A-021 stays live for the **feature** path, which
   is [D-05](../architecture-debt.md)'s territory and not this condition's: this one is
   about `simplify` and tiles, and both halves of that are settled.

## 11. Revisit triggers

- Refused queries turn out to be common and legitimate in real use — that is the
  evidence that reopens Q-19 and the compute layer.
- A provider appears that cannot express the capability model.
- Streaming benchmarks fail on any dialect at target scale.
- Editing enters scope, which would reopen this ADR substantially.
- **The first provider that is not a database enters scope** — GeoParquet or
  FlatGeobuf as a serving provider (Q-52), or DuckDB as the file-query engine
  (Q-81). That is the moment §4a-i's recorded cost becomes a blocker rather than a
  note, because `FeatureQuery.Where` arrives as SQL and such a provider cannot
  read it. Reopen before the provider is designed, not after.

## 12. Dissent

**The DuckDB compute layer has a real case and is being deferred on a
process argument rather than a technical one.** With three providers of unequal
capability, capability gaps are certain, and something must eventually fill
them. Deferring means we will refuse queries we could have answered, and the
first users to hit that will be right to complain.

The counter-argument — that adopting a compute engine at the centre of the
architecture before we can name the queries it would rescue is exactly what §82
forbids — is the one that wins here. But it wins on discipline, not on
substance, and it should be revisited as soon as there is a list of real refused
queries rather than an argument that there will be.
