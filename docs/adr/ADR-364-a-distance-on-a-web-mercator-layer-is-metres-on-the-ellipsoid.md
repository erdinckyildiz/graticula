# ADR-364 — A distance on a Web Mercator layer is metres on the ellipsoid

| | |
|---|---|
| **Status** | `ACCEPTED` |
| **Confidence** | `MEDIUM` |
| **Decided** | 2026-12-23, by owner decision ("Gerçek metre") |
| **Supersedes** | — |
| **Superseded by** | — |

---

## 1. Context

A feature query can ask for the features within a distance of a geometry: `distance` and `units` on a FeatureServer
`query`, `fes:DWithin` on WFS, and the distance searches of the Experience Builder widgets (Select, Query, Near Me)
that send those parameters. Until this decision the server measured that distance in the layer's own units on a
projected layer. On a layer in **Web Mercator** (EPSG:3857, which ArcGIS calls 102100) those units are Web Mercator's
metres. Those are true metres only at the equator; elsewhere a ground metre is `1 / cos(latitude)` of them. Around
Ankara a search of 3.5 km reached 2.7 km on the ground; at Helsinki it reached half the distance.

Near Me found this on 2026-12-22 (ADR-361 §5.35 step 33). The widget said the nearest station was 3.23 km away, and a
3.5 km search did not find it. The fault was recorded as [D-653](../architecture-debt.md). Near Me was repaired on
the page. Select, Query and every outside ArcGIS client that sends `distance` were left as they were, waiting for this
decision.

Web Mercator is the most common reference of a hosted layer. It is the reference ArcGIS clients publish in, and the
reference the tile pipeline serves. So this was not a corner case.

## 2. Alternatives considered

### Alternative A — true metres on the ellipsoid (chosen)

**Argument for.**
- The distance a reader types is a ground distance, and they get it.
- A layer in degrees has measured on the ellipsoid since 2026-09-15, so the same places stored in 4326 and in 3857
  now give the same answer.
- Every client is repaired at once: Select, Query, WFS, and any ArcGIS client. No client needs its own workaround.

**Argument against.**
- Each candidate row is moved into degrees and compared as `geography`, which costs more than a plane distance (§4).
- If ArcGIS Server measures on the plane here, the answers differ from it. See §3.

### Alternative B — measure ArcGIS first, and copy it

**Argument for.** The server is a compatible server, and the reference behaviour is the authority on compatibility.
A Web Mercator layer on the QA portal can be asked the same question.

**Argument against.**
- It delays the repair by at least a day.
- If ArcGIS measures on the plane, copying it keeps an answer that is wrong on the ground. The widgets would then need
  the page-side stretch forever, and an outside client would still be short of what it asked for.
- The owner was offered this and chose A.

### Alternative C — keep the plane, and repair each page

**Argument for.**
- It changes nothing a client already relies on.
- It keeps the cheapest query.

**Argument against.**
- Every outside client stays short.
- Each widget carries its own stretch-and-cut. Near Me has one; Select and Query would need theirs, and a summary over
  a stretched query counts features that the cut then leaves out.

## 3. Counterarguments to the preferred option

**ArcGIS may measure on the plane.** It is not established whether ArcGIS Server measures a `distance` on a Web
Mercator layer on the plane or geodesically. If it measures on the plane, a client that compares the two servers sees
more features here. That is the price of A, and it is accepted: a server that returns what was asked on the ground is
the defensible one. §9 records how this would be reopened.

**Edge shape.** A filter that is an area has edges that are straight in Mercator. They are now read as geodesics
between their vertices, as a layer in degrees reads them. For an edge of 4° at 40° N the geodesic bows about 1.9 km
north of the drawn parallel. A reader drawing a large box sees the box straight while it is measured slightly bowed.

## 4. Evidence

