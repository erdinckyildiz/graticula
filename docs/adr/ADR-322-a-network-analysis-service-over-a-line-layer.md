# ADR-322 — A network analysis service over a line layer, solved by our own code

| | |
|---|---|
| **Status** | `ACCEPTED WITH CONDITIONS` |
| **Confidence** | `MEDIUM` — the graph, the solver and the wire shapes are ours and tested; the REST surface is read from Esri's public reference pages (§4), and how close a service-area polygon or a sentence of directions comes to ArcGIS's is a choice of this ADR, not a reproduction (§3) |
| **Decided** | 2026-12-08, by owner decision. Asked how band 2's network analysis should be met, the owner answered *"İkisi de"* — **both**: first a solver of our own in .NET over a network built from a hosted or registered line layer, behind ArcGIS's NAServer REST (route, service area, closest facility; one-way streets; a speed or travel-time field), then an optional adapter onto an OSRM or Valhalla router the operator runs, behind the same surface ([ADR-323](ADR-323-an-optional-valhalla-adapter-behind-naserver.md)). The owner chose both over the recommendation of the solver alone. **That there is our own solver, over the customer's own line layer, behind NAServer, is the owner's. How the network is built, kept and published, which parameters are answered and which refused, and every point marked INFERRED (§5.9), is this ADR's.** |
| **Supersedes** | — |
| **Superseded by** | — |

---

## 1. Context

The [Enterprise 12.2 comparison](../research/enterprise-12-2-gap.md) lists *"Network analysis service — Missing
(algorithms in grapy, ADR-239) — No decision"*, and band 2's fourth group, analysis services, names it first. ArcGIS
clients find routing through a portal's `helperServices.route`, `closestFacility` and `serviceArea`, and call
`NAServer/<layer>/solve`, `solveServiceArea` and `solveClosestFacility`: the Maps SDK's `route`, `serviceArea` and
`closestFacility` modules and its Directions widget, Map Viewer's directions, and `arcgis.network` in the ArcGIS API
for Python. Graticula answers none of them.

What a municipality or a utility has is **its own street centreline layer** — a hosted or registered line layer with a
street name, often a speed limit or a travel time, sometimes a one-way code. A routing service over that layer answers
*how do our crews get there*, *what is within ten minutes of this station*, *which depot is nearest each call*, from data
they already keep and edit here. OpenStreetMap routing over the world is the other half, and [ADR-323](ADR-323-an-optional-valhalla-adapter-behind-naserver.md)'s.

grapy already has network datasets and shortest-path solvers in Python ([ADR-226](ADR-226-grapy-holds-network-datasets.md),
[ADR-239](ADR-239-grapy-solves-fleet-routing-and-honours-turns.md)). They run in a fenced tool runner, one job at a
time, and a routing service answers a request in milliseconds; they **specify behaviour** here, they are not called.

Routing is the server's domain — build-vs-adopt Tier 1 names the query engine and cartographic logic, and a solver is
both — so the solver is written here, in .NET, with no library type in any signature (CLAUDE.md §4).

## 2. Alternatives considered

### Alternative A — pgRouting in the platform store's PostGIS

**Argument for.** A mature, SQL-callable Dijkstra/A*/driving-distance over a table, beside the data; no graph in the
server's memory; `pgr_drivingDistance` plus `ST_ConcaveHull` gives isochrones in two statements.

**Argument against.** It is an extension the baseline PostgreSQL does not have, so the baseline deployment
(`graticula → PostgreSQL/PostGIS`, CLAUDE.md §6) would lose the feature or gain a requirement; it serves a registered
layer only when that layer's database has it, which a registered Oracle, SQL Server, MySQL or GeoParquet layer never
does; and it is a finished routing engine adopted for what Tier 1 says we write. Every request would also rebuild its
graph from SQL (`pgr_dijkstra` takes an edge query each call), which is the cost a resident graph removes.

### Alternative B — call grapy's solvers

**Argument for.** They exist, are tested and already honour one-way and turns.

**Argument against.** They run fenced in a separate Python process per job (ADR-223), seconds of start-up for a request
that should take milliseconds, and their network is a grapy dataset rather than a published layer. Their algorithms are
textbook (Dijkstra, A*), so the cost of a second implementation is small and the reference behaviour is there to test
against.

### Alternative C — the OSRM/Valhalla adapter alone

