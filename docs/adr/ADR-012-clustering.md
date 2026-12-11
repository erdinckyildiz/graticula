# ADR-012 — Clustering

| | |
|---|---|
| **Status** | `ACCEPTED WITH CONDITIONS` *(2026-10-31: the prototype of condition 2 ran and the owner confirmed and ordered the plan built — "Onayla, ölç ve kur"; was `REQUIRES PROTOTYPE` from 2026-10-22, and `DEFERRED` before that, when the owner asked for the plan: "En son server clusteringi planla")* |
| **Confidence** | `MEDIUM` for the inventory, which is read from the code · `LOW` for every cost below, none of which is measured |
| **Decided** | 2026-10-22, the plan only — ~~nothing in §5 is built~~ **phase 0 built from 2026-10-31 (owner: *"Onayla, ölç ve kur"*), see §5.** **The model is the owner's**: ArcGIS Server's multiple-machine site (§1c). **The purpose is the owner's**: *"İkinci düğüm work share için gerekli. Performans artırma için"* — a second node is for sharing the work, to raise throughput (§1a). The phases and their order are still INFERRED, for the owner to confirm. |

---

## 1. Context

Multi-node deployment (§52): shared state, coordination, request routing across nodes, rolling upgrades, split-brain behaviour. Deliberately deferred — §79 permits distributed infrastructure only once benchmarks and operational requirements demonstrate necessity, and the platform must work correctly on one node first. It is recorded now so that single-node decisions do not quietly make clustering impossible later.

### 1a. Why now, and what the problem actually is

The owner asked for the plan on 2026-10-22, after multi-tenancy (ADR-204) was built. §82's question first — *what
concrete problem does a second node solve?* ~~The first draft of this plan answered **not throughput** — one node
answered 942 requests a second at its measured peak (D-196) — and ordered the work by availability.~~ **The owner
answered it the same day: the second node is for sharing the work, to raise throughput** — *"İkinci düğüm work share
için gerekli. Performans artırma için."* Availability through a failure or an upgrade comes with it, as a by-product
rather than the reason.

**What that purpose makes measurable, and what it does not settle.** Two nodes over one PostgreSQL raise throughput
only where **the node** is what saturates — tile encoding, geometry work, serialising answers, TLS — and not where the
database is. D-196's 942 requests a second was a saturation test's peak and **does not say which of the two it hit**,
so condition 1 now measures that first. If PostgreSQL saturates first, a second node adds connections to a database
that is already the limit, and the store's capacity (a read replica, its own ADR) comes before any node.

The plan keeps **one PostgreSQL** as the only shared coordinator: no message bus, no cache cluster, no orchestrator
(§6 of the project rules).

### 1b. The inventory — what a second node would get wrong today

Read from the code on 2026-10-22 (`EveryLongLivedCacheIsBoundedTests` lists every long-lived structure; the hosted
services are `Program.cs`'s; the state folders are `Graticula:StatePath`'s). **No deployment has ever had two nodes**
(deployment.md §1.3), so every consequence below is reasoned, not observed.

| State | Where it lives | With two nodes | Phase (§5) |
|---|---|---|---|
| Catalogue, sharing, sessions, identity, tenants' rows, audit, jobs | PostgreSQL | shared — already right | — |
| Documents, attachments, styles, sprites | PostgreSQL | shared — already right | — |
| **Uploaded imagery** (`StatePath/imagery`) | node's disk | an image published on A is missing on B | 1 |
| **Exports** (`StatePath/exports`) — feature and tile packages | node's disk | a download link answered by the other node is 404 | 1 |
| **Recycle bin files** (`StatePath/recycle`) | node's disk | restoring an image service on the other node loses its file | 1 |
| **Backups** (`StatePath/backups`) and `BackupScheduler` | node's disk, every node | each node takes its own backup on schedule | 0, 1 |
| Thumbnails, DuckDB extensions, logs | node's disk | rebuilt or kept per node — harmless | — |
| **Tile cache** | node's disk | each node warms its own; cold misses multiply — **and an edit empties only the answering node's tiles** (ADR-186), so the other keeps serving the shape before the edit: a correctness fault, not a cost | 1 |
| **The GeoParquet / DuckDB root** (`Graticula:GeoParquetRoot`) | node's disk | a folder layer registered on A is missing on B | 1 |
| **Settings that must agree** — `PinnedServiceLimit`, `PerSourceConcurrency`, `TileCacheBudgetMB`, publishing from Pro, and the rest of `Graticula:*` | each node's configuration | a node with a different value behaves differently and says nothing | 0 |
| **The server's process log** | node's disk | the log screen shows the node that answered | 0 |
| **The scheme and host the server writes into absolute addresses** | `Request.Scheme`, `Request.Host` | behind a proxy ending TLS the nodes see `http`, and `owningSystemUrl`, `tokenServicesUrl` and every link say `http://`; a proxy that rewrites `Host` sends every organisation to the default one or a 421 | 3 |
| **Pro publishing staging** (`Staged` and its scratch folder) | memory and disk | Pro's addItem, addPart, commit and publish spread over nodes fail | 2 |
| **OGC Processes job store**, **ArcGIS append uploads**, **export pictures** | memory | a poll or a second step on the other node finds nothing | 2 |
| `ServiceContexts`, `CatalogFallback`, `InitialExtents`, the `ItemAnnotations` snapshot | memory | stale until their timers; a change made on A is late on B | 0 |
| `TenantDirectory` | memory | a tenant made on A is unknown on B until B restarts | 0 |
| **Pinned services** (ADR-218) — the pin in PostgreSQL, the warming and *when last warmed* per node | store and memory | every node warms every pinned service, which is right; a pin made on A wakes A at once and B within 20 s; the screen's *last renewed* is whichever node answered | 0 |
| `BasicCredentials`, the members' home cache, breakers, admission (`ConnectionBudget`) | memory | per node by design — each node bounds its own work | — |
| **Singleton sweeps**: `LogRetention`, `HistoryRetention`, `AttachmentSweep`, the recycle bin's expiry, `CoveragePyramids`, the usage flush, the warmers | every node | they run twice and race | 0 |
| Job workers (`TileSeeder`, `TileExporter`, `FeatureExporter`, the geodatabase importer and inspector) | PostgreSQL leases | already safe across nodes (`for update skip locked`, leases) | — |
| The server's certificate (`ServerIdentity`, in the state path) | node's disk | two certificates for one name | 3 |
| The platform pool budget against `max_connections` | per node | two nodes hold twice the connections | 0 |

