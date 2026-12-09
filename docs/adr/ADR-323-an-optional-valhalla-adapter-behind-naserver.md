# ADR-323 — An optional Valhalla adapter behind NAServer

| | |
|---|---|
| **Status** | `ACCEPTED WITH CONDITIONS` |
| **Confidence** | `LOW` until condition 3 is measured — the choice of engine rests on its public API documentation; the mapping is this ADR's |
| **Decided** | 2026-12-08, by owner decision. Asked how band 2's network analysis should be met, the owner answered *"İkisi de"* — **both**: our own solver over a line layer ([ADR-322](ADR-322-a-network-analysis-service-over-a-line-layer.md)) first, **then an optional adapter onto an OSRM or Valhalla router the operator runs over OpenStreetMap, behind the same NAServer surface, the way ADR-258 put Photon behind GeocodeServer**. **That there is an optional adapter, off unless configured, is the owner's. That it is Valhalla rather than OSRM, and every point marked INFERRED (§5.5), is this ADR's.** |
| **Supersedes** | — |
| **Superseded by** | — |

---

## 1. Context

[ADR-322](ADR-322-a-network-analysis-service-over-a-line-layer.md) routes over a customer's own line layer. A customer
with no street layer of their own, or who wants to route across a country, wants OpenStreetMap — and an OSM street
network of a country is millions of edges, past ADR-322's cap and its memory. Engines built for that exist and are run
as separate programs: OSRM (BSD-2) and Valhalla (MIT). [ADR-258](ADR-258-an-optional-photon-adapter-behind-geocodeserver.md)
set the pattern: an engine the operator runs, configuration keys, absent unless configured, a port of ours, and every
failure of the engine one exception answered as 503.

## 2. Alternatives considered

### Alternative A — OSRM

**Argument for.** The fastest of the two by far (contraction hierarchies), small memory when serving, a simple HTTP API:
`/route/v1/{profile}/{lon,lat;lon,lat}` with `steps=true` for turn-by-turn, `/table/v1/` for many-to-many durations
and distances. Images on Docker Hub; a city extract prepares in a minute.

**Argument against.** **No isochrone.** OSRM has no service-area operation, so `solveServiceArea` would have to be
approximated from a table of samples or not offered; one of the three NAServer layers would be missing behind it. A
profile is fixed at preparation time (one car profile per prepared dataset).

### Alternative B (chosen) — Valhalla

**Argument for.** All three answers natively: `/route` (with maneuvers and street names — directions), `/isochrone`
(polygons by time or distance, several contours per location — service areas), `/sources_to_targets` (a matrix —
closest facility); costing chosen per request (`auto`, `pedestrian`, `bicycle`, `truck`), so one prepared dataset
serves several travel modes. One process; tiles built from an OSM extract by its own tools.

**Argument against.** Slower than OSRM per route (bidirectional A* on tiles rather than contraction hierarchies),
heavier to build, and its isochrones are its own generalised polygons — a service area through Valhalla is not
ADR-322's buffer, nor ArcGIS's. Its route shape is an encoded polyline at six decimals, decoded here.

### Alternative C — no adapter

The owner chose both.

## 3. Counterarguments to the preferred option

- **A second engine is a second thing to operate**, and it is the operator's choice — off by default.
- **Two engines behind one surface answer the same question differently.** A service names its engine in its
  description; a client that compares an ADR-322 service with a Valhalla one on the same streets will see different
  routes.
- **A public routing service is a public proxy onto the operator's Valhalla.** Sharing is configured (§5.2) and the
  default is the organisation's, as ADR-258's.

## 4. Evidence

| Claim | Evidence | Source |
|---|---|---|
| Valhalla's route request and answer | `POST /route` with `locations` (`lat`, `lon`), `costing`, `directions_options` (`units`, `language`); the answer's `trip.legs[].shape` (polyline6), `maneuvers[]` (`instruction`, `length`, `time`, `type`, `street_names`, `begin_shape_index`, `end_shape_index`), `trip.summary` (`length`, `time`) | valhalla.github.io/valhalla/api/turn-by-turn/api-reference/ |
| Isochrones | `POST /isochrone` with `locations`, `costing`, `contours` (`time` in minutes or `distance` in km), `polygons=true`, `reverse`; the answer a GeoJSON FeatureCollection of polygons with `contour` | valhalla.github.io/valhalla/api/isochrone/api-reference/ |
| Matrix | `POST /sources_to_targets` with `sources`, `targets`, `costing`; the answer's `sources_to_targets[][]` with `distance`, `time` | valhalla.github.io/valhalla/api/matrix/api-reference/ |
| A live Valhalla answers through this server | condition 3 | — |