**Argument for.** OpenStreetMap routing is better than most customers' centrelines for driving across a country.

**Argument against.** The owner chose both. It cannot route over the customer's own network — a campus, a utility's
service roads, a municipality's maintained streets with its own speeds — and it is a second process to operate.

### Alternative D (chosen) — a resident graph of our own, built from a published line layer, behind NAServer

## 3. Counterarguments to the preferred option

- **A graph in memory is memory.** One per published network service, held while the server runs. §4 measures it at
  100,000 segments; a national network of millions of segments is ADR-323's case, and §5.2 caps a network so one
  layer cannot take the process down.
- **Topology by shared endpoints is a simplification.** A layer digitised with streets crossing at grade without a
  vertex there will not connect; one with bridges and tunnels drawn as crossing lines will be right exactly because of
  it. ArcGIS's network datasets default to *end point* connectivity for the same reason. A snapping tolerance (§5.1)
  closes small gaps; it does not repair a layer.
- **No turns, no hierarchy, no restrictions, no time-dependent speeds.** ArcGIS's network datasets have all four. This
  one answers shortest paths under one cost and one-way rules, and refuses the parameters that ask for more (§5.6).
- **Service-area polygons are a buffer of the reached network, not ArcGIS's.** ArcGIS's *detailed* and *generalized*
  polygons come from its own algorithm, which is not documented. A buffer of the reached edges at the trim distance is
  what ArcGIS documents its **trimmed** polygons to be bounded by, and it can be checked by hand (§5.5); a client that
  compares areas with Esri's will see differences.
- **Directions are ours.** ArcGIS's directions are a styled language engine; ours say *turn left onto Atatürk
  Caddesi* from the street-name field and the angle between edges, in English or Turkish.
- **A registered layer edited outside this server is not noticed.** The rebuild follows the layer's own record of when
  it last changed through this server (migration 127); a table changed by another program changes nothing there, so
  the network is rebuilt on demand (§5.3).

## 4. Evidence

| Claim | Evidence | Source |
|---|---|---|
| The service resource | *Network Service*: `currentVersion`, `serviceDescription`, `routeLayers`, `serviceAreaLayers`, `closestFacilityLayers` | developers.arcgis.com/rest/services-reference/enterprise/network-service/ |
| The layer resource | *Network Layer*: `layerName`, `layerType` (`esriNAServerRouteLayer`, `esriNAServerServiceAreaLayer`, `esriNAServerClosestFacilityLayer`), `impedance`, `restrictUTurns`, `outputLineType`, `useHierarchy`, `ignoreInvalidLocations`, `restrictions`, `accumulateAttributeNames`, `networkDataset.networkAttributes` (`name`, `dataType`, `units`, `usageType` `esriNAUTCost`), `directionsLanguage`, `directionsLengthUnits`, `directionsTimeAttribute`, `defaultBreaks`, `travelDirection`, `outputPolygons`, `facilityCount`, `defaultCutoffValue` | developers.arcgis.com/rest/services-reference/enterprise/network-layer/ |
| Route `solve`: parameters and answer | *Route service with synchronous execution*: `stops` (`x,y; x,y` or a feature set), `barriers`, `polylineBarriers`, `polygonBarriers`, `impedanceAttributeName`, `accumulateAttributeNames`, `returnDirections`, `returnRoutes`, `returnStops`, `returnBarriers`, `outSR`, `findBestSequence`, `outputLines`, `directionsLanguage`, `directionsLengthUnits`, …; the answer's `routes` (`ObjectID`, `Name`, `FirstStopOID`, `LastStopOID`, `StopCount`, `Total_[Cost]`), `directions` (`routeId`, `routeName`, `summary` with `totalLength`, `totalTime`, `totalDriveTime`, `envelope`; features with `length`, `time`, `text`, `ETA`, `maneuverType`), `stops` (`ObjectID`, `Name`, `RouteName`, `Sequence`, `Status`, `SnapX`, `SnapY`, `DistanceToNetworkInMeters`, `Cumul_[Cost]`), `barriers`, `messages`; a failure answers only `error` | developers.arcgis.com/rest/services-reference/enterprise/route-sync-services |
| Service area `solveServiceArea` | *Service area with synchronous execution*: `facilities`, `defaultBreaks` (`5,10,15`), `travelDirection` (`esriNATravelDirectionFromFacility`, `esriNATravelDirectionToFacility`), `outputPolygons` (`esriNAOutputPolygonSimplified`, `…None`, `…Detailed`), `splitPolygonsAtBreaks`, `overlapPolygons`, `mergeSimilarPolygonRanges`, `trimOuterPolygons`, `trimPolygonDistance`, `outputLines`; the answer's `saPolygons` (`ObjectID`, `FacilityID`, `Name` as `Store1: 0.0 – 5.0`, `FromBreak`, `ToBreak`), `saPolylines`, `facilities`, `messages` | developers.arcgis.com/rest/services-reference/enterprise/service-area-sync/ |
| Closest facility `solveClosestFacility` | *Closest facility with synchronous execution*: `incidents`, `facilities`, `defaultTargetFacilityCount`, `travelDirection`, `defaultCutoff`, `returnCFRoutes`, `returnFacilities`, `returnIncidents`, …; the answer's `routes` (`ObjectID`, `FacilityID`, `FacilityRank`, `Name`, `IncidentID`, `Total_[Cost]`), `facilities`, `incidents` | developers.arcgis.com/rest/services-reference/enterprise/closest-facility-sync-services |
| Build and solve time at 100,000 segments | §5.2 and §5.4 — measured, recorded in condition 3 | `benchmarks/network-solver/` |
| A real ArcGIS client uses it | condition 6 | `tools/sdk-probe/` |