### 1c. The model is ArcGIS Server's site — owner decision 2026-10-22

*"arcgis site mantığını ve clustering yapısını incele. ona göre clustering bizde de benzer olmalı."* So the terms, the
shape and the administration below follow ArcGIS Server's multiple-machine site, as its **public documentation**
describes it (cited in §4; nothing here is read from its implementation). An ArcGIS administrator should recognise
every noun.

**What an ArcGIS site is** (documentation): one or more GIS server *machines* that share one **configuration store**
and one set of **server directories** — caches, output, jobs, system, uploads, input, KML, indexes — on a network
location every machine can reach; a load balancer or **Web Adaptor** in front, which notices machines added and removed
and stops forwarding to one that is unavailable. Every machine runs the same version under the same account. A machine
joins from its own Manager (*Join an existing site*) or is added from another's; each has a configured state,
`STARTED` or `STOPPED`, an `underMaintenance` flag, *Synchronize with site*, and is *unregistered* when it is gone for
good. **Clusters** — groups of machines with services assigned to them — were deprecated at 10.4–10.6 and removed at
10.7; *single cluster mode*, the default since 10.4, turned off routing between machines and left it to the external
load balancer. Esri's advice for the isolation clusters gave is separate sites by type or size.

**How it maps here:**

| ArcGIS site | Graticula | Note |
|---|---|---|
| Site | A deployment: every node over one platform store | — |
| Configuration store (shared folder, on a fault-tolerant file server) | **The platform store, PostgreSQL** | Already shared, transactional and replicable; the one place ArcGIS recommends hardening is the one thing Graticula already has |
| Machine | **Node** — the same image, the same `Graticula:SecretKey` | the key is ArcGIS's *same account*: a node with a different key cannot read the others' secrets, so it is refused at join |
| Join an existing site | A node started on the store **registers itself** in a `node` table | no separate join step; the store is the site |
| Machine `configuredState`, Start / Stop | Node **started / stopped** — stopped drains: `/healthz/ready` answers 503 and the proxy stops sending | phase 0 |
| `underMaintenance` | Node **under maintenance** — stopped, and said to be on purpose | phase 0 |
| Machine status (is it actually up) | **Heartbeat** — each node writes `last_seen` every 10 s; *down* past 30 s | phase 0 |
| Unregister | **Remove a node** that is gone for good, from the list | phase 0 |
| Synchronize with site | Changes announced over `LISTEN`/`NOTIFY` (phase 0 item 2), so there is nothing to synchronise by hand | — |
| Server directories, registered and shared — `arcgiscache` among them | **Server directories** — imagery, exports, recycle files, backups, **the tile cache**, the GeoParquet root — under one shared path, listed in Server › Site and **checked from every node** | phase 1 |
| The site's settings, in the configuration store | **Site settings in the store**: what must agree across nodes is read from the platform store, or each node's values are hashed into its `node` row and a node that differs is refused at start | phase 0 |
| The load balancer's health check, `/rest/info/healthcheck` | **Answered**, from the same readiness as `/healthz/ready`, so an F5 or ALB template written for ArcGIS works unchanged | phase 0 |
| Logs queried across the site in Manager | **The server log in the store**, or the log screen asking every node, so one screen shows the whole site | phase 0 |
| Web Adaptor / load balancer, aware of machines | **Caddy**, with health checks on `/healthz/ready`; with containers, `dynamic a` upstreams so a node added is found without editing the file | phase 3 |
| Single cluster mode: no routing between machines | **The same: nodes never forward to each other** | — |
| Clusters (removed at 10.7) | **None.** Isolation is a separate deployment, ArcGIS's own advice and ADR-204 §9's | — |
| `minInstancesPerNode` | A pin (ADR-218), honoured on every node | — |
| Statistics and logs per machine | The request log and the server log carry the **node** | phase 0 |
| Same version on every machine | A node records its version; mixed versions only inside a rolling upgrade's expand/contract window (ADR-016) | phase 4 |

**Where it deliberately differs.** ArcGIS shares its configuration store as files and recommends a separate
fault-tolerant file server for them; here that store is the database every node already needs, so *where is the
configuration store* has one answer. And an ArcGIS machine runs a process per service instance; a node here runs every
service in one process (ADR-007), so there is nothing per machine to size but the node itself.

## 2. Alternatives considered

### A — Active–active stateless nodes behind the reverse proxy, one PostgreSQL, shared files *(preferred)*

Every node is the same image with the same configuration; Caddy (already in front on the VPS) balances and
health-checks them; PostgreSQL is the one coordinator, through what it already offers — row locks, `skip locked`
leases, advisory locks for singletons, `LISTEN`/`NOTIFY` for invalidation; files live on one shared mount.

**For.** No new component: the store, the proxy and the leases exist. It gives availability and upgrades without
downtime, and scale out comes with it. **Against.** Every row of §1b marked 0–2 must be done before it is safe, and a
shared mount is a new way to fail.

### B — Active–passive: a warm standby that takes over

One node serves; a second waits and is promoted by the proxy's health check. **For.** Most of §1b does not matter —
only one node runs at a time — so phases 1 and 2 shrink to *the standby can read the files*. **Against.** No rolling
upgrade, no scale out, and a failover is a cold node: empty caches and a cold tile cache at the worst moment. **Rejected
by the owner's purpose (§1a):** a standby shares none of the work.

### C — Affinity routing: each service or tenant pinned to a node