## 5. Decision

**An optional `NAServer` at `/rest/services/Utilities/Routing/NAServer`, with the same three layers as ADR-322's, answered
by a Valhalla the operator runs, through a port of ours; absent unless `Graticula:Routing:ValhallaUrl` is set.**

### 5.1 The port

ADR-322's three operations are answered through `IRouteEngine` (`Graticula.Core`, namespace `Graticula.Network`):
route between ordered positions, isochrones around positions for breaks, and a cost matrix from sources to targets —
each in our own types (positions in WGS 84, costs in minutes and metres, shapes as coordinate lists, maneuvers as our
records). ~~The resident solver of ADR-322 is one implementation; `ValhallaRouteEngine` (`Graticula.Host/Routing`) is the
other.~~ **Amended 2026-12-08: `ValhallaRouteEngine` (`Graticula.Host/Routing`) is the only implementation.** ADR-322's
resident solver answers its own NAServer directly, because its answers carry what the port deliberately does not —
the located position on an edge, barriers' added costs — and wrapping it would have meant widening the port to the
resident solver's shape or narrowing the resident answers to the port's. The two NAServers share the parameter reader
(`NaParameters`), the refusals of ADR-322 §5.6, the reading of breaks and the answer shapes, not a solver interface
(INFERRED d). Every failure of the engine is `RouteEngineUnavailableException`, answered 503 with a sentence that never repeats
Valhalla's body; at most 2 MB of an answer is read; redirects are not followed.

### 5.2 Configuration

| Key | Default | Meaning |
|---|---|---|
| `Graticula:Routing:ValhallaUrl` | unset — **no service** | Valhalla's address, absolute `http`/`https`, no query |
| `Graticula:Routing:Costing` | `auto` | The costing model asked for: `auto`, `truck`, `bicycle`, `pedestrian` |
| `Graticula:Routing:TimeoutSeconds` | 10 | One request's deadline, above 0 and at most 120 |
| `Graticula:Routing:Sharing` | `organization` | `public`, `allorganizations`, `organization` or `private` |

A bad value refuses to start with the key named (D-171). It is one more named exception in `tools/registers-check.py`'s
outbound-connection check, with ADR-258's reason.

### 5.3 What it maps

- **Route** → `/route` per `RouteName`, stops in order; `Total_Minutes`, `Total_Kilometers`, `Total_Miles` from the
  trip summary; directions from Valhalla's maneuvers (its `instruction` text, in `directionsLanguage` when Valhalla has
  it); the shape decoded from polyline6.
- **Service area** → `/isochrone` with `contours` as the breaks (minutes for `Minutes`/`TravelTime`, kilometres for
  `Kilometers`, miles converted), `reverse=true` for *to facility*. Valhalla returns disks; `splitPolygonsAtBreaks`
  defaults to false behind this adapter and `true` is refused by name (INFERRED a — differencing polygons needs a
  geometry engine the adapter does not have); `outputLines` other than `None` is refused.
- **Closest facility** → `/sources_to_targets` from incidents to facilities (or the reverse), ranked and cut off here;
  the routes of the chosen pairs, when `returnCFRoutes=true`, ~~by `/route`~~ *(amended 2026-12-09, D-512)* by one more
  `/sources_to_targets` per facility kept — that facility and the incidents that chose it — asked with the matrix
  reference's `shape_format`; a pair the engine draws no shape for (a release without it) is still drawn by `/route`.
- **Point barriers** → Valhalla's `exclude_locations` for `BarrierType` 0; added-cost barriers refused.
- Everything ADR-322 §5.6 refuses is refused here too.

### 5.4 Where it appears

