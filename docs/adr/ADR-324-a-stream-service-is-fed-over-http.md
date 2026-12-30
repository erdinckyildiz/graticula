# ADR-324 — A stream service is fed over HTTP and pushed over WebSockets

| | |
|---|---|
| **Status** | `ACCEPTED WITH CONDITIONS` |
| **Confidence** | `MEDIUM` — the service document, the subscribe parameters, the filter messages and the close codes are Esri's public reference (§4); the message a subscriber receives is not in any page that could be read, and is taken from what the Maps SDK's `StreamLayer` draws (condition 3). The ingest door, its privilege and its limits are this ADR's, marked INFERRED |
| **Decided** | 2026-12-08, by owner decision. Asked how band 2's stream service should be met, the owner answered *"StreamServer, HTTP ile beslenir"* — a StreamServer, fed over HTTP. **That it is a StreamServer in ArcGIS's form, created here and fed by an HTTP POST, in one process with no broker, is the owner's. The item shape, the ingest door's address, body, privilege and limits, the queue bound and what it drops, the relay between nodes, and every point marked INFERRED (§5.11), are this ADR's.** |
| **Supersedes** | — |
| **Superseded by** | [ADR-381](ADR-381-a-stream-reads-feeds-and-applies-its-owners-rules.md) in part: §5.5's refusal of functions and arithmetic, and §5.10's *GeoEvent's processing* |

---

## 1. Context

The [Enterprise 12.2 comparison](../research/enterprise-12-2-gap.md) lists *"Stream service — L — a decision"* in
band 2's fourth group. In ArcGIS a stream service is what ArcGIS GeoEvent Server (or ArcGIS Velocity) publishes: a
`…/StreamServer` resource whose document names a schema and one or more WebSocket addresses, and to which clients
subscribe and receive observations as they happen — vehicles, sensors, aircraft. The Maps SDK for JavaScript draws one
with `StreamLayer`; Map Viewer adds one as a layer; the item type is *Stream Service*.

Graticula has nothing that pushes. Every face answers a request; a client that wants to see a vehicle move polls a
feature layer. GeoEvent Server is a product of its own (band 3 lists *GeoEvent* as not applicable), and the owner did
not ask for one: the decision is a stream service **fed over HTTP** — whoever has the observations POSTs them, and the
server pushes them to whoever subscribed.

[CLAUDE.md](../../CLAUDE.md) §6 puts Kafka, Redis and every broker on the challenge list, and the owner's decision
repeats it (*one process; no broker*). [ADR-012](ADR-012-clustering.md) makes a site of several nodes behind one
store; a POST that reaches node A must reach a subscriber connected to node B.

## 2. Alternatives considered

### Alternative A — a stream service as a feature layer that clients poll

**Argument for.** Nothing new on the wire: a hosted layer with a track field, and the Maps SDK's `FeatureLayer` with a
`refreshInterval`. Multi-node is free, because the store is the bus.

**Argument against.** It is not a stream service. `StreamLayer` refuses a FeatureServer; Map Viewer does not offer it
as one; the latency is the refresh interval, and every client's poll is a query on the store whether anything moved or
not. The owner chose *StreamServer*.

### Alternative B — a broker (Redis pub/sub, NATS, Kafka) between ingest and subscribers

**Argument for.** Built for fan-out across processes; ordering, backpressure and replay are its problems, not ours.

**Argument against.** §6: a second thing to run, back up, secure and monitor, for a scale target of 100–1,000 services
whose observation rates a PostgreSQL `NOTIFY` carries (§4, measured). The owner's decision excludes it by name.

### Alternative C — a separate stream process beside the server

**Argument for.** A slow subscriber or a flood of POSTs cannot touch the request path of the map services.

**Argument against.** One more process to deploy, and the sharing, tokens and items it needs are this process's. The
per-subscriber bound (§5.5) and the ingest limits (§5.4) are what keep a slow client and a flood from costing the rest,
and both are measurable in one process.

### Alternative D (chosen) — an item served as a StreamServer, POSTed to over HTTP, pushed over ASP.NET Core WebSockets, relayed between nodes by the `NOTIFY` the site already listens to

Argued in §5.

## 3. Counterarguments to the preferred option