**Against.** ADR-029 already took affinity out of the default, and A-003 — the assumption it rests on — has no
validation route. It is what ADR-204 §9's *physically separate tenant* becomes if that is ever needed, not the general
answer. **ArcGIS walked the same road**: clusters, services assigned to groups of machines, were deprecated and removed
at 10.7 (§1c), and Esri's answer for isolation is a separate site.

### D — An orchestrator (Kubernetes) with its own discovery and storage classes

**Against.** On the project rules' challenge list by name; it solves scheduling and discovery, which two to four nodes
behind one proxy do not need, and makes the small deployment pay for it (§60).

## 3. Counterarguments to the preferred option

- **"Two nodes over one database add nothing if the database is the limit."** True, and it is the one argument that
  could make the whole plan buy nothing. Condition 1 measures which saturates first before phase 0 starts.
- **"Each node warms its own tile cache, so cold misses double."** ~~Answered by a proxy cache in phase 3.~~ Answered
  by sharing the cache instead, as ArcGIS shares `arcgiscache` (phase 1): one cache, warmed once and emptied once.
- **"A shared mount trades one failure for another."** True: a mount that hangs hangs every node's imagery reads. The
  file port of phase 1 keeps a local adapter, so a one-node deployment never mounts anything.
- **"PostgreSQL is still a single point of failure."** True, and out of this ADR's reach: replicating the store is the
  database's availability, decided separately. Two Graticula nodes over one PostgreSQL make the server tier available,
  not the data. *(Decided separately on 2026-11-23 —
  [ADR-319](ADR-319-the-platform-store-fails-over-to-a-standby.md): a streaming standby, promoted automatically, with
  the nodes of this site as its witnesses.)*
- **"Advisory locks and NOTIFY are distributed coordination by another name."** They are the smallest kind there is —
  no new process, released with the session — and the alternative, every sweep run once per node, is worse.

## 4. Evidence