In the directory under `Utilities`, and choosable as the organisation's route service (ADR-322 §5.8) by the same
setting.

### 5.5 INFERRED — for the owner to confirm

- (a) `splitPolygonsAtBreaks=true` refused behind Valhalla.
- (b) Valhalla over OSRM, for the isochrone.
- (c) The default costing `auto`.
- (d) The resident solver not behind `IRouteEngine` (§5.1, amended).
- (e) A break Valhalla answers with no ring (too short to reach a road) is left out of `saPolygons` rather than drawn
  as an empty polygon.
- (f) The Valhalla service is chosen as the organisation's route service by the setting value `Utilities/Routing`,
  offered in the same Studio card as the network services when configured and readable by the caller.

**Confirmed by the owner 2026-12-08**, as a whole, in answer to a question that named Valhalla over OSRM, chosen because it answers isochrones for service areas among the band's choices: *"Onaylıyorum"*. The items marked `INFERRED` above stand as decided; the marking is kept as the record of how each was reached.

## 6. Consequences

**Positive.** OpenStreetMap routing over a country for an operator who runs Valhalla, behind the same surface clients
already use.

**Negative.** A second engine to operate; answers that differ from ADR-322's on the same streets.

**State.** None in the catalogue — configuration only. At runtime nothing beyond an HTTP client; the routing data is
Valhalla's, in its own process.

**Ports created.** `IRouteEngine` (§5.1).

## Conditions

1. **The adapter's mapping** is tested against a stub Valhalla answering hand-written JSON in the documented shape:
   route, isochrone, matrix, an engine down (503), an answer over the bound. **DISCHARGED 2026-12-08** —
   `tests/Graticula.Host.Tests/ValhallaRouteEngineTests.cs`, 22 passing: polyline6 decoding, manoeuvre types, the
   route asked and read back (exclusions, language, `shortest` for a distance impedance), isochrones in the breaks'
   order in both metrics, the matrix with an unreached cell, Valhalla's no-path code as *no solution*, a 500 and a
   refused connection as unavailable without Valhalla's body in the message, a 2 MB+ answer not read, and the settings'
   refusals by key. The 503 itself was seen on the fixture pointed at a closed port: *"The routing engine did not
   answer route within 10 s or could not be reached."*
2. **Off unless configured**: no route, no directory entry, no portal entry without the key; a bad key refuses start.
   **DISCHARGED 2026-12-08** — on the fixture without the key: the service and `Route/solve` 404, `Utilities` lists no
   `Routing`, `helperServices.route` absent although the organisation's setting still named `Utilities/Routing`, and
   the Studio list offers no Valhalla. A bad key: the settings' tests above, read at start as the geocoder's are.
3. **Measured against a real Valhalla** over a city's OSM extract: a route, a 10-minute service area and a closest
   facility through this server, with timings. **DISCHARGED 2026-12-08** — Valhalla 3.9.3
   (`ghcr.io/valhalla/valhalla-scripted`, arm64) in container `g4-net-valhalla` on the VPS over Monaco's Geofabrik
   extract, on a loopback port reached by an SSH tunnel, removed afterwards with its image and folder. Through this
   server, ten runs each, the tunnel's round trips included: a route Palace–Casino 1.426 km, 2.99 min, median 74 ms with
   Turkish instructions written by Valhalla; a 10-minute service area, median 76 ms; closest of 3 facilities for 5
   incidents with routes, median 403 ms. A point barrier on the route lengthened it from 1.426 to 3.431 km; a stop in
   Paris answered *No solution found*. Monaco is a city-state's extract, not a large city's: the timings say the
   adapter adds little, not how Valhalla scales.
4. **A real ArcGIS client** solves a route through it (the Maps SDK's `route.solve`). **DISCHARGED 2026-12-08** —
   `tools/sdk-probe/network.html` with the organisation's setting on `Utilities/Routing`: the Maps SDK 4.30 took the
   URLs from `helperServices` and solved the route (1.818 km, eight Turkish instructions), a service area and a closest
   facility; `arcgis.network` did the same. The SDK first failed parsing directions without a summary `envelope`, and
   the Python client's `[0.2, 0.4]` breaks were refused; both repaired before this was written.