- **`NOTIFY` is not a message bus.** A payload is at most 8,000 bytes, a notification that arrives while a listener is
  reconnecting is lost, and every node hears every stream's observations whether anyone there subscribed or not. *All
  three are true and accepted:* a stream is a live view, not a record — a lost observation is replaced by the next one
  from the same track, which is what a GeoEvent stream service does when a subscriber reconnects too. The size bound is
  turned into a per-feature limit at the door (§5.4), stated rather than discovered. Hearing everything costs a parse
  per observation per node, which §4 measures.
- **A WebSocket in the map server's process holds a connection for hours.** Kestrel handles that well, but the
  middleware here was written for requests: the request deadline would cut a socket at its limit, and the store gate
  would hold a store permit for the life of a socket under `/rest/services`. The subscriber's address is therefore
  under `/ws/services`, as Esri's is (§4), which the store gate does not cover, and the deadline does not apply to a
  WebSocket request (§5.5).
- **Without GeoEvent there is no processing.** No geofences, no joins to related features, no incident detection.
  *True:* this is a pipe with a schema, and `relatedFeatures` is not offered. Processing is GeoEvent's or Velocity's
  product; a customer who needs it runs it and POSTs here.

## 4. Evidence

| Claim | Evidence | Source |
|---|---|---|
| The service document: `currentVersion`, `description`, `objectIdField`, `timeInfo` with `trackIdField`, `startTimeField`, `endTimeField`; `geometryType`, `geometryField`, `spatialReference`, `drawingInfo`, `fields` (`name`, `type`, `alias`, `nullable`), optional `keepLatestArchive` (`featuresUrl`, `updateInterval`, `maximumFeatureAge`, `datastore`) and `relatedFeatures`; `streamUrls` as objects with `transport`, `token` and `urls`; `capabilities` as the string `"broadcast,subscribe"` | Esri, *Stream Service*, REST reference, read 2026-12-08 | [stream-service](https://developers.arcgis.com/rest/services-reference/enterprise/stream-service/) |
| A WebSocket address is `ws(s)://host:port/arcgis/ws/services/<name>/StreamServer`, and a secured service's entry carries a token that expires after five minutes | same page | same |
| `subscribe` is `<ws url>/subscribe`; its query parameters are `token`, `outSR` (fixed for the connection), `geometry` (an envelope, as four numbers or as JSON), `geometryType` (ignored, an envelope assumed), `spatialRel` (intersects the only one honoured), `where`, `outFields` | Esri, *Subscribe*, read 2026-12-08 | [subscribe](https://developers.arcgis.com/rest/services-reference/enterprise/subscribe/) |
| A filter is changed on an open socket with `{"filter":{"geometry":…,"where":…,"outFields":…}}`: a part left out stays, a part set to `null` is cleared, `{"filter":null}` clears all; the server answers `{"filter":{…},"error":null}` or `error` as an array of messages, e.g. *The field "X" does not exist in this Stream Service's schema.* | same page | same |
| The where grammar: `AND OR NOT = != < <= > >= IS NULL IS NOT NULL IN LIKE`, parentheses, field-to-literal and field-to-field comparisons, case-sensitive single-quoted strings, a bare boolean field | same page | same |
| Close codes: 1001 service deleted or stopped; 4400 bad parameter, named in the close message; 4401 secured and no token; 4403 token not authorised; 4404 no such service | same page | same |
| `broadcast` is a page at `…/StreamServer/broadcast` where an administrator pastes or uploads JSON to send over the service, in the service's spatial reference, with `token` its only parameter; the page does not define a body | Esri, *Broadcast*, read 2026-12-08 | [broadcast](https://developers.arcgis.com/rest/services-reference/enterprise/broadcast/) |
| The item type is *Stream Service*, type keywords *Data, Service, Stream Service, ArcGIS Server*, the service's address in the item's `url` | Esri, *Items and item types*, read 2026-12-08 | [items-and-item-types](https://developers.arcgis.com/rest/users-groups-and-items/items-and-item-types/) |
| `StreamLayer` needs `timeInfo.trackIdField` naming a field in `fields`; `definitionExpression` and `geometryDefinition` are its filters for a service and are sent to the service; `purgeOptions` (`displayCount`, `maxObservations`) bound what it keeps | Maps SDK reference, `StreamLayer`, read 2026-12-08 | [StreamLayer](https://developers.arcgis.com/javascript/latest/references/core/layers/StreamLayer/) |
| **Not found in a public page:** the JSON of one message a subscriber receives. The Maps SDK reference says a client-side layer is given *Esri Feature JSON* objects; the shape on the wire from a service is therefore taken from what `StreamLayer` draws when it is given one feature per text frame (condition 3) | — | INFERRED until condition 3 |
| **Not found in a public page:** a REST operation that creates a stream service. GeoEvent Manager and Velocity each create theirs in their own application | searched 2026-12-08 | §5.2 |

**Measured and observed on 2026-12-08**, against this branch's fixture:

| What | Result | How |
|---|---|---|
| The Maps SDK for JavaScript 4.34 `StreamLayer` draws what is POSTed | 12 tracks POSTed, **12 drawn** within about half a second; a second POST moved them; the same on a private stream with a registered token and on a public one anonymously | `tools/sdk-probe/stream.html` driven by `tools/sdk-probe/stream-drive.py`, headless Chrome |
| …with the service applying its filters | `definitionExpression = "speed > 10"`: **6 of 12 drawn**; `geometryDefinition` 28.7,40.8 – 29.3,41.2: **2 of 12 drawn** (the two inside) | same |
| What the SDK sends | `…/subscribe?outSR=4326[&token=…]`, then `{"filter":{"where":"speed > 10"}}`, or `{"filter":{"geometry":"{…}"}}` with **the envelope as a JSON string**, not an object — the server reads both | the server's own debug log of each socket's messages |
| The wire (condition 3) | **One text frame per Esri feature JSON**, `{"geometry":{…,"spatialReference":…},"attributes":{…}}`, is what the SDK draws; §5.5 stands as written | the draws above |
| The relay between two nodes (condition 2) | 40 observations POSTed alternately to two nodes, a subscriber on each: from the start of the POST, **same node median 5.4 ms, p95 20.8 ms; other node median 6.2 ms, p95 21.7 ms** — the relay adds about 1 ms at the median. The control: with the relay's handler taken out of `Program`, the other node's subscriber receives nothing and the test fails | `AStreamReachesSubscribersOnEveryNodeTests`, a `TwoNodeSite` on one machine |
| The ArcGIS API for Python 2.4.3 (condition 7) | Signed in: `arcgis.realtime.StreamLayer(url, gis=…)` reads `properties` (geometry type, object id field, track field, fields, `ws`); `subscribe` receives **6 of 6** POSTed observations, and with `filter = {"where": "speed > 10"}` **3 of 6**. Anonymous, its constructor fails reading `streamUrls[0].token` — and fails **the same way against Esri's own public sample `LABus` stream**, whose document carries no `token` either, so it is the client's, not this server's. `subscribe` needs `autobahn` and `twisted` installed beside it | a script against the fixture and the same call against `geoeventsample1.esri.com/…/LABus/StreamServer` |
| A public Esri stream service's document | `streamUrls` entries without `token` for a public service; `objectIdField` null; `capabilities` `"broadcast,subscribe"`; `currentVersion` 10.8 | `GET https://geoeventsample1.esri.com:6443/arcgis/rest/services/LABus/StreamServer?f=json`, read 2026-12-08 |
| A browser on the server's own origin | Chrome opens the socket over the page's **HTTP/2** connection, an extended `CONNECT` (RFC 8441), which a GET-only route answered **405**; the route takes both since (a conformance test subscribes over HTTP/2) | Studio's live-feed page, headless Chrome |

## 5. Decision

### 5.1 What a stream service is here

A **document** ([ADR-188](ADR-188-a-document-is-an-item.md)) of a new kind, `streamservice`, whose item type is
*Stream Service* and whose type keywords are Esri's (§4). Its content is the stream's **definition**, a small JSON
document of this server's: the fields (name, type, alias, nullable), the geometry type (point, multipoint, polyline,
polygon), the spatial reference's WKID, the **track id field** (required, a string or integer field), an optional
start-time field, and optionally the hosted layer that keeps the latest observation per track (§5.7). Its owner,
sharing, groups, delete protection and recycle bin are a document's, as a 3D object layer's are
([ADR-280](ADR-280-3d-object-layers-hold-meshes.md)), and no migration is needed — `document.kind` is free text.

It answers at **`/rest/services/hosted/{item id}/StreamServer`**, as a scene layer package's SceneServer does
([ADR-269](ADR-269-scenes-web-scenes-scene-packages-and-generated-i3s.md)), and is listed in the services directory's
`hosted` folder to a caller who may read it. An `objectIdField` (`objectid`, assigned by the server on ingest) is added
to every definition's fields, since `StreamLayer` keys features on it.

### 5.2 How it is made

- **Studio**: *New stream service*, with fields from a template (a vehicle: `track_id`, `speed`, `heading`,
  `observed`) or copied from an existing hosted layer the caller may read.
- **`POST /content/streams`** on this server's own API, the request Studio sends, holding `content:create`. No public
  ArcGIS REST operation creates a stream service (§4), so there is none to answer; this is recorded rather than
  guessed at.

### 5.3 The service document

`…/StreamServer?f=json` answers §4's keys: `currentVersion` (the server's, [ADR-181](ADR-181-the-rest-api-version-is-12-1.md)),
`serviceItemId`, `name`, `description`, `objectIdField`, `timeInfo` (`trackIdField`, `startTimeField`, `endTimeField`
null), `geometryType`, `geometryField` (`"Shape"`), `spatialReference`, a simple `drawingInfo` by geometry type, `fields`,
`keepLatestArchive` when §5.7 is on (its `featuresUrl` is the layer's address, `updateInterval` 0 because every
observation is written as it arrives, `maximumFeatureAge` 0, `datastore` null), `streamUrls` with one `ws` entry whose
`urls` is `wss://host/ws/services/hosted/{id}/StreamServer` (or `ws://` over plain HTTP, through the path base), and
`capabilities` `"broadcast,subscribe"`. **The `token` in `streamUrls` is the token this request was made with**, when
there was one, and absent otherwise (INFERRED: Esri mints a five-minute token; this server has no token kind for one
resource, and handing the caller back the token it already holds discloses nothing).

### 5.4 The ingest door

**`POST …/StreamServer/broadcast`** — the address Esri's reference gives to the operation that puts observations onto
a stream (§4), here taking a body instead of offering a page (INFERRED: Esri's page is GET-only and does not define a
body; a GET is answered with a sentence that says to POST). The body is JSON, as:

- Esri JSON — one feature `{"geometry":…,"attributes":…}`, an array of them, or a feature set `{"features":[…]}`, the
  geometry in the service's spatial reference unless it carries a `spatialReference` of its own, which is projected;
- GeoJSON — a `Feature` or a `FeatureCollection`, in WGS 84 as RFC 7946 says, projected to the service's reference.

**Who may POST** (INFERRED, no public reference defines it): the item's owner or a caller who may manage it; or an
**authenticated** caller who may edit it through a group it is shared with for updating, or who may read the item by
its sharing **and** holds `features:edit` — the rule for editing a layer shared with you. A service account's API key ([ADR-200](ADR-200-service-accounts-sign-in-with-api-keys.md)) is
the "app token" for a feed: give the account a role with `features:edit` and share the stream with a group it is in,
or with the organisation. Anonymous callers never POST, even to a public stream.

**Validation, all or nothing** (INFERRED): every feature is checked against the definition before any is sent — the
geometry type, finite coordinates, every attribute naming a field (an unknown name is refused by name), each value of
the field's type (a date as epoch milliseconds or ISO 8601, kept as milliseconds), non-nullable fields present, the
track id present. One bad feature refuses the request with a 400 listing each bad feature's index and reason, and
nothing is sent. The answer to a good POST is `{"received":n}`.

**Limits**: a body of at most 1 MiB; at most 1,000 features per POST; each feature at most 7,000 bytes as sent
(so one fits in one `NOTIFY`, §5.6); at most 50 POSTs per second per stream ~~per node~~ **for the site**, a burst of
100, beyond which a 429 says when to retry (INFERRED figures, constants rather than settings until somebody needs
another number).

**Site-wide since 2026-12-10 (D-517).** Each node still keeps a token bucket per stream, and a POST it admits is
announced on the site's channel as `stream-admitted`; every other node takes a token from its own bucket for that
stream, letting it go below zero (down to minus the burst) so what the site admitted is paid back before it admits
again. No store read sits on the request's path and no table was added: the announcement is said in the same
statement as the POST's first batch (two `pg_notify` calls, one round trip, one connection), and alone only for a POST
refused after the door. A first version sent it on its own, unawaited, and doubled the connections a burst of POSTs
held — the two-node test then met `53300` on the shared PostgreSQL.
What can still pass the figure is what two nodes admit within the relay's latency (about a millisecond, §4), and
everything a node admits while it does not hear the site, when its bucket is its own again. Tested by
`AStreamsIngestLimitHoldsForTheSiteTests`: 240 POSTs, 8 at a time to each of two nodes, admitted 112 and 111 in 0.28 s
(the figure is 114); without the announcement's handler, 16 at a time, all 240 were admitted in 0.89 s.

### 5.5 The fan-out

`GET /ws/services/hosted/{id}/StreamServer/subscribe` upgrades to a WebSocket (ASP.NET Core's, in this process). The
caller's rights are the item's sharing — anonymous only when the stream is public — resolved from the `token` query
parameter, the bearer header or the session cookie as for every face. Refusals are Esri's close codes after the
upgrade: 4401 (no token, not public), 4404 (no such stream, **or one not shared with the caller** — 4403 is not sent,
because it would tell a caller that a stream it may not see exists, which every other door of this server refuses to
do), 4400 (a bad parameter, named). Over HTTP/2 the handshake is an extended `CONNECT` and is answered as the GET is.
A refusal waits for the client's answering close before the request ends — returning straight after the frame let
HTTP/2 reset the stream first, and a browser saw 1006 rather than 4401. A close the server starts on an open socket
(1001 deleted, 4404 unshared, 1008 a reader that reads nothing) is sent under the send lock and the client's answer ends
the read; cancelling the pending read instead had aborted the socket before any close frame went out (both found by the
design review of 2026-12-08, both conformance-tested). Studio's live-feed page treats 4401, 4404, 4400 as
answers and does not retry them.

**The close codes follow Esri's table (§4), and a deleted stream closes with 1001.** 1001 is also what this server
sends when it stops or restarts and what a reverse proxy sends on a reload, so the close alone cannot tell *gone for
good* from *try again*. Studio's page tells them apart by reading the service's root after a 1001 or a 1006, with the
tab's token: 404 (or an error body with code 404, or a message saying the service does not exist) is final — *This
stream service was deleted.*; 401/499 is the private message and 403 the not-shared one, both final; 200, a 5xx or a
request that fails is retried with the backoff, which also carries the page across a restart. A 4410 of our own was
written and withdrawn the same day (second design review, 2026-12-08): Esri-written clients such as the Maps SDK's
`StreamLayer` must behave as the table says, and an unknown code was an unmeasured risk to them for a problem only
this page had.

**One text frame per feature**, Esri feature JSON `{"geometry":…,"attributes":…}` in the subscriber's `outSR`
(condition 3 confirms the shape against `StreamLayer`).

**Filters**: the query string's `where`, `geometry`, `outFields` and `outSR`, and `{"filter":…}` messages as §4 says,
answered `{"filter":…,"error":…}`. `where` is parsed by the server's one where parser
(`Graticula.Features.WhereClause`) against the stream's fields and evaluated in memory; ~~a function, arithmetic or a
bare boolean field is refused by name (a message, or close 4400 at connect)~~ **amended 2026-12-29 ([ADR-381](ADR-381-a-stream-reads-feeds-and-applies-its-owners-rules.md) §5.4):**
functions and arithmetic are computed as a feature layer's are, and a bare boolean field is still refused by name. `geometry` is an envelope, reprojected to
the stream's reference when it names another; `geometryType` other than an envelope and `spatialRel` other than
intersects are refused by name. `outSR` reprojects each feature through the server's projector.

**The bound**: each subscriber has its own queue of **1,000 features**. When a slow client falls behind, the **oldest**
queued feature is dropped — a stream is a live view and the newest observation of a track supersedes the old ones
(INFERRED). Drops are counted per subscriber. A send that has not completed in 30 seconds closes the socket (1008),
since a client that reads nothing holds a connection for no one.

**The middleware**: the request deadline does not apply to a WebSocket request, and the store gate does not cover
`/ws/services`. `/arcgis/ws/services/…` reaches the same route as every `/arcgis` address does.

### 5.6 Several nodes

A POST to node A is sent to A's subscribers and **announced on the site's `NOTIFY` channel** that
[ADR-012](ADR-012-clustering.md)'s nodes already listen to (`SiteAnnouncements`), as a kind of its own, `stream`,
carrying the stream's id and a batch of features already validated and given their object ids. Every other node sends
them to its own subscribers. Batches are cut to fit the 8,000-byte payload; the per-feature limit (§5.4) makes that
always possible. The handler runs in the order notifications arrive, so one track's observations stay in order on a
node. No new connection, no new process, no broker. The latency it adds is measured (condition 2).

**A node whose listener came back asks for what it missed** (amended 2026-12-10, D-518). PostgreSQL keeps no
notification for a session that is not connected, so each node keeps the batches it announced for **60 seconds, at most
512 of them** (INFERRED figures; a batch is at most 7,400 bytes, so at most about 3.7 MiB). When `SiteAnnouncements`
connects again after losing its session it calls back with the last moment the lost session was known to hear — its
last notification or answered heartbeat — and, when the node has a stream subscriber, the node announces
`stream-replay` with its name and that moment less **2 seconds for the clocks** (INFERRED). Every other node announces
again, as `stream-replayed` addressed to the asking node, each batch it still keeps from then on; every other node
ignores it, and a node of an older version ignores both kinds. The asking node delivers a replayed observation only if
it has not delivered that object id already and has not delivered a newer observation of the same track — it remembers
the last 4,096 observations it delivered — so a subscriber sees none twice and no track step back. Batches are now cut
200 bytes short of the stream detail's limit to leave room for the asking node's name. **What stays lost:** what was
announced more than 60 seconds (or 512 batches) before the session came back, which a store outage longer than that
costs; and an answer sent while the answering node's own listener is down. Tested by
`AStreamIsReplayedToANodeWhoseListenerCameBackTests` (node B's site sessions ended with `pg_terminate_backend`, three
observations POSTed to A meanwhile, all three reach B's subscriber in order when B listens again, the one it had before
not repeated; without the callback none arrives).

### 5.7 The latest observation per track, optional

A stream may name **a hosted feature layer the stream's owner may edit**, holding the track id field. Each accepted
observation is written there on the ingest node — updated where a row has that track id, inserted otherwise — through
the hosted layer's own edit path, so its webhooks, tiles and editor tracking behave as for any edit. The document then
carries `keepLatestArchive`. A write that fails does not refuse the POST: the observation has already been pushed, and
the failure is logged (INFERRED). Studio offers it when the stream's fields were taken from a hosted layer: that layer
keeps the latest observations. ~~Two nodes inserting the first row of one new track at once can both insert it
([D-515](../architecture-debt.md)).~~ **Amended 2026-12-10 (D-515 repaid):** the lookup and the write run under a
transaction-scoped advisory lock in the platform store, keyed by the store's schema and the stream
(`pg_advisory_xact_lock(hashtext(current_schema()), hashtext('stream-latest:' || id))`), beside the per-node semaphore,
so one stream's latest rows are written by one node of the site at a time. The customer's layer gets no unique
constraint and the store no migration; the price is one pooled store connection for the length of a write. Tested by
`AStreamKeepsOneLatestRowPerTrackOnEveryNodeTests` (30 new tracks, each POSTed twice to each of two nodes at once: one
row each; without the lock 28 of 30 had two).

### 5.8 Sharing

Reading the document and subscribing follow the item's sharing, as every document's does; a public stream is open to
anonymous subscribers. POSTing follows §5.4. Deleting the item closes its subscribers with 1001 (§5.5).

### 5.9 Studio

A small screen: make a stream (*New item › Stream service*: a title, fields from a template — vehicles or sensors,
points — or from one of the caller's hosted layers, whose geometry type it takes; the track field; and, for a layer,
whether it keeps each track's latest observation); see its ingest URL and a sample `curl`, which carries `$TOKEN` and
never a token; watch its live feed on a map drawn with OpenLayers, which Studio already uses, fed by the same
WebSocket an ArcGIS client uses (`/studio/stream.html?id=`). The item page opens it with *Open live feed*, and does not
offer *Replace file*: a stream's definition is not replaced as a file, through Studio or the portal's `update`
([D-519](../architecture-debt.md), repaid). The page trades the browsing cookie for a token before it subscribes,
since a WebSocket carries no header; a track is chosen from the list or by its dot.

### 5.10 Not offered

`relatedFeatures`; the broadcast page as a page; ~~GeoEvent's processing~~ (one stream's rules since [ADR-381](ADR-381-a-stream-reads-feeds-and-applies-its-owners-rules.md), 2026-12-29); replay of past observations (a subscriber sees
what arrives after it connects); `maximumFeatureAge` purging of the latest-per-track layer.

### 5.11 INFERRED, for confirmation

1. The ingest door's address `…/StreamServer/broadcast` taking a POST body (§5.4).
2. Who may POST: manage, or read-plus-`features:edit`, never anonymous (§5.4).
3. All-or-nothing validation (§5.4).
4. The limits' figures: 1 MiB, 1,000 features, 7,000 bytes a feature, 50 per second, burst 100 (§5.4).
5. `streamUrls.token` is the caller's own token (§5.3).
6. A slow subscriber loses its oldest queued features; 1,000 queued; 30 seconds to a send (§5.5).
7. A latest-per-track write failure does not refuse the POST (§5.7).
8. ~~One message per feature on the wire (§5.5), until condition 3.~~ Confirmed by condition 3: the SDK draws it.
9. A stream not shared with the caller closes with 4404 rather than Esri's 4403 (§5.5).

10. *(Added 2026-12-10, D-518 — after the confirmation below, so not covered by it and open for confirmation.)* The
    replay's figures: batches kept 60 seconds, at most 512; 2 seconds of clock skew; 4,096 delivered observations
    remembered against repeats (§5.6).

**Confirmed by the owner 2026-12-08**, as a whole, in answer to a question that named who may post to a stream (whoever manages or edits the item, or holds features:edit, never anonymous) and its limits of 1 MiB, 1000 features and 50 posts a second among the band's choices: *"Onaylıyorum"*. The items marked `INFERRED` above stand as decided; the marking is kept as the record of how each was reached.

## 6. Consequences

**Positive.** Map Viewer-class clients draw live data from Graticula with the layer type they already have; a feed is a
`curl` away; one more process, broker or port is not needed; several nodes behave as one.

**Negative.** Every node parses every observation of every stream; ~~a notification lost while a node's listener
reconnects is an observation that node's subscribers never see~~ a notification lost while a node's listener reconnects
is sent again if the session is back within the replay window (§5.6, 60 seconds), and lost beyond it; the WebSocket path is long-lived code in a server whose
middleware assumed short requests, so a future middleware must remember `/ws/services`.

**State.** In the catalogue: one document per stream (its definition as the document's content), and the
latest-per-track rows in a hosted layer the customer chose. At runtime, node-local and never shared: each node's
subscribers, their queues and their filters, and each stream's ingest rate bucket — ~~so the rate limit is per node,
and a site of two nodes admits twice the rate~~ each bucket also paying for the POSTs the other nodes admit (§5.4), so
the limit is the site's while the nodes hear each other. Nothing is replayed after a restart; a subscriber reconnects and sees what
arrives next. Each node keeps the batches it announced in the last minute, for a node whose listener reconnects (§5.6).

**Ports created.** None; nothing adopted. ASP.NET Core's WebSockets are the framework's.

## 7. Assumptions this decision rests on

| ID | Assumption | Status |
|---|---|---|
| — | An observation stream that fits one `NOTIFY` per 7,000-byte feature covers the feeds a 100–1,000-service deployment runs | Measured in condition 2 for latency; the size is a stated limit |

## 8. Dependencies

**Depends on**: [ADR-012](ADR-012-clustering.md) (the site's announcements), [ADR-188](ADR-188-a-document-is-an-item.md)
(a document is an item), [ADR-200](ADR-200-service-accounts-sign-in-with-api-keys.md) (an app's key),
[ADR-018](ADR-018-authorization-and-roles.md) (privileges), [ADR-181](ADR-181-the-rest-api-version-is-12-1.md).

**Depended on by**: —

**Confirmed by the owner 2026-12-10**, the `INFERRED` items added on the night of 2026-12-10: §5.11 item 10 and the figures marked INFERRED — batches kept 60 seconds, at most 512, 2 seconds for the clocks. Asked as one question with the night's other readings: *"Hepsi yazıldığı gibi"*. The marking is kept as the record of how each was decided.

## 9. Conditions

1. **A real client draws it.** The Maps SDK for JavaScript's `StreamLayer`, in a headless browser against a fixture,
   receives features POSTed to the ingest door and draws and moves them — a screenshot and a counted number of features
   drawn — including with a `definitionExpression` or `geometryDefinition` the service applies.
   **DISCHARGED 2026-12-08** — 12 of 12 drawn and moved; 6 of 12 with `definitionExpression`, 2 of 12 with
   `geometryDefinition`, applied by the service (§4).
2. **Across two nodes.** A POST to one node of a two-node site reaches a subscriber connected to the other; the latency
   the relay adds over a subscriber on the same node is measured and written in §4.
   **DISCHARGED 2026-12-08** — about 1 ms at the median, measured on one machine; the control fails without the relay
   (§4, `AStreamReachesSubscribersOnEveryNodeTests`).
3. **The wire is what the SDK reads.** The message shape of §5.5 is confirmed by condition 1's run, and any difference
   from §5.5 is written there.
   **DISCHARGED 2026-12-08** — one text frame per Esri feature JSON is what the SDK draws; the one difference found is
   in what the SDK *sends*, an envelope filter as a JSON string, which the server reads (§4).
4. **Tests.** Unit tests for the definition's validation, the where evaluator and the queue bound; conformance tests
   for the service document, ingest and a WebSocket subscription.
   **DISCHARGED 2026-12-08** — `AStreamChecksWhatItIsSentTests`, `AStreamSubscriberSeesWhatItAskedForTests` and the
   two-node test in `Graticula.Host.Tests`; `AStreamServiceIsFedAndSubscribedTests` in `Graticula.Conformance.Tests`
   (the document, ingest refused whole and accepted as GeoJSON, `where`/envelope/filter messages, HTTP/2, the
   latest per track, an anonymous POST refused); `tests/studio-js/stream-core.test.js`.
5. **The latest per track.** An observation POSTed to a stream with a latest-per-track layer updates that track's one
   row there, or inserts it, tested against a fixture.
   **DISCHARGED 2026-12-08** — `A_stream_keeps_each_tracks_latest_observation_in_a_hosted_layer`: two tracks, four
   observations, one row each holding the last. The cross-node first insert was [D-515](../architecture-debt.md), repaid 2026-12-10
   (§5.7).
6. **Studio.** The stream screen makes a stream, shows its ingest URL and a `curl`, and draws its live feed; reviewed
   by the ux-designer agent, phone and desktop.
   *(Open: the screens are built and driven headless at 1366 and 390 pixels on 2026-12-08 — New item › Stream
   service, `/studio/stream.html?id=`, and the item page's Open live feed — and the review is still to run.)*
   **DISCHARGED 2026-12-08** — three ux-designer rounds at 1366, 768, 390 and 320 pixels. The first rejected the
   screens (a private stream opened with only the cookie never connected, the item page offered Replace file, the map
   was below the fold on a phone); the second confirmed ten of eleven repairs and rejected the track list under a
   40-track load (focus lost, a tab trap, rows moving under the pointer). The third round's items were confirmed with
   the reviewer's own scripts against the repaired build: the list is one tab stop, focus held through 25 samples, a
   row stayed put under the pointer, and close codes follow Esri's table, the page reading the REST root to tell a
   deleted stream from a restart.
7. **ArcGIS API for Python.** `arcgis.realtime.StreamLayer` reads the service's properties from a fixture, or the
   reason it cannot is written here.
   **DISCHARGED 2026-12-08** — properties, `subscribe` and its `where` filter work signed in; anonymously the client
   fails before it asks anything, as it does against Esri's own public stream (§4).