| Claim | Evidence | Source |
|---|---|---|
| Durable platform state is in PostgreSQL | ADR-002 §5's inventory; §1b re-read from the code | this ADR |
| Job workers are safe across nodes | `PostgresJobStore.ClaimAsync`: `for update skip locked`, leases renewed and swept | code |
| Nothing coordinates the singleton sweeps | no `pg_try_advisory_lock` anywhere in `src/` | code, 2026-10-22 |
| The files that must be shared are under the state path | `imagery`, `exports`, `recycle`, `backups` | `Program.cs` |
| One node is fast enough for the scale target | 942 requests a second at the peak | D-196 |
| An ArcGIS site shares one configuration store and one set of server directories; a Web Adaptor tracks machines | public documentation | [Inside an ArcGIS Server site (10.6)](https://enterprise.arcgis.com/en/server/10.6/administer/windows/inside-an-arcgis-server-site.htm), [Configure a multiple-machine deployment (11.3)](https://enterprise.arcgis.com/en/server/11.3/deploy/windows/configuring-a-multiple-machine-deployment.htm) |
| Clusters were deprecated and removed at 10.7; single cluster mode leaves routing to the load balancer | public documentation | [Upgrade a multiple-cluster site (10.9)](https://enterprise.arcgis.com/en/server/10.9/deploy/windows/upgrade-a-multiple-cluster-site.htm), [About single cluster mode (10.6)](https://enterprise.arcgis.com/en/server/10.6/administer/linux/about-single-cluster-mode.htm) |
| A machine has a configured state, a maintenance flag, start, stop, unregister | public documentation | [Machine — ArcGIS REST APIs](https://developers.arcgis.com/rest/enterprise-administration/server/machine/) |
| **A restart's downtime, two nodes' behaviour, the tile fan-out's cost** | **not measured** | conditions 1–2 |

## 5. Decision — the plan

**Alternative A, in phases, each of which leaves a one-node deployment exactly as it was.** ~~Nothing is built yet.~~
**Built from 2026-10-31, by owner decision** (*"Onayla, ölç ve kur"*) — phase by phase below, each item marked with
what landed.

**Phase 0 — a node that is ready to have a sibling** (no new dependency)

1. **Singletons by advisory lock.** Each sweep of §1b takes `pg_try_advisory_lock(<its key>)` on a dedicated connection
   and runs only while it holds it; another node's sweep finds it held and sleeps. The backup schedule above all.
   **Built 2026-10-31** (`SiteSingletons`): the backup schedule, the log and history sweeps, the attachment sweep, the
   recycle bin's expiry and the image overviews, keyed by the store's schema and the sweep, on one connection held for
   the node's life. **Two corrections to §1b, read from the code while building:** the usage flush is *not* a
   singleton — each node adds its own minute's counts (`on conflict … + excluded`), so it must run on every node — and
   the thumbnail and extent warmers fill each node's own memory, so they stay per node. A sweep is hourly, so a sweep
   whose leader dies is taken by another node at that node's next pass, up to an hour later; the backup schedule ticks
   every ten minutes.
2. **Changes announced.** `TenantDirectory`, `ServiceContexts`, `ItemAnnotations` and `CatalogFallback` listen on the
   existing `graticula_grants` channel, or a sibling, for tenant, service and item changes and reload; their timers stay
   as the backstop. **A pin is one of the changes** (ADR-218): every node's `PinnedServices` wakes on it, rather than
   only the node the administrator happened to reach.
   **Built 2026-10-31** (`SiteAnnouncements`, channel `graticula_site`): tenants, a layer's remembered shape (by table,
   never the connection string, which carries a password), the items' terms and categories, pins, image overviews,
   and a machine's state. **`CatalogFallback` needs none**: it reads the store on every request and remembers only for
   an outage, so there is nothing for it to be told.
3. **The connection budget counts nodes.** A `Graticula:Nodes` setting (default 1) multiplies the startup check of
   ADR-204 condition 14, so two nodes on a store that cannot hold them are told so — **including the connection each
   node keeps open for every data source that serves a pinned service** (ADR-218).
   **Built 2026-10-31**: the larger of the setting and the nodes up now, times each node's ceiling — which now also
   counts the site's two connections and one per pinned data source; the startup line names the site (events 2522,
   2523).
   **Amended 2026-12-10 — a restarted node counted itself twice** ([D-548](../architecture-debt.md), repaid). The count
   is the rows seen in the last thirty seconds plus this node, which has not written itself yet; a node restarted
   within those thirty seconds found its previous run's row and counted itself again, and a one-node compose deployment
   said *This site's 2 nodes …* after every daemon restart. The rows counted are now the *other* nodes' (`name is
   distinct from` this node's), plus this one. `ANodeStartsAndStopsTests.A_node_restarted_within_thirty_seconds_counts_itself_once`.
4. **Ready means ready.** `/healthz/ready` answers 503 while a node drains and before its first tenant and catalogue
   read, so the proxy stops sending it requests first. **And before its pinned services are warm** (ADR-218): a node
   back from an upgrade is otherwise cold for exactly the services an administrator said must not be. Before it says it
   is ready, the node also sends itself one request and one query of each pinned service, which pays the ~240 ms every
   first request costs a new process and the query path's first run (ADR-218 condition 1) — the warm-up a single node
   cannot hide and a cluster can, because the proxy is still sending the other node the traffic.
   **Built 2026-10-31**: not ready while stopped or under maintenance, and until the pinned services' first round and
   one request to itself are done.
   **Amended 2026-12-10 — the request to itself was sent before the node listened** ([D-547](../architecture-debt.md),
   repaid). The warm-up runs in a background service, and the host starts those before Kestrel binds, so the request
   was refused and every start of the 2026-12-10 compose run logged *This node's warm-up did not finish*; the node was
   ready anyway and its first request paid the warm-up. It now waits for the host's `ApplicationStarted`, which comes
   after the server listens. On Windows the old order usually went unseen, because a refused loopback connection is
   retried for about two seconds and Kestrel is listening by then; on Linux the refusal is immediate. **Measured
   2026-12-10 on the arm64 VPS**, in isolated `d-ha-*` containers over a datastore container of their own: the 1.0.540
   image as released logged the line on **3 of 3** starts (one `docker run`, two `docker restart`); the same image with
   this branch's `Graticula.Host.dll` and `Graticula.Platform.Postgres.dll` mounted over it, on **0 of 3**, and it logged
   item 6's graceful-stop line on each restart and on the stop (SIGTERM). Pinned by `ANodeStartsAndStopsTests.A_nodes_warm_up_reaches_the_node_itself`,
   which fails on Linux (CI) without the repair.
5. **When each node last warmed a pinned service is kept per node.** Each node writes its own time to the store, and
   the screen says *kept warm on 2 of 2 nodes* rather than the time of whichever node answered — the case it has to
   show is one node unable to reach a table the other can.
   **Built 2026-10-31** (`site_node_warm`, migration 119; the service page says *on all 2 machines* or names the one
   that has not renewed it).
6. **The site's machines** (§1c). A `node` table every node writes itself into at start — name, address, version,
   started at, `last_seen` every 10 s — with an administrator's *configured state*: started, stopped (drained: not
   ready), under maintenance; and *remove* for a node gone for good. **Server › Site › Machines** lists them with their
   real state (up, or down since its last heartbeat) beside the configured one, as ArcGIS Server Manager's Machines
   page does; the request and server logs carry the node, so a request is traced to the machine that answered it. A
   node started with a different `Graticula:SecretKey` from the site's is refused at start, ArcGIS's *same account on
   every machine*. On one node this is a list of one, which is still the right thing to show. *INFERRED:* whether
   the ArcGIS administration endpoints answer `/admin/machines` too, so scripts that list a site's machines see these.
   **Built 2026-10-31** (`site_node`, migration 119; `/admin/site/machines`; System › Machines): registration with
   heartbeat, started / stopped / maintenance, remove only once down, the node's name held as an advisory lock so a
   second process under it is refused, and a different `Graticula:SecretKey` refused at start. *Not built:* the
   INFERRED `/admin/machines` on the ArcGIS administration face, and the node in the request and server logs (item 13).
   **Amended 2026-12-10 — a node stopped on purpose is down at once** ([D-497](../architecture-debt.md)'s bounded half).
   A graceful stop (SIGTERM, Ctrl+C, `docker stop`) writes the node's row as last seen thirty seconds ago and announces
   the change, so every reader of the site's machines — the list, the connection budget, the rolling upgrade's check,
   and ADR-319's failover witnesses — counts it down at once instead of thirty seconds after its last heartbeat. A crash
   is as before. *INFERRED (§5 item 6 amendment):* the stop is said by back-dating `last_seen` rather than by a column of
   its own, so no migration is needed and every query that asks *up?* already reads it; the price is that a stopped
   node's *last seen* reads thirty seconds earlier than its stop.
   `ANodeStartsAndStopsTests.A_node_stopped_on_purpose_is_down_to_the_site_at_once`. *Since 2026-12-11* the stop also
   announces `left` in the same statement, and ADR-319's failover drops the node from its witnesses on hearing it,
   without reading the store (ADR-319 §5.4, D-497).

**Phase 1 — server directories** (our code; no library adopted)

7. An `IFileStore` port with a local-disk adapter — today's behaviour — that also serves a shared mount; imagery,
   exports, recycle files and backups go through it. An object-store adapter (S3-compatible) only if a shared mount is
   not available somewhere it is needed — then a Tier 2 choice with its own ADR. They are ArcGIS's *server
   directories* (§1c): listed with their paths in Server › Site, and **checked from every node** — each writes a file
   the others must read — so a node whose mount is missing says so at start instead of losing an upload later.
   **The tile cache is one of them, as `arcgiscache` is in ArcGIS** — decided 2026-10-22 after the veteran's review
   found the plan said both: per node, an edit's emptying (ADR-186) reaches one node and the other serves the old
   tiles. Shared, there is one cache to empty. *INFERRED; revisit if a shared mount measures too slow for tile reads,
   and then the emptying is announced to every node over `NOTIFY` instead.*
   **Built 2026-10-31, with one deliberate difference.** `Graticula:ServerDirectories` names one path every node mounts;
   imagery, tile and feature exports, the recycle bin's files, backups and the tile cache resolve under it, and unset
   they stay exactly where they were (a one-node deployment mounts nothing). **The port is a path, not an `IFileStore`
   interface**: every consumer already reads and writes files, a shared mount is a path, and an interface would exist
   only for the object-store adapter this plan defers to its own ADR — so it is not written until that ADR is. Each node
   writes a check file under `.site/` and records it in its row; a node that cannot read another's, that keeps its own
   directories on a site that shares them, or the reverse, is refused at start with the path named, and the Machines
   page says which machines this one sees. **And the emptying is announced as well** (`SiteAnnouncements.Tiles`),
   shared mount or not: each node's index over the cache is its own, so a file another node wrote is one this node's
   index-driven emptying never reaches — the observation of condition 2. The node that made an edit empties the tiles
   it reached (ADR-186); the others empty the layer, since a test of addresses cannot be sent. The GeoParquet root is
   already an operator's path and is not moved; a site mounts it as it mounts the server directories.

**Phase 0, continued — what the veteran's review of 2026-10-22 added**

11. **Settings that must agree are the site's** (§1b): read from the store, or hashed per node and a differing node
    refused at start. **Built 2026-10-31** — the second form: every `Graticula:*` key but a machine's own (its port,
    address, paths, certificate, connection strings) is written to its row, and a node that sets one differently from a
    running node is refused at start with the key and both values named (a secret by hash).
12. **`/rest/info/healthcheck` answers** `{"success": true}` from readiness — ArcGIS's documented load-balancer check.
    **Built 2026-10-31.**
13. **The server log is the site's**: kept in the store with its node, or gathered from every node by the log screen.
    **Built 2026-10-31** — the first form: each node writes its ring of warnings and errors to `site_log` (migration
    120) every ten seconds with its name, bounded as the ring is (2,000 per node, thirty days); where more than one
    machine is up the log screen's server source reads every machine's, each row naming its machine. A site of one
    reads its ring as before. *Not built:* the node on each row of the request log.

**Phase 2 — no state that spans requests in memory**

8. Pro's staging, the ArcGIS append uploads and the OGC Processes job store move to the job table and the file store,
   keyed by id, so any node answers the next step. The export pictures likewise.
   **Built 2026-10-31 — in the file store alone** (`SiteHandoff`): each is kept as a file under the server
   directories' `handoff/<kind>/<id>`, written whole and replaced whole, and read by a node that is asked the next step
   without having taken the first; each keeps its memory as before, and sweeps its files by the lifetime it already had
   (uploads an hour, jobs an hour, pictures ten minutes; Pro's staging by its bound of 256 and the folders' sweep).
   **Not the job table**: none of the four is work a worker claims, and the schema numbers this slice had were spent
   on phase 0. **On a node of its own nothing is written** — there is nobody to hand to. Observed by
   `A_service_definition_added_on_one_node_takes_its_part_on_the_other`,
   `A_processes_job_started_on_one_node_is_followed_on_the_other` and `An_exported_picture_is_fetched_from_the_other_node`;
   the append upload goes the same way and has no two-node test of its own. **Not covered: in-memory state nobody
   listed** — this item names four structures from §1b, and a fifth found later is a node-local answer again.

**Phase 3 — two nodes behind Caddy**

9. Two containers of the same image, Caddy's `reverse_proxy` with `health_uri /healthz/ready`, and TLS at Caddy, so
   the nodes' own certificates no longer face clients. Caddy is the **Web Adaptor** (§1c): ~~with containers its upstreams
   are `dynamic a` — the compose service's name — so a node added is found and one that stops answering is skipped
   without editing the Caddyfile~~ **its upstreams are the nodes, listed** — *corrected 2026-11-01 by the run below:
   `dynamic a` finds the nodes but Caddy does not health-check what it finds, so a drained node is never taken out*;
   nodes never forward to each other, ArcGIS's single cluster mode. **The proxy says what
   it ended**: the nodes honour `X-Forwarded-Proto` and `X-Forwarded-Host` from the proxies the deployment names, and
   the proxy keeps `Host`, so absolute addresses stay `https://` and each organisation's host still reaches it — read
   nowhere in `src/` today. *Stickiness by client address for the multi-step paths of phase 2 (Pro's staging, append
   uploads, OGC Processes) is the bridge if phase 3 is wanted before phase 2 is done — INFERRED, not the plan.*
   **Partly built 2026-10-31.** *Built:* the nodes honour `X-Forwarded-Proto` and `X-Forwarded-Host` from the proxies
   `Graticula:TrustedProxies` names and from nobody else (`CallerAddress.ApplyForwarded`); both health paths drop a
   stopped or maintained node; the Caddyfile and settings are written in deployment.md §1.4. Tested against two
   processes (`ASiteBehindAProxyTests`, and the control that a node naming no proxy ignores the headers). ~~**Unproven:
   Caddy itself.** It is not installed on this machine and downloading it was refused by this session's permissions,
   so Caddy's `dynamic a` discovery, its health checks taking a node out and back, its retry across a node killed
   mid-request, and `Host` reaching the nodes unchanged have not been run. The nodes' own TLS still faces Caddy (with
   `tls_insecure_skip_verify`), so *the nodes' certificates no longer face clients* holds only once that is set up.~~
   **Run against a real Caddy 2026-11-01** (owner: *"VPS'teki Caddy'yle sına"*) — `tools/caddy-site-probe.py`: a
   throwaway `caddy:2.9-alpine` container on the VPS, bound to 127.0.0.1, its two upstreams two local nodes reached
   through SSH reverse tunnels, itself reached through a forward tunnel; removed afterwards. **18 of 18 checks hold,
   in both arrangements** — TLS ended at Caddy with the nodes on plain HTTP, and deployment.md's nodes-keep-HTTPS form
   with `tls_insecure_skip_verify`: requests alternate A B A B; the address the client used reaches both nodes, and a
   site that does not name Caddy in `TrustedProxies` writes `http://` behind it (so the trust is what makes it
   `https://`), forwarded headers a client sends through Caddy are replaced by Caddy's, and the same headers sent to a
   node directly from the LAN are ignored; `Host` arrives unchanged; a token from `/rest/auth/login` and one from
   `/rest/generateToken`, each issued through one node, are honoured by both; Pro's staging (`addItem`, two `addPart`,
   `commit`, `status`) completes with every step on the other node and `commit` joins both nodes' parts into one
   1,500-byte file, and an append upload sent to one node is appended by the other; a node put in maintenance is out
   of rotation within 1.7–6.2 s and back within 3.7–5.9 s of being started; a node killed outright is skipped with **no
   failed request** among those sent across the kill (`lb_try_duration`) and is back within 6.3 s of restarting; a node
   naming another proxy than its site is refused at start. **One finding, which changed the plan's text:** with
   `dynamic a`, Caddy 2.9.1 and 2.10.2 both find and alternate the nodes but do not health-check them — a node in
   maintenance kept being sent requests — so deployment.md §1.4 now lists the nodes. *Not run:* a real compose network
   (the tunnels stood in for it) and reloading a changed node list under load.