Pages not read whole: the three solve pages are 180–240 thousand characters each and were read in parts; no example
response for the route operation was found beyond its syntax block.

## 5. Decision

**A network analysis service is published by a member from a line layer they can read: its item names the layer and
how its fields map to cost, one-way and street name; the server builds a directed graph from the layer's rows, keeps it
in memory, and answers `NAServer` at `/rest/services/Network/{name}/NAServer` with three layers — `Route`,
`ServiceArea` and `ClosestFacility` — solved by Dijkstra and A* written here.**

### 5.1 How a network is built from a line layer

- **Every feature is an edge** between its first and last vertex; a multi-part line is one edge per part. Interior
  vertices are its shape, not junctions.
- **Junctions are shared endpoints**: endpoints within the service's **snapping tolerance** (default 1 m, 0 to 50 m)
  are one junction. Endpoints are snapped in a local equirectangular frame around the network's centre, in metres; a
  grid of the tolerance's size finds the neighbours.
- **Length is always a cost**, the geodesic length of the shape in metres (haversine per segment, the shape read in
  WGS 84 through the layer's own source, so any projection the layer is stored in works). It is offered as
  `Kilometers` and `Miles` (`esriNAUKilometers`, `esriNAUMiles`).
- **Time is a cost when mapped**: a *minutes* field (travel time of the whole edge), or a *speed* field in km/h or mph,
  or neither and a default speed (km/h) the publisher gives. Offered as `Minutes` (`esriNAUMinutes`), and as
  `TravelTime` with the same values (INFERRED a: the name ArcGIS's reference uses for its default time attribute). A
  row whose speed or minutes is empty, zero or negative takes the default speed; with no default the edge is not
  traversable by time and is counted in the build's report.
- **One-way from a field** with ArcGIS's StreetMap codes **`FT`** (from-to only — the digitised direction), **`TF`**
  (to-from only), **`N`** (closed) and **`B`** or empty (both ways), and OpenStreetMap's `yes`/`1`/`true` (= FT), `-1`
  (= TF) and `no`/`0`/`false` (= B), case-insensitive (INFERRED b — ArcGIS's network dataset one-way evaluator is
  configured per dataset; these are the values its StreetMap data and its documentation examples use). Anything else
  is both ways and counted in the build's report.
- **A street name from a field**, optional, for directions.
- **Left out**, and refused by name when a request asks for them (§5.6): restrictions, hierarchy, turns and U-turn
  policies, time-dependent costs, ~~polyline and polygon barriers~~ *(read since 2026-12-24 as restrictions, §5.6)*,
  time windows, curb approach.

### 5.2 Where it is kept and when it is built

- **In memory, one graph per service**, built on the first request after start or after a change, and kept. Concurrent
  first requests wait for one build. The graph is compact arrays (CSR adjacency of `int` and `double`), not objects per
  edge.
- **Rebuilt when the layer's rows changed**: each request reads the layer's catalogue entry, which the request path
  reads anyway, and compares `DataChangedAt` (migration 127) with the value the graph was built at; a newer value
  starts a rebuild, and requests keep being answered from the old graph until the new one is ready.
- **And on demand** — `POST /content/network-services/{name}/rebuild` — for a registered layer whose table another
  program changes (§3).
- **Amended 2026-12-10 (D-510 repaid): and when a registered table's own version moves.** `DataChangedAt` moves only on
  writes through this server, so a registered layer's graph also records its table's version, read before its rows —
  `RegisteredTableVersion`, the same check the locators use (ADR-326 §5.3): on PostGIS one catalogue read of the
  table's write counters, file node and statistics reset times, no scan. Each solve reads it, and a moved version starts
  a rebuild behind the graph that answers. It is late by up to ten seconds; a source with no version (a view, another
  provider) is still rebuilt on demand only. Tested by `ARegisteredTableEditedOutsideIsNoticedTests`: a street inserted by SQL into a
  registered table is taken by the next routes within the thirty seconds the test allows (about ten on the fixture);
  without the version the route is unchanged at thirty.
- **Capped at 2,000,000 edges** (INFERRED c): a layer with more is refused at publish and at build with the count. Read
  through the layer's own feature source in pages of the query maximum, so a registered layer of any provider works.

### 5.3 How a service is published

- Studio › Content › *New network analysis service* (and `POST /content/network-services`): a line layer the member
  can read, the fields for minutes or speed (and its unit), one-way and street name, the default speed and the snapping
  tolerance. It needs `content:publishFeatures` (INFERRED d — ArcGIS has no separate privilege for publishing a
  routing service from a layer; this is the privilege that publishes a service).
- **It is an item** — ~~of the new kind `network service` (migration 149)~~ **a document item of the kind
  `networkservice`, whose ArcGIS type is `Network Analysis Service` with the type keywords `Tool, Service, Network
  Analysis Service, ArcGIS Server`** (amended 2026-12-08, D-511 closed; the type and keywords are Esri's public item-type
  list, <https://developers.arcgis.com/rest/users-groups-and-items/items-and-item-types/>, which says a routing service
  is still this item type since Enterprise 11.0). Its content is its definition (name, layer, mapping) and its `url` the
  NAServer; `network_service` (migration 149) stays beside it as the index the NAServer finds it by name through, and
  holds the name unique. So Content, `/sharing/rest/search`, `content/items/{id}`, the user's content listing, the
  standard Share control (everyone, organization, groups) and the recycle bin have it as they have a stream service or
  a locator, with nothing of their own written for it. Its file is not replaced (409), as a stream service's is not.
  With the item's owner, sharing and groups; private to start, as every item here. **Who may solve is who may read the
  item.** Deleting the layer deletes the network service with it (a foreign key, then a trigger that deletes the item
  only when the layer is gone).
- Publishing builds the graph once and answers with what it found: edges, junctions, connected parts, rows skipped and
  why — so a layer that will not route is known before anyone asks it a question.

### 5.4 The REST surface

`/rest/services/Network/{name}/NAServer` — the service (`routeLayers: ["Route"]`, `serviceAreaLayers: ["ServiceArea"]`,
`closestFacilityLayers: ["ClosestFacility"]`, INFERRED e for the names) — and per layer its resource and its operation:
`Route/solve`, `ServiceArea/solveServiceArea`, `ClosestFacility/solveClosestFacility`, GET and POST, JSON and the
directory's HTML.

- **Locations** (`stops`, `facilities`, `incidents`, `barriers`): the simple `x,y; x,y` form in WGS 84, or a feature
  set with `features` and a `spatialReference`, with `Name` (and for stops `RouteName`, for barriers `BarrierType` and
  `Attr_[Cost]`) read from its attributes. A feature set given by `url` or `layer` is refused by name. Each location is
  placed on the nearest edge within 5,000 m (INFERRED f — ArcGIS's documented default search tolerance for locating);
  one farther is `Status` 1 (*not located*) and skipped, as `ignoreInvalidLocations=true` (the default) says, or the
  request is refused when it is `false`.
- **Point barriers**: `BarrierType` 0 (restriction, the default) blocks travel past the barrier's position on its
  edge; 2 (added cost) adds its `Attr_[impedance]` to every path through that position.
- **Route**: one route per `RouteName` (or one), stops in the order given; `findBestSequence=true` is refused.
  `Total_[Cost]` for every cost attribute; `returnDirections` (default true), `returnRoutes` (true), `returnStops`,
  `returnBarriers` (false); `outputLines` `TrueShape` (default), `Straight` or `None`; `startTime` sets the stops'
  arrive and depart times and the directions' `ETA`.
- **Service area**: `defaultBreaks` (layer default `5,10,15` in the impedance's units), `travelDirection` (from the
  facility by default), polygons per facility per break; `splitPolygonsAtBreaks` (default true) gives rings, false gives
  disks; `overlapPolygons` true (default) — polygons of different facilities may overlap, and `false` is refused;
  `mergeSimilarPolygonRanges=true` is refused; `outputPolygons` `Simplified` (default) and `Detailed` are the same
  polygons, `None` returns none; `outputLines` `TrueShape` returns the reached edges as `saPolylines`.
- **Closest facility**: for each incident, the `defaultTargetFacilityCount` (default 1) cheapest facilities within
  `defaultCutoff`, by `travelDirection` (to the facility by default), ranked as `FacilityRank`; `returnCFRoutes` (the
  reference's default false; the layer resource says so) returns their routes; one Dijkstra per incident (on the
  reversed graph from the facility's side), stopped when the count is settled or the cutoff passed — the many-to-many
  of §5.7.
- **`outSR`**: the answer's reference, through the server's projector; by default the reference the locations were
  sent in (INFERRED g).
- **Errors** are `{"error":{"code":400,"message":…,"details":[…]}}`, as the reference writes a failed request.

### 5.5 Service-area polygons

**A buffer of the reached network at the trim distance**: every edge, whole or the part of it reached within the
break, is stamped onto a grid in the local metric frame as all cells whose centre is within `trimPolygonDistance`
(default 100 m, the reference's documented default) of it; the grid's outline is traced into rings (outer clockwise,
holes counter-clockwise, as Esri JSON wants), and collinear vertices removed. The cell is a fifth of the distance, or
coarser when the grid would pass 4 million cells. **Checkable by hand**: a single straight street of length L reached
end to end gives a stadium of area `2·d·L + π·d²`; the unit test measures it within the grid's error. ArcGIS's
`trimOuterPolygons=false` (an untrimmed, generalised polygon) ~~is refused by name~~ **is answered with the trimmed polygon
and a warning in `messages`** (amended 2026-12-08, INFERRED l): the Maps SDK for JavaScript sends `trimOuterPolygon=false`
by default — the layer resource's spelling, without the *s* of the REST reference — and refusing it refused the SDK's
plainest `serviceArea.solve`. Both spellings are read. The layer resource says `trimOuterPolygon: true`.

### 5.6 What is refused, by name

A documented parameter whose value asks for something not done here answers 400 naming it: ~~`polylineBarriers`,
`polygonBarriers`~~ *(amended 2026-12-24, below)*, `findBestSequence=true`, `useTimeWindows=true`, `restrictionAttributeNames` other than empty or
`none`, `attributeParameterValues`, ~~`useHierarchy=true`~~, `restrictUTurns` other than `esriNFSBAllowBacktrack`,
`outputLines=esriNAOutputLineTrueShapeWithMeasure`, ~~`returnZ=true`~~, `returnTraversedEdges`/`Junctions`/`Turns=true`,
`directionsOutputType=esriDOTFeatureSets`, `locateSettings`, `overrides`, `returnEmptyResults=true`, `timeOfDayUsage`
and `timeOfDay` in a closest facility or service area (no time-dependent cost), ~~`trimOuterPolygons=false`~~,
`overlapPolygons=false` and `overlapLines=false` with more than one facility, `mergeSimilarPolygonRanges=true`, `excludeSourcesFromPolygons`, an `impedanceAttributeName` or
an `accumulateAttributeNames` entry the network does not have, and a `travelMode` whose `impedanceAttributeName` it
does not have or that names restrictions. A parameter sent with the value that means what this server does anyway
(`useHierarchy=false`, `returnZ=false`) is accepted.

**Amended 2026-12-24 — line and area barriers are read** (for the Experience Builder Directions widget's barrier
layers, [ADR-361](ADR-361-studio-runs-and-builds-web-experiences.md) §5.35 step 57). `polylineBarriers` (`paths`) and
`polygonBarriers` (`rings`), as feature sets, close every street a line crosses, and every street an area's edge
crosses or that has a vertex inside it — ArcGIS's restriction barrier (`BarrierType` 0, the default). Each crossing is
a point restriction on its edge (`RoadNetwork.Crossings`), so the solver needed no change. A scaled cost (`BarrierType`
1) is still refused by name, as is either parameter at a route service backed by the routing engine, whose endpoints
read only point barriers. The conformance test that asserted both refusals now asserts that an area over a street and
a line across it each send the route round, that a line meeting no street closes nothing, and that `BarrierType` 1 is
refused.

**Amended 2026-12-08, after the real clients of condition 6 were run.** Four refusals came out, because each refused a
value a client sends by default and asks for nothing this server does differently: `returnZ=true` (the Maps SDK's
default; the network has no z, so the answer is 2-D, as ArcGIS answers on a network without z), `useHierarchy=true` (the
ArcGIS API for Python's default; a network without a hierarchy is solved exactly either way — INFERRED m),
`overlapPolygons=false` and `overlapLines=false` with one facility (the SDK's default; one facility's answer is the same
either way), and `trimOuterPolygons=false` (§5.5). A refusal that stops the commonest call of a real client is a defect
in the refusal, not in the client.

### 5.7 The solver

- **Dijkstra** with a binary heap (`PriorityQueue<int,double>`), lazy deletion, over the CSR graph, from a located
  position (the two ends of its edge seeded with the partial costs, honouring one-way) to the set of targets, stopping
  when all are settled or the cutoff passed. **A\*** for a single pair under a distance cost, with the straight-line
  distance as the heuristic; under time, the heuristic is the distance over the network's fastest speed, which keeps it
  admissible.
- **Reversed search** on the transposed adjacency for *to facility* service areas and *from facility* closest
  facility, so each is one search per facility or incident rather than one per pair.
- **Directions** are built from the path's edges: consecutive edges with the same street name are one manoeuvre; the
  turn between them is named from the bearing change (straight under 20°, bear 20–45°, turn 45–135°, sharp past 135°,
  U-turn at 175°), with `maneuverType` from the reference's `esriDMT…` vocabulary; the first is *Start at …*, then
  *Go north on …*, the last *Finish at …*. English by default; `directionsLanguage=tr` in Turkish. `compressedGeometry`
  is not written (INFERRED h — its encoding is not in the REST reference); each direction feature carries its length
  and time.

### 5.8 Organisation settings

`portals/self` `helperServices.route`, `closestFacility` and `serviceArea` each name `{url}` of the chosen network
service's layer when an organisation's administrator has chosen one (*Studio › Organization › Settings*, the same
`admin:manageServer` setting store as the geometry service, key `network_service`; drawn on *System › Utility services*
beside the geometry service's card, where that setting already lives — INFERRED n), and only to a caller who may read
it — the rule the geocoder entry follows (ADR-258 §5.8). Added beside the other entries; none is replaced.

### 5.9 INFERRED — for the owner to confirm

- (a) `TravelTime` offered beside `Minutes`, with the same values.
- (b) The one-way codes of §5.1.
- (c) The cap of 2,000,000 edges per network.
- (d) Publishing takes `content:publishFeatures`.
- (e) The layer names `Route`, `ServiceArea`, `ClosestFacility` (ArcGIS's sample uses `Route`, `Service Area`,
  `Closest Facility`; names without spaces are used so the URL needs no escaping).
- (f) A 5,000 m search tolerance for placing a location on the network.
- (g) `outSR` defaults to the reference the locations were sent in.
- (h) No `compressedGeometry` in directions.
- (i) The default break of `5,10,15` and the default speed field unit km/h; the layer default impedance is `Minutes`
  when time is mapped, `Kilometers` otherwise.
- (j) Directions' wording and the bearing thresholds of §5.7.
- (k) A closest facility's `routes` records are always returned — one per incident and facility found, with
  `FacilityRank` and `Total_…` — and carry a geometry only when `returnCFRoutes` is true.
- (l) `trimOuterPolygons=false` (or the SDK's `trimOuterPolygon=false`) answered with the trimmed polygon and a warning
  message rather than refused (§5.5).
- (m) `useHierarchy=true` accepted on a network without a hierarchy, and `returnZ=true` answered in 2-D (§5.6).
- (n) The routing-service card on *System › Utility services*, beside the geometry service, rather than a new
  *Organization › Settings* page. ~~The network services are listed with Rebuild and Delete under the New item form, not
  in Content (D-511).~~ **Amended 2026-12-08 after the design review rejected the screens: a network service is an item
  in Content** — listed and filtered by type in My content, found by the portal's search, opened on the item page every
  document has (its service URL with Copy, its line layer, its mapping, its network's counts and when it was built, and
  Rebuild), shared with the standard Share control and deleted through the recycle bin. The New item form still lists
  the published ones, in every state it can draw, as a convenience pointing at their items; the card points a private
  choice at its item's Share. The Studio label *Network analysis service* rather than ArcGIS Enterprise 11's *routing
  service* stays INFERRED.
- (o) **The routing choice is the system's, not an organisation's** — `/admin/settings/network-service` is in
  `TenantRouting.SystemOnly` beside the geometry service, because it is kept as a server setting and the card is on
  *System*. Added 2026-12-08 when CI's route-classification test found the route unclassified. On a multi-tenant
  server this means one routing service for every organisation; per-organisation routing, as the locators' order is,
  would be a change of storage, not of a list.

**Confirmed by the owner 2026-12-08**, as a whole, in answer to a question that named the routing choice kept as one setting for the whole server, the one-way codes and the 2M-edge ceiling among the band's choices: *"Onaylıyorum"*. The items marked `INFERRED` above stand as decided; the marking is kept as the record of how each was reached.

## Conditions

1. **The graph.** Unit tests: shared endpoints and the snapping tolerance join and keep apart as specified; one-way
   codes; a multi-part line; a row with no usable speed; the build's report. **DISCHARGED 2026-12-08** —
   `tests/Graticula.Core.Tests/Network/RoadNetworkTests.cs`, part of the 45 tests of `Graticula.Core.Tests.Network`, all
   passing.
2. **The solver.** Unit tests: a hand-computed shortest path on a small grid with one-way streets under both costs;
   A* agrees with Dijkstra on random pairs; a point barrier blocks and an added-cost barrier adds; a location on the
   middle of an edge; closest facility ranks and the cutoff; service-area reach on a hand-checkable network; the
   stadium area of §5.5 within the grid's error; directions on a hand-built turn. **DISCHARGED 2026-12-08** —
   `NetworkSolverTests.cs` and `ServiceAreaPolygonsTests.cs`, with a stop on a junction added after the fixture showed
   a turn announced onto a street of no length (commit "A stop on a junction no longer announces…").
3. **Measured at 100,000 segments.** Build time, memory and solve time (route across the network, a 10-minute service
   area, closest of 10 facilities for 100 incidents), recorded in `benchmarks/network-solver/RESULTS.md`. **DISCHARGED
   2026-12-08** — 99,904 edges built in 283 ms in 30.9 MB; a route under time cost median 5.1 ms (A\*), p95 22.4 ms; a
   service area's reach 9 ms and its polygons 247 ms; 100 incidents × 10 facilities 117 ms.
4. **Publish, rebuild, refuse.** Conformance tests against a fixture: publish from a hosted line layer; the service and
   layer resources; each of the three operations' answers; an edit to the layer changes the next answer; each refusal
   of §5.6 is by name; an unshared service is 404 to a stranger. **DISCHARGED 2026-12-08** —
   `tests/Graticula.Conformance.Tests/ANetworkIsSolvedOverALineLayerTests.cs` against the local fixture: a 12-block grid
   whose every length is a sum of two hand-computed steps; one-way, a point barrier, two service-area breaks checked by
   point-in-polygon, closest of two ranked; the one-way row edited to two-way changes the next route; sixteen refusals
   each by name; an anonymous caller is not answered. The stranger is anonymous, not a signed-in member of another
   group.
5. **The portal names it.** `helperServices.route`, `closestFacility` and `serviceArea` appear when an administrator
   chose a service and only to a caller who may read it; the other entries stay. A conformance test. **DISCHARGED
   2026-12-08** — the same conformance test chooses the service, finds the three URLs beside `printTask`, clears the
   choice and finds them gone; an anonymous `portals/self` did not list a private service (probe).
6. **A real ArcGIS client uses it.** The Maps SDK for JavaScript's `route.solve`, `serviceArea.solve` and
   `closestFacility.solve` in a headless browser against a fixture, and `arcgis.network` from the ArcGIS API for Python
   if it reaches this portal. **DISCHARGED 2026-12-08** — `tools/sdk-probe/network.html` (Maps SDK 4.30, headless
   Chrome) took the three URLs from `portal.helperServices` alone and solved all three: the route 0.3929 km with Turkish
   directions, two service-area polygons, the closest facility ranked 1. `tools/sdk-probe/network-arcgis-python.py`
   (`arcgis.network`, password sign-in) did the same. **Both first failed** on refusals of their default values, which
   is §5.6's amendment.
7. **Studio publishes it**: Content › New network analysis service, the field mapping, the build's report, and the
   organisation's choice of route service; phone and desktop, keyboard focus kept across re-renders, status
   paragraphs live. **DISCHARGED 2026-12-08** — `network-studio.js`: New item › Network analysis service (layer,
   guessed field mapping, the build's report sentence, the published list with Rebuild and Delete) and the Routing
   service card on System › Utility services; rendered at 390 px and 1280 px with no horizontal overflow and no page
   error, focus kept on the layer select across the field redraw; `tests/studio-js/network-studio.test.js`, 6 tests. **The design review of the same day rejected these screens** (no item to find, open or share; focus dropping to the
   page after Publish and Save; API wording in refusals); repaired the same day — the service is an item in Content
   (D-511 repaid), Publish and Save keep their focus and put it on the control a refusal is about, a layer with no lines
   is said when picked, refusals are Studio's words; 13 tests. **A second review rejected them again**: Studio search did not read documents, Share and Delete
   spoke of downloading a document, the recycle bin said *Document*, and the routing card went stale. Repaired the same
   day for every definition document (network, stream, locator): search and Content's filter read documents and their
   file names, Share and Delete say *who can use this network analysis service* and the bin records the item's own type,
   the card reads the services again after a save and when the page is looked at again, and deleting the chosen
   service warns and leaves the card saying it waits in the recycle bin.

## 6. Consequences

**Positive.** A customer's own street layer becomes a routing service ArcGIS clients use, with no new process and no
extension; the graph follows edits made through this server.

**Negative.** Memory per network; an answer that differs from Esri's on the same data (no hierarchy, no turns, our
polygons and wording); ~~a registered table changed elsewhere needs a rebuild by hand~~ a registered table changed
elsewhere is noticed within about ten seconds where its source has a version (PostGIS), and needs a rebuild by hand
where it has none (§5.2, D-510); one more service kind in the
directory, the portal and Studio.

**State.** In the catalogue: one `item` row and one `document` row of kind `networkservice` (the definition), and one
`network_service` row (the name, the layer, the field mapping, the tolerance), shared by every node. At runtime: each node builds and holds its own graph in memory
(node-local, rebuilt on start and when the layer's `DataChangedAt` moves), so two nodes answer from the same layer state
within one request of each other.

**Ports created.** None — no Tier 2 library is adopted. The solver is in `Graticula.Core` (`Graticula.Network`), with
our own types; [ADR-323](ADR-323-an-optional-valhalla-adapter-behind-naserver.md) puts an external router behind the same
surface through a port of its own.

## 7. Assumptions this decision rests on

| ID | Assumption | Status |
|---|---|---|
| — | A customer's centreline layer connects at shared endpoints within a metre or so | Unvalidated: the build's report says how many parts a layer falls into, so a layer that does not is visible at publish |

## 8. Dependencies

**Depends on**: ADR-056 (the item), ADR-258 (the portal entry's rule), migration 127 (`DataChangedAt`), ADR-226 and
ADR-239 (grapy's behaviour as a reference).

**Depended on by**: [ADR-323](ADR-323-an-optional-valhalla-adapter-behind-naserver.md).

## 9. Revisit triggers

- A customer's network over 2,000,000 edges, or memory per network measured above 500 MB.
- A request for turns, hierarchy, restrictions or time-dependent costs from a user, not a comparison table.
- An ArcGIS client that fails on the missing `compressedGeometry`.

## 10. Dissent

The recommendation put to the owner was the solver alone, with the external router deferred; the owner chose both.
Recorded, not argued further.