| Claim | Evidence | Source |
|---|---|---|
| Web Mercator's metres fall short of the ground away from the equator | The scale is `1 / cos(latitude)`: 1.30 at Ankara, 2.0 at 60° N. Near Me measured 3.5 km reaching 2.7 km. | D-653; ADR-361 §5.35 step 33 |
| The old answer missed a place within the distance | `DistanceOnAWebMercatorLayerTests`, run against the previous `PostGisFeatureSource`, found nothing where a place 3.0 km away should be found. | Local PostGIS, 2026-12-23 |
| The new answer is PostGIS geography's | The point-to-point case agrees with `ST_Distance(geography, geography)` to the centimetre, for 3857 and 102100. | `EngineRelationsPointDistanceTests` |
| The geometry-engine path measures on the ground too | A GeoParquet layer at 60° N in 3857: 30 km reaches two squares 27 km away on the ground (55.7 km in Mercator's metres), and 25 km reaches neither. | `GeoParquetFeatureSourceTests.With_the_engine_a_distance_in_Web_Mercator_is_metres_on_the_ground` |
| The cost is that of a layer in degrees | 200,000 points over Turkey, local PostgreSQL 16 / PostGIS. 3857 on the plane: 50 km in 1.2 ms (928 rows). 3857 on the ellipsoid: 3.5 km in 4 ms, 50 km in 35 ms (1,525 rows), 150 km in 51 ms (13,723 rows). The same points in 4326 through the existing geography path: 50 km in 52 ms (1,518 rows). | `D:/temp/dash-tools/g2/bench_d653*.sql`, 2026-12-23 |

## 5. Decision

A distance asked of a layer in Web Mercator (EPSG 3857, 102100, 102113, 900913 or 3785) is measured in metres on
the WGS 84 ellipsoid. The filter's vertices are moved into degrees, and its edges are read as geodesics, as for a
layer in degrees. Each provider does it as follows:

- **PostGIS:** compares in `geography`. The index is kept by a box: the filter is cut along its geodesic edges every
  10 km, moved back into Mercator, and widened by the distance stretched by the scale at the furthest latitude the box
  reaches.
- **DuckDB, MySQL, Oracle and SQL Server (the geometry-engine path):** take the same box (`EngineRelations.SearchBox`),
  then measure in an azimuthal equidistant projection centred on the filter, as for a layer in degrees. Points around a
  point are measured in process by Vincenty's formula.

Any other projected reference keeps its own units.

## 6. Consequences

**Positive.**
- Select, Query, WFS `DWithin` and outside ArcGIS clients now get the ground distance they ask for, with no change on
  their side.
- The same places answer the same in 4326 and in 3857.
- The Query widget no longer stretches the distance it sends. It still stretches the buffer it draws to show the
  distance, because GeometryServer's buffer is made on the plane.

**Negative.**
- A distance query on a Web Mercator layer costs what one on a layer in degrees costs: about 30 times the plane query
  per candidate (§4).
- On the engine path, a filter and distance that together reach more than 1,000 km from the filter's centre are now
  refused on a Web Mercator layer, as they already were on a layer in degrees. Before, they were answered on the plane.
- Answers may differ from ArcGIS Server's, if ArcGIS measures on the plane (§3).
- Near Me keeps its page-side stretch and cut. On this server they cost only rows the page leaves out again, and they
  keep the widget right against a server that measures on the plane.

**State.** None: it changes how a query is answered, and stores nothing in the catalogue or at runtime.

**Ports created.** None.

## 7. Assumptions this decision rests on

| ID | Assumption | Status |
|---|---|---|
| — | A Web Mercator coordinate is WGS 84 longitude and latitude projected on a sphere, so it moves into degrees exactly | By definition of EPSG:3857 |

## 8. Dependencies

**Depends on:** ADR-066 and ADR-205, the geometry engine that decides a distance for a layer outside PostGIS.

**Depended on by:** ADR-361 §5.35 steps 26, 27 and 33 (Select's, Query's and Near Me's distance searches).

## 9. Revisit triggers

- A measurement on a real ArcGIS Server (the QA portal) shows that it measures a `distance` on a Web Mercator layer on
  the plane, **and** a client is reported comparing the two servers' counts.
- A distance query on a Web Mercator layer is reported slower than its plane form matters for: p95 above 500 ms on the
  showcase.

## 10. Dissent

None recorded. The unknown ArcGIS behaviour (§3) was put to the owner with this choice, and the owner chose not to
wait for it.