**Phase 4 — rolling upgrade**

10. Migrations are already expand/contract with a minimum reader (ADR-016 §4a). An upgrade drains one node, starts the
   new build on it — which migrates under its advisory lock — returns it, then does the other. A contract migration
   waits until no node older than its minimum reader runs; the store records each node's version when it starts.
   **Built 2026-11-01, with one reading of *which migrates* made explicit.** ADR-016 §4b forbids a server that migrates
   on start — an old container started by accident would rewrite a newer schema — and that stands: the new build's
   migration is its `migrate --apply` command, run on the drained machine before it is started (by hand, or by each
   machine's start script), not something `serve` does on its own. What phase 4 adds is what makes that safe on a site:
   - **Once, under an advisory lock.** `migrate --apply` takes `pg_advisory_lock(hashtext(schema), hashtext
     ('graticula.migrate'))` on a connection of its own before it reads the plan; a second run waits, says so, then
     finds the store current and changes nothing (no second backup either). Without it, two runs started together on
     one store both apply the same migrations and one fails half way — observed, below.
   - **Each node records the schema its build reads** (migration 125: `site_node.schema_version`, written at join with
     the start it belongs to, `schema_version_at`). A build before 125 rewrites the row at start without them, so the
     number is believed only where `schema_version_at = started_at`; otherwise the machine *does not say*.
   - **A contract waits.** Where the plan raises the minimum reader, `migrate --apply` reads the machines up (heartbeat
     within 30 s) and refuses — exit 1, nothing backed up, nothing applied — while any reads a schema below the new
     minimum reader or does not say, naming each with its version and schema; the plan without `--apply` says it would
     be refused. *Refuses* rather than *waits* in the sense of blocking: an upgrade that sits in a terminal until a
     machine somebody forgot is upgraded is worse than one that says which machine and exits.
   - **A node refuses to start on a store whose minimum reader is above its build** — ADR-016 §4a's handshake, already
     there; phase 4 tests it inside a running site.
   - **System › Machines and `/admin/site/machines` say what each machine runs**: per machine `schema` (null for a build
     that does not say), the store's `schema` and `minimumReader`, and `rollingUpgrade` — the machines up grouped by
     build, `inProgress` when there is more than one group, and `readerCeiling`, the highest minimum reader a contract
     may raise the store to now (null while a machine does not say). The screen shows a note while an upgrade is in
     progress — which machines run which build, that the database is readable by every build there (from its minimum
     reader, not assumed), which machine is next and how — and when the database is ahead of every machine's build;
     each row's meta line ends with its schema, or *older build*. Reviewed by the ux-designer agent (two passes).
   - **Draining one at a time is phase 0's** (*Maintenance* answers 503 on both health paths, so the proxy sends the
     machine nothing new). A machine restarted keeps the state its row has, so an upgraded machine comes back under
     maintenance and is returned on purpose, by *Start*. The procedure is deployment.md §1.5.

