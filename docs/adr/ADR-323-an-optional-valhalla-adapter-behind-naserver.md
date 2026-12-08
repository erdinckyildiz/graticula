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
records). The resident solver of ADR-322 is one implementation; `ValhallaRouteEngine` (`Graticula.Host/Routing`) is the
other. Every failure of the engine is `RouteEngineUnavailableException`, answered 503 with a sentence that never repeats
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
  the routes of the chosen pairs, when `returnCFRoutes=true`, by `/route`.
- **Point barriers** → Valhalla's `exclude_locations` for `BarrierType` 0; added-cost barriers refused.
- Everything ADR-322 §5.6 refuses is refused here too.

### 5.4 Where it appears

In the directory under `Utilities`, and choosable as the organisation's route service (ADR-322 §5.8) by the same
setting.

### 5.5 INFERRED — for the owner to confirm

- (a) `splitPolygonsAtBreaks=true` refused behind Valhalla.
- (b) Valhalla over OSRM, for the isochrone.
- (c) The default costing `auto`.

## 6. Consequences

**Positive.** OpenStreetMap routing over a country for an operator who runs Valhalla, behind the same surface clients
already use.

**Negative.** A second engine to operate; answers that differ from ADR-322's on the same streets.

**State.** None in the catalogue — configuration only. At runtime nothing beyond an HTTP client; the routing data is
Valhalla's, in its own process.

**Ports created.** `IRouteEngine` (§5.1).

## Conditions

1. **The adapter's mapping** is tested against a stub Valhalla answering hand-written JSON in the documented shape:
   route, isochrone, matrix, an engine down (503), an answer over the bound.
2. **Off unless configured**: no route, no directory entry, no portal entry without the key; a bad key refuses start.
3. **Measured against a real Valhalla** over a city's OSM extract: a route, a 10-minute service area and a closest
   facility through this server, with timings.
4. **A real ArcGIS client** solves a route through it (the Maps SDK's `route.solve`).