## Conditions

1. **Measure where one node saturates**, on a mix of feature queries, uncached vector tiles and an export: the
   node's CPU against PostgreSQL's CPU and connections at the peak, on hardware where the two do not share cores. If
   the node saturates first, a second one is the answer and phase 0 starts; if PostgreSQL does, the store's capacity
   comes first and this plan waits for it. *(Rewritten 2026-10-22 when the owner set the purpose. It first asked how
   long a restart takes, the question for availability; that was measured on this PC — **2.41, 2.25 and 2.28 s** from
   a killed host to its first catalogue answer — and is kept as a record, no longer as the gate.)*
   **Measured 2026-10-22 on this PC, and the answer is "it depends on the work"**
   ([node-saturation](../../benchmarks/node-saturation/RESULTS.md)): three physical cores each, 840,596 buildings.
   Feature queries (1,389 req/s) and uncached vector tiles (1,851) fill **PostgreSQL** first — a tile is made in the
   store; map images (143 req/s, 41 ms of node CPU each) fill **the node**; a mix of the three fills both together,
   the node needing about 1.2 times the store's CPU. So a second node pays for rendering and is wasted on queries and
   tiles until the store grows with it. **Phase 0 starts on the owner's word**, with that ratio as the sizing rule.
   Not measured: a server-class machine, image and geometry services, a cached tile workload.
   **DISCHARGED 2026-10-31** — re-measured with what the first run left out
   ([node-saturation](../../benchmarks/node-saturation/RESULTS.md), *Re-measured 2026-10-31*): a Release build, CPU
   counted for this fixture's processes alone, and **PostgreSQL's connections at the peak**. Same cores, same data.
   Queries (1,351 req/s: node 3.22 cores, store **5.35**) and uncached tiles (1,239: node 1.72, store **4.85**) fill
   **PostgreSQL**; **for them the node is not the limit, and a second node adds nothing until the store grows — the
   risk this ADR names is real for that work.** Map images and the mix fill **neither CPU**: they are held by the
   per-node admission bound (`Graticula:PerSourceConcurrency`, 24 in flight per source), refusing with 503 past it at
   128 callers (116 and 324 refusals, every one `ConnectionBudgetFullException`) while the node used 4.3 of its 6 cores.
   A second node doubles that bound across the site — the gain, and also 48 permits against one store. Connections at
   the peak: **53–58**, well under the 297 usable; **no breaker opened**; an authenticated whoami answered 200
   throughout. The machine was shared with other sessions (about 22 % of its CPU at the start), so the ratios are the
   finding.
2. **A two-process prototype on one machine** — two hosts on two ports over one store — runs deployment.md §1.3's three
   checks (a sharing change, a revoked session, the tile fan-out) and §1b's expected failures (an image published on
   one and read on the other, a Pro publish split across them, a tenant made on one), so the table is observed rather
   than reasoned — **and measures condition 1's mix through both against one**, which is the number the owner's purpose
   is judged by.
   **PARTLY DISCHARGED 2026-10-31** — the prototype ran: two hosts on two ports (18594, 18595) over one store, each
   with its own state, tile cache and import folders, built from this branch before phase 0
   (`D:/temp/cluster-e/checks.py`, kept outside the repository). Observed, not reasoned:
   - **a sharing change** made on A was refused by B on its next request (200, then 404 to an anonymous read, then
     200 again) — §1.1 holds;
   - **a session signed out on A** was anonymous on B at once (`authenticated: false`) — §1.1 holds;
   - **the tile fan-out**: A MISS, A HIT, **B MISS**, B HIT — each node builds its own;
   - **an edit's emptying reaches one node** (ADR-186): after an edit on A, A answered MISS and **B kept answering
     HIT** with the tile from before the edit — the correctness fault §1b names, now seen;
   - **an image uploaded on A**: B's download answered 400 (*registered from a file on this server, not uploaded*).
     B's `exportImage` answered 200, but only because both "machines" are one disk here and the catalogue stores A's
     absolute path; on two machines it is a missing file — *reasoned, and the one row this prototype cannot show*;
   - **a Pro publish split across nodes**: `addItem` on A 200, `addPart` on B **400** *Item does not exist*;
   - **a tenant changed on A**: renamed on A, `whoami` on B still said *Default* — until it restarts.
   ~~**What remains: the mix measured through both nodes against one, on a quiet machine.**~~ Tried twice on 2026-10-31.
   The first run was abandoned with all sixteen logical cores at 100 % from other sessions. The second ran to the end
   ([two-nodes-2026-10-31.txt](../../benchmarks/node-saturation/two-nodes-2026-10-31.txt); each node two physical
   cores, the store three): mix 334 req/s on one node and 309 on two, map images 80 and 96, queries 1,152 and 881 —
   **but the whole machine averaged 90 % CPU, 78 of 125 samples above 95 %**, with neither node nor the store at its
   own ceiling, so the numbers describe the machine's contention and not the server. They are not used. What they do
   show, at that contention: no request failed, the authenticated whoami answered on both nodes throughout, and the
   site held 112 connections at its peak against 297 usable.
   **DISCHARGED 2026-11-01 — the mix measured through two nodes against one.**
   [node-saturation](../../benchmarks/node-saturation/RESULTS.md), *Two nodes against one*
   ([two-nodes-2026-11-01.txt](../../benchmarks/node-saturation/two-nodes-2026-11-01.txt)): its own PostgreSQL cluster
   pinned to three physical cores, each node to two, the generator apart, a Release build at `Warning`, one node and two
   interleaved twice, each workload started only once the machine was under 20 % busy. **The mix: 239–249 requests a
   second at 64 callers on one node, 241–248 on two** — the store fills (PostgreSQL 4.6–4.9 of its 6 logical cores
   either way, the nodes together no busier with two), so a second node adds nothing to it until the store grows, which
   is condition 1's finding seen through two real processes. **Map images: 42–46 on one node, 55–62 on two**, and the
   refusals at 128 callers (130 and 32) are gone — the node was the limit there, and with two the store becomes it.
   No error, the authenticated whoami answered 200 on both nodes throughout, 116 connections at the peak against 297
   usable. **What the machine still was:** quiet at the start of every run, but other sessions' processes (Windows
   Defender, a Disk Cleanup, another fixture) averaged 21–45 % of it during the runs; both repetitions agree within
   about a tenth, and the ratios, not the absolute rates, are the finding — as for condition 1.
3. **Each phase lands with a test that fails without it**, run against two processes, before the next starts.
   **DISCHARGED 2026-11-01** — phase 4 is built and tested (below), so every phase holds with tests against two
   processes. *Until then:* ~~**PARTLY DISCHARGED 2026-10-31**~~ — phases 0, 1 and 2 each landed with such tests; ~~phase 3's tests cover the nodes'
   half and not Caddy, which was not run~~ phase 3 too, Caddy included, since 2026-11-01; ~~**phase 4 is not built**, and
   is what keeps this condition open~~. Phase by phase: **Phase 0: DISCHARGED 2026-10-31** — `ASiteOfTwoNodesTests`, each test starting real `Graticula.Host` processes over
   a fresh schema (`TwoNodeSite`). The first ten (items 1–6, 11, 12) pass on this branch and **all ten fail on the build
   before it** (the same test assembly run against the previous `Graticula.Host.dll`, 2026-10-31); item 13's
   (`One_nodes_log_screen_shows_the_other_nodes_warnings_with_their_machine`) reads a route and a field that build does
   not have. **Phase 1: DISCHARGED 2026-10-31** — `ASiteSharesItsServerDirectoriesTests` (an image uploaded through one
   node downloaded from the other; each machine sees the other's check file; a node keeping its own directories, and
   one mounting another path, refused at start) and `An_edit_on_one_node_empties_the_tile_the_other_holds` — the
   download and the tile both observed failing on the build before (condition 2's prototype). **Phase 2: DISCHARGED 2026-10-31** — the three
   phase-2 tests in `ASiteSharesItsServerDirectoriesTests`, each a second step sent to the other node; the Pro split was
   observed failing (400) on the build before, the other two are memory-only there by construction. Nineteen two-node
   tests in all, passing on this branch, 2026-10-31. ~~**Phase 3: PARTLY DISCHARGED 2026-10-31**~~ **Phase 3: DISCHARGED
   2026-11-01** — the nodes' half is tested against two processes (`ASiteBehindAProxyTests`: the client's address
   written behind a named proxy, a balancer's health check taking a maintained node out and back; and the control that
   an unnamed one is ignored, 22 two-node tests in all); ~~Caddy in front was not run (above)~~ and Caddy in front is
   run by `tools/caddy-site-probe.py` against two processes behind a real Caddy (§5 item 9): 18 of 18 checks, exit 0,
   in both TLS arrangements, 2026-11-01. It fails without the change it proves: the same site not naming Caddy as its
   proxy writes `http://` behind it — the probe's own control — and phase 2's steps on the other node were observed
   failing on the build before it (above). Not CI: it needs a Caddy and a host to run it on.
   **Phase 4: DISCHARGED 2026-11-01** — `ARollingUpgradeTests`, real processes over one store (§5 item 10):
   - **two builds**: `A_rolling_upgrade_from_the_previous_build_to_this_one_fails_no_request` starts a site of two nodes
     on the previous build (commit 9267932c, schema 121), behind a balancer standing in for Caddy (round robin over the
     nodes whose `/healthz/ready` answered 200, checked every 500 ms, **no retry**), under four callers sending without
     pause; drains the first node, stops it, runs this build's `migrate --apply` (121 → 125, expand, the rollback window
     left open) while the older node serves, starts this build on the same port, checks the Machines answer (in
     progress, the older machine not saying its schema, `readerCeiling` null, a contract refused naming it), returns it,
     then does the other — **zero failed requests** (4,826 sent, 2,333 and 2,493 answered by the two nodes). `Needs=PreviousBuild`:
     it needs the previous build's folder in `GRATICULA_PREVIOUS_HOST`, so it is run by hand and not by CI, which says so;
   - **the same in CI** with one build, the next build's expand played by the test:
     `A_node_at_a_time_is_drained_restarted_and_returned_with_no_failed_request`, 0 of 4,715 failed; and its control,
     `A_node_stopped_without_draining_fails_requests_behind_the_same_balancer` — the same balancer and load, a node
     killed without the drain, and requests fail (22 of 1,140): the drain is what makes the upgrade lossless;
   - `Two_migrations_started_at_once_run_it_once` — **observed failing without the lock** (the second run exited with
     an error half way through the history), passing with it;
   - `A_contract_migration_waits_until_no_node_older_than_its_minimum_reader_runs` — a running node reading below the
     contract's minimum reader, and one whose row an older build rewrote: refused, nothing applied, both named;
     **observed failing without the guard** (the migration went ahead);
   - `A_node_refuses_to_start_on_a_store_whose_minimum_reader_is_above_it` — passes on the build before too: the
     handshake is ADR-016's and older than phase 4, so this is phase 4's check that it holds inside a running site,
     not a test of new code;
   - the Machines fields (`schema`, `store`, `rollingUpgrade`) do not exist on the build before, which the two upgrade
     tests read. *Not run:* a real Caddy in front of an upgrade (phase 3's probe ran Caddy against one build), and a
     real contract migration run against a site — none is pending for a store at this build's schema, so the contract
     test reaches one by setting the stamp back to 42 (the history's contracts from 43 on); the refusal comes before
     anything is applied.
4. **The owner confirms** the order of the phases and that PostgreSQL's own availability and capacity are decided
   separately. **DISCHARGED 2026-10-31** — confirmed by owner decision (*"Onayla, ölç ve kur"*): phases 0 → 1 → 2 → 3 in this order, condition 1's measurement first, PostgreSQL's availability a decision of its own, and the plan is to be built rather than held. *(Alternative A over B is settled by the purpose the owner gave, 2026-10-22.)*

## 6. Consequences

**Positive.** A pinned service is warm on every node, and with phase 0's readiness an upgrade never sends it a
cold request. The work is shared, so throughput grows with nodes for as long as the node is the limit; upgrades and
a crashed process stop being outages, and the organisations of ADR-204 stop sharing one fate, as a by-product. Phases 0–2 are worth having on one node: singletons and a file port make one node's own
behaviour clearer.

**Negative.** Four phases of work before two nodes are safe; a shared mount to operate; Caddy's configuration grows; a
second node doubles the connections the store must allow (ADR-204 condition 14 already raised it to 300).

**State.** This ADR is about state: §1b is its statement of it.

## 7. Assumptions

| ID | Assumption | Status |
|---|---|---|
| — | One node saturates before PostgreSQL does, so a second node adds throughput | **SPLIT 2026-10-31 (condition 1): INVALID for feature queries and uncached tiles** — PostgreSQL fills first; **VALID for map images**, held by the node's CPU and its admission bound |
| A-086 | A deployment holds tens of tenants, not thousands | UNVALIDATED (ADR-204) |

## 8. Dependencies

**Depends on:** ADR-002, ADR-007, ADR-010, ADR-011, ADR-016 (expand/contract upgrades), ADR-026 (serving through a
store outage), ADR-029 (affinity not the default), ADR-204 (tenants, the connection budget)

**Depended on by:** Deployment profiles (§53), high availability (§52) — the store's own:
[ADR-319](ADR-319-the-platform-store-fails-over-to-a-standby.md)

## 9. Revisit triggers

- Condition 1 finds PostgreSQL saturates first: the plan waits for the store's capacity, decided in its own ADR.
- A deployment needs a tenant physically separate (ADR-204 §9): that is a separate deployment, not a node.
- A shared mount is unavailable where it is needed: phase 1's object-store adapter, with its own ADR.

## 10. Dissent

None recorded. The case for B — simpler, most of §1b irrelevant — was real while the purpose was availability; the
owner's purpose, sharing the work, removed it.

---


